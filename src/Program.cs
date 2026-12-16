using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("SoundStream")]
[assembly: AssemblyProduct("SoundStream")]
[assembly: AssemblyDescription("Music, soundboard and voice for your microphone")]
[assembly: AssemblyVersion("1.4.2.0")]
[assembly: AssemblyCopyright("Copyright © 2026 step1ight")]

namespace SoundStream
{
    internal static class Program
    {
        public static byte[] Resource(string name)
        {
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream(name))
            using (var data = new MemoryStream()) { stream.CopyTo(data); return data.ToArray(); }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Ui.Load();
            if (args.Length != 0) {
                Guid id;
                if (args.Length==2 && args[0]=="--test-input" && Guid.TryParseExact(args[1],"N",out id)) {
                    bool alone;
                    using(var guard=new Mutex(true,@"Local\SoundStream.Desktop.17D9F58F",out alone))
                        return alone ? InputProbe.Check(id) : InputProbe.Busy;
                }
                if (args.Length != 3 || (args[0] != "--attach" && args[0] != "--detach") ||
                    !Guid.TryParseExact(args[1],"N",out id)) return 2;
                try {
                    new DirectSetup(id).Change(args[0]=="--detach",new System.Security.Principal.SecurityIdentifier(args[2]));
                    return 0;
                } catch (Exception ex) {
                    ThemeDialog.Show(ex.Message, Ui.T("SoundStream · Настройка микрофона","SoundStream · Microphone setup"),MessageBoxButton.OK,MessageBoxImage.Error);
                    return 1;
                }
            }
            bool first;
            using (var singleton = new Mutex(true, @"Local\SoundStream.Desktop.17D9F58F", out first))
            {
                if (!first)
                {
                    var existing = FindWindow(null, "SoundStream");
                    if (existing != IntPtr.Zero) { if (IsIconic(existing)) ShowWindow(existing, 9); SetForegroundWindow(existing); }
                    return 0;
                }
                try { return Launch(); }
                catch (Exception ex)
                {
                    ThemeDialog.Show(ex.GetBaseException().Message, "SoundStream", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }

        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls,string title);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int flag);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Launch()
        {
            var app = new Application();
            Theme.Install();
            var win = (Window)XamlReader.Load(new MemoryStream(Resource("Window.xaml")));
            var screen = new Screen(win);
            app.DispatcherUnhandledException += (s, e) => {
                e.Handled = true;
                screen.Fault(e.Exception);
            };
            return app.Run(win);
        }
    }
}
