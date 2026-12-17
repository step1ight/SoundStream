using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Threading.Tasks;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        // Chord = Windows modifier bits in the high byte, virtual key in the low byte.
        // Command registrations use 0x2xxx, library items use 0x1xxx.
        enum Command { Stream, Stop, Check, Music, Voice, Auto, StopClip, Louder, Quieter, FilesUp, FilesDown, Library, Reload }
        static readonly Command[] Commands=(Command[])Enum.GetValues(typeof(Command));
        readonly HashSet<int> hotkeys=new HashSet<int>();
        Dictionary<Command,int> shortcuts;
        bool typing, commandsEnabled;
        int step;
        Window settings;
        Action<int> capture;
        static int DefaultKey(Command c)
        {
            switch(c) {
                case Command.Stop: return 0x323;
                case Command.Music: return 0x34D;
                case Command.StopClip: return 0x330;
                default: return 0;
            }
        }
        static string TitleOf(Command c)
        {
            switch(c) {
                case Command.Stream:return Ui.T("Начать или остановить передачу","Start or stop streaming");
                case Command.Stop:return Ui.T("Завершить передачу или проверку","Stop streaming or testing");
                case Command.Check:return Ui.T("Начать или завершить проверку","Start or end a level check");
                case Command.Music:return Ui.T("Включить или заглушить источник","Mute or unmute source");
                case Command.Voice:return Ui.T("Включить или заглушить голос","Mute or unmute voice");
                case Command.Auto:return Ui.T("Автоусиление приложения","Toggle automatic app gain");
                case Command.StopClip:return Ui.T("Остановить файл","Stop file playback");
                case Command.Louder:return Ui.T("Источник в микрофоне громче","Raise source volume in mix");
                case Command.Quieter:return Ui.T("Источник в микрофоне тише","Lower source volume in mix");
                case Command.FilesUp:return Ui.T("Файлы в микрофоне громче","Raise file volume in mix");
                case Command.FilesDown:return Ui.T("Файлы в микрофоне тише","Lower file volume in mix");
                case Command.Library:return Ui.T("Открыть библиотеку","Open library");
                default:return Ui.T("Обновить приложения и устройства","Refresh apps and devices");
            }
        }
        static bool Allowed(int chord)
        {
            int key=chord&255,mods=chord>>8;
            if (!Library.Valid(mods,key) || (mods==1 && key==0x73)) return false;
            // A global shortcut should never swallow normal typing or navigation.
            return (mods & 11)!=0 || (key>=0x70 && key<=0x87) || (key>=0x60 && key<=0x6F)
                || (key>=0xAD && key<=0xB3) || key==0x13 || key==0x91;
        }
        static string KeyLabel(int chord) { return chord==0 ? "" : Library.KeyName(chord>>8,chord&255); }
        string ShortcutText(Command c)
        {
            int key=shortcuts[c];
            if(!commandsEnabled || (hwnd!=IntPtr.Zero && Wanted(c) && !hotkeys.Contains(key))) return "";
            return KeyLabel(key);
        }
        string WithKey(string text,Command c)
        {
            string key=ShortcutText(c);
            return key=="" ? text : text+"  ·  "+key;
        }
        bool CommandReserved(int mods,int key) { return key!=0 && shortcuts.ContainsValue((mods<<8)|key); }
        void LoadShortcuts()
        {
            commandsEnabled=prefs.Number("commands",1)!=0;
            w.Topmost=prefs.Number("topmost",0)==1;
            step=prefs.Number("volumeStep",5);
            if(step!=1 && step!=5 && step!=10 && step!=25) step=5;
            shortcuts=new Dictionary<Command,int>();
            foreach(var c in Commands) {
                int key=prefs.Number("bind."+c,DefaultKey(c));
                shortcuts[c]=Allowed(key) && !shortcuts.ContainsValue(key)? key:0;
            }
        }
        void StoreShortcuts()
        {
            prefs.Put("commands",commandsEnabled?1:0);
            prefs.Put("topmost",w.Topmost?1:0);
            prefs.Put("volumeStep",step);
            foreach(var c in Commands) prefs.Put("bind."+c,shortcuts[c]);
        }
        bool Wanted(Command c)
        {
            if(!commandsEnabled || disposed) return false;
            if(typing && (c!=Command.Stop || (shortcuts[c]>>8)==0)) return false;
            if(c==Command.Stop) return engine!=null;
            if(c==Command.Music && shortcuts[c]==DefaultKey(c)) return engine!=null;
            if(c==Command.StopClip) return engine!=null || player.Playing || openingPad;
            return true;
        }
        bool RegisterChord(int chord)
        {
            if(hotkeys.Contains(chord)) return true;
#if QA
            if(chord==unavailableChord) return false;
#else
            if(hwnd==IntPtr.Zero || !RegisterHotKey(hwnd,0x2000|chord,(uint)(0x4000|(chord>>8)),(uint)(chord&255))) return false;
#endif
            hotkeys.Add(chord);
            return true;
        }
        void ReleaseChord(int chord)
        {
#if QA
            hotkeys.Remove(chord);
#else
            if(hotkeys.Remove(chord)) UnregisterHotKey(hwnd,0x2000|chord);
#endif
        }
        void Unbind()
        {
            foreach(int chord in hotkeys.ToArray()) ReleaseChord(chord);
            missedKeys="";
        }
        void SyncShortcuts()
        {
            if(hwnd==IntPtr.Zero || shortcuts==null) return;
            var wanted=new HashSet<int>(Commands.Where(Wanted).Select(c=>shortcuts[c]).Where(k=>k!=0));
            foreach(int chord in hotkeys.ToArray()) if(!wanted.Contains(chord)) ReleaseChord(chord);
            missedKeys=String.Join(", ",wanted.Where(k=>!RegisterChord(k)).Select(KeyLabel));
            musicOn.ToolTip=WithKey(Ui.T("Включить или заглушить источник в миксе","Mute or unmute the source in the mix"),Command.Music);
            Btn("PadStop").ToolTip=WithKey(Ui.T("Остановить файл","Stop file playback"),Command.StopClip);
            Btn("Settings").Foreground=Color(missedKeys==""?"#B8C2D2":"#FFBC80");
            Btn("Settings").ToolTip=missedKeys==""?Ui.T("Настройки и горячие клавиши","Settings and shortcuts"):
                Ui.T("Не удалось назначить клавиши — ","Shortcuts unavailable — ")+missedKeys;
        }
        string Conflict(Dictionary<Command,int> keys,Command cmd,int chord)
        {
            if(chord==0) return "";
            if(!Allowed(chord)) return Ui.T("Добавь Ctrl или Alt либо выбери функциональную клавишу.","Add Ctrl or Alt, or choose a function key.");
            if(library.Uses(chord>>8,chord&255)) return Ui.T("Это сочетание уже назначено файлу в библиотеке.","A file in the library already uses this shortcut.");
            foreach(var c in Commands) if(c!=cmd && keys[c]==chord)
                return Ui.T("Это сочетание уже используется для действия «","Already assigned to “")+TitleOf(c)+Ui.T("».","”.");
            return "";
        }
        string CommitShortcuts(Dictionary<Command,int> next,bool enabled,int increment,bool pinned)
        {
            // Keep the old set registered until every requested chord is available.
            foreach(var pair in next) {
                string error=Conflict(next,pair.Key,pair.Value);
                if(error!="") return KeyLabel(pair.Value)+"  ·  "+error;
            }
            if(enabled) foreach(int chord in next.Values) {
                if(chord==0 || hotkeys.Contains(chord)) continue;
                if(!RegisterChord(chord)) {
                    SyncShortcuts();
                    return KeyLabel(chord)+Ui.T(" занято другой программой или Windows."," is in use by another app or Windows.");
                }
            }
            var before=shortcuts;
            bool oldEnabled=commandsEnabled,oldTop=w.Topmost;
            int oldStep=step;
            shortcuts=new Dictionary<Command,int>(next);
            commandsEnabled=enabled;
            step=increment;
            w.Topmost=pinned;
            StoreShortcuts();
            if(!prefs.Save()) {
                shortcuts=before; commandsEnabled=oldEnabled; step=oldStep; w.Topmost=oldTop;
                StoreShortcuts();
                SyncShortcuts();
                return Ui.T("Не удалось записать настройки. Проверь доступ к папке профиля.","Could not save settings. Check your profile folder permissions.");
            }
            Labels();
            View();
            return "";
        }

        bool InterceptLibrary(int mods,int key)
        {
            if(committingUpdate || updateWindow!=null) return true;
            if(settings==null) return false;
            if(settings.IsActive && capture!=null) capture((mods<<8)|key);
            return true;
        }
        IntPtr HandleKey(IntPtr h,int msg,IntPtr wp,IntPtr lp,ref bool handled)
        {
            if(msg!=0x0312 || disposed) return IntPtr.Zero;
            int id=wp.ToInt32(),chord=id&0xFFF;
            if((id&0xF000)!=0x2000 || !hotkeys.Contains(chord)) return IntPtr.Zero;
            handled=true;
            if(settings!=null && capture!=null) {
                if(settings.IsActive) capture(chord);
                return IntPtr.Zero;
            }
            if(library.IsBinding) { library.ReservedKey(); return IntPtr.Zero; }
            foreach(var c in Commands) if(shortcuts[c]==chord && Wanted(c)) {
                var action=c;
                var session=engine;
                if((busy || openingPad) && session==null && (action==Command.Stream || action==Command.Check)) break;
                Dispatch(async ()=> {
                    if(session!=engine && (action==Command.Stream || action==Command.Check || action==Command.Stop)) return;
                    if(!disposed && shortcuts[action]==chord && Wanted(action)) await Execute(action);
                });
                break;
            }
            return IntPtr.Zero;
        }
        static void Toggle(ToggleButton control)
        {
            if(!control.IsEnabled) return;
            control.IsChecked=control.IsChecked!=true;
            control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        async Task Execute(Command action)
        {
            if(committingUpdate || installing || disposed || closeRequested || library.IsBinding) return;
            if(action==Command.Stop || (engine!=null && (live ? action==Command.Stream : action==Command.Check))) {
                await StopMix();
                return;
            }
            if(action==Command.StopClip) { await StopClip(); return; }
            if(busy || openingPad) return;
            bool modal=!w.IsEnabled || settings!=null || setupShown || updateWindow!=null;
            if(modal) return;
            switch(action) {
                case Command.Stream:
                    if(engine==null) await StartMix(true);
                    break;
                case Command.Check:
                    if(engine==null) await StartMix(false);
                    break;
                case Command.Music: Toggle(musicOn); break;
                case Command.Voice: Toggle(micOn); break;
                case Command.Auto: if(AutoAvailable) Toggle(autoLevel); break;
                case Command.Louder: case Command.Quieter:
                    music.Value=Math.Max(0,Math.Min(music.Maximum,music.Value+(action==Command.Louder?step:-step))); break;
                case Command.FilesUp: case Command.FilesDown:
                    if(boost.IsEnabled) boost.Value=Math.Max(0,Math.Min(boost.Maximum,boost.Value+(action==Command.FilesUp?step:-step))); break;
                case Command.Library: library.Show(); break;
                case Command.Reload: await RefreshSources(); break;
            }
        }
    }
}
