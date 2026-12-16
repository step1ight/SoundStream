using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        static bool IsDarkScroll(ScrollBar bar)
        {
            bar.ApplyTemplate();
            return bar.OverridesDefaultStyle && bar.Track!=null &&
                Elements(bar).Any(e=>e.Name=="Grip") && !Elements(bar).OfType<System.Windows.Shapes.Path>().Any();
        }

        public void TestTheme()
        {
            var scroller=(ScrollViewer)w.Content;
            scroller.MaxHeight=491;
            scroller.MaxWidth=690;
            Tests.Render(w,"build/narrow-window.png",690,491);
            var vertical=Elements(scroller).OfType<ScrollBar>().First(b=>b.Orientation==Orientation.Vertical);
            Must(vertical.Visibility==Visibility.Visible && IsDarkScroll(vertical),"Compact main window uses the dark grip");
            Must(vertical.Track.IsDirectionReversed && vertical.Track.IncreaseRepeatButton.Command==ScrollBar.PageDownCommand,
                "Vertical page and drag direction");
            scroller.ScrollToBottom(); scroller.UpdateLayout();
            Must(scroller.VerticalOffset>0,"Scroll to the bottom of a compact window");
            scroller.ScrollToTop(); scroller.UpdateLayout();
            scroller.MaxHeight=Double.PositiveInfinity;
            scroller.MaxWidth=Double.PositiveInfinity;
            var lateral=new ScrollViewer { HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                 VerticalScrollBarVisibility=ScrollBarVisibility.Disabled, Content=new Border {Width=800,Height=20} };
            var host=new Grid();
            host.Children.Add(lateral);
            Tests.RenderElement(host,w.Background,"build/horizontal-scroll.png",340,44);
            var horizontal=Elements(lateral).OfType<ScrollBar>().First(b=>b.Orientation==Orientation.Horizontal);
            Must(IsDarkScroll(horizontal) && !horizontal.Track.IsDirectionReversed &&
                horizontal.Track.DecreaseRepeatButton.Command==ScrollBar.PageLeftCommand,"Horizontal scrollbar styling and paging");

            var menu=Btn("Pad1").ContextMenu;
            Tests.RenderElement(menu,w.Background,"build/pad-menu.png",232,132);
            Must(menu.OverridesDefaultStyle && Elements(menu).Any(t=>t.Name=="MenuSurface") &&
                Elements(menu).Count(t=>t.Name=="MenuRow")==3 && menu.Items.Cast<MenuItem>().All(t=>t.Icon!=null),
                "Pad context menu renders three themed icon actions");
            Must(Enumerable.Range(1,4).All(i=>Btn("Pad"+i).ContextMenu.Style==menu.Style) &&
                ((MenuItem)menu.Items[2]).Foreground.ToString()=="#FFFFA7A9","All four pads use the same menu, removal is distinct");
            var label=new ToolTip{Content="Тестовая подсказка с длинным названием устройства и переносом строки"};
            Tests.RenderElement(label,w.Background,"build/tip.png",280,68);
            Must(Elements(label).Any(t=>t.Name=="TipSurface") &&
                 Elements(label).OfType<TextBlock>().Any(t=>t.TextWrapping==TextWrapping.Wrap && t.Text.StartsWith("Тестовая")),
                 "Automatic tooltips wrap text in the dark template");
            var tip=(ToolTip)Get<Border>("SourceInfo").ToolTip;
            Tests.RenderElement(tip,w.Background,"build/hint.png",370,185);
            Must(Elements(tip).Contains(hint),"Custom content in source tooltip preserved");
            var popup=(Popup)apps.Template.FindName("PART_Popup",apps);
            var dropdown=(Border)popup.Child;
            var scroll=(ScrollViewer)dropdown.Child;
            Must(scroll.VerticalScrollBarVisibility==ScrollBarVisibility.Auto &&
                scroll.HorizontalScrollBarVisibility==ScrollBarVisibility.Disabled,"App and device dropdown uses automatic scrolling");

            var window=ThemeDialog.Create(null,"Удалить SoundStream и его ярлык?\n\nЗвуки, библиотека и личные настройки останутся на компьютере.",
                "SoundStream",MessageBoxButton.YesNo,MessageBoxImage.Question);
            try {
                Tests.Render(window,"build/confirmation.png",494,250);
                Must((MessageBoxResult)window.Tag==MessageBoxResult.No && Elements(window.Content as FrameworkElement)
                    .OfType<Button>().Any(b=>b.IsDefault && b.IsCancel && (MessageBoxResult)b.Tag==MessageBoxResult.No),
                    "Confirmation dialog keeps No as the default and cancel action");
            } finally { window.Close(); }
        }

        // WPF exposes the event publicly but constructs its arguments internally.
        static ContextMenu RequestMenu(FrameworkElement target)
        {
            var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,
                null,new object[]{target,true},null);
            target.RaiseEvent(args);
            return target.ContextMenu;
        }

        void VerifyLiveTheme()
        {
            var bar=Elements(w).OfType<ScrollBar>().First(b=>b.Orientation==Orientation.Vertical);
            Must(bar.ContextMenu!=null && bar.ContextMenu.Style==Btn("Pad1").ContextMenu.Style,
                "Scrollbar owns an explicitly themed context menu");
            var menu=RequestMenu(bar);
            Must(menu.Items.Count==7 && ((MenuItem)menu.Items[0]).Command==ScrollBar.ScrollHereCommand &&
                ((MenuItem)menu.Items[2]).Command==ScrollBar.ScrollToBottomCommand &&
                menu.Items.Cast<MenuItem>().All(i=>i.CommandTarget==bar),"Scroll menu commands target their own bar");
            Tests.RenderElement(menu,w.Background,"build/scroll-menu.png",228,300);
            var oldLanguage=Ui.English;
            try {
                Ui.English=true;
                Must((string)((MenuItem)RequestMenu(bar).Items[1]).Header=="Top","English scrollbar actions");
                Ui.English=false;
                Must((string)((MenuItem)RequestMenu(bar).Items[1]).Header=="В начало","Russian scrollbar actions");
            } finally {Ui.English=oldLanguage;}
        }

        void VerifyLibraryTheme(Window window)
        {
            var field=(TextBox)window.FindName("Search");
            var menu=RequestMenu(field);
            Must(menu!=null && menu.Style==Btn("Pad1").ContextMenu.Style &&
                menu.Items.Cast<MenuItem>().Any(i=>i.Command==ApplicationCommands.Paste && i.CommandTarget==field),
                "Search box uses themed editing commands on the correct target");
            Tests.RenderElement(menu,w.Background,"build/text-menu.png",240,252);
            var oldLanguage=Ui.English;
            try {
                Ui.English=true;
                Must((string)((MenuItem)RequestMenu(field).Items[4]).Header=="Paste","English search box actions");
                Ui.English=false;
                Must((string)((MenuItem)RequestMenu(field).Items[4]).Header=="Вставить","Russian search box actions");
            } finally {Ui.English=oldLanguage;}
        }
    }
}
