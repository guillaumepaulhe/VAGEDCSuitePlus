using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace VAGSuite
{
    /// <summary>One logged value: its samples (time in seconds, value) and how it is drawn.</summary>
    public class LogChannel
    {
        public LogFile Log;
        public string Name;
        public string Unit;
        public string Spec;          // VCDS spec range ("2850-3150"), may be empty
        public string Group;         // "A", "B", "C" or ""
        public double[] Time;
        public double[] Value;
        public double Min, Max;

        // display
        public bool Visible;
        public int Pane;
        public System.Drawing.Color Color;

        /// <summary>Value at time t (log time, before the log offset), linearly interpolated.
        /// NaN outside the samples.</summary>
        public double ValueAt(double t)
        {
            int n = Time.Length;
            if (n == 0 || t < Time[0] || t > Time[n - 1]) return double.NaN;
            int i = IndexAtOrBefore(t);
            if (i >= n - 1) return Value[n - 1];
            double t0 = Time[i], t1 = Time[i + 1];
            if (t1 <= t0) return Value[i];
            return Value[i] + (Value[i + 1] - Value[i]) * (t - t0) / (t1 - t0);
        }

        /// <summary>Index of the last sample with Time &lt;= t (0 when t is before the first).</summary>
        public int IndexAtOrBefore(double t)
        {
            int lo = 0, hi = Time.Length - 1;
            if (hi < 0) return -1;
            if (t <= Time[0]) return 0;
            if (t >= Time[hi]) return hi;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (Time[mid] <= t) lo = mid; else hi = mid;
            }
            return lo;
        }

        /// <summary>Min and max of the samples between t0 and t1 (log time). False if none.</summary>
        public bool RangeStats(double t0, double t1, out double min, out double max, out double avg)
        {
            min = double.MaxValue; max = double.MinValue; avg = 0;
            int count = 0;
            for (int i = IndexAtOrBefore(t0); i >= 0 && i < Time.Length; i++)
            {
                if (Time[i] < t0) continue;
                if (Time[i] > t1) break;
                double v = Value[i];
                if (v < min) min = v;
                if (v > max) max = v;
                avg += v;
                count++;
            }
            if (count == 0) return false;
            avg /= count;
            return true;
        }
    }

    public class LogMarker
    {
        public double Time;
        public string Text;
    }

    /// <summary>A log file: its channels and markers.</summary>
    public class LogFile
    {
        public string Path;
        public string Name;
        public string Header;        // first line: date, VCDS version
        public string Ecu;           // second line: part number, engine
        public double Offset;        // added to every time when drawn, to line logs up
        public readonly List<LogChannel> Channels = new List<LogChannel>();
        public readonly List<LogMarker> Markers = new List<LogMarker>();

        public double StartTime
        {
            get
            {
                double t = double.MaxValue;
                foreach (LogChannel c in Channels) if (c.Time.Length > 0 && c.Time[0] < t) t = c.Time[0];
                return t == double.MaxValue ? 0 : t;
            }
        }

        public double EndTime
        {
            get
            {
                double t = double.MinValue;
                foreach (LogChannel c in Channels) if (c.Time.Length > 0 && c.Time[c.Time.Length - 1] > t) t = c.Time[c.Time.Length - 1];
                return t == double.MinValue ? 0 : t;
            }
        }
    }

    /// <summary>Reads VCDS measuring-block logs (.CSV).
    /// Layout: line 1 date and version, line 2 ECU, then a header block where the row whose
    /// cells say "STAMP" gives the time columns and the units, the row above with "TIME" gives the
    /// spec ranges (classic groups) and the row above that the names. Every value column belongs to
    /// the nearest time column on its left (one per group, or one per value in Advanced mode).</summary>
    public static class VcdsLogReader
    {
        public static LogFile Read(string path)
        {
            string[] lines = File.ReadAllLines(path, Encoding.GetEncoding(1252));
            LogFile log = new LogFile();
            log.Path = path;
            log.Name = System.IO.Path.GetFileNameWithoutExtension(path);
            if (lines.Length > 0) log.Header = lines[0];
            if (lines.Length > 1) log.Ecu = lines[1].Trim(',', ' ').Replace(",,", "  ");

            char sep = DetectSeparator(lines);
            List<string[]> rows = new List<string[]>(lines.Length);
            foreach (string l in lines) rows.Add(Split(l, sep));

            // the units row: time columns say "STAMP"
            int unitsRow = -1;
            for (int r = 0; r < rows.Count && r < 40; r++)
                if (Array.IndexOf(Trimmed(rows[r]), "STAMP") >= 0) { unitsRow = r; break; }
            if (unitsRow < 1) throw new FormatException("Not a VCDS log: no TIME/STAMP header found.");

            string[] units = Trimmed(rows[unitsRow]);
            string[] timeRow = Trimmed(rows[unitsRow - 1]);
            string[] namesRow = unitsRow >= 2 ? Trimmed(rows[unitsRow - 2]) : new string[0];
            string[] groupRow = unitsRow >= 3 ? Trimmed(rows[unitsRow - 3]) : new string[0];

            // Names are in the row above TIME (classic groups); if that row is empty under the
            // values, the names are in the TIME row itself and there is no spec row.
            bool namesAbove = false;
            for (int c = 0; c < units.Length; c++)
                if (units[c] != "STAMP" && Cell(namesRow, c).Length > 0 && Cell(timeRow, c) != "TIME") { namesAbove = true; break; }

            int markerCol = Cell(units, 0).Equals("Marker", StringComparison.OrdinalIgnoreCase) ? 0 : -1;

            // columns
            List<int> valueCols = new List<int>();
            List<int> timeColOf = new List<int>();
            int maxCol = 0;
            foreach (string[] r in rows) if (r.Length > maxCol) maxCol = r.Length;
            int currentTime = -1;
            string currentGroup = "";
            for (int c = 0; c < maxCol; c++)
            {
                if (c == markerCol) continue;
                string g = Cell(groupRow, c);
                if (g.StartsWith("Group ", StringComparison.OrdinalIgnoreCase)) currentGroup = g.Substring(6).TrimEnd(':').Trim();
                if (Cell(units, c) == "STAMP") { currentTime = c; continue; }
                if (currentTime < 0) continue;
                string name = namesAbove ? Cell(namesRow, c) : Cell(timeRow, c);
                if (name.Length == 0 || name == "TIME") continue;
                LogChannel ch = new LogChannel();
                ch.Log = log;
                ch.Name = name;
                ch.Unit = GuessUnit(name, Cell(units, c).Trim());
                ch.Spec = namesAbove ? Cell(timeRow, c) : "";
                ch.Group = currentGroup;
                ch.Visible = true;
                log.Channels.Add(ch);
                valueCols.Add(c);
                timeColOf.Add(currentTime);
            }

            // data
            List<double>[] ts = new List<double>[valueCols.Count];
            List<double>[] vs = new List<double>[valueCols.Count];
            for (int i = 0; i < ts.Length; i++) { ts[i] = new List<double>(); vs[i] = new List<double>(); }
            int firstTimeCol = timeColOf.Count > 0 ? timeColOf[0] : 1;
            for (int r = unitsRow + 1; r < rows.Count; r++)
            {
                string[] row = rows[r];
                if (row.Length <= 1) continue;
                for (int i = 0; i < valueCols.Count; i++)
                {
                    double t, v;
                    if (!TryNumber(Cell(row, timeColOf[i]), sep, out t)) continue;
                    if (!TryNumber(Cell(row, valueCols[i]), sep, out v)) continue;
                    ts[i].Add(t);
                    vs[i].Add(v);
                }
                if (markerCol >= 0 && Cell(row, markerCol).Trim().Length > 0)
                {
                    double t;
                    if (TryNumber(Cell(row, firstTimeCol), sep, out t))
                    {
                        LogMarker m = new LogMarker();
                        m.Time = t;
                        m.Text = Cell(row, markerCol).Trim();
                        log.Markers.Add(m);
                    }
                }
            }
            for (int i = log.Channels.Count - 1; i >= 0; i--)
            {
                LogChannel ch = log.Channels[i];
                ch.Time = ts[i].ToArray();
                ch.Value = vs[i].ToArray();
                if (ch.Time.Length == 0) { log.Channels.RemoveAt(i); continue; }
                ch.Min = double.MaxValue; ch.Max = double.MinValue;
                foreach (double v in ch.Value) { if (v < ch.Min) ch.Min = v; if (v > ch.Max) ch.Max = v; }
            }
            if (log.Channels.Count == 0) throw new FormatException("The log has no values.");
            AddInjectedQuantity(log);
            return log;
        }

        /// <summary>Group 008 logs the driver's request and the two limiters (torque by rpm,
        /// smoke by MAF); the ECU injects the smallest, so it is added as its own channel.</summary>
        static void AddInjectedQuantity(LogFile log)
        {
            LogChannel req = null, torque = null, maf = null;
            foreach (LogChannel c in log.Channels)
            {
                string n = c.Name.ToLowerInvariant();
                if (!n.StartsWith("iq")) continue;
                if (n.Contains("driver")) req = c;
                else if (n.Contains("rpm") || n.Contains("torq")) torque = c;
                else if (n.Contains("maf")) maf = c;
            }
            if (req == null || torque == null || maf == null) return;
            LogChannel q = new LogChannel();
            q.Log = log;
            q.Name = "Injected quantity (min 008)";
            q.Unit = req.Unit;
            q.Spec = "";
            q.Group = req.Group;
            q.Visible = true;
            q.Time = (double[])req.Time.Clone();
            q.Value = new double[q.Time.Length];
            q.Min = double.MaxValue; q.Max = double.MinValue;
            for (int i = 0; i < q.Time.Length; i++)
            {
                double v = req.Value[i];
                double t = torque.ValueAt(q.Time[i]), m = maf.ValueAt(q.Time[i]);
                if (!double.IsNaN(t)) v = Math.Min(v, t);
                if (!double.IsNaN(m)) v = Math.Min(v, m);
                q.Value[i] = v;
                if (v < q.Min) q.Min = v;
                if (v > q.Max) q.Max = v;
            }
            log.Channels.Insert(log.Channels.IndexOf(maf) + 1, q);
        }

        /// <summary>VCDS leaves the unit of some values empty (the pressures of group 011 are mbar),
        /// so they couldn't share a scale.</summary>
        static string GuessUnit(string name, string unit)
        {
            if (unit.Length > 0) return unit;
            string n = name.ToLowerInvariant();
            if (n.Contains("press")) return "mbar";
            return unit;
        }

        static char DetectSeparator(string[] lines)
        {
            int commas = 0, semis = 0;
            for (int i = 0; i < lines.Length && i < 12; i++)
                foreach (char ch in lines[i]) { if (ch == ',') commas++; else if (ch == ';') semis++; }
            return semis > commas ? ';' : ',';
        }

        static string[] Split(string line, char sep)
        {
            // VCDS doesn't quote fields; handle simple quotes anyway
            if (line.IndexOf('"') < 0) return line.Split(sep);
            List<string> cells = new List<string>();
            StringBuilder sb = new StringBuilder();
            bool quoted = false;
            foreach (char ch in line)
            {
                if (ch == '"') quoted = !quoted;
                else if (ch == sep && !quoted) { cells.Add(sb.ToString()); sb.Length = 0; }
                else sb.Append(ch);
            }
            cells.Add(sb.ToString());
            return cells.ToArray();
        }

        static string[] Trimmed(string[] cells)
        {
            string[] r = new string[cells.Length];
            for (int i = 0; i < cells.Length; i++) r[i] = cells[i].Trim();
            return r;
        }

        static string Cell(string[] row, int c)
        {
            return c >= 0 && c < row.Length ? row[c] : "";
        }

        static bool TryNumber(string s, char sep, out double v)
        {
            s = s.Trim();
            if (sep == ';') s = s.Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }
    }
}
