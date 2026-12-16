using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using System.Windows;

namespace SoundStream
{
    internal static class AudioTests
    {
        const int InputRate = 44100, Rate = 48000, Frames = Rate / 2;
        const float Level = .75f, Send = 1.5f;

        static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException(description);
        }

        static double Tone(int i, int rate, bool right)
        {
            return (right ? .125 : .25) * Math.Sin(2 * Math.PI * (right ? 660 : 440) * i / rate);
        }

        static void WriteWave(string path)
        {
            const int bytes = InputRate / 2 * 4;
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + bytes);
                w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write((short)2);
                w.Write(InputRate);
                w.Write(4 * InputRate);
                w.Write((short)4);
                w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(bytes);
                for (int i = 0; i < InputRate / 2; i++)
                {
                    w.Write((short)Math.Round(32768 * Tone(i, InputRate, false)));
                    w.Write((short)Math.Round(32768 * Tone(i, InputRate, true)));
                }
            }
        }

        static void TestLibrary(string path, string wave)
        {
            File.WriteAllLines(path, new[] {
                "6\t118\t" + wave,                          // Ctrl+Shift+F7
                "6\t118\t" + Path.ChangeExtension(wave, ".mp3"),
                "3\t77\t" + Path.ChangeExtension(wave, ".m4a"), // Ctrl+Alt+M is reserved
                "2\t75\t" + Path.ChangeExtension(wave, ".txt")
            }, Encoding.UTF8);
            // Never show this window or create its HWND. RegisterHotKey stays inactive.
            var owner = new Window();
            try
            {
                using (var custom = new Library(owner, delegate {}, delegate {}, delegate {}, path,(mods,key)=>mods==6 && key==118)) {
                    Check(!custom.Uses(6,118) && custom.Uses(3,77),"Custom reserved combo replaces default");
                    Console.WriteLine("OK  File bindings respect remapped commands and can reuse a released default");
                }
                using (var library = new Library(owner, delegate {}, delegate {}, delegate {}, path))
                {
                    Check(library.Count == 3 && library.PathAt(0) == wave &&
                        library.KeysAt(0) == "Ctrl+Shift+F7", "Loaded library binding");
                    Check(library.KeysAt(1) == "" && library.KeysAt(2) == "", "Duplicate and reserved bindings");
                    library.Set(2, "");
                }
                using (var saved = new Library(owner, delegate {}, delegate {}, delegate {}, path))
                    Check(saved.Count == 2 && saved.KeysAt(0) == "Ctrl+Shift+F7" && saved.KeysAt(1) == "",
                        "Library binding survived save and reload");
            }
            finally { owner.Close(); }
            Console.WriteLine("OK  Library bindings, conflicts and persistence without registering hotkeys");
        }

        // On Windows N without Media Foundation, provide the same tones at the
        // decoder boundary so the converter, queues, mixer and bus are still tested.
        static void SyntheticInput(PadPlayer.Ring local, PadPlayer.Ring mix)
        {
            var input = new float[InputRate];
            for (int i = 0; i < InputRate / 2; ++i)
            {
                input[2 * i] = (float)Tone(i, InputRate, false);
                input[2 * i + 1] = (float)Tone(i, InputRate, true);
            }
            var converter = new StereoConverter(InputRate, Rate, (samples, frames) => {
                local.Write(samples, 0, 2 * frames, 2);
                mix.Write(samples, 0, 2 * frames, 2);
            });
            converter.Push(input, InputRate / 2);
            converter.Push(input, 0);
        }

        static void Mix(string wave, DirectBus bus, float[] monitor)
        {
            using (var feed = wave == null ? null : new PadPlayer.Feed(wave, Rate, Rate))
            using (var done = new ManualResetEvent(false))
            {
                var local = feed == null ? new PadPlayer.Ring(Rate) : feed.Local;
                var mix = feed == null ? new PadPlayer.Ring(Rate) : feed.Mix;
                if (feed == null) SyntheticInput(local, mix);
                else
                {
                    Check(SpinWait.SpinUntil(() => feed.Finished || mix.Queued >= Rate / 4, 5000),
                        "Timed out waiting for the WAV decoder");
                    if (feed.Error != null) throw feed.Error;
                }
                int read = 0, sent = 0;
                Exception error = null;
                var block = new float[4800 * 8];
                using (var engine = new Engine(ex => { error = ex; done.Set(); }))
                {
                    engine.FileGain = Send;
                    engine.ReadPad = (stereo, count) => {
                        int n = Math.Min(Frames - read, count);
                        if (n == 0) return 0;
                        if (feed != null && feed.Error != null) throw feed.Error;
                        int copied = feed == null ? mix.Copy(stereo, n, 2, Level, local.Taken) : feed.ReadMix(stereo, n, Level);
                        Check(copied == n, "Mix queue underrun");
                        // Advance the virtual headset clock only in memory.
                        Check(local.Copy(block, n, 8, Level, -1) == n, "Monitor queue underrun");
                        Array.Copy(block, 0, monitor, read * 8, n * 8);
                        read += n;
                        return n;
                    };
                    engine.DirectOutput = (stereo, count) => {
                        int n = Math.Min(Frames - sent, count);
                        if (n == 0) return;
                        bus.Send(stereo, n);
                        sent += n;
                        if (sent == Frames) done.Set();
                    };
                    engine.Start(-1, null, null); // No loopback, microphone or playback device.
                    Check(done.WaitOne(5000), "Timed out waiting for the mixer");
                    if (error != null) throw error;
                    Check(engine.SampleRate == Rate && sent == Frames && read == Frames, "Mixer frame count");
                }
            }
        }

        static void TestBus(string path, string wave)
        {
            var monitor = new float[8 * Frames];
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                file.SetLength(DirectBus.Size);
                using (var map = MemoryMappedFile.CreateFromFile(file, null, DirectBus.Size,
                    MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, true))
                using (var view = map.CreateViewAccessor())
                {
                    using (var bus = new DirectBus(path))
                    {
                        Check(!bus.Connected && view.ReadUInt32(0) == 0, "Inactive bus on startup");
                        bus.Voice = .625f;
                        Mix(wave, bus, monitor);
                        Check(view.ReadUInt32(0) == 0x4D465831 && view.ReadUInt32(4) != 0 &&
                            view.ReadUInt32(8) == Frames && view.ReadSingle(12) == .625f &&
                            view.ReadUInt32(16) != 0 && !bus.Connected, "Bus header and producer cursor");
                        for (int i = Frames - DirectBus.Frames; i < Frames; ++i)
                        {
                            float left = monitor[8 * i], right = monitor[8 * i + 1];
                            // Exclude the last sinc kernel from the ideal sine comparison.
                            if (i < Frames - 32)
                                Check(Math.Abs(left - Level * Tone(i, Rate, false)) < .0005 &&
                                    Math.Abs(right - Level * Tone(i, Rate, true)) < .0005, "Resampled stereo tone");
                            for (int c = 2; c < 8; ++c)
                                Check(monitor[8 * i + c] == 0, "Unused monitor channels");
                            float actual = view.ReadSingle(64 + 4 * (i % DirectBus.Frames));
                            Check(Math.Abs(actual - .5f * Send * (left + right)) < .00001f, "Wrapped mono ring");
                        }
                        view.Write(20, unchecked((uint)Environment.TickCount));
                        view.Write(24, .25f);
                        view.Write(28, .5f);
                        Check(bus.Connected && bus.VoicePeak == .25f && bus.OutputPeak == .5f, "Effect feedback offsets");
                        view.Write(20, unchecked((uint)Environment.TickCount - 1000u));
                        Check(!bus.Connected, "Expired effect heartbeat");
                    }
                    Check(view.ReadUInt32(0) == 0 && view.ReadUInt32(8) == 0 &&
                        view.ReadSingle(12) == 1 && view.ReadUInt32(16) == 0, "Natural voice after stop");
                    for (int pos = 64; pos < DirectBus.Size; pos += 4)
                        Check(view.ReadSingle(pos) == 0, "Ring cleared after stop");
                }
            }
            Console.WriteLine(wave == null
                ? "OK  Synthetic 44.1 kHz -> 48 kHz monitor + Engine -> audio.bin, heartbeat and stop"
                : "OK  WAV 44.1 kHz -> Media Foundation -> 48 kHz monitor + Engine -> audio.bin, heartbeat and stop");
        }

        public static void Run()
        {
            string dir = Path.GetFullPath("build/audio-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string wave = Path.Combine(dir, "Два тона.wav");
            string library = Path.Combine(dir, "library.txt");
            string bus = Path.Combine(dir, "audio.bin");
            try
            {
                WriteWave(wave);
                TestLibrary(library, wave);
                bool canDecode = MediaReader.ComponentsPresent();
                if (!canDecode) Console.WriteLine("SKIP  WAV decoding via PadPlayer.Feed (Windows Media Foundation components missing)");
                TestBus(bus, canDecode ? wave : null);
            }
            finally
            {
                File.Delete(bus);
                File.Delete(library);
                File.Delete(library + ".tmp");
                File.Delete(wave);
                Directory.Delete(dir);
            }
        }
    }
}
