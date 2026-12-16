using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        readonly TextBlock hint=new TextBlock { MaxWidth=340, TextWrapping=TextWrapping.Wrap, LineHeight=20 };

        void InitLanguage()
        {
            Get<Border>("SourceInfo").ToolTip=new ToolTip {
                Padding=new Thickness(13,10,13,10), ContentTemplate=null, Content=hint,
                Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom, VerticalOffset=4
            };
            Labels();
        }

        void ChangeLanguage(bool english)
        {
            if(Ui.English==english) return;
            Ui.English=english;
            bool saved=Ui.Save();
            // The selection-box text is produced by ToString. Rebind the same
            // items without rescanning devices or touching the active mixer.
            bool wasRefreshing=refreshing;
            try {
                refreshing=true;
                foreach(var combo in new[]{apps,speakers,mics}) {
                    object current=combo.SelectedItem;
                    combo.SelectedIndex=-1;
                    combo.Items.Refresh();
                    combo.SelectedItem=current;
                }
            } finally { refreshing=wasRefreshing; }
            Labels();
            library.RefreshLanguage();
            StylePads();
            View();
            if(!saved) Message(Ui.T("Не удалось сохранить язык. Он изменён до закрытия программы.",
                                    "Could not save the language. It will change for this session only."));
        }

        void Icon(string name,string caption,string tooltip)
        {
            var button=Btn(name);
            AutomationProperties.SetName(button,caption);
            button.ToolTip=tooltip;
        }

        void Labels()
        {
            single.Content=Ui.T("Приложение","App");
            all.Content=Ui.T("Весь звук","All audio");
            Icon("Discord","Discord",Ui.T("Discord · Проверить микрофон и настройки голоса","Discord · Check input and voice settings"));
            Icon("Reload",Ui.T("Обновить","Refresh"),WithKey(Ui.T("Обновить список и проверить захват приложения","Refresh sources and check app capture"),Command.Reload));
            Icon("Settings",Ui.T("Настройки","Settings"),Ui.T("Настройки и горячие клавиши","Settings and shortcuts"));
            Btn("Sound").ToolTip=Ui.T("Выбрать выход для звуков из библиотеки","Select an output for soundboard playback");
            musicOn.ToolTip=WithKey(Ui.T("Включить или заглушить источник в миксе","Mute or unmute the source in the mix"),Command.Music);
            micOn.ToolTip=WithKey(Ui.T("Добавить или убрать голос из микса","Include or mute your voice in the mix"),Command.Voice);
            autoLevel.ToolTip=WithKey(Ui.T("Усилить тихий звук приложения. Громкость голоса и файлов не изменится.",
                                            "Boost quiet app audio without changing voice or file volume."),Command.Auto);
            Text("ToMic").Text=Ui.T("В микрофон","To microphone");
            Text("MicHeading").Text=Ui.T("Голос","Voice");
            Text("VoiceVolume").Text=Ui.T("Громкость голоса","Voice volume");
            Text("Headphones").Text=Ui.T("В наушниках","Headphones");
            Text("StopLabel").Text=Ui.T("Стоп","Stop");
            Text("PadsHeading").Text=Ui.T("Саундпад","Soundboard");
            Text("FileVolume").Text=Ui.T("Файлы в микрофоне","Files to microphone");
            Btn("PadStop").ToolTip=WithKey(Ui.T("Остановить файл","Stop file playback"),Command.StopClip);
            Btn("Library").Content=Ui.T("Библиотека","Library");
            Btn("Library").ToolTip=WithKey(Ui.T("Добавить звуки и назначить горячие клавиши","Add sounds and set shortcuts"),Command.Library);
            Text("EffectTitle").Text=Ui.T("Эффект SoundStream","SoundStream effect");
            Text("Experimental").Text=Ui.T("Экспериментальный","Experimental");
            Btn("SetupDirect").Content=Ui.T("Отключить эффект","Disconnect effect");
            Btn("SetupDirect").ToolTip=Ui.T("Снять эффект SoundStream с выбранного микрофона","Remove the SoundStream effect from this microphone");
            Text("MixLabel").Text=Ui.T("Микс","Mix");
            ShowDb();
            check.ToolTip=WithKey(Ui.T("Проверить уровни без передачи музыки в микрофон","Check levels without sending music to the microphone"),Command.Check);
            for(int i=1;i<=4;++i) {
                var items=Btn("Pad"+i).ContextMenu.Items;
                ((MenuItem)items[0]).Header=Ui.T("Выбрать файл…","Choose file…");
                ((MenuItem)items[1]).Header=Ui.T("Назначить клавишу…","Set shortcut…");
                ((MenuItem)items[2]).Header=Ui.T("Убрать с кнопки","Remove from pad");
            }
        }

        void ShowDb()
        {
            Text("Db").Text=(peaks[2]<=.001?"−∞":(60*peaks[2]-60).ToString("0"))+Ui.T(" дБ"," dB");
        }

        void Hint(bool system,bool active)
        {
            bool warn=false;
            if (installing) {
                hint.Text=Ui.T("Проверяю микрофон. Передача музыки выключена.","Checking the microphone. Music streaming is off.");
                warn=true;
            } else if(BlockedSource && !active) {
                hint.Text=support.Status;
                if(support.State!=CaptureState.Checking) {hint.Text+="\n\n"+support.Advice;warn=true;}
            } else if(active && !live) {
                hint.Text=Ui.T("Включи музыку и заговори. Во время проверки звук в микрофон не передаётся.",
                               "Play music and speak to check the levels. The mix stays out of the microphone during this test.");
            } else if(live && micOn.IsChecked!=true) {
                hint.Text=Ui.T("Голос выключен на время передачи. После остановки микрофон снова будет слышен.",
                               "Your voice is muted only while streaming. The microphone will be audible again when you stop.");
                warn=true;
            } else if(musicOn.IsChecked!=true) {
                hint.Text=Ui.T("Звук источника выключен. Включи его, чтобы добавить музыку в микрофон.",
                               "Source audio is muted. Turn it on to add music to your microphone.");
            } else if(system) {
                hint.Text=Ui.T("В микрофон попадут все звуки выбранного устройства, включая игры, уведомления и голоса других игроков.",
                               "Your microphone will pick up all audio on this output, including games, notifications and other players’ voices.");
                warn=true;
            } else if(apps.SelectedItem==null) {
                hint.Text=Ui.T("Открой браузер, плеер или игру и обнови список кнопкой со стрелками. Затем выбери источник звука.",
                               "Open a browser, player or game, refresh the list with the arrow icon and select an audio source.");
            } else if(((AppChoice)apps.SelectedItem).Pid<0) {
                hint.Text=Ui.T("В микрофон попадут только файлы из библиотеки и твой голос, если он включён.",
                               "Only files from the library and your voice, if enabled, will go to the microphone.");
            } else {
                hint.Text=Ui.T("В микрофон попадёт весь звук выбранного приложения. Так можно передать музыку из браузера в игру или запись. Учитывай, что будут слышны все вкладки.",
                               "All audio from the selected app goes to the microphone. For example, play music in a browser to share it in a game. Browser capture includes every tab.");
            }
            if(!active && !installing && NeedsSetup && setup!=null) {
                hint.Text+=Ui.T("\n\nПри подключении эффекта звук во всех приложениях прервётся на несколько секунд.",
                                "\n\nConnecting the effect briefly interrupts audio in all apps.");
                warn=true;
            }
            Get<System.Windows.Shapes.Path>("InfoGlyph").Stroke=Color(warn ? "#FFC087" : "#B5BFCD");
            AutomationProperties.SetHelpText(Get<Border>("SourceInfo"),hint.Text);
        }
    }
}
