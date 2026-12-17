using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SoundStream
{
    internal sealed partial class Screen
    {
        readonly Window w;
        readonly Preferences prefs = new Preferences();
        readonly DispatcherTimer timer = new DispatcherTimer();
        readonly ComboBox apps, speakers, mics;
        readonly ToggleButton musicOn, micOn, autoLevel;
        readonly RadioButton all, single;
        readonly Button go, check;
        readonly Slider music, voice, clips, boost;
        readonly PadPlayer player;
        readonly Library library;
        readonly Border[] bars;
        readonly double[] peaks = new double[3];
        Devices dev;
        Engine engine;
        DirectBus bus;
        DirectSetup setup;
        bool configured, registered, pendingDevices, setupShown;
        DeviceWatcher watcher;
        string verifiedId;
        string configError = "", failedEffectId;
        long lastHeartbeat;
        readonly Stopwatch health = Stopwatch.StartNew();
        bool busy, live, refreshing, closeRequested, disposed, openingPad, installing, openedMic;
        bool stopRequested, clipStopRequested;
        int padIndex = -1;
        string playingFile = "";
        string missedKeys = "";
        IntPtr hwnd;
        HwndSource source;

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        T Get<T>(string name) where T : class { return (T)w.FindName(name); }
        TextBlock Text(string name) { return Get<TextBlock>(name); }
        Button Btn(string name) { return Get<Button>(name); }
        static Brush Color(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        public Screen(Window window)
        {
            w = window;
            w.MaxHeight = SystemParameters.WorkArea.Height;
            w.Height = Math.Min(w.Height, w.MaxHeight);
            w.SourceInitialized += (s,e) => {
                try { watcher = new DeviceWatcher(DevicesChanged); } catch { watcher=null; }
                hwnd = new WindowInteropHelper(w).Handle;
                source = HwndSource.FromHwnd(hwnd);
                source.AddHook(HandleKey);
                SyncShortcuts();
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            };
            player = new PadPlayer(error => Dispatch(() => Message(error.Message)));
            apps = Get<ComboBox>("MusicChoice");
            speakers = Get<ComboBox>("SystemChoice");
            mics = Get<ComboBox>("MicChoice");
            musicOn = Get<ToggleButton>("MusicSwitch");
            micOn = Get<ToggleButton>("MicSwitch");
            music = Get<Slider>("MusicVolume");
            voice = Get<Slider>("MicVolume");
            clips = Get<Slider>("PadVolume");
            boost = Get<Slider>("Boost");
            autoLevel=Get<ToggleButton>("AutoLevel");
            autoLevel.IsChecked=prefs.Number("autoLevel",1)==1;
            boost.Value=SendLevel("fileSend","pad",60);
            all = Get<RadioButton>("All");
            single = Get<RadioButton>("Single");
            go = Btn("Go");
            check = Btn("Check");
            bars = new [] { Get<Border>("MusicMeter"), Get<Border>("MicMeter"), Get<Border>("MixMeter") };
            music.Value=SendLevel("musicSend","music",100);
            voice.Value = prefs.Number("voice",100);
            clips.Value = prefs.Number("pad",60);
            musicOn.IsChecked = prefs.Number("includeMusic",1) == 1;
            micOn.IsChecked = prefs.Number("includeVoice",1) == 1;
            if (prefs.Get("source") == "system") all.IsChecked = true;
            LoadShortcuts();
            library = new Library(w, async i => await Play(i), async () => await StopClip(), () => { if (library != null) StylePads(); }
#if QA
                ,Path.Combine(Preferences.Folder,"library.txt")
#else
                ,null
#endif
                ,CommandReserved);
            library.Intercept=InterceptLibrary;
            library.TypingChanged=paused=>{ typing=paused; SyncShortcuts(); };
            Btn("Library").Click += (s,e) => library.Show();
            InitPads();
            InitLanguage();
            Btn("Settings").Click += (s,e)=>ShowSettings();

            foreach (var slider in new [] { music, voice, clips, boost })
                slider.ValueChanged += (s,e) => ApplyGain();
            musicOn.Click += (s,e) => { ApplyGain(); View(); };
            micOn.Click += async (s,e) => {
                ApplyGain();
                if (engine != null && micOn.IsChecked == true && !openedMic && bus == null)
                {
                    bool transmit = live;
                    await StopMix();
                    if (!disposed && !closeRequested) await StartMix(transmit);
                }
                View();
            };
            all.Checked += (s,e) => View();
            single.Checked += (s,e) => View();
            apps.SelectionChanged += (s,e) => { if (!refreshing) View(); };
            speakers.SelectionChanged += (s,e) => { if (!refreshing) View(); };
            mics.SelectionChanged += (s,e) => { if (!refreshing) { SetTarget(); View(); Save(); } };
            mics.DropDownClosed += (s,e)=>{ if(pendingDevices) DevicesChanged(); };
            speakers.DropDownClosed += (s,e)=>{ if(pendingDevices) DevicesChanged(); };
            InitCompatibility();
            InitUpdates();
            Btn("Reload").Click += async (s,e) => await RefreshSources();
            Btn("SetupDirect").Click += (s,e) => SetupDialog(true);
            Btn("Discord").Click += (s,e) => DiscordInfo();
            autoLevel.Click += (s,e) => {ApplyGain(); View(); Save();};
            Btn("Sound").Click += (s,e) => Listening();
            Btn("PadStop").Click += async (s,e) => await StopClip();
            check.Click += async (s,e) => { if (engine != null) await StopMix(); else await StartMix(false); };
            go.Click += async (s,e) => {
                if (engine != null) { await StopMix(); return; }
                if (NeedsSetup) {
                    var requested=mics.SelectedItem as Device;
                    if (RefreshInput() && NeedsSetup && requested!=null && ((Device)mics.SelectedItem).Id==requested.Id)
                        await ConnectSelected();
                    return;
                }
                await StartMix(true);
            };
            timer.Interval = TimeSpan.FromMilliseconds(40);
            timer.Tick += (s,e) => UpdateMeters();
            w.Closing += Closing;
            w.Closed += (s,e) => {
                disposed = true;
                timer.Stop();
                if (watcher!=null) watcher.Dispose();
                Unbind();
                if (source != null && !source.IsDisposed) source.RemoveHook(HandleKey);
                try { Release(engine,bus); }
                catch (Exception ex) { ThemeDialog.Show(ex.Message, "SoundStream"); }
                library.Dispose();
                player.Dispose();
                Save();
            };
            Reload();
            ApplyGain();
        }

        bool NeedsSetup { get { return !configured || (setup!=null && setup.Id==failedEffectId); } }

        void SetTarget()
        {
            setup = DirectSetup.From(mics.SelectedItem as Device);
            configured = registered = false;
            configError = "";
            try { registered = setup != null && setup.Registered(); configured = registered && setup.Configured(); }
            catch (Exception ex) { configError = Ui.T("Не удалось проверить эффект. ","Could not check the effect. ") + ex.Message; }
            if (!configured && setup != null && setup.Id == verifiedId) verifiedId = null;
            if (!configured && setup != null && setup.Id == failedEffectId) failedEffectId = null;
        }

        InvalidOperationException MissingEffect()
        {
            if (setup != null) failedEffectId = setup.Id;
            return new InvalidOperationException(Ui.T(
                "Связь с эффектом потеряна. Передача остановлена.\n\nПроверь улучшения звука для этого микрофона в Windows и нажми «Восстановить». Звук ненадолго прервётся. Если эффект несовместим с драйвером, его можно отключить в главном окне.",
                "Connection to the effect was lost. Streaming stopped.\n\nCheck Windows audio enhancements for this microphone and click Repair. Audio will pause briefly. If the driver is incompatible, disconnect the effect in the main window."));
        }

        // Resolve the default mic at each start. A manual selection never silently
        // changes to another microphone when its device disappears.
        void ShowInputs(string manualId)
        {
            var sources = dev.Mics.ToList();
            var auto = dev.AutoMic;
            if (auto != null) sources.Insert(0, auto);
            mics.ItemsSource = sources;
            mics.SelectedItem = String.IsNullOrEmpty(manualId) ? auto :
                sources.FirstOrDefault(x => !x.Follow && String.Equals(x.Id, manualId, StringComparison.OrdinalIgnoreCase));
        }

        void DevicesChanged()
        {
            if (disposed || closeRequested || dev==null) return;
            pendingDevices=true;
            if (busy || refreshing || installing || openingPad || setupShown || mics.IsDropDownOpen || speakers.IsDropDownOpen) return;
            try {
                var latest = Devices.ScanAudio();
                var mic = mics.SelectedItem as Device;
                var speaker = speakers.SelectedItem as Device;
                if (engine!=null) {
                    if (openedMic && mic!=null && !latest.Mics.Any(x=>x.Id==mic.Id))
                        Fault(new InvalidOperationException(Ui.T("Микрофон отключён. Передача остановлена. Выбери доступный микрофон.","Microphone disconnected. Streaming stopped. Select an available microphone.")));
                    else if (all.IsChecked==true && speaker!=null && !latest.Speakers.Any(x=>x.Id==speaker.Id))
                        Fault(new InvalidOperationException(Ui.T("Устройство воспроизведения отключено. Выбери другой источник.","Playback device disconnected. Choose another source.")));
                    return;
                }
                refreshing=true;
                dev.Mics=latest.Mics;
                dev.Speakers=latest.Speakers;
                dev.DefaultSpeaker=latest.DefaultSpeaker;
                dev.DefaultMic=latest.DefaultMic;
                string old=speaker==null?prefs.Get("speaker"):speaker.Id;
                speakers.ItemsSource=dev.Speakers;
                speakers.SelectedItem=dev.Speakers.FirstOrDefault(x=>x.Id==old) ?? dev.Speakers.FirstOrDefault();
                ShowInputs(mic==null?prefs.Get("mic"):mic.Follow?"":mic.Id);
                pendingDevices=false;
                SetTarget();
                View();
            } catch(COMException) { } finally {refreshing=false;}
        }

        bool RefreshInput()
        {
            var selected = mics.SelectedItem as Device;
            if (selected == null) { Message(Ui.T("Выбери микрофон в блоке «Голос».","Select a microphone under Voice.")); return false; }
            try
            {
                refreshing = true;
                var devices = Devices.ScanAudio();
                dev.DefaultMic = devices.DefaultMic;
                dev.Mics = devices.Mics;
                ShowInputs(selected.Follow ? "" : selected.Id);
            }
            catch (Exception ex)
            {
                Message(Ui.T("Не удалось обновить список микрофонов. ","Could not refresh microphones. ") + ex.Message);
                return false;
            }
            finally { refreshing = false; SetTarget(); View(); }
            if (mics.SelectedItem == null)
            {
                Message(Ui.T("Этот микрофон сейчас недоступен. Выбери другой в блоке «Голос».","This microphone is unavailable. Choose another under Voice."));
                return false;
            }
            return true;
        }

        static void Release(Engine old, DirectBus shared)
        {
            try { if (old != null) old.Dispose(); }
            finally { if (shared != null) shared.Dispose(); }
        }

        void Closing(object sender, CancelEventArgs e)
        {
            if (installing) { e.Cancel=true; return; }
            if (busy || openingPad)
            {
                closeRequested = true;
                e.Cancel = true;
                if (engine != null) { engine.MicGain = 0; engine.MusicGain = 0; engine.ReadPad = null; }
            }
        }

        void Ready()
        {
            if (disposed) return;
            if (pendingDevices && !busy && engine==null) DevicesChanged();
            View();
            if (closeRequested && !busy && !openingPad) w.Close();
        }
        void Dispatch(Action a)
        {
            if (!w.Dispatcher.HasShutdownStarted)
                w.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) a(); }));
        }
        void Message(string text)
        {
            if (!disposed && !closeRequested)
                ThemeDialog.Show(settings ?? w, text, "SoundStream", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        void Open(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { Message(ex.Message); }
        }
        // Never stack the old shared boost on top of automatic levelling.
        // Keep intentional attenuation and mute. 35 was the old app preset.
        internal static int InitialSend(int value,bool app)
        {
            if(app && value==35) return 100;
            return Math.Max(0,Math.Min(100,value));
        }
        int SendLevel(string key,string previous,int fallback)
        {
            if(prefs.Get(key)!="") return prefs.Number(key,fallback);
            if(prefs.Get(previous)=="") return fallback;
            return InitialSend(prefs.Number(previous,fallback),previous=="music" && prefs.Get("source")!="system");
        }

        void Save()
        {
            prefs.Put("musicSend",(int)music.Value);
            prefs.Put("autoLevel",autoLevel.IsChecked==true?1:0);
            prefs.Put("voice",(int)voice.Value);
            prefs.Put("pad",(int)clips.Value);
            prefs.Put("includeMusic", musicOn.IsChecked == true ? 1 : 0);
            prefs.Put("includeVoice", micOn.IsChecked == true ? 1 : 0);
            prefs.Put("source", all.IsChecked == true ? "system" : "app");
            if (apps.SelectedItem != null) prefs.Put("app", ((AppChoice)apps.SelectedItem).Exe);
            if (speakers.SelectedItem != null) prefs.Put("speaker", ((Device)speakers.SelectedItem).Id);
            if (mics.SelectedItem != null) {
                var input = (Device)mics.SelectedItem;
                prefs.Put("mic", input.Follow ? "" : input.Id);
            }
            prefs.Put("fileSend",(int)boost.Value);
            prefs.Save();
        }

        internal void Reload()
        {
            if (engine != null || busy) return;
            try
            {
                refreshing = true;
                var prev = apps.SelectedItem as AppChoice;
                string exe = prev == null ? prefs.Get("app") : prev.Exe;
                string speaker = speakers.SelectedItem == null ? prefs.Get("speaker") : ((Device)speakers.SelectedItem).Id;
                var oldMic = mics.SelectedItem as Device;
                string mic = oldMic == null ? prefs.Get("mic") : oldMic.Follow ? "" : oldMic.Id;
                dev = Devices.Scan();
                dev.Apps.Add(AppChoice.PadOnly());
                apps.ItemsSource = dev.Apps;
                apps.SelectedItem = dev.Apps.FirstOrDefault(x => prev != null && x.Pid == prev.Pid && x.Exe == prev.Exe)
                    ?? dev.Apps.FirstOrDefault(x => String.Equals(x.Exe,exe,StringComparison.OrdinalIgnoreCase))
                    ?? (String.IsNullOrEmpty(exe) ? dev.Apps.FirstOrDefault() : null);
                speakers.ItemsSource = dev.Speakers;
                speakers.SelectedItem = dev.Speakers.FirstOrDefault(x => x.Id == speaker) ?? dev.Speakers.FirstOrDefault();
                ShowInputs(mic);
            }
            catch (Exception error)
            {
                if (dev == null) dev = new Devices();
                Dispatch(() => Message(Ui.T("Не удалось обновить устройства. ","Could not refresh devices. ") + error.Message));
            }
            finally { refreshing = false; SetTarget(); View(); ApplyGain(); }
        }

        bool AutoAvailable {
            get {
                var app=apps.SelectedItem as AppChoice;
                return all.IsChecked!=true && app!=null && app.Pid>0;
            }
        }

        void ShowAutoLevel()
        {
            bool enabled=AutoAvailable;
            autoLevel.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
            bool on=autoLevel.IsChecked==true;
            float factor=(engine!=null && musicOn.IsChecked==true && on)?engine.LevelGain:1;
            int db=(int)Math.Round(20*Math.Log10(Math.Max(1f,factor)));
            string label=!on?Ui.T("Авто выкл","Auto off"):db>0?Ui.T("Авто +","Auto +")+db+Ui.T(" дБ"," dB"):Ui.T("Авто","Auto");
            if(!Equals(autoLevel.Content,label)) autoLevel.Content=label;
        }

        void ApplyGain()
        {
            var mix = engine;
            if (mix != null && !stopRequested)
            {
                mix.FileGain = (float)boost.Value / 100;
                mix.AutoMusic = autoLevel.IsChecked==true && AutoAvailable;
                mix.MusicGain = musicOn.IsChecked == true ? (float)music.Value / 100 : 0;
                mix.MicGain = micOn.IsChecked == true ? (float)voice.Value / 100 : 0;
            }
            if (bus != null) bus.Voice = micOn.IsChecked == true ? (float)voice.Value / 100 : 0f;
            player.Gain = (float)clips.Value / 100;
            ShowAutoLevel();
            Text("MusicValue").Text = music.Value.ToString("0") + " %";
            Text("MicValue").Text = voice.Value.ToString("0") + " %";
            Text("BoostValue").Text = boost.Value.ToString("0") + " %";
            Text("PadValue").Text = clips.Value.ToString("0") + " %";
            music.Opacity = musicOn.IsChecked == true ? 1 : .45;
            voice.Opacity = micOn.IsChecked == true ? 1 : .45;
        }

        void View()
        {
            if (dev == null || disposed) return;
            bool system = all.IsChecked == true;
            bool active = engine != null;
            SyncShortcuts();
            ShowAutoLevel();
            bool combined=system && speakers.SelectedItem!=null && Listener()!=null &&
                Listener().Id==((Device)speakers.SelectedItem).Id;
            boost.IsEnabled=!combined;
            Text("BoostValue").Opacity=combined?.5:1;
            boost.ToolTip=combined?Ui.T("В режиме «Весь звук» на этом выходе файлы входят в общий звук. Для отдельной громкости выбери приложение.","All audio already includes files played on this output. Select App to adjust file volume separately."):Ui.T("Громкость файлов в микрофоне","File volume in the microphone");
            bool free = !busy && !active && !installing;
            apps.Visibility = system ? Visibility.Collapsed : Visibility.Visible;
            speakers.Visibility = system ? Visibility.Visible : Visibility.Collapsed;
            Text("MusicHeading").Text = system ? Ui.T("Звук устройства","Device audio") : Ui.T("Звук приложения","App audio");
            var speaker = Listener();
            Btn("Discord").IsEnabled=!busy && !installing;
            Btn("Sound").IsEnabled = !busy && !installing && !openingPad;
            Text("Monitor").Text = speaker == null ? Ui.T("Выбрать наушники","Select headphones") : speaker.Name;
            Text("Monitor").Foreground = Color(speaker == null ? "#FFBE86" : "#B9C1CD");
            Hint(system,active);

            string status = installing ? Ui.T("Настройка","Setup") : busy ? (live ? Ui.T("Подключение…","Connecting…") : Ui.T("Подожди…","Working…")) :
                !active ? Ui.T("Остановлено","Stopped") : live ? Ui.T("В эфире","Live") : Ui.T("Проверка","Testing");
            Text("State").Text = status;
            string fg = !active || busy ? "#C1CAD5" : live ? "#69E5B9" : "#C3B1FF";
            Text("State").Foreground = Get<System.Windows.Shapes.Ellipse>("StateDot").Fill = Color(fg);
            Get<Border>("StateBg").Background = Color(!active || busy ? "#262C34" : live ? "#193932" : "#322B46");
            var input = mics.SelectedItem as Device;
            bool preview = active && !live;
            bool connected = live && active && !busy;
            bool failed = !live && configured && setup != null && failedEffectId == setup.Id;
            string micName = input == null ? Ui.T("Выбери микрофон","Select a microphone") : (input.AutoInput ?? input).ShortName;
            Btn("SetupDirect").Visibility = registered && !active ? Visibility.Visible : Visibility.Collapsed;
            Btn("SetupDirect").IsEnabled = free && !openingPad;
            Text("EffectStatus").Text = installing ? Ui.T("Настройка…","Setting up…") : live && busy ? Ui.T("Проверка связи…","Checking…") :
                connected ? Ui.T("Активен","Active") : failed ? Ui.T("Нет связи","No response") : configured ? (verifiedId==setup.Id ? Ui.T("Проверен","Verified") : Ui.T("Подключён","Connected")) : registered ? Ui.T("Сброшен","Reset") : configError != "" ? Ui.T("Недоступен","Unavailable") : Ui.T("Не подключён","Not connected");
            Text("EffectStatus").Foreground = Color(connected ? "#69E5B9" :
                failed || registered && !configured || configError != "" ? "#FFC087" : "#B5BDCA");
            Text("OutputTitle").Text = preview ? Ui.T("Проверка микса","Mix preview") : micName;
            Text("OutputTitle").ToolTip = input == null ? null : input.Name;
            Text("OutputInfo").Text = preview ? Ui.T("Следи за уровнями музыки и голоса.","Check the music and voice levels.") :
                input == null ? Ui.T("Выбери вход в блоке «Голос».","Choose an input under Voice.") :
                configError != "" ? Ui.T("Не удалось проверить эффект. Обнови список устройств.","Could not check the effect. Refresh the devices.") :
                setup == null ? Ui.T("Для этого входа эффект недоступен.","The effect is unavailable on this input.") :
                connected ? Ui.T("В игре или приложении выбери этот микрофон.","Use this microphone in your game or app.") :
                live && busy ? Ui.T("Жду ответа от эффекта микрофона.","Waiting for the microphone effect.") :
                failed ? Ui.T("Эффект не отвечает. Открой «?» в настройках.","Effect not responding. Open Help in Settings.") :
                configured ? Ui.T("В игре или приложении выбери этот микрофон.","Use this microphone in your game or app.") :
                registered ? Ui.T("Восстановить связь и проверить микрофон.","Repair the connection and check the microphone.") :
                Ui.T("Windows запросит права для настройки входа.","Windows will ask for permission to set up this input.");
            check.Visibility = active && live ? Visibility.Collapsed : Visibility.Visible;
            check.Content = preview ? Ui.T("Завершить проверку","End test") : Ui.T("Проверить","Check levels");
            go.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
            go.Content = installing ? Ui.T("Настройка…","Setting up…") : live && busy ? Ui.T("Подключение…","Connecting…") : active ? Ui.T("Остановить передачу","Stop streaming") :
                         !NeedsSetup ? Ui.T("Начать передачу","Start streaming") : registered ? Ui.T("Восстановить","Repair") : Ui.T("Подключить эффект","Connect effect");
            go.Background = Color(active && live ? "#FFA3A4" : "#69E5B9");
            go.Foreground = Color(active && live ? "#3D141A" : "#102923");
            go.ToolTip = active ? WithKey(Ui.T("Остановить передачу","Stop streaming"),ShortcutText(Command.Stop)!="" ? Command.Stop : Command.Stream) : !NeedsSetup ?
                WithKey(Ui.T("Добавить музыку и файлы в выбранный микрофон","Send music and files to the selected microphone"),Command.Stream) :
                Ui.T("Запросить права администратора и проверить микрофон без записи и передачи музыки.","Request administrator access and check the microphone without recording or streaming music.");
            check.IsEnabled = !busy && !installing;
            go.IsEnabled = !busy && !installing && (active || (setup != null && configError == ""));
            apps.IsEnabled = speakers.IsEnabled = mics.IsEnabled = Btn("Reload").IsEnabled = Get<Border>("Tabs").IsEnabled = free;
            musicOn.IsEnabled = !busy;
            micOn.IsEnabled = !busy && (mics.SelectedItem != null || micOn.IsChecked == true);
            Get<UniformGrid>("Pads").IsEnabled = !busy && !openingPad && !installing;
            Btn("PadStop").IsEnabled = !openingPad && player.Playing;
            if (openingPad && !active) check.IsEnabled = go.IsEnabled = false;
            Btn("Settings").IsEnabled=!busy && !installing && !openingPad;
            ShowCompatibility();
            UpdateStatus();
            if (engine != null || player.Playing) timer.Start();
            else timer.Stop();
        }

        void UpdateMeters()
        {
            if (padIndex >= 0 && !openingPad && !player.Playing)
            {
                padIndex = -1;
                StylePads();
                View();
            }
            var m = engine;
            ShowAutoLevel();
            var direct = bus;
            if (direct != null && !busy) {
                if (direct.Connected) lastHeartbeat = health.ElapsedMilliseconds;
                else if (health.ElapsedMilliseconds - lastHeartbeat > 1800) {
                    Fault(MissingEffect());
                    return;
                }
            }
            for (int i = 0; i < 3; ++i)
            {
                double amp = m == null ? 0 : (i == 0 ? m.MusicPeak : (i == 1 ? m.MicPeak : m.MixPeak));
                if (i > 0 && direct != null && direct.Connected)
                    amp = i == 1 ? direct.VoicePeak * direct.Voice : direct.OutputPeak;
                double db = amp <= .001 ? -60 : Math.Min(0,20*Math.Log10(amp));
                peaks[i] = m == null ? 0 : Math.Max(peaks[i] - .043, 1 + db/60);
                var b = bars[i];
                b.Width = Math.Round(((Grid)b.Parent).ActualWidth * peaks[i]);
                if (i == 2) {
                    ShowDb();
                    b.Background = peaks[i] > .955 ? Brushes.SandyBrown : (Brush)w.FindResource("Mint");
                }
            }
        }

        public async void Fault(Exception ex)
        {
            if (disposed) return;
            if (engine != null && !busy) await StopMix();
            Message(ex.Message);
        }

        async Task StartMix(bool transmit)
        {
            if (busy || engine != null || disposed || installing || openingPad || committingUpdate || updateWindow!=null) return;
            if (BlockedSource) {
                Message(support.Status+(support.State==CaptureState.Checking ? "" : "\n\n"+support.Advice));
                return;
            }
            if ((transmit || micOn.IsChecked == true) && !RefreshInput()) return;
            if (transmit && (NeedsSetup || setup == null)) { Message(Ui.T("Проверь выбранный микрофон и нажми кнопку подключения эффекта.","Check the microphone and connect the effect first.")); return; }
            var app = apps.SelectedItem as AppChoice;
            var speaker = speakers.SelectedItem as Device;
            var mic = transmit || micOn.IsChecked == true ? mics.SelectedItem as Device : null;
            bool system = all.IsChecked == true;
            if (!system && app == null) { Message(Ui.T("Выбери браузер, плеер или «Только саундпад».","Select a browser, player or Soundboard only.")); return; }
            if (system && speaker == null) { Message(Ui.T("Выбери устройство, на котором играет звук.","Select the device playing the audio.")); return; }
            if (!system && app.Pid > 0) {
                bool found = false;
                try {
                    using (var p = Process.GetProcessById(app.Pid))
                        found = !p.HasExited && String.Equals(p.ProcessName, app.Exe, StringComparison.OrdinalIgnoreCase);
                } catch { }
                if (!found) { Reload(); Message(Ui.T("Приложение было закрыто. Проверь источник и запусти ещё раз.","The app closed. Check the source and try again.")); return; }
            }

            stopRequested=false;
            busy = true;
            live = transmit;
            openedMic = mic != null;
            Save();
            Engine fresh = null;
            Exception pending = null;
            fresh = new Engine(error => Dispatch(() => {
                if (engine != fresh) return;
                if (busy) pending = error;
                else Fault(error);
            }));
            engine = fresh;
            View();
            fresh.ReadPad = player.Read;
            try {
                if (transmit) {
                    bus = new DirectBus(setup.AudioPath);
                    fresh.DirectOutput = bus.Send;
                }
                ApplyGain();
                await Task.Run(() => {
                    player.Stop();
                    fresh.Start(system ? 0 : app.Pid, system ? speaker.Id : null,
                                mic == null ? null : mic.Id);
                });
                if (transmit) {
                    for (int i=0; i<50 && !bus.Connected && !stopRequested && !closeRequested && pending==null; ++i)
                        await Task.Delay(60);
                    if (pending==null && !bus.Connected && !closeRequested && !stopRequested)
                        throw MissingEffect();
                    if (pending == null && !closeRequested && !stopRequested) { failedEffectId = null; verifiedId=setup.Id; }
                    lastHeartbeat = health.ElapsedMilliseconds;
                }
                if (pending != null) throw pending;
            } catch (Exception ex) {
                engine = null;
                live = false;
                string error = ex.Message;
                try { Release(fresh,bus); } catch(Exception failure) { error += "\n"+failure.Message; }
                bus = null;
                Message(error);
            }
            finally {
                padIndex = -1;
                StylePads();
                busy = false;
                if(!stopRequested || engine==null) Ready();
            }
            if(stopRequested && engine!=null) await StopMix();
        }

        async Task StopMix()
        {
            if (engine == null || disposed) return;
            if(busy) {
                // Silence the pending mixer until its startup task can be joined.
                stopRequested=true;
                engine.MusicGain=engine.MicGain=0;
                engine.ReadPad=null;
                return;
            }
            stopRequested=false;
            if(openingPad) clipStopRequested=true;
            var old = engine;
            var shared = bus;
            busy = true;
            old.MusicGain = old.MicGain = 0;
            old.ReadPad = null;
            engine = null;
            bus = null;
            live = false;
            View();
            try { await Task.Run(() => { try { Release(old,shared); } finally { player.Stop(); } }); }
            catch(Exception ex) { Message(ex.Message); }
            finally {
                busy = false;
                padIndex = -1;
                StylePads();
                UpdateMeters();
                Ready();
            }
        }

        void InitPads()
        {
            for (int i=0; i<4; ++i)
            {
                int n = i;
                var b = Btn("Pad"+(n+1));
                b.Click += async (s,e) => {
                    if (String.IsNullOrEmpty(library.PathAt(n))) Pick(n);
                    else await Play(n);
                };
                b.DragOver += (s,e) => {
                    e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                    e.Handled = true;
                };
                b.Drop += (s,e) => {
                    var items = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (items == null) return;
                    for (int j=0; j<items.Length && n+j<4; j++) SetClip(n+j, items[j]);
                };
                var menu = Theme.Popup();
                var pick = Theme.ActionItem("M2,7 Q2,5 4,5 H9 L12,8 H20 Q22,8 22,10 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,11 H22");
                var bind = Theme.ActionItem("M2,7 Q2,5 4,5 H20 Q22,5 22,7 V17 Q22,19 20,19 H4 Q2,19 2,17 Z M6,9 H6.3 M10,9 H10.3 M14,9 H14.3 M18,9 H18.3 M6,12 H6.3 M10,12 H10.3 M14,12 H14.3 M18,12 H18.3 M8,15 H16");
                bind.Click += (s,e) => { if (n < library.Count) library.Bind(n); else Pick(n); };
                var clear = Theme.ActionItem("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M8,12 H16");
                clear.Tag="Remove";
                menu.Opened+=(s,e)=>clear.IsEnabled=!String.IsNullOrEmpty(library.PathAt(n));
                pick.Click += (s,e) => Pick(n);
                clear.Click += (s,e) => SetClip(n,"");
                menu.Items.Add(pick);
                menu.Items.Add(bind);
                menu.Items.Add(clear);
                b.ContextMenu = menu;
            }
            StylePads();
        }

        void SetClip(int index,string file)
        {
            if (file != "" && (!File.Exists(file) || !new [] {".wav",".mp3",".m4a"}.Contains(Path.GetExtension(file).ToLowerInvariant())))
            { Message(Ui.T("Выбери MP3, WAV или M4A.","Select an MP3, WAV or M4A file.")); return; }
            library.Set(index,file);
            StylePads();
            Save();
        }

        void Pick(int index)
        {
            var choose = new OpenFileDialog {
                Title=Ui.T("Выбери звук","Choose sound"), CheckFileExists=true,
                Filter=Ui.T("Звук (*.wav, *.mp3, *.m4a)|*.wav;*.mp3;*.m4a","Audio (*.wav, *.mp3, *.m4a)|*.wav;*.mp3;*.m4a")
            };
            library.WithFilePicker(()=>{ if (choose.ShowDialog(w) == true) SetClip(index,choose.FileName); });
        }

        void StylePads()
        {
            for (int i=0; i<4; ++i) {
                string clip = library.PathAt(i);
                bool empty = String.IsNullOrEmpty(clip);
                bool playing = !empty && padIndex >= 0 && String.Equals(playingFile,clip,StringComparison.OrdinalIgnoreCase);
                string key = library.KeysAt(i);
                Text("Key"+(i+1)).Text = String.IsNullOrEmpty(key) || key.Length>8 ? (i+1).ToString() : key;
                string title = empty ? Ui.T("Добавить","Add") : Path.GetFileNameWithoutExtension(clip);
                var b = Btn("Pad"+(i+1));
                Text("Label"+(i+1)).Text = empty ? Ui.T("＋ Звук","＋ Sound") : title;
                Text("Key"+(i+1)).Foreground = Color(playing ? "#FFBF84" : "#A1ADBF");
                b.Foreground = Color(empty ? "#BCC5D0" : "#F2F4F7");
                b.Background = Color(playing ? "#493426" : "#242931");
                b.BorderBrush = Color(playing ? "#F3A164" : "#373E49");
                b.ToolTip = empty ? Ui.T("Выбери или перетащи MP3, WAV или M4A.","Choose or drop an MP3, WAV or M4A file.") :
                    title + "   " + library.KeysAt(i) + Ui.T("\nПравый клик — назначить клавишу или заменить звук.","\nRight-click to set a shortcut or replace the sound.");
            }
        }

        async Task Play(int index)
        {
            if (openingPad || busy || installing || disposed || committingUpdate || updateWindow!=null || String.IsNullOrEmpty(library.PathAt(index))) return;
            if (String.Equals(playingFile, library.PathAt(index), StringComparison.OrdinalIgnoreCase) && player.Playing) { await StopClip(); return; }
            var listener = Listener();
            if (listener == null)
            { Message(Ui.T("Выбери доступный выход. Нажми на значок наушников вверху.","Select an available output using the headphones icon at the top.")); return; }
            string target = listener.Id;
            // Do not mix the pad twice if the captured render endpoint already includes it.
            bool playbackCapture = engine != null && all.IsChecked == true && ((Device)speakers.SelectedItem).Id == target;
            int rate = engine == null || playbackCapture ? 0 : engine.SampleRate;
            clipStopRequested=false;
            openingPad = true;
            padIndex = index;
            playingFile = library.PathAt(index);
            StylePads();
            View();
            string path = library.PathAt(index);
            try { await Task.Run(() => player.Play(path,target,rate)); }
            catch (Exception ex) { Message(ex.Message); }
            finally {
                openingPad = false;
                if (!player.Playing) padIndex = -1;
                StylePads();
                Ready();
            }
            if(clipStopRequested && player.Playing) await StopClip();
        }

        async Task StopClip()
        {
            if (disposed) return;
            if(openingPad) {clipStopRequested=true;return;}
            if(busy) return;
            clipStopRequested=false;
            openingPad = true;
            View();
            try { await Task.Run(() => player.Stop()); }
            finally { openingPad = false; padIndex = -1; StylePads(); Ready(); }
        }

    }
}
