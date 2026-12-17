using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace SoundStream
{
    internal sealed class Wizard
    {
        readonly Window window;
        readonly Func<string, Task<string>> install;
        readonly Action<string> launch;
        readonly TextBox folder;
        readonly Button primary;
        readonly bool updating, current;
        bool busy, retry, launchFailed;
        string installedPath;
        Func<string> message;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

        sealed class DialogOwner : Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public DialogOwner(Window w) { Handle = new WindowInteropHelper(w).Handle; }
        }

        public static Window Create(string initialFolder, Func<string, Task<string>> install, Action<string> launch)
        {
            return new Wizard(initialFolder, install, launch, false, false, null).window;
        }

        public static Window Update(string path, Func<string, Task<string>> update, Action<string> launch,
                                    bool current, string warning)
        {
            return new Wizard(path,update,launch,true,current,warning).window;
        }

        Wizard(string initialFolder, Func<string, Task<string>> install, Action<string> launch,
               bool updating, bool current, string warning)
        {
            this.install = install;
            this.launch = launch;
            this.updating = updating;
            this.current = current;
            using (var stream = new MemoryStream(Program.Resource("Wizard.xaml")))
                window = (Window)XamlReader.Load(stream);
            window.Width = Math.Min(window.Width, SystemParameters.WorkArea.Width - 12);
            Get<ScrollViewer>("Body").MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height * .48);
            window.SourceInitialized += (s, e) => {
                int dark = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref dark, 4);
            };
            window.Closing += (s, e) => { if (busy) e.Cancel = true; };
            window.KeyDown += (s, e) => {
                if (e.Key == Key.Escape && !busy) { e.Handled = true; window.Close(); }
            };
            folder = Get<TextBox>("Folder");
            primary = Get<Button>("Primary");
            folder.Text = String.IsNullOrWhiteSpace(initialFolder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "SoundStream")
                : initialFolder;
            if (updating)
            {
                Get<TextBlock>("UpdateNote").Visibility = Visibility.Visible;
                Get<Button>("Browse").Visibility = Visibility.Collapsed;
                folder.IsReadOnly = true;
                if (current) installedPath = initialFolder;
                else if (warning != null) {
                    if (warning == Program.CloseForUpdate) message = () => Program.CloseForUpdate;
                    else message = () => warning;
                }
            }
            else
            {
                folder.TextChanged += (s, e) => {
                    if (message == null) return;
                    message = null;
                    retry = false;
                    Refresh();
                };
                Get<Button>("Browse").Click += (s, e) => Browse();
            }
            Get<RadioButton>(Ui.English ? "Eu" : "Ru").IsChecked = true;
            Get<RadioButton>("Ru").Checked += (s,e) => ChooseLanguage(false);
            Get<RadioButton>("Eu").Checked += (s,e) => ChooseLanguage(true);
            Get<Button>("License").Click += (s,e) => LicenseView.Show(window);
            Refresh();
            primary.Click += async (s, e) => {
                if (busy) return;
                if (installedPath == null) await Start();
                else Launch();
            };
        }

        T Get<T>(string name) where T : class { return (T)window.FindName(name); }

        void ChooseLanguage(bool english)
        {
            if (english == Ui.English) return;
            Ui.English = english;
            Refresh();
            if (!Ui.Save())
                ThemeDialog.Show(window,Ui.T("Не удалось сохранить язык. Выбор действует до закрытия мастера.",
                    "Could not save the language. This choice will last until you close setup."),
                    "SoundStream", MessageBoxButton.OK,MessageBoxImage.Warning);
        }

        // Render the current step again without resetting the selected installation path.
        void Refresh()
        {
            bool complete = installedPath != null;
            window.Title = updating ? Ui.T("Обновление SoundStream","Update SoundStream")
                                    : Ui.T("Установка SoundStream","Install SoundStream");
            Get<TextBlock>("Subtitle").Text = Ui.T("Музыка, звуки и голос в одном микрофоне","Music, sound effects and voice in one microphone");
            var license = Get<Button>("License");
            license.IsEnabled = !busy;
            string label = Ui.T("Лицензия SoundStream","SoundStream license");
            Get<TextBlock>("LicenseLabel").Text = label;
            AutomationProperties.SetName(license,label);
            var consent = Get<TextBlock>("Consent");
            consent.Visibility = complete || busy ? Visibility.Collapsed : Visibility.Visible;
            consent.Text = updating
                ? Ui.T("При обновлении ты принимаешь условия лицензии.","By updating, you accept the license terms.")
                : Ui.T("При установке ты принимаешь условия лицензии.","By installing, you accept the license terms.");
            AutomationProperties.SetHelpText(primary, complete || busy ? "" : consent.Text);
            var browse = Get<Button>("Browse");
            string location = Ui.T("Папка установки","Installation folder");
            string select = Ui.T("Выбрать папку","Choose folder");
            browse.ToolTip = select + "…";
            AutomationProperties.SetName(browse,select);
            AutomationProperties.SetName(folder,location);
            Get<TextBlock>("FolderLabel").Text = updating ? Ui.T("Обновление до версии 1.6.0","Update to version 1.6.0") : location;
            Get<TextBlock>("UpdateNote").Text = Ui.T("Библиотека, настройки и подключение микрофона сохранятся.",
                "Your library, settings and microphone connection will stay in place.");
            Get<TextBlock>("Activity").Text = updating ? Ui.T("Обновляем SoundStream","Updating SoundStream")
                                                       : Ui.T("Устанавливаем SoundStream","Installing SoundStream");
            Get<Border>("Languages").IsEnabled = !busy;
            primary.IsEnabled = !busy;
            Get<StackPanel>("Options").Visibility = busy || complete ? Visibility.Collapsed : Visibility.Visible;
            Get<StackPanel>("Progress").Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            Get<Grid>("Complete").Visibility = complete ? Visibility.Visible : Visibility.Collapsed;
            if (busy) {
                primary.Content = updating ? Ui.T("Обновление…","Updating…") : Ui.T("Установка…","Installing…");
            } else if (complete) {
                Complete();
            } else {
                var error = Get<TextBlock>("Error");
                error.Text = message == null ? "" : message();
                error.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
                primary.Content = updating ? Ui.T("Обновить","Update")
                    : retry ? Ui.T("Повторить","Try again") : Ui.T("Установить","Install");
            }
        }

        void Browse()
        {
            try {
                using (var picker = new Forms.FolderBrowserDialog()) {
                    picker.Description = Ui.T("Выбери папку для установки SoundStream",
                        "Choose a folder for SoundStream.");
                    picker.ShowNewFolderButton = true;
                    string path = folder.Text.Trim();
                    if (Directory.Exists(path)) picker.SelectedPath = path;
                    else if (path.Length > 0) {
                        try {
                            string parent = Path.GetDirectoryName(path);
                            if (Directory.Exists(parent)) picker.SelectedPath = parent;
                        } catch (ArgumentException) { }
                    }
                    if (picker.ShowDialog(new DialogOwner(window)) == Forms.DialogResult.OK) {
                        folder.Text = picker.SelectedPath;
                        folder.CaretIndex = folder.Text.Length;
                    }
                }
            } catch (Exception ex) { message = () => Program.ErrorText(ex); Refresh(); }
        }

        async Task Start()
        {
            string path = folder.Text.Trim();
            if (!Absolute(path)) {
                message = () => Ui.T("Введи полный путь или выбери папку справа.",
                    "Enter a full path or use the folder button on the right.");
                Refresh();
                folder.Focus();
                return;
            }
            busy = true;
            message = null;
            Refresh();
            try {
                string warning = await install(path);
                installedPath = path;
                if (!String.IsNullOrWhiteSpace(warning)) message = () => warning;
            }
            catch (OperationCanceledException) { Canceled(); }
            catch (Win32Exception ex) {
                if (ex.NativeErrorCode == 1223) Canceled();
                else message = () => Program.ErrorText(ex);
            }
            catch (Exception ex) { message = () => Program.ErrorText(ex); }
            finally {
                busy = false;
                retry = installedPath == null;
                Refresh();
                Get<ScrollViewer>("Body").ScrollToTop();
            }
        }

        static bool Absolute(string path)
        {
            try {
                if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
                string root = Path.GetPathRoot(path);
                return root != null && root.Length >= 3;
            } catch (ArgumentException) { return false; }
        }

        void Canceled()
        {
            message = () => updating
                ? Ui.T("Обновление отменено. Версия приложения не изменилась.",
                       "Update canceled. Your installed version is unchanged.")
                : Ui.T("Установка отменена. Выбери другую папку или повтори попытку.",
                       "Installation canceled. Choose another folder or try again.");
        }

        void Complete()
        {
            bool notice = message != null;
            Get<TextBlock>("Headline").Text = launchFailed
                ? Ui.T("Не удалось открыть SoundStream","Could not open SoundStream")
                : current ? Ui.T("SoundStream 1.6.0 уже установлен","SoundStream 1.6.0 is already installed")
                : updating ? Ui.T("SoundStream обновлён до 1.6.0","SoundStream updated to 1.6.0")
                : Ui.T("SoundStream установлен","SoundStream is installed");
            Get<TextBlock>("Detail").Text = notice ? message() : updating
                ? Ui.T("Библиотека, настройки и подключение микрофона сохранены.",
                       "Your library, settings and microphone connection are unchanged.")
                : Ui.T("Эффект микрофона можно подключить в приложении.",
                       "You can enable the microphone effect in the app.");
            var symbol = Get<System.Windows.Shapes.Path>("Symbol");
            symbol.Data = Geometry.Parse(notice ? "M12,5 V14 M12,18 V18.3" : "M4,12 L10,18 20,6");
            symbol.Stroke = notice ? new SolidColorBrush(Color.FromRgb(255, 188, 128)) : (Brush)window.Resources["Mint"];
            Get<Border>("Badge").Background = new SolidColorBrush(notice ? Color.FromRgb(66, 49, 37) : Color.FromRgb(31, 59, 52));
            primary.Content = Ui.T("Открыть SoundStream","Open SoundStream");
        }

        void Launch()
        {
            try { launch(installedPath); window.Close(); }
            catch (Exception ex) {
                launchFailed = true;
                message = () => Program.ErrorText(ex);
                Refresh();
            }
        }
    }
}
