using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace VAGSuite
{
    /// <summary>Gauge range and alert limits of a dashboard tile taken from the open file's maps (NaN = none).</summary>
    public class MapLimit
    {
        public double GaugeLo = double.NaN, GaugeHi = double.NaN;
        public double AmberHi = double.NaN, RedHi = double.NaN;       // on the value (actual for a pair)
        public string Source = "";                                     // "SVBL Boost limiter 2450 mbar, ..."
    }

    /// <summary>
    /// Reads, in the tuning codeblock of the file open in the suite, the maps that bound the live values:
    /// boost (Boost limit map max = amber, SVBL = red), IQ (Driver wish max), SOI, N75 and injector duration
    /// (min / max of their maps), engine speed (last rpm of the Torque limiter axis). Values are raw 16-bit
    /// signed words x Correction + Offset, as the map viewer shows them.
    /// </summary>
    public static class DashMapLimits
    {
        public static string FileName
        {
            get { return Tools.Instance.m_currentfile == null ? "" : Path.GetFileName(Tools.Instance.m_currentfile); }
        }

        /// <summary>Limits per channel key ("g11.3"); empty when no file is open.</summary>
        public static Dictionary<string, MapLimit> Read()
        {
            var r = new Dictionary<string, MapLimit>();
            string file = Tools.Instance.m_currentfile;
            if (string.IsNullOrEmpty(file) || !File.Exists(file) || Tools.Instance.m_symbols == null) return r;
            int cb;
            try { cb = TuningCodeBlock.ForFile(file, Tools.Instance.codeBlockList); }
            catch (Exception) { return r; }

            double mn, mx;
            string name;

            // boost: amber at the boost limiter map's max, red at SVBL (overboost cut-off)
            MapLimit boost = new MapLimit();
            double svbl = double.NaN, limitMax = double.NaN, targetMax = double.NaN;
            if (Range(cb, "SVBL", out mn, out mx, out name)) { svbl = mx; Add(boost, name, mx, "mbar"); }
            if (Range(cb, "Boost limit map", out mn, out mx, out name)) { limitMax = mx; Add(boost, name + " max", mx, "mbar"); }
            if (Range(cb, "Boost target map", out mn, out mx, out name)) { targetMax = mx; Add(boost, name + " max", mx, "mbar"); }
            boost.AmberHi = limitMax;
            boost.RedHi = svbl;
            if (!double.IsNaN(svbl) && !double.IsNaN(limitMax) && limitMax >= svbl) boost.AmberHi = double.NaN;   // limiter at or above the cut-off: red only
            boost.GaugeHi = First(svbl, limitMax, targetMax);   // the gauge's low end stays at the default (900 mbar)
            if (boost.Source.Length > 0) r["g11.3"] = boost;

            Gauge(r, "g96.4", cb, "Driver wish", true, "mg/str");
            Gauge(r, "g4.2", cb, "Start of injection", false, "°");
            Gauge(r, "g11.4", cb, "N75 duty cycle", false, "%");
            Gauge(r, "g1.3", cb, "Injector duration", true, "°");

            // engine speed: the end of the torque limiter's rpm axis, its longest one (~20 speeds against 3 pressures).
            // Taken by length, not by label: in its SymbolHelper the axis descriptions don't go with the axis
            // addresses / lengths (X "Engine speed" points at the 3 pressures; the map viewer shows it right), and
            // the rpm axes of the driver wish / smoke limiter end on a 10000 /min filler.
            double rpm;
            if (LongestAxisMax(cb, "Torque limiter", out rpm, out name) && rpm >= 2500 && rpm <= 8000)
            {
                MapLimit l = new MapLimit();
                l.GaugeLo = 0;
                l.GaugeHi = rpm;
                Add(l, name + " rpm axis end", rpm, "/min");
                r["g1.1"] = l;
            }
            return r;
        }

        static double First(params double[] v)
        {
            foreach (double x in v) if (!double.IsNaN(x)) return x;
            return double.NaN;
        }

        static void Add(MapLimit l, string what, double v, string unit)
        {
            if (l.Source.Length > 0) l.Source += ", ";
            l.Source += what + " " + v.ToString("0.##", CultureInfo.InvariantCulture) + " " + unit;
        }

        /// <summary>Gauge on the min / max of the maps (from 0 when <paramref name="fromZero"/>).</summary>
        static void Gauge(Dictionary<string, MapLimit> r, string key, int cb, string prefix, bool fromZero, string unit)
        {
            double mn, mx;
            string name;
            if (!Range(cb, prefix, out mn, out mx, out name) || mx <= mn) return;
            MapLimit l = new MapLimit();
            l.GaugeLo = fromZero ? Math.Min(0, mn) : mn;
            l.GaugeHi = mx;
            Add(l, name + " min", mn, unit);
            Add(l, "max", mx, unit);
            r[key] = l;
        }

        /// <summary>The maps of the codeblock whose name starts with <paramref name="prefix"/> (any codeblock when none does).</summary>
        static List<SymbolHelper> Maps(int cb, string prefix)
        {
            var inBlock = new List<SymbolHelper>();
            var any = new List<SymbolHelper>();
            foreach (SymbolHelper sh in Tools.Instance.m_symbols)
            {
                if (sh.Length < 2 || sh.Flash_start_address <= 0) continue;
                if (!sh.Varname.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                any.Add(sh);
                if (sh.CodeBlock == cb) inBlock.Add(sh);
            }
            return inBlock.Count > 0 ? inBlock : any;
        }

        static bool Range(int cb, string prefix, out double min, out double max, out string name)
        {
            min = double.MaxValue; max = double.MinValue; name = "";
            foreach (SymbolHelper sh in Maps(cb, prefix))
            {
                byte[] d = Tools.Instance.readdatafromfile(Tools.Instance.m_currentfile, (int)sh.Flash_start_address, sh.Length, Tools.Instance.m_currentFileType);
                if (d == null) continue;
                double corr = sh.Correction == 0 ? 1 : sh.Correction;
                for (int i = 0; i + 1 < d.Length; i += 2)
                {
                    double v = Word(d, i) * corr + sh.Offset;
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
                if (name.Length == 0) name = Clean(sh.Varname);
            }
            return name.Length > 0 && min <= max;
        }

        /// <summary>Largest value of the longer axis of the maps named exactly <paramref name="mapName"/>.</summary>
        static bool LongestAxisMax(int cb, string mapName, out double max, out string name)
        {
            max = double.MinValue; name = "";
            foreach (SymbolHelper sh in Maps(cb, mapName))
            {
                if (!string.Equals(Clean(sh.Varname), mapName, StringComparison.OrdinalIgnoreCase)) continue;
                bool x = sh.X_axis_length >= sh.Y_axis_length;
                int addr = x ? sh.X_axis_address : sh.Y_axis_address, len = x ? sh.X_axis_length : sh.Y_axis_length;
                double corr = x ? sh.X_axis_correction : sh.Y_axis_correction, off = x ? sh.X_axis_offset : sh.Y_axis_offset;
                if (addr <= 0 || len < 4) continue;
                if (corr == 0) corr = 1;
                byte[] d = Tools.Instance.readdatafromfile(Tools.Instance.m_currentfile, addr, len * 2, Tools.Instance.m_currentFileType);
                if (d == null) continue;
                for (int i = 0; i + 1 < d.Length; i += 2) max = Math.Max(max, Word(d, i) * corr + off);
                name = Clean(sh.Varname);
            }
            return name.Length > 0 && max > double.MinValue;
        }

        /// <summary>"Boost limit map [codeblock 3, 4x4]" -> "Boost limit map".</summary>
        static string Clean(string varname)
        {
            int i = varname.IndexOf(" [");
            return (i > 0 ? varname.Substring(0, i) : varname).Trim();
        }

        /// <summary>Signed 16-bit word, high byte first (readdatafromfile already swapped EDC15's bytes).</summary>
        static int Word(byte[] d, int i)
        {
            int v = d[i] * 256 + d[i + 1];
            return v > 32000 ? v - 65536 : v;   // as the map viewer
        }
    }
}
