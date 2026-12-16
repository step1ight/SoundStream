using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace SoundStream
{
    // mmdeviceapi.h. The endpoint pointers are borrowed LPCWSTRs, possibly
    // null when Windows loses the last default device. We never dereference them.
    [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged(IntPtr id, int state);
        [PreserveSig] int OnDeviceAdded(IntPtr id);
        [PreserveSig] int OnDeviceRemoved(IntPtr id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, IntPtr id);
        [PreserveSig] int OnPropertyValueChanged(IntPtr id, AudioPropertyKey key);
    }

    // Construct and dispose on the window's dispatcher. The COM callbacks may
    // run on arbitrary threads and must not wait, touch the UI or call MMDevice.
    internal sealed class DeviceWatcher : IDisposable
    {
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class Sink : IMMNotificationClient
        {
            public int Version;
            int Signal() { Interlocked.Increment(ref Version); return 0; }
            public int OnDeviceStateChanged(IntPtr id, int state) { return Signal(); }
            public int OnDeviceAdded(IntPtr id) { return Signal(); }
            public int OnDeviceRemoved(IntPtr id) { return Signal(); }
            public int OnDefaultDeviceChanged(int flow, int role, IntPtr id)
            {
                return role == (int)Role.Multimedia ? Signal() : 0;
            }
            public int OnPropertyValueChanged(IntPtr id, AudioPropertyKey key)
            {
                return key.IsDisplayName ? Signal() : 0;
            }
        }

        readonly Sink sink = new Sink();
        readonly Action changed;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background);
        MMDeviceEnumerator enumerator;
        IntPtr client;
        int observed, delivered;
        bool disposed;

        public DeviceWatcher(Action changed)
        {
            if (changed == null) throw new ArgumentNullException("changed");
            this.changed = changed;
            Subscribe();
            timer.Tick += Tick;
            timer.Start();
        }

        void Subscribe()
        {
            // IMMDeviceEnumerator does not AddRef the callback. Keep this exact
            // interface pointer alive through UnregisterEndpointNotificationCallback.
            IntPtr pointer = Marshal.GetComInterfaceForObject(sink, typeof(IMMNotificationClient));
            MMDeviceEnumerator source = null;
            try
            {
                source = new MMDeviceEnumerator();
                source.RegisterNotifications(pointer);
                enumerator = source;
                client = pointer;
            }
            catch (COMException) { } // Retry if the audio service is still starting.
            catch (UnauthorizedAccessException) { }
            finally
            {
                if (enumerator == null)
                {
                    if (source != null) source.Dispose();
                    Marshal.Release(pointer);
                }
            }
            timer.Interval = TimeSpan.FromMilliseconds(enumerator == null ? 3000 : 150);
        }

        void Tick(object sender, EventArgs args)
        {
            if (disposed) return;
            if (enumerator == null)
            {
                Subscribe();
                if (enumerator != null) changed();
                return;
            }
            // USB and Bluetooth changes often arrive in a burst. Wait for one
            // quiet tick, then request one snapshot. No device polls while idle.
            int version = Volatile.Read(ref sink.Version);
            if (version != observed) { observed = version; return; }
            if (version == delivered) return;
            delivered = version;
            changed();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            timer.Tick -= Tick;
            if (enumerator == null) return;
            try { enumerator.UnregisterNotifications(client); }
            catch (COMException) { }
            finally
            {
                enumerator.Dispose();
                enumerator = null;
                Marshal.Release(client);
                client = IntPtr.Zero;
            }
        }
    }
}
