using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Windows.Forms;

namespace ProHanceVisualizer
{
    [DataContract]
    public sealed class Settings
    {
        [DataMember] public int ThresholdSeconds = 120;
        [DataMember] public bool Sound = true;
        [DataMember] public int RepeatSeconds = 0;
        [DataMember] public bool AlwaysOnTop = true;
        [DataMember] public int OpacityPercent = 95;
        [DataMember] public int X = int.MinValue;
        [DataMember] public int Y = int.MinValue;
        public void Normalize()
        {
            ThresholdSeconds = Math.Max(5, Math.Min(7200, ThresholdSeconds));
            RepeatSeconds = RepeatSeconds == 0 ? 0 : Math.Max(10, Math.Min(3600, RepeatSeconds));
            OpacityPercent = Math.Max(40, Math.Min(100, OpacityPercent));
        }
        public static Settings Load(string path)
        {
            if (!File.Exists(path)) return new Settings();
            using (var stream = File.OpenRead(path))
            {
                var result = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
                if (result == null) throw new InvalidDataException("Empty settings.");
                result.Normalize();
                return result;
            }
        }
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + ".tmp";
            using (var stream = File.Create(temporary))
                new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream, this);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
    }

    public static class IdleClock
    {
        public static string Hours(double seconds)
        {
            long total = Math.Max(0, (long)seconds);
            return string.Format("{0:00}:{1:00}:{2:00}", total / 3600, total / 60 % 60, total % 60);
        }
        public static string Format(double seconds)
        {
            int total = Math.Max(0, (int)seconds);
            return total >= 3600 ? string.Format("{0}:{1:00}:{2:00}", total / 3600, total / 60 % 60, total % 60)
                : string.Format("{0:00}:{1:00}", total / 60, total % 60);
        }
    }

    public sealed class ActivityState
    {
        public const int ProductiveGraceSeconds = 120;
        private double lastActivity;
        private double lastAccounted;
        public DateTime Day { get; private set; }
        public double ProductiveSeconds { get; private set; }
        public double TrackedSeconds { get; private set; }
        public bool IsTracking { get; private set; }
        public readonly List<DailyTotals> CompletedDays = new List<DailyTotals>();
        public event Action<DateTime, double, double> Accounted;
        public ActivityState(double now) : this(now, DateTime.Today) { }
        public ActivityState(double now, DateTime day) : this(now, day, true) { }
        public ActivityState(double now, DateTime day, bool tracking)
        { lastActivity = lastAccounted = now; Day = day.Date; IsTracking = tracking; }
        public void SetTracking(bool enabled, double now, DateTime localNow)
        {
            Advance(now, localNow);
            if (enabled == IsTracking) return;
            IsTracking = enabled;
            lastActivity = lastAccounted = Math.Max(now, lastAccounted);
        }
        private void AdvanceCore(double now)
        {
            if (now <= lastAccounted) return;
            if (!IsTracking) { lastAccounted = now; return; }
            double tracked = now - lastAccounted;
            double productive = Math.Max(0, Math.Min(now, lastActivity + ProductiveGraceSeconds) - lastAccounted);
            TrackedSeconds += tracked;
            ProductiveSeconds += productive;
            lastAccounted = now;
            if (Accounted != null) Accounted(Day, productive, tracked);
        }
        public void Advance(double now, DateTime localNow)
        {
            while (Day < localNow.Date)
            {
                // Split a gap at local midnight, preserving its original inactivity deadline.
                DateTime nextDay = Day.AddDays(1);
                double midnight = now - (localNow.ToUniversalTime() - nextDay.ToUniversalTime()).TotalSeconds;
                AdvanceCore(Math.Max(lastAccounted, Math.Min(now, midnight)));
                CompletedDays.Add(new DailyTotals { Day = Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ProductiveSeconds = ProductiveSeconds, TrackedSeconds = TrackedSeconds });
                ProductiveSeconds = TrackedSeconds = 0;
                Day = nextDay;
            }
            AdvanceCore(now);
        }
        public void Skip(double now, DateTime localNow)
        {
            // An unavailable monitor cannot establish productive or tracked time.
            lastAccounted = Math.Max(lastAccounted, now);
            Advance(now, localNow);
        }
        public void Restore(DailyTotals totals)
        {
            if (totals.Day != Day.ToString("yyyy-MM-dd")) return;
            ProductiveSeconds = totals.ProductiveSeconds;
            TrackedSeconds = totals.TrackedSeconds;
        }
        public void Observe(bool keyboard, ushort mouseButtons, double now)
        { Observe(keyboard, mouseButtons, now, DateTime.Now); }
        public void Observe(bool keyboard, ushort mouseButtons, double now, DateTime localNow)
        {
            if (!IsTracking) return;
            // Button transitions (all five buttons) and vertical/horizontal wheel.
            // Motion-only packets have no button flags and deliberately do nothing.
            if (keyboard || (mouseButtons & 0x0fff) != 0)
            {
                // Settle the previous gap before input starts a new grace period.
                Advance(now, localNow);
                lastActivity = Math.Max(now, lastAccounted);
            }
        }
        public double SecondsSince(double now) { return Math.Max(0, now - lastActivity); }
    }

    public static class CsvLog
    {
        public const string Header = "Date,ProductiveHours,TrackedHours,ExcludedHours,UpdatedAt";
        public static string DefaultPath
        {
            get
            {
                var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                if (directory.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) && directory.Parent != null)
                    directory = directory.Parent;
                return Path.Combine(directory.FullName, "logs", "productive-hours.csv");
            }
        }
        public static void Upsert(string path, IEnumerable<DailyTotals> totals, DateTimeOffset updatedAt)
        {
            var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                if (lines.Length == 0 || lines[0] != Header) throw new InvalidDataException("Unexpected CSV header; existing log was preserved.");
                for (int i = 1; i < lines.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    string[] fields = lines[i].Split(','); DateTime day; double number;
                    if (fields.Length != 5 || !DateTime.TryParseExact(fields[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                        throw new InvalidDataException("Invalid CSV row; existing log was preserved.");
                    for (int c = 1; c <= 3; c++)
                        if (!double.TryParse(fields[c], NumberStyles.Float, CultureInfo.InvariantCulture, out number) || double.IsNaN(number) || double.IsInfinity(number) || number < 0)
                            throw new InvalidDataException("Invalid CSV hours; existing log was preserved.");
                    if (rows.ContainsKey(fields[0])) throw new InvalidDataException("Duplicate CSV date; existing log was preserved.");
                    rows.Add(fields[0], lines[i]);
                }
            }
            foreach (var total in totals)
            {
                if (string.IsNullOrEmpty(total.Day)) continue;
                rows[total.Day] = string.Join(",", new[] { total.Day,
                    (total.ProductiveSeconds / 3600).ToString("F6", CultureInfo.InvariantCulture),
                    (total.TrackedSeconds / 3600).ToString("F6", CultureInfo.InvariantCulture),
                    (Math.Max(0, total.TrackedSeconds - total.ProductiveSeconds) / 3600).ToString("F6", CultureInfo.InvariantCulture),
                    updatedAt.ToString("o", CultureInfo.InvariantCulture) });
            }
            var output = new List<string> { Header }; output.AddRange(rows.Values);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllLines(path + ".tmp", output, new UTF8Encoding(true));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }
    }

    [DataContract]
    public sealed class DailyTotals
    {
        [DataMember] public string Day;
        [DataMember] public double ProductiveSeconds;
        [DataMember] public double TrackedSeconds;
        public static DailyTotals Load(string path)
        {
            if (!File.Exists(path)) return new DailyTotals();
            using (var stream = File.OpenRead(path))
            {
                var totals = (DailyTotals)new DataContractJsonSerializer(typeof(DailyTotals)).ReadObject(stream);
                DateTime day;
                if (totals == null || !DateTime.TryParseExact(totals.Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out day) || double.IsNaN(totals.ProductiveSeconds) ||
                    double.IsInfinity(totals.ProductiveSeconds) || double.IsNaN(totals.TrackedSeconds) ||
                    double.IsInfinity(totals.TrackedSeconds) || totals.ProductiveSeconds < 0 ||
                    totals.TrackedSeconds < totals.ProductiveSeconds || totals.TrackedSeconds > 90000)
                    throw new InvalidDataException("Invalid daily totals.");
                return totals;
            }
        }
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var stream = File.Create(path + ".tmp"))
                new DataContractJsonSerializer(typeof(DailyTotals)).WriteObject(stream, this);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }
    }

    // Hooks observe message categories only: no key values or coordinates are read.
    public sealed class ActivityMonitor
    {
        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string name);
        private readonly HookProc keyboardProc, mouseProc;
        private IntPtr keyboardHook, mouseHook;
        private readonly ActivityState state = new ActivityState(Now(), DateTime.Today, false);
        public bool Available { get { return keyboardHook != IntPtr.Zero && mouseHook != IntPtr.Zero; } }
        public ActivityMonitor() { keyboardProc = Keyboard; mouseProc = Mouse; }
        private static double Now() { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }
        public double Seconds { get { return state.SecondsSince(Now()); } }
        public ActivityState Totals { get { return state; } }
        public bool IsTracking { get { return state.IsTracking; } }
        public void SetTracking(bool enabled) { state.SetTracking(enabled, Now(), DateTime.Now); }
        public void UpdateTotals()
        {
            if (Available) state.Advance(Now(), DateTime.Now);
            else state.Skip(Now(), DateTime.Now);
        }
        public DailyTotals Snapshot()
        {
            UpdateTotals();
            return new DailyTotals { Day = state.Day.ToString("yyyy-MM-dd"),
                ProductiveSeconds = state.ProductiveSeconds, TrackedSeconds = state.TrackedSeconds };
        }
        public static bool CountsMouseMessage(int message)
        {
            switch (message)
            {
                case 0x201: case 0x202: case 0x204: case 0x205: case 0x207: case 0x208:
                case 0x20a: case 0x20b: case 0x20c: case 0x20e: return true;
                default: return false;
            }
        }
        public void Register()
        {
            Unregister();
            var module = GetModuleHandle(null);
            keyboardHook = SetWindowsHookEx(13, keyboardProc, module, 0);
            mouseHook = SetWindowsHookEx(14, mouseProc, module, 0);
            if (!Available) Unregister();
        }
        public void Unregister()
        {
            if (keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(keyboardHook);
            if (mouseHook != IntPtr.Zero) UnhookWindowsHookEx(mouseHook);
            keyboardHook = mouseHook = IntPtr.Zero;
        }
        private IntPtr Keyboard(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0) state.Observe(true, 0, Now());
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }
        private IntPtr Mouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && CountsMouseMessage(message.ToInt32())) state.Observe(false, 1, Now());
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }
    }

    // One sound at the boundary, optionally repeated; input rearms the next episode.
    public sealed class AlertState
    {
        private bool alerted;
        private double lastSound;
        public void Reset() { alerted = false; lastSound = 0; }
        public bool Update(double idle, int threshold, int repeat, bool paused)
        {
            if (paused || idle < threshold) { Reset(); return false; }
            if (!alerted || (repeat > 0 && idle - lastSound >= repeat))
            {
                alerted = true; lastSound = idle; return true;
            }
            return false;
        }
    }

    internal static class Theme
    {
        public static readonly Color Background = Color.FromArgb(17, 24, 39);
        public static readonly Color Surface = Color.FromArgb(28, 38, 55);
        public static readonly Color Muted = Color.FromArgb(163, 178, 197);
        public static readonly Color Green = Color.FromArgb(78, 222, 174);
        public static readonly Color Amber = Color.FromArgb(255, 191, 105);
        public static Button Button(string text, int x, int y, int width)
        {
            var b = new Button { Text = text, Location = new Point(x,y), Size = new Size(width,32),
                BackColor = Surface, ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9), Cursor = Cursors.Hand, TabStop = true };
            b.FlatAppearance.BorderColor = Color.FromArgb(55, 69, 88);
            return b;
        }
    }

    public sealed class Overlay : Form
    {
        private readonly Settings settings;
        private readonly string settingsPath;
        private readonly string totalsPath;
        private double nextSave;
        private bool totalsSaveFailed;
        private bool csvSaveFailed;
        private bool softwareSaveFailed;
        private readonly ForegroundSoftware foreground = new ForegroundSoftware();
        private readonly SoftwareLog software = new SoftwareLog(SoftwareLog.DefaultPath);
        private readonly Label activeSoftware = new Label { AutoEllipsis = true, BackColor = Theme.Surface,
            ForeColor = Color.White, Font = new Font("Segoe UI", 10), Location = new Point(27, 323), Size = new Size(296, 23),
            AccessibleName = "Active software" };
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly AlertState alerts = new AlertState();
        private readonly ActivityMonitor activity = new ActivityMonitor();
        private readonly NotifyIcon tray;
        private readonly Button pause;
        private readonly Button startTracking, stopTracking;
        private readonly ToolStripMenuItem startMenu, stopMenu;
        private bool paused, readingFailed, testing;
        private double idle;
        private DateTime previewUntil;
        private Point dragOrigin;
        private Point windowOrigin;
        private bool dragging;
        private bool settingsOpen;
        private readonly Font small = new Font("Segoe UI", 9);
        private readonly Font title = new Font("Segoe UI Semibold", 10);
        private readonly Font large = new Font("Segoe UI", 34, FontStyle.Bold);
        private readonly Font footer = new Font("Segoe UI", 7);
        private readonly Font productiveFont = new Font("Segoe UI", 27, FontStyle.Bold);

        public Overlay(Settings value, string path)
        {
            settings = value; settingsPath = path;
            totalsPath = Path.Combine(Path.GetDirectoryName(path), "daily-totals.json");
            try
            {
                var savedTotals = DailyTotals.Load(totalsPath);
                activity.Totals.Restore(savedTotals);
                software.Reconcile(savedTotals);
                // Also migrate a saved previous day before today's JSON replaces it.
                try { CsvLog.Upsert(CsvLog.DefaultPath, new[] { savedTotals }, DateTimeOffset.Now); }
                catch { csvSaveFailed = true; }
            }
            catch (Exception e) { MessageBox.Show("Today's saved totals could not be loaded. Starting from zero.\n\n" + e.Message, "ProHance Visualizer"); }
            software.CurrentApplication = "Unavailable";
            activity.Totals.Accounted += software.Add;
            Text = "ProHance Visualizer";
            FormBorderStyle = FormBorderStyle.None;
            ClientSize = new Size(350, 460);
            BackColor = Theme.Background; ForeColor = Color.White;
            DoubleBuffered = true; ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 24, area.Top + 24);
            var saved = new Rectangle(settings.X, settings.Y, Width, Height);
            foreach (var screen in Screen.AllScreens)
                if (Rectangle.Intersect(screen.WorkingArea, saved).Width >= 80 && Rectangle.Intersect(screen.WorkingArea, saved).Height >= 40)
                { Location = saved.Location; break; }
            ApplyAppearance();

            startTracking = Theme.Button("Start tracking", 16, 364, 154);
            startTracking.BackColor = Color.FromArgb(25, 85, 66);
            startTracking.Click += delegate { SetTracking(true); };
            stopTracking = Theme.Button("Stop tracking", 180, 364, 154);
            stopTracking.BackColor = Color.FromArgb(105, 65, 35);
            stopTracking.Enabled = false;
            stopTracking.Click += delegate { SetTracking(false); };
            var setup = Theme.Button("Settings", 16, 410, 94);
            setup.Click += delegate { OpenSettings(); };
            pause = Theme.Button("Mute", 120, 410, 94);
            pause.Click += delegate { TogglePause(); };
            var hide = Theme.Button("Hide", 224, 410, 110);
            hide.Click += delegate { Hide(); };
            Controls.AddRange(new Control[] { startTracking, stopTracking, setup, pause, hide, activeSoftware });
            var menu = new ContextMenuStrip();
            menu.Items.Add("Show overlay", null, delegate { Show(); });
            startMenu = new ToolStripMenuItem("Start tracking", null, delegate { SetTracking(true); });
            stopMenu = new ToolStripMenuItem("Stop tracking", null, delegate { SetTracking(false); });
            stopMenu.Enabled = false;
            menu.Items.Add(startMenu); menu.Items.Add(stopMenu);
            menu.Items.Add("Settings...", null, delegate { OpenSettings(); });
            menu.Items.Add("Mute / unmute reminders", null, delegate { TogglePause(); });
            menu.Items.Add("Preview alert", null, delegate { Preview(); });
            menu.Items.Add("Save CSV now", null, delegate
            {
                SaveTotals();
                MessageBox.Show(csvSaveFailed || softwareSaveFailed ? "A CSV could not be saved. Close it in Excel if open, check folder access, and ensure its header is intact.\n" + Path.GetDirectoryName(CsvLog.DefaultPath)
                    : "Daily and software hours saved to:\n" + Path.GetDirectoryName(CsvLog.DefaultPath), Text);
            });
            menu.Items.Add("Open logs folder", null, delegate
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(CsvLog.DefaultPath)); Process.Start(Path.GetDirectoryName(CsvLog.DefaultPath)); }
                catch (Exception e) { MessageBox.Show(e.Message, Text); }
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Close(); });
            tray = new NotifyIcon { Icon = SystemIcons.Information, Text = "ProHance Visualizer", Visible = true, ContextMenuStrip = menu };
            tray.DoubleClick += delegate { Show(); };
            ContextMenuStrip = menu;
            MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                dragging = true; dragOrigin = Cursor.Position; windowOrigin = Location; Capture = true;
            };
            MouseMove += delegate
            {
                if (dragging) Location = new Point(windowOrigin.X + Cursor.Position.X - dragOrigin.X, windowOrigin.Y + Cursor.Position.Y - dragOrigin.Y);
            };
            MouseUp += delegate { if (dragging) { dragging = false; Capture = false; SavePosition(); } };
            timer.Interval = 250;
            timer.Tick += delegate { RefreshIdle(); };
            timer.Start(); RefreshIdle();
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            activity.Register();
        }
        protected override void OnHandleDestroyed(EventArgs e)
        {
            activity.Unregister();
            base.OnHandleDestroyed(e);
        }
        private void ApplyAppearance() { TopMost = settings.AlwaysOnTop; Opacity = settings.OpacityPercent / 100.0; }
        private void SavePosition()
        {
            settings.X = Left; settings.Y = Top;
            try { settings.Save(settingsPath); }
            catch (Exception e) { MessageBox.Show("Could not save settings: " + e.Message, Text); }
        }
        private void TogglePause() { paused = !paused; pause.Text = paused ? "Unmute" : "Mute"; alerts.Reset(); RefreshIdle(); }
        private void SetTracking(bool enabled)
        {
            if (enabled == activity.IsTracking) return;
            if (enabled) software.CurrentApplication = foreground.Read();
            activity.SetTracking(enabled);
            alerts.Reset(); testing = false;
            startTracking.Enabled = startMenu.Enabled = !enabled;
            stopTracking.Enabled = stopMenu.Enabled = enabled;
            AccessibleDescription = enabled ? "Tracking running" : "Tracking stopped. Totals are frozen.";
            SaveTotals(); RefreshIdle();
        }
        private void Preview()
        {
            testing = true; previewUntil = DateTime.UtcNow.AddSeconds(5);
            if (settings.Sound) SystemSounds.Exclamation.Play();
            Show(); Invalidate();
        }
        private void RefreshIdle()
        {
            activity.UpdateTotals();
            if (activity.IsTracking) software.CurrentApplication = foreground.Read();
            string softwareText = activity.IsTracking ? software.CurrentApplication : "Stopped - click Start tracking";
            if (activeSoftware.Text != softwareText) activeSoftware.Text = softwareText;
            readingFailed = !activity.Available;
            idle = activity.IsTracking ? activity.Seconds : 0;
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            if (now >= nextSave) { SaveTotals(); nextSave = now + 15; }
            if (testing && DateTime.UtcNow >= previewUntil) testing = false;
            if (!readingFailed && alerts.Update(idle, settings.ThresholdSeconds, settings.RepeatSeconds, paused || !activity.IsTracking) && settings.Sound)
                SystemSounds.Exclamation.Play();
            if (readingFailed) alerts.Reset();
            Invalidate();
        }
        private void SaveTotals()
        {
            var snapshot = activity.Snapshot();
            try { snapshot.Save(totalsPath); totalsSaveFailed = false; }
            catch { totalsSaveFailed = true; }
            try
            {
                var rows = new List<DailyTotals>(activity.Totals.CompletedDays) { snapshot };
                CsvLog.Upsert(CsvLog.DefaultPath, rows, DateTimeOffset.Now);
                activity.Totals.CompletedDays.Clear(); csvSaveFailed = false;
            }
            catch { csvSaveFailed = true; }
            try { software.Save(); softwareSaveFailed = false; }
            catch { softwareSaveFailed = true; }
        }
        private void OpenSettings()
        {
            if (settingsOpen) return;
            settingsOpen = true;
            try
            {
                using (var dialog = new SetupDialog(settings))
                    if (dialog.ShowDialog() == DialogResult.OK)
                    {
                        settings.ThresholdSeconds = dialog.Threshold;
                        settings.Sound = dialog.SoundEnabled;
                        settings.RepeatSeconds = dialog.Repeat;
                        settings.AlwaysOnTop = dialog.Pin;
                        settings.OpacityPercent = dialog.Transparency;
                        settings.Normalize(); alerts.Reset(); ApplyAppearance(); SavePosition();
                    }
            }
            finally { settingsOpen = false; }
        }
        private void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
        { using (var brush = new SolidBrush(color)) g.DrawString(text, font, brush, x, y); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            bool running = activity.IsTracking;
            bool overdue = running && !paused && !readingFailed && (testing || idle >= settings.ThresholdSeconds);
            Color accent = overdue ? Theme.Amber : (!running || paused || readingFailed ? Theme.Muted : Theme.Green);
            using (var pen = new Pen(Color.FromArgb(54, 69, 89))) g.DrawRectangle(pen, 0, 0, Width-1, Height-1);
            using (var brush = new SolidBrush(accent)) g.FillEllipse(brush, 17, 21, 8, 8);
            DrawText(g, "PROHANCE VISUALIZER", title, Theme.Muted, 33, 14);
            DrawText(g, !running ? "TRACKING STOPPED" : testing ? "ALERT PREVIEW" : paused ? "TRACKING RUNNING / MUTED" : readingFailed ? "INPUT TIMER UNAVAILABLE" : overdue ? "INACTIVITY REMINDER" : "TRACKING RUNNING", small, accent, 16, 49);
            DrawText(g, !running || readingFailed ? "--:--" : IdleClock.Format(idle), large, Color.White, 12, 65);
            string detail = !running ? "Totals frozen. Press Start tracking to begin." : testing ? "This is how your reminder will look." : paused ? "Tracking continues. Sound reminders are muted." : readingFailed ? "Input monitoring is unavailable." : overdue ? "No keys, clicks or scrolling for " + IdleClock.Format(idle) : "Reminder at " + IdleClock.Format(settings.ThresholdSeconds) + " of inactivity";
            DrawText(g, detail, small, Theme.Muted, 17, 126);
            using (var track = new SolidBrush(Theme.Surface)) g.FillRectangle(track, 17, 155, 316, 5);
            double progress = readingFailed ? 0 : testing ? 1 : Math.Min(1, idle / settings.ThresholdSeconds);
            using (var fill = new SolidBrush(accent)) g.FillRectangle(fill, 17, 155, (float)(316 * progress), 5);
            using (var card = new SolidBrush(Theme.Surface)) g.FillRectangle(card, 17, 178, 316, 111);
            bool counting = running && !readingFailed && idle < ActivityState.ProductiveGraceSeconds;
            DrawText(g, "PRODUCTIVE TODAY", small, Theme.Muted, 27, 187);
            DrawText(g, IdleClock.Hours(activity.Totals.ProductiveSeconds), productiveFont, Theme.Green, 22, 206);
            DrawText(g, !running ? "Stopped" : readingFailed ? "Unavailable" : counting ? "Counting" : "Idle excluded", footer, counting ? Theme.Green : Theme.Amber, 250, 193);
            DrawText(g, "Tracked " + IdleClock.Hours(activity.Totals.TrackedSeconds), small, Theme.Muted, 27, 260);
            DrawText(g, "Excluded " + IdleClock.Hours(activity.Totals.TrackedSeconds - activity.Totals.ProductiveSeconds), small, Theme.Muted, 181, 260);
            using (var card = new SolidBrush(Theme.Surface)) g.FillRectangle(card, 17, 300, 316, 51);
            DrawText(g, "ACTIVE SOFTWARE", footer, Theme.Muted, 27, 305);
            DrawText(g, totalsSaveFailed ? "TOTALS NOT SAVED - Check folder access" : csvSaveFailed || softwareSaveFailed ? "CSV NOT SAVED - Close Excel / Check access" : "2m grace / Daily reset / CSV autosaved", footer, totalsSaveFailed || csvSaveFailed || softwareSaveFailed ? Theme.Amber : Theme.Muted, 17, 446);
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop(); timer.Dispose(); tray.Visible = false; tray.Dispose();
            SaveTotals();
            if (totalsSaveFailed) MessageBox.Show("Today's totals could not be saved. Check access to " + totalsPath, Text);
            if (csvSaveFailed) MessageBox.Show("CSV could not be saved. Close it in Excel if open, and check access to " + CsvLog.DefaultPath, Text);
            if (softwareSaveFailed) MessageBox.Show("Software CSV could not be saved. Check file access and its header. Existing data was preserved.\n" + SoftwareLog.DefaultPath, Text);
            SavePosition(); small.Dispose(); title.Dispose(); large.Dispose(); footer.Dispose(); productiveFont.Dispose();
            base.OnFormClosed(e);
        }
    }

    public sealed class SetupDialog : Form
    {
        private readonly NumericUpDown minutes, seconds, repeat, opacity;
        private readonly CheckBox sound, pin;
        public int Threshold { get { return (int)minutes.Value * 60 + (int)seconds.Value; } }
        public bool SoundEnabled { get { return sound.Checked; } }
        public int Repeat { get { return (int)repeat.Value; } }
        public bool Pin { get { return pin.Checked; } }
        public int Transparency { get { return (int)opacity.Value; } }
        public SetupDialog(Settings settings)
        {
            Text = "ProHance Visualizer - Settings"; ClientSize = new Size(460, 540);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Background; ForeColor = Color.White; Font = new Font("Segoe UI", 10);
            Label("Make space for a reminder", 22, 20, 416, 30, 16);
            Label("Keys, clicks and scrolling reset the timer. Cursor movement does not.", 22, 58, 416, 42, 10);
            Label("Remind me after", 22, 110, 416, 24, 10);
            minutes = Number(22, 140, 0, 120, settings.ThresholdSeconds / 60);
            Label("min", 108, 143, 42, 24, 10);
            seconds = Number(170, 140, 0, 59, settings.ThresholdSeconds % 60);
            Label("sec", 256, 143, 42, 24, 10);
            sound = Check("Play a Windows chime at the threshold", 22, 190, settings.Sound);
            var test = Theme.Button("Test sound", 316, 186, 120);
            test.Click += delegate { SystemSounds.Exclamation.Play(); }; Controls.Add(test);
            Label("Repeat chime every (seconds; 0 = just once)", 22, 234, 416, 24, 10);
            repeat = Number(22, 266, 0, 3600, settings.RepeatSeconds);
            pin = Check("Keep overlay above other windows", 22, 311, settings.AlwaysOnTop);
            Label("Overlay opacity (%)", 22, 353, 280, 24, 10);
            opacity = Number(324, 350, 40, 100, settings.OpacityPercent);
            Label("ProHance documents a configurable idle threshold (default: 5 minutes). Match your organization's rules. This app estimates inactivity; it does not read your ProHance status.", 22, 397, 416, 66, 9);
            var cancel = Theme.Button("Cancel", 222, 484, 96);
            cancel.DialogResult = DialogResult.Cancel;
            var save = Theme.Button("Save settings", 328, 484, 108);
            save.Click += delegate
            {
                if (Threshold < 5 || Threshold > 7200) { MessageBox.Show("Choose a reminder between 5 seconds and 120 minutes.", Text); return; }
                if (Repeat > 0 && Repeat < 10) { MessageBox.Show("Repeat must be 0 (once) or at least 10 seconds.", Text); return; }
                DialogResult = DialogResult.OK; Close();
            };
            Controls.AddRange(new Control[] { cancel, save }); AcceptButton = save; CancelButton = cancel;
        }
        private void Label(string text, int x, int y, int w, int h, int size)
        { Controls.Add(new Label { Text = text, Location = new Point(x,y), Size = new Size(w,h), ForeColor = size >= 16 ? Color.White : Theme.Muted, Font = new Font("Segoe UI", size) }); }
        private NumericUpDown Number(int x, int y, int min, int max, int value)
        {
            var n = new NumericUpDown { Location = new Point(x,y), Size = new Size(80,30), Minimum = min, Maximum = max, Value = value, BackColor = Theme.Surface, ForeColor = Color.White };
            Controls.Add(n); return n;
        }
        private CheckBox Check(string text, int x, int y, bool value)
        {
            var c = new CheckBox { Text = text, Location = new Point(x,y), Size = new Size(294,28), Checked = value, Font = new Font("Segoe UI", 9) };
            Controls.Add(c); return c;
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--self-test") return SelfTest.Run();
            try { return Run(); }
            catch (Exception e)
            {
                try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup-error.log"), e.ToString()); } catch { }
                MessageBox.Show("The overlay could not start.\n\n" + e.Message, "ProHance Visualizer");
                return 1;
            }
        }
        private static int Run()
        {
            bool created;
            using (var mutex = new Mutex(true, "Local\\ProHanceVisualizer-" + Environment.UserName, out created))
            {
                if (!created) { MessageBox.Show("ProHance Visualizer is already running. Use its system tray icon to show the overlay or open settings."); return 0; }
                SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProHanceVisualizer", "settings.json");
                Settings settings;
                try { settings = Settings.Load(path); }
                catch (Exception e) { settings = new Settings(); MessageBox.Show("Saved settings could not be loaded. Using defaults.\n\n" + e.Message, "ProHance Visualizer"); }
                Application.Run(new Overlay(settings, path));
            }
            return 0;
        }
    }

    internal static class SelfTest
    {
        private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
        private static void Equal(double actual, double expected, string message)
        { Assert(Math.Abs(actual - expected) < 0.0001, message + ": " + actual + " != " + expected); }
        private static void TestTrackingControls()
        {
            var day = new DateTime(2026, 12, 1);
            var state = new ActivityState(0, day, false);
            double softwareTracked = 0, softwareProductive = 0;
            state.Accounted += delegate(DateTime date, double productive, double tracked)
            { softwareTracked += tracked; softwareProductive += productive; };
            state.Advance(600, day.AddSeconds(600));
            state.Observe(true, 0, 700, day.AddSeconds(700));
            Equal(state.ProductiveSeconds, 0, "Waiting for Start cannot count input or elapsed time");
            state.SetTracking(true, 900, day.AddSeconds(900));
            state.Advance(960, day.AddSeconds(960));
            Equal(state.ProductiveSeconds, 60, "Start begins counting from zero without backfilling");
            state.SetTracking(false, 990, day.AddSeconds(990));
            Equal(state.ProductiveSeconds, 90, "Stop settles time up to the exact stop instant");
            state.Observe(false, 1, 1200, day.AddSeconds(1200));
            state.Advance(3600, day.AddHours(1));
            Equal(state.ProductiveSeconds, 90, "Stopped productive total stays frozen");
            Equal(state.TrackedSeconds, 90, "Stopped time is not tracked or excluded");
            Equal(softwareTracked, 90, "Stopped time cannot enter software CSV accounting");
            state.SetTracking(true, 3600, day.AddHours(1));
            state.Advance(3720, day.AddSeconds(3720));
            Equal(state.ProductiveSeconds, 210, "Restart grants a fresh two-minute allowance");
            state.SetTracking(true, 3720, day.AddSeconds(3720));
            state.Advance(3780, day.AddSeconds(3780));
            Equal(state.ProductiveSeconds, 210, "Repeated Start cannot extend the productive allowance");
            Equal(state.TrackedSeconds, 270, "Only running intervals are tracked");
            Equal(softwareProductive, state.ProductiveSeconds, "Software and productive accounting stay aligned");
            state.SetTracking(false, 3780, day.AddSeconds(3780));
            state.Advance(90000, day.AddDays(1).AddHours(1));
            Equal(state.ProductiveSeconds, 0, "Daily reset still runs while stopped");
            Equal(state.TrackedSeconds, 0, "Midnight does not start stopped tracking");
            CheckTrackingStopped(state);
            state.SetTracking(true, 90000, day.AddDays(1).AddHours(1));
            state.Advance(90010, day.AddDays(1).AddHours(1).AddSeconds(10));
            Equal(state.ProductiveSeconds, 10, "Start after midnight counts only new time");
        }
        private static void CheckTrackingStopped(ActivityState state)
        { Assert(!state.IsTracking && state.CompletedDays.Count == 1, "Stopped status survives daily rollover"); }
        private static void TestCsv()
        {
            var directory = Path.Combine(Path.GetTempPath(), "ProHanceCsv-test-" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(directory, "hours.csv");
            var timestamp = new DateTimeOffset(2026, 11, 24, 16, 30, 0, TimeSpan.FromHours(-8));
            var originalCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                var yesterday = new DailyTotals { Day = "2026-11-23", ProductiveSeconds = 3600, TrackedSeconds = 5400 };
                var today = new DailyTotals { Day = "2026-11-24", ProductiveSeconds = 120, TrackedSeconds = 300 };
                CsvLog.Upsert(path, new[] { yesterday, today }, timestamp);
                var lines = File.ReadAllLines(path);
                Assert(lines.Length == 3 && lines[0] == CsvLog.Header, "CSV header and one row per day");
                var fields = lines[2].Split(',');
                Assert(fields.Length == 5 && fields[1] == "0.033333" && fields[2] == "0.083333" && fields[3] == "0.050000", "CSV decimal hours and excluded-time math are culture independent");
                today.ProductiveSeconds = 180; today.TrackedSeconds = 360;
                CsvLog.Upsert(path, new[] { today }, timestamp.AddMinutes(1));
                lines = File.ReadAllLines(path);
                Assert(lines.Length == 3 && lines[1].StartsWith("2026-11-23,1.000000,1.500000,0.500000,"), "CSV updates preserve historical rows");
                Assert(lines[2].StartsWith("2026-11-24,0.050000,0.100000,0.050000,"), "CSV updates replace today's row without duplicating it");
                string before = File.ReadAllText(path);
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool failed = false;
                    try { CsvLog.Upsert(path, new[] { today }, timestamp); } catch (IOException) { failed = true; }
                    Assert(failed, "Locked CSV reports a failed save");
                    Assert(File.ReadAllText(path) == before, "Locked CSV cannot destroy existing log");
                }
                CsvLog.Upsert(path, new[] { today }, timestamp);
                Assert(File.ReadAllLines(path).Length == 3, "CSV save retries after lock is released");
                File.WriteAllText(path, "unrecognized header\nkeep this data");
                bool rejected = false;
                try { CsvLog.Upsert(path, new[] { today }, timestamp); } catch (InvalidDataException) { rejected = true; }
                Assert(rejected && File.ReadAllText(path).Contains("keep this data"), "Malformed CSV is preserved");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = originalCulture;
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
        }
        private static void TestProductivity()
        {
            var day = new DateTime(2026, 11, 24);
            var tracker = new ActivityState(0, day);
            tracker.Advance(119, day.AddHours(9).AddSeconds(119));
            Equal(tracker.ProductiveSeconds, 119, "Grace counts immediately");
            tracker.Advance(120, day.AddHours(9).AddSeconds(120));
            tracker.Advance(300, day.AddHours(9).AddSeconds(300));
            Equal(tracker.ProductiveSeconds, 120, "Five minute gap counts only two minutes");
            Equal(tracker.TrackedSeconds - tracker.ProductiveSeconds, 180, "Five minute gap excludes three minutes");
            tracker.Observe(false, 0, 301, day.AddHours(9).AddSeconds(301));
            tracker.Advance(360, day.AddHours(9).AddSeconds(360));
            Equal(tracker.ProductiveSeconds, 120, "Cursor motion cannot resume productive time");
            tracker.Observe(true, 0, 360, day.AddHours(9).AddSeconds(360));
            tracker.Advance(390, day.AddHours(9).AddSeconds(390));
            Equal(tracker.ProductiveSeconds, 150, "Keyboard resumes productive time without backfilling idle");

            tracker = new ActivityState(0, day);
            tracker.Observe(true, 0, 600, day.AddHours(9).AddSeconds(600));
            tracker.Observe(false, 1, 660, day.AddHours(9).AddSeconds(660));
            tracker.Advance(690, day.AddHours(9).AddSeconds(690));
            Equal(tracker.ProductiveSeconds, 210, "Input settles a long gap even without timer ticks");
            Equal(tracker.TrackedSeconds, 690, "No elapsed time lost between inputs");
            tracker = new ActivityState(0, day);
            for (int i = 60; i <= 600; i += 60) tracker.Observe(true, 0, i, day.AddHours(9).AddSeconds(i));
            Equal(tracker.ProductiveSeconds, 600, "Continuous activity counts all elapsed time");
            tracker.Advance(600, day.AddHours(9).AddSeconds(600));
            Equal(tracker.ProductiveSeconds, 600, "Repeated refresh cannot double count");

            tracker = new ActivityState(0, day);
            tracker.Advance(90, day.AddDays(1).AddSeconds(60)); // Started 30 seconds before midnight.
            Equal(tracker.ProductiveSeconds, 60, "Grace spanning midnight credits only today's portion");
            Equal(tracker.TrackedSeconds, 60, "Tracked time splits at midnight");
            tracker.Advance(200, day.AddDays(1).AddSeconds(170));
            Equal(tracker.ProductiveSeconds, 90, "Midnight does not grant a fresh grace period");
            Assert(tracker.CompletedDays.Count == 1 && tracker.CompletedDays[0].Day == "2026-11-24", "Midnight queues yesterday for CSV logging");
            Equal(tracker.CompletedDays[0].ProductiveSeconds, 30, "Yesterday retains its exact pre-midnight portion");
            tracker = new ActivityState(0, day);
            tracker.Advance(176400, day.AddDays(2).AddHours(1));
            Assert(tracker.CompletedDays.Count == 2, "Multi-day absence preserves each completed date");
            Equal(tracker.CompletedDays[0].TrackedSeconds, 86400, "First completed day remains separate");
            Equal(tracker.CompletedDays[1].TrackedSeconds, 86400, "Second completed day remains separate");
            Equal(tracker.CompletedDays[1].ProductiveSeconds, 0, "No productive time is invented for absent days");
            tracker = new ActivityState(0, day);
            tracker.Advance(90000, day.AddDays(1).AddHours(1));
            Equal(tracker.ProductiveSeconds, 0, "Long absence across midnight gives no new productive time");
            Equal(tracker.TrackedSeconds, 3600, "Long absence tracks only current day");
            tracker = new ActivityState(1000, day);
            tracker.Restore(new DailyTotals { Day = "2026-11-24", ProductiveSeconds = 600, TrackedSeconds = 900 });
            tracker.Advance(1010, day.AddHours(10));
            Equal(tracker.ProductiveSeconds, 610, "Restart preserves productive total and excludes app downtime");
            tracker.Restore(new DailyTotals { Day = "2026-11-23", ProductiveSeconds = 5000, TrackedSeconds = 6000 });
            Equal(tracker.ProductiveSeconds, 610, "Yesterday's file does not overwrite today");
            tracker.Skip(2000, day.AddHours(10));
            Equal(tracker.TrackedSeconds, 910, "Unavailable monitoring is not counted");
            Assert(IdleClock.Hours(3661) == "01:01:01", "Productive hours display");
        }
        public static int Run()
        {
            try
            {
                TestProductivity();
                TestTrackingControls();
                TestCsv();
                SoftwareTrackingTests.Run();
                var activity = new ActivityState(0);
                activity.Observe(false, 0, 119);
                Assert(activity.SecondsSince(120) == 120, "Cursor movement must not reset inactivity");
                foreach (ushort flag in new ushort[] { 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048 })
                {
                    activity.Observe(false, flag, 120);
                    Assert(activity.SecondsSince(121) == 1, "Mouse button or wheel must reset inactivity");
                    activity = new ActivityState(0);
                }
                activity.Observe(true, 0, 120);
                Assert(activity.SecondsSince(121) == 1, "Keyboard input must reset inactivity");
                Assert(!ActivityMonitor.CountsMouseMessage(0x200), "Native mouse movement must be ignored");
                foreach (int message in new[] { 0x201, 0x202, 0x204, 0x205, 0x207, 0x208, 0x20a, 0x20b, 0x20c, 0x20e })
                    Assert(ActivityMonitor.CountsMouseMessage(message), "Native button/wheel message must count");
                Assert(IdleClock.Format(120) == "02:00", "Minute format");
                Assert(IdleClock.Format(3661) == "1:01:01", "Hour format");
                var state = new AlertState();
                Assert(!state.Update(119.9, 120, 0, false), "Early alert");
                Assert(state.Update(120, 120, 0, false), "Boundary alert");
                Assert(!state.Update(180, 120, 0, false), "Duplicate alert");
                Assert(!state.Update(0, 120, 0, false), "Input reset");
                Assert(state.Update(120, 120, 30, false), "Rearmed alert");
                Assert(!state.Update(149, 120, 30, false), "Early repeat");
                Assert(state.Update(150, 120, 30, false), "Repeated alert");
                Assert(!state.Update(200, 120, 30, true), "Paused sound");
                Assert(state.Update(201, 120, 30, false), "Resume while idle");
                var settings = new Settings { ThresholdSeconds = -1, RepeatSeconds = 2, OpacityPercent = 200 };
                settings.Normalize(); Assert(settings.ThresholdSeconds == 5 && settings.RepeatSeconds == 10 && settings.OpacityPercent == 100, "Settings validation");
                var dir = Path.Combine(Path.GetTempPath(), "ProHanceVisualizer-test-" + Guid.NewGuid().ToString("N"));
                var path = Path.Combine(dir, "settings.json");
                try
                {
                    settings.Save(path); var loaded = Settings.Load(path);
                    Assert(loaded.ThresholdSeconds == 5 && loaded.Sound && loaded.AlwaysOnTop, "Settings roundtrip");
                    loaded.ThresholdSeconds = 120; loaded.Save(path);
                    Assert(Settings.Load(path).ThresholdSeconds == 120, "Atomic settings update");
                    File.WriteAllText(path, "broken"); bool rejected = false;
                    try { Settings.Load(path); } catch { rejected = true; }
                    Assert(rejected, "Corrupt settings detection");
                    var totalsPath = Path.Combine(dir, "daily-totals.json");
                    try
                    {
                        new DailyTotals { Day = "2026-11-24", ProductiveSeconds = 120.5, TrackedSeconds = 300 }.Save(totalsPath);
                        Equal(DailyTotals.Load(totalsPath).ProductiveSeconds, 120.5, "Daily totals persistence");
                        new DailyTotals { Day = "2026-11-24", ProductiveSeconds = 180, TrackedSeconds = 360 }.Save(totalsPath);
                        Equal(DailyTotals.Load(totalsPath).TrackedSeconds, 360, "Daily totals atomic update");
                        File.WriteAllText(totalsPath, "{\"Day\":\"2026-11-24\",\"ProductiveSeconds\":400,\"TrackedSeconds\":300}");
                        rejected = false; try { DailyTotals.Load(totalsPath); } catch { rejected = true; }
                        Assert(rejected, "Reject impossible productive totals");
                    }
                    finally { if (File.Exists(totalsPath)) File.Delete(totalsPath); }
                }
                finally { if (File.Exists(path)) File.Delete(path); if (Directory.Exists(dir)) Directory.Delete(dir); }
                var monitor = new ActivityMonitor(); monitor.Register();
                Assert(monitor.Available && monitor.Seconds >= 0, "Background input hook registration");
                monitor.Unregister(); Assert(!monitor.Available, "Input hook cleanup");
                return 0;
            }
            catch (Exception e) { File.WriteAllText("self-test-failure.log", e.ToString()); return 1; }
        }
    }
}
