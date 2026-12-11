using System;
using System.Collections.Generic;
using System.IO;

namespace VAGSuite
{
    /// <summary>
    /// Extends the IQ axis of the injector duration maps up to a target IQ (mg/stroke), as
    /// eoi.py -x does (extrapolate.py), computing the same values bit for bit.
    ///
    /// Each map keeps its number of breakpoints: the stock breakpoints are kept from the bottom
    /// up, the rest are re-spaced as whole numbers up to the target. Values are the stock column
    /// interpolated onto the new breakpoints; above the stock top IQ they continue from the last
    /// stock value along a least-squares line through the top FitPoints stock points.
    /// </summary>
    public static class DurationExtrapolator
    {
        public const int FitPoints = 4;
        // Stock breakpoints up to this IQ (idle and part load) are always kept.
        public const double KeepBelow = 20;
        // Duration maps 0 to 4 (in name order) are extrapolated, as with eoi.py -x.
        public const int MapCount = 5;
        public const string MapName = "Injector duration";

        const double ValueFactor = 0.023437; // raw -> degrees crank
        const double AxisFactor = 0.01;      // raw -> mg/stroke

        /// <summary>One block of bytes to write: little-endian int16 values at an address.</summary>
        public class Write
        {
            public string Name;
            public int Address;
            public short[] Raw;
        }

        /// <summary>A duration map with its stock and new IQ axis (for display).</summary>
        public class MapResult
        {
            public string Name;
            public double[] StockIq;
            public double[] NewIq;
        }

        /// <summary>The duration maps eoi.py -x extrapolates in one codeblock: those whose name
        /// contains "Injector duration", sorted by name (ordinal), the first MapCount.</summary>
        public static List<SymbolHelper> DurationMaps(SymbolCollection symbols, int codeBlock)
        {
            List<SymbolHelper> maps = new List<SymbolHelper>();
            foreach (SymbolHelper sh in symbols)
            {
                if (sh.CodeBlock == codeBlock && sh.Varname.Contains(MapName)) maps.Add(sh);
            }
            maps.Sort(delegate(SymbolHelper a, SymbolHelper b) { return string.CompareOrdinal(a.Varname, b.Varname); });
            if (maps.Count > MapCount) maps.RemoveRange(MapCount, maps.Count - MapCount);
            return maps;
        }

        /// <summary>Codeblocks that hold duration maps, in ascending order.</summary>
        public static List<int> CodeBlocks(SymbolCollection symbols)
        {
            List<int> blocks = new List<int>();
            foreach (SymbolHelper sh in symbols)
            {
                if (sh.Varname.Contains(MapName) && !blocks.Contains(sh.CodeBlock)) blocks.Add(sh.CodeBlock);
            }
            blocks.Sort();
            return blocks;
        }

        /// <summary>Everything to write to extrapolate the duration maps of these codeblocks
        /// up to target. Throws ArgumentException when it cannot be done; nothing is written.</summary>
        public static List<Write> Plan(byte[] file, SymbolCollection symbols, IList<int> codeBlocks, int target, List<MapResult> results)
        {
            List<Write> writes = new List<Write>();
            foreach (int cb in codeBlocks)
            {
                foreach (SymbolHelper sh in DurationMaps(symbols, cb))
                {
                    int nIq = ReadInt16(file, sh.X_axis_address - 2);
                    int nRpm = ReadInt16(file, sh.Y_axis_address - 2);
                    double[] iq = new double[nIq];
                    for (int i = 0; i < nIq; i++) iq[i] = ReadInt16(file, sh.X_axis_address + 2 * i) * AxisFactor;
                    // Stored IQ x rpm: one line per IQ breakpoint.
                    double[][] lines = new double[nIq][];
                    for (int i = 0; i < nIq; i++)
                    {
                        lines[i] = new double[nRpm];
                        for (int j = 0; j < nRpm; j++)
                            lines[i][j] = ReadInt16(file, (int)sh.Flash_start_address + 2 * (i * nRpm + j)) * ValueFactor;
                    }
                    double[] newIq;
                    double[][] newLines;
                    try
                    {
                        ExtrapolateMap(iq, lines, target, out newIq, out newLines);
                    }
                    catch (ArgumentException e)
                    {
                        throw new ArgumentException(sh.Varname + ": " + e.Message);
                    }
                    // As eoi.py: the values as they read back once stored, then their raw form.
                    short[] rawAxis = new short[nIq];
                    double[] storedIq = new double[nIq];
                    for (int i = 0; i < nIq; i++)
                    {
                        storedIq[i] = Math.Round(newIq[i] * 100) * AxisFactor;
                        rawAxis[i] = ToInt16(Math.Round(storedIq[i] * 100), sh.Varname + " IQ axis");
                    }
                    short[] rawLines = new short[nIq * nRpm];
                    for (int i = 0; i < nIq; i++)
                        for (int j = 0; j < nRpm; j++)
                        {
                            double stored = Math.Round(newLines[i][j] / ValueFactor) * ValueFactor;
                            rawLines[i * nRpm + j] = ToInt16(Math.Round(stored / ValueFactor), sh.Varname);
                        }
                    Write axis = new Write();
                    axis.Name = sh.Varname + " IQ axis";
                    axis.Address = sh.X_axis_address;
                    axis.Raw = rawAxis;
                    writes.Add(axis);
                    Write map = new Write();
                    map.Name = sh.Varname;
                    map.Address = (int)sh.Flash_start_address;
                    map.Raw = rawLines;
                    writes.Add(map);
                    if (results != null)
                    {
                        MapResult r = new MapResult();
                        r.Name = sh.Varname;
                        r.StockIq = iq;
                        r.NewIq = storedIq;
                        results.Add(r);
                    }
                }
            }
            if (writes.Count == 0) throw new ArgumentException("no \"" + MapName + "\" maps found");
            return writes;
        }

        /// <summary>The IQ axis of a codeblock's SOI maps (one axis shared by all of them).</summary>
        public class SoiAxisResult
        {
            public string Name;
            public double[] Stock;
            public double[] New;     // null when left as is
            public string Skipped;   // why it is left as is
            public int Maps;         // SOI maps resampled onto the new axis
        }

        /// <summary>Extends the IQ axis of the SOI maps up to the target with the same rule as the
        /// duration maps (IqAxis: stock ... 45 50 60 70 gives ... 40 50 60 70 80 for 80 mg), and
        /// resamples every SOI map on that axis: each rpm row is interpolated onto the new
        /// breakpoints, so kept breakpoints keep their values, and above the stock top IQ the last
        /// stock column is repeated (what the ECU already used there). An axis is left as is when
        /// it already reaches the target.</summary>
        public static List<Write> PlanSoiAxes(byte[] file, SymbolCollection symbols, IList<int> codeBlocks, int target, List<SoiAxisResult> results)
        {
            List<Write> writes = new List<Write>();
            foreach (int cb in codeBlocks)
            {
                // SOI maps of the codeblock by IQ axis address
                List<int> addresses = new List<int>();
                List<List<SymbolHelper>> mapsByAxis = new List<List<SymbolHelper>>();
                foreach (SymbolHelper sh in symbols)
                {
                    if (sh.CodeBlock != cb || !sh.Varname.StartsWith(EoiCalculator.SoiName)) continue;
                    int k = addresses.IndexOf(sh.Y_axis_address);
                    if (k < 0) { addresses.Add(sh.Y_axis_address); mapsByAxis.Add(new List<SymbolHelper>()); k = addresses.Count - 1; }
                    mapsByAxis[k].Add(sh);
                }
                for (int a = 0; a < addresses.Count; a++)
                {
                    int address = addresses[a];
                    List<SymbolHelper> maps = mapsByAxis[a];
                    string first = maps[0].Varname;
                    int bracket = first.LastIndexOf('[');
                    SoiAxisResult r = new SoiAxisResult();
                    r.Name = "SOI IQ axis " + (bracket >= 0 ? first.Substring(bracket) : "[codeblock " + cb + "]") +
                        (addresses.Count > 1 ? " 0x" + address.ToString("X") : "");
                    int n = ReadInt16(file, address - 2);
                    if (n < 2 || n > 64) throw new ArgumentException(r.Name + ": bad length " + n);
                    double[] stock = new double[n];
                    for (int i = 0; i < n; i++) stock[i] = ReadInt16(file, address + 2 * i) * AxisFactor;
                    r.Stock = stock;
                    if (results != null) results.Add(r);
                    if (stock[n - 1] >= target)
                    {
                        r.Skipped = stock[n - 1] == target ? "already ends at " + target + " mg" : "left as is: it already reaches " + PyG(stock[n - 1]) + " mg";
                        continue;
                    }
                    double[] newIq;
                    try { newIq = IqAxis(stock, target); }
                    catch (ArgumentException e) { r.Skipped = "left as is: " + e.Message; continue; }

                    short[] rawAxis = new short[n];
                    double[] storedIq = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        rawAxis[i] = ToInt16(Math.Round(newIq[i] * 100), r.Name);
                        storedIq[i] = rawAxis[i] * AxisFactor;
                    }
                    Write axis = new Write();
                    axis.Name = r.Name;
                    axis.Address = address;
                    axis.Raw = rawAxis;
                    writes.Add(axis);

                    // values are stored rpm x IQ, one row of n per rpm breakpoint
                    foreach (SymbolHelper sh in maps)
                    {
                        int nRpm = ReadInt16(file, sh.X_axis_address - 2);
                        if (nRpm <= 0 || nRpm > 64) throw new ArgumentException(sh.Varname + ": bad rpm axis length " + nRpm);
                        short[] rawMap = new short[nRpm * n];
                        double[] row = new double[n];
                        for (int i = 0; i < nRpm; i++)
                        {
                            for (int j = 0; j < n; j++) row[j] = ReadInt16(file, (int)sh.Flash_start_address + 2 * (i * n + j));
                            for (int j = 0; j < n; j++)
                                rawMap[i * n + j] = ToInt16(Math.Round(NpInterp(storedIq[j], stock, row), MidpointRounding.AwayFromZero), sh.Varname);
                        }
                        Write w = new Write();
                        w.Name = sh.Varname;
                        w.Address = (int)sh.Flash_start_address;
                        w.Raw = rawMap;
                        writes.Add(w);
                    }
                    r.New = storedIq;
                    r.Maps = maps.Count;
                }
            }
            return writes;
        }

        /// <summary>The bytes of a write as the suite's savedatatobinary takes them (high byte
        /// first; it swaps them to the file's little-endian order).</summary>
        public static byte[] SuiteBytes(Write w)
        {
            byte[] b = new byte[w.Raw.Length * 2];
            for (int i = 0; i < w.Raw.Length; i++)
            {
                ushort v = (ushort)w.Raw[i];
                b[2 * i] = (byte)(v >> 8);
                b[2 * i + 1] = (byte)(v & 0xFF);
            }
            return b;
        }

        /// <summary>Apply writes to an in-memory file image (little-endian).</summary>
        public static void ApplyTo(byte[] file, IEnumerable<Write> writes)
        {
            foreach (Write w in writes)
                for (int i = 0; i < w.Raw.Length; i++)
                {
                    ushort v = (ushort)w.Raw[i];
                    file[w.Address + 2 * i] = (byte)(v & 0xFF);
                    file[w.Address + 2 * i + 1] = (byte)(v >> 8);
                }
        }

        static int ReadInt16(byte[] file, int address)
        {
            if (address < 0 || address + 1 >= file.Length)
                throw new ArgumentException("address 0x" + address.ToString("X") + " is outside the file");
            return (short)(file[address] | (file[address + 1] << 8));
        }

        static short ToInt16(double raw, string what)
        {
            if (raw < short.MinValue || raw > short.MaxValue)
                throw new ArgumentException(what + ": value " + raw + " does not fit in a 16-bit cell");
            return (short)raw;
        }

        // Python's x % m for positive values.
        static bool IsMultiple(double x, double m) { return x % m == 0; }

        /// <summary>New IQ breakpoints, as many as stock, ending at target (a whole number above
        /// the stock maximum). See extrapolate.iq_axis.</summary>
        public static double[] IqAxis(double[] stock, int target)
        {
            int n = stock.Length;
            if (target <= stock[n - 1])
                throw new ArgumentException("the target IQ " + target + " must be above the map's stock maximum " + PyG(stock[n - 1]));
            int below = 0;
            for (int i = 0; i < n - 1; i++) if (stock[i] <= KeepBelow) below++;
            int floor = Math.Max(1, below);

            bool found = false;
            int bestTier = 0, bestKeep = 0;
            double bestMaxGap = 0;
            double[] bestPoints = null;
            List<int> tiers = new List<int>();
            List<double> maxGaps = new List<double>();
            List<int> keeps = new List<int>();
            List<double[]> pointsList = new List<double[]>();
            for (int keep = floor; keep < n; keep++)
            {
                double last = stock[keep - 1];
                if (last != Math.Truncate(last)) continue;
                int count = n - keep;
                double step = (target - last) / count;
                double[] points = new double[count];
                int tier;
                if (step == Math.Truncate(step))
                {
                    for (int i = 1; i <= count; i++) points[i - 1] = last + step * i;
                    tier = IsMultiple(step, 5) ? 0 : 1;
                }
                else
                {
                    for (int i = 1; i <= count; i++) points[i - 1] = Math.Round(last + (target - last) * i / count);
                    tier = 2;
                }
                double minGap = double.MaxValue, maxGap = double.MinValue, prev = last;
                foreach (double p in points)
                {
                    double g = p - prev;
                    if (g < minGap) minGap = g;
                    if (g > maxGap) maxGap = g;
                    prev = p;
                }
                double prevGap = keep >= 2 ? last - stock[keep - 2] : 0;
                if (minGap < prevGap || minGap <= 0) continue;
                tiers.Add(tier);
                maxGaps.Add(maxGap);
                keeps.Add(keep);
                pointsList.Add(points);
            }
            if (tiers.Count == 0)
                throw new ArgumentException("cannot spread " + n + " whole-number breakpoints up to " + target);
            double finest = double.MaxValue;
            foreach (double g in maxGaps) if (g < finest) finest = g;
            for (int c = 0; c < tiers.Count; c++)
            {
                int tier = maxGaps[c] <= 1.5 * finest ? tiers[c] : 3;
                // Key (tier, max gap, -keep), smallest first.
                if (!found || tier < bestTier || (tier == bestTier && (maxGaps[c] < bestMaxGap || (maxGaps[c] == bestMaxGap && keeps[c] > bestKeep))))
                {
                    found = true;
                    bestTier = tier;
                    bestMaxGap = maxGaps[c];
                    bestKeep = keeps[c];
                    bestPoints = pointsList[c];
                }
            }
            double[] axis = new double[n];
            Array.Copy(stock, axis, bestKeep);
            Array.Copy(bestPoints, 0, axis, bestKeep, bestPoints.Length);
            return axis;
        }

        /// <summary>Least-squares slope through the top FitPoints points, plain sums in a fixed
        /// order (as extrapolate.fit_slope).</summary>
        public static double FitSlope(double[] iq, double[] values)
        {
            int n = Math.Min(FitPoints, iq.Length);
            int off = iq.Length - n;
            double sx = 0, sy = 0;
            for (int i = 0; i < n; i++) { sx += iq[off + i]; sy += values[off + i]; }
            double mx = sx / n, my = sy / n;
            double sxy = 0, sxx = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = iq[off + i] - mx;
                sxy += dx * (values[off + i] - my);
                sxx += dx * dx;
            }
            return sxy / sxx;
        }

        /// <summary>np.interp(x, xp, fp) for one x, xp ascending (numpy 1.26 arr_interp).</summary>
        public static double NpInterp(double x, double[] xp, double[] fp)
        {
            int n = xp.Length;
            if (n == 1) return fp[0];
            if (double.IsNaN(x)) return x;
            if (x < xp[0]) return fp[0];
            if (x > xp[n - 1]) return fp[n - 1];
            int j = 0;
            for (int k = n - 1; k >= 0; k--) if (xp[k] <= x) { j = k; break; }
            if (j == n - 1 || xp[j] == x) return fp[j];
            double slope = (fp[j + 1] - fp[j]) / (xp[j + 1] - xp[j]);
            double r = slope * (x - xp[j]) + fp[j];
            if (double.IsNaN(r))
            {
                r = slope * (x - xp[j + 1]) + fp[j + 1];
                if (double.IsNaN(r) && fp[j] == fp[j + 1]) r = fp[j];
            }
            return r;
        }

        /// <summary>One rpm column of durations on the new IQ axis.</summary>
        public static double[] ResampleColumn(double[] stockIq, double[] column, double[] newIq)
        {
            double top = stockIq[stockIq.Length - 1];
            double slope = FitSlope(stockIq, column);
            double[] result = new double[newIq.Length];
            for (int i = 0; i < newIq.Length; i++)
            {
                double q = newIq[i];
                result[i] = q <= top ? NpInterp(q, stockIq, column) : column[column.Length - 1] + slope * (q - top);
            }
            return result;
        }

        /// <summary>New IQ axis and lines (stored IQ x rpm) reaching target.</summary>
        public static void ExtrapolateMap(double[] stockIq, double[][] lines, int target, out double[] newIq, out double[][] newLines)
        {
            newIq = IqAxis(stockIq, target);
            int nRpm = lines[0].Length;
            newLines = new double[newIq.Length][];
            for (int i = 0; i < newIq.Length; i++) newLines[i] = new double[nRpm];
            for (int j = 0; j < nRpm; j++)
            {
                double[] column = new double[stockIq.Length];
                for (int i = 0; i < stockIq.Length; i++) column[i] = lines[i][j];
                double[] resampled = ResampleColumn(stockIq, column, newIq);
                for (int i = 0; i < newIq.Length; i++) newLines[i][j] = resampled[i];
            }
        }

        /// <summary>Python's {:g} for the axis values shown (they have at most 2 decimals).</summary>
        public static string PyG(double v)
        {
            return v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string AxisText(double[] axis)
        {
            string[] parts = new string[axis.Length];
            for (int i = 0; i < axis.Length; i++) parts[i] = PyG(axis[i]);
            return string.Join(" ", parts);
        }
    }
}
