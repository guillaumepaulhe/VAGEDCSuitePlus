using System;
using System.Collections.Generic;

namespace VAGSuite
{
    /// <summary>
    /// End of injection (degrees ATDC) on an SOI map's axes, as eoi.py computes it
    /// (utils.get_actual_duration and get_eoi), with the same arithmetic:
    /// for each SOI cell the duration selector picks one or two duration maps from the SOI value,
    /// the duration is their mean at that rpm / IQ, and EOI = duration - SOI.
    /// </summary>
    public static class EoiCalculator
    {
        public const string SoiName = "Start of injection";
        public const string EoiName = "End of injection";
        const double SoiFactor = -0.023437, SoiOffset = 78;
        const double DurationFactor = 0.023437;
        const double IqFactor = 0.01;

        public class Result
        {
            public int[] Rpm;        // SOI map rows
            public double[] Iq;      // SOI map columns
            public double[][] Soi;   // [rpm][iq], degrees BTDC
            public double[][] Duration;
            public double[][] Eoi;   // degrees ATDC
        }

        /// <summary>SOI maps of the file ordered by codeblock, then address.</summary>
        public static List<SymbolHelper> SoiMaps(SymbolCollection symbols)
        {
            List<SymbolHelper> maps = new List<SymbolHelper>();
            foreach (SymbolHelper sh in symbols) if (sh.Varname.StartsWith(SoiName)) maps.Add(sh);
            maps.Sort(delegate(SymbolHelper a, SymbolHelper b)
            {
                int c = a.CodeBlock.CompareTo(b.CodeBlock);
                return c != 0 ? c : a.Flash_start_address.CompareTo(b.Flash_start_address);
            });
            return maps;
        }

        /// <summary>The default SOI map: 90 degC in the given codeblock, else in the first
        /// manual codeblock, else the first 90 degC map.</summary>
        public static SymbolHelper DefaultSoi(List<SymbolHelper> maps, int codeBlock)
        {
            foreach (SymbolHelper sh in maps)
                if (sh.CodeBlock == codeBlock && sh.Varname.Contains(" 90 ")) return sh;
            return DefaultSoi(maps);
        }

        /// <summary>The default SOI map: 90 degC, in the first manual codeblock if there is one.</summary>
        public static SymbolHelper DefaultSoi(List<SymbolHelper> maps)
        {
            SymbolHelper first90 = null;
            foreach (SymbolHelper sh in maps)
            {
                if (!sh.Varname.Contains(" 90 ")) continue;
                if (sh.Varname.Contains("manual")) return sh;
                if (first90 == null) first90 = sh;
            }
            if (first90 != null) return first90;
            return maps.Count > 0 ? maps[maps.Count - 1] : null;
        }

        /// <summary>The EOI map's name for an SOI map: "Start of injection (SOI) 90 °C [...]"
        /// becomes "End of injection (EOI) 90 °C [...]".</summary>
        public static string EoiMapName(SymbolHelper soi)
        {
            string name = soi.Varname;
            if (name.StartsWith(SoiName + " (SOI)")) return EoiName + " (EOI)" + name.Substring((SoiName + " (SOI)").Length);
            if (name.StartsWith(SoiName)) return EoiName + name.Substring(SoiName.Length);
            return EoiName + " (" + name + ")";
        }

        public static Result Compute(byte[] file, SymbolCollection symbols, SymbolHelper soi)
        {
            int cb = soi.CodeBlock;
            Result r = new Result();
            int[] rpmRaw = Axis(file, soi.X_axis_address);
            int[] iqRaw = Axis(file, soi.Y_axis_address);
            r.Rpm = rpmRaw;
            r.Iq = new double[iqRaw.Length];
            for (int j = 0; j < iqRaw.Length; j++) r.Iq[j] = iqRaw[j] * IqFactor;
            r.Soi = new double[rpmRaw.Length][];
            for (int i = 0; i < rpmRaw.Length; i++)
            {
                r.Soi[i] = new double[iqRaw.Length];
                for (int j = 0; j < iqRaw.Length; j++)
                    r.Soi[i][j] = Int16(file, (int)soi.Flash_start_address + 2 * (i * iqRaw.Length + j)) * SoiFactor + SoiOffset;
            }

            // Selector: SOI breakpoints (descending) -> duration map index.
            SymbolHelper sel = Selector(symbols, cb);
            int[] selRaw = Axis(file, sel.X_axis_address);
            double[] selX = new double[selRaw.Length];
            int[] selMap = new int[selRaw.Length];
            for (int k = 0; k < selRaw.Length; k++)
            {
                selX[k] = Math.Round(selRaw[k] * SoiFactor + SoiOffset, 2, MidpointRounding.ToEven);
                selMap[k] = (int)Math.Round(Int16(file, (int)sel.Flash_start_address + 2 * k) / 256.0);
            }

            List<Duration> durations = Durations(file, symbols, cb);

            r.Duration = new double[rpmRaw.Length][];
            r.Eoi = new double[rpmRaw.Length][];
            for (int i = 0; i < rpmRaw.Length; i++)
            {
                r.Duration[i] = new double[iqRaw.Length];
                r.Eoi[i] = new double[iqRaw.Length];
                for (int j = 0; j < iqRaw.Length; j++)
                {
                    double s = r.Soi[i][j];
                    int one, other;
                    SelectDuration(s, selX, selMap, out one, out other);
                    if (one >= durations.Count || other >= durations.Count)
                        throw new ArgumentException("the selector points to duration map " + Math.Max(one, other) + " but there are " + durations.Count);
                    double d = (durations[one].At(rpmRaw[i], r.Iq[j]) + durations[other].At(rpmRaw[i], r.Iq[j])) / 2;
                    r.Duration[i][j] = d;
                    r.Eoi[i][j] = -s + d;
                }
            }
            return r;
        }

        static SymbolHelper Selector(SymbolCollection symbols, int cb)
        {
            List<SymbolHelper> named = new List<SymbolHelper>();
            foreach (SymbolHelper sh in symbols) if (sh.CodeBlock == cb && sh.Varname.Contains("Selector for")) named.Add(sh);
            if (named.Count > 0)
            {
                named.Sort(delegate(SymbolHelper a, SymbolHelper b) { return string.CompareOrdinal(a.Varname, b.Varname); });
                return named[0];
            }
            foreach (SymbolHelper sh in symbols)
                if (sh.CodeBlock == cb && sh.X_axis_length == 6 && sh.Y_axis_length == 1 && sh.YaxisUnits == "Grad KW") return sh;
            throw new ArgumentException("no duration selector found in codeblock " + cb);
        }

        // utils.select_duration_at
        static void SelectDuration(double soi, double[] x, int[] line, out int one, out int other)
        {
            int n = x.Length;
            if (soi > x[0]) { one = other = line[0]; return; }
            if (soi < x[n - 1]) { one = other = line[n - 1]; return; }
            for (int i = 1; i < n; i++)
                if (soi > x[i]) { one = line[i - 1]; other = line[i]; return; }
            one = other = line[n - 1]; // soi equal to the last breakpoint (eoi.py fails there)
        }

        class Duration
        {
            public double[] Iq;      // grid axis 0
            public double[] Rpm;     // grid axis 1
            public double[][] Z;     // [iq][rpm]

            /// <summary>Map.at(rpm, iq): scipy linear on (IQ, rpm), nearest outside.</summary>
            public double At(double rpm, double iq) { return GridNN(Iq, Rpm, Z, iq, rpm); }
        }

        static List<Duration> Durations(byte[] file, SymbolCollection symbols, int cb)
        {
            List<SymbolHelper> maps = new List<SymbolHelper>();
            foreach (SymbolHelper sh in symbols) if (sh.CodeBlock == cb && sh.Varname.Contains(DurationExtrapolator.MapName)) maps.Add(sh);
            maps.Sort(delegate(SymbolHelper a, SymbolHelper b) { return string.CompareOrdinal(a.Varname, b.Varname); });
            List<Duration> list = new List<Duration>();
            foreach (SymbolHelper sh in maps)
            {
                int[] iq = Axis(file, sh.X_axis_address);
                int[] rpm = Axis(file, sh.Y_axis_address);
                Duration d = new Duration();
                d.Iq = new double[iq.Length];
                for (int i = 0; i < iq.Length; i++) d.Iq[i] = iq[i] * IqFactor;
                d.Rpm = new double[rpm.Length];
                for (int j = 0; j < rpm.Length; j++) d.Rpm[j] = rpm[j];
                d.Z = new double[iq.Length][];
                for (int i = 0; i < iq.Length; i++)
                {
                    d.Z[i] = new double[rpm.Length];
                    for (int j = 0; j < rpm.Length; j++)
                        d.Z[i][j] = Int16(file, (int)sh.Flash_start_address + 2 * (i * rpm.Length + j)) * DurationFactor;
                }
                list.Add(d);
            }
            return list;
        }

        /// <summary>RegularGridInterpolatorNNextrapol for one point on ascending or descending
        /// axes (scipy 1.11 2-D fast path, then nearest where linear is out of bounds).</summary>
        public static double GridNN(double[] gx, double[] gy, double[][] z, double p0, double p1)
        {
            bool descX = gx.Length > 1 && gx[1] < gx[0];
            bool descY = gy.Length > 1 && gy[1] < gy[0];
            double[] ax = Ascending(gx, descX), ay = Ascending(gy, descY);
            int nx = ax.Length, ny = ay.Length;
            Func<int, int, double> v = delegate(int i, int j)
            {
                i = Wrap(i, nx);
                j = Wrap(j, ny);
                if (descX) i = nx - 1 - i;
                if (descY) j = ny - 1 - j;
                return z[i][j];
            };
            if (double.IsNaN(p0) || double.IsNaN(p1)) return double.NaN;
            int i0 = -1, i1 = -1;
            double y0 = 0, y1 = 0;
            if (nx > 1) { i0 = FindInterval(ax, p0); y0 = (p0 - ax[i0]) / (ax[i0 + 1] - ax[i0]); }
            if (ny > 1) { i1 = FindInterval(ay, p1); y1 = (p1 - ay[i1]) / (ay[i1 + 1] - ay[i1]); }
            bool oob = p0 < ax[0] || p0 > ax[nx - 1] || p1 < ay[0] || p1 > ay[ny - 1];
            double linear;
            if (oob) linear = double.NaN;
            else if (ny == 1) linear = i0 >= 0 ? v(i0, 0) * (1.0 - y0) + v(i0 + 1, 0) * y0 : double.NaN;
            else if (nx == 1) linear = i1 >= 0 ? v(0, i1) * (1.0 - y1) + v(0, i1 + 1) * y1 : double.NaN;
            else
            {
                linear = 0.0;
                linear += v(i0, i1) * (1.0 - y0) * (1.0 - y1);
                linear += v(i0, i1 + 1) * (1.0 - y0) * y1;
                linear += v(i0 + 1, i1) * y0 * (1.0 - y1);
                linear += v(i0 + 1, i1 + 1) * y0 * y1;
            }
            if (!double.IsNaN(linear)) return linear;
            return v(y0 <= 0.5 ? i0 : i0 + 1, y1 <= 0.5 ? i1 : i1 + 1);
        }

        static double[] Ascending(double[] a, bool desc)
        {
            double[] c = (double[])a.Clone();
            if (desc) Array.Reverse(c);
            return c;
        }

        static int Wrap(int i, int n) { return i < 0 ? Math.Max(n + i, 0) : Math.Min(i, n - 1); }

        // The last i <= n-2 with x[i] <= v (0 below the axis, n-2 above it).
        static int FindInterval(double[] x, double v)
        {
            int n = x.Length;
            if (v < x[0]) return 0;
            if (v >= x[n - 1]) return n - 2;
            for (int i = n - 2; i >= 0; i--) if (x[i] <= v) return i;
            return 0;
        }

        static int[] Axis(byte[] file, int address)
        {
            int n = Int16(file, address - 2);
            if (n <= 0 || n > 64) throw new ArgumentException("bad axis length " + n + " at 0x" + address.ToString("X"));
            int[] a = new int[n];
            for (int i = 0; i < n; i++) a[i] = Int16(file, address + 2 * i);
            return a;
        }

        static int Int16(byte[] file, int address)
        {
            if (address < 0 || address + 1 >= file.Length)
                throw new ArgumentException("address 0x" + address.ToString("X") + " is outside the file");
            return (short)(file[address] | (file[address + 1] << 8));
        }

        /// <summary>The EOI map as MapViewerEx content: 16-bit cells, high byte first (as
        /// readdatafromfile returns them), value = raw * ViewerFactor + ViewerOffset.</summary>
        public const double ViewerFactor = 0.01, ViewerOffset = -100;

        public static byte[] ViewerContent(double[][] eoi)
        {
            int rows = eoi.Length, cols = eoi[0].Length;
            byte[] b = new byte[rows * cols * 2];
            for (int i = 0; i < rows; i++)
                for (int j = 0; j < cols; j++)
                {
                    double raw = Math.Round((eoi[i][j] - ViewerOffset) / ViewerFactor);
                    int v = (int)Math.Max(0, Math.Min(32000, raw)); // the viewer reads raw > 32000 as negative
                    b[2 * (i * cols + j)] = (byte)(v >> 8);
                    b[2 * (i * cols + j) + 1] = (byte)(v & 0xFF);
                }
            return b;
        }
    }
}
