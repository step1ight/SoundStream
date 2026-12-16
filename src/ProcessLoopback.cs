using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SoundStream
{
    // The Windows audio service calls this method from an MTA thread. Keep the
    // COM callback tiny and do all the WASAPI work on the capture thread.
    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ILoopbackActivationHandler
    {
        [PreserveSig] int ActivateCompleted(IntPtr operation);
    }

    [ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ILoopbackAgileObject { }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class LoopbackActivationHandler : ILoopbackActivationHandler, ILoopbackAgileObject
    {
        internal readonly TaskCompletionSource<bool> Complete = new TaskCompletionSource<bool>();

        public int ActivateCompleted(IntPtr operation)
        {
            Complete.TrySetResult(true);
            return 0;
        }
    }

    // Per-process loopback on supported Windows builds. Playback stays untouched.
    internal sealed class ProcessLoopback : IDisposable
    {
        private readonly int pid;
        private readonly Action<float[], int> onStereo;
        private readonly Action<Exception> onError;
        private readonly object gate = new object();
        private readonly TaskCompletionSource<Exception> initialized = new TaskCompletionSource<Exception>();
        private Thread worker;
        private ManualResetEvent stop;
        private bool disposed;

        public ProcessLoopback(int pid, Action<float[], int> onStereo, Action<Exception> onError)
        {
            if (pid <= 0) throw new ArgumentOutOfRangeException("pid");
            if (onStereo == null) throw new ArgumentNullException("onStereo");
            if (onError == null) throw new ArgumentNullException("onError");
            this.pid = pid;
            this.onStereo = onStereo;
            this.onError = onError;
        }

        public void Start()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("ProcessLoopback");
                if (worker != null || initialized.Task.IsCompleted)
                    throw new InvalidOperationException(Ui.T("Захват уже запускался.", "Audio capture has already been started."));

                worker = new Thread(Run) { IsBackground = true, Name = "WASAPI process loopback" };
                worker.SetApartmentState(ApartmentState.MTA);
                stop = new ManualResetEvent(false);
                try { worker.Start(); }
                catch { stop.Dispose(); stop = null; worker = null; throw; }
            }
            if (!initialized.Task.Wait(8000))
            {
                Dispose();
                throw new TimeoutException(Ui.T("Windows не отвечает при запуске захвата приложения.", "Windows did not respond while starting app audio capture."));
            }
            Exception error = initialized.Task.Result;
            if (error != null)
                throw new InvalidOperationException(Ui.T(
                    "Не удалось захватить звук выбранного приложения. Попробуй другое приложение или нажми «Обновить» для повторной проверки.",
                    "Could not capture audio from the selected app. Try another app or click Refresh to test again.") +
                    "\n\n" + error.Message + " (0x" + error.GetBaseException().HResult.ToString("X8") + ")", error);
        }

        public void Dispose()
        {
            Thread thread;
            lock (gate)
            {
                disposed = true;
                thread = worker;
                if (stop != null) stop.Set();
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(2000);
        }

        // Called on an MTA thread. Probe only our own process tree and stop
        // immediately after Start, without requesting any capture packets.
        internal static void Probe()
        {
            WithLoopback(GetCurrentProcessId(), null);
        }

        private static void WithLoopback(int targetPid, Action<IAudioCaptureClient, AutoResetEvent> read)
        {
            using (var samples = new AutoResetEvent(false))
            {
                IAudioClient audio = null;
                IAudioCaptureClient capture = null;
                try
                {
                    audio = Activate(targetPid);
                    var format = new WaveFormat {
                        Tag = 3, Channels = 2, Rate = 48000, BytesPerSecond = 384000,
                        BlockAlign = 8, Bits = 32
                    };
                    const uint loopback = 0x20000, eventCallback = 0x40000, autoConvert = 0x80000000;
                    Check(audio.Initialize(0, loopback | eventCallback | autoConvert,
                        0, 0, ref format, IntPtr.Zero));
                    Check(audio.SetEventHandle(samples.SafeWaitHandle.DangerousGetHandle()));
                    Guid iid = typeof(IAudioCaptureClient).GUID;
                    Check(audio.GetService(ref iid, out capture));
                    int stopped;
                    Check(audio.Start());
                    try
                    {
                        if (read != null) read(capture, samples);
                    }
                    finally { stopped = audio.Stop(); }
                    Check(stopped);
                }
                finally
                {
                    try { if (capture != null) Marshal.ReleaseComObject(capture); }
                    finally { if (audio != null) Marshal.ReleaseComObject(audio); }
                }
            }
        }

        private void Run()
        {
            try
            {
                using (var exited = new ProcessExit(pid))
                {
                    WithLoopback(pid, (capture, samples) =>
                    {
                        var handles = new WaitHandle[] { stop, exited, samples };
                        var data = new float[4096];
                        initialized.TrySetResult(null);

                        for (;;)
                        {
                            int signaled = WaitHandle.WaitAny(handles);
                            if (signaled == 0) break;
                            if (signaled == 1)
                                throw new InvalidOperationException(Ui.T("Выбранное приложение закрылось. Открой его и выбери заново.", "The selected app closed. Reopen it and select it again."));

                            while (!stop.WaitOne(0))
                            {
                                int frames;
                                Check(capture.GetNextPacketSize(out frames));
                                if (frames == 0) break;
                                IntPtr buffer;
                                uint flags;
                                Check(capture.GetBuffer(out buffer, out frames, out flags, IntPtr.Zero, IntPtr.Zero));
                                if (frames == 0) break;
                                try
                                {
                                    int count = checked(frames * 2);
                                    if (data.Length < count) data = new float[count];
                                    if ((flags & 2) != 0 || buffer == IntPtr.Zero)
                                        Array.Clear(data, 0, count);
                                    else
                                    {
                                        Marshal.Copy(buffer, data, 0, count);
                                        for (int i = 0; i < count; ++i)
                                        {
                                            float x = data[i];
                                            if (x > 1f) data[i] = 1f;
                                            else if (x < -1f) data[i] = -1f;
                                            else if (float.IsNaN(x)) data[i] = 0f;
                                        }
                                    }
                                }
                                finally { Check(capture.ReleaseBuffer(frames)); }
                                onStereo(data, frames);
                            }
                        }
                    });
                }
            }
            catch (Exception error)
            {
                if (!initialized.TrySetResult(error) && !stop.WaitOne(0))
                {
                    try { onError(error); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
            }
            finally
            {
                lock (gate)
                {
                    stop.Dispose();
                    stop = null;
                    worker = null;
                }
            }
        }

        private static IAudioClient Activate(int pid)
        {
            Guid iid = typeof(IAudioClient).GUID;
            var handler = new LoopbackActivationHandler();
            IActivation operation = null;
            // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, PID, INCLUDE_TARGET_PROCESS_TREE.
            int[] activation = { 1, pid, 0 };
            IntPtr blob = Marshal.AllocHGlobal(12);
            try
            {
                Marshal.Copy(activation, 0, blob, 3);
                var args = new BlobVariant { Type = 65, Size = 12, Data = blob }; // VT_BLOB
                Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, ref args, handler, out operation));
                if (!handler.Complete.Task.Wait(5000))
                    throw new TimeoutException(Ui.T("Windows не открыла аудиопоток за 5 секунд.", "Windows could not open the audio stream within 5 seconds."));
                int result;
                object service;
                Check(operation.GetActivateResult(out result, out service));
                Check(result);
                return (IAudioClient)service;
            }
            finally
            {
                if (operation != null) Marshal.ReleaseComObject(operation);
                Marshal.FreeHGlobal(blob);
                GC.KeepAlive(handler);
            }
        }

        private static void Check(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        private sealed class ProcessExit : WaitHandle
        {
            internal ProcessExit(int pid)
            {
                SafeWaitHandle = OpenProcess(0x00100000, false, pid); // SYNCHRONIZE
                if (SafeWaitHandle.IsInvalid)
                {
                    Dispose();
                    throw new InvalidOperationException(Ui.T("Приложение закрыто или недоступно для захвата.", "The app is closed or unavailable for audio capture."));
                }
            }
        }

        [DllImport("kernel32.dll")]
        private static extern int GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        private static extern SafeWaitHandle OpenProcess(int access, bool inheritHandle, int processId);

        [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int ActivateAudioInterfaceAsync(
            string path, ref Guid iid, ref BlobVariant activation,
            ILoopbackActivationHandler handler, out IActivation operation);

        [StructLayout(LayoutKind.Sequential)]
        private struct BlobVariant
        {
            public ushort Type, Reserved1, Reserved2, Reserved3;
            public int Size;
            public IntPtr Data;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public ushort Tag, Channels;
            public uint Rate, BytesPerSecond;
            public ushort BlockAlign, Bits, Extra;
        }

        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivation
        {
            [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int mode, uint flags, long duration, long period, ref WaveFormat format, IntPtr session);
            void GetBufferSize();
            void GetStreamLatency();
            void GetCurrentPadding();
            void IsFormatSupported();
            void GetMixFormat();
            void GetDevicePeriod();
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            void Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, out IAudioCaptureClient capture);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out uint flags, IntPtr devicePos, IntPtr qpc);
            [PreserveSig] int ReleaseBuffer(int frames);
            [PreserveSig] int GetNextPacketSize(out int frames);
        }
    }
}
