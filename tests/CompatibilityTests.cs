using System;
using System.Windows;
using System.Windows.Controls;
using System.Runtime.InteropServices;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        public void TestCompatibility()
        {
            var old=support;
            var selected=apps.SelectedItem;
            var wasConfigured=configured;
            var count=0;
            Action pass=()=>count++;
            var legacy=CaptureSupport.Test(17763,pass,true);
            Must(legacy.State==CaptureState.OlderWindows && count==0,"Older Windows avoids unsupported process activation");
            foreach(var build in new[]{19041,19045,22000,26100}) {
                var result=CaptureSupport.Test(build,pass,true);
                Must(result.State==CaptureState.Available && result.Platform.StartsWith(build<22000?"Windows 10":"Windows 11"),
                    "Successful simulated activation on build "+build);
            }
            Must(count==4,"Each eligible build probes runtime support");
            var unavailable=CaptureSupport.Test(19045,()=>{throw new COMException("Not supported",unchecked((int)0x80004001));},false);
            Must(unavailable.State==CaptureState.Failed && unavailable.Status.Contains("0x80004001") && !unavailable.Media,
                "Windows 10 N reports the actual HRESULT independently of media support");
            var timeout=CaptureSupport.Test(26100,()=>{throw new TimeoutException();},true);
            Must(timeout.State==CaptureState.TimedOut,"Windows 11 timeout is not treated as supported");
            try {
                configured=true;
                support=unavailable;
                View();
                Must(BlockedSource && !check.IsEnabled && !go.IsEnabled && apps.SelectedItem==selected && all.IsChecked!=true &&
                    Get<Border>("CaptureNotice").Visibility==Visibility.Visible,"Unavailable app capture never selects the desktop or starts a mix");
                var viewer=(ScrollViewer)w.Content;
                viewer.MaxWidth=690;
                Tests.Render(w,"build/compatibility-ru.png",690,820);
                viewer.MaxWidth=Double.PositiveInfinity;
                ChangeLanguage(true);
                Must(Text("CaptureIssue").Text.Contains("unavailable") && Text("CaptureTip").Text.Contains("notifications"),
                    "The fallback notice follows language changes and warns about desktop audio");
                Btn("PadsOnly").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Must(((AppChoice)apps.SelectedItem).Pid<0 && !BlockedSource && check.IsEnabled && go.IsEnabled && single.IsChecked==true,
                    "Explicit soundboard selection works without process loopback");
                apps.SelectedItem=selected;
                all.IsChecked=true;
                Must(!BlockedSource && check.IsEnabled && go.IsEnabled && speakers.Visibility==Visibility.Visible,
                    "All audio remains a manual choice");
                single.IsChecked=true;
                support=timeout;
                View();
                Must(BlockedSource && apps.SelectedItem==selected && !check.IsEnabled,"A timeout blocks only the affected source");
                support=CaptureSupport.Test(19045,pass,true);
                View();
                Must(!BlockedSource && check.IsEnabled && go.IsEnabled && apps.SelectedItem==selected &&
                    Get<Border>("CaptureNotice").Visibility==Visibility.Collapsed,"Recovery preserves the selected app");
            } finally {
                support=old;
                configured=wasConfigured;
                ChangeLanguage(false);
                View();
            }
        }
    }
}
