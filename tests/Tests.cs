using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;

namespace SoundStream
{
    internal static class Tests
    {
        static void Assert(bool test, string what)
        {
            if (!test) throw new Exception(what);
            Console.WriteLine("OK  " + what);
        }

        [STAThread] public static int Main(string[] args)
        {
            try { Test(args); return 0; }
            catch(Exception e) { Console.WriteLine(e); return 1; }
        }

        internal static void Render(Window w, string file, int width, int height)
        {
            RenderElement((FrameworkElement)w.Content,w.Background,file,width,height);
        }
        internal static void RenderElement(FrameworkElement root, Brush background, string file,int width,int height)
        {
            if(!root.IsInitialized) {root.BeginInit();root.EndInit();}
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));
            root.UpdateLayout();
            var view = new DrawingVisual();
            using (var ctx = view.RenderOpen()) {
                ctx.DrawRectangle(background,null,new Rect(0,0,width,height));
                ctx.DrawRectangle(new VisualBrush(root) { AutoLayoutContent=false, Stretch=Stretch.None, AlignmentX=AlignmentX.Center, AlignmentY=AlignmentY.Center }, null, new Rect(0,0,width,height));
            }
            var bmp = new RenderTargetBitmap(width,height,96,96, PixelFormats.Pbgra32);
            bmp.Render(view);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(file)) enc.Save(fs);
        }

        static void Test(string[] args)
        {
            var app = new Application();
            Theme.Install();
            Directory.CreateDirectory("build");
            var win = (Window)XamlReader.Load(new MemoryStream(Program.Resource("Window.xaml")));
            var screen = new Screen(win);
            Package.Run();
            UpdatePackageTests.Run();
            UpdateFeedTests.Run();
            if(args.Contains("live-update")) UpdateFeedTests.Live();
            string actions="";
            AudioRefresh.Apply(()=>actions+="bind ",()=>actions+="cycle ",()=>{actions+="check "; return true;},()=>actions+="undo ");
            Assert(actions=="bind cycle check ","Check refreshed graph before completing setup");
            actions="";
            try {
                AudioRefresh.Apply(()=>actions+="bind ",()=>actions+="cycle ",()=>{actions+="check ";return false;},()=>actions+="undo ");
            } catch(InvalidOperationException) { }
            Assert(actions=="bind cycle check undo cycle check ","Unbind after failed format check and confirm recovery");
            actions="";
            try {
                AudioRefresh.Apply(()=>{throw new IOException();},()=>actions+="cycle ",()=>true,()=>actions+="undo ");
            } catch(IOException) { }
            Assert(actions=="","No restart if binding was refused");
            AudioTests.Run();
            Levels.Check();
            var devices=new Devices();
            devices.Mics.Add(new Device{Id="A",Name="Microphone A"});
            devices.Mics.Add(new Device{Id="B",Name="Microphone B"});
            devices.DefaultMic="B";
            Assert(devices.AutoMic.Id=="B" && devices.AutoMic.Follow,"Auto follows Windows default");
            devices.DefaultMic="A";
            Assert(devices.AutoMic.Id=="A" && !devices.Mics[1].Follow,"Manual selection remains distinct");
            Assert(DirectSetup.From(new Device{Id="{0.0.0.00000000}."+Guid.NewGuid().ToString("B")})==null,
                   "Never target a playback endpoint");
            string folder = Path.GetFullPath("build/setting-test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                var setup = new DirectSetup(Guid.NewGuid(),folder);
                var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                setup.Files(false,sid);
                Assert(File.Exists(setup.DllPath) && File.Exists(setup.AudioPath), "Embedded effect + protected buffer deployed into temporary folder");
                using(var channel = new DirectBus(setup.AudioPath)) { channel.Send(new float[960],480); }
                setup.Files(true,sid);
                Assert(!File.Exists(setup.DllPath) && !File.Exists(setup.AudioPath), "Removed temporary effect");
                var values=new Dictionary<string,object>();
                Func<string,object> read=k=>values.ContainsKey(k)?values[k]:null;
                Action<string,object> write=(k,v)=>{ if(v==null)values.Remove(k); else values[k]=v; };
                string fx=DirectSetup.Fx;
                write(fx+7,"endpoint"); write(fx+5,"stream");
                Assert(setup.Slot(read)==6,"Use free mode effect on occupied endpoint");
                setup.Bind(read,write,6);
                Assert(setup.ClassId==(string)read(fx+6) && setup.ClassId.StartsWith("{5AF363CA-A7D1-467C-"),"Per-device effect class");
                Assert(new DirectSetup(Guid.Parse(setup.Id)).ClassId==setup.ClassId,"Stable class across runs");
                setup.Unbind(read,write,1<<6);
                Assert(values.Count==2 && (string)read(fx+5)=="stream" && (string)read(fx+7)=="endpoint","Preserve existing effects");
                write(fx+14,"composite");
                Assert(setup.Slot(read)==0,"Never replace a composite effect");
                write(fx+5,null);
                Assert(setup.Slot(read)==5,"Free stream fallback");
                try { setup.Bind(read,(k,v)=>{ if(k==fx+5) throw new IOException(); write(k,v); },5); }
                catch (IOException) { }
                Assert(read(DirectSetup.Modes+5)==null && read(fx+5)==null,"Roll back modes on failed binding");
                write(fx+14,null);
                var streamModes=new[]{"{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}"};
                var modeModes=streamModes.Concat(new[]{"{98951333-B9CD-48B1-A0A3-FF40682D73F7}","{FC1CFC9B-B9D6-4CFA-B5E0-4BB2166878B2}"}).ToArray();
                write(DirectSetup.Modes+5,streamModes);
                write(DirectSetup.Modes+6,modeModes);
                Assert(setup.Slot(read)==6 && !setup.Bind(read,write,6),"Rebind after reboot with both mode arrays and existing EFX");
                Assert((string)read(fx+6)==setup.ClassId && (string)read(fx+7)=="endpoint","Preserve endpoint effect on repair");
                setup.Unbind(read,write,0);
                Assert(ReferenceEquals(read(DirectSetup.Modes+5),streamModes) && ReferenceEquals(read(DirectSetup.Modes+6),modeModes),
                       "Do not replace or remove inherited mode lists");
                write(fx+6,"driver"); Assert(setup.Slot(read)==5 && !setup.Bind(read,write,5),"Reuse default-only stream modes");
                setup.Unbind(read,write,0);
                write(DirectSetup.Modes+5,new[]{"{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}"});
                Assert(setup.Slot(read)==0,"Do not attach to raw-only modes");
                write(fx+6,null); write(fx+1,"legacy");
                Assert(setup.Slot(read)==0,"Preserve legacy effects");
            } finally { Directory.Delete(folder,true); }
            screen.DocumentationSample();
            Render(win,"build/example.png",764,714);
            screen.TestTheme();
            screen.TestLanguages();
            screen.TestCompatibility();
            screen.Reload();
            ((RadioButton)win.FindName("All")).IsChecked = true;
            Render(win,"build/system.png",686,740);
            ((RadioButton)win.FindName("Single")).IsChecked = true;
            using(var m = new Engine(null))
            {
                m.MusicGain=1;
                m.MicGain=1;
                var mixer = new Engine.Mixer(m,48000,480,48000,48000);
                float[] stereo = Enumerable.Repeat(0.35f, 9600).ToArray();
                float[] mono = Enumerable.Repeat(0.20f,4800).ToArray();
                float[] output = new float[960];
                mixer.Music.PushStereo(stereo,4800);
                mixer.Mic.Push(mono,4800,1);
                mixer.Read(output,480,2);
                Assert(Math.Abs(output[900]-.55f) < .001 && Math.Abs(output[901]-.55f) < .001,"Music + voice with mono duplication");
                m.MusicGain=2; m.FileGain=2; mixer.Read(output,480,2);
                Assert(Math.Abs(output[900]-.9f)<.001,"Boost 2x music, unchanged voice");
                m.ReadPad = (o,n) => {for(int i=0; i<n*2; ++i)o[i]=0.91f;return n;};
                mixer.Read(output,480,2);
                Assert(output.Max() <= .9601 && m.MixPeak > .95 && m.MixPeak == 0,"Limiter, pad and peak reset");
            }
            int build=Environment.OSVersion.Version.Build;
            var real=Task.Run(()=>CaptureSupport.Test(build,ProcessLoopback.Probe,MediaReader.ComponentsPresent()));
            Assert(real.Wait(9000),"Real app capture probe finishes within time limit");
            Console.WriteLine(real.Result.Platform+" / "+real.Result.Status);
            Exception err=null;
            if(real.Result.State!=CaptureState.Available)
                Console.WriteLine("SKIP  Per-app WASAPI preview unavailable on this installation");
            else using(var m = new Engine(e=>err=e))
            {
                m.Start(Process.GetCurrentProcess().Id,null,null);
                m.ReadPad = (o,n) => { for(int i=0; i<n*2;i++)o[i]=.23f; return n; };
                Thread.Sleep(260);
                Assert(err == null && m.MixPeak >= .229 && m.MusicPeak == 0, "Real WASAPI preview of silent test process, synthetic mix, no mic, no render");
            }
            if (args.Contains("qa")) {
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                win.WindowStartupLocation=WindowStartupLocation.Manual;
                win.Left = -14000; win.Top = -14000;
                win.ShowActivated = false;
                win.ShowInTaskbar = false;
                win.Show();
                app.Dispatcher.BeginInvoke(new Action(async () => {
                    try {
                        await screen.Smoke();
                        win.Close();
                        if(Directory.Exists(Preferences.Folder))Directory.Delete(Preferences.Folder,true);
                        app.Shutdown(0);
                    }catch(Exception e){Console.WriteLine(e); Environment.Exit(1);}
                }));
                app.Run();
            }
        }
    }

    internal sealed partial class Screen
    {
        public void DocumentationSample()
        {
            support=new CaptureSupport(support.Build,CaptureState.Available,true);
            dev = new Devices {DefaultMic="demo",DefaultSpeaker="headset"};
            dev.Mics.Add(new Device { Id="demo",Name="Микрофон (USB Headset)" });
            dev.Speakers.Add(new Device { Id="headset",Name="Наушники (USB Headset)" });
            dev.Apps=new List<AppChoice> { new AppChoice { Exe="browser", Name="Яндекс Браузер", Pid=42 }, AppChoice.PadOnly() };
            apps.ItemsSource=dev.Apps; apps.SelectedIndex=0;
            speakers.ItemsSource=dev.Speakers; speakers.SelectedIndex=0;
            ShowInputs("");
            setup=new DirectSetup(Guid.Empty);
            View();
        }
        public async Task Smoke()
        {
            Reload();
            await Task.Delay(130);
            Must(initialCheck!=null,"Window load starts the Windows capability check");
            await initialCheck;
            Must(support.State!=CaptureState.Checking && !live && engine==null && bus==null && !openedMic,
                "Startup check completes without microphone, effect or transmission");
            var firstProbe=probing;
            await Execute(Command.Reload);
            Must(probing!=firstProbe && support.State!=CaptureState.Checking,"Refresh runs a new capability check");
            VerifyLiveTheme();
            await TestSettings();
            await TestUpdates();
            foreach(string page in new[]{"setup","help","listening","discord"}) {
                if (page=="setup" && setup==null) continue;
                var closeDialog = w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    var dialog=w.OwnedWindows.Cast<Window>().First(x=>x.IsVisible);
                    dialog.UpdateLayout();
                    Console.WriteLine("OK  "+page);
                    dialog.Close();
                }));
                if(page=="setup")SetupDialog();else if(page=="help")Help();else if(page=="discord")DiscordInfo();else Listening();
                await closeDialog.Task;
            }
            library.Show();
            await Task.Delay(120);
            var openLibrary=w.OwnedWindows.Cast<Window>().First(x=>x.IsVisible);
            VerifyLibraryTheme(openLibrary);
            ChangeLanguage(true);
            if(!openLibrary.Title.Contains("Sound library")) throw new Exception("Open library language");
            ChangeLanguage(false);
            Console.WriteLine("OK  Open library follows RU and EU");
            openLibrary.Close();
            single.IsChecked=true;
            apps.SelectedItem=dev.Apps.Last();
            micOn.IsChecked=false;
            var connecting=StartMix(false);
            if(!busy || engine==null || !hotkeys.Contains(DefaultKey(Command.Stop))) throw new Exception("Stop not ready");
            await Execute(Command.Stop);
            await connecting;
            if(engine!=null || live || busy) throw new Exception("Early stop was lost");
            Console.WriteLine("OK  Stop during preview startup silences and releases the mixer");
            await StartMix(false);
            if(engine==null || live || openedMic || bus!=null)throw new Exception("Invalid preview state");
            Must(RestartBlock(false)!="","Hold updates while monitoring audio");
            var same=engine;
            var sameInput=mics.SelectedItem;
            ChangeLanguage(true);
            await Task.Delay(100);
            if(engine!=same || mics.SelectedItem!=sameInput || apps.SelectedItem.ToString()!="Soundboard only" || live || bus!=null) throw new Exception("Preview changed");
            ChangeLanguage(false);
            Console.WriteLine("OK  Switching languages keeps the active preview, its source and audio devices");
            await Task.Delay(60);
            await StopMix();
            if(engine!=null || hotkeys.Count>0)throw new Exception("Failed to stop");
            Console.WriteLine("OK  Preview control flow (pad mode), no real mic or virtual device");
        }
    }
}
