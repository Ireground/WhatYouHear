using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using WhatYouHear.Audio;

namespace WhatYouHear
{
    public class RecItem
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public string Info { get; set; }
    }

    public partial class MainWindow : Window
    {
        readonly Settings _s = Settings.Load();
        readonly CaptureEngine _engine = new CaptureEngine();
        readonly ObservableCollection<AppEntry> _apps = new();
        readonly ObservableCollection<RecItem> _recs = new();
        readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
        readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        readonly bool _processLoopbackSupported = Environment.OSVersion.Version.Build >= 19041;

        string _sourceLabel = "";
        int _sourcePid = -1;
        string _sourceDeviceId = null;
        double _meterL, _meterR, _peakHoldDb = -100;
        DateTime _peakHoldTime;
        string _error;
        bool _loading = true;
        Point _dragStart;

        public MainWindow()
        {
            InitializeComponent();
            AppListBox.ItemsSource = _apps;
            RecList.ItemsSource = _recs;

            Width = _s.Width; Height = _s.Height;
            PinToggle.IsChecked = _s.AlwaysOnTop;
            Topmost = _s.AlwaysOnTop;
            (_s.BitDepth == 16 ? Bits16 : _s.BitDepth == 24 ? Bits24 : Bits32).IsChecked = true;

            _engine.Error += msg => Dispatcher.InvokeAsync(() =>
            {
                _error = msg;
                if (_engine.IsRecording) StopRecording();
            });

            _uiTimer.Tick += (s, e) => UpdateUi();
            _scanTimer.Tick += (s, e) => ScanApps();
            Loaded += OnLoaded;
            Closing += OnClosing;
            Activated += (s, e) => { if (!_engine.IsRecording) RefreshRecordings(); };
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            RegisterHotkeys();
            if (!_processLoopbackSupported)
            {
                ModeApp.IsEnabled = false;
                ModeApp.ToolTip = "Needs Windows 10 version 2004 or newer";
                _s.EverythingMode = true;
            }
            ScanApps();
            DeviceListBox.ItemsSource = AppScanner.GetDevices();
            _loading = false;
            if (_s.EverythingMode) ModeAll.IsChecked = true; else Mode_Changed(null, null);
            RefreshRecordings();
            UpdateFormatText();
            _uiTimer.Start();
            _scanTimer.Start();
        }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_engine.IsRecording) StopRecording();
            _s.Width = ActualWidth; _s.Height = ActualHeight;
            _s.Save();
            _engine.Dispose();
        }

        // ---------------- sources ----------------

        void Mode_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || AppListBox == null) return;
            bool all = ModeAll.IsChecked == true;
            _s.EverythingMode = all;
            AppListBox.Visibility = all ? Visibility.Collapsed : Visibility.Visible;
            DeviceListBox.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
            if (all)
            {
                var devs = AppScanner.GetDevices();
                DeviceListBox.ItemsSource = devs;
                var pick = devs.FirstOrDefault(d => d.Id == _s.LastDeviceId) ?? devs.FirstOrDefault();
                DeviceListBox.SelectedItem = pick;
                if (pick != null) UseDevice(pick);
            }
            else
            {
                var pick = _apps.FirstOrDefault(a => a.Key == _s.LastAppExe);
                AppListBox.SelectedItem = pick;
                if (pick != null) UseApp(pick); else ClearSource();
            }
            UpdateEmptyHint();
        }

        void AppList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ModeAll.IsChecked == true) return;
            if (AppListBox.SelectedItem is AppEntry a) { _s.LastAppExe = a.Key; UseApp(a); }
        }

        void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || ModeAll.IsChecked != true) return;
            if (DeviceListBox.SelectedItem is DeviceEntry d) { _s.LastDeviceId = d.Id; UseDevice(d); }
        }

        void UseApp(AppEntry a)
        {
            if (_engine.IsRecording) return;
            if (_sourcePid == a.Pid && _sourceDeviceId == null) return;
            _error = null;
            try
            {
                _engine.SetSource(new ProcessLoopbackCapture(a.Pid, DefaultSampleRate()));
                _sourcePid = a.Pid; _sourceDeviceId = null; _sourceLabel = a.Name;
            }
            catch (Exception ex) { _error = ex.Message; ClearSource(); }
            UpdateFormatText();
        }

        void UseDevice(DeviceEntry d)
        {
            if (_engine.IsRecording) return;
            if (_sourceDeviceId == d.Id) return;
            _error = null;
            try
            {
                using var en = new MMDeviceEnumerator();
                var dev = en.GetDevice(d.Id);
                _engine.SetSource(new FullMixCapture(dev));
                _sourceDeviceId = d.Id; _sourcePid = -1; _sourceLabel = "Everything";
            }
            catch (Exception ex) { _error = ex.Message; ClearSource(); }
            UpdateFormatText();
        }

        void ClearSource()
        {
            _engine.SetSource(null);
            _sourcePid = -1; _sourceDeviceId = null; _sourceLabel = "";
            UpdateFormatText();
        }

        static int DefaultSampleRate()
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                return en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).AudioClient.MixFormat.SampleRate;
            }
            catch { return 48000; }
        }

        void ScanApps()
        {
            AppScanner.Refresh(_apps);
            // app restarted with a new process id → follow it
            if (!_engine.IsRecording && ModeAll.IsChecked != true)
            {
                if (AppListBox.SelectedItem is AppEntry a) { if (a.Pid != _sourcePid) UseApp(a); }
                else
                {
                    var pick = _apps.FirstOrDefault(x => x.Key == _s.LastAppExe);
                    if (pick != null) AppListBox.SelectedItem = pick;
                }
            }
            UpdateEmptyHint();
        }

        void UpdateEmptyHint()
        {
            EmptyHint.Visibility = ModeAll.IsChecked != true && _apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------- recording ----------------

        void Rec_Click(object sender, RoutedEventArgs e)
        {
            if (_engine.IsRecording) StopRecording(); else StartRecording();
        }

        void StartRecording()
        {
            if (_engine.SampleRate == 0)
            {
                _error = ModeAll.IsChecked == true ? "Pick an output first." : "Pick an app first.";
                return;
            }
            try
            {
                Directory.CreateDirectory(_s.OutputFolder);
                string baseName = SafeName(_sourceLabel) + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
                string path = Path.Combine(_s.OutputFolder, baseName + ".wav");
                int n = 2;
                while (File.Exists(path)) path = Path.Combine(_s.OutputFolder, $"{baseName} ({n++}).wav");
                _engine.StartRecording(path, _s.BitDepth);
                _error = null;
                RecButton.Tag = "rec";
                PauseButton.IsEnabled = true;
                PauseButton.Content = "Pause";
                AppListBox.IsEnabled = DeviceListBox.IsEnabled = ModeApp.IsEnabled = ModeAll.IsEnabled = false;
                Bits16.IsEnabled = Bits24.IsEnabled = Bits32.IsEnabled = FolderButton.IsEnabled = false;
            }
            catch (Exception ex) { _error = "Couldn't start: " + ex.Message; }
        }

        void StopRecording()
        {
            string path = _engine.StopRecording();
            RecButton.Tag = null;
            PauseButton.IsEnabled = false;
            PauseButton.Content = "Pause";
            AppListBox.IsEnabled = DeviceListBox.IsEnabled = ModeAll.IsEnabled = true;
            ModeApp.IsEnabled = _processLoopbackSupported;
            Bits16.IsEnabled = Bits24.IsEnabled = Bits32.IsEnabled = FolderButton.IsEnabled = true;
            RefreshRecordings();
            if (path != null)
            {
                var item = _recs.FirstOrDefault(r => r.Path == path);
                if (item != null) RecList.SelectedItem = item;
            }
            // app may have restarted while recording
            if (ModeAll.IsChecked != true && AppListBox.SelectedItem is AppEntry a && a.Pid != _sourcePid) UseApp(a);
        }

        void Pause_Click(object sender, RoutedEventArgs e) => TogglePause();

        void TogglePause()
        {
            if (!_engine.IsRecording) return;
            _engine.SetPaused(!_engine.IsPaused);
            PauseButton.Content = _engine.IsPaused ? "Resume" : "Pause";
        }

        static string SafeName(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) s = "Recording";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '-');
            return s.Trim();
        }

        // ---------------- UI updates ----------------

        void UpdateUi()
        {
            var (l, r) = _engine.TakePeaks();
            _meterL = Math.Max(ToFrac(l), _meterL - 0.03);
            _meterR = Math.Max(ToFrac(r), _meterR - 0.03);
            MeterL.Width = MeterTrackL.ActualWidth * Math.Min(1, _meterL);
            MeterR.Width = MeterTrackR.ActualWidth * Math.Min(1, _meterR);

            double db = 20 * Math.Log10(Math.Max(Math.Max(l, r), 1e-6));
            if (db >= _peakHoldDb || (DateTime.Now - _peakHoldTime).TotalSeconds > 1.5) { _peakHoldDb = db; _peakHoldTime = DateTime.Now; }
            PeakText.Text = _peakHoldDb < -90 ? "-∞ dB" : $"{_peakHoldDb:0.0} dB peak";
            ClipLight.Background = _engine.ClippedSinceReset ? (Brush)FindResource("Rec") : (Brush)FindResource("Panel2");

            TimeText.Text = _engine.Recorded.ToString(@"hh\:mm\:ss");
            TimeText.Foreground = (Brush)FindResource(_engine.IsRecording ? (_engine.IsPaused ? "Dim" : "Rec") : "Text");

            bool quiet = Environment.TickCount64 - _engine.LastAudioTicks > 3000;
            string who = string.IsNullOrEmpty(_sourceLabel) ? "" : _sourceLabel;
            if (_error != null) { StatusText.Text = _error; StatusText.Foreground = (Brush)FindResource("Rec"); return; }
            StatusText.Foreground = (Brush)FindResource("Dim");
            if (_engine.SampleRate == 0) StatusText.Text = ModeAll.IsChecked == true ? "Pick an output above." : "Pick an app above.";
            else if (_engine.IsRecording && _engine.IsPaused) StatusText.Text = "Paused";
            else if (_engine.IsRecording) StatusText.Text = quiet ? $"Recording {who}… (no sound right now)" : $"Recording {who}…";
            else StatusText.Text = quiet ? $"Listening to {who} — no sound yet" : $"Listening to {who}";
        }

        static double ToFrac(float peak)
        {
            if (peak <= 0) return 0;
            double db = 20 * Math.Log10(peak);
            return Math.Clamp((db + 60) / 60, 0, 1.0);
        }

        void Clip_Click(object sender, MouseButtonEventArgs e) => _engine.ClippedSinceReset = false;

        void Pin_Changed(object sender, RoutedEventArgs e)
        {
            Topmost = PinToggle.IsChecked == true;
            _s.AlwaysOnTop = Topmost;
        }

        void Bits_Changed(object sender, RoutedEventArgs e)
        {
            _s.BitDepth = Bits16.IsChecked == true ? 16 : Bits24.IsChecked == true ? 24 : 32;
            UpdateFormatText();
        }

        void UpdateFormatText()
        {
            if (FormatText == null) return;
            string rate = _engine.SampleRate > 0 ? $"{_engine.SampleRate / 1000.0:0.#} kHz · {(_engine.Channels == 2 ? "stereo" : _engine.Channels + " ch")} · " : "";
            FormatText.Text = $"{rate}WAV → {_s.OutputFolder}";
            FormatText.ToolTip = _s.OutputFolder;
        }

        void ChooseFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where should recordings go?" };
            if (Directory.Exists(_s.OutputFolder)) dlg.InitialDirectory = _s.OutputFolder;
            if (dlg.ShowDialog(this) == true)
            {
                _s.OutputFolder = dlg.FolderName;
                _s.Save();
                UpdateFormatText();
                RefreshRecordings();
            }
        }

        void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(_s.OutputFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_s.OutputFolder}\"") { UseShellExecute = true });
        }

        // ---------------- recordings list ----------------

        void RefreshRecordings()
        {
            var sel = (RecList.SelectedItem as RecItem)?.Path;
            _recs.Clear();
            try
            {
                if (!Directory.Exists(_s.OutputFolder)) return;
                foreach (var f in new DirectoryInfo(_s.OutputFolder).GetFiles("*.wav")
                                     .OrderByDescending(f => f.LastWriteTime).Take(50))
                {
                    string len = "";
                    try { using var rd = new WaveFileReader(f.FullName); len = rd.TotalTime.ToString(rd.TotalTime.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss"); } catch { }
                    string size = f.Length > 1 << 30 ? $"{f.Length / (double)(1 << 30):0.0} GB" : $"{f.Length / (double)(1 << 20):0.0} MB";
                    _recs.Add(new RecItem { Path = f.FullName, Name = Path.GetFileNameWithoutExtension(f.Name), Info = $"{len}  ·  {size}" });
                }
            }
            catch { }
            if (sel != null) RecList.SelectedItem = _recs.FirstOrDefault(r => r.Path == sel);
        }

        RecItem SelectedRec => RecList.SelectedItem as RecItem;

        void RecList_DoubleClick(object sender, MouseButtonEventArgs e) => RecPlay_Click(null, null);

        void RecPlay_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedRec is RecItem r && File.Exists(r.Path))
                Process.Start(new ProcessStartInfo(r.Path) { UseShellExecute = true });
        }

        void RecShow_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedRec is RecItem r)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{r.Path}\"") { UseShellExecute = true });
        }

        void RecRename_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedRec is not RecItem r || r.Path == _engine.CurrentPath) return;
            var box = new TextBox { Text = r.Name, Margin = new Thickness(0, 0, 0, 12), FontSize = 13 };
            var ok = new Button { Content = "Rename", Style = (Style)FindResource("FlatButton"), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("FlatButton"), IsCancel = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok); buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(box); panel.Children.Add(buttons);
            var win = new Window
            {
                Title = "Rename recording", Content = panel, Owner = this, Width = 380, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (Brush)FindResource("Bg")
            };
            ok.Click += (s, a) => win.DialogResult = true;
            win.Loaded += (s, a) => { box.Focus(); box.SelectAll(); };
            if (win.ShowDialog() != true) return;
            string name = SafeName(box.Text);
            string target = Path.Combine(Path.GetDirectoryName(r.Path), name + ".wav");
            try
            {
                if (!string.Equals(target, r.Path, StringComparison.OrdinalIgnoreCase)) File.Move(r.Path, target);
                RefreshRecordings();
                RecList.SelectedItem = _recs.FirstOrDefault(x => x.Path == target);
            }
            catch (Exception ex) { _error = "Couldn't rename: " + ex.Message; }
        }

        void RecDelete_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedRec is not RecItem r || r.Path == _engine.CurrentPath) return;
            if (MessageBox.Show(this, $"Move \"{r.Name}\" to the Recycle Bin?", "WhatYouHear",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!RecycleBin.Send(r.Path)) _error = "Couldn't delete that file.";
            RefreshRecordings();
        }

        void RecList_MouseDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(null);

        void RecList_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(null) - _dragStart;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element is not ListBoxItem) element = VisualTreeHelper.GetParent(element);
            if (element is ListBoxItem lbi && lbi.DataContext is RecItem r && File.Exists(r.Path) && r.Path != _engine.CurrentPath)
            {
                var data = new DataObject(DataFormats.FileDrop, new[] { r.Path });
                DragDrop.DoDragDrop(lbi, data, DragDropEffects.Copy);
            }
        }

        // ---------------- global hotkeys ----------------

        const int HK_REC = 1, HK_PAUSE = 2;

        void RegisterHotkeys()
        {
            var h = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(h).AddHook(WndProc);
            const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;
            RegisterHotKey(h, HK_REC, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x52);    // R
            RegisterHotKey(h, HK_PAUSE, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x50);  // P
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312) // WM_HOTKEY
            {
                int id = wParam.ToInt32();
                if (id == HK_REC) Rec_Click(null, null);
                else if (id == HK_PAUSE) TogglePause();
                handled = true;
            }
            return IntPtr.Zero;
        }

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    }

    static class RecycleBin
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        public static bool Send(string path)
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = 3,                       // FO_DELETE
                pFrom = path + "\0\0",
                fFlags = 0x0040 | 0x0010 | 0x0004 // ALLOWUNDO | NOCONFIRMATION | SILENT
            };
            return SHFileOperation(ref op) == 0;
        }
    }
}
