using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace SoundStream
{
    // Use the public WASAPI session list only. No stream creation, access to the
    // chat client profile, or changes to its settings.
    internal static class ChatAudio
    {
        internal enum State { Unknown, Idle, Selected, Elsewhere }
        internal static bool IsDiscord(string exe)
        {
            foreach(var name in new[]{"Discord","DiscordPTB","DiscordCanary","DiscordDevelopment"})
                if(String.Equals(name,exe,StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        internal static State Check(string input)
        {
            if(String.IsNullOrEmpty(input)) return State.Unknown;
            bool other=false, error=false, found=false;
            try {
                using(var devices=new MMDeviceEnumerator())
                foreach(var endpoint in devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active))
                using(endpoint) {
                    bool current=String.Equals(endpoint.ID,input,StringComparison.OrdinalIgnoreCase);
                    if(current) found=true;
                    try {
                        var sessions=endpoint.AudioSessionManager.Sessions;
                        int count=sessions.Count;
                        for(int i=0;i<count;i++) using(var item=sessions[i]) {
                            if(item.State!=AudioSessionState.AudioSessionStateActive || item.IsSystemSoundsSession) continue;
                            uint pid=item.GetProcessID;
                            if(pid==0) continue;
                            try {
                                using(var p=Process.GetProcessById((int)pid)) {
                                    if(!IsDiscord(p.ProcessName)) continue;
                                    if(current) return State.Selected;
                                    other=true;
                                }
                            } catch(ArgumentException) { }
                              catch(InvalidOperationException) { }
                              catch(System.ComponentModel.Win32Exception) { error=true; }
                        }
                    } catch(COMException) {error=true;}
                }
            } catch(Exception) {return State.Unknown;}
            return !found?State.Unknown:other?State.Elsewhere:error?State.Unknown:State.Idle;
        }
    }

    internal sealed partial class Screen
    {
        void DiscordInfo()
        {
            StackPanel content;
            var dlg=Guide(Ui.T("Музыка в Discord","Music in Discord"),out content);
            var input=mics.SelectedItem as Device;
            Line(content,input==null?Ui.T("Сначала выбери микрофон в разделе «Голос».",
                "Select a microphone under Voice first."):input.Name,true);
            var status=Line(content,"",false);
            var detail=Line(content,"",false);
            Action check=()=>{
                var state=ChatAudio.Check(input==null?null:input.Id);
                status.Text=state==ChatAudio.State.Selected?Ui.T("Windows видит Discord на этом входе.",
                        "Windows shows Discord using this input."):
                    state==ChatAudio.State.Elsewhere?Ui.T("Discord сейчас использует другой микрофон.",
                        "Discord is using a different microphone."):
                    state==ChatAudio.State.Idle?Ui.T("Windows сейчас не видит активного микрофона у Discord.",
                        "Windows shows no active microphone session for Discord."):
                    Ui.T("Не удалось определить, какой вход использует Discord.",
                        "Could not determine which input Discord is using.");
                status.Foreground=Color(state==ChatAudio.State.Selected?"#69E5B9":"#FFBF84");
                detail.Text=state==ChatAudio.State.Selected?
                    Ui.T("Даже с верным входом Discord может отключать системную обработку или удалять музыку.",
                        "Even with the correct input, Discord may bypass system processing or filter out music."):
                    Ui.T("Нажми «Проверить вход» в голосовом канале. Проверка видит настольное приложение Discord, не включает микрофон и ничего не отправляет.",
                        "Click Check input while in a voice channel. This checks the Discord desktop app without opening the microphone or sending audio.");
            };
            check();
            Option(content,Ui.T("Проверить вход","Check input"),check,false);
            Line(content,Ui.T("1    Профиль ввода","1    Input profile"),true);
            Line(content,Ui.T("В Discord открой «Настройки пользователя» → «Голос и видео». Выбери тот же микрофон и профиль «Пользовательский».",
                "In Discord, go to User Settings → Voice & Video. Select the same microphone and choose the Custom input profile."),false);
            Line(content,Ui.T("2    Оставь обработку Windows включённой","2    Keep Windows audio processing enabled"),true);
            Line(content,Ui.T("Нажми «Показать расширенные настройки голоса». Выключи переключатель «Отключить системную обработку входящего звука». Иначе Discord может получить голос в обход эффекта.",
                "In advanced voice settings, turn off the option that disables system processing for microphone input. Otherwise, Discord may bypass the SoundStream effect."),false);
            Line(content,Ui.T("3    Настрой фильтры для музыки","3    Adjust the filters for music"),true);
            Line(content,Ui.T("Установи «Шумоподавление» → «Нет». Если ты в наушниках, попробуй отключить эхоподавление и автоматическую регулировку усиления. Фоновый шум может стать заметнее. Если музыка слышна только вместе с голосом, проверь порог чувствительности или режим рации.",
                "Set Noise Suppression to None. If you use headphones, try turning off Echo Cancellation and Automatic Gain Control. This can make background noise more noticeable. If music only comes through when you speak, check Input Sensitivity or Push to Talk."),false);
            Line(content,Ui.T("4    Проверь результат","4    Check the result"),true);
            Line(content,Ui.T("Вернись в голосовой канал после изменения настроек. В SoundStream включи «Авто» под списком приложений, начни со 100 % и проверь шкалу микса. Если Discord открыт в браузере, включи музыку в другом браузере.",
                "Rejoin the voice channel after changing the settings. In SoundStream, enable Auto below the app list, start at 100% and check the mix meter. If you use Discord in a browser, play music in a different browser."),false);
            Option(content,Ui.T("Готово","Done"),()=>dlg.Close(),true).IsCancel=true;
            dlg.ShowDialog();
        }
    }
}
