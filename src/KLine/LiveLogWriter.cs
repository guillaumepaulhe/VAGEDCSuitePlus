// Writes live measuring blocks in the VCDS log format (.CSV), so the suite's log viewer opens them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace VAGSuite.KLine
{
    /// <summary>
    /// VCDS layout: a date line, an ECU line, an empty line, then four header rows (group, names,
    /// TIME + spec, Marker + STAMP + units) and one row per read. Each group has its own TIME
    /// column followed by its values; a row only fills the group that was read.
    /// </summary>
    public class LiveLogWriter : IDisposable
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly StreamWriter w;
        readonly Dictionary<byte, int> timeCol = new Dictionary<byte, int>();
        readonly Dictionary<byte, int> fieldCount = new Dictionary<byte, int>();
        readonly int columns;
        readonly int firstTimeCol;

        public readonly string Path;
        public int Rows;

        /// <param name="groups">Groups in column order, each once.</param>
        /// <param name="fields">A first read of every group: gives the value count and units.</param>
        public LiveLogWriter(string path, string ecu, IList<byte> groups, IDictionary<byte, List<MeasuredValue>> fields)
            : this(path, ecu, groups, fields, DateTime.Now)
        {
        }

        /// <param name="started">Date and time in the first line: when the log started.</param>
        public LiveLogWriter(string path, string ecu, IList<byte> groups, IDictionary<byte, List<MeasuredValue>> fields, DateTime started)
        {
            Path = path;
            int col = 1;                                    // column 0 is Marker
            foreach (byte g in groups)
            {
                timeCol[g] = col;
                fieldCount[g] = fields[g].Count;
                col += 1 + fields[g].Count;
            }
            columns = col;
            firstTimeCol = timeCol[groups[0]];

            w = new StreamWriter(path, false, Encoding.GetEncoding(1252));
            w.WriteLine(started.ToString("dddd,dd,MMMM,yyyy,HH:mm:ss", CultureInfo.GetCultureInfo("en-US"))
                + ",VAGEDCSuite+ live logger (KW1281)");
            w.WriteLine(Clean(ecu) + ",");
            w.WriteLine();

            string[] groupRow = Row(), names = Row(), timeRow = Row(), units = Row();
            units[0] = "Marker";
            foreach (byte g in groups)
            {
                int c = timeCol[g];
                groupRow[c] = "Group " + g.ToString("000") + ":";
                groupRow[c + 1] = "'" + g.ToString("000");
                timeRow[c] = "TIME";
                units[c] = "STAMP";
                List<MeasuredValue> f = fields[g];
                for (int i = 0; i < f.Count; i++)
                {
                    names[c + 1 + i] = f[i].Name != null ? Clean(f[i].Name) : FieldName(g, i);
                    units[c + 1 + i] = f[i].Known ? " " + Clean(f[i].Unit) : "";
                }
            }
            foreach (string[] r in new string[][] { groupRow, names, timeRow, units }) w.WriteLine(string.Join(",", r));
        }

        /// <summary>The channel name used in the log and the logger window: "001.1" = group 1, value 1.</summary>
        public static string FieldName(byte group, int index)
        {
            return group.ToString("000") + "." + (index + 1);
        }

        string[] Row()
        {
            var r = new string[columns];
            for (int i = 0; i < r.Length; i++) r[i] = "";
            return r;
        }

        static string Clean(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s ?? "") sb.Append(ch < 0x20 || ch == ',' || ch == '"' ? ' ' : ch);
            return sb.ToString().Trim();
        }

        public bool HasGroup(byte g) { return timeCol.ContainsKey(g); }

        /// <param name="seconds">Time of the read since the start of the log.</param>
        public void Write(byte group, double seconds, List<MeasuredValue> values, string marker)
        {
            int c;
            if (!timeCol.TryGetValue(group, out c)) return;
            string[] r = Row();
            r[c] = seconds.ToString("0.00", Inv);
            if (!string.IsNullOrEmpty(marker))
            {
                r[0] = Clean(marker);
                // the log viewer takes a marker's time from the first TIME column, as in VCDS logs
                r[firstTimeCol] = r[c];
            }
            int n = Math.Min(values.Count, fieldCount[group]);
            for (int i = 0; i < n; i++)
            {
                MeasuredValue v = values[i];
                r[c + 1 + i] = v.Known ? Math.Round(v.Value, 3).ToString(Inv) : "";
            }
            w.WriteLine(string.Join(",", r));
            Rows++;
        }

        public void Dispose()
        {
            try { w.Close(); } catch { }
        }
    }
}
