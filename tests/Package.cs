using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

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
        static void CheckLicense(Assembly installer, Assembly app)
        {
            var expected=File.ReadAllBytes("LICENSE");
            foreach(var binary in new[]{installer,app}) {
                using(var stream=binary.GetManifestResourceStream("LICENSE"))
                using(var data=new MemoryStream()) {
                    stream.CopyTo(data);
                    Check(data.ToArray().SequenceEqual(expected),binary.GetName().Name+" embeds the complete license");
                }
                var copyright=(AssemblyCopyrightAttribute)Attribute.GetCustomAttribute(binary,typeof(AssemblyCopyrightAttribute));
                Check(copyright!=null && copyright.Copyright.Contains("step1ight"),binary.GetName().Name+" author credit");
            }
            var texts=System.Text.Encoding.UTF8.GetString(expected).Replace("\r\n","\n").Split(new[]{"\n---\n"},StringSplitOptions.None);
            Check(texts.Length==2 && texts[0].StartsWith("Лицензия SoundStream") && texts[1].StartsWith("\nSoundStream License"),
                "Both license texts present");
            var english=Ui.English;
            try {
                for(int i=0;i<2;++i) {
                    Ui.English=i==1;
                    var dialog=LicenseView.Create(null);
                    try {
                        var text=((TextBlock)dialog.FindName("Message")).Text.Replace("\r\n","\n");
                        Check(text==texts[i].Trim() && text.Contains("step1ight") && text.Contains("https://github.com/step1ight/SoundStream"),
                            "Complete localized license in "+(Ui.English ? "English":"Russian"));
                        Tests.Render(dialog, Ui.English ? "build/license-en.png" : "build/license-ru.png",696,600);
                        var scroll=(ScrollViewer)dialog.FindName("Scroller");
                        scroll.ScrollToBottom();
                        scroll.UpdateLayout();
                        Check(scroll.VerticalOffset>0 && scroll.VerticalOffset==scroll.ScrollableHeight, "License scrolls to the last paragraph");
                    } finally {dialog.Close();}
                }
            } finally { Ui.English=english; }
        }
        public static void Run()
        {
            var dir=AppDomain.CurrentDomain.BaseDirectory;
            var installer=Assembly.LoadFile(Path.Combine(dir,"SoundStream-Setup.exe"));
            var app=Assembly.LoadFile(Path.Combine(dir,"SoundStream.exe"));
            Check(installer.GetManifestResourceNames().OrderBy(x=>x).SequenceEqual(
                new[]{"LICENSE","SoundStream.dll","SoundStream.exe","Theme.xaml","Wizard.xaml"}),"Offline package payload list");
            Check(app.GetManifestResourceNames().OrderBy(x=>x).SequenceEqual(
                new[]{"LICENSE","SoundStream.dll","Theme.xaml","Window.xaml"}),"Application payload list");
            CheckLicense(installer,app);
            var type=installer.GetType("SoundStream.Program",true);
            var flags=BindingFlags.Static | BindingFlags.NonPublic;
            string folder=(string)type.GetField("DefaultFolder",flags).GetValue(null);
            Check(folder==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","SoundStream"),
                "Per-user destination");
            using(var xaml=installer.GetManifestResourceStream("Wizard.xaml")) {
                var win=(Window)XamlReader.Load(xaml);
                Check(win.FindName("Folder")!=null && win.FindName("Primary")!=null && win.FindName("MicChoice")==null,
                    "Setup window loads without audio options");
                Check(win.FindName("License") is Button && win.FindName("Consent") is TextBlock, "License available in setup before installation");
                var body=(ScrollViewer)win.FindName("Body");
                ((TextBlock)win.FindName("UpdateNote")).Visibility=Visibility.Visible;
                body.MaxHeight=113;
                Tests.Render(win,"build/wizard-scroll.png",590,285);
                var bar=(ScrollBar)body.Template.FindName("PART_VerticalScrollBar",body);
                Check(bar.Visibility==Visibility.Visible && bar.OverridesDefaultStyle && bar.Track!=null,
                    "Short installer window uses the shared scrollbar");
                win.Close();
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
