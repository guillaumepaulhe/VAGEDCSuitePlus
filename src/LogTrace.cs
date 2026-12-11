using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace VAGSuite
{
    /// <summary>What the log viewer shows, for the map viewers to trace logs on their tables:
    /// the open logs, the cursor and the time range (the selection, or the visible range).
    /// Times are graph times (log time + log offset).</summary>
    public static class LogTrace
    {
        static readonly List<LogFile> logs = new List<LogFile>();
        public static IList<LogFile> Logs { get { return logs; } }
        public static double Cursor = double.NaN;
        public static double RangeStart, RangeEnd;

        /// <summary>Raised when the logs, the cursor, the range or Enabled change.</summary>
        public static event EventHandler Changed;

        const string KeyPath = @"Software\VAGEDCSuitePlus\LogTrace";
        static int enabled = -1;   // -1: not read yet

        /// <summary>Global switch of the trace on every map viewer (log viewer toolbar "Map trace",
        /// or the Log trace menu of a map viewer); remembered in the registry, on by default.</summary>
        public static bool Enabled
        {
            get
            {
                if (enabled < 0)
                {
                    enabled = 1;
                    try
                    {
                        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                            if (k != null) enabled = (int)k.GetValue("Enabled", 1) != 0 ? 1 : 0;
                    }
                    catch (Exception) { }
                }
                return enabled != 0;
            }
            set
            {
                if (value == Enabled) return;
                enabled = value ? 1 : 0;
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue("Enabled", enabled);
                }
                catch (Exception) { }
                if (Changed != null) Changed(null, EventArgs.Empty);
            }
        }

        /// <summary>Channel chosen by hand for an axis name (this session); missing = automatic.</summary>
        public static readonly Dictionary<string, string> AxisChannel = new Dictionary<string, string>();
        public const string NoChannel = "(none)";

        public static void Publish(IList<LogFile> current, double cursor, double t0, double t1)
        {
            logs.Clear();
            logs.AddRange(current);
            Cursor = cursor;
            RangeStart = t0;
            RangeEnd = t1;
            if (Changed != null) Changed(null, EventArgs.Empty);
        }

        /// <summary>The channel of a log that matches a map axis, by hand or by its name.</summary>
        public static LogChannel ChannelFor(LogFile log, string axisName, string axisUnits)
        {
            string chosen;
            if (AxisChannel.TryGetValue(axisName ?? "", out chosen))
            {
                if (chosen == NoChannel) return null;
                foreach (LogChannel c in log.Channels) if (c.Name == chosen) return c;
                return null;
            }
            return AutoChannel(log, axisName, axisUnits);
        }

        static bool Has(string s, params string[] words)
        {
            foreach (string w in words) if (s.Contains(w)) return true;
            return false;
        }

        /// <summary>Guesses the channel from the axis name: engine speed, injected quantity,
        /// pressure, temperature, air mass, vehicle speed; else the most shared words.</summary>
        public static LogChannel AutoChannel(LogFile log, string axisName, string axisUnits)
        {
            string a = ((axisName ?? "") + " " + (axisUnits ?? "")).ToLowerInvariant();
            if (a.Trim().Length == 0) return null;
            LogChannel best = null;
            int bestScore = 0;
            foreach (LogChannel c in log.Channels)
            {
                string n = c.Name.ToLowerInvariant();
                string u = c.Unit.ToLowerInvariant();
                int score = 0;
                if (Has(a, "rpm", "engine speed", "/min"))
                {
                    if (u == "/min" || u == "rpm") score = 10;
                    if (Has(n, "engine speed", "rpm")) score += 5;
                }
                else if (Has(a, "mg/h", "maf", "air mass", "airmass", "airflow", "air flow"))
                {
                    // before the quantity: "Airflow mg/stroke" (IQ by MAF limiter) is an air mass, not an IQ.
                    // Only an air mass channel fits (never the injected quantity nor the intake air temperature).
                    bool air = Has(n, "air mass", "airmass", "air flow", "airflow", "maf");
                    if (air && Has(u, "mg/h", "mg/str", "mg/st", "mg/hub")) score = 10;
                    if (score > 0 && Has(n, "actual")) score += 2;
                }
                else if (Has(a, "mg/st", "quantity", "iq ", "iq(", " iq") || a.StartsWith("iq"))
                {
                    if (Has(u, "mg/str", "mg/st", "mg/hub")) score = 10;
                    if (Has(n, "quant", "qty")) score += 5;
                    if (Has(n, "limit")) score -= 3;
                }
                else if (Has(a, "mbar", "boost", "pressure", "press"))
                {
                    if (u == "mbar" || u == "hpa") score = 10;
                    if (score > 0 && Has(a, "atmos", "ambient") == Has(n, "atmos", "ambient")) score += 3;   // a pressure channel only
                    if (score > 0 && Has(n, "actual")) score += 2;
                }
                else if (Has(a, "°c", "temp"))
                {
                    if (u.Contains("°c") || u.Contains("degc")) score = 10;   // VCDS: °C, live logger: degC
                    if (score > 0 && (Has(a, "fuel") ? Has(n, "fuel") : Has(a, "intake", "air") ? Has(n, "intake", "air") : Has(n, "coolant"))) score += 3;   // a temperature only
                }
                else if (Has(a, "km/h", "vehicle speed"))
                {
                    if (u == "km/h") score = 10;
                }
                else
                {
                    foreach (string w in a.Split(new char[] { ' ', '(', ')', '.', '/' }, StringSplitOptions.RemoveEmptyEntries))
                        if (w.Length > 2 && n.Contains(w)) score += 2;
                }
                if (score > bestScore) { bestScore = score; best = c; }
            }
            return best;
        }
    }
}
