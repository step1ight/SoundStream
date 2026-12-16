using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SoundStream
{
    // Synchronous Media Foundation source reader, owned by a single MTA thread.
    // All files are opened locally. Only the selected audio track is decoded.
    internal sealed class MediaReader : IDisposable
    {
        const uint AllStreams = 0xfffffffe, FirstAudio = 0xfffffffd;
        const uint Error = 1, End = 2, FormatChanged = 0x20;
        static readonly Guid Major = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        static readonly Guid Subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        static readonly Guid ChannelCount = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        static readonly Guid SampleRate = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        static readonly Guid BitDepth = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        static readonly Guid Audio = new Guid("73647561-0000-0010-8000-00aa00389b71");
        static readonly Guid Float32 = new Guid("00000003-0000-0010-8000-00aa00389b71");
        static readonly Guid Pcm = new Guid("00000001-0000-0010-8000-00aa00389b71");

        [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfreadwrite.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        static extern int MFCreateSourceReaderFromURL(string file, IntPtr attributes, out IntPtr reader);

        // The narrow COM bindings below use the Windows SDK vtable slots
        // (including IUnknown). Only methods used by the decoder are bound.
        delegate int SelectStream(IntPtr self, uint stream, int selected);
        delegate int SetType(IntPtr self, uint stream, IntPtr reserved, IntPtr type);
        delegate int GetTypeForStream(IntPtr self, uint stream, out IntPtr type);
        delegate int ReadSample(IntPtr self, uint selected, uint flags, out uint stream, out uint status, out long time, out IntPtr sample);
        delegate int SetGuid(IntPtr self, ref Guid key, ref Guid value);
        delegate int GetGuid(IntPtr self, ref Guid key, out Guid value);
        delegate int GetInt(IntPtr self, ref Guid key, out int value);
        delegate int Contiguous(IntPtr self, out IntPtr buffer);
        delegate int LockBuffer(IntPtr self, out IntPtr data, out int maxLength, out int length);
        delegate int UnlockBuffer(IntPtr self);
        static T Method<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn,typeof(T));
        }
        static void Check(int hr)
        {
            if (hr >= 0) return;
            switch (unchecked((uint)hr))
            {
                case 0xC00D36B3: // MF_E_INVALIDSTREAMNUMBER (FirstAudio)
                    throw new InvalidDataException(Ui.T("В файле нет звуковой дорожки.", "The file has no audio track."), Marshal.GetExceptionForHR(hr));
                case 0xC00D36B4: // MF_E_INVALIDMEDIATYPE
                case 0xC00D36BE: // MF_E_INVALID_FILE_FORMAT
                case 0xC00D36C4: // MF_E_UNSUPPORTED_BYTESTREAM_TYPE
                case 0xC00D3E98: // MF_E_UNSUPPORTED_FORMAT
                case 0xC00D5212: // MF_E_TOPO_CODEC_NOT_FOUND
                    throw new NotSupportedException(Ui.T(
                        "Windows не распознала формат файла или не нашла подходящий кодек. Попробуй другой файл MP3, WAV или M4A.",
                        "Windows could not recognize the file format or find a suitable codec. Try another MP3, WAV or M4A file."), Marshal.GetExceptionForHR(hr));
            }
            Marshal.ThrowExceptionForHR(hr);
        }
        static void Release(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }

        IntPtr reader;
        ReadSample read;
        bool started, end, floating;
        int channels, bytesPerSample, next, length;
        float[] decoded = new float[8192];
        byte[] pcm = new byte[0];
        public int Rate { get; private set; }

        // A UI-safe presence check only. Decoder initialization stays on the worker.
        internal static bool ComponentsPresent()
        {
            string system = Environment.SystemDirectory;
            return !String.IsNullOrEmpty(system) && File.Exists(Path.Combine(system, "mfplat.dll"))
                && File.Exists(Path.Combine(system, "mfreadwrite.dll")) && File.Exists(Path.Combine(system, "mf.dll"));
        }

        static NotSupportedException MissingComponents(Exception cause)
        {
            return new NotSupportedException(Ui.T(
                "Компоненты Media Foundation недоступны. В Windows 10/11 N установи Media Feature Pack в дополнительных компонентах Windows и перезагрузи компьютер.",
                "Media Foundation is unavailable. On Windows 10/11 N, install the Media Feature Pack under Optional features and restart your PC."), cause);
        }

        public MediaReader(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException(Ui.T("Не удалось найти звуковой файл.", "Audio file not found."),path);
            if (!ComponentsPresent()) throw MissingComponents(null);
            try
            {
                int startup = MFStartup(0x00020070, 0);
                if (startup < 0) throw new InvalidOperationException(Ui.T(
                    "Не удалось запустить Media Foundation.", "Could not start Media Foundation.") +
                    " (0x" + startup.ToString("X8") + ")", Marshal.GetExceptionForHR(startup));
                started = true;
                Check(MFCreateSourceReaderFromURL(Path.GetFullPath(path), IntPtr.Zero, out reader));
                // IMFSourceReader::SetStreamSelection / SetCurrentMediaType
                var select = Method<SelectStream>(reader,4);
                Check(select(reader,AllStreams,0));
                Check(select(reader,FirstAudio,1));
                if (Request(Float32) < 0) Check(Request(Pcm));
                Inspect();
                read = Method<ReadSample>(reader,9);
            }
            catch (Exception ex)
            {
                bool opened = reader != IntPtr.Zero;
                Dispose();
                if (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is BadImageFormatException)
                    throw MissingComponents(ex);
                if (opened && ex is COMException)
                    throw new InvalidDataException(Ui.T(
                        "Не удалось подготовить звуковую дорожку к воспроизведению.",
                        "Could not prepare the audio track for playback.") + " (0x" + ex.HResult.ToString("X8") + ")", ex);
                if (ex is UnauthorizedAccessException || ex is IOException || ex is COMException)
                    throw new IOException(Ui.T(
                        "Не удалось открыть аудиофайл. Проверь, что файл доступен для чтения.",
                        "Could not open the audio file. Check that you have read access to it.") +
                        " (0x" + ex.HResult.ToString("X8") + ")", ex);
                throw;
            }
        }

        int Request(Guid kind)
        {
            IntPtr type = IntPtr.Zero;
            try
            {
                Check(MFCreateMediaType(out type));
                Guid major = Major, audio = Audio, subtype = Subtype;
                var assign = Method<SetGuid>(type,24);
                Check(assign(type,ref major,ref audio));
                Check(assign(type,ref subtype,ref kind));
                return Method<SetType>(reader,7)(reader,FirstAudio,IntPtr.Zero,type);
            }
            finally { Release(ref type); }
        }

        static int Value(IntPtr type, Guid key)
        {
            int n;
            Check(Method<GetInt>(type,7)(type,ref key,out n));
            return n;
        }

        void Inspect()
        {
            IntPtr type = IntPtr.Zero;
            try
            {
                Check(Method<GetTypeForStream>(reader,6)(reader,FirstAudio,out type));
                Guid key = Subtype, kind;
                Check(Method<GetGuid>(type,10)(type,ref key,out kind));
                int rate = Value(type,SampleRate);
                int bits = Value(type,BitDepth);
                channels = Value(type,ChannelCount);
                floating = kind == Float32;
                if (channels < 1 || channels > 2)
                    throw new NotSupportedException(Ui.T("Выбери моно- или стереофайл.", "Choose a mono or stereo file."));
                if (rate < 8000 || rate > 384000 || (Rate != 0 && Rate != rate) ||
                    (floating ? bits != 32 : kind != Pcm || (bits != 8 && bits != 16 && bits != 24 && bits != 32)))
                    throw new NotSupportedException(Ui.T("Этот формат аудио не поддерживается.", "This audio format is not supported."));
                Rate = rate;
                bytesPerSample = bits / 8;
            }
            finally { Release(ref type); }
        }

        void Copy(IntPtr data, int bytes)
        {
            if (bytes < 0 || bytes > 16 * 1024 * 1024 || bytes % (channels * bytesPerSample) != 0)
                throw new InvalidDataException(Ui.T("Повреждён блок аудиофайла.", "The audio file contains a damaged data block."));
            next = 0;
            length = bytes / bytesPerSample;
            if (length == 0) return;
            if (decoded.Length < length) decoded = new float[length];
            if (floating) Marshal.Copy(data,decoded,0,length);
            else
            {
                if (pcm.Length < bytes) pcm = new byte[bytes];
                Marshal.Copy(data,pcm,0,bytes);
                for (int i=0, p=0; i < length; ++i, p += bytesPerSample)
                {
                    if (bytesPerSample == 1) decoded[i] = (pcm[p] - 128) / 128f;
                    else
                    {
                        int value = pcm[p] | (pcm[p+1] << 8);
                        if (bytesPerSample >= 3) value |= pcm[p+2] << 16;
                        if (bytesPerSample == 4) value |= pcm[p+3] << 24;
                        decoded[i] = (value << (32 - bytesPerSample*8)) / 2147483648f;
                    }
                }
            }
        }

        bool Next()
        {
            while (!end)
            {
                IntPtr sample = IntPtr.Zero, buffer = IntPtr.Zero;
                try
                {
                    uint stream, status;
                    long time;
                    Check(read(reader,FirstAudio,0,out stream,out status,out time,out sample));
                    if ((status & Error) != 0) throw new InvalidDataException(Ui.T("Ошибка чтения аудиофайла.", "Could not read the audio file."));
                    if ((status & FormatChanged) != 0) Inspect();
                    end = (status & End) != 0;
                    if (sample == IntPtr.Zero) continue;
                    // IMFSample::ConvertToContiguousBuffer -> IMFMediaBuffer::Lock
                    Check(Method<Contiguous>(sample,41)(sample,out buffer));
                    IntPtr data;
                    int capacity, used;
                    Check(Method<LockBuffer>(buffer,3)(buffer,out data,out capacity,out used));
                    try
                    {
                        if (used > capacity) throw new InvalidDataException(Ui.T("Некорректная длина звукового блока.", "Invalid audio block length."));
                        Copy(data,used);
                    }
                    finally { Check(Method<UnlockBuffer>(buffer,4)(buffer)); }
                    if (length != 0) return true;
                }
                finally { Release(ref buffer); Release(ref sample); }
            }
            return false;
        }

        public int Read(float[] stereo)
        {
            int n = 0;
            while (n + 1 < stereo.Length)
            {
                if (next >= length && !Next()) break;
                float l = decoded[next++], r = channels == 1 ? l : decoded[next++];
                stereo[n++] = Math.Abs(l) <= 64 ? l : 0;
                stereo[n++] = Math.Abs(r) <= 64 ? r : 0;
            }
            return n / 2;
        }

        public void Dispose()
        {
            Release(ref reader);
            if (started) { started = false; MFShutdown(); }
        }
    }

    // Streaming stereo windowed-sinc converter with exact rational phase.
    // The overlap is kept across input blocks and flushed once at EOF.
    internal sealed class StereoConverter
    {
        const int Phases = 256, RingMask = 2047;
        readonly int inputRate, outputRate, radius;
        readonly Action<float[],int> write;
        readonly float[] history, weights, output;
        long received, cursor;

        public StereoConverter(int input, int target, Action<float[],int> onStereoFrames)
        {
            if (input < 8000 || input > 384000 || target < 8000 || target > 384000)
                throw new ArgumentOutOfRangeException("target");
            inputRate = input;
            outputRate = target;
            write = onStereoFrames;
            if (input == target) return;
            history = new float[2 * (RingMask + 1)];
            output = new float[4096];
            double scale = Math.Max(1.0, (double)input / target);
            radius = (int)Math.Ceiling(16 * scale);
            weights = new float[2 * radius * Phases];
            double cutoff = input > target ? 0.94 / scale : 1;
            for (int phase = 0; phase < Phases; ++phase)
            {
                int start = phase * 2 * radius;
                double sum = 0;
                for (int i = 0; i < 2 * radius; ++i)
                {
                    double t = i + 1 - radius - (double)phase / Phases;
                    double x = Math.PI * cutoff * t;
                    double window = 0.5 + 0.5 * Math.Cos(Math.PI * t / radius);
                    double w = (x == 0 ? 1 : Math.Sin(x) / x) * window;
                    weights[start+i] = (float)w;
                    sum += w;
                }
                for (int i = 0; i < 2 * radius; ++i) weights[start+i] /= (float)sum;
            }
        }

        // frames == 0 is end of stream. Zero padding releases the last kernel.
        public void Push(float[] input, int frames)
        {
            if (inputRate == outputRate) { if (frames > 0) write(input,frames); return; }
            int count = 0;
            int stop = frames == 0 ? radius : frames;
            for (int i = 0; i < stop; ++i)
            {
                int j = 2 * ((int)received & RingMask);
                history[j] = frames == 0 ? 0 : input[2*i];
                history[j+1] = frames == 0 ? 0 : input[2*i+1];
                ++received;
                while (cursor < (received - radius) * outputRate)
                {
                    long center = cursor / outputRate;
                    int phase = (int)((cursor % outputRate) * Phases / outputRate);
                    int k = phase * 2 * radius;
                    int a = (int)center + 1 - radius;
                    float l = 0, r = 0;
                    for (int t = 0; t < 2 * radius; ++t)
                    {
                        int index = 2 * ((a + t) & RingMask);
                        float w = weights[k+t];
                        l += history[index] * w;
                        r += history[index+1] * w;
                    }
                    output[count++] = l;
                    output[count++] = r;
                    cursor += inputRate;
                    if (count == output.Length) { write(output,count/2); count = 0; }
                }
            }
            if (count != 0) write(output,count/2);
        }
    }
}
