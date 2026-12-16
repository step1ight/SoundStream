using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace SoundStream
{
    internal static class LicenseView
    {
        static string ReadText()
        {
            string text = Encoding.UTF8.GetString(Program.Resource("LICENSE"));
            // Match a line of its own. Preserve the original wording and line
            // endings inside each section, including indentation and links.
            var separator = Regex.Match(text, @"(?m)^---\r?$");
            if (separator.Success)
                text = Ui.English ? text.Substring(separator.Index + separator.Length)
                                  : text.Substring(0, separator.Index);
            return text.Trim('\r', '\n');
        }

        internal static Window Create(Window owner)
        {
            string title = Ui.T("Лицензия", "License");
            var window = ThemeDialog.Create(owner, ReadText(), "SoundStream · " + title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            var area = SystemParameters.WorkArea;
            window.Width = Math.Min(720, Math.Max(240, area.Width - 28));
            window.MaxHeight = Math.Min(820, Math.Max(230, area.Height - 28));
            ((TextBlock)window.FindName("Heading")).Text = title;
            var message = (TextBlock)window.FindName("Message");
            message.LineHeight = 23;
            message.Margin = new Thickness(0, 0, 12, 0);
            ((ScrollViewer)window.FindName("Scroller")).MaxHeight = Math.Max(48, window.MaxHeight - 214);
            var actions = (WrapPanel)window.FindName("Actions");
            ((Button)actions.Children[0]).Content = Ui.T("Закрыть", "Close");
            return window;
        }

        internal static void Show(Window owner)
        {
            try { Create(owner).ShowDialog(); }
            catch (Exception)
            {
                ThemeDialog.Show(owner, Ui.T("Не удалось открыть текст лицензии.", "Could not open the license text."),
                    "SoundStream", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
