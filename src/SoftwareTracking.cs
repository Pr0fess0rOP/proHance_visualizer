using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ProHanceVisualizer
{
    public sealed class ForegroundSoftware
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        private uint previousProcess;
        private string previousName;
        public string Read()
        {
            uint id;
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out id) == 0 || id == 0) return "Unavailable";
            if (id == previousProcess && previousName != null) return previousName;
            try
            {
                using (var process = Process.GetProcessById((int)id))
                {
                    string name = process.ProcessName;
                    previousName = SoftwareLog.SafeName(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe");
                    previousProcess = id;
                    return previousName;
                }
            }
            catch { return "Unavailable"; }
        }
    }

    public sealed class SoftwareTotal
    {
        public string Day, Application, UpdatedAt;
        public double ProductiveSeconds, TrackedSeconds;
    }

    public sealed class SoftwareLog
    {
        public const string Header = "Date,Application,ProductiveHours,TrackedHours,ExcludedHours,UpdatedAt";
        private readonly SortedDictionary<string, SoftwareTotal> rows = new SortedDictionary<string, SoftwareTotal>(StringComparer.Ordinal);
        private readonly string path;
        private bool loadFailed;
        public string CurrentApplication = "Unavailable";
        public static string DefaultPath { get { return Path.Combine(Path.GetDirectoryName(CsvLog.DefaultPath), "software-hours.csv"); } }
        public IEnumerable<SoftwareTotal> Rows { get { return rows.Values; } }
        public bool LoadFailed { get { return loadFailed; } }
        public SoftwareLog(string file)
        {
            path = file;
            try { Load(); }
            catch { rows.Clear(); loadFailed = true; }
        }
        public static string SafeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Unavailable";
            // Keep a process filename from being interpreted as an Excel formula.
            if ("=+-@\t\r\n".IndexOf(name[0]) >= 0) return "'" + name;
            return name;
        }
        private static string Key(string day, string app) { return day + "\t" + app; }
        public void Add(DateTime day, double productive, double tracked)
        { Add(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), CurrentApplication, productive, tracked); }
        private void Add(string day, string app, double productive, double tracked)
        {
            if (tracked <= 0) return;
            app = SafeName(app);
            string key = Key(day, app); SoftwareTotal row;
            if (!rows.TryGetValue(key, out row))
            {
                row = new SoftwareTotal { Day = day, Application = app }; rows.Add(key, row);
            }
            row.ProductiveSeconds += productive; row.TrackedSeconds += tracked;
            row.UpdatedAt = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture);
        }
        public void Reconcile(DailyTotals total)
        {
            if (string.IsNullOrEmpty(total.Day)) return;
            double tracked = 0, productive = 0;
            foreach (var row in rows.Values)
                if (row.Day == total.Day) { tracked += row.TrackedSeconds; productive += row.ProductiveSeconds; }
            double missingTracked = Math.Max(0, total.TrackedSeconds - tracked);
            double missingProductive = Math.Max(0, Math.Min(missingTracked, total.ProductiveSeconds - productive));
            if (missingTracked > 0.1) Add(total.Day, "Unattributed", missingProductive, missingTracked);
        }
        private static string Quote(string value)
        { return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\""; }
        private static string[] Parse(string line)
        {
            var fields = new List<string>(); var field = new StringBuilder();
            bool quoted = false, ended = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c != '"') field.Append(c);
                    else if (i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
                    else { quoted = false; ended = true; }
                }
                else if (c == ',') { fields.Add(field.ToString()); field.Clear(); ended = false; }
                else if (c == '"' && field.Length == 0 && !ended) quoted = true;
                else if (c == '"' || ended) throw new InvalidDataException("Malformed software CSV quoting.");
                else field.Append(c);
            }
            if (quoted) throw new InvalidDataException("Unclosed software CSV field.");
            fields.Add(field.ToString()); return fields.ToArray();
        }
        private void Load()
        {
            if (!File.Exists(path)) return;
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0 || lines[0] != Header) throw new InvalidDataException("Unexpected software CSV header.");
            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var fields = Parse(lines[i]); DateTime day; double productive, tracked, excluded; DateTimeOffset updated;
                if (fields.Length != 6 || !DateTime.TryParseExact(fields[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                    || string.IsNullOrWhiteSpace(fields[1]) || !DateTimeOffset.TryParse(fields[5], CultureInfo.InvariantCulture, DateTimeStyles.None, out updated))
                    throw new InvalidDataException("Invalid software CSV row.");
                productive = Number(fields[2]); tracked = Number(fields[3]); excluded = Number(fields[4]);
                if (productive > tracked + 0.000002 || Math.Abs(tracked - productive - excluded) > 0.000002)
                    throw new InvalidDataException("Software hours do not reconcile.");
                string app = SafeName(fields[1]);
                rows.Add(Key(fields[0], app), new SoftwareTotal { Day = fields[0], Application = app,
                    ProductiveSeconds = productive * 3600, TrackedSeconds = tracked * 3600, UpdatedAt = fields[5] });
            }
        }
        private static double Number(string text)
        {
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || double.IsNaN(value) || double.IsInfinity(value) || value < 0)
                throw new InvalidDataException("Invalid software hours.");
            return value;
        }
        public void Save()
        {
            if (loadFailed) throw new InvalidDataException("Existing software CSV could not be loaded and was preserved. Repair it and restart the app.");
            var output = new List<string> { Header };
            foreach (var row in rows.Values)
                output.Add(string.Join(",", new[] { row.Day, Quote(row.Application),
                    (row.ProductiveSeconds / 3600).ToString("F6", CultureInfo.InvariantCulture),
                    (row.TrackedSeconds / 3600).ToString("F6", CultureInfo.InvariantCulture),
                    (Math.Max(0, row.TrackedSeconds - row.ProductiveSeconds) / 3600).ToString("F6", CultureInfo.InvariantCulture), row.UpdatedAt }));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllLines(path + ".tmp", output, new UTF8Encoding(true));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }
    }

    internal static class SoftwareTrackingTests
    {
        private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        private static SoftwareTotal Find(SoftwareLog log, string day, string app)
        {
            foreach (var row in log.Rows) if (row.Day == day && row.Application == app) return row;
            throw new Exception("Missing software row: " + day + " / " + app);
        }
        public static void Run()
        {
            var directory = Path.Combine(Path.GetTempPath(), "ProHanceSoftware-test-" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(directory, "software.csv");
            var day = new DateTime(2026, 11, 24);
            try
            {
                var log = new SoftwareLog(path);
                var state = new ActivityState(0, day); state.Accounted += log.Add;
                log.CurrentApplication = "editor.exe";
                state.Advance(60, day.AddHours(9).AddSeconds(60));
                log.CurrentApplication = "browser.exe";
                state.Advance(180, day.AddHours(9).AddSeconds(180));
                state.Observe(true, 0, 180, day.AddHours(9).AddSeconds(180));
                state.Advance(210, day.AddHours(9).AddSeconds(210));
                var editor = Find(log, "2026-11-24", "editor.exe");
                var browser = Find(log, "2026-11-24", "browser.exe");
                Check(editor.ProductiveSeconds == 60 && editor.TrackedSeconds == 60, "Foreground app A attribution");
                Check(browser.ProductiveSeconds == 90 && browser.TrackedSeconds == 150, "Foreground app B excludes inactivity without changing global grace");
                Check(editor.ProductiveSeconds + browser.ProductiveSeconds == state.ProductiveSeconds, "Software productive sum matches total");
                Check(editor.TrackedSeconds + browser.TrackedSeconds == state.TrackedSeconds, "Software tracked sum matches total");
                log.CurrentApplication = "name,with\"quotes.exe";
                state.Advance(220, day.AddHours(9).AddSeconds(220));
                log.Save();
                var restored = new SoftwareLog(path);
                Check(!restored.LoadFailed, "Software CSV reload");
                Check(Math.Abs(Find(restored, "2026-11-24", "name,with\"quotes.exe").TrackedSeconds - 10) < 0.005, "Software CSV quoting and duration round trip");
                restored.Reconcile(new DailyTotals { Day = "2026-11-24", ProductiveSeconds = 500, TrackedSeconds = 800 });
                var unknown = Find(restored, "2026-11-24", "Unattributed");
                Check(Math.Abs(unknown.TrackedSeconds - 580) < 0.01 && Math.Abs(unknown.ProductiveSeconds - 340) < 0.01, "Previous hours are unattributed instead of assigned to current app");
                double beforeReconcile = unknown.TrackedSeconds;
                restored.Reconcile(new DailyTotals { Day = "2026-11-24", ProductiveSeconds = 500, TrackedSeconds = 800 });
                Check(unknown.TrackedSeconds == beforeReconcile, "Restart reconciliation cannot duplicate prior hours");
                restored.Save(); string before = File.ReadAllText(path);
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool failed = false; try { restored.Save(); } catch (IOException) { failed = true; }
                    Check(failed && File.ReadAllText(path) == before, "Locked software CSV preserves history");
                }
                restored.Save();
                var midnightLog = new SoftwareLog(path); var midnight = new ActivityState(0, day);
                midnight.Accounted += midnightLog.Add; midnightLog.CurrentApplication = "overnight.exe";
                midnight.Advance(90, day.AddDays(1).AddSeconds(60));
                Check(Find(midnightLog, "2026-11-24", "overnight.exe").TrackedSeconds == 30, "Software time splits before midnight");
                Check(Find(midnightLog, "2026-11-25", "overnight.exe").TrackedSeconds == 60, "Software time splits after midnight");
                Check(SoftwareLog.SafeName("=formula.exe").StartsWith("'="), "Software names remain text in Excel");
                File.WriteAllText(path, "unexpected header\nkeep this history");
                var invalid = new SoftwareLog(path); bool rejected = false;
                try { invalid.Save(); } catch (InvalidDataException) { rejected = true; }
                Check(invalid.LoadFailed && rejected && File.ReadAllText(path).Contains("keep this history"), "Malformed software logs are never overwritten");
                Check(!string.IsNullOrWhiteSpace(new ForegroundSoftware().Read()), "Foreground lookup handles unavailable windows");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
        }
    }
}
