using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        static void LabelSwitch(ToggleButton toggle,string title)
        {
            ((TextBlock)((DockPanel)toggle.Parent).Children[1]).Text=title;
            AutomationProperties.SetName(toggle,title);
        }

        ToggleButton SettingSwitch(Panel parent,string name,bool value)
        {
            var row=new DockPanel { Margin=new Thickness(0,12,0,0) };
            parent.Children.Add(row);
            var toggle=new ToggleButton { Name=name, IsChecked=value, Foreground=Color("#69E5B9"), Style=(Style)w.Resources["Switch"] };
            DockPanel.SetDock(toggle,Dock.Right);
            row.Children.Add(toggle);
            row.Children.Add(new TextBlock { VerticalAlignment=VerticalAlignment.Center });
            return toggle;
        }

        void ShowSettings()
        {
            if(settings!=null || installing || busy || disposed || library.IsBinding) return;
            StackPanel header;
            var dlg=Guide(Ui.T("Настройки","Settings"),out header);
            settings=dlg;
            try {
                dlg.SizeToContent=SizeToContent.Manual;
                dlg.Width=620;
                dlg.Height=Math.Min(836,dlg.MaxHeight);
                dlg.MinHeight=Math.Min(450,dlg.MaxHeight);
                dlg.ResizeMode=ResizeMode.CanResizeWithGrip;
                dlg.MinWidth=560;
                var root=new DockPanel();
                ((ScrollViewer)dlg.Content).Content=null;
                dlg.Content=root;
                header.Margin=new Thickness(24,16,24,0);
                DockPanel.SetDock(header,Dock.Top);
                root.Children.Add(header);
                var caption=(TextBlock)header.Children[0];
                header.Children.Clear();
                var heading=new DockPanel();
                header.Children.Add(heading);
                var help=new Button { Name="Help", Style=(Style)w.Resources["HeaderIcon"],
                    Content=((DataTemplate)w.Resources["HelpGlyph"]).LoadContent() };
                DockPanel.SetDock(help,Dock.Right);
                heading.Children.Add(help);
                var locales=new StackPanel { Orientation=Orientation.Horizontal };
                var selector=new Border { Child=locales, Background=Color("#1E232A"), Padding=new Thickness(3),
                    CornerRadius=new CornerRadius(10), Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center };
                DockPanel.SetDock(selector,Dock.Right);
                heading.Children.Add(selector);
                var ru=new RadioButton { Name="LangRu",GroupName="Language",Content="RU",ToolTip="Русский",Padding=new Thickness(10,5,10,5),FontSize=12 };
                var en=new RadioButton { Name="LangEn",GroupName="Language",Content="EU",ToolTip="English",Padding=new Thickness(10,5,10,5),FontSize=12 };
                AutomationProperties.SetName(ru,"Русский");
                AutomationProperties.SetName(en,"English");
                locales.Children.Add(ru);
                locales.Children.Add(en);
                (Ui.English?en:ru).IsChecked=true;
                settingsUpdates=new Button { Name="Updates", Padding=new Thickness(12,6,12,6), FontSize=13,
                    Margin=new Thickness(0,0,12,0), VerticalAlignment=VerticalAlignment.Center };
                DockPanel.SetDock(settingsUpdates,Dock.Right);
                heading.Children.Add(settingsUpdates);
                caption.VerticalAlignment=VerticalAlignment.Center;
                heading.Children.Add(caption);
                compatibilityLine=Line(header,"",false);
                compatibilityLine.Name="CaptureStatus";
                compatibilityLine.FontSize=13;
                compatibilityLine.LineHeight=18;
                var pin=SettingSwitch(header,"Pin",w.Topmost);
                var enabled=SettingSwitch(header,"Enabled",commandsEnabled);
                var levels=new DockPanel {Margin=new Thickness(0,11,0,0)};
                var choices=new StackPanel { Orientation=Orientation.Horizontal };
                var group=new Border { Child=choices, Background=Color("#1E232A"), Padding=new Thickness(3), CornerRadius=new CornerRadius(10) };
                DockPanel.SetDock(group,Dock.Right);
                levels.Children.Add(group);
                var stepTitle=new TextBlock { VerticalAlignment=VerticalAlignment.Center };
                levels.Children.Add(stepTitle);
                int increment=step;
                foreach(int v in new[]{1,5,10,25}) {
                    int amount=v;
                    var item=new RadioButton { GroupName="Step", Content=v+"%", IsChecked=v==step, Padding=new Thickness(10,4,10,4), FontSize=13 };
                    item.Checked+=(s,e)=>increment=amount;
                    choices.Children.Add(item);
                }
                header.Children.Add(levels);
                var title=Line(header,"",true);
                title.FontSize=16;
                var note=Line(header,"",false);
                note.FontSize=13; note.LineHeight=18; note.Margin=new Thickness(0,4,0,10);

                var footer=new StackPanel {Margin=new Thickness(24,0,24,18)};
                DockPanel.SetDock(footer,Dock.Bottom);
                root.Children.Add(footer);
                var status=Line(footer,"",false);
                status.Name="ShortcutStatus";
                status.MinHeight=35; status.FontSize=13; status.LineHeight=17;
                var buttons=new DockPanel();
                footer.Children.Add(buttons);
                var actions=new StackPanel {Orientation=Orientation.Horizontal};
                DockPanel.SetDock(actions,Dock.Right);
                buttons.Children.Add(actions);
                var cancel=Option(actions,"",dlg.Close,false);
                cancel.IsCancel=true;
                var apply=Option(actions,"",null,true);
                apply.Name="Apply"; apply.Margin=new Thickness(0,10,0,0);
                var reset=Option(buttons,"",null,false);
                reset.Name="Reset"; reset.HorizontalAlignment=HorizontalAlignment.Left;

                var list=new StackPanel();
                var scroll=new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=list};
                root.Children.Add(new Border {
                    Background=Color("#1B1F25"), BorderBrush=Color("#2C333C"), BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(12),
                    Margin=new Thickness(24,0,24,4), Padding=new Thickness(0,4,0,4),
                    Child=scroll
                });
                var draft=new Dictionary<Command,int>(shortcuts);
                var editors=new Dictionary<Command,Button>();
                var clears=new Dictionary<Command,Button>();
                Command? editing=null;
                Action<string> refresh=error=>{
                    foreach(var c in Commands) {
                        var button=editors[c];
                        ((TextBlock)((DockPanel)button.Parent).Children[2]).Text=TitleOf(c);
                        clears[c].ToolTip=Ui.T("Убрать сочетание","Clear shortcut");
                        AutomationProperties.SetName(clears[c],clears[c].ToolTip+" · "+TitleOf(c));
                        int key=draft[c];
                        button.Content=editing==c ? Ui.T("Нажми клавиши…","Press keys…") : key==0 ? Ui.T("Назначить","Assign") : KeyLabel(key);
                        button.Background=Color(editing==c?"#204337":"#292F38");
                        button.Foreground=Color(editing==c?"#8AF3CD":key==0?"#AEBACC":"#F4F7FC");
                        button.BorderBrush=Color(editing==c?"#69E5B9":"#38404C");
                        AutomationProperties.SetName(button,TitleOf(c)+" · "+button.Content);
                        clears[c].IsEnabled=key!=0 || editing==c;
                    }
                    apply.IsEnabled=!editing.HasValue;
                    status.Foreground=Color(error!=""?"#FFB884":editing.HasValue?"#79EBC4":"#AAB6C7");
                    status.Text=error!=""?error:editing.HasValue?TitleOf(editing.Value)+"  ·  "+Ui.T("Esc для отмены","Esc to cancel"):
                        Ui.T("Сочетания работают и в других окнах. Клавиши для отдельных файлов можно изменить в библиотеке.",
                             "Shortcuts work in other apps too. Set shortcuts for individual files in the library.");
                };
                Action finish=()=>{editing=null; capture=null; refresh("");};
                foreach(var c in Commands) {
                    Command cmd=c;
                    var row=new DockPanel {Margin=new Thickness(14,2,9,1)};
                    list.Children.Add(row);
                    var remove=new Button {
                        Name="Clear"+cmd, Background=Brushes.Transparent, Foreground=Color("#B1BBCA"),
                        FontSize=19, Width=29, Height=29, Margin=new Thickness(5,0,0,0), Padding=new Thickness(0,-1,0,1),
                        Content="×"
                    };
                    DockPanel.SetDock(remove,Dock.Right);
                    row.Children.Add(remove);
                    var assign=new Button { Name="Assign"+cmd, Width=174, Height=29, FontSize=13, Padding=new Thickness(2,0,2,0) };
                    DockPanel.SetDock(assign,Dock.Right);
                    row.Children.Add(assign);
                    row.Children.Add(new TextBlock { VerticalAlignment=VerticalAlignment.Center, FontSize=13, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,6,0)});
                    editors[cmd]=assign;
                    clears[cmd]=remove;
                    remove.Click+=(s,e)=>{draft[cmd]=0; finish();};
                    assign.Click+=(s,e)=>{
                        if(editing==cmd) {finish(); return;}
                        editing=cmd;
                        capture=key=>{
                            if(key==0x1B) {finish(); return;}
                            if(!Library.Valid(key>>8,key&255)) return;
                            string reason=Conflict(draft,cmd,key);
                            if(reason!="") {refresh(reason); return;}
                            draft[cmd]=key;
                            finish();
                        };
                        refresh("");
                    };
                }
                dlg.PreviewKeyDown+=(s,e)=>{
                    if(capture==null) return;
                    var key=e.Key==Key.System?e.SystemKey:e.Key;
                    e.Handled=true;
                    if(key==Key.Escape) { finish(); return; }
                    if(!e.IsRepeat) capture(((int)Keyboard.Modifiers<<8)|KeyInterop.VirtualKeyFromKey(key));
                };
                dlg.Deactivated+=(s,e)=>{ if(capture!=null) finish(); };
                reset.Click+=(s,e)=>{
                    foreach(var c in Commands) draft[c]=DefaultKey(c);
                    finish();
                };
                apply.Click+=(s,e)=>{
                    if(capture!=null) return;
                    string error=CommitShortcuts(draft,enabled.IsChecked==true,increment,pin.IsChecked==true);
                    if(error=="") dlg.Close();
                    else refresh(error);
                };
                settingsUpdates.Click+=(s,e)=>{
                    finish();
                    bool changed=commandsEnabled!=(enabled.IsChecked==true) || w.Topmost!=(pin.IsChecked==true) ||
                        increment!=step || Commands.Any(c=>draft[c]!=shortcuts[c]);
                    ShowUpdates(changed);
                };
                Action translate=()=>{
                    ShowCompatibility();
                    UpdateStatus();
                    caption.Text=Ui.T("Настройки","Settings");
                    dlg.Title="SoundStream  ·  "+caption.Text;
                    help.ToolTip=Ui.T("Справка по SoundStream","SoundStream help");
                    AutomationProperties.SetName(help,Ui.T("Справка","Help"));
                    LabelSwitch(pin,Ui.T("Поверх других окон","Always on top"));
                    LabelSwitch(enabled,Ui.T("Горячие клавиши команд","Enable command shortcuts"));
                    stepTitle.Text=Ui.T("Шаг громкости по клавишам","Volume step for shortcuts");
                    title.Text=Ui.T("Горячие клавиши","Keyboard shortcuts");
                    note.Text=Ui.T("Нажми «Назначить» и введи сочетание. F-клавиши и NumPad можно использовать отдельно. Esc отменяет ввод.",
                                   "Click Assign, then press the keys. Function keys and numpad keys work on their own. Esc cancels input.");
                    cancel.Content=Ui.T("Отмена","Cancel");
                    apply.Content=Ui.T("Сохранить","Save");
                    reset.Content=Ui.T("Сбросить клавиши","Reset shortcuts");
                    refresh(missedKeys==""?"":Ui.T("Сочетания уже заняты — ","Shortcuts unavailable — ")+missedKeys);
                };
                translate();
                ru.Checked+=(s,e)=>{ChangeLanguage(false);translate();};
                en.Checked+=(s,e)=>{ChangeLanguage(true);translate();};
                help.Click+=(s,e)=>{finish();Help();};
                dlg.ShowDialog();
            }
            finally { settingsUpdates=null; compatibilityLine=null; capture=null; settings=null; }
        }
    }
}
