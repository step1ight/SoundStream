using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SoundStream
{
    // Popups do not share a Window's visual tree. Install their resources on
    // the WPF application so controls inside windows and templates agree.
    internal static class Theme
    {
        [ThreadStatic] static ResourceDictionary styles;
        // WPF only raises Loaded on subtrees with a handler. A class handler
        // alone can miss scrollbars generated deep inside a control template.
        static void OnLoaded(Type type,RoutedEventHandler handler)
        {
            var style=new Style(type, styles[type] as Style);
            style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent,handler));
            styles[type]=style;
        }

        static ResourceDictionary Styles
        {
            get {
                if(styles==null) {
                    using(var stream=typeof(Theme).Assembly.GetManifestResourceStream("Theme.xaml")) {
                        if(stream==null) throw new InvalidDataException("Missing Theme.xaml");
                        styles=(ResourceDictionary)XamlReader.Load(stream);
                        OnLoaded(typeof(ScrollBar),OnScrollBar);
                        OnLoaded(typeof(TextBox),OnTextBox);
                    }
                }
                return styles;
            }
        }

        internal static void Install()
        {
            var app=Application.Current;
            if(app!=null && app.Dispatcher.CheckAccess() && !app.Resources.MergedDictionaries.Contains(Styles))
                app.Resources.MergedDictionaries.Add(Styles);
        }

        internal static void Apply(FrameworkElement target)
        {
            Install();
            if(Application.Current==null || !Application.Current.Dispatcher.CheckAccess())
                target.Resources.MergedDictionaries.Add(Styles);
        }

        internal static ContextMenu Popup()
        {
            return new ContextMenu { Style=(Style)Styles[typeof(ContextMenu)] };
        }

        internal static MenuItem ActionItem(string geometry)
        {
            var item=new MenuItem { Style=(Style)Styles[typeof(MenuItem)] };
            if(geometry!=null) {
                var path=new System.Windows.Shapes.Path {
                    Data=Geometry.Parse(geometry), StrokeThickness=1.8,
                    StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round, StrokeLineJoin=PenLineJoin.Round
                };
                path.SetBinding(Shape.StrokeProperty,new Binding("Foreground"){Source=item});
                var grid=new Canvas {Width=24,Height=24};
                grid.Children.Add(path);
                item.Icon=new Viewbox { Width=17, Height=17, Child=grid };
            }
            return item;
        }

        static void Add(ContextMenu menu, FrameworkElement target, RoutedCommand command,
                        string ru,string en,string key="",bool group=false)
        {
            var item=ActionItem(null);
            item.Header=Ui.T(ru,en);
            item.CommandTarget=target;
            item.Command=command;
            item.InputGestureText=key;
            if(group) item.Tag="Group";
            menu.Items.Add(item);
        }

        static void OnTextBox(object sender,RoutedEventArgs args)
        {
            var field=(TextBox)sender;
            if(field.ContextMenu!=null || field.ReadLocalValue(FrameworkElement.ContextMenuProperty)!=DependencyProperty.UnsetValue) return;
            var menu=Popup();
            Action populate=()=>{
                menu.Items.Clear();
                Add(menu,field,ApplicationCommands.Undo,"Отменить","Undo","Ctrl+Z");
                Add(menu,field,ApplicationCommands.Redo,"Повторить","Redo","Ctrl+Y");
                Add(menu,field,ApplicationCommands.Cut,"Вырезать","Cut","Ctrl+X",true);
                Add(menu,field,ApplicationCommands.Copy,"Копировать","Copy","Ctrl+C");
                Add(menu,field,ApplicationCommands.Paste,"Вставить","Paste","Ctrl+V");
                Add(menu,field,ApplicationCommands.SelectAll,"Выделить всё","Select all","Ctrl+A",true);
            };
            populate();
            bool english=Ui.English;
            field.ContextMenuOpening+=(s,e)=>{
                if(english!=Ui.English) {populate(); english=Ui.English;}
            };
            field.ContextMenu=menu;
        }

        static void OnScrollBar(object sender,RoutedEventArgs args)
        {
            var bar=(ScrollBar)sender;
            if(bar.ReadLocalValue(FrameworkElement.ContextMenuProperty)!=DependencyProperty.UnsetValue) return;
            var menu=Popup();
            // A ScrollBar can be reused when a template is reloaded.
            // Populate only on demand, in the currently selected language.
            bar.ContextMenuOpening+=(s,e)=>{
                menu.Items.Clear();
                Add(menu,bar,ScrollBar.ScrollHereCommand,"Прокрутить сюда","Scroll here");
                if(bar.Orientation==Orientation.Vertical) {
                    Add(menu,bar,ScrollBar.ScrollToTopCommand,"В начало","Top","",true);
                    Add(menu,bar,ScrollBar.ScrollToBottomCommand,"В конец","Bottom");
                    Add(menu,bar,ScrollBar.PageUpCommand,"На страницу вверх","Page up","",true);
                    Add(menu,bar,ScrollBar.PageDownCommand,"На страницу вниз","Page down");
                    Add(menu,bar,ScrollBar.LineUpCommand,"На строку вверх","Scroll up","",true);
                    Add(menu,bar,ScrollBar.LineDownCommand,"На строку вниз","Scroll down");
                } else {
                    Add(menu,bar,ScrollBar.ScrollToLeftEndCommand,"К левому краю","Left edge","",true);
                    Add(menu,bar,ScrollBar.ScrollToRightEndCommand,"К правому краю","Right edge");
                    Add(menu,bar,ScrollBar.PageLeftCommand,"На страницу влево","Page left","",true);
                    Add(menu,bar,ScrollBar.PageRightCommand,"На страницу вправо","Page right");
                    Add(menu,bar,ScrollBar.LineLeftCommand,"Прокрутить влево","Scroll left","",true);
                    Add(menu,bar,ScrollBar.LineRightCommand,"Прокрутить вправо","Scroll right");
                }
            };
            bar.ContextMenu=menu;
        }
    }
}
