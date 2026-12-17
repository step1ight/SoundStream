using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        void VisitUpdates(Window parent,Action<Window,Button> test)
        {
            Exception failure=null;
            bool opened=false;
            var callback=w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try {
                    var d=updateWindow;
                    d.UpdateLayout();
                    opened=true;
                    test(d,Elements(d).OfType<Button>().Single(b=>b.Name=="UpdateAction"));
                } catch(Exception ex) { failure=ex; }
                finally { if(updateWindow!=null && updateWindow.IsVisible) updateWindow.Close(); }
            }));
            Click(parent,parent==w ? "NewVersion" : "Updates");
            if(!opened) callback.Abort();
            if(failure!=null) throw failure;
            if(!opened) throw new InvalidOperationException("Updates did not open");
        }

        async Task TestUpdates()
        {
            for(int i=0;i<100 && checkingUpdate!=null;i++) await Task.Delay(20);
            Must(checkedLatest && automaticUpdates && updateTimer.IsEnabled && updateTimer.Interval==TimeSpan.FromHours(6) &&
                 Btn("NewVersion").Visibility==Visibility.Collapsed,"Check at startup and every six hours without prompting on current version");
            bool english=Ui.English;
            var original=fetchLatest;
            var complete=qaDownload;
            ChangeLanguage(false);
            fetchLatest=token=>{throw new HttpRequestException();};
            await CheckForUpdates();
            Must(updateError!=null && updateWindow==null && Btn("NewVersion").Visibility==Visibility.Collapsed,
                "Network failure stays in Settings");
            ChangeLanguage(true);
            await InSettings(s=>VisitUpdates(s,(d,b)=>{
                Must((string)b.Content=="Check again" && Elements(d).OfType<TextBlock>().Any(t=>t.Text.StartsWith("Could not reach GitHub")),
                    "A previous connection failure follows language changes");
            }));
            var release=new UpdateRelease(new Version(UpdatePackage.Current.Major+1,0,0,0),new string('a',64),100);
            fetchLatest=token=>Task.FromResult(release);
            await CheckForUpdates();
            Must(available==release && staged==null && Btn("NewVersion").IsVisible,"A newer release shows a header icon without downloading");
            qaInstalled=false;
            VisitUpdates(w,(d,b)=>Must((string)b.Content=="Open release","Manual fallback outside the installed application"));
            qaInstalled=true;
            await InSettings(s=>VisitUpdates(s,(d,b)=>{
                Tests.Render(d,"build/updates-en.png",(int)((FrameworkElement)d.Content).ActualWidth,(int)((FrameworkElement)d.Content).ActualHeight);
                var toggle=Elements(d).OfType<ToggleButton>().Single(x=>x.Name=="AutoUpdates");
                toggle.IsChecked=false;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Must(!updateTimer.IsEnabled && new Preferences().Number("automaticUpdates",1)==0,"Persist opt-out and stop the update timer");
                toggle.IsChecked=true;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Must(updateTimer.IsEnabled && new Preferences().Number("automaticUpdates",0)==1,"Resume automatic update checks");
                qaDownload=token=>Task.Delay(10000,token);
                Click(d,"UpdateAction");
                Must((string)b.Content=="Cancel download" && downloadingUpdate!=null,"Cancellable download in Settings");
                Click(d,"UpdateAction");
            }));
            for(int i=0;i<100 && downloadingUpdate!=null;i++) await Task.Delay(20);
            Must(downloadingUpdate==null && staged==null && updateError==null,"Cancel download without keeping an installer");
            qaDownload=complete;
            ChangeLanguage(false);
            VisitUpdates(w,(d,b)=>{
                Click(d,"UpdateAction");
                d.UpdateLayout();
                Must(staged!=null && b.IsEnabled && (string)b.Content=="Обновить и перезапустить" && !committingUpdate,
                    "Separate action required to install after download");
                Tests.Render(d,"build/updates-ru.png",(int)((FrameworkElement)d.Content).ActualWidth,(int)((FrameworkElement)d.Content).ActualHeight);
            });
            await InSettings(s=>{
                var pin=Elements(s).OfType<ToggleButton>().Single(x=>x.Name=="Pin");
                pin.IsChecked=!(pin.IsChecked==true);
                VisitUpdates(s,(d,b)=>Must(!b.IsEnabled && Elements(d).OfType<TextBlock>().Any(t=>t.Text.Contains("Сохрани")),
                    "Pending settings prevent restart"));
            });
            fetchLatest=original;
            await CheckForUpdates();
            Must(available==null && staged==null && !Btn("NewVersion").IsVisible,"Withdrawing a release clears the staged package and badge");
            ChangeLanguage(english);
        }
    }
}
