using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("SoundStream Setup")]
[assembly: AssemblyProduct("SoundStream")]
[assembly: AssemblyCopyright("Copyright © 2026 step1ight")]
[assembly: AssemblyVersion("1.6.0.0")]
[assembly: AssemblyFileVersion("1.6.0.0")]

namespace SoundStream
{
    internal static class Program
    {
        const string Product = "SoundStream";
        const string Filename = "SoundStream.exe";
        const string Entry = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SoundStream";
        const string Marker = "427C4519DD9845FA9F3C67836F900DEE";
        static SetupError Busy { get { return new SetupError("SoundStream уже устанавливается или удаляется.",
            "Another SoundStream installation or removal is in progress.",6); } }
        const string DesktopMutex = @"Local\SoundStream.Desktop.17D9F58F";
        static SetupError RunningError { get { return new SetupError(
            "SoundStream открыт. Закрой его, в том числе в области уведомлений, и нажми «Обновить».",
            "SoundStream is running. Quit it from the system tray, then click Update.",4); } }
        internal static string CloseForUpdate { get { return RunningError.Message; } }
        const string Release = "1.6.0.0";

        // Keep both messages so a failed step can be translated on the spot.
        sealed class SetupError : IOException
        {
            readonly string ru, en;
            public readonly int ExitCode;
            public SetupError(string ru, string en, int exitCode = 1)
            { this.ru = ru; this.en = en; ExitCode = exitCode; }
            public override string Message { get { return Ui.T(ru,en); } }
        }

        internal static string ErrorText(Exception error)
        {
            if (error is UnauthorizedAccessException)
                return Ui.T("Нет доступа к файлу или папке. Проверь права доступа.",
                            "Access denied. Check your permissions for the file or folder.");
            if (error.HResult == unchecked((int)0x80070020) || error.HResult == unchecked((int)0x80070021))
                return Ui.T("Файл занят. Закрой программы, которые его используют, и повтори попытку.",
                            "The file is in use. Close any apps using it and try again.");
            if (error.HResult == unchecked((int)0x80070070))
                return Ui.T("На диске недостаточно места. Освободи место и повтори попытку.",
                            "The drive is full. Free up some space and try again.");
            return error.Message;
        }

        // Digests of the previous packages. No code or assembly metadata
        // from the installed application or uninstaller is loaded.
        sealed class Package
        {
            public readonly string Version, App, Setup;
            public Package(string version, string app, string setup)
            { Version = version; App = app; Setup = setup; }
        }
        static readonly Package[] Previous = {
            new Package("1.0.0",
                "299E148225FA9FB17CA0416507839DD839848579E9A9328F006A239951E70E72",
                "CFEE2289DE249AC4D171005650E6D12CCD193615343CA122C345B587F7B387AE"),
            new Package("1.1.0",
                "3EB26F4F3451B4880031C9D5804C074D9E67AB5B409196F4522B48A1F82F9EE4",
                "3838217C76DB2678F62B7A1D9F6B8DD1A687FDD645D10B689E198CA4E119F4A8"),
            new Package("1.1.1",
                "321CE68EEFC0BEBB890AB2F2C6E97FE975407E7DC7C9BC830EFFCF2FE336C90E",
                "65998627DF186EF02E3BC6A07921853B57BD4397199B3861C1221EAB1B35E2F8"),
            new Package("1.2.0",
                "7134F42DE788ABF391950C4C652A6DD78D6F8072075E044494A216DCF89C7135",
                "8C353652512D447DEA8AEAF985D41B80F643B4BE89C3903033C588E17ED8A085"),
            new Package("1.3.0",
                "EDCE10C428BE118C9141B0156CBF5AF336DCFF992ED75B913CE72D800FF254F1",
                "2C0A8DD27129E07C293737BA72A51B8916416927A9420C5A47871A61862DC0D8"),
            new Package("1.4.0",
                "921304758BC79102232AE0E0212311A6A8D602EF20A2622F941EB7E32FCAF170",
                "F5F0E03AC7A19A9BCE6E98F61E25480955EC6088F80AF14E805606505A9B7029"),
            new Package("1.4.1",
                "C08A30103C7200712EE67FD5A376A6C6AE520C59489FEBC2EC08CA03245427C8",
                "2CE3B8125B9F4A1FFF6CA0D4529EA10FF624618D433E7B6526D38D0D0F090D86"),
            new Package("1.4.2",
                "93C19A0E628B18E5DAA55CF20575E5DCDDBC8ADF8839BF9635B237BD34902E48",
                "E11524BC0F80823899466151203D483A0842FDCBCEA3C71DA98673E608239A98"),
            new Package("1.5.0",
                "1B903F62A20A6BC7BD8171BFA5BBA31812668EDFD6841EC8CCB01396974A1E64",
                "0F85FDEE4D3E21C54EF963AEF097EEFF4CEB626053989AACB347DD06B927F8E4")
        };
        static Package PreviousPackage(string version)
        {
            return Array.Find(Previous,p => p.Version == version || p.Version + ".0" == version);
        }
        static readonly string Self = Assembly.GetExecutingAssembly().Location;
        static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        static readonly string Programs86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        internal static readonly string DefaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs",Product);
        static readonly string Shortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),"SoundStream.lnk");

        public static byte[] Resource(string name)
        {
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream(name))
            using (var data = new MemoryStream())
            {
                if (stream == null) throw new SetupError("В установщике отсутствует " + name + ".",
                    "The installer is missing " + name + ".");
                stream.CopyTo(data);
                return data.ToArray();
            }
        }

        static bool Admin()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Ui.Load();
            if (args.Length == 1 && args[0] == "--update-installed") return UpdateInstalled();
            if (args.Length == 2 && args[0] == "--update-from-app")
            {
                int pid;
                if (!Int32.TryParse(args[1],System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out pid) || pid <= 0) return 2;
                return UpdateFromApp(pid);
            }
            try
            {
                // An elevation prompt can use another administrator's account.
                // Inherit the caller's choice without writing that account's settings.
                if (args.Length > 1 && (args[0] == "--cleanup" || args[0] == "--copy" ||
                    args[0] == "--upgrade" || args[0] == "--erase" || args[0] == "--finish"))
                {
                    string mode = args[args.Length - 1];
                    if (mode == "--lang=en" || mode == "--lang=ru")
                    {
                        Ui.English = mode == "--lang=en";
                        Array.Resize(ref args,args.Length - 1);
                    }
                }
                if (args.Length == 0)
                {
                    var app = new Application();
                    Theme.Install();
                    Record installed = LoadRecord(true);
                    if (installed == null) return app.Run(Wizard.Create(DefaultFolder,Install,Launch));
                    bool current = Same(installed.Version,Release) &&
                        OwnedFile(installed.App,ApplicationHash()) && OwnedFile(installed.Image,Fingerprint(Self)) &&
                        Same(installed.InstallerHash,Fingerprint(Self));
                    return app.Run(Wizard.Update(installed.Folder,
                        directory => Upgrade(installed.Token,directory),Launch,current,Running() ? CloseForUpdate : null));
                }
                if (args.Length == 1 && args[0] == "--cleanup")
                {
                    if (!Admin()) return 2;
                    DirectSetup.UninstallAll();
                    return 0;
                }
                if (args.Length == 3 && (args[0] == "--copy" || args[0] == "--upgrade"))
                {
                    Guid token;
                    if (!Admin() || !Guid.TryParseExact(args[2],"N",out token) || token == Guid.Empty) return 2;
                    string path = Destination(Encoding.Unicode.GetString(Convert.FromBase64String(args[1])));
                    if (!Protected(path)) return 2;
                    if (args[0] == "--upgrade") UpgradeFiles(path,token);
                    else CopyFiles(path,token);
                    return 0;
                }
                if (args.Length == 2 && args[0] == "--erase")
                {
                    if (!Admin()) return 2;
                    string path = Destination(Path.GetDirectoryName(Self));
                    if (!Protected(path)) return 2;
                    EraseRunning(path,args[1] == "1");
                    return 0;
                }
                if (args.Length == 1 && args[0] == "--remove") { Uninstall(); return 0; }
                if (args.Length == 3 && args[0] == "--finish")
                {
                    Guid token;
                    int pid;
                    if (Admin() || !Guid.TryParseExact(args[1],"N",out token) ||
                        !Int32.TryParse(args[2],out pid) || pid <= 0) return 2;
                    FinishRemoval(token,pid);
                    return 0;
                }
                return 2;
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return 1223;
                ThemeDialog.Show(ErrorText(ex),Product,MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }
            catch (Exception ex)
            {
                ThemeDialog.Show(ErrorText(ex),Product,MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }
        }

        static bool Protected(string folder)
        {
            return Inside(folder,Programs) || Inside(folder,Programs86);
        }

        static string LanguageArgument { get { return Ui.English ? " --lang=en" : " --lang=ru"; } }

        static void Elevated(string arguments)
        {
            var request = new ProcessStartInfo(Self,arguments + LanguageArgument) {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
            };
            using (var child = Process.Start(request))
            {
                if (child == null) throw new SetupError("Windows не запустила мастер с правами администратора.",
                    "Windows could not start setup with administrator privileges.");
                child.WaitForExit();
                if (child.ExitCode == 1223) throw new OperationCanceledException();
                if (child.ExitCode != 0) throw new SetupError("Windows не завершила операцию с правами администратора.",
                    "Windows could not complete the operation with administrator privileges.");
            }
        }

        static async Task<string> Install(string directory)
        {
            // HKCU and the shortcut always belong to the desktop user, even
            // when different administrator credentials authorize the file copy.
            string folder = Destination(directory);
            bool first;
            using (var guard = new Mutex(false,@"Local\SoundStream.Setup." + Marker,out first))
            {
                if (!first) throw Busy;
                CheckFree(folder);
                var token = Guid.NewGuid();
                string app = Path.Combine(folder,Filename);
                string remover = Remover(folder,token);
                bool madeFolder = !Directory.Exists(folder);
                bool wroteEntry = false, wroteLink = false;
                string linkHash = null;
                try
                {
                    // Prepare per-user integration before requesting an optional
                    // elevated copy. Cancellation rolls back both entries locally.
                    Directory.CreateDirectory(Path.GetDirectoryName(Shortcut));
                    CreateLink(app);
                    wroteLink = true;
                    linkHash = Fingerprint(Shortcut);
                    using (var key = Registry.CurrentUser.CreateSubKey(Entry))
                    {
                        wroteEntry = true;
                        key.SetValue("SoundStreamOwner",Marker);
                        key.SetValue("SoundStreamSession",token.ToString("N"));
                        key.SetValue("InstallLocation",folder);
                        key.SetValue("CreatedFolder",madeFolder ? 1 : 0);
                        key.SetValue("ShortcutHash",linkHash);
                        key.SetValue("InstallerHash",Fingerprint(Self));
                        key.SetValue("DisplayName",Product);
                        key.SetValue("DisplayIcon","\"" + app + "\",0");
                        key.SetValue("DisplayVersion",Release);
                        key.SetValue("Publisher",Product);
                        key.SetValue("UninstallString","\"" + remover + "\" --remove");
                        key.SetValue("NoModify",1);
                        key.SetValue("NoRepair",1);
                    }
                    await Task.Run(() => {
                        try { CopyFiles(folder,token); }
                        catch (UnauthorizedAccessException)
                        {
                            if (!Protected(folder) || Admin())
                                throw new SetupError("Нет прав на запись. Выбери папку, доступную твоей учётной записи.",
                                    "You do not have write access. Choose a folder you can write to.");
                            Elevated("--copy " + Convert.ToBase64String(Encoding.Unicode.GetBytes(folder)) + " " + token.ToString("N"));
                        }
                    });
                }
                catch
                {
                    if (wroteEntry) try { Forget(token); } catch { }
                    if (wroteLink) try { if (linkHash == null || OwnedFile(Shortcut,linkHash)) File.Delete(Shortcut); } catch { }
                    throw;
                }
            }
            return null;
        }

        static void Launch(string directory)
        {
            if (Admin())
            {
                ThemeDialog.Show(Ui.T("Открой SoundStream через меню «Пуск», чтобы запустить программу без прав администратора.",
                    "Open SoundStream from the Start menu to run it without administrator privileges."),Product);
                return;
            }
            string path = Destination(directory);
            string app = Path.Combine(path,Filename);
            // Pin the verified file through process creation.
            using (var stream = new FileStream(app,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var sha = SHA256.Create())
            {
                if (Hash(sha.ComputeHash(stream)) != Hash(sha.ComputeHash(Resource(Filename))))
                    throw new SetupError("Файл приложения изменился после установки. Запуск отменён.",
                        "The application file has changed since installation. Launch canceled.");
                using (var child = Process.Start(new ProcessStartInfo(app) { WorkingDirectory=path,UseShellExecute=false }))
                    if (child == null) throw new SetupError("Не удалось запустить SoundStream.",
                        "Could not start SoundStream.");
            }
        }

        static bool Same(string a, string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        static bool Inside(string path,string parent)
        {
            return Same(path,parent) || path.StartsWith(parent + "\\",StringComparison.OrdinalIgnoreCase);
        }

        internal static string Destination(string folder)
        {
            var invalid = new SetupError("Выбери обычную локальную папку для SoundStream.",
                "Choose a local folder on a fixed drive for SoundStream.");
            if (String.IsNullOrWhiteSpace(folder) || !Regex.IsMatch(folder,@"^[A-Za-z]:[\\/]"))
                throw invalid;
            string raw = folder.Replace('/','\\').TrimEnd('\\');
            if (raw.Length <= 3 || raw.Length > 205) throw invalid;
            foreach (string part in raw.Substring(3).Split('\\'))
            {
                if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase))
                    throw invalid;
            }
            string path = Path.GetFullPath(raw);
            if (new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed ||
                Same(path,Programs) || Inside(path,Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ||
                Same(path,Programs86) || Inside(path,Path.Combine(Programs,"SoundStream Audio")) ||
                Inside(path,Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)) ||
                Inside(path,Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)))
                throw invalid;
            CheckTree(path);
            return path;
        }

        static void CheckTree(string path)
        {
            for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            {
                FileAttributes attrs;
                try { attrs = File.GetAttributes(directory.FullName); }
                catch (DirectoryNotFoundException) { continue; }
                catch (FileNotFoundException) { continue; }
                if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new SetupError("Выбери папку без символических ссылок и перенаправлений.",
                        "Choose a folder without symbolic links or redirects.");
            }
        }

        static void CheckFree(string folder)
        {
            using (var entry = Registry.CurrentUser.OpenSubKey(Entry))
                if (entry != null) throw new SetupError("SoundStream уже установлен. Открой мастер заново для обновления.",
                    "SoundStream is already installed. Reopen setup to update it.");
            if (File.Exists(Path.Combine(folder,Filename)) || Directory.Exists(Path.Combine(folder,Filename)))
                throw new SetupError("В папке уже есть SoundStream.exe. Выбери другую папку.",
                    "This folder already contains SoundStream.exe. Choose a different folder.");
            if (File.Exists(Shortcut) || Directory.Exists(Shortcut))
                throw new SetupError("В меню «Пуск» уже есть ярлык SoundStream. Переименуй его перед установкой.",
                    "The Start menu already has a SoundStream shortcut. Rename it before installing.");

            CheckTree(Path.GetDirectoryName(Shortcut));
        }

        static string Hash(byte[] digest) { return BitConverter.ToString(digest).Replace("-",""); }
        internal static string Fingerprint(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new SetupError("Обнаружена ссылка вместо файла SoundStream.",
                    "The SoundStream file is a link. Setup has stopped.");
            using (var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var sha = SHA256.Create()) return Hash(sha.ComputeHash(stream));
        }

        static void WriteNew(string path,byte[] content)
        {
            bool created = false;
            try
            {
                using (var output = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created = true;
                    output.Write(content,0,content.Length);
                    output.Flush(true);
                }
            }
            catch
            {
                if (created) try { File.Delete(path); } catch (IOException) { }
                throw;
            }
        }

        static void Empty(string folder)
        {
            try { CheckTree(folder); Directory.Delete(folder,false); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static string Remover(string folder, Guid token)
        {
            return Path.Combine(folder,"Remove-" + token.ToString("N") + ".exe");
        }

        static string ApplicationHash()
        {
            using (var sha = SHA256.Create()) return Hash(sha.ComputeHash(Resource(Filename)));
        }

        static bool Running()
        {
            Mutex desktop;
            try
            {
                if (!Mutex.TryOpenExisting(DesktopMutex,out desktop)) return false;
                desktop.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
        }

        // Strict non-interactive update. Never create an installation, start the
        // app, request elevation or write to a different user's profile.
        static int UpdateInstalled()
        {
            try
            {
                if (Admin()) return 7;
                Record installed;
                try { installed = LoadRecord(true); }
                catch (Exception) { return 3; }
                var previous = installed == null ? null : PreviousPackage(installed.Version);
                if (previous == null) return 3;
                if (Running()) return 4;
                if (!Same(installed.InstallerHash,previous.Setup) || !OwnedFile(installed.App,previous.App) ||
                    !OwnedFile(installed.Image,previous.Setup)) return 5;
                Upgrade(installed.Token,installed.Folder,false).GetAwaiter().GetResult();
                return 0;
            }
            catch (UnauthorizedAccessException) { return 7; }
            catch (SetupError ex) { return ex.ExitCode; }
            catch (Exception) { return 1; }
        }

        [DllImport("kernel32.dll",SetLastError=true)]
        static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder path,ref int size);

        [DllImport("kernel32.dll",SetLastError=true)]
        static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);

        // Hold one read-only process handle for both the path check and the wait.
        // If the caller exited first, Upgrade still checks the desktop mutex.
        static void WaitForApp(int pid,string expected)
        {
            const uint Synchronize = 0x100000, QueryLimitedInformation = 0x1000;
            using (var process = OpenProcess(Synchronize | QueryLimitedInformation,false,pid))
            {
                if (process.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 87) return; // No such PID.
                    throw new Win32Exception(error);
                }
                var path = new StringBuilder(1024);
                int size = path.Capacity;
                if (!QueryFullProcessImageName(process,0,path,ref size))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (WaitForSingleObject(process,0) == 0) return;
                    throw new Win32Exception(error);
                }
                if (!Same(path.ToString(),expected))
                    throw new SetupError("Этот процесс не соответствует установленной копии SoundStream. Запусти обновление из неё.",
                        "This process does not match the installed copy of SoundStream. Start the update from that copy.",4);
                uint result = WaitForSingleObject(process,45000);
                if (result == 258)
                    throw new SetupError("SoundStream не закрылся за 45 секунд. Закрой программу и повтори обновление.",
                        "SoundStream did not close within 45 seconds. Quit the app and try updating again.",4);
                if (result != 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        // An explicit in-app update can elevate only the existing Program Files
        // helper. The parent owns HKCU and starts the verified app after commit.
        static int UpdateFromApp(int pid)
        {
            bool updated = false;
            try
            {
                if (Admin()) throw new SetupError("Открой SoundStream без прав администратора и повтори обновление.",
                    "Open SoundStream without administrator privileges and try updating again.",7);
                var installed = LoadRecord(true);
                var previous = installed == null ? null : PreviousPackage(installed.Version);
                if (previous == null)
                    throw new SetupError("Подходящая для обновления версия SoundStream не найдена. Проверь установленную версию.",
                        "No eligible installation of SoundStream was found. Check the installed version.",3);
                WaitForApp(pid,installed.App);
                Upgrade(installed.Token,installed.Folder,true,previous).GetAwaiter().GetResult();
                updated = true;
                Launch(installed.Folder);
                return 0;
            }
            catch (Exception ex)
            {
                var native = ex as Win32Exception;
                var error = ex as SetupError;
                bool canceled = !updated && (ex is OperationCanceledException ||
                    (native != null && native.NativeErrorCode == 1223));
                string message = canceled
                    ? Ui.T("Обновление отменено. Версия SoundStream не изменилась.",
                           "Update canceled. Your installed version of SoundStream is unchanged.")
                    : ErrorText(ex);
                if (updated) message = Ui.T("SoundStream обновлён, но автоматический запуск не удался.",
                    "SoundStream was updated but could not start automatically.") + "\n\n" + message;
                ThemeDialog.Show(message,Ui.T("Обновление SoundStream","SoundStream update"),
                    MessageBoxButton.OK,canceled ? MessageBoxImage.Information : MessageBoxImage.Error);
                return canceled ? 1223 : error != null ? error.ExitCode : 1;
            }
        }

        static async Task<string> Upgrade(Guid token,string directory,bool interactive = true,Package expected = null)
        {
            bool first;
            using (var guard = new Mutex(false,@"Local\SoundStream.Setup." + Marker,out first))
            {
                if (!first) throw Busy;
                if (Running()) throw RunningError;
                // Reserve the application's singleton name only during the update.
                // An existing application is never stopped by the installer.
                using (var desktop = new Mutex(false,DesktopMutex,out first))
                {
                    if (!first) throw RunningError;
                    var state = LoadRecord();
                    string folder = Destination(directory);
                    if (state.Token != token || !Same(state.Folder,folder))
                        throw new SetupError("Папка SoundStream изменилась. Открой мастер заново.",
                            "The SoundStream folder has changed. Reopen setup.");
                    if (expected != null && (PreviousPackage(state.Version) != expected ||
                        !Same(state.InstallerHash,expected.Setup) || !OwnedFile(state.App,expected.App) ||
                        !OwnedFile(state.Image,expected.Setup)))
                        throw new SetupError("Не удалось подтвердить версию SoundStream. Файлы не изменены.",
                            "Could not verify the installed version of SoundStream. Your files are unchanged.",5);
                    string setupHash = Fingerprint(Self);
                    if ((!Array.Exists(Previous,p => Same(state.InstallerHash,p.Setup)) && !Same(state.InstallerHash,setupHash)) ||
                        (PreviousPackage(state.Version) == null && state.Version != Release))
                        throw new SetupError("Эта версия SoundStream не подходит для обновления до 1.6.0. Файлы не изменены.",
                            "This version of SoundStream cannot be updated to 1.6.0. Your files are unchanged.");
                    if (expected == null) ValidateImages(state.App,state.Image);
                    using (var key = Registry.CurrentUser.OpenSubKey(Entry,true))
                    {
                        if (key == null || !Same(key.GetValue("SoundStreamOwner") as string,Marker) ||
                            !Same(key.GetValue("SoundStreamSession") as string,token.ToString("N")))
                            throw new SetupError("Запись об установке изменилась. Открой мастер заново.",
                                "The installation record has changed. Reopen setup.");
                        // Keep the original token, folder, shortcut and all user
                        // data. Only two HKCU values belong to the update.
                        try
                        {
                            key.SetValue("InstallerHash",setupHash);
                            key.SetValue("DisplayVersion",Release);
                            await Task.Run(() => {
                                try { UpgradeFiles(folder,token); }
                                catch (UnauthorizedAccessException)
                                {
                                    if (!interactive) throw;
                                    if (!Protected(folder) || Admin())
                                        throw new SetupError("Нет прав на обновление файлов SoundStream в выбранной папке.",
                                            "You do not have permission to update SoundStream in this folder.");
                                    Elevated("--upgrade " + Convert.ToBase64String(Encoding.Unicode.GetBytes(folder)) +
                                        " " + token.ToString("N"));
                                }
                            });
                        }
                        catch
                        {
                            key.SetValue("InstallerHash",state.InstallerHash);
                            key.SetValue("DisplayVersion",state.Version);
                            throw;
                        }
                    }
                }
            }
            return null;
        }

        static Package ValidateImages(string app,string remover)
        {
            // Either file may already be current after an interrupted update.
            string appDigest = File.Exists(app) ? Fingerprint(app) : null;
            string setupDigest = File.Exists(remover) ? Fingerprint(remover) : null;
            bool currentApp = Same(appDigest,ApplicationHash());
            bool currentSetup = Same(setupDigest,Fingerprint(Self));
            if (!Array.Exists(Previous,p => (currentApp || Same(appDigest,p.App)) &&
                (currentSetup || Same(setupDigest,p.Setup))))
                throw new SetupError("Не удалось проверить файлы установленного SoundStream. Обновление остановлено, файлы не изменены.",
                    "Setup could not verify the installed files. The update stopped without changing them.");
            return new Package(null,appDigest,setupDigest);
        }

        // Stage both new images on the same volume before touching the old
        // ones. File.Replace preserves permissions and retains a rollback copy.
        sealed class Replacement
        {
            readonly string target, stage, backup, previous, next;
            bool pending, replaced;
            public Replacement(string path,string oldDigest,string newDigest)
            {
                target = path;
                previous = oldDigest;
                next = newDigest;
                string temp = Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N"));
                stage = temp + ".tmp";
                backup = temp + ".bak";
            }
            public void Prepare(byte[] bytes)
            {
                if (OwnedFile(target,next)) return;
                if (!OwnedFile(target,previous)) throw new SetupError("Файлы изменились во время обновления.",
                    "The files changed during the update.");
                WriteNew(stage,bytes);
                pending = true;
                if (!OwnedFile(stage,next)) throw new SetupError("Не удалось проверить новый файл.",
                    "Setup could not verify the new file.");
            }
            public void Apply()
            {
                if (!pending) return;
                CheckTree(Path.GetDirectoryName(target));
                if (!OwnedFile(target,previous) || !OwnedFile(stage,next) || File.Exists(backup))
                    throw new SetupError("Файлы изменились во время обновления.","The files changed during the update.");
                File.Replace(stage,target,backup);
                replaced = true;
                pending = false;
                if (!OwnedFile(target,next)) throw new SetupError("Не удалось подтвердить замену файла.",
                    "Setup could not verify the replacement file.");
            }
            public void Rollback()
            {
                if (!replaced) return;
                CheckTree(Path.GetDirectoryName(target));
                if (!OwnedFile(target,next) || !OwnedFile(backup,previous))
                    throw new SetupError("Для восстановления сохрани резервную копию " + backup,
                        "Keep this backup for recovery — " + backup);
                File.Replace(backup,target,null);
                replaced = false;
            }
            public void Finish(bool committed)
            {
                try
                {
                    CheckTree(Path.GetDirectoryName(target));
                    if (pending && OwnedFile(stage,next)) File.Delete(stage);
                    if (committed && replaced && OwnedFile(backup,previous)) File.Delete(backup);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static void UpgradeFiles(string folder,Guid token)
        {
            CheckTree(folder);
            string app = Path.Combine(folder,Filename);
            string remover = Remover(folder,token);
            var old = ValidateImages(app,remover);
            var application = new Replacement(app,old.App,ApplicationHash());
            var uninstaller = new Replacement(remover,old.Setup,Fingerprint(Self));
            bool committed = false;
            try
            {
                application.Prepare(Resource(Filename));
                uninstaller.Prepare(File.ReadAllBytes(Self));
                application.Apply();
                uninstaller.Apply();
                committed = true;
            }
            catch
            {
                try { uninstaller.Rollback(); }
                finally { application.Rollback(); }
                throw;
            }
            finally
            {
                application.Finish(committed);
                uninstaller.Finish(committed);
            }
        }

        // This is the entire elevated installation operation. Only the two
        // embedded product binaries are written, always with CreateNew.
        static void CopyFiles(string folder,Guid token)
        {
            CheckTree(folder);
            string app = Path.Combine(folder,Filename);
            string remover = Remover(folder,token);
            bool create = !Directory.Exists(folder);
            bool made = false, wroteApp = false;
            try
            {
                Directory.CreateDirectory(folder);
                made = create;
                CheckTree(folder);
                WriteNew(app,Resource(Filename));
                wroteApp = true;
                WriteNew(remover,File.ReadAllBytes(Self));
            }
            catch
            {
                if (wroteApp) try { CheckTree(folder); if (OwnedFile(app,ApplicationHash())) File.Delete(app); } catch { }
                if (made) Empty(folder);
                throw;
            }
        }

        static void CreateLink(string app)
        {
            var link = (IShellLink)new ShellLink();
            string pending = Path.Combine(Path.GetDirectoryName(Shortcut),"SoundStream-" + Guid.NewGuid().ToString("N") + ".lnk");
            try
            {
                link.SetPath(app);
                link.SetWorkingDirectory(Path.GetDirectoryName(app));
                link.SetDescription("SoundStream");
                link.SetIconLocation(app,0);
                ((IPersistFile)link).Save(pending,true);
                File.Move(pending,Shortcut);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
                try { File.Delete(pending); } catch (IOException) { }
            }
        }

        static bool OwnedFile(string path,string fingerprint)
        {
            return File.Exists(path) && Same(Fingerprint(path),fingerprint);
        }

        sealed class Record
        {
            public Guid Token;
            public string Folder, LinkHash, InstallerHash, Version;
            public bool Created;
            public string Image { get { return Remover(Folder,Token); } }
            public string App { get { return Path.Combine(Folder,Filename); } }
        }

        static Record LoadRecord(bool optional = false)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Entry))
            {
                if (key == null && optional) return null;
                var state = new Record();
                if (key == null || !Same(key.GetValue("SoundStreamOwner") as string,Marker) ||
                    !Guid.TryParseExact(key.GetValue("SoundStreamSession") as string,"N",out state.Token) ||
                    state.Token == Guid.Empty)
                    throw new SetupError("Запись об установке SoundStream не найдена.",
                        "The SoundStream installation record is missing or invalid.");
                state.Version = key.GetValue("DisplayVersion") as string;
                state.Folder = Destination(key.GetValue("InstallLocation") as string);
                state.LinkHash = key.GetValue("ShortcutHash") as string;
                state.InstallerHash = key.GetValue("InstallerHash") as string;
                state.Created = (int)key.GetValue("CreatedFolder",0) == 1;
                return state;
            }
        }

        static void Forget(Guid token)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Entry))
                if (key == null || !Same(key.GetValue("SoundStreamOwner") as string,Marker) ||
                    !Same(key.GetValue("SoundStreamSession") as string,token.ToString("N"))) return;
            Registry.CurrentUser.DeleteSubKey(Entry,false);
        }

        static void EnsureStopped()
        {
            if (Running()) throw new SetupError("Закрой SoundStream и повтори удаление.",
                "Quit SoundStream and try uninstalling again.");
        }

        static void Uninstall()
        {
            var state = LoadRecord();
            if (!Same(Self,state.Image) || !OwnedFile(Self,state.InstallerHash))
                throw new SetupError("Запусти удаление SoundStream через «Установленные приложения».",
                    "Uninstall SoundStream from Installed apps in Windows Settings.");
            EnsureStopped();
            bool effects = DirectSetup.HasInstalledEffects();
            string question = effects
                ? Ui.T("Удалить SoundStream и его аудиоэффекты? Для отключения эффекта понадобятся права администратора. На несколько секунд прервётся звук Windows.",
                       "Uninstall SoundStream and its audio effects? Removing the effects requires administrator permission. Windows audio will pause for a few seconds.")
                : Ui.T("Удалить SoundStream и его ярлык?","Uninstall SoundStream and remove its shortcut?");
            if (ThemeDialog.Show(question + "\n\n" + Ui.T("Звуки, библиотека и личные настройки останутся на компьютере.",
                "Your sound files, library and settings will stay on this PC."),
                Ui.T("Удаление SoundStream","Uninstall SoundStream"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)
                != MessageBoxResult.Yes) return;
            if (effects) Elevated("--cleanup");
            if (Protected(state.Folder) || Admin())
            {
                if (Admin()) EraseRunning(state.Folder,state.Created);
                else Elevated("--erase " + (state.Created ? "1" : "0"));
                FinishProfile(state,true);
                return;
            }

            // Only a non-elevated parent starts this temporary, byte-for-byte
            // copy. It can remove the installed uninstaller after our exit.
            string temp = Path.Combine(Path.GetTempPath(),"SoundStream-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            CheckTree(temp);
            string helper = Path.Combine(temp,"Cleanup.exe");
            WriteNew(helper,File.ReadAllBytes(Self));
            try
            {
                using (var image = new FileStream(helper,FileMode.Open,FileAccess.Read,FileShare.Read))
                using (var sha = SHA256.Create())
                using (var current = Process.GetCurrentProcess())
                {
                    if (!Same(Hash(sha.ComputeHash(image)),state.InstallerHash))
                        throw new SetupError("Не удалось проверить временную копию программы удаления.",
                            "Could not verify the temporary copy of the uninstaller.");
                    var info = new ProcessStartInfo(helper,"--finish " + state.Token.ToString("N") + " " + current.Id + LanguageArgument) {
                        UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory
                    };
                    using (var process = Process.Start(info))
                        if (process == null) throw new SetupError("Не удалось запустить удаление.",
                            "Could not start the uninstaller.");
                }
            }
            catch
            {
                try { File.Delete(helper); Empty(temp); } catch { }
                throw;
            }
        }

        static void FinishRemoval(Guid token,int parent)
        {
            var state = LoadRecord();
            if (state.Token != token || !Same(Path.GetFileName(Self),"Cleanup.exe") ||
                !Inside(Self,Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\')) ||
                !OwnedFile(Self,state.InstallerHash) || !OwnedFile(state.Image,state.InstallerHash))
                throw new SetupError("Не удалось подтвердить файлы установки.",
                    "Could not verify the installed files.");
            try
            {
                using (var process = Process.GetProcessById(parent))
                    if (!process.WaitForExit(15000)) throw new SetupError("Закрой мастер и повтори удаление.",
                        "Close the setup wizard and try uninstalling again.");
            }
            catch (ArgumentException) { } // The parent has already exited.
            EnsureStopped();
            CheckTree(state.Folder);
            if (OwnedFile(state.App,ApplicationHash())) File.Delete(state.App);
            if (OwnedFile(state.Image,state.InstallerHash)) File.Delete(state.Image);
            if (state.Created) Empty(state.Folder);
            FinishProfile(state,false);
        }

        static void FinishProfile(Record state,bool reboot)
        {
            CheckTree(Path.GetDirectoryName(Shortcut));
            if (OwnedFile(Shortcut,state.LinkHash)) File.Delete(Shortcut);
            Forget(state.Token);
            bool kept = File.Exists(state.App) || File.Exists(Shortcut);
            ThemeDialog.Show(Ui.T("SoundStream удалён.","SoundStream has been uninstalled.") +
                (reboot ? " " + Ui.T("Для завершения удаления перезагрузи компьютер.",
                    "Restart your PC to finish uninstalling.") : "") +
                (kept ? "\n\n" + Ui.T("Изменённые файлы оставлены на месте.","Modified files were left in place.") : ""),
                Ui.T("Удаление SoundStream","Uninstall SoundStream"),MessageBoxButton.OK,MessageBoxImage.Information);
        }

        // The elevated helper never reads untrusted paths from HKCU. It only
        // removes its matching sibling and retires its own unique image.
        static void EraseRunning(string folder,bool created)
        {
            string name = Path.GetFileNameWithoutExtension(Self);
            Guid token;
            if (!name.StartsWith("Remove-",StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.Substring(7),"N",out token) || !Same(Self,Remover(folder,token)))
                throw new SetupError("Некорректное имя программы удаления.",
                    "The uninstaller file name is invalid.");
            EnsureStopped();
            CheckTree(folder);
            string app = Path.Combine(folder,Filename);
            if (OwnedFile(app,ApplicationHash())) File.Delete(app);
            if (!MoveFileEx(Self,null,4)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (created) MoveFileEx(folder,null,4);
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool MoveFileEx(string from,string to,int options);

        [ComImport,Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }
        [ComImport,Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink
        {
            void GetPath(); void GetIDList(); void SetIDList(); void GetDescription();
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
            void GetWorkingDirectory();
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments(); void SetArguments(); void GetHotkey(); void SetHotkey();
            void GetShowCmd(); void SetShowCmd(); void GetIconLocation();
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path,int index);
            void SetRelativePath(); void Resolve();
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
    }
}

