using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;

namespace SoundStream
{
    internal sealed class Device
    {
        public string Id;
        string name;
        internal Device AutoInput;
        internal bool? CaptureFallback;
        internal int LabelNumber;
        public string Name {
            get {
                if (AutoInput != null) return Ui.T("Авто · ", "Auto · ") + AutoInput.ShortName;
                string label = name;
                if (label == null && CaptureFallback.HasValue)
                    label = CaptureFallback.Value ? Ui.T("Устройство записи", "Recording device")
                                                  : Ui.T("Устройство воспроизведения", "Playback device");
                return LabelNumber == 0 ? label : label + " · " + LabelNumber;
            }
            set { name = value; }
        }
        public bool Follow;
        internal string Adapter;
        internal bool ShowFullName;
        public string ShortName {
            get {
                string n = (Name ?? "").Trim();
                if (Follow || ShowFullName) return n;
                // Use the localized adapter suffix only when the endpoint really
                // contains it. Preserve custom labels and nested names such as (R).
                if (!String.IsNullOrEmpty(Adapter))
                {
                    if (!n.EndsWith("(" + Adapter + ")", StringComparison.OrdinalIgnoreCase) &&
                        !n.EndsWith("（" + Adapter + "）", StringComparison.OrdinalIgnoreCase)) return n;
                    n = Adapter;
                }
                else
                {
                    int a = n.IndexOf(" (", StringComparison.Ordinal);
                    if (a > 0 && n.EndsWith(")") && n.Length > a + 3) n = n.Substring(a+2,n.Length-a-3);
                }
                string shortName = System.Text.RegularExpressions.Regex.Replace(n, @"^\d+-\s*", "").Trim();
                return shortName.Length > 0 ? shortName : Name;
            }
        }
        public override string ToString() { return Name; }
    }

    internal sealed class Devices
    {
        public string DefaultSpeaker, DefaultMic;
        public List<Device> Speakers = new List<Device>(), Mics = new List<Device>();
        public List<AppChoice> Apps = new List<AppChoice>();
        public Device SystemMic {
            get { return Find(Mics, DefaultMic); }
        }
        public Device AutoMic {
            get {
                var input = SystemMic;
                return input == null ? null : new Device { Id=input.Id, AutoInput=input, Follow=true };
            }
        }

        public static Devices Scan()
        {
            var list = ScanAudio();
            list.Apps = AppChoice.Scan();
            return list;
        }

        // A notification refresh should not rescan applications or touch any
        // audio stream. Create a fresh snapshot so a live session keeps its IDs.
        public static Devices ScanAudio()
        {
            var list = new Devices();
            using (var e = new MMDeviceEnumerator())
            {
                foreach (var dev in e.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active))
                using (dev)
                {
                    try {
                        string id = dev.ID;
                        if (String.IsNullOrEmpty(id) || dev.State != DeviceState.Active) continue;
                        bool capture = dev.DataFlow == DataFlow.Capture;
                        var group = capture ? list.Mics : list.Speakers;
                        if (Find(group, id) != null) continue;
                        string adapter = dev.DeviceFriendlyName;
                        string name = dev.FriendlyName ?? adapter ?? dev.Description;
                        group.Add(new Device { Id = id, Name = name, Adapter = adapter, CaptureFallback = capture });
                    }
                    catch (COMException) { } // Removed while the snapshot was being read.
                    catch (UnauthorizedAccessException) { }
                }
                list.DefaultMic = DefaultId(e, DataFlow.Capture, list.Mics);
                list.DefaultSpeaker = DefaultId(e, DataFlow.Render, list.Speakers);
            }
            list.Speakers = Order(list.Speakers, list.DefaultSpeaker);
            list.Mics = Order(list.Mics, list.DefaultMic);
            return list;
        }

        static Device Find(List<Device> group, string id)
        {
            return String.IsNullOrEmpty(id) ? null :
                group.FirstOrDefault(d => String.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        static string DefaultId(MMDeviceEnumerator e, DataFlow flow, List<Device> group)
        {
            if (group.Count == 0) return null;
            try
            {
                using (var d = e.GetDefaultAudioEndpoint(flow, Role.Multimedia))
                {
                    var match = Find(group, d.ID);
                    return match == null ? null : match.Id;
                }
            }
            catch (COMException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static List<Device> Order(List<Device> group, string systemId)
        {
            // A pair of identical USB headsets must stay distinguishable even
            // when the default changes. Never use the label as the selection ID.
            foreach (var same in group.GroupBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (same.Count() < 2) continue;
                int n = 0;
                foreach (var d in same.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
                    d.LabelNumber = ++n;
            }
            foreach (var same in group.GroupBy(d => d.ShortName, StringComparer.CurrentCultureIgnoreCase))
                if (same.Count() > 1) foreach (var d in same) d.ShowFullName = true;
            return group.OrderByDescending(d => d.Id == systemId)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    internal sealed class Preferences
    {
#if QA
        internal static readonly string Folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"qa-settings-"+Guid.NewGuid().ToString("N"));
#else
        static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SoundStream");
#endif
        static readonly string FileName = Path.Combine(Folder,"settings.txt");
        readonly Dictionary<string,string> values = new Dictionary<string,string>();
        public Preferences()
        {
            try {
                foreach (var line in File.ReadAllLines(FileName, Encoding.UTF8)) {
                    int split = line.IndexOf('=');
                    if (split > 0) values[line.Substring(0,split)] = line.Substring(split + 1);
                }
            } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        public string Get(string name) { string v; return values.TryGetValue(name, out v) ? v : ""; }
        public int Number(string name, int fallback) { int n; return int.TryParse(Get(name),out n) ? n : fallback; }
        public void Put(string name,object value) { values[name] = Convert.ToString(value); }
        public bool Save()
        {
            try {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(FileName, values.Select(p => p.Key + "=" + p.Value), Encoding.UTF8);
                return true;
            } catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
