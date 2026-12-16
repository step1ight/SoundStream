using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Diagnostics;
using System.Threading;

namespace SoundStream
{
    // One writer per endpoint. No microphone audio is put in this buffer.
    // The effect reads the last fraction of a second of mono programme audio.
    internal sealed class DirectBus : IDisposable
    {
        public const int Frames = 16384, Size = 64 + 4 * Frames;
        const uint Marker = 0x4D465831;
        readonly MemoryMappedFile file;
        readonly MemoryMappedViewAccessor view;
        readonly float[] mono = new float[4800];
        readonly uint session;
        uint position;
        bool started;
        public volatile float Voice = 1;
        public float VoicePeak { get { return ReadPeak(24); } }
        public float OutputPeak { get { return ReadPeak(28); } }
        internal uint Heartbeat { get { return view.ReadUInt32(20); } }
        public bool Connected {
            get {
                uint time = Heartbeat;
                return time != 0 && unchecked((uint)Environment.TickCount - time) < 400;
            }
        }
        float ReadPeak(int slot)
        {
            float p = view.ReadSingle(slot);
            return p > 0 && p <= 64 ? Math.Min(1,p) : 0;
        }

        public DirectBus(string path)
        {
            session = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(),0) | 1;
            var stream = new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite);
            try {
                if (stream.Length != Size) throw new InvalidDataException(Ui.T("Снова подключи эффект к микрофону.", "Reconnect the effect to the microphone."));
                file = MemoryMappedFile.CreateFromFile(stream,null,Size,MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None,false);
                view = file.CreateViewAccessor(0,Size,MemoryMappedFileAccess.ReadWrite);
                Clear();
                view.Write(20,0u);
                view.Write(24,0f);
                view.Write(28,0f);
                view.Write(4,session);
            }
            catch { if(file != null) file.Dispose(); stream.Dispose(); throw; }
        }

        public void Send(float[] stereo,int count)
        {
            for(int i=0; i<count; ++i) mono[i] = (stereo[i*2] + stereo[i*2+1]) * .5f;
            int at = (int)(position & (Frames-1));
            int first = Math.Min(Frames-at,count);
            view.WriteArray(64+4*at,mono,0,first);
            if(first<count) view.WriteArray(64,mono,first,count-first);
            position = unchecked(position + (uint)count);
            view.Write(12,Voice);
            Thread.MemoryBarrier();
            view.Write(8,position);
            view.Write(16,unchecked((uint)Environment.TickCount));
            if(!started) {
                Thread.MemoryBarrier();
                view.Write(0,Marker);
                started = true;
            }
        }
        void Clear()
        {
            view.Write(0,0u);
            Thread.MemoryBarrier();
            view.Write(8,0u);
            view.Write(12,1f);
            view.Write(16,0u);
            view.Write(24,0f);
            view.Write(28,0f);
            view.WriteArray(64,new float[Frames],0,Frames);
        }
        public void Dispose()
        {
            try { Clear(); }
            finally { view.Dispose(); file.Dispose(); }
        }
    }
}
