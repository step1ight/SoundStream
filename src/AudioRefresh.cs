using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;

namespace SoundStream
{
    // Called only during explicit effect setup / removal, never by device
    // notifications, a normal app launch, or the installer file copy.
    internal static class AudioRefresh
    {
        const string Service="Audiosrv";
        [StructLayout(LayoutKind.Sequential)] struct Status {
            public uint Type, State, Accepted, Win32Error, SpecificError, Checkpoint, Hint;
        }
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr OpenSCManager(string host,string db,uint access);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr OpenService(IntPtr manager,string name,uint access);
        [DllImport("advapi32.dll",SetLastError=true)]
        static extern bool ControlService(IntPtr service,uint command,out Status status);
        [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr handle);

        public static void Check()
        {
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException(Ui.T("Для подключения эффекта нужны права администратора.", "You need administrator rights to connect the effect."));
            using(var service=new ServiceController(Service)) {
                if(service.Status!=ServiceControllerStatus.Running)
                    throw new InvalidOperationException(Ui.T(
                        "Служба Windows Audio недоступна. Проверь звук и повтори настройку.",
                        "Windows Audio is unavailable. Check your sound settings and try again."));
                var dependents=service.DependentServices;
                try {
                    if(dependents.Any(d=>d.Status!=ServiceControllerStatus.Stopped))
                        throw new InvalidOperationException(Ui.T("Другая служба использует Windows Audio. Повтори настройку позже.", "Another service is using Windows Audio. Try again later."));
                } finally {foreach(var d in dependents) d.Dispose();}
            }
        }

        public static void Restart()
        {
            Check();
            using(var service=new ServiceController(Service)) {
                // A direct STOP request is rejected if a new dependent starts.
                // ServiceController.Stop would recursively stop dependents.
                IntPtr manager=OpenSCManager(null,null,1);
                if(manager==IntPtr.Zero) throw new Win32Exception();
                try {
                    IntPtr handle=OpenService(manager,Service,0x20);
                    if(handle==IntPtr.Zero) throw new Win32Exception();
                    try {
                        Status status;
                        if(!ControlService(handle,1,out status))throw new Win32Exception();
                    } finally {CloseServiceHandle(handle);}
                } finally {CloseServiceHandle(manager);}
                EnsureStarted(service);
            }
        }
        static void EnsureStarted(ServiceController service)
        {
            Exception last=null;
            for(int i=0;i<100;++i) {
                Thread.Sleep(180);
                try {
                    service.Refresh();
                    if (service.Status==ServiceControllerStatus.Running) return;
                    if (service.Status==ServiceControllerStatus.Stopped) service.Start();
                } catch (Exception ex) { last=ex; }
            }
            throw new InvalidOperationException(Ui.T("Не удалось запустить Windows Audio. Перезагрузи компьютер.", "Windows Audio could not start. Restart your PC."),last);
        }

        internal static void Apply(Action change,Action restart,Func<bool> opens,Action rollback)
        {
            change();
            try {
                restart();
                if (opens()) return;
                throw new InvalidOperationException(Ui.T("Windows не открыла микрофон после подключения.", "Windows could not open the microphone after connecting the effect."));
            } catch(Exception error) {
                try { rollback(); restart(); }
                catch(Exception recovery) {
                    throw new InvalidOperationException(error.Message+Ui.T(" Не удалось завершить восстановление. ", " Recovery failed. ")+recovery.Message);
                }
                throw new InvalidOperationException(error.Message+Ui.T(" Привязка SoundStream снята. ", " SoundStream has been disconnected from the microphone. ")+(opens()?
                    Ui.T("Обычный микрофон доступен.", "You can use the microphone normally."):Ui.T("Проверь, подключён ли микрофон.", "Check that the microphone is connected.")));
            }
        }

        // A bad audio effect can fail before the first capture buffer.
        // Querying the format exercises creation of the actual Windows graph
        // without capturing any voice or opening a render endpoint.
        public static bool CanOpen(Guid id)
        {
            for(int i=0;i<8;i++) {
                Thread.Sleep(300);
                try {
                    var match=Devices.ScanAudio().Mics.FirstOrDefault(x=>x.Id.EndsWith(id.ToString("B"),StringComparison.OrdinalIgnoreCase));
                    if(match==null) continue;
                    using(var devices=new MMDeviceEnumerator())
                    using(var device=devices.GetDevice(match.Id))
                    using(var input=device.AudioClient) {
                        if(input.MixFormat.SampleRate>0) return true;
                    }
                } catch (COMException) { }
                catch (UnauthorizedAccessException) {return false;}
                catch (InvalidOperationException) { }
            }
            return false;
        }
    }
}
