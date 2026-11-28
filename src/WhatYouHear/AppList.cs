using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace WhatYouHear
{
    public class AppEntry : INotifyPropertyChanged
    {
        public string Key { get; set; }          // exe name, lowercase
        public string Name { get; set; }
        public string ExePath { get; set; }
        public int Pid { get; set; }
        public ImageSource Icon { get; set; }
        internal bool HasWindow;

        bool _playing;
        public bool IsPlaying
        {
            get => _playing;
            set { if (_playing != value) { _playing = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText))); } }
        }
        public string StatusText => IsPlaying ? "playing sound" : "";
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public class DeviceEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }
        public string StatusText => IsDefault ? "Windows default" : "";
    }

    public static class AppScanner
    {
        static readonly Dictionary<string, (string name, ImageSource icon)> _cache = new();
        static readonly HashSet<string> _skip = new(StringComparer.OrdinalIgnoreCase)
        {
            "WhatYouHear", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost",
            "StartMenuExperienceHost", "SearchHost", "LockApp", "audiodg", "svchost", "csrss", "dwm"
        };

        /// <summary>Updates the collection in place so the selection is kept.</summary>
        public static void Refresh(ObservableCollection<AppEntry> list)
        {
            var playingPids = GetPlayingPids();
            var found = new Dictionary<string, AppEntry>();
            int self = Environment.ProcessId;

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == self || p.Id == 0 || _skip.Contains(p.ProcessName)) continue;
                    bool hasWindow = p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle);
                    bool playing = playingPids.Contains(p.Id);
                    string key = p.ProcessName.ToLowerInvariant();

                    if (found.TryGetValue(key, out var existing))
                    {
                        if (playing) existing.IsPlaying = true;
                        // prefer the process that owns the window (Chrome's main process owns its audio helper)
                        if (hasWindow && !existing.HasWindow) { existing.Pid = p.Id; existing.HasWindow = true; }
                        continue;
                    }
                    if (!hasWindow && !playing) continue;

                    string path = GetPath(p.Id) ?? p.ProcessName;
                    var (name, icon) = Describe(path, p.ProcessName);
                    found[key] = new AppEntry
                    {
                        Key = key, Name = name, Pid = p.Id, Icon = icon, IsPlaying = playing,
                        ExePath = path, HasWindow = hasWindow
                    };
                }
                catch { }
                finally { p.Dispose(); }
            }

            // remove gone apps
            for (int i = list.Count - 1; i >= 0; i--)
                if (!found.ContainsKey(list[i].Key)) list.RemoveAt(i);
            // update / add
            foreach (var e in found.Values.OrderByDescending(x => x.IsPlaying).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var cur = list.FirstOrDefault(x => x.Key == e.Key);
                if (cur != null) { cur.Pid = e.Pid; cur.IsPlaying = e.IsPlaying; }
                else
                {
                    int idx = 0;
                    while (idx < list.Count && (list[idx].IsPlaying && !e.IsPlaying ||
                           list[idx].IsPlaying == e.IsPlaying && string.Compare(list[idx].Name, e.Name, StringComparison.OrdinalIgnoreCase) < 0)) idx++;
                    list.Insert(idx, e);
                }
            }
        }

        static HashSet<int> GetPlayingPids()
        {
            var set = new HashSet<int>();
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    try
                    {
                        var mgr = dev.AudioSessionManager;
                        mgr.RefreshSessions();
                        var s = mgr.Sessions;
                        for (int i = 0; i < s.Count; i++)
                        {
                            var ses = s[i];
                            if (ses.IsSystemSoundsSession) continue;
                            if (ses.State == AudioSessionState.AudioSessionStateActive) set.Add((int)ses.GetProcessID);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return set;
        }

        public static List<DeviceEntry> GetDevices()
        {
            var list = new List<DeviceEntry>();
            try
            {
                using var en = new MMDeviceEnumerator();
                string def = "";
                try { def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    list.Add(new DeviceEntry { Id = d.ID, Name = d.FriendlyName, IsDefault = d.ID == def });
            }
            catch { }
            return list.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name).ToList();
        }

        static (string, ImageSource) Describe(string path, string procName)
        {
            if (_cache.TryGetValue(path, out var c)) return c;
            string name = procName;
            ImageSource icon = null;
            try
            {
                if (File.Exists(path))
                {
                    var fv = FileVersionInfo.GetVersionInfo(path);
                    if (!string.IsNullOrWhiteSpace(fv.FileDescription)) name = fv.FileDescription.Trim();
                    if (ExtractIconEx(path, 0, out IntPtr large, out IntPtr small, 1) > 0)
                    {
                        IntPtr h = large != IntPtr.Zero ? large : small;
                        if (h != IntPtr.Zero)
                        {
                            var bmp = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            bmp.Freeze();
                            icon = bmp;
                        }
                        if (large != IntPtr.Zero) DestroyIcon(large);
                        if (small != IntPtr.Zero) DestroyIcon(small);
                    }
                }
            }
            catch { }
            _cache[path] = (name, icon);
            return (name, icon);
        }

        static string GetPath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, int count);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    }
}
