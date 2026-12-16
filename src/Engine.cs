using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundStream
{
    // All endpoint clients live on the same MTA. Only the process loopback uses
    // a separate producer. No source is sent to the user's headphones here.
    internal sealed class Engine : IDisposable
    {
        public volatile float MusicGain = 0.45f;
        public volatile float FileGain = 1.0f;
        public volatile bool AutoMusic;
        public volatile float LevelGain=1;
        public volatile float MicGain = 1.0f;
        public volatile Func<float[], int, int> ReadPad;
        // In direct mode the physical mic is already being mixed by its effect.
        // Keep the capture session active for the effect, but never feed it back.
        public Action<float[], int> DirectOutput;
        public int SampleRate { get; private set; }
        private float musicPeak, micPeak, mixPeak;
        public float MusicPeak { get { return Interlocked.Exchange(ref musicPeak, 0); } }
        public float MicPeak   { get { return Interlocked.Exchange(ref micPeak, 0); } }
        public float MixPeak   { get { return Interlocked.Exchange(ref mixPeak, 0); } }

        private readonly Action<Exception> onError;
        private readonly ManualResetEvent quit = new ManualResetEvent(false);
        private readonly ManualResetEvent ready = new ManualResetEvent(false);
        private readonly object gate = new object();
        private Thread worker;
        private volatile bool disposed;
        private Exception startupError;
        private int failed;

        public Engine(Action<Exception> onError) { this.onError = onError; }

        public void Start(int pid, string loopDeviceId, string micDeviceId)
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("Engine");
                if (worker != null) throw new InvalidOperationException(Ui.T("Микшер уже запущен.", "The mixer is already running."));
                if (pid == 0 && String.IsNullOrEmpty(loopDeviceId))
                    throw new ArgumentException(Ui.T("Выбери устройство воспроизведения.", "Select a playback device."));
                worker = new Thread(new ThreadStart(delegate {
                    try { Run(pid, loopDeviceId, micDeviceId); }
                    catch (Exception ex)
                    {
                        if (!ready.WaitOne(0)) startupError = ex;
                        else Report(ex);
                    }
                    finally { ready.Set(); }
                }));
                worker.IsBackground = true;
                worker.Name = "SoundStream / WASAPI";
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
                ready.WaitOne();
                if (startupError != null)
                {
                    Dispose();
                    throw new InvalidOperationException(startupError.Message, startupError);
                }
            }
        }

        private void Report(Exception ex)
        {
            if (disposed || Interlocked.Exchange(ref failed, 1) != 0) return;
            quit.Set();
            if (onError != null) ThreadPool.QueueUserWorkItem(delegate {
                if (!disposed) onError(ex);
            });
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                quit.Set();
                if (worker != null && worker.IsAlive) worker.Join();
                quit.Dispose();
                ready.Dispose();
            }
        }

        private void Run(int pid, string sourceId, string micId)
        {
            using (var devices = new MMDeviceEnumerator())
            using (var system = Endpoint.Open(devices, pid > 0 ? null : sourceId, true))
            using (var mic = Endpoint.Open(devices, micId, false))
            {
                const int rate=48000, channels=2, capacity=4800;
                SampleRate=rate;
                var mixer = new Mixer(this, rate, capacity, system == null ? 48000 : system.Rate,
                                      mic == null || DirectOutput != null ? 0 : mic.Rate);
                using (var application = pid > 0 ? new ProcessLoopback(pid, mixer.Music.PushStereo, Report) : null)
                {
                    if (application != null) application.Start();
                    if (system != null) system.Begin();
                    if (mic != null) mic.Begin();
                    ready.Set();

                    // Pace the programme signal independently of the capture clock.
                    var clock = Stopwatch.StartNew();
                    long cursor = 0;
                    float[] result = new float[capacity * channels];
                    while (!quit.WaitOne(10))
                    {
                        if (system != null) system.Drain(mixer.Music);
                        if (mic != null) mic.Drain(mixer.Mic);
                        long now = (long)(clock.Elapsed.TotalSeconds * rate);
                        int frames = (int)Math.Min(capacity, now - cursor);
                        cursor = now;
                        if (frames <= 0) continue;
                        mixer.Read(result, frames, channels);
                        if (DirectOutput != null) DirectOutput(result, frames);
                    }
                }
            }
        }

        // Shared-mode devices expose the Windows engine mix format. Keep each
        // endpoint at its own rate and map channels in the mixer explicitly.
        private sealed class Endpoint : IDisposable
        {
            private AudioClient client;
            private AudioCaptureClient capture;
            private MMDevice device;
            private bool started;
            public int Rate, Channels, Frames;
            public float[] Samples;

            public static Endpoint Open(MMDeviceEnumerator devices, string id, bool loopback)
            {
                if (String.IsNullOrEmpty(id)) return null;
                var endpoint = new Endpoint();
                try
                {
                    endpoint.device = devices.GetDevice(id);
                    if (endpoint.device.DataFlow != (loopback ? DataFlow.Render : DataFlow.Capture))
                        throw new InvalidOperationException(Ui.T("Неверное направление аудиоустройства.", "The selected audio device does not support this input or output."));
                    endpoint.client = endpoint.device.AudioClient;
                    var format = endpoint.client.MixFormat;
                    var ext = format as WaveFormatExtensible;
                    bool floating = ext != null
                        ? ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71")
                        : format.Encoding == WaveFormatEncoding.IeeeFloat;
                    if (!floating || format.BitsPerSample != 32 || format.Channels < 1 ||
                        format.SampleRate < 8000 || format.SampleRate > 384000)
                        throw new NotSupportedException(Ui.T("Выбери стандартный формат 48 кГц в параметрах звука Windows.", "Set the default format to 48 kHz in Windows sound settings."));
                    endpoint.Rate = format.SampleRate;
                    endpoint.Channels = format.Channels;
                    var flags = loopback ? AudioClientStreamFlags.Loopback : AudioClientStreamFlags.None;
                    endpoint.client.Initialize(AudioClientShareMode.Shared, flags, 800000L, 0, format, Guid.Empty);
                    endpoint.capture = endpoint.client.AudioCaptureClient;
                    endpoint.Frames = endpoint.client.BufferSize;
                    endpoint.Samples = new float[endpoint.Frames * endpoint.Channels];
                    return endpoint;
                }
                catch (Exception error)
                {
                    string message = loopback
                        ? Ui.T("Не удалось открыть звук системы. ", "Could not open system audio. ")
                        : Ui.T("Не удалось открыть микрофон. ", "Could not open the microphone. ");
                    endpoint.Dispose();
                    throw new InvalidOperationException(message + error.Message, error);
                }
            }

            public void Begin()
            {
                client.Start();
                started = true;
            }

            public void Drain(ClockBuffer input)
            {
                while (capture.GetNextPacketSize() > 0)
                {
                    AudioClientBufferFlags flags;
                    int frames;
                    IntPtr data = capture.GetBuffer(out frames, out flags);
                    if (frames == 0) break;
                    try
                    {
                        if (input == null) continue;
                        if ((flags & AudioClientBufferFlags.Silent) != 0)
                            Array.Clear(Samples, 0, frames * Channels);
                        else Marshal.Copy(data, Samples, 0, frames * Channels);
                    }
                    finally { capture.ReleaseBuffer(frames); }
                    input.Push(Samples, frames, Channels);
                }
            }

            public void Dispose()
            {
                if (started) { try { client.Stop(); } catch (COMException) { } }
                if (client != null) client.Dispose(); // Also releases capture/render services.
                if (device != null) device.Dispose();
            }
        }

        internal sealed class Mixer
        {
            public readonly ClockBuffer Music, Mic;
            private readonly float[] music, voice, pad;
            private readonly Engine owner;
            private readonly MusicLevel level;
            private readonly float release, ramp;
            private float appliedMusic, appliedMic, limiter = 1;
            private int hold;
            private readonly int holdTime;

            public Mixer(Engine engine, int rate, int capacity, int musicRate, int micRate)
            {
                owner = engine;
                level = new MusicLevel(rate);
                Music = new ClockBuffer(musicRate, rate);
                if (micRate != 0) Mic = new ClockBuffer(micRate, rate);
                music = new float[2 * capacity];
                voice = new float[2 * capacity];
                pad = new float[2 * capacity];
                holdTime = rate / 50;
                release = (float)(1 - Math.Exp(-1.0 / (0.120 * rate)));
                ramp = 1.5f / (0.005f * rate);
            }

            private static void Publish(ref float peak, float value)
            {
                if (value > 1) value = 1;
                float current;
                do
                {
                    current = Volatile.Read(ref peak);
                    if (value <= current) return;
                } while (Interlocked.CompareExchange(ref peak, value, current) != current);
            }

            private float Slide(float gain, float target)
            {
                if (target > gain + ramp) return gain + ramp;
                if (target < gain - ramp) return gain - ramp;
                return target;
            }

            public void Read(float[] result, int frames, int channels)
            {
                Music.Pull(music, frames);
                level.Process(music,frames,owner.AutoMusic);
                owner.LevelGain=level.Gain;
                if (Mic != null) Mic.Pull(voice, frames);
                var readPad = owner.ReadPad;
                int padSamples = readPad == null ? 0 : 2 * readPad(pad, frames);
                if (channels > 2) Array.Clear(result, 0, frames * channels);
                float send = owner.FileGain;
                float a = owner.MusicGain, b = owner.MicGain;
                float pm = 0, pv = 0, po = 0;
                for (int i = 0, j = 0; i < frames * 2; i += 2, j += channels)
                {
                    appliedMusic = Slide(appliedMusic, a);
                    appliedMic = Slide(appliedMic, b);
                    float ml = music[i] * appliedMusic, mr = music[i + 1] * appliedMusic;
                    float vl = voice[i] * appliedMic, vr = voice[i + 1] * appliedMic;
                    pm = Math.Max(pm, Math.Max(Math.Abs(ml), Math.Abs(mr)));
                    pv = Math.Max(pv, Math.Max(Math.Abs(vl), Math.Abs(vr)));
                    float l = ml + vl, r = mr + vr;
                    if (i < padSamples) { l += pad[i] * send; r += pad[i + 1] * send; }
                    float peak = Math.Max(Math.Abs(l), Math.Abs(r));
                    // Linked stereo peak limiter, instantaneous attack, 20 ms
                    // hold and 120 ms release. Preserve stereo balance.
                    if (hold != 0) --hold;
                    else limiter += (1 - limiter) * release;
                    if (peak * limiter > 0.96f)
                    {
                        limiter = 0.96f / peak;
                        hold = holdTime;
                    }
                    if (channels == 1) result[j] = (l + r) * 0.5f * limiter;
                    else { result[j] = l * limiter; result[j + 1] = r * limiter; }
                    po = Math.Max(po, peak * limiter);
                }
                Publish(ref owner.musicPeak, pm);
                Publish(ref owner.micPeak, pv);
                Publish(ref owner.mixPeak, po);
            }
        }

        // Bounded stereo ring. The sample-rate converter adjusts its step by a
        // small smoothed amount when independent hardware clocks slowly diverge.
        internal sealed class ClockBuffer
        {
            private const int Phases = 256;
            private readonly int sourceRate, targetRate, mask, radius;
            private readonly double ratio;
            private readonly float[] left, right, kernel;
            private long end;
            private double position, drift;
            private bool playing;
            private int waited;

            public ClockBuffer(int inputRate, int outputRate)
            {
                sourceRate = inputRate;
                targetRate = outputRate;
                ratio = (double)inputRate / outputRate;
                int capacity = 1;
                while (capacity < inputRate / 4) capacity *= 2;
                mask = capacity - 1;
                left = new float[capacity];
                right = new float[capacity];
                radius = (int)Math.Ceiling(12 * Math.Max(1, ratio));
                kernel = new float[Phases * radius * 2];
                double cutoff = ratio > 1 ? 0.94 / ratio : 1;
                for (int phase = 0; phase < Phases; phase++)
                {
                    int start = phase * 2 * radius;
                    double sum = 0;
                    for (int n = 0; n < 2 * radius; n++)
                    {
                        double t = n + 1 - radius - (double)phase / Phases;
                        double x = Math.PI * cutoff * t;
                        double window = 0.5 + 0.5 * Math.Cos(Math.PI * t / radius);
                        double weight = window * (x == 0 ? 1 : Math.Sin(x) / x);
                        sum += weight;
                        kernel[start + n] = (float)weight;
                    }
                    for (int n = 0; n < 2 * radius; n++) kernel[start + n] /= (float)sum;
                }
            }

            public void PushStereo(float[] samples, int frames) { Push(samples, frames, 2); }

            public void Push(float[] samples, int frames, int channels)
            {
                lock (left)
                {
                    for (int i = 0; i < frames * channels; i += channels)
                    {
                        float l = samples[i], r = channels > 1 ? samples[i + 1] : l;
                        // Fold center and surround into L/R, omit the LFE.
                        if (channels > 2)
                        {
                            if (channels != 4) { l += 0.7071f * samples[i+2]; r += 0.7071f * samples[i+2]; }
                            int first = channels == 4 ? 2 : channels == 5 ? 3 : 4;
                            for (int c = first; c + 1 < channels; c += 2)
                            {
                                l += 0.7071f * samples[i + c];
                                r += 0.7071f * samples[i + c + 1];
                            }
                        }
                        int slot = (int)end++ & mask;
                        left[slot] = Math.Abs(l) <= 64 ? l : 0;
                        right[slot] = Math.Abs(r) <= 64 ? r : 0;
                    }
                    if (end - position > sourceRate * 0.12)
                    {
                        position = end - sourceRate * 0.035;
                        drift = 0;
                    }
                }
            }

            public void Pull(float[] samples, int frames)
            {
                lock (left)
                {
                    int count = 0;
                    double queued = end - position;
                    if (!playing && queued > 0)
                    {
                        waited += frames;
                        playing = queued >= sourceRate * 0.027 || waited >= targetRate * 0.04;
                    }
                    if (playing)
                    {
                        double error = (queued - frames * ratio) / sourceRate - 0.020;
                        double target = Math.Max(-0.002, Math.Min(0.002, error * 0.12));
                        drift += (target - drift) * Math.Min(1, 2.0 * frames / targetRate);
                        double step = ratio * (1 + drift);
                        for (; count < frames * 2 && position + radius < end; count += 2)
                        {
                            long center = (long)position;
                            int phase = (int)((position - center) * Phases);
                            int k = phase * 2 * radius;
                            int slot = (int)center - radius + 1;
                            float l = 0, r = 0;
                            for (int t = 0; t < 2 * radius; t++)
                            {
                                float w = kernel[k + t];
                                l += left[(slot + t) & mask] * w;
                                r += right[(slot + t) & mask] * w;
                            }
                            samples[count] = l;
                            samples[count + 1] = r;
                            position += step;
                        }
                        if (count < frames * 2)
                        {
                            playing = false;
                            waited = 0;
                            position = end;
                            drift = 0;
                            // Fade the last millisecond on device discontinuity.
                            int fade = Math.Min(count / 2, targetRate / 1000);
                            for (int i = 0; i < fade; i++)
                            {
                                float scale = (float)i / fade;
                                samples[count - 2*i - 1] *= scale;
                                samples[count - 2*i - 2] *= scale;
                            }
                        }
                    }
                    if (count < frames * 2) Array.Clear(samples, count, frames * 2 - count);
                }
            }
        }
    }
}
