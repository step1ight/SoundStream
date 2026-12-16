using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SoundStream
{
    internal enum CaptureState { Checking, Available, OlderWindows, Failed, TimedOut }

    internal sealed class CaptureSupport
    {
        internal readonly int Build;
        internal readonly CaptureState State;
        internal readonly int Error;
        internal readonly bool Media;

        internal CaptureSupport(int build, CaptureState state, bool media, int error=0)
        {
            Build=build;
            State=state;
            Media=media;
            Error=error;
        }

        // Some Windows 10 releases implement process capture earlier than
        // Microsoft's documented minimum. Never infer success from a build number.
        internal static CaptureSupport Test(int build, Action probe, bool media)
        {
            if(build>0 && build<19041)
                return new CaptureSupport(build,CaptureState.OlderWindows,media);
            try {
                probe();
                return new CaptureSupport(build,CaptureState.Available,media);
            } catch (TimeoutException) {
                return new CaptureSupport(build,CaptureState.TimedOut,media);
            } catch (Exception ex) {
                return new CaptureSupport(build,CaptureState.Failed,media,ex.GetBaseException().HResult);
            }
        }

        internal string Platform {
            get { return (Build>=22000?"Windows 11":Build>=10240?"Windows 10":"Windows")+" · "+Build; }
        }

        internal string Status {
            get {
                switch(State) {
                    case CaptureState.Checking: return Ui.T("Проверяю захват приложения…","Checking app capture…");
                    case CaptureState.Available: return Ui.T("Захват приложения доступен","App capture available");
                    case CaptureState.OlderWindows: return Ui.T("Для захвата приложения нужна Windows 10 версии 2004 или новее",
                                                               "App capture requires Windows 10 version 2004 or later");
                    case CaptureState.TimedOut: return Ui.T("Windows не ответила при проверке захвата","App capture check timed out");
                    default: return Ui.T("Захват приложения недоступен","App capture unavailable")+" · 0x"+Error.ToString("X8");
                }
            }
        }

        internal string Advice {
            get {
                return (State==CaptureState.OlderWindows ? "" : Ui.T("Нажми «Обновить» для повторной проверки. ","Click Refresh to try again. "))+
                    Ui.T("«Весь звук» передаст также уведомления и голоса других людей.",
                         "All audio also shares notifications and other people's voices.");
            }
        }
    }

    internal sealed partial class Screen
    {
        // Both executables carry a Windows 10/11 supportedOS manifest.
        CaptureSupport support = new CaptureSupport(Environment.OSVersion.Version.Build,CaptureState.Checking,true);
        Task<CaptureSupport> probing;
        TextBlock compatibilityLine;
        Task initialCheck;

        void InitCompatibility()
        {
            w.Loaded+=(s,e)=>{ if(initialCheck==null) initialCheck=CheckCapture(); };
            Btn("PadsOnly").Click+=(s,e)=>{
                if(engine!=null || busy || installing || dev==null) return;
                var pad=dev.Apps.FirstOrDefault(a=>a.Pid<0);
                if(pad!=null) apps.SelectedItem=pad;
            };
        }

        async Task RefreshSources()
        {
            if(disposed || busy || installing || engine!=null) return;
            Reload();
            await CheckCapture();
        }

        async Task CheckCapture()
        {
            // Do not accumulate workers if a vendor's audio service hangs.
            if(probing!=null && !probing.IsCompleted) return;
            int build=support.Build;
            bool media=MediaReader.ComponentsPresent();
            support=new CaptureSupport(build,CaptureState.Checking,media);
            View();
            // Thread pool threads are MTA. The probe only starts and stops
            // a loopback on our own PID. It never opens the user's microphone.
            var work=Task.Run(()=>CaptureSupport.Test(build,ProcessLoopback.Probe,media));
            probing=work;
            var finished=await Task.WhenAny(work,Task.Delay(8000));
            if(disposed || closeRequested || probing!=work) return;
            support=finished==work ? await work : new CaptureSupport(build,CaptureState.TimedOut,media);
            View();
        }

        bool BlockedSource {
            get {
                var app=apps.SelectedItem as AppChoice;
                return all.IsChecked!=true && app!=null && app.Pid>0 && support.State!=CaptureState.Available;
            }
        }

        void ShowCompatibility()
        {
            bool waiting=support.State==CaptureState.Checking;
            bool available=support.State==CaptureState.Available;
            if(compatibilityLine!=null) {
                compatibilityLine.Text=support.Platform+"   ·   "+support.Status;
                if(!support.Media) compatibilityLine.Text+=Ui.T("\nДля звуковых файлов в Windows N установи Media Feature Pack.",
                                                                "\nFor audio files on Windows N, install the Media Feature Pack.");
                compatibilityLine.Foreground=Color(!support.Media || (!waiting && !available) ? "#FFC087" : "#B5BFCD");
            }
            bool warn=!waiting && !available && all.IsChecked!=true &&
                (apps.SelectedItem==null || BlockedSource);
            Get<Border>("CaptureNotice").Visibility=warn ? Visibility.Visible : Visibility.Collapsed;
            if(warn) {
                Text("CaptureIssue").Text=support.Status;
                Text("CaptureTip").Text=support.Advice;
                Btn("PadsOnly").Content=Ui.T("Только саундпад","Soundboard only");
                Btn("PadsOnly").IsEnabled=engine==null && !busy && !installing && dev.Apps.Any(a=>a.Pid<0);
            }
            if(BlockedSource && engine==null) {
                check.IsEnabled=false;
                if(!NeedsSetup) go.IsEnabled=false;
            }
        }
    }
}
