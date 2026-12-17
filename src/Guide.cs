using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Linq;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        Window Guide(string title, out StackPanel panel)
        {
            panel = new StackPanel { Margin = new Thickness(23,16,23,20) };
            var window = new Window {
                Title = "SoundStream  ·  " + title, Owner=settings ?? w, Width=604,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                ResizeMode=ResizeMode.NoResize, ShowInTaskbar=false,
                SizeToContent=SizeToContent.Height, MaxHeight=Math.Min(845,SystemParameters.WorkArea.Height - 10),
                Background=w.Background, Foreground=w.Foreground, FontFamily=w.FontFamily, FontSize=14,
                Content=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=panel }
            };
            window.Resources.MergedDictionaries.Add(w.Resources);
            window.SourceInitialized += (s,e) => {
                int dark = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,20,ref dark,4);
            };
            panel.Children.Add(new TextBlock { Text=title, FontSize=22, FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap });
            return window;
        }
        TextBlock Line(Panel panel,string text,bool title)
        {
            var t = new TextBlock { Text=text, Foreground=Color(title ? "#69E5B9":"#D0D6DF"),
                FontWeight=title ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping=TextWrapping.Wrap,
                LineHeight=21, Margin=new Thickness(0,title?15:5,0,0) };
            panel.Children.Add(t);
            return t;
        }
        Button Option(Panel panel, string title, Action run, bool main)
        {
            var b = new Button { Content=title, Padding=new Thickness(12,7,12,7), FontSize=13,
                Margin = new Thickness(0,10,8,0), Style=(Style)w.Resources[typeof(Button)] };
            if (main) { b.Background=Color("#69E5B9"); b.Foreground=Color("#112722"); }
            if (run != null) b.Click += (s,e) => run();
            panel.Children.Add(b);
            return b;
        }

        Device Listener()
        {
            string id = prefs.Get("listen");
            if (String.IsNullOrEmpty(id)) id=dev.DefaultSpeaker;
            return dev.Speakers.FirstOrDefault(x=>x.Id==id);
        }

        void Listening()
        {
            if (openingPad || busy || installing || disposed) return;
            StackPanel content;
            var dlg=Guide(Ui.T("Звук в наушниках","Headphone output"),out content);
            Line(content,Ui.T("Где проигрывать файлы из библиотеки","Where to play sounds from the library"),true);
            var choices=dev.Speakers.ToList();
            var system=choices.FirstOrDefault(d=>d.Id==dev.DefaultSpeaker);
            if(system!=null) choices.Insert(0,new Device{ Id=system.Id,Follow=true,AutoInput=system });
            string saved=prefs.Get("listen");
            var list=new ComboBox { ItemsSource=choices, Margin=new Thickness(0,10,0,4),
                SelectedItem=choices.FirstOrDefault(x=>String.IsNullOrEmpty(saved)?x.Follow:!x.Follow && x.Id==saved) };
            content.Children.Add(list);
            Line(content,Ui.T("Выбор подействует со следующего файла. Браузер и другие программы продолжат играть на своём выходе.",
                "This applies to the next sound you play. Your browser and other apps will keep their current output."),false);
            if (all.IsChecked == true)
                Line(content,Ui.T("Если этот выход выбран в режиме «Весь звук», файлы попадут в микс вместе с остальными звуками устройства.",
                    "If you select the same output in All audio, the mix will include these sounds along with everything else playing on that device."),false);
            if(choices.Count==0) Line(content,Ui.T("Подключи наушники и нажми значок обновления вверху главного окна.",
                "Connect your headphones and click the refresh icon at the top of the main window."),true);
            var row=new WrapPanel();
            content.Children.Add(row);
            var ok=Option(row,Ui.T("Сохранить","Save"),()=>{
                var value=(Device)list.SelectedItem;
                prefs.Put("listen",value.Follow ? "" : value.Id);
                Save(); View(); dlg.Close();
            },true);
            ok.IsEnabled=list.SelectedItem!=null;
            list.SelectionChanged+=(s,e)=>ok.IsEnabled=list.SelectedItem!=null;
            Option(row,Ui.T("Отмена","Cancel"),()=>dlg.Close(),false).IsCancel=true;
            dlg.ShowDialog();
        }

        void Help()
        {
            StackPanel content;
            var help = Guide(Ui.T("Музыка и голос в микрофоне","Mix music and voice"),out content);
            Line(content,Ui.T("1    Выбери источник","1    Choose a source"),true);
            Line(content,Ui.T("Включи музыку в браузере и выбери его в разделе «Приложение». В микс попадёт звук всех вкладок. Если браузера нет в списке, нажми значок обновления вверху окна.",
                "Play music in your browser and select it under App. The mix includes audio from all tabs. If the browser is missing, click the refresh icon at the top of the window."),false);
            Line(content,Ui.T("При запуске SoundStream проверяет захват звука одного приложения без доступа к микрофону. Результат виден в настройках. Чтобы повторить проверку, нажми «Обновить» в главном окне.",
                "At startup SoundStream checks app capture without opening the microphone. See Settings for the result. Click Refresh in the main window to test again."),false);
            Line(content,Ui.T("«Весь звук» захватывает всё, что играет на выбранном выходе, включая уведомления и голоса других игроков. Чтобы избежать эха, выбери отдельный плеер или браузер.",
                "All audio captures everything playing on the selected output, including notifications and other players’ voices. Pick a single player or browser to avoid echo."),false);
            Line(content,Ui.T("2    Проверь уровни","2    Check the levels"),true);
            Line(content,Ui.T("Выбери микрофон в разделе «Голос». «Авто» берёт системный вход Windows перед каждым запуском. Нажми «Проверить», включи музыку и скажи пару слов. Во время проверки музыка не передаётся в микрофон.",
                "Select a microphone under Voice. Auto uses the Windows default input at the start of each session. Click Check levels, play music and say a few words. This check keeps music out of the microphone."),false);
            Line(content,Ui.T("Если приложение звучит тихо, включи «Авто» под списком программ и начни со 100 %. Рядом видно усиление в дБ. Для файлов саундпада громкость в наушниках и в микрофоне регулируется отдельно.",
                "If the app is quiet, enable Auto below the app list and start at 100%. The gain appears in dB. The soundboard has separate volume controls for your headphones and microphone."),false);
            Line(content,Ui.T("3    Подключи эффект и начни передачу","3    Connect the effect and start streaming"),true);
            Line(content,Ui.T("Заверши проверку уровней. Если нужно подключить эффект, сначала останови важные записи. Нажми «Подключить эффект» или «Восстановить» и подтверди запрос администратора. SoundStream перезапустит службу Windows Audio. Звук во всех программах прервётся на несколько секунд.",
                "End the level check. If you need to connect the effect, stop any important recordings first. Click Connect effect or Repair and approve the administrator prompt. SoundStream restarts the Windows Audio service, which interrupts audio in all apps for a few seconds."),false);
            Line(content,Ui.T("SoundStream проверит микрофон без записи голоса. После успешной проверки нажми «Начать передачу». В игре, программе записи или голосовом чате выбери этот же микрофон. В наушниках музыка продолжит играть как обычно.",
                "SoundStream checks your microphone without recording your voice. Once the check succeeds, click Start streaming. Use the same microphone in your game, recording app or voice chat. Music will keep playing in your headphones as usual."),false);
            Line(content,Ui.T("Если отключишь голос в SoundStream, он останется заглушённым только на время передачи. После остановки микрофон снова работает как обычно.",
                "Muting your voice in SoundStream only applies while streaming. When you stop, your microphone works as usual."),false);
            Line(content,Ui.T("Саундпад и горячие клавиши","Soundboard and hotkeys"),true);
            Line(content,Ui.T("Добавь MP3, WAV или M4A в библиотеку и назначь клавиши для звуков. Первые четыре файла появятся на главной панели. Значок наушников открывает выбор выхода. Для передачи файлов без браузера выбери «Только саундпад».",
                "Add MP3, WAV or M4A files to the library and assign hotkeys. The first four files appear on the main panel. Click the headphones icon to choose an output. To stream files without a browser, select Soundboard only."),false);
            Line(content,Ui.T("Чтобы изменить клавиши команд, нажми шестерёнку вверху окна. В настройках переключатель RU/EU меняет язык, а значок «?» открывает эту справку.",
                "Click the gear icon to change command shortcuts. In Settings, use RU/EU to change the language or click the question mark for help."),false);
            Line(content,Ui.T("В разделе «Настройки → Обновления» можно проверить GitHub вручную, отключить автопроверку или установить новую версию. Перед перезапуском останови передачу и воспроизведение файлов.",
                "Use Settings → Updates to check GitHub manually, turn off automatic checks or install a new version. Stop streaming and playing clips before restarting."),false);
            var bindings = Commands.Where(c => !String.IsNullOrEmpty(ShortcutText(c)))
                .Select(c => ShortcutText(c) + "    " + TitleOf(c)).ToArray();
            if (bindings.Length > 0) Line(content,String.Join("\n",bindings),false);
            if (!String.IsNullOrEmpty(missedKeys)) Line(content,Ui.T("Не удалось назначить клавиши — ","Shortcuts unavailable — ") + missedKeys,false);
            Line(content,Ui.T("Если музыку не слышно","If music is missing"),true);
            Line(content,Ui.T("Проверь доступ к микрофону и улучшения звука в Windows. Значок Discord вверху окна открывает проверку входа и подсказки. Некоторые плееры запрещают захват. Программы с прямым доступом к устройству могут обходить эффекты.",
                "Check microphone access and audio enhancements in Windows. Click the Discord icon at the top for an input check and tips. Some players block capture. Apps that access the device directly may bypass effects."),false);
            Line(content,Ui.T("Windows может заблокировать неподписанный эффект. Если он отключился, нажми «Восстановить». Если эффект снова не отвечает, его можно отключить в главном окне. Оставь защиту Windows включённой.",
                "Windows may block an unsigned effect. If the effect disconnects, click Repair. If it still does not respond, disconnect it in the main window. Keep Windows security features enabled."),false);
            content.Children.Add(new TextBlock { Text=Ui.T("Автор оригинальной программы SoundStream — step1ight", "Original author of SoundStream — step1ight") + "\nhttps://github.com/step1ight/SoundStream", TextWrapping=TextWrapping.Wrap, Foreground=Color("#A1ADBF"),
                FontSize=13, Margin=new Thickness(0,16,0,0) });
            var actions=new WrapPanel(); content.Children.Add(actions);
            Option(actions,Ui.T("Параметры звука","Sound settings"),()=>Open("ms-settings:sound"),false);
            Option(actions,Ui.T("Лицензия","License"),()=>LicenseView.Show(help),false);
            Option(actions,Ui.T("Понятно","Got it"),()=>help.Close(),true).IsCancel=true;
            help.ShowDialog();
        }

        async Task ConnectSelected()
        {
            if (setup==null || busy || openingPad || installing || engine!=null || disposed) return;
            var selected=setup;
            installing=true;
            Save();
            View();
            try {
                await Task.Run(()=>{ player.Stop(); selected.Request(false); });
                Text("EffectStatus").Text=Ui.T("Проверка…","Checking…");
                Text("OutputInfo").Text=Ui.T("Проверяю связь без музыки и записи голоса.","Checking the connection without music or voice recording.");
                var result=await Task.Run(()=>InputProbe.Check(Guid.ParseExact(selected.Id,"N")));
                if (result==InputProbe.Ok) {
                    failedEffectId=null;
                    verifiedId=selected.Id;
                } else {
                    verifiedId=null;
                    failedEffectId=result==InputProbe.NoResponse ? selected.Id : null;
                    Message(InputProbe.Message(result));
                }
            } catch(OperationCanceledException) { }
            catch(Exception ex) { Message(ex.Message); }
            finally {
                installing=false;
                SetTarget();
                View();
                if (pendingDevices) DevicesChanged();
            }
        }

        void SetupDialog(bool detach=false)
        {
            if (busy || engine!=null || installing || openingPad || setupShown) return;
            var d=mics.SelectedItem as Device;
            if(d==null || setup==null) return;
            SetTarget();
            if(configError!="") { Message(configError); return; }
            var selected=setup;
            bool remove=detach && registered;
            StackPanel content;
            var dlg=Guide(remove?Ui.T("Отключить эффект SoundStream","Disconnect the SoundStream effect"):
                Ui.T("Проверка микрофона","Microphone check"),out content);
            Line(content,(d.AutoInput ?? d).ShortName,true);
            Line(content, remove ?
                Ui.T("Отключится только эффект SoundStream для выбранного микрофона. Windows запросит права администратора. При перезапуске службы Windows Audio звук во всех приложениях прервётся на несколько секунд. Сначала останови важные записи.",
                    "This disconnects only the SoundStream effect on the selected microphone. Windows will ask for administrator permission. Restarting Windows Audio interrupts audio in all apps for a few seconds. Stop any important recordings first.") :
                Ui.T("После подключения SoundStream проверяет эффект без записи голоса. Передачу нужно запустить отдельно.",
                    "After setup, SoundStream checks the effect without recording your voice. You start streaming separately."),false);
            var row=new WrapPanel();
            content.Children.Add(row);
            if(remove) {
                var apply=Option(row,Ui.T("Отключить эффект","Disconnect effect"),null,true);
                apply.Background=Color("#FFA3A4"); apply.Foreground=Color("#3D141A");
                apply.Click+=async(s,e)=>{
                    if(installing)return;
                    installing=true;
                    row.IsEnabled=false;
                    View();
                    bool done=false;
                    try{
                        await Task.Run(()=>{player.Stop();selected.Request(true);});
                        if(selected.Registered()) throw new InvalidOperationException(Ui.T("Windows не подтвердила отключение.",
                            "Windows did not confirm that the effect was disconnected."));
                        verifiedId=null;
                        done=true;
                    } catch(OperationCanceledException) { }
                    catch(Exception ex) {ThemeDialog.Show(dlg,ex.Message,"SoundStream");}
                    finally {installing=false;row.IsEnabled=true;SetTarget();View();}
                    if(done)dlg.Close();
                };
            }
            Option(row,remove?Ui.T("Отмена","Cancel"):Ui.T("Закрыть","Close"),()=>dlg.Close(),false).IsCancel=true;
            dlg.Closing+=(s,e)=>{if(installing)e.Cancel=true;};
            setupShown=true;
            try { dlg.ShowDialog(); }
            finally {setupShown=false; Reload();}
        }
    }
}
