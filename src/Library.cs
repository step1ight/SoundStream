using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace SoundStream
{
    internal sealed class Library : IDisposable
    {
        sealed class Item
        {
            public string File;
            public int Key, Mods;
            public bool Conflict;
            public int Number { get; set; }
            public int Id { get { return 0x1000 | (Mods << 8) | Key; } }
            public string Label { get { return Path.GetFileNameWithoutExtension(File); } }
            public string Detail { get { return Path.GetExtension(File).TrimStart('.').ToUpperInvariant() + "   ·   " + Path.GetDirectoryName(File); } }
            public string FullPath { get { return File; } }
            public string Keys { get { return Key == 0 ? "" : KeyName(Mods, Key); } }
            public string Badge { get { return Conflict ? Keys + Ui.T("  ·  занято","  ·  in use") : Keys; } }
            public string KeyColor { get { return Conflict ? "#FFBC80" : "#DCE2ED"; } }
            public string NumberColor { get { return Number <= 4 ? "#69E5B9" : "#97A2B1"; } }
        }

        readonly Window owner;
        readonly Action<int> play;
        readonly Action stop, changed;
        readonly string file;
        readonly List<Item> items = new List<Item>();
        readonly Dictionary<int,Item> registered = new Dictionary<int,Item>();
        IntPtr hwnd;
        HwndSource source;
        Window view, recorder;
        ListBox list;
        TextBox search;
        bool disposed, picking, paused;
        int? storageError;
        bool saveFailed;
        internal Func<int,int,bool> CommandReserved;
        internal Action<bool> TypingChanged;
        internal Func<int,int,bool> Intercept;
        Action<int,int> record;
        Action<string> warn;

        [DllImport("user32.dll", SetLastError=true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public Library(Window owner, Action<int> play, Action stop, Action changed)
            : this(owner, play, stop, changed, null) { }

        internal Library(Window owner, Action<int> play, Action stop, Action changed, string storage, Func<int,int,bool> reserved = null)
        {
            this.owner = owner;
            this.play = play;
            this.stop = stop;
            this.changed = changed;
            file = storage ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SoundStream", "library.txt");
            CommandReserved = reserved;
            Load();
            if (new WindowInteropHelper(owner).Handle != IntPtr.Zero) Attach(null,null);
            else owner.SourceInitialized += Attach;
        }

        public int Count { get { return items.Count; } }
        public bool IsBinding { get { return recorder != null; } }
        public void ReservedKey() { if (warn != null) warn(Ui.T("Уже используется в настройках.", "Already assigned in Settings.")); }
        internal bool Uses(int mods, int key) { return key != 0 && items.Any(t => t.Mods == mods && t.Key == key); }
        bool Has(int index) { return index >= 0 && index < items.Count; }
        public string PathAt(int index) { return Has(index) ? items[index].File : ""; }
        public string KeysAt(int index) { return Has(index) ? items[index].Badge : ""; }

        static bool AudioPath(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return (ext == ".mp3" || ext == ".wav" || ext == ".m4a") && Path.IsPathRooted(path);
        }

        void Load()
        {
            if (!File.Exists(file)) return;
            try
            {
                var ids = new HashSet<int>();
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string[] parts = line.Split('\t');
                    if (parts.Length != 3 || !AudioPath(parts[2])) continue;
                    var item = new Item { File = parts[2] };
                    int mods, key;
                    if (Int32.TryParse(parts[0], out mods) && Int32.TryParse(parts[1], out key)
                        && Valid(mods,key) && !Reserved(mods,key) && ids.Add((mods << 8) | key))
                    { item.Mods = mods; item.Key = key; }
                    items.Add(item);
                }
            }
            catch (Exception ex) { storageError = ex.HResult; saveFailed = false; }
        }

        string StorageIssue()
        {
            string reason = saveFailed
                ? Ui.T("Не удалось сохранить библиотеку.", "Could not save the sound library.")
                : Ui.T("Не удалось прочитать библиотеку.", "Could not read the sound library.");
            return reason + Ui.T(" Проверь доступ к library.txt.", " Check access to library.txt.") +
                " (0x" + storageError.Value.ToString("X8") + ")";
        }

        void Commit(Item select)
        {
            string temp = file + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllLines(temp,items.Select(t => t.Mods + "\t" + t.Key + "\t" + t.File),Encoding.UTF8);
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp,file);
                storageError = null;
            }
            catch (Exception ex)
            {
                storageError = ex.HResult;
                saveFailed = true;
                if (view == null) MessageBox.Show(owner,StorageIssue(),"SoundStream");
            }
            Sync();
            Refresh(select);
            changed();
        }

        public void Set(int i, string path)
        {
            if (i < 0 || disposed) return;
            if (String.IsNullOrEmpty(path))
            {
                if (!Has(i)) return;
                items.RemoveAt(i);
                Commit(items.Count == 0 ? null : items[Math.Min(i,items.Count - 1)]);
                return;
            }
            if (!AudioPath(path) || !File.Exists(path))
            {
                MessageBox.Show(view ?? owner,Ui.T("Выбери существующий файл MP3, WAV или M4A.",
                    "Choose an existing MP3, WAV or M4A file."),"SoundStream");
                return;
            }
            var item = Has(i) ? items[i] : new Item();
            if (!Has(i)) items.Add(item);
            item.File = path;
            Commit(item);
        }

        void AddFiles(string[] paths)
        {
            if (paths == null || paths.Length == 0) return;
            var known = new HashSet<string>(items.Select(t => t.File), StringComparer.OrdinalIgnoreCase);
            Item first = null;
            int count = 0;
            foreach (var path in paths)
            {
                if (!AudioPath(path) || !File.Exists(path) || !known.Add(path)) continue;
                var item = new Item { File = path };
                items.Add(item);
                if (first == null) first = item;
                ++count;
            }
            if (first != null)
            {
                search.Clear();
                Commit(first);
            }
            if (count < paths.Length) Status(String.Format(Ui.T(
                "Добавлено {0}. Пропущены повторы, недоступные файлы или другие форматы.",
                "Added {0}. Skipped duplicates, unavailable files or unsupported formats."), count));
        }

        void Pick()
        {
            var dialog = new OpenFileDialog {
                Title = Ui.T("Добавить звуки","Add sounds"), Multiselect = true, CheckFileExists = true,
                Filter = Ui.T("Аудиофайлы","Audio files") + " (*.mp3, *.wav, *.m4a)|*.mp3;*.wav;*.m4a"
            };
            WithFilePicker(()=>{ if (dialog.ShowDialog(view) == true) AddFiles(dialog.FileNames); });
        }

        internal void WithFilePicker(Action open)
        {
            if(picking || disposed) return;
            picking=true;
            try { Sync(); open(); }
            finally { picking=false; Sync(); }
        }

        bool Reserved(int mods, int key)
        {
            if (CommandReserved != null) return CommandReserved(mods, key);
            return mods == 3 && (key == 0x4D || key == 0x23 || key == 0x30);
        }
        internal static bool Valid(int mods, int key)
        {
            return mods >= 0 && mods <= 15 && key >= 8 && key <= 254 &&
                key != 0x1B && key != 0x5B && key != 0x5C && (key < 16 || key > 18) &&
                (key < 160 || key > 165) && KeyInterop.KeyFromVirtualKey(key) != Key.None;
        }
        internal static string KeyName(int mods, int key)
        {
            string label;
            if (key >= 48 && key <= 57) label = ((char)key).ToString();
            else if (key >= 96 && key <= 105) label = "Num " + (key - 96);
            else if (key >= 106 && key <= 111) label = "Num " + "*+,−./"[key-106];
            else if (key == 13) label = "Enter";
            else if (key == 32) label = "Space";
            else if (key == 33) label = "PgUp";
            else if (key == 34) label = "PgDn";
            else label = KeyInterop.KeyFromVirtualKey(key).ToString();
            return ((mods & 2) != 0 ? "Ctrl+" : "") + ((mods & 1) != 0 ? "Alt+" : "") +
                   ((mods & 4) != 0 ? "Shift+" : "") + ((mods & 8) != 0 ? "Win+" : "") + label;
        }

        void Attach(object sender, EventArgs args)
        {
            hwnd = new WindowInteropHelper(owner).Handle;
            source = HwndSource.FromHwnd(hwnd);
            source.AddHook(HotKey);
            Sync();
        }

        bool Register(Item item)
        {
            if (registered.ContainsKey(item.Id)) return registered[item.Id] == item;
            if (!RegisterHotKey(hwnd,item.Id,(uint)(0x4000 | item.Mods),(uint)item.Key)) return false;
            registered.Add(item.Id,item);
            return true;
        }

        void Sync()
        {
            // Single-letter binds must not intercept typing in search or the file picker.
            bool pause = disposed || picking || (view != null && view.IsActive && search != null && search.IsKeyboardFocusWithin);
            if (paused != pause)
            {
                paused = pause;
                if (TypingChanged != null) TypingChanged(pause);
            }
            if (hwnd == IntPtr.Zero) return;
            var wanted = new HashSet<Item>(items.Where(t => t.Key != 0));
            foreach (int id in registered.Keys.ToArray())
            {
                var old = registered[id];
                if (!pause && old.Id == id && wanted.Contains(old)) continue;
                UnregisterHotKey(hwnd,id);
                registered.Remove(id);
            }
            if (pause) return;
            bool dirty = false;
            foreach (var item in items)
            {
                bool conflict = item.Key != 0 && !Register(item);
                dirty |= item.Conflict != conflict;
                item.Conflict = conflict;
            }
            if (dirty && !disposed)
            {
                if (list != null) { list.Items.Refresh(); Status(null); }
                owner.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) changed(); }));
            }
        }

        IntPtr HotKey(IntPtr handle, int msg, IntPtr wp, IntPtr lp, ref bool handled)
        {
            Item item;
            if (msg != 0x312 || disposed || !registered.TryGetValue(wp.ToInt32(),out item)) return IntPtr.Zero;
            handled = true;
            if (Intercept != null && Intercept(item.Mods, item.Key)) return IntPtr.Zero;
            if (record != null)
            {
                if (recorder.IsActive) record(item.Mods,item.Key);
                return IntPtr.Zero;
            }
            owner.Dispatcher.BeginInvoke(new Action(() => {
                int index = items.IndexOf(item);
                if (!disposed && !paused && !IsBinding && index >= 0 && (Intercept==null || !Intercept(item.Mods,item.Key))) play(index);
            }));
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            owner.SourceInitialized -= Attach;
            Sync();
            if (source != null && !source.IsDisposed) source.RemoveHook(HotKey);
            if (recorder != null && recorder.IsVisible) recorder.Close();
            if (view != null && view.IsVisible) view.Close();
        }

        Window MakeWindow(string markup, Window parent)
        {
            var window = (Window)XamlReader.Parse(markup);
            var style = owner.TryFindResource(typeof(Button)) as Style;
            if (style != null) window.Resources[typeof(Button)] = style;
            window.Owner = parent;
            window.MaxHeight = SystemParameters.WorkArea.Height;
            window.Height = Math.Min(window.Height,window.MaxHeight);
            window.SourceInitialized += delegate {
                int dark = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,20,ref dark,4);
            };
            return window;
        }

        public void Bind(int i)
        {
            if (!Has(i) || disposed || IsBinding) return;
            var item = items[i];
            var dialog = MakeWindow(BindMarkup,view ?? owner);
            recorder = dialog;
            var message = (TextBlock)dialog.FindName("Hint");
            var preview = (TextBlock)dialog.FindName("Chord");
            var ok = (Button)dialog.FindName("Save");
            var clear = (Button)dialog.FindName("Clear");
            dialog.Title = Ui.T("Горячие клавиши", "Hotkeys");
            message.Text = Ui.T("Нажми клавишу или сочетание, например Ctrl+F3. Если они не появились, их может перехватывать другая программа.",
                "Press a key or a shortcut such as Ctrl+F3. If nothing appears, another app may be using it.");
            ok.Content = Ui.T("Сохранить", "Save");
            clear.Content = Ui.T("Сбросить", "Clear");
            ((Button)dialog.FindName("Cancel")).Content = Ui.T("Отмена", "Cancel");
            ((TextBlock)dialog.FindName("NameLabel")).Text = item.Label;
            int mods = item.Mods, key = item.Key;
            clear.IsEnabled = key != 0;
            preview.Text = key == 0 ? Ui.T("Нажми клавиши", "Press a shortcut") : item.Keys;
            warn = text => {
                message.Foreground = Brushes.LightSalmon;
                message.Text = text;
                ok.IsEnabled = false;
            };
            record = (m,k) => {
                if (!Valid(m,k)) return;
                preview.Text = KeyName(m,k);
                if ((m==1 && k==0x73) || (m==0 && (k==8 || k==9 || k==13 || (k>=32 && k<=40) || k==45 || k==46))) {
                    warn(Ui.T("Для этой клавиши добавь Ctrl или выбери другое сочетание.",
                              "Add Ctrl to this key or choose another shortcut."));
                    return;
                }
                if (Reserved(m,k)) { ReservedKey(); return; }
                var duplicate = items.FirstOrDefault(t => t != item && t.Mods == m && t.Key == k);
                if (duplicate != null) { warn(String.Format(Ui.T("Уже назначено для «{0}».", "Already assigned to “{0}”."), duplicate.Label)); return; }
                key = k; mods = m;
                message.Foreground = Brushes.LightSteelBlue;
                message.Text = m == 0 && ((k >= 48 && k <= 57) || (k >= 65 && k <= 90))
                    ? Ui.T("Пока SoundStream открыт, эту букву или цифру нельзя будет вводить в других программах.",
                        "While SoundStream is open, you won’t be able to type this letter or number in other apps.")
                    : Ui.T("Клавиши работают и в других окнах, пока SoundStream открыт.",
                        "This shortcut also works in other apps while SoundStream is open.");
                ok.IsEnabled = true;
            };
            dialog.PreviewKeyDown += (s,e) => {
                Key k = e.Key == Key.System ? e.SystemKey : e.Key;
                if (k == Key.Escape) { e.Handled = true; dialog.Close(); return; }
                if (k == Key.Enter && ok.IsEnabled && Keyboard.Modifiers == ModifierKeys.None)
                { e.Handled = true; ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return; }
                e.Handled = true;
                if (!e.IsRepeat) record((int)Keyboard.Modifiers,KeyInterop.VirtualKeyFromKey(k));
            };
            clear.Click += delegate {
                item.Key = item.Mods = 0;
                Commit(item);
                dialog.Close();
            };
            ok.Click += delegate {
                if (!ok.IsEnabled) return;
                var candidate = new Item { Key = key, Mods = mods };
                if (candidate.Id != item.Id || !registered.ContainsKey(candidate.Id))
                {
                    if (!Register(candidate)) { warn(Ui.T("Сочетание занято другой программой или Windows. Выбери другое.",
                        "Windows or another app is using that shortcut. Choose another one.")); return; }
                    registered[candidate.Id] = item;
                }
                item.Key = key;
                item.Mods = mods;
                Commit(item);
                dialog.Close();
            };
            try { dialog.ShowDialog(); }
            finally { recorder = null; record = null; warn = null; }
        }

        Button Btn(string name) { return (Button)view.FindName(name); }
        TextBlock Text(string name) { return (TextBlock)view.FindName(name); }
        Item Selected { get { return list == null ? null : list.SelectedItem as Item; } }
        int Index { get { return items.IndexOf(Selected); } }

        void Status(string text)
        {
            if (view == null) return;
            if (storageError.HasValue) text = StorageIssue();
            if (String.IsNullOrEmpty(text) && items.Any(t => t.Conflict))
                text = Ui.T("Некоторые сочетания заняты. Выбери другие в разделе «Клавиши».",
                    "Some shortcuts are in use. Choose different ones in Hotkeys.");
            Text("Status").Foreground = String.IsNullOrEmpty(text) ? Brushes.LightSteelBlue : Brushes.LightSalmon;
            Text("Status").Text = text ?? Ui.T("Первые четыре звука видны на главной панели. Двойной щелчок запускает звук.",
                "The first four sounds appear on the main panel. Double-click a sound to play it.");
        }

        void Selection()
        {
            if (view == null) return;
            int i = Index;
            Btn("Play").IsEnabled = Btn("Remove").IsEnabled = Btn("Bind").IsEnabled = i >= 0;
            bool filtered = !String.IsNullOrWhiteSpace(search.Text);
            Btn("Up").IsEnabled = !filtered && i > 0;
            Btn("Down").IsEnabled = !filtered && i >= 0 && i < items.Count - 1;
            Status(filtered ? Ui.T("Чтобы изменить порядок, очисти поиск.", "Clear the search to reorder sounds.") : null);
        }

        void Move(int delta)
        {
            int i = Index;
            if (i < 0 || !Has(i+delta) || !String.IsNullOrWhiteSpace(search.Text)) return;
            var item = items[i];
            items.RemoveAt(i);
            items.Insert(i+delta,item);
            Commit(item);
        }

        void Refresh(Item select)
        {
            if (view == null) return;
            string filter = search.Text.Trim();
            for (int i=0; i<items.Count; i++) items[i].Number = i + 1;
            var visible = items.Where(t => filter.Length == 0 ||
                t.Label.IndexOf(filter,StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                t.Keys.IndexOf(filter,StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            list.ItemsSource = visible;
            Text("Count").Text = filter.Length == 0 ? items.Count.ToString() : visible.Count + " / " + items.Count;
            Text("EmptyTitle").Text = filter.Length == 0 ? Ui.T("Перетащи звуки сюда", "Drop sounds here") : Ui.T("Ничего не найдено", "No results");
            Text("EmptyHint").Text = filter.Length == 0
                ? Ui.T("MP3, WAV и M4A  ·  Можно добавить сразу несколько файлов", "MP3, WAV and M4A  ·  Add several files at once")
                : Ui.T("Попробуй другое название или сочетание клавиш", "Try another name or shortcut");
            ((FrameworkElement)view.FindName("Empty")).Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Btn("Reset").Visibility = search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            list.SelectedItem = visible.Contains(select) ? select : visible.FirstOrDefault();
            if (Selected != null) list.ScrollIntoView(Selected);
            Selection();
        }

        internal void RefreshLanguage()
        {
            if (view == null || disposed) return;
            string title = Ui.T("Библиотека звуков", "Sound library");
            view.Title = title + " · SoundStream";
            Text("LibraryTitle").Text = title;
            Btn("Add").Content = Ui.T("＋  Добавить звуки", "＋  Add sounds");
            Btn("Reset").ToolTip = Ui.T("Очистить поиск", "Clear search");
            Text("SearchHint").Text = Ui.T("Поиск по названию или клавишам", "Search by name or shortcut");
            Btn("Remove").Content = Ui.T("Убрать", "Remove");
            Btn("Remove").ToolTip = Ui.T("Убрать из списка. Файл останется на диске.", "Remove from the library. Keep the file on disk.");
            Btn("Down").ToolTip = Ui.T("Переместить ниже", "Move down");
            Btn("Up").ToolTip = Ui.T("Переместить выше", "Move up");
            Btn("Play").Content = Ui.T("▶  Играть", "▶  Play");
            Btn("Stop").Content = Ui.T("■  Стоп", "■  Stop");
            Btn("Bind").Content = Ui.T("Клавиши…", "Hotkeys…");
            Refresh(Selected);
        }

        public void Show()
        {
            if (disposed) return;
            if (view != null)
            {
                RefreshLanguage();
                if (view.WindowState == WindowState.Minimized) view.WindowState = WindowState.Normal;
                view.Activate();
                return;
            }
            view = MakeWindow(Markup,owner);
            list = (ListBox)view.FindName("Items");
            search = (TextBox)view.FindName("Search");
            Btn("Add").Click += (s,e) => Pick();
            Btn("Stop").Click += (s,e) => stop();
            Btn("Play").Click += (s,e) => { if (Index >= 0) play(Index); };
            Btn("Bind").Click += (s,e) => Bind(Index);
            Btn("Remove").Click += (s,e) => Set(Index,"");
            Btn("Up").Click += (s,e) => Move(-1);
            Btn("Down").Click += (s,e) => Move(1);
            Btn("Reset").Click += (s,e) => { search.Clear(); search.Focus(); };
            search.TextChanged += (s,e) => Refresh(Selected);
            search.GotKeyboardFocus += (s,e) => Sync();
            search.LostKeyboardFocus += (s,e) => Sync();
            list.SelectionChanged += (s,e) => Selection();
            list.MouseDoubleClick += (s,e) => {
                var row = ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem;
                if (row != null && Index >= 0 && e.ChangedButton == MouseButton.Left) play(Index);
            };
            view.PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Escape)
                {
                    if (search.Text.Length == 0) view.Close(); else search.Clear();
                    e.Handled = true;
                }
                else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                { search.Focus(); search.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Enter && (list.IsKeyboardFocusWithin || search.IsKeyboardFocusWithin) && Index >= 0)
                { play(Index); e.Handled = true; }
                else if (e.Key == Key.Delete && list.IsKeyboardFocusWithin)
                { Set(Index,""); e.Handled = true; }
            };
            view.PreviewDragOver += (s,e) => {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            view.PreviewDrop += (s,e) => {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) AddFiles(e.Data.GetData(DataFormats.FileDrop) as string[]);
                e.Handled = true;
            };
            view.Activated += (s,e) => Sync();
            view.Deactivated += (s,e) => Sync();
            view.Closed += (s,e) => { view = null; list = null; search = null; Sync(); };
            RefreshLanguage();
            view.Show();
        }

        const string BindMarkup = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
  WindowStartupLocation='CenterOwner' Width='450' Height='326' ResizeMode='NoResize'
  Background='#111418' Foreground='#F5F6F8'
  FontFamily='Segoe UI' FontSize='14' ShowInTaskbar='False' UseLayoutRounding='True'>
  <Grid Margin='22'>
    <Grid.RowDefinitions>
      <RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='*'/><RowDefinition Height='Auto'/>
    </Grid.RowDefinitions>
    <TextBlock Name='NameLabel' FontSize='19' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/>
    <Border Grid.Row='1' CornerRadius='12' Margin='0,14,0,12' Padding='12,18' Background='#1B2928' BorderBrush='#345B52' BorderThickness='1'>
      <Viewbox StretchDirection='DownOnly' Height='30'>
        <TextBlock Name='Chord' FontSize='21' FontWeight='SemiBold' Foreground='#69E5B9'/>
      </Viewbox>
    </Border>
    <TextBlock Grid.Row='2' Name='Hint' TextWrapping='Wrap' Foreground='#B3BECE' TextTrimming='CharacterEllipsis'/>
    <DockPanel Grid.Row='3' LastChildFill='False' Margin='0,8,0,0'>
      <Button Name='Save' DockPanel.Dock='Right' Background='#69E5B9' Foreground='#10241D' IsEnabled='False'/>
      <Button Name='Cancel' DockPanel.Dock='Right' Margin='0,0,8,0' IsCancel='True'/>
      <Button Name='Clear' Foreground='#FFBC80' Padding='9,8' Background='Transparent'/>
    </DockPanel>
  </Grid>
</Window>";

        const string Markup = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
 Width='754' Height='595' MinWidth='655' MinHeight='430'
 WindowStartupLocation='CenterOwner' Background='#111418' Foreground='#F5F6F8' FontFamily='Segoe UI'
 FontSize='14' UseLayoutRounding='True' TextOptions.TextFormattingMode='Display' AllowDrop='True'>
  <Grid Margin='22,18,22,18'>
    <Grid.RowDefinitions>
      <RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='*'/>
      <RowDefinition Height='Auto'/><RowDefinition Height='Auto'/>
    </Grid.RowDefinitions>
    <DockPanel LastChildFill='False'>
      <Button Name='Add' DockPanel.Dock='Right' Background='#69E5B9' Foreground='#10241D'/>
      <TextBlock Name='LibraryTitle' FontSize='23' FontWeight='SemiBold' VerticalAlignment='Center'/>
      <Border Background='#252D37' CornerRadius='11' Padding='10,3' VerticalAlignment='Center' Margin='12,0,0,0'>
        <TextBlock Name='Count' FontSize='13' FontWeight='SemiBold' Foreground='#C1CBD9'/>
      </Border>
    </DockPanel>
    <Border Grid.Row='1' Background='#1B1F25' Margin='0,16,0,12' BorderThickness='1' BorderBrush='#353C45' CornerRadius='10' Padding='13,0,3,0' Height='43'>
      <DockPanel>
        <Button Name='Reset' DockPanel.Dock='Right' Content='×' FontSize='19' Padding='10,2' Background='Transparent'/>
        <Path Stroke='#AAB4C3' StrokeThickness='1.5' StrokeEndLineCap='Round' Data='M14,8 A6,6 0 1,1 2,8 A6,6 0 1,1 14,8 M12,12 L18,18' VerticalAlignment='Center' Margin='0,0,12,1'/>
        <Grid>
          <TextBlock Name='SearchHint' Foreground='#9BA6B5' VerticalAlignment='Center' IsHitTestVisible='False'>
            <TextBlock.Style><Style TargetType='TextBlock'><Setter Property='Visibility' Value='Collapsed'/>
              <Style.Triggers><DataTrigger Binding='{Binding Text,ElementName=Search}' Value=''><Setter Property='Visibility' Value='Visible'/></DataTrigger></Style.Triggers>
            </Style></TextBlock.Style>
          </TextBlock>
          <TextBox Name='Search' Background='Transparent' BorderThickness='0' Foreground='#F5F6F8' CaretBrush='#69E5B9' VerticalContentAlignment='Center' Padding='0'/>
        </Grid>
      </DockPanel>
    </Border>
    <Border Grid.Row='2' Background='#1B1F25' BorderThickness='1' BorderBrush='#2C3139' CornerRadius='14' Padding='7'>
      <Grid>
        <ListBox Name='Items' BorderThickness='0' Background='Transparent' Foreground='#F5F6F8'
          HorizontalContentAlignment='Stretch' ScrollViewer.HorizontalScrollBarVisibility='Disabled'
          ScrollViewer.VerticalScrollBarVisibility='Visible' VirtualizingPanel.ScrollUnit='Pixel'
          VirtualizingPanel.IsVirtualizing='True' VirtualizingPanel.VirtualizationMode='Recycling'>
          <ListBox.Resources>
            <Style TargetType='ScrollBar'>
              <Setter Property='Width' Value='10'/>
              <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
                <Track Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical' Margin='3,4,0,4'>
                  <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0'/></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb MinHeight='18' Cursor='Hand'>
                    <Thumb.Template><ControlTemplate TargetType='Thumb'>
                      <Border Name='Grip' Background='#505B69' CornerRadius='4'/>
                      <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Grip' Property='Background' Value='#8290A2'/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate></Thumb.Template>
                  </Thumb></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0'/></Track.IncreaseRepeatButton>
                </Track>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
          </ListBox.Resources>
          <ListBox.ItemContainerStyle>
            <Style TargetType='ListBoxItem'>
              <Setter Property='Width' Value='{Binding ActualWidth, RelativeSource={RelativeSource AncestorType={x:Type ScrollContentPresenter}}}'/>
              <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
                <Border Name='Row' Background='Transparent' CornerRadius='9' BorderThickness='1' Padding='10,8' Margin='0,1'>
                  <ContentPresenter/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='#252B33'/></Trigger>
                  <Trigger Property='IsSelected' Value='True'><Setter TargetName='Row' Property='Background' Value='#213634'/><Setter TargetName='Row' Property='BorderBrush' Value='#38645A'/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
          </ListBox.ItemContainerStyle>
          <ListBox.ItemTemplate>
            <DataTemplate>
              <Grid ToolTip='{Binding FullPath}'>
                <Grid.ColumnDefinitions><ColumnDefinition Width='45'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                <TextBlock Text='{Binding Number}' FontWeight='SemiBold' Foreground='{Binding NumberColor}' VerticalAlignment='Center'/>
                <StackPanel Grid.Column='1'>
                  <TextBlock Text='{Binding Label}' TextTrimming='CharacterEllipsis' FontSize='15' FontWeight='SemiBold' Foreground='#F1F4F7'/>
                  <TextBlock Text='{Binding Detail}' TextTrimming='CharacterEllipsis' FontSize='12' Margin='0,2,0,0' Foreground='#AAB5C5'/>
                </StackPanel>
                <TextBlock Grid.Column='2' Text='{Binding Badge}' Foreground='{Binding KeyColor}' VerticalAlignment='Center' Margin='14,0,4,0' FontSize='13' FontWeight='SemiBold'/>
              </Grid>
            </DataTemplate>
          </ListBox.ItemTemplate>
        </ListBox>
        <StackPanel Name='Empty' VerticalAlignment='Center' HorizontalAlignment='Center' IsHitTestVisible='False'>
          <Path Stroke='#69E5B9' StrokeThickness='3' Data='M1,10 V18 M9,6 V22 M17,1 V27 M25,9 V19 M33,5 V23' StrokeStartLineCap='Round' StrokeEndLineCap='Round' HorizontalAlignment='Center'/>
          <TextBlock Name='EmptyTitle' FontSize='19' FontWeight='SemiBold' Margin='0,15,0,5' TextAlignment='Center'/>
          <TextBlock Name='EmptyHint' Foreground='#A8B3C2' FontSize='13' TextAlignment='Center'/>
        </StackPanel>
      </Grid>
    </Border>
    <DockPanel Grid.Row='3' Margin='0,14,0,0' LastChildFill='False'>
      <Button Name='Remove' DockPanel.Dock='Right' Foreground='#FFBC80'/>
      <Button Name='Down' DockPanel.Dock='Right' Margin='0,0,8,0' Width='40' Padding='0' FontSize='18' Content='↓'/>
      <Button Name='Up' DockPanel.Dock='Right' Margin='0,0,5,0' Width='40' Padding='0' FontSize='18' Content='↑'/>
      <Button Name='Play' Foreground='#69E5B9' Background='#223B35'/>
      <Button Name='Stop' Margin='7,0,0,0'/>
      <Button Name='Bind' Margin='7,0,0,0'/>
    </DockPanel>
    <TextBlock Name='Status' Grid.Row='4' FontSize='13' Margin='2,11,0,0' TextWrapping='Wrap'/>
  </Grid>
</Window>";
    }
}
