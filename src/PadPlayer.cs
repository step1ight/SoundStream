using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundStream
{
    internal sealed class PadPlayer : IDisposable
    {
        public volatile float Gain = 0.7f;
        readonly Action<Exception> onError;
        readonly object gate = new object();
        volatile Run current;
        bool disposed;

        sealed class Run
        {
            public Thread Worker;
            public volatile bool Cancel;
            public volatile bool Active;
            public volatile Feed Audio;
            public Exception StartupError;
        }

        public PadPlayer(Action<Exception> onError) { this.onError = onError; }
        public bool Playing { get { Run run = current; return run != null && run.Active; } }

        public void Play(string path, string monitorDeviceId, int mixRate)
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("PadPlayer");
                Stop();
                if (!File.Exists(path)) throw new FileNotFoundException(Ui.T("Не удалось найти звуковой файл.", "Audio file not found."), path);
                if (String.IsNullOrEmpty(monitorDeviceId)) throw new InvalidOperationException(Ui.T("Выбери выход для наушников.", "Select a headphone output."));
                if (mixRate != 0 && (mixRate < 8000 || mixRate > 384000)) throw new ArgumentOutOfRangeException("mixRate");
                var run = new Run();
                using (var ready = new ManualResetEvent(false))
                {
                    run.Worker = new Thread(new ThreadStart(delegate {
                        bool started = false;
                        try
                        {
                            PlayToDevice(run, path, monitorDeviceId, mixRate, delegate {
                                run.Active = true;
                                started = true;
                                ready.Set();
                            });
                        }
                        catch (Exception ex)
                        {
                            if (!started) run.StartupError = ex;
                            else if (onError != null) ThreadPool.QueueUserWorkItem(delegate {
                                if (current == run && !run.Cancel) onError(ex);
                            });
                        }
                        finally
                        {
                            run.Active = false;
                            run.Audio = null;
                            if (!started) ready.Set();
                        }
                    }));
                    run.Worker.IsBackground = true;
                    run.Worker.Name = "SoundStream / Pad";
                    run.Worker.SetApartmentState(ApartmentState.MTA);
                    current = run;
                    try { run.Worker.Start(); }
                    catch { current = null; throw; }
                    ready.WaitOne();
                }
                if (run.StartupError != null)
                {
                    Stop();
                    throw new InvalidOperationException(Ui.T("Не удалось воспроизвести звук. ", "Could not play the sound. ") + run.StartupError.Message, run.StartupError);
                }
            }
        }

        // Single mixer consumer. The renderer and mixer have independent read cursors.
        public int Read(float[] stereoBuffer, int frames)
        {
            Run run = current;
            if (run == null || !run.Active) return 0;
            Feed audio = run.Audio;
            if (audio == null || audio.Mix == null) return 0;
            // The local monitor and the microphone have independent faders.
            int n = audio.ReadMix(stereoBuffer, frames, 1f);
            return run == current ? n : 0;
        }

        public void Stop()
        {
            lock (gate)
            {
                Run run = current;
                current = null;
                if (run == null) return;
                run.Cancel = true;
                run.Worker.Join();
            }
        }

        public void Dispose()
        {
            lock (gate) { disposed = true; Stop(); }
        }

        void PlayToDevice(Run run, string path, string id, int mixRate, Action ready)
        {
            using (var devices = new MMDeviceEnumerator())
            using (var device = devices.GetDevice(id))
            using (var pulse = new AutoResetEvent(false))
            using (var client = device.AudioClient)
            {
                WaveFormat format = client.MixFormat;
                int rate = format.SampleRate, channels = format.Channels;
                var ext = format as WaveFormatExtensible;
                bool floating = ext == null ? format.Encoding == WaveFormatEncoding.IeeeFloat
                    : ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
                if (device.DataFlow != DataFlow.Render || !floating || format.BitsPerSample != 32 ||
                    channels < 1 || rate < 8000 || rate > 384000)
                    throw new NotSupportedException(Ui.T("Выбери обычный выход наушников в формате 48 кГц.", "Select a standard headphone output set to 48 kHz."));

                client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.EventCallback,
                                  300000L, 0, format, Guid.Empty);
                client.SetEventHandle(pulse.SafeWaitHandle.DangerousGetHandle());
                var render = client.AudioRenderClient;
                int capacity = client.BufferSize;
                float[] output = new float[capacity * channels];
                using (var audio = new Feed(path, rate, mixRate))
                {
                    run.Audio = audio;
                    var clock = Stopwatch.StartNew();
                    bool started = false;
                    try
                    {
                        while (!run.Cancel)
                        {
                            if (audio.Error != null) throw audio.Error;
                            int available = capacity - client.CurrentPadding;
                            if (available > 0)
                            {
                                int n = audio.Local.Copy(output, available, channels, Gain, -1);
                                if (n > 0)
                                {
                                    IntPtr target = render.GetBuffer(n);
                                    try { Marshal.Copy(output, 0, target, n * channels); }
                                    finally { render.ReleaseBuffer(n, AudioClientBufferFlags.None); }
                                    clock.Restart();
                                }
                                else if (available == capacity && audio.Finished)
                                {
                                    // Leave one final callback for a slightly slower mixer.
                                    if (audio.Mix == null || audio.Mix.Queued <= 0 ||
                                        audio.Mix.Taken == 0 || clock.ElapsedMilliseconds > 80) break;
                                }
                            }
                            if (!started)
                            {
                                audio.Prefill = audio.Local.Taken;
                                client.Start();
                                started = true;
                                ready();
                            }
                            if (clock.ElapsedMilliseconds > 2000) throw new IOException(Ui.T("Остановился поток воспроизведения.", "The playback stream stopped."));
                            pulse.WaitOne(25);
                        }
                    }
                    finally { if (started) client.Stop(); }
                }
            }
        }

        // One decoder feeds two bounded single-consumer queues. Only the decoder
        // touches the file or the resamplers, including when a long track is playing.
        internal sealed class Feed : IDisposable
        {
            public readonly Ring Local, Mix;
            public long Prefill;
            public volatile bool Finished;
            public volatile Exception Error;
            readonly Thread decoder;
            volatile bool cancel;

            public Feed(string path, int localRate, int mixRate)
            {
                Local = new Ring(localRate);
                if (mixRate > 0) Mix = new Ring(mixRate);
                using (var primed = new ManualResetEvent(false))
                {
                    decoder = new Thread(new ThreadStart(delegate {
                        bool notified = false;
                        try
                        {
                            using (var file = new MediaReader(path))
                            {
                                var local = new StereoConverter(file.Rate,localRate,(samples,frames) => {
                                    Local.Write(samples,0,2*frames,2);
                                    if (Mix != null && mixRate == localRate) Mix.Write(samples,0,2*frames,2);
                                });
                                // Each clock resamples directly from the decoded source.
                                // A low-rate headset must not reduce the mic stream quality.
                                var mix = Mix != null && mixRate != localRate ?
                                    new StereoConverter(file.Rate,mixRate,(samples,frames) => Mix.Write(samples,0,2*frames,2))
                                    : null;
                                float[] block = new float[2 * (file.Rate / 50)];
                                while (!cancel)
                                {
                                    if (Local.Queued > localRate / 4) { Thread.Sleep(8); continue; }
                                    int n = file.Read(block);
                                    local.Push(block,n);
                                    if (mix != null) mix.Push(block,n);
                                    if (n == 0) break;
                                    if (!notified && Local.Queued >= localRate / 20)
                                    {
                                        notified = true;
                                        primed.Set();
                                    }
                                }
                                if (!notified && Local.Queued == 0) throw new InvalidDataException(Ui.T("В файле нет звука.", "This file contains no audio."));
                            }
                        }
                        catch (Exception ex) { Error = ex; }
                        finally
                        {
                            Finished = true;
                            if (!notified) primed.Set();
                        }
                    }));
                    decoder.Name = "SoundStream / Decode";
                    decoder.IsBackground = true;
                    decoder.SetApartmentState(ApartmentState.MTA);
                    decoder.Start();
                    primed.WaitOne();
                }
                Exception error = Error;
                if (error != null) { Dispose(); throw error; }
            }

            public int ReadMix(float[] buffer, int frames, float gain)
            {
                long reference = Math.Max(0, Local.Taken - Prefill) * Mix.Rate / Local.Rate;
                return Mix.Copy(buffer, frames, 2, gain, reference);
            }

            public void Dispose()
            {
                cancel = true;
                // A slow file source must never prevent stopping the speaker.
                // All stream resources are owned and closed by the decoder itself.
                decoder.Join(250);
            }
        }

        internal sealed class Ring
        {
            public readonly int Rate;
            readonly float[] samples;
            readonly float step;
            long written, taken;
            double position, drift;
            float gain;
            public Ring(int rate)
            {
                Rate = rate;
                samples = new float[2 * rate];
                step = 1.5f / (0.003f * rate);
            }

            public long Taken { get { return Volatile.Read(ref taken); } }
            public long Queued { get { return Volatile.Read(ref written) - Taken; } }

            public void Write(float[] input, int offset, int count, int channels)
            {
                long cursor = written;
                int index = 2 * (int)(cursor % Rate);
                int end = offset + count;
                while (offset + channels <= end)
                {
                    float l = input[offset++];
                    samples[index++] = l;
                    samples[index++] = channels == 1 ? l : input[offset++];
                    if (index == samples.Length) index = 0;
                    cursor++;
                }
                Volatile.Write(ref written, cursor);
            }

            static float Safe(float x) { return x > 1 ? 1 : x < -1 ? -1 : float.IsNaN(x) ? 0 : x; }

            public int Copy(float[] output, int frames, int channels, float target, long reference)
            {
                long end = Volatile.Read(ref written);
                if (reference >= 0)
                {
                    // The headphones are the clock master. Softly follow slow
                    // drift. A restarted mixer jumps to the live playback point.
                    double error = (reference - position) / Rate;
                    if (error > 0.15 || end - position > Rate * 0.8)
                    {
                        position = Math.Max(end - Rate * 0.25, Math.Min(end, reference));
                        drift = gain = 0;
                    }
                    else if (error < -0.15) { gain = 0; return 0; }
                    else
                    {
                        double goal = Math.Abs(error) <= 0.025 ? 0 : Math.Max(-0.002, Math.Min(0.002, error * 0.04));
                        drift += (goal - drift) * Math.Min(1, (double)frames / Rate);
                    }
                }
                long start = (long)position;
                int n = 0;
                if (channels > 2) Array.Clear(output, 0, frames * channels);
                for (int i = 0; n < frames && position < end; i += channels, ++n)
                {
                    gain += Math.Max(-step, Math.Min(step, target - gain));
                    long frame = (long)position;
                    int j = 2 * (int)(frame % Rate);
                    float l = samples[j], r = samples[j+1];
                    float frac = (float)(position - frame);
                    if (frac != 0 && frame + 1 < end)
                    {
                        int k = j + 2 == samples.Length ? 0 : j + 2;
                        l += (samples[k] - l) * frac;
                        r += (samples[k+1] - r) * frac;
                    }
                    l = Safe(l * gain);
                    r = Safe(r * gain);
                    if (channels == 1) output[i] = (l + r) * 0.5f;
                    else { output[i] = l; output[i+1] = r; }
                    position += 1 + drift;
                }
                Volatile.Write(ref taken, (long)position);
                return Volatile.Read(ref written) - start > Rate ? 0 : n;
            }
        }
    }
}
