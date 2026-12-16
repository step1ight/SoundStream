using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Reflection;
using System.ComponentModel;
using System.Collections.Generic;
using Microsoft.Win32;

namespace SoundStream
{
    // One COM class per capture endpoint. No user-supplied DLL or path is accepted.
    internal sealed class DirectSetup
    {
        static readonly string BaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"SoundStream Audio");
        const string Capture = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\";
        const string Classes = @"SOFTWARE\Classes\CLSID\";
        const string Effects = @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\";
        internal const string Fx = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},";
        internal const string Modes = "{d3993a3f-99c2-4402-b5ec-a92a0367664b},";
        internal const string Disabled = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";
        static readonly string[] Supported = {
            "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}", // default
            "{98951333-B9CD-48B1-A0A3-FF40682D73F7}", // communications
            "{FC1CFC9B-B9D6-4CFA-B5E0-4BB2166878B2}"  // speech
        };
        public readonly string Id, AudioPath, DllPath, DataDir;
        internal readonly string ClassId;
        readonly string device, server, registration;

        public DirectSetup(Guid guid) : this(guid,BaseDir) { }
        internal DirectSetup(Guid guid, string folder)
        {
            Id = guid.ToString("N").ToUpperInvariant();
            DllPath = Path.Combine(folder,"SoundStream-"+Id+".dll");
            DataDir = Path.Combine(folder,"Data-"+Id);
            AudioPath = Path.Combine(DataDir,"audio.bin");
            device = Capture+guid.ToString("B");
            using (var sha=SHA256.Create()) {
                var bytes=sha.ComputeHash(guid.ToByteArray()).Take(8).ToArray();
                bytes[0]=(byte)(0x80 | (bytes[0]&63));
                ClassId=new Guid(0x5af363ca,unchecked((short)0xa7d1),0x467c,bytes).ToString("B").ToUpperInvariant();
            }
            server = Classes+ClassId+@"\InprocServer32";
            registration = Effects+ClassId;
        }
        public static DirectSetup From(Device d)
        {
            Guid guid;
            if (d == null || String.IsNullOrEmpty(d.Id) || !d.Id.StartsWith("{0.0.1.",StringComparison.Ordinal) ||
                !Guid.TryParse(d.Id.Substring(d.Id.LastIndexOf('{')),out guid)) return null;
            return new DirectSetup(guid);
        }
        static bool Same(object a, string b) { return String.Equals(a as string,b,StringComparison.OrdinalIgnoreCase); }
        // A processing-mode list describes formats. Only a CLSID binds an effect.
        // Endpoint rebuilds may discard one without discarding the other.
        internal static bool Compatible(object modes)
        {
            if (modes==null) return true;
            var list=modes as string[];
            if (list==null || list.Length==0) return false;
            return list.Contains(Supported[0],StringComparer.OrdinalIgnoreCase) &&
                list.All(value=>Supported.Contains(value,StringComparer.OrdinalIgnoreCase));
        }
        internal int Slot(Func<string,object> read)
        {
            foreach (int i in new[]{6,5}) if (Same(read(Fx+i),ClassId)) return i;
            if (read(Fx+1)!=null || read(Fx+2)!=null) return 0;
            foreach (int i in new[]{6,5})
                if (read(Fx+i)==null && read(Fx+(i+8))==null && Compatible(read(Modes+i))) return i;
            return 0;
        }
        public bool Registered()
        {
            return Same(Value(server,""),DllPath) && Same(Value(registration,"FriendlyName"),"SoundStream") &&
                Same(Value(registration,"SoundStreamEndpoint"),Id);
        }

        static object Value(string key,string name)
        {
            using(var k=Registry.LocalMachine.OpenSubKey(key)) return k==null ? null : k.GetValue(name);
        }
        internal static bool LegacyImage(byte[] data)
        {
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","")=="9C7DF653294E5CEB5FCDDDBB83B6FA67E4E352AB615D3A8928E27743BBE87477";
        }
        static bool ProductImage(string path)
        {
            byte[] data=File.ReadAllBytes(path);
            return LegacyImage(data) || data.SequenceEqual(Program.Resource("SoundStream.dll"));
        }
        public bool Configured()
        {
            try {
                if (!File.Exists(AudioPath) || !File.Exists(DllPath) || !File.ReadAllBytes(DllPath).SequenceEqual(Program.Resource("SoundStream.dll")) || !Same(Value(server,""),DllPath) ||
                    !Same(Value(registration,"FriendlyName"),"SoundStream")) return false;
                using(var fx=Registry.LocalMachine.OpenSubKey(device+@"\FxProperties"))
                    return fx!=null && new[]{6,5}.Any(i=>Same(fx.GetValue(Fx+i),ClassId) &&
                        fx.GetValue(Modes+i)!=null && Compatible(fx.GetValue(Modes+i)));
            } catch { return false; }
        }

        int VerifySlot(RegistryKey fx)
        {
            if ((fx!=null && Convert.ToInt32(fx.GetValue(Disabled,0))!=0) ||
                Convert.ToInt32(Value(device+@"\Properties",Disabled))!=0)
                throw new InvalidOperationException(Ui.T(
                    "Включи «Улучшения звука» для этого микрофона в Windows и повтори подключение.",
                    "Turn on Audio enhancements for this microphone in Windows and try again."));
            int slot=fx==null ? 6 : Slot(fx.GetValue);
            if (slot==0) throw new InvalidOperationException(Ui.T(
                "Обе позиции обработки заняты или несовместимы с SoundStream. Выбери другой вход в разделе «Голос». Настройки других эффектов сохранены.",
                "Both effect slots are in use or incompatible with SoundStream. Select a different input under Voice. Other effects are unchanged."));
            return slot;
        }

        public void Request(bool remove)
        {
            // Check obvious conflicts before prompting for elevation. Recheck under the write handle.
            if(!remove) using(var fx=Registry.LocalMachine.OpenSubKey(device+@"\FxProperties")) VerifySlot(fx);
            var info = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                (remove ? "--detach " : "--attach ") + Id + " " + WindowsIdentity.GetCurrent().User.Value) { UseShellExecute=true, Verb="runas", WorkingDirectory=Environment.SystemDirectory };
            try {
                using (var p = Process.Start(info)) { p.WaitForExit(); if (p.ExitCode != 0) throw new InvalidOperationException(Ui.T(
                    "Подключение не изменено. Проверь сообщение Windows и повтори попытку.",
                    "The connection is unchanged. Check the message from Windows and try again.")); }
            } catch (Win32Exception ex) {
                if (ex.NativeErrorCode==1223) throw new OperationCanceledException();
                throw;
            }
        }

        RegistryKey OpenEffects(bool create)
        {
            const RegistryRights rights=RegistryRights.QueryValues | RegistryRights.SetValue;
            const RegistryKeyPermissionCheck access=RegistryKeyPermissionCheck.ReadWriteSubTree;
            using (var endpoint=Registry.LocalMachine.OpenSubKey(device)) {
                if (endpoint==null) {
                    if (create) throw new InvalidOperationException(Ui.T("Windows не видит выбранный микрофон. Обнови список устройств.", "Windows can't find the selected microphone. Refresh the device list."));
                    return null;
                }
                using (var existing=endpoint.OpenSubKey("FxProperties")) {
                    if (existing!=null) return Registry.LocalMachine.OpenSubKey(device+@"\FxProperties",access,rights);
                }
            }
            if (!create) return null;
            using (var parent=Registry.LocalMachine.OpenSubKey(device,access,RegistryRights.CreateSubKey))
                return parent.CreateSubKey("FxProperties",access);
        }

        void Register()
        {
            using(var k=Registry.LocalMachine.CreateSubKey(server)) {
                k.SetValue("",DllPath);
                k.SetValue("ThreadingModel","Both");
            }
            using(var k=Registry.LocalMachine.CreateSubKey(registration)) {
                k.SetValue("FriendlyName","SoundStream");
                k.SetValue("Copyright","SoundStream");
                k.SetValue("SoundStreamEndpoint",Id);
                k.SetValue("Flags",15);
                k.SetValue("MinorVersion",0);
                foreach(var name in new[]{"MajorVersion","MinInputConnections","MinOutputConnections",
                                        "MaxInputConnections","MaxOutputConnections","NumAPOInterfaces"}) k.SetValue(name,1);
                k.SetValue("MaxInstances",-1,RegistryValueKind.DWord);
                k.SetValue("APOInterface0","{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}");
            }
        }
        void Unregister()
        {
            if (Same(Value(registration,"FriendlyName"),"SoundStream"))
                Registry.LocalMachine.DeleteSubKey(registration,false);
            if (Same(Value(server,""),DllPath)) {
                Registry.LocalMachine.DeleteSubKey(server,false);
                bool empty;
                using(var cls=Registry.LocalMachine.OpenSubKey(Classes+ClassId))
                    empty=cls!=null && cls.ValueCount==0 && cls.SubKeyCount==0;
                if (empty) Registry.LocalMachine.DeleteSubKey(Classes+ClassId,false);
            }
        }
        static bool OurModes(object v) { return v is string[] && ((string[])v).SequenceEqual(Supported); }

        internal bool Bind(Func<string,object> read,Action<string,object> write,int slot)
        {
            if ((slot!=5 && slot!=6) || Slot(read)!=slot || read(Fx+slot)!=null || read(Fx+(slot+8))!=null)
                throw new InvalidOperationException(Ui.T("Позиция эффекта занята. Изменения отменены.", "The effect slot is in use. No changes were made."));
            var modes=read(Modes+slot);
            if(!Compatible(modes)) throw new InvalidOperationException(Ui.T("Изменились режимы обработки устройства.", "The device's audio processing modes have changed."));
            bool added=modes==null;
            if (added) write(Modes+slot,Supported.ToArray());
            try {
                if(read(Fx+slot)!=null || read(Fx+(slot+8))!=null || !Compatible(read(Modes+slot)) || read(Modes+slot)==null)
                    throw new InvalidOperationException(Ui.T("Конфигурация микрофона изменилась. Повтори попытку.", "The microphone settings have changed. Try again."));
                write(Fx+slot,ClassId);
                if (!Same(read(Fx+slot),ClassId))
                    throw new InvalidOperationException(Ui.T("Windows не сохранила привязку эффекта.", "Windows could not save the effect connection."));
                return added;
            } catch {
                if (added && read(Fx+slot)==null && read(Fx+(slot+8))==null && OurModes(read(Modes+slot))) write(Modes+slot,null);
                throw;
            }
        }
        internal void Unbind(Func<string,object> read,Action<string,object> write,int createdModes)
        {
            foreach(var slot in new[]{6,5}) {
                if (Same(read(Fx+slot),ClassId)) write(Fx+slot,null);
                if ((createdModes & (1<<slot))!=0 && read(Fx+slot)==null && read(Fx+(slot+8))==null &&
                    OurModes(read(Modes+slot))) write(Modes+slot,null);
            }
        }
        bool Bound()
        {
            using(var root=Registry.LocalMachine.OpenSubKey(device+@"\FxProperties"))
                return root!=null && (Same(root.GetValue(Fx+6),ClassId) || Same(root.GetValue(Fx+5),ClassId));
        }
        public void Change(bool remove,SecurityIdentifier owner)
        {
            bool first;
            using(var guard=new System.Threading.Mutex(false,@"Global\SoundStream.AudioSetup.5AF363CA",out first)) {
                if(!first) throw new InvalidOperationException(Ui.T("Настройка аудио уже выполняется.", "Audio setup is already in progress."));
                bool reload=Bound();
                if(remove) {
                    if(reload) AudioRefresh.Check();
                    Configure(true,owner);
                    if(reload) AudioRefresh.Restart();
                    Files(true,owner);
                    return;
                }
                AudioRefresh.Check();
                Guid id=Guid.ParseExact(Id,"N");
                if(!Devices.ScanAudio().Mics.Any(d=>d.Id.EndsWith(id.ToString("B"),StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(Ui.T("Микрофон отключён. Обнови список устройств.", "The microphone is disconnected. Refresh the device list."));
                AudioRefresh.Apply(()=>Configure(false,owner),AudioRefresh.Restart,()=>AudioRefresh.CanOpen(id),()=>Configure(true,owner));
            }
        }

        void Configure(bool remove,SecurityIdentifier owner)
        {
            if (!owner.IsAccountSid()) throw new ArgumentException(Ui.T("Неверная учётная запись.", "Invalid user account."));
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException(Ui.T("Для подключения эффекта нужны права администратора.", "You need administrator rights to connect the effect."));
            object path=Value(server,""), name=Value(registration,"FriendlyName");
            if ((path!=null && !Same(path,DllPath)) || (name!=null && !Same(name,"SoundStream")))
                throw new InvalidOperationException(Ui.T("Класс эффекта уже занят. Изменения отменены.", "Another effect uses this class ID. No changes were made."));
            if (Directory.Exists(BaseDir)) CheckPath(BaseDir);
            if (Directory.Exists(DataDir)) CheckPath(DataDir);
            if (remove && path==null && name==null && (!File.Exists(DllPath) ||
                !ProductImage(DllPath))) return;
            using(var fx=OpenEffects(!remove)) {
                Action<string,object> write=(key,value)=>{
                    if(value==null) fx.DeleteValue(key,false);
                    else fx.SetValue(key,value, value is string[] ? RegistryValueKind.MultiString : RegistryValueKind.String);
                };
                int created=Convert.ToInt32(Value(registration,"SoundStreamCreatedModes"));
                if(remove) {
                    if (fx!=null) Unbind(fx.GetValue,write,created);
                    Unregister();
                    Files(true,owner);
                    return;
                }
                if (fx==null) throw new InvalidOperationException(Ui.T("Windows запретила запись параметров эффекта.", "Windows denied permission to save the effect settings."));
                int slot=VerifySlot(fx);
                bool bound=Same(fx.GetValue(Fx+slot),ClassId);
                bool hadDll=File.Exists(DllPath), hadBuffer=File.Exists(AudioPath);
                try {
                    Files(false,owner);
                    Register();
                    if(!bound) {
                        bool added=Bind(fx.GetValue,write,slot);
                        if(added) {
                            try {
                                using(var k=Registry.LocalMachine.OpenSubKey(registration,true))
                                    k.SetValue("SoundStreamCreatedModes",created | (1<<slot));
                            } catch {
                                Unbind(fx.GetValue,write,1<<slot);
                                throw;
                            }
                        }
                    } else if (fx.GetValue(Modes+slot)==null) {
                        using(var k=Registry.LocalMachine.OpenSubKey(registration,true))
                            k.SetValue("SoundStreamCreatedModes",created | (1<<slot));
                        write(Modes+slot,Supported.ToArray());
                    }
                } catch {
                    if(!bound && path==null && name==null) Unregister();
                    if(!hadDll && Directory.Exists(BaseDir)) { CheckPath(BaseDir); TryDelete(DllPath); }
                    if(!hadBuffer && Directory.Exists(DataDir)) { CheckPath(DataDir); TryDelete(AudioPath); }
                    throw;
                }
            }
        }
        static IEnumerable<Guid> RegisteredDevices()
        {
            using(var root=Registry.LocalMachine.OpenSubKey(Effects.TrimEnd('\\'))) {
                if(root!=null) foreach(string cls in root.GetSubKeyNames()) {
                    if(!cls.StartsWith("{5AF363CA-A7D1-467C-",StringComparison.OrdinalIgnoreCase)) continue;
                    Guid id;
                    if(Guid.TryParseExact(Value(Effects+cls,"SoundStreamEndpoint") as string,"N",out id) &&
                       Same(cls,new DirectSetup(id).ClassId)) yield return id;
                }
            }
            if(!Directory.Exists(BaseDir)) yield break;
            CheckPath(BaseDir);
            foreach(string dll in Directory.GetFiles(BaseDir,"SoundStream-*.dll")) {
                Guid id;
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(dll).Substring("SoundStream-".Length),"N",out id)) {
                    CheckPath(dll);
                    var item=new DirectSetup(id);
                    if (Same(Value(item.server,""),item.DllPath) || ProductImage(dll))
                        yield return id;
                }
            }
        }
        public static bool HasInstalledEffects() { return RegisteredDevices().Any(); }
        public static void UninstallAll()
        {
            var devices=RegisteredDevices().Distinct().Select(id=>new DirectSetup(id)).ToList();
            bool reload=devices.Any(x=>x.Bound());
            if(reload) AudioRefresh.Check();
            var owner=WindowsIdentity.GetCurrent().User;
            foreach(var device in devices) device.Configure(true,owner);
            if(reload) AudioRefresh.Restart();
            foreach(var device in devices) device.Files(true,owner);
            if (Directory.Exists(BaseDir)) {
                CheckPath(BaseDir);
                try {Directory.Delete(BaseDir,false);} catch (IOException) { }
            }
            if (HasInstalledEffects()) throw new IOException(Ui.T(
                "Эффект отключён. Windows ещё использует его файлы. Перезагрузи компьютер и повтори удаление.",
                "The effect is disconnected. Windows is still using its files. Restart your PC and try uninstalling again."));
        }

        static void CheckPath(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(Ui.T(
                    "Путь к эффекту должен быть обычной папкой или файлом без перенаправления.",
                    "The effect path must point directly to a regular file or folder."));
        }
        static void WriteNew(string path,byte[] bytes)
        {
            using (var stream = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { stream.Write(bytes,0,bytes.Length); stream.Flush(true); }
        }

        internal void Files(bool remove,SecurityIdentifier owner)
        {
            if(!owner.IsAccountSid()) throw new ArgumentException(Ui.T("Неверная учётная запись.", "Invalid user account."));
            string folder = Path.GetDirectoryName(DllPath);
            if (Directory.Exists(folder)) CheckPath(folder);
            if (Directory.Exists(DataDir)) CheckPath(DataDir);
            if(!remove) {
                Directory.CreateDirectory(folder);
                CheckPath(folder);
                var dll = Program.Resource("SoundStream.dll");
                if (!File.Exists(DllPath)) WriteNew(DllPath,dll);
                else {
                    CheckPath(DllPath);
                    var previous=File.ReadAllBytes(DllPath);
                    if (!previous.SequenceEqual(dll)) {
                        if (!LegacyImage(previous)) throw new IOException(Ui.T("Файл эффекта изменён. Автоматическая замена отменена.", "The effect file has changed. Automatic replacement was canceled."));
                        string temp=DllPath+"."+Guid.NewGuid().ToString("N")+".tmp";
                        try {
                            WriteNew(temp,dll);
                            CheckPath(DllPath);
                            if (!LegacyImage(File.ReadAllBytes(DllPath))) throw new IOException(Ui.T("Файл эффекта изменился.", "The effect file has changed."));
                            File.Replace(temp,DllPath,null);
                        } finally { TryDelete(temp); }
                    }
                }
                Directory.CreateDirectory(DataDir);
                CheckPath(DataDir);
                if (!File.Exists(AudioPath)) WriteNew(AudioPath,new byte[DirectBus.Size]);
                CheckPath(AudioPath);
                if (new FileInfo(AudioPath).Length != DirectBus.Size) throw new IOException(Ui.T("Повреждён буфер эффекта.", "The audio effect buffer is damaged."));
                var acl = new FileSecurity();
                acl.SetAccessRuleProtection(true,false);
                foreach(var who in new [] {WellKnownSidType.BuiltinAdministratorsSid,WellKnownSidType.LocalSystemSid})
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who,null),FileSystemRights.FullControl,AccessControlType.Allow));
                // Only this data file is writable. The plugin DLL stays in Program Files.
                foreach (var sid in new[] { owner, new SecurityIdentifier(WellKnownSidType.LocalServiceSid,null) }) {
                    acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.Read | FileSystemRights.Write,AccessControlType.Allow));
                }
                File.SetAccessControl(AudioPath,acl);
            }

            if(remove) {
                if (File.Exists(DllPath)) {
                    CheckPath(DllPath);
                    if (ProductImage(DllPath)) TryDelete(DllPath);
                }
                if (File.Exists(AudioPath)) { CheckPath(AudioPath); if (new FileInfo(AudioPath).Length==DirectBus.Size) TryDelete(AudioPath); }
                try { Directory.Delete(DataDir,false); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

    }
}
