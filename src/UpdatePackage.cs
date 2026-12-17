using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SoundStream
{
    // Each download lives in a new private, per-user folder. Never use a
    // remote filename as a path, command line, working directory or argument.
    internal sealed class UpdatePackage : IDisposable
    {
        internal static readonly Version Current=typeof(Program).Assembly.GetName().Version;
        const string Setup="SoundStream-Setup.exe";
        const string Entry=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SoundStream";
        const string Marker="427C4519DD9845FA9F3C67836F900DEE";
        internal readonly UpdateRelease Release;
        readonly string folder, file;
        bool started, disposed;

        static string Root {
            get {
#if QA
                return Path.Combine(Preferences.Folder,"Updates");
#else
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SoundStream","Updates");
#endif
            }
        }

        internal static bool CanUpgrade()
        {
            try {
                using(var identity=WindowsIdentity.GetCurrent())
                    if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
                using(var key=Registry.CurrentUser.OpenSubKey(Entry)) {
                    if(key==null || !Equals(key.GetValue("SoundStreamOwner"),Marker)) return false;
                    string dir=key.GetValue("InstallLocation") as string;
                    Version version;
                    return !String.IsNullOrEmpty(dir) && Version.TryParse(key.GetValue("DisplayVersion") as string,out version) &&
                        version==Current && String.Equals(Path.Combine(dir,"SoundStream.exe"),typeof(Program).Assembly.Location,
                                                         StringComparison.OrdinalIgnoreCase);
                }
            } catch(Exception) { return false; }
        }

        static void CheckFolder(string path)
        {
            for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
                if((dir.Attributes & FileAttributes.ReparsePoint)!=0)
                    throw new IOException(Ui.T("Папка обновления недоступна.","The update folder is unavailable."));
        }

        internal UpdatePackage(UpdateRelease release)
        {
            if(release==null || release.Version<=Current) throw new InvalidOperationException();
            Release=release;
            folder=Path.Combine(Root,Guid.NewGuid().ToString("N"));
            file=Path.Combine(folder,Setup);
        }

        internal async Task DownloadAsync(IProgress<int> progress,CancellationToken token)
        {
            if(disposed || started) throw new InvalidOperationException();
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            CheckFolder(folder);
            using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                await UpdateFeed.DownloadAsync(Release,output,progress,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using(VerifiedImage(file,Release)) { }
        }

        // Verify again immediately before launch, keeping the read handle
        // open across process creation so the file cannot be replaced.
        internal static FileStream VerifiedImage(string path,UpdateRelease expected)
        {
            CheckFolder(Path.GetDirectoryName(path));
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
            var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            try {
                if(stream.Length!=expected.Size) throw new InvalidDataException();
                using(var sha=SHA256.Create()) {
                    string hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
                    if(!String.Equals(hash,expected.Sha256,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                }
                var info=FileVersionInfo.GetVersionInfo(path);
                Version version;
                if(info.ProductName!="SoundStream" || info.FileDescription!="SoundStream Setup" ||
                   !Version.TryParse(info.FileVersion,out version) || version!=expected.Version)
                    throw new InvalidDataException();
                return stream;
            } catch { stream.Dispose(); throw; }
        }

        internal void Start()
        {
            if(started || disposed || Release.Version<=Current || !CanUpgrade()) throw new InvalidOperationException();
            using(VerifiedImage(file,Release))
            using(var current=Process.GetCurrentProcess()) {
                var start=new ProcessStartInfo(file,"--update-from-app "+current.Id.ToString(CultureInfo.InvariantCulture)) {
                    WorkingDirectory=folder,UseShellExecute=false
                };
                using(var child=Process.Start(start)) {
                    if(child==null) throw new InvalidOperationException();
                    started=true;
                }
            }
        }

        static void RemoveDownload(string dir)
        {
            try {
                if(!Directory.Exists(dir)) return;
                CheckFolder(dir);
                string path=Path.Combine(dir,Setup);
                if(File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0) File.Delete(path);
                Directory.Delete(dir,false);
            } catch(IOException) { } catch(UnauthorizedAccessException) { }
        }

        internal static void CleanOldDownloads()
        {
            try {
                if(!Directory.Exists(Root)) return;
                CheckFolder(Root);
                foreach(string dir in Directory.GetDirectories(Root)) {
                    Guid id;
                    if(Guid.TryParseExact(Path.GetFileName(dir),"N",out id)) RemoveDownload(dir);
                }
            } catch(IOException) { } catch(UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            if(!started) RemoveDownload(folder);
        }
    }
}
