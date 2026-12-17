using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        readonly DispatcherTimer updateTimer=new DispatcherTimer { Interval=TimeSpan.FromHours(6) };
        CancellationTokenSource checkingUpdate, downloadingUpdate;
        UpdateRelease available;
        UpdatePackage staged;
        bool updatesStarted, automaticUpdates, committingUpdate, checkedLatest;
        Func<string> updateError;
        Window updateWindow;
        Action renderUpdate;
        Button settingsUpdates;
        int downloadPercent;
#if QA
        // The normal test suite must not contact GitHub or run a downloaded file.
        bool qaInstalled=true;
        Func<CancellationToken,Task> qaDownload=token=>Task.Delay(0,token);
        Func<CancellationToken,Task<UpdateRelease>> fetchLatest=token=>Task.FromResult(
            new UpdateRelease(UpdatePackage.Current,new string('0',64),1));
#else
        readonly Func<CancellationToken,Task<UpdateRelease>> fetchLatest=UpdateFeed.LatestAsync;
#endif

        void InitUpdates()
        {
            automaticUpdates=prefs.Number("automaticUpdates",1)!=0;
            Btn("NewVersion").Click+=(s,e)=>ShowUpdates(false);
            updateTimer.Tick+=async (s,e)=>{
                if(automaticUpdates && updateWindow==null) await CheckForUpdates();
            };
            w.Loaded+=async (s,e)=>{
                if(updatesStarted) return;
                updatesStarted=true;
                UpdatePackage.CleanOldDownloads();
                if(!automaticUpdates) return;
                updateTimer.Start();
                await CheckForUpdates();
            };
            w.Closed+=(s,e)=>{
                updateTimer.Stop();
                if(checkingUpdate!=null) checkingUpdate.Cancel();
                if(downloadingUpdate!=null) downloadingUpdate.Cancel();
                if(staged!=null) staged.Dispose();
            };
        }

        void UpdateStatus()
        {
            if(disposed) return;
            var badge=Btn("NewVersion");
            badge.Visibility=available==null ? Visibility.Collapsed : Visibility.Visible;
            badge.IsEnabled=!installing && !busy && !openingPad && !committingUpdate;
            if(available!=null) {
                string label=Ui.T("Доступно обновление ","Update available ")+available.Tag;
                Icon("NewVersion",label,label);
            }
            if(settingsUpdates!=null) {
                settingsUpdates.Content=available==null ? Ui.T("Обновления","Updates") : Ui.T("Обновить до ","Update to ")+available.Tag;
                settingsUpdates.Foreground=Color(available==null ? "#D7E0EA":"#69E5B9");
            }
            if(renderUpdate!=null) renderUpdate();
        }

        static string UpdateFailure(Exception ex)
        {
            if(ex is TimeoutException)
                return Ui.T("GitHub не ответил вовремя. Повтори проверку позже.","GitHub timed out. Try again later.");
            if(ex is InvalidDataException)
                return Ui.T("Данные релиза или установщика не прошли проверку. Обновление остановлено.",
                            "The release files could not be verified. The update was stopped.");
            if(ex is UnauthorizedAccessException || ex is IOException)
                return Ui.T("Проверь свободное место и доступ к папке загрузки.","Check free disk space and access to the download folder.");
            return Ui.T("Не удалось связаться с GitHub. Проверь интернет или повтори попытку позже.",
                        "Could not reach GitHub. Check your connection or try again later.");
        }

        async Task CheckForUpdates()
        {
            if(disposed || closeRequested || committingUpdate || checkingUpdate!=null || downloadingUpdate!=null) return;
            var source=checkingUpdate=new CancellationTokenSource();
            updateError=null;
            UpdateStatus();
            try {
                var release=await Task.Run(()=>fetchLatest(source.Token));
                if(disposed || closeRequested || source.IsCancellationRequested) return;
                if(staged!=null && (staged.Release.Version!=release.Version || staged.Release.Sha256!=release.Sha256 || staged.Release.Size!=release.Size)) {
                    staged.Dispose();
                    staged=null;
                }
                available=release.Version>UpdatePackage.Current ? release : null;
                checkedLatest=true;
            }
            catch(Exception ex) {
                if(!source.IsCancellationRequested) updateError=()=>UpdateFailure(ex);
            }
            finally {
                checkingUpdate=null;
                source.Dispose();
                UpdateStatus();
            }
        }

        async Task DownloadUpdate()
        {
            if(available==null || downloadingUpdate!=null || checkingUpdate!=null || committingUpdate || disposed) return;
            var source=downloadingUpdate=new CancellationTokenSource();
            var release=available;
            downloadPercent=0;
            updateError=null;
            UpdateStatus();
#if !QA
            var progress=new Progress<int>(value=>{
                if(downloadingUpdate==source && !disposed) {downloadPercent=value; UpdateStatus();}
            });
#endif
            UpdatePackage candidate=null;
            try {
                candidate=new UpdatePackage(release);
#if QA
                await qaDownload(source.Token);
#else
                await Task.Run(()=>candidate.DownloadAsync(progress,source.Token));
#endif
                if(disposed || closeRequested || source.IsCancellationRequested || available!=release) return;
                staged=candidate;
                candidate=null;
            }
            catch(Exception ex) {
                if(!source.IsCancellationRequested) updateError=()=>UpdateFailure(ex);
            }
            finally {
                if(candidate!=null) candidate.Dispose();
                downloadingUpdate=null;
                source.Dispose();
                UpdateStatus();
            }
        }

        string RestartBlock(bool unsaved)
        {
            if(engine!=null || bus!=null || live || player.Playing || busy || openingPad)
                return Ui.T("Останови передачу, проверку звука и воспроизведение файлов перед обновлением.",
                            "Stop streaming, testing levels and playing clips before updating.");
            if(unsaved)
                return Ui.T("Сохрани или отмени изменения в настройках перед обновлением.",
                            "Save or cancel your settings changes before updating.");
            if(installing || setupShown || refreshing || typing || library.IsBinding || capture!=null ||
                w.OwnedWindows.Cast<Window>().Any(x=>x.IsVisible && x!=settings && x!=updateWindow))
                return Ui.T("Закрой библиотеку и другие окна SoundStream перед обновлением.",
                            "Close the library and other SoundStream windows before updating.");
            return "";
        }

        void InstallUpdate(bool unsaved)
        {
            if(disposed || closeRequested || committingUpdate || checkingUpdate!=null || downloadingUpdate!=null ||
                staged==null || updateWindow==null || !updateWindow.IsEnabled) return;
            string block=RestartBlock(unsaved);
            if(block!="") {UpdateStatus(); return;}
            // No await or nested dialog between the final idle check and handoff.
            committingUpdate=true;
            try {
#if QA
                throw new InvalidOperationException("QA cannot start a setup process");
#else
                staged.Start();
#endif
            }
            catch(Exception) {
                committingUpdate=false;
                staged.Dispose();
                staged=null;
                updateError=()=>Ui.T("Не удалось запустить установщик. Повтори проверку или скачай его с GitHub.",
                                 "Could not start setup. Try checking again or download it from GitHub.");
                UpdateStatus();
                return;
            }
#if !QA
            updateWindow.Close();
            if(settings!=null) settings.Close();
            w.Close();
#endif
        }

        void ShowUpdates(bool unsaved)
        {
            if(updateWindow!=null || disposed || busy || openingPad || installing || committingUpdate || library.IsBinding) return;
            StackPanel panel;
            var dlg=Guide(Ui.T("Обновления","Updates"),out panel);
            updateWindow=dlg;
            dlg.Width=Math.Min(546,SystemParameters.WorkArea.Width-12);
            try {
                var card=new StackPanel { Margin=new Thickness(15,12,15,14) };
                panel.Children.Add(new Border {Background=Color("#1B1F25"),CornerRadius=new CornerRadius(12),
                    BorderBrush=Color("#2C333C"),BorderThickness=new Thickness(1),Margin=new Thickness(0,14,0,1),Child=card});
                var installed=Line(card,"SoundStream "+UpdatePackage.Current.ToString(3),false);
                installed.Foreground=Color("#B5BFCD"); installed.Margin=new Thickness(0); installed.FontSize=13;
                var status=Line(card,"",true);
                status.Name="UpdateStatus"; status.Margin=new Thickness(0,4,0,0); status.FontSize=17;
                var detail=Line(card,"",false);
                detail.FontSize=13; detail.LineHeight=19;
                var fill=new Border { Background=Color("#69E5B9"),CornerRadius=new CornerRadius(3),
                    RenderTransformOrigin=new Point(0,0),RenderTransform=new ScaleTransform(0,1) };
                var bar=new Border { Height=5,CornerRadius=new CornerRadius(3),Background=Color("#343B46"),
                    Child=fill,Margin=new Thickness(0,12,0,1) };
                card.Children.Add(bar);

                var auto=SettingSwitch(panel,"AutoUpdates",automaticUpdates);
                LabelSwitch(auto,Ui.T("Проверять обновления автоматически","Check for updates automatically"));
                var note=Line(panel,Ui.T("При запуске и каждые 6 часов SoundStream проверяет новые версии на GitHub. Скачивание и перезапуск выполняются по твоей команде.",
                    "SoundStream checks GitHub at startup and every 6 hours. Downloads and restarts require your approval."),false);
                note.FontSize=13; note.LineHeight=19; note.Foreground=Color("#AAB6C7");
                var actions=new DockPanel { LastChildFill=false,Margin=new Thickness(0,7,0,0) };
                panel.Children.Add(actions);
                var primary=Option(actions,"",null,true);
                primary.Name="UpdateAction"; primary.Margin=new Thickness(8,10,0,0);
                DockPanel.SetDock(primary,Dock.Right);
                var close=Option(actions,Ui.T("Закрыть","Close"),dlg.Close,false);
                close.IsCancel=true; close.Name="UpdateClose"; close.Margin=new Thickness(8,10,0,0);
                DockPanel.SetDock(close,Dock.Right);
                const string project="https://github.com/step1ight/SoundStream/";
                var notes=Option(actions,"GitHub ↗",()=>Open(staged!=null ? project+"blob/"+staged.Release.Tag+"/LICENSE" :
                    project+"releases/"+(available==null ? "latest" : "tag/"+available.Tag)),false);
                notes.Background=Brushes.Transparent; notes.Foreground=Color("#B9C8D9");
#if QA
                bool installedHere=qaInstalled;
#else
                bool installedHere=UpdatePackage.CanUpgrade();
#endif
                renderUpdate=()=>{
                    bool downloading=downloadingUpdate!=null, checking=checkingUpdate!=null;
                    bool ready=staged!=null, offer=available!=null;
                    string block=ready ? RestartBlock(unsaved) : "";
                    bool error=updateError!=null;
                    notes.Content=ready ? Ui.T("Лицензия ↗","License ↗") : "GitHub ↗";
                    notes.ToolTip=ready ? Ui.T("Лицензия новой версии на GitHub","New version's license on GitHub") :
                        Ui.T("Описание релиза на GitHub","Release notes on GitHub");
                    string retry=Ui.T("Проверить снова","Check again");
                    primary.Content=downloading ? Ui.T("Отменить","Cancel download") :
                        checking ? Ui.T("Проверяю…","Checking…") : error ? retry :
                        ready ? Ui.T("Обновить и перезапустить","Update and restart") :
                        offer ? (installedHere ? Ui.T("Скачать обновление","Download update") : Ui.T("Открыть релиз","Open release")) :
                        Ui.T("Проверить обновления","Check for updates");
                    primary.IsEnabled=!checking && (error || !ready || block=="");
                    status.Text=checking ? Ui.T("Проверяю GitHub…","Checking GitHub…") :
                        downloading ? Ui.T("Скачиваю установщик","Downloading setup")+" · "+downloadPercent+"%" :
                        error ? Ui.T("Обновление недоступно","Update unavailable") :
                        ready ? Ui.T("Готово к установке · ","Ready to install · ")+available.Tag :
                        offer ? Ui.T("Доступна версия ","Version available · ")+available.Version.ToString(3) :
                        checkedLatest ? Ui.T("Установлена актуальная версия","You're up to date") :
                        Ui.T("Проверка обновлений","Check for updates");
                    status.Foreground=Color(error ? "#FFB884" : "#69E5B9");
                    detail.Text=error ? updateError() : checking || downloading ? "" :
                        ready ? (block!="" ? block : Ui.T("Настройки и библиотека сохранятся. Нажимая «Обновить и перезапустить», ты принимаешь лицензию новой версии.",
                            "Your settings and library will be preserved. By clicking “Update and restart”, you accept the license for the new version.")) :
                        offer ? (installedHere ? Ui.T("После загрузки SoundStream проверит установщик. Для перезапуска понадобится ещё одно нажатие.",
                            "SoundStream will verify the downloaded installer. You can then choose when to restart.") :
                            Ui.T("Для обновления из приложения запусти установленный SoundStream без прав администратора. Также можно скачать установщик на GitHub.",
                                "For in-app updates, run the installed SoundStream without administrator rights. You can also get setup from GitHub.")) : "";
                    detail.Visibility=detail.Text=="" ? Visibility.Collapsed : Visibility.Visible;
                    bar.Visibility=downloading ? Visibility.Visible : Visibility.Collapsed;
                    ((ScaleTransform)fill.RenderTransform).ScaleX=downloadPercent/100.0;
                };
                auto.Click+=async (s,e)=>{
                    bool value=auto.IsChecked==true;
                    prefs.Put("automaticUpdates",value ? 1 : 0);
                    if(!prefs.Save()) {
                        prefs.Put("automaticUpdates",automaticUpdates ? 1 : 0);
                        auto.IsChecked=automaticUpdates;
                        Message(Ui.T("Не удалось сохранить настройку обновлений.","Could not save the update preference."));
                        return;
                    }
                    automaticUpdates=value;
                    if(!value) {
                        updateTimer.Stop();
                        if(checkingUpdate!=null) checkingUpdate.Cancel();
                    } else {
                        updateTimer.Start();
                        if(staged==null && available==null) await CheckForUpdates();
                    }
                };
                primary.Click+=async (s,e)=>{
                    if(downloadingUpdate!=null) {downloadingUpdate.Cancel(); return;}
                    if(checkingUpdate!=null) return;
                    if(updateError!=null || available==null) await CheckForUpdates();
                    else if(!installedHere) notes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else if(staged==null) await DownloadUpdate();
                    else InstallUpdate(unsaved);
                };
                UpdateStatus();
                dlg.ShowDialog();
            } finally {
                renderUpdate=null;
                updateWindow=null;
                if(downloadingUpdate!=null) downloadingUpdate.Cancel();
            }
        }
    }
}
