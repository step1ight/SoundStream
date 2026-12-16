using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Automation;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        int unavailableChord;
        static void Must(bool ok,string name)
        {
            if(!ok) throw new InvalidOperationException(name);
            Console.WriteLine("OK  "+name);
        }
        static IEnumerable<FrameworkElement> Elements(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) {
                var child=VisualTreeHelper.GetChild(parent,i);
                if(child is FrameworkElement) yield return (FrameworkElement)child;
                foreach(var nested in Elements(child)) yield return nested;
            }
        }
        public void TestLanguages()
        {
            bool icons=new[]{"Discord","Reload","Settings"}.All(name=>{
                var b=Btn(name);
                return b.Content is Viewbox && ((SolidColorBrush)b.Background).Color.A==0 &&
                    !String.IsNullOrEmpty(AutomationProperties.GetName(b)) && b.ToolTip!=null;
            });
            Must(icons && w.FindName("Help")==null && w.FindName("LangEn")==null,"Header has three icon-only controls with accessible names and transparent backgrounds");
            var mic=mics.SelectedItem;
            var app=apps.SelectedItem;
            bool previous=configured;
            configured=true;
            View();
            var info=Get<Border>("SourceInfo");
            Must(!Elements(w).Contains(hint) && ((ToolTip)info.ToolTip).Content==hint && hint.Text.Contains("игру") &&
              !hint.Text.Contains("звон"),"App guidance is only in the source tooltip");
            ChangeLanguage(true);
            Ui.English=false; Ui.Load();
            Must(Ui.English && Text("State").Text=="Stopped" && hint.Text.Contains("game") &&
                (string)Btn("Library").Content=="Library" && Text("Db").Text.EndsWith("dB") &&
                (string)((MenuItem)Btn("Pad1").ContextMenu.Items[1]).Header=="Set shortcut…",
                "English labels, context menu, source hints, dB units and persisted language");
            Tests.Render(w,"build/example-en.png",686,714);
            Must(apps.SelectedItem==app && mics.SelectedItem==mic && mic.ToString().StartsWith("Auto") &&
                 Elements(mics).OfType<TextBlock>().Any(t=>t.Text.StartsWith("Auto")),"Closed selector refreshes its translated microphone label in place");
            all.IsChecked=true;
            Must(hint.Text.Contains("notifications"),"All audio hover warning");
            single.IsChecked=true;
            ChangeLanguage(false);
            Ui.English=true;Ui.Load();
            Must(!Ui.English && mic.ToString().StartsWith("Авто") && (string)single.Content=="Приложение","Restore Russian labels and retain selection");
            configured=previous;
        }
        static void Click(FrameworkElement root,string name)
        {
            var button=Elements(root).OfType<Button>().Single(t=>t.Name==name);
            if(!button.IsEnabled) throw new Exception("Button disabled "+name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task InSettings(Action<Window> run)
        {
            Exception failure=null;
            var callback=w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try {
                    settings.UpdateLayout();
                    run(settings);
                } catch(Exception ex) { failure=ex; }
                finally { if(settings!=null && settings.IsVisible) settings.Close(); }
            }));
            ShowSettings();
            await callback.Task;
            if(failure!=null) throw failure;
        }
        async Task TestSettings()
        {
            // Briefly reserve an uncommon chord on the off-screen test window.
            // No key events are sent to Windows or any other application.
            bool registeredNative=false;
            for (uint key=0x87;key>=0x7C;--key) {
                int id=0x2700|(int)key;
                if(!RegisterHotKey(hwnd,id,0x4007,key)) continue;
                registeredNative=UnregisterHotKey(hwnd,id);
                break;
            }
            Must(registeredNative,"Windows registers and releases an extended function key on the test window");
            Must(shortcuts[Command.Stream]==0 && shortcuts[Command.Music]==0x34D && shortcuts[Command.Stop]==0x323 &&
                shortcuts[Command.StopClip]==0x330,"No implicit stream start shortcut, preserve three legacy defaults");
            Must(Allowed(0x78) && Allowed(0x60) && !Allowed(0x41) && !Allowed(0x173) && !Allowed(0x1B),"Function keys and numpad allowed, ordinary typing protected");
            const int chord=0x577;
            await InSettings(d=>{
                Tests.Render(d,"build/settings-ru.png",(int)((FrameworkElement)d.Content).ActualWidth,(int)((FrameworkElement)d.Content).ActualHeight);
                Click(d,"AssignVoice");
                capture(DefaultKey(Command.Stop));
                Must(capture!=null && Elements(d).OfType<TextBlock>().Any(t=>t.Name=="ShortcutStatus" && t.Text.Contains("используется")),
                    "Duplicate shortcut gives inline conflict warning");
                capture(chord);
                Must(capture==null,"Record a chord in the settings dialog");
                Elements(d).OfType<RadioButton>().Single(x=>x.Name=="LangEn").IsChecked=true;
                d.UpdateLayout();
                Must(Ui.English && d.Title.EndsWith("Settings") &&
                    (string)Elements(d).OfType<Button>().Single(x=>x.Name=="AssignVoice").Content==KeyLabel(chord),
                    "Settings switch changes language in place and keeps pending bindings");
                bool opened=false;
                d.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    var popup=d.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.IsVisible);
                    if(popup!=null) {opened=popup.Title.EndsWith("Mix music and voice");popup.Close();}
                    else foreach(var other in w.OwnedWindows.Cast<Window>().Where(x=>x.IsVisible && x!=d).ToArray()) other.Close();
                }));
                Click(d,"Help");
                Must(opened && d.IsVisible,"Help opens from Settings in English and returns to the same window");
            });
            Must(shortcuts[Command.Voice]==0 && !hotkeys.Contains(chord),"Cancel discards the draft");
            ChangeLanguage(true);
            await InSettings(d=>{
                Tests.Render(d,"build/settings-en.png",(int)((FrameworkElement)d.Content).ActualWidth,(int)((FrameworkElement)d.Content).ActualHeight);
                Click(d,"AssignLouder"); capture(chord);
                Click(d,"AssignVoice"); capture(0x71);
                unavailableChord=0x71;
                Click(d,"Apply");
                Must(d.IsVisible && !hotkeys.Contains(chord) && shortcuts[Command.Louder]==0,"OS conflict rolls back the entire trial registration");
                unavailableChord=0;
                Click(d,"ClearVoice");
                Click(d,"Apply");
            });
            Must(hotkeys.Contains(chord) && new Preferences().Number("bind.Louder",0)==chord && CommandReserved(chord>>8,chord&255),
                "Apply persists and reserves a command shortcut");
            double value=music.Value;
            bool handled=false;
            HandleKey(hwnd,0x312,new IntPtr(0x2000|chord),IntPtr.Zero,ref handled);
            await Task.Delay(90);
            Must(handled && music.Value==value+step,"Routed hotkey adjusts source volume by the configured step");
            music.Value=value;
            library.WithFilePicker(()=>Must(hotkeys.Count==0 && typing,"Block app shortcuts while the pad file picker is active"));
            Must(!typing && hotkeys.Contains(chord),"Restore shortcuts after file picker closes");
            library.TypingChanged(true);
            Must(hotkeys.Count==0,"Release shortcuts during text input");
            library.TypingChanged(false);
            Must(hotkeys.Contains(chord),"Resume shortcuts after typing");
            await InSettings(d=>{Click(d,"Reset");Click(d,"Apply");});
            Must(hotkeys.Count==0 && !CommandReserved(chord>>8,chord&255),"Reset to defaults releases the old shortcut");
            ChangeLanguage(false);
        }
    }
}
