using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace SoundStream
{
    internal sealed class AppChoice
    {
        public int Pid;
        public string Exe;
        string name, englishName;
        bool showPid;
        public string Name {
            get {
                string label = englishName == null ? name : Ui.T(name, englishName);
                return showPid ? label + "  ·  PID " + Pid : label;
            }
            set { name = value; englishName = null; }
        }
        public override string ToString() { return Name; }
        public static AppChoice PadOnly()
        {
            return new AppChoice { Exe = "@pads", Pid = -1, name = "Только саундпад", englishName = "Soundboard only" };
        }

        static readonly Dictionary<string, string> Browsers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"chrome", "Google Chrome"}, {"msedge", "Microsoft Edge"}, {"firefox", "Mozilla Firefox"},
            {"brave", "Brave"}, {"opera", "Opera"}, {"vivaldi", "Vivaldi"}, {"yandex", "Яндекс Браузер"},
            {"chromium", "Chromium"}, {"librewolf", "LibreWolf"}, {"zen", "Zen Browser"}, {"floorp", "Floorp"}
        };
        static readonly HashSet<string> Ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "svchost", "audiodg", "sihost", "explorer", "dwm", "TextInputHost",
            "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "ApplicationFrameHost",
            "SystemSettings", "GameBar", "GameBarFTServer", "NVIDIA Overlay", "nvcontainer", "LockApp", "Taskmgr"
        };

        // Only built-in labels have a translation. Read process metadata once,
        // keeping the publisher's actual product name across language changes.
        static string Label(string exe, int pid, out string english)
        {
            english = null;
            string label;
            if (Browsers.TryGetValue(exe, out label)) {
                if (exe.Equals("yandex", StringComparison.OrdinalIgnoreCase)) english = "Yandex Browser";
                return label;
            }
            switch (exe.ToLowerInvariant())
            {
                case "browser":
                    // Several vendors ship browser.exe. Don't guess its identity.
                    try
                    {
                        using (Process p = Process.GetProcessById(pid))
                        {
                            string product = p.MainModule.FileVersionInfo.ProductName;
                            if (!String.IsNullOrWhiteSpace(product)) return product;
                        }
                    }
                    catch (Exception) { }
                    english = "Browser (browser.exe)";
                    return "Браузер (browser.exe)";
                case "yandex music": case "yandexmusic": case "yandex.music":
                    english = "Yandex Music";
                    return "Яндекс Музыка";
                case "vlc": return "VLC media player";
                case "steamwebhelper": return "Steam";
                case "msedgewebview2": return "WebView2";
                case "spotify": return "Spotify";
                case "discord": return "Discord";
                default: return exe;
            }
        }

        // Audio in Chromium, Firefox and Electron is often rendered by an invisible child.
        // Follow same-executable links only. In particular, never walk into a launcher.
        static int Root(int pid, Dictionary<int, Entry> tree)
        {
            Entry node, parent;
            for (int i = 0; i < 32 && tree.TryGetValue(pid, out node)
                 && tree.TryGetValue(node.Parent, out parent)
                 && String.Equals(node.File, parent.File, StringComparison.OrdinalIgnoreCase); ++i)
                pid = node.Parent;
            return pid;
        }

        public static List<AppChoice> Scan()
        {
            Dictionary<int, Entry> tree = Snapshot();
            HashSet<int> visible = new HashSet<int>();
            EnumWindows(delegate(IntPtr window, IntPtr param)
            {
                if (IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero)
                {
                    int pid;
                    GetWindowThreadProcessId(window, out pid);
                    visible.Add(Root(pid, tree));
                }
                return true;
            }, IntPtr.Zero);
            HashSet<int> active = Playing(tree);
            List<AppChoice> choices = new List<AppChoice>();
            int self = GetCurrentProcessId();
            foreach (int pid in visible.Union(active))
            {
                Entry node;
                if (pid <= 0 || pid == self || !tree.TryGetValue(pid, out node)) continue;
                string exe = node.File;
                if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = exe.Substring(0, exe.Length - 4);
                if (Ignore.Contains(exe)) continue;
                var choice = new AppChoice { Pid = pid, Exe = exe };
                choice.name = Label(exe, pid, out choice.englishName);
                choices.Add(choice);
            }
            foreach (var group in choices.GroupBy(c => c.Name).Where(g => g.Count() > 1))
                foreach (AppChoice app in group) app.showPid = true;
            return choices.OrderByDescending(c => Browsers.ContainsKey(c.Exe) || c.Exe.Equals("browser", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => active.Contains(c.Pid)).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // A session or device may disappear at any point during enumeration.
        static HashSet<int> Playing(Dictionary<int, Entry> tree)
        {
            HashSet<int> ids = new HashSet<int>();
            try
            {
                using (var devices = new MMDeviceEnumerator())
                foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    try
                    {
                        using (device)
                        {
                            var sessions = device.AudioSessionManager.Sessions;
                            int count = sessions.Count;
                            for (int i = 0; i < count; ++i)
                            {
                                try
                                {
                                    using (var session = sessions[i])
                                        if (session.State == AudioSessionState.AudioSessionStateActive && !session.IsSystemSoundsSession)
                                            ids.Add(Root((int)session.GetProcessID, tree));
                                }
                                catch (COMException) { }
                            }
                        }
                    }
                    catch (COMException) { }
                }
            }
            catch (Exception) { } // Window-based selection works even if the audio service is down.
            return ids;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Entry
        {
            public int Size, Usage, Pid;
            public UIntPtr Heap;
            public int Module, Threads, Parent, Priority, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }

        static Dictionary<int, Entry> Snapshot()
        {
            var tree = new Dictionary<int, Entry>();
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == new IntPtr(-1)) return tree;
            try
            {
                Entry entry = new Entry { Size = Marshal.SizeOf(typeof(Entry)) };
                if (Process32FirstW(snapshot, ref entry))
                    do { tree[entry.Pid] = entry; } while (Process32NextW(snapshot, ref entry));
                return tree;
            }
            finally { CloseHandle(snapshot); }
        }

        delegate bool WindowCallback(IntPtr hwnd, IntPtr arg);
        [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, IntPtr arg);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("kernel32.dll")] static extern int GetCurrentProcessId();
        [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(int flags, int pid);
        [DllImport("kernel32.dll")] static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll")] static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    }
}
