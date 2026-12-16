using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;

namespace SoundStream
{
    // Do not invoke either product entry point, registry integration, or shell shortcuts.
    internal static class Package
    {
        static void Check(bool condition,string description)
        {
            if(!condition) throw new Exception(description);
            Console.WriteLine("OK  "+description);
        }
        public static void Run()
        {
            var dir=AppDomain.CurrentDomain.BaseDirectory;
            var installer=Assembly.LoadFile(Path.Combine(dir,"SoundStream-Setup.exe"));
            var app=Assembly.LoadFile(Path.Combine(dir,"SoundStream.exe"));
            Check(installer.GetManifestResourceNames().OrderBy(x=>x).SequenceEqual(
                new[]{"SoundStream.dll","SoundStream.exe","Wizard.xaml"}),"Offline package payload list");
            Check(app.GetManifestResourceNames().OrderBy(x=>x).SequenceEqual(
                new[]{"SoundStream.dll","Window.xaml"}),"Application payload list");
            var type=installer.GetType("SoundStream.Program",true);
            var flags=BindingFlags.Static | BindingFlags.NonPublic;
            string folder=(string)type.GetField("DefaultFolder",flags).GetValue(null);
            Check(folder==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","SoundStream"),
                "Per-user destination");
            using(var xaml=installer.GetManifestResourceStream("Wizard.xaml")) {
                var win=(Window)XamlReader.Load(xaml);
                Check(win.FindName("Folder")!=null && win.FindName("Primary")!=null && win.FindName("MicChoice")==null,
                    "Setup window loads without audio options");
            }

            var scratch=Path.Combine(dir,"setup-"+Guid.NewGuid().ToString("N"));
            var token=Guid.NewGuid();
            var copier=type.GetMethod("CopyFiles",flags);
            try {
                copier.Invoke(null,new object[]{scratch,token});
                var image=Path.Combine(scratch,"SoundStream.exe");
                var remove=Path.Combine(scratch,"Remove-"+token.ToString("N")+".exe");
                Check(Directory.GetFiles(scratch).Length==2 &&
                      File.ReadAllBytes(image).SequenceEqual(File.ReadAllBytes(app.Location)) &&
                      File.ReadAllBytes(remove).SequenceEqual(File.ReadAllBytes(installer.Location)),
                      "Copy and verify both embedded images in scratch folder");
                File.WriteAllText(image,"existing file");
                bool refused=false;
                try { copier.Invoke(null,new object[]{scratch,Guid.NewGuid()}); }
                catch(TargetInvocationException ex){refused=ex.InnerException is IOException;}
                Check(refused && File.ReadAllText(image)=="existing file","Refuse to replace an existing file");
            } finally { if(Directory.Exists(scratch)) Directory.Delete(scratch,true); }
        }
    }
}
