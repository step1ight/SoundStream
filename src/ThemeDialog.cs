using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SoundStream
{
    // Shared by the desktop app, setup wizard and standalone uninstall process.
    internal static class ThemeDialog
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        static void DarkCaption(Window window)
        {
            try
            {
                IntPtr handle = new WindowInteropHelper(window).Handle;
                int dark = 1, caption = 0x181411; // COLORREF for #111418
                DwmSetWindowAttribute(handle, 20, ref dark, 4);
                DwmSetWindowAttribute(handle, 35, ref caption, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        static bool Available(Window window)
        {
            return window != null && window.CheckAccess() && window.IsVisible && window.IsEnabled &&
                window.WindowState != WindowState.Minimized && new WindowInteropHelper(window).Handle != IntPtr.Zero;
        }

        static Window FindOwner(Window requested)
        {
            if (Available(requested) && requested.IsActive) return requested;
            // A modal child may currently be in front of the requested owner.
            var app = Application.Current;
            if (app != null && app.CheckAccess())
            {
                foreach (Window window in app.Windows)
                    if (Available(window) && window.IsActive) return window;
                if (!Available(requested) && Available(app.MainWindow)) return app.MainWindow;
            }
            return Available(requested) ? requested : null;
        }

        static MessageBoxResult[] Choices(MessageBoxButton buttons)
        {
            switch (buttons)
            {
                case MessageBoxButton.YesNo: return new[] { MessageBoxResult.Yes, MessageBoxResult.No };
                case MessageBoxButton.YesNoCancel: return new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel };
                case MessageBoxButton.OKCancel: return new[] { MessageBoxResult.OK, MessageBoxResult.Cancel };
                default: return new[] { MessageBoxResult.OK };
            }
        }

        static string Label(MessageBoxResult result)
        {
            switch (result)
            {
                case MessageBoxResult.Yes: return Ui.T("Да", "Yes");
                case MessageBoxResult.No: return Ui.T("Нет", "No");
                case MessageBoxResult.Cancel: return Ui.T("Отмена", "Cancel");
                default: return Ui.T("ОК", "OK");
            }
        }

        static void SetHeading(Window window, MessageBoxImage image)
        {
            string label, color, shape;
            const string circle = "M22,12 A10,10 0 1,1 2,12 A10,10 0 1,1 22,12 ";
            switch (image)
            {
                case MessageBoxImage.Error:
                    label = Ui.T("Ошибка", "Error");
                    color = "#FFA3A4";
                    shape = circle + "M8.5,8.5 L15.5,15.5 M15.5,8.5 L8.5,15.5";
                    break;
                case MessageBoxImage.Warning:
                    label = Ui.T("Внимание", "Warning");
                    color = "#FFBC80";
                    shape = "M10.3,4 Q12,1 13.7,4 L22,18 Q23.5,21 20,21 H4 Q0.5,21 2,18 Z M12,9 V13 M12,17 V17.15";
                    break;
                case MessageBoxImage.Question:
                    label = Ui.T("Подтверждение", "Confirmation");
                    color = "#BBA6FF";
                    shape = circle + "M9,9 A3,3 0 1,1 13.8,11.4 Q12,12.5 12,13.7 M12,17 V17.15";
                    break;
                default:
                    label = Ui.T("Информация", "Information");
                    color = "#69E5B9";
                    shape = circle + "M12,7 V7.15 M12,11 V17";
                    break;
            }
            var glyph = (Path)window.FindName("Glyph");
            glyph.Stroke = (Brush)new BrushConverter().ConvertFromString(color);
            glyph.Data = Geometry.Parse(shape);
            ((TextBlock)window.FindName("Heading")).Text = label;
        }

        // No native window is created here. QA can measure and render Content
        // without showing a dialog or entering the modal dispatcher loop.
        internal static Window Create(Window owner, string text, string title, MessageBoxButton buttons,
                                      MessageBoxImage image, MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var host = FindOwner(owner);
            var window = (Window)XamlReader.Parse(Markup);
            try
            {
                Theme.Apply(window);
                window.Title = String.IsNullOrWhiteSpace(title) ? "SoundStream" : title;
                if (host != null)
                {
                    window.Owner = host;
                    window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                    window.ShowInTaskbar = false;
                }
                window.SourceInitialized += (s,e) => DarkCaption(window);
                Rect area = SystemParameters.WorkArea;
                window.Width = Math.Min(494, Math.Max(240, area.Width - 24));
                window.MaxHeight = Math.Min(620, Math.Max(208, area.Height - 24));
                var message = (TextBlock)window.FindName("Message");
                message.Text = text ?? "";
                AutomationProperties.SetHelpText(window, message.Text);
                SetHeading(window, image);

                // The last choice is always the safe way out. Closing the
                // window, including Alt+F4, leaves this answer intact.
                var choices = Choices(buttons);
                var cancel = choices[choices.Length - 1];
                var primary = Array.IndexOf(choices, defaultResult) >= 0 ? defaultResult : cancel;
                window.Tag = cancel;
                var actions = (WrapPanel)window.FindName("Actions");
                foreach (var choice in choices)
                {
                    var answer = choice;
                    var button = new Button {
                        Content = Label(answer), Tag = answer, IsDefault = answer == primary,
                        IsCancel = answer == cancel, Style = (Style)window.Resources["DialogButton"]
                    };
                    button.Click += (s,e) => { window.Tag = answer; window.Close(); };
                    actions.Children.Add(button);
                    if (button.IsDefault) window.Loaded += (s,e) => button.Focus();
                }
                var scroller = (ScrollViewer)window.FindName("Scroller");
                window.PreviewKeyDown += (s,e) => {
                    if (e.Key == Key.Escape) { e.Handled = true; window.Close(); return; }
                    if (scroller.ScrollableHeight <= 0) return;
                    switch (e.Key)
                    {
                        case Key.PageDown: scroller.PageDown(); break;
                        case Key.PageUp: scroller.PageUp(); break;
                        case Key.Home: scroller.ScrollToTop(); break;
                        case Key.End: scroller.ScrollToBottom(); break;
                        default: return;
                    }
                    e.Handled = true;
                };
                return window;
            }
            catch
            {
                window.Close();
                throw;
            }
        }

        internal static MessageBoxResult Show(string text, string title = "SoundStream",
            MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            return Show(null, text, title, buttons, image, defaultResult);
        }

        internal static MessageBoxResult Show(Window owner, string text, string title,
            MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var choices = Choices(buttons);
            var cancel = choices[choices.Length - 1];
            var primary = Array.IndexOf(choices, defaultResult) >= 0 ? defaultResult : cancel;
            Window dialog = null;
            try
            {
                if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA &&
                    !System.Windows.Threading.Dispatcher.CurrentDispatcher.HasShutdownStarted)
                {
                    dialog = Create(owner, text, title, buttons, image, primary);
                    dialog.ShowDialog();
                    return (MessageBoxResult)dialog.Tag;
                }
            }
            catch (Exception)
            {
                // Setup and early startup errors can precede WPF resources.
                if (dialog != null && dialog.IsVisible) try { dialog.Close(); } catch (Exception) { }
            }
            // Keep the same safe default even if theme initialization fails.
            try { return System.Windows.MessageBox.Show(text ?? "", title ?? "SoundStream", buttons, image, primary); }
            catch (Exception) { return cancel; }
        }

        // Only constant markup is parsed. User text, file names and localized
        // labels are assigned to the controls after parsing.
        const string Markup = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Background='#111418' Foreground='#F5F6F8' FontFamily='Segoe UI' FontSize='14'
        SizeToContent='Height' ResizeMode='NoResize' WindowStartupLocation='CenterScreen'
        UseLayoutRounding='True' TextOptions.TextFormattingMode='Display'>
  <Window.Resources>
    <Style x:Key='DialogButton' TargetType='Button'>
      <Setter Property='Background' Value='#2B3039'/>
      <Setter Property='Foreground' Value='#F0F3F7'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='MinWidth' Value='94'/>
      <Setter Property='Height' Value='38'/>
      <Setter Property='Padding' Value='16,0'/>
      <Setter Property='Margin' Value='8,8,0,0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Grid>
              <Border CornerRadius='9' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
              </Border>
              <Border x:Name='State' CornerRadius='9' IsHitTestVisible='False' BorderThickness='1'/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='State' Property='Background' Value='#17FFFFFF'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='State' Property='Background' Value='#29000000'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='State' Property='BorderBrush' Value='#FAFFFD'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property='IsDefault' Value='True'>
          <Setter Property='Background' Value='#69E5B9'/>
          <Setter Property='Foreground' Value='#10241D'/>
        </Trigger>
      </Style.Triggers>
    </Style>
  </Window.Resources>
  <Grid Margin='18,16,18,17' KeyboardNavigation.TabNavigation='Cycle'>
    <Grid.RowDefinitions><RowDefinition Height='*'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
    <Border Background='#1B1F25' BorderBrush='#2C3139' BorderThickness='1' CornerRadius='14' Padding='18,16,16,18'>
      <Grid>
        <Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions>
        <DockPanel Margin='0,0,0,11'>
          <Path Name='Glyph' Width='24' Height='24' Margin='0,0,10,0' StrokeThickness='1.9'
                StrokeLineJoin='Round' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
          <TextBlock Name='Heading' FontSize='18' FontWeight='SemiBold' VerticalAlignment='Center' TextWrapping='Wrap'/>
        </DockPanel>
        <ScrollViewer Grid.Row='1' Name='Scroller' HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto'>
          <TextBlock Name='Message' Margin='0,0,5,0' TextWrapping='Wrap' LineHeight='21' Foreground='#D7DDE6'/>
        </ScrollViewer>
      </Grid>
    </Border>
    <WrapPanel Name='Actions' Grid.Row='1' Margin='0,8,0,0' HorizontalAlignment='Right'/>
  </Grid>
</Window>";
    }
}
