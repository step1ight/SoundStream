using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SoundStream
{
    // Minimal Core Audio interop for Windows 10/11 x64. Keep native objects on the
    // thread that opened the endpoint, including service acquisition/release.
    internal enum DataFlow { Render, Capture, All }
    internal enum Role { Console, Multimedia, Communications }
    internal enum DeviceState { Active = 1 }
    internal enum AudioSessionState { Inactive, AudioSessionStateActive, Expired }
    internal enum AudioClientShareMode { Shared }
    [Flags] internal enum AudioClientStreamFlags { None = 0, Loopback = 0x20000, EventCallback = 0x40000 }
    [Flags] internal enum AudioClientBufferFlags { None = 0, Silent = 2 }
    internal enum WaveFormatEncoding { Pcm = 1, IeeeFloat = 3, Extensible = 0xfffe }

    [ComVisible(true), StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct AudioPropertyKey
    {
        public Guid Id;
        public int Index;
        internal static readonly Guid Device = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");
        internal static readonly Guid Adapter = new Guid("026e516e-b814-414b-83cd-856d6fef4822");
        internal bool IsDisplayName
        {
            get { return (Id == Device && (Index == 14 || Index == 2)) || (Id == Adapter && Index == 2); }
        }
    }

    internal class WaveFormat
    {
        internal readonly byte[] Descriptor;
        public readonly WaveFormatEncoding Encoding;
        public readonly int Channels, SampleRate, BitsPerSample, BlockAlign;

        protected WaveFormat(byte[] data)
        {
            Descriptor = data;
            Encoding = (WaveFormatEncoding)BitConverter.ToUInt16(data, 0);
            Channels = BitConverter.ToUInt16(data, 2);
            SampleRate = BitConverter.ToInt32(data, 4);
            BlockAlign = BitConverter.ToUInt16(data, 12);
            BitsPerSample = BitConverter.ToUInt16(data, 14);
            if (Channels < 1 || Channels > 64 || SampleRate <= 0 ||
                BlockAlign != Channels * ((BitsPerSample + 7) / 8))
                throw new NotSupportedException(Ui.T("Windows вернула неподдерживаемый формат звука.", "Windows returned an unsupported audio format."));
        }

        internal static WaveFormat CopyFrom(IntPtr ptr)
        {
            // Preserve all WAVEFORMATEX extension bytes, including speaker mask
            // and valid bits. WASAPI will receive the original mix format.
            byte[] data = new byte[18 + (ushort)Marshal.ReadInt16(ptr, 16)];
            Marshal.Copy(ptr, data, 0, data.Length);
            if (BitConverter.ToUInt16(data, 0) != (int)WaveFormatEncoding.Extensible)
                return new WaveFormat(data);
            if (data.Length < 40) throw new FormatException(Ui.T("Неверный размер WAVEFORMATEXTENSIBLE.", "Invalid WAVEFORMATEXTENSIBLE size."));
            return new WaveFormatExtensible(data);
        }
    }

    internal sealed class WaveFormatExtensible : WaveFormat
    {
        public readonly Guid SubFormat;
        internal WaveFormatExtensible(byte[] data) : base(data)
        {
            byte[] id = new byte[16];
            Array.Copy(data, 24, id, 0, 16);
            SubFormat = new Guid(id);
        }
    }

    internal sealed class MMDeviceEnumerator : IDisposable
    {
        NativeAudio.IEnumerator api = (NativeAudio.IEnumerator)new NativeAudio.Enumerator();

        internal void RegisterNotifications(IntPtr client) { api.RegisterEndpointNotificationCallback(client); }
        internal void UnregisterNotifications(IntPtr client) { api.UnregisterEndpointNotificationCallback(client); }

        public MMDevice GetDefaultAudioEndpoint(DataFlow flow, Role role)
        {
            NativeAudio.IDevice device;
            api.GetDefaultAudioEndpoint(flow, role, out device);
            return new MMDevice(device);
        }
        public MMDevice GetDevice(string id)
        {
            NativeAudio.IDevice device;
            api.GetDevice(id, out device);
            return new MMDevice(device);
        }
        public IEnumerable<MMDevice> EnumerateAudioEndPoints(DataFlow flow, DeviceState state)
        {
            NativeAudio.ICollection collection;
            api.EnumAudioEndpoints(flow, state, out collection);
            try
            {
                int count;
                collection.GetCount(out count);
                for (int i = 0; i < count; ++i)
                {
                    NativeAudio.IDevice device;
                    try { collection.Item(i, out device); }
                    catch (COMException) { continue; } // Unplugged during enumeration.
                    yield return new MMDevice(device);
                }
            }
            finally { NativeAudio.Release(ref collection); }
        }
        public void Dispose() { NativeAudio.Release(ref api); }
    }

    internal sealed class MMDevice : IDisposable
    {
        NativeAudio.IDevice api;
        NativeAudio.IStore store;
        AudioSessionManager sessions;

        internal MMDevice(NativeAudio.IDevice device) { api = device; }
        public string ID { get { string id; api.GetId(out id); return id; } }
        public DeviceState State { get { DeviceState s; api.GetState(out s); return s; } }
        public DataFlow DataFlow
        {
            get { DataFlow flow; ((NativeAudio.IEndpoint)api).GetDataFlow(out flow); return flow; }
        }
        public string FriendlyName
        {
            get { return ReadName(AudioPropertyKey.Device, 14); }
        }
        public string DeviceFriendlyName
        {
            get { return ReadName(AudioPropertyKey.Adapter, 2); }
        }
        public string Description { get { return ReadName(AudioPropertyKey.Device, 2); } }

        string ReadName(Guid key, int index)
        {
            var property = new AudioPropertyKey { Id = key, Index = index };
            NativeAudio.Variant value;
            try
            {
                if (store == null) api.OpenPropertyStore(0, out store);
                store.GetValue(ref property, out value);
            }
            catch (COMException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            try
            {
                string text = value.Type == 31 ? Marshal.PtrToStringUni(value.Text) : null;
                return String.IsNullOrWhiteSpace(text) ? null : text.Trim();
            }
            finally { NativeAudio.PropVariantClear(ref value); }
        }
        T Activate<T>() where T : class
        {
            Guid iid = typeof(T).GUID;
            object result;
            api.Activate(ref iid, 23, IntPtr.Zero, out result);
            return (T)result;
        }
        public AudioClient AudioClient { get { return new AudioClient(Activate<NativeAudio.IClient>()); } }
        public AudioSessionManager AudioSessionManager
        {
            get
            {
                if (sessions == null)
                    sessions = new AudioSessionManager(Activate<NativeAudio.ISessionManager>());
                return sessions;
            }
        }
        public void Dispose()
        {
            if (sessions != null) sessions.Dispose();
            NativeAudio.Release(ref store);
            NativeAudio.Release(ref api);
        }
    }

    internal sealed class AudioClient : IDisposable
    {
        NativeAudio.IClient api;
        AudioCaptureClient capture;
        AudioRenderClient render;
        internal AudioClient(NativeAudio.IClient client) { api = client; }
        public int CurrentPadding { get { int n; api.GetCurrentPadding(out n); return n; } }
        public int BufferSize { get { int n; api.GetBufferSize(out n); return n; } }
        public WaveFormat MixFormat
        {
            get
            {
                IntPtr data;
                api.GetMixFormat(out data);
                try { return WaveFormat.CopyFrom(data); }
                finally { Marshal.FreeCoTaskMem(data); }
            }
        }
        public void Initialize(AudioClientShareMode mode, AudioClientStreamFlags flags,
            long duration, long period, WaveFormat format, Guid session)
        {
            var handle = GCHandle.Alloc(format.Descriptor, GCHandleType.Pinned);
            try { api.Initialize(mode, flags, duration, period, handle.AddrOfPinnedObject(), ref session); }
            finally { handle.Free(); }
        }
        public void SetEventHandle(IntPtr handle) { api.SetEventHandle(handle); }
        public void Start() { api.Start(); }
        public void Stop() { api.Stop(); }
        T Service<T>() where T : class
        {
            Guid iid = typeof(T).GUID;
            object result;
            api.GetService(ref iid, out result);
            return (T)result;
        }
        public AudioCaptureClient AudioCaptureClient
        {
            get { return capture ?? (capture = new AudioCaptureClient(Service<NativeAudio.ICapture>())); }
        }
        public AudioRenderClient AudioRenderClient
        {
            get { return render ?? (render = new AudioRenderClient(Service<NativeAudio.IRender>())); }
        }
        public void Dispose()
        {
            if (capture != null) capture.Dispose();
            if (render != null) render.Dispose();
            NativeAudio.Release(ref api);
        }
    }

    internal sealed class AudioCaptureClient : IDisposable
    {
        NativeAudio.ICapture api;
        internal AudioCaptureClient(NativeAudio.ICapture service) { api = service; }
        public int GetNextPacketSize() { int n; api.GetNextPacketSize(out n); return n; }
        public IntPtr GetBuffer(out int frames, out AudioClientBufferFlags flags)
        {
            IntPtr data;
            api.GetBuffer(out data, out frames, out flags, IntPtr.Zero, IntPtr.Zero);
            return data;
        }
        public void ReleaseBuffer(int frames) { api.ReleaseBuffer(frames); }
        public void Dispose() { NativeAudio.Release(ref api); }
    }

    internal sealed class AudioRenderClient : IDisposable
    {
        NativeAudio.IRender api;
        internal AudioRenderClient(NativeAudio.IRender service) { api = service; }
        public IntPtr GetBuffer(int frames) { IntPtr data; api.GetBuffer(frames, out data); return data; }
        public void ReleaseBuffer(int frames, AudioClientBufferFlags flags) { api.ReleaseBuffer(frames, flags); }
        public void Dispose() { NativeAudio.Release(ref api); }
    }

    // The device owns one session snapshot per scan. Read only the state and
    // process ID, never session display names or window titles.
    internal sealed class AudioSessionManager : IDisposable
    {
        NativeAudio.ISessionManager api;
        NativeAudio.ISessions snapshot;
        internal AudioSessionManager(NativeAudio.ISessionManager manager) { api = manager; }
        public AudioSessionManager Sessions
        {
            get
            {
                if (snapshot == null) api.GetSessionEnumerator(out snapshot);
                return this;
            }
        }
        public int Count { get { int n; snapshot.GetCount(out n); return n; } }
        public AudioSession this[int index]
        {
            get
            {
                object session;
                snapshot.GetSession(index, out session);
                return new AudioSession((NativeAudio.ISessionControl)session);
            }
        }
        public void Dispose()
        {
            NativeAudio.Release(ref snapshot);
            NativeAudio.Release(ref api);
        }
    }

    internal sealed class AudioSession : IDisposable
    {
        NativeAudio.ISessionControl api;
        internal AudioSession(NativeAudio.ISessionControl session) { api = session; }
        public AudioSessionState State { get { AudioSessionState s; api.GetState(out s); return s; } }
        public uint GetProcessID { get { uint pid; api.GetProcessId(out pid); return pid; } }
        public bool IsSystemSoundsSession
        {
            get
            {
                int result = api.IsSystemSoundsSession();
                if (result < 0) Marshal.ThrowExceptionForHR(result);
                return result == 0;
            }
        }
        public void Dispose() { NativeAudio.Release(ref api); }
    }

    // COM declarations follow mmdeviceapi.h, audioclient.h, audiopolicy.h and
    // propsys.h. Unused vtable members retain their positions. HRESULT failures
    // become exceptions automatically except for S_OK/S_FALSE distinctions.
    internal static class NativeAudio
    {
        internal static void Release<T>(ref T instance) where T : class
        {
            T value = instance;
            instance = null;
            if (value != null) Marshal.ReleaseComObject(value);
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct Variant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Text;
        }
        [DllImport("ole32.dll", ExactSpelling = true)]
        internal static extern int PropVariantClear(ref Variant value);

        [ComImport, Guid("bcde0395-e52f-467c-8e3d-c4579291692e")]
        internal class Enumerator { }

        [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IEnumerator
        {
            void EnumAudioEndpoints(DataFlow flow, DeviceState state, out ICollection devices);
            void GetDefaultAudioEndpoint(DataFlow flow, Role role, out IDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
            void RegisterEndpointNotificationCallback(IntPtr client);
            void UnregisterEndpointNotificationCallback(IntPtr client);
        }
        [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICollection
        {
            void GetCount(out int count);
            void Item(int index, out IDevice device);
        }
        [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IDevice
        {
            void Activate(ref Guid iid, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object service);
            void OpenPropertyStore(int mode, out IStore store);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            void GetState(out DeviceState state);
        }
        [ComImport, Guid("1be09788-6894-4089-8586-9a2a6c265ac5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IEndpoint { void GetDataFlow(out DataFlow flow); }
        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IStore
        {
            void GetCount(out int count);
            void GetAt(int index, out AudioPropertyKey key);
            void GetValue(ref AudioPropertyKey key, out Variant value);
        }
        [ComImport, Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IClient
        {
            void Initialize(AudioClientShareMode mode, AudioClientStreamFlags flags, long duration,
                long period, IntPtr format, ref Guid session);
            void GetBufferSize(out int frames);
            void GetStreamLatency(out long latency);
            void GetCurrentPadding(out int frames);
            void IsFormatSupported(AudioClientShareMode mode, IntPtr format, IntPtr closest);
            void GetMixFormat(out IntPtr data);
            void GetDevicePeriod(out long normal, out long minimum);
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }
        [ComImport, Guid("c8adbd64-e71e-48a0-a4de-185c395cd317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICapture
        {
            void GetBuffer(out IntPtr data, out int frames, out AudioClientBufferFlags flags, IntPtr position, IntPtr time);
            void ReleaseBuffer(int frames);
            void GetNextPacketSize(out int frames);
        }
        [ComImport, Guid("f294acfc-3146-4483-a7bf-addca7c260e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IRender
        {
            void GetBuffer(int frames, out IntPtr data);
            void ReleaseBuffer(int frames, AudioClientBufferFlags flags);
        }
        [ComImport, Guid("77aa99a0-1bd6-484f-8bc7-2c654c9a9b6f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISessionManager
        {
            void GetAudioSessionControl(IntPtr session, int flags, out IntPtr control);
            void GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume);
            void GetSessionEnumerator(out ISessions sessions);
        }
        [ComImport, Guid("e2f5bb11-0570-40ca-acdd-3aa01277dee8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISessions
        {
            void GetCount(out int count);
            void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }
        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISessionControl
        {
            void GetState(out AudioSessionState state);
            void GetDisplayName(out IntPtr value);
            void SetDisplayName(IntPtr value, IntPtr context);
            void GetIconPath(out IntPtr path);
            void SetIconPath(IntPtr path, IntPtr context);
            void GetGroupingParam(out Guid value);
            void SetGroupingParam(ref Guid value, IntPtr context);
            void RegisterAudioSessionNotification(IntPtr callback);
            void UnregisterAudioSessionNotification(IntPtr callback);
            void GetSessionIdentifier(out IntPtr id);
            void GetSessionInstanceIdentifier(out IntPtr id);
            void GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSoundsSession();
        }
    }
}
