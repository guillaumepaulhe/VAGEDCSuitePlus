using System;
using System.Collections.Generic;

namespace VAGSuite
{
    /// <summary>
    /// Hot start fix: Start IQ (1) asks for 0 mg once the engine is warm, so it is replaced by
    /// Start IQ (2), values and both axes, in every codeblock that has the pair.
    /// </summary>
    public static class HotStartFix
    {
        public const string MapName = "Start IQ (";

        public class Pair
        {
            public int CodeBlock;
            public SymbolHelper Source;   // Start IQ (2)
            public SymbolHelper Target;   // Start IQ (1)
            public bool AlreadySame;
        }

        static SymbolHelper Find(SymbolCollection symbols, int cb, int number)
        {
            foreach (SymbolHelper sh in symbols)
                if (sh.CodeBlock == cb && sh.Varname.StartsWith(MapName + number + ")")) return sh;
            return null;
        }

        /// <summary>The Start IQ (2) -> (1) pairs per codeblock, checked to have the same size.</summary>
        public static List<Pair> Pairs(byte[] file, SymbolCollection symbols)
        {
            List<int> blocks = new List<int>();
            foreach (SymbolHelper sh in symbols)
                if (sh.Varname.StartsWith(MapName) && !blocks.Contains(sh.CodeBlock)) blocks.Add(sh.CodeBlock);
            blocks.Sort();
            List<Pair> pairs = new List<Pair>();
            foreach (int cb in blocks)
            {
                SymbolHelper one = Find(symbols, cb, 1), two = Find(symbols, cb, 2);
                if (one == null || two == null) continue;
                if (one.Length != two.Length || one.X_axis_length != two.X_axis_length || one.Y_axis_length != two.Y_axis_length)
                    throw new ArgumentException("codeblock " + cb + ": Start IQ (1) and (2) do not have the same size");
                Pair p = new Pair();
                p.CodeBlock = cb;
                p.Source = two;
                p.Target = one;
                p.AlreadySame = Same(file, (int)two.Flash_start_address, (int)one.Flash_start_address, two.Length)
                    && Same(file, two.X_axis_address, one.X_axis_address, 2 * two.X_axis_length)
                    && Same(file, two.Y_axis_address, one.Y_axis_address, 2 * two.Y_axis_length);
                pairs.Add(p);
            }
            if (pairs.Count == 0) throw new ArgumentException("no Start IQ (1) / (2) maps found");
            return pairs;
        }

        /// <summary>What to write: Start IQ (2)'s values and axes at Start IQ (1)'s addresses.</summary>
        public static List<DurationExtrapolator.Write> Plan(byte[] file, List<Pair> pairs)
        {
            List<DurationExtrapolator.Write> writes = new List<DurationExtrapolator.Write>();
            foreach (Pair p in pairs)
            {
                if (p.AlreadySame) continue;
                writes.Add(Copy(file, p.Target.Varname, (int)p.Source.Flash_start_address, (int)p.Target.Flash_start_address, p.Source.Length / 2));
                writes.Add(Copy(file, p.Target.Varname + " X axis", p.Source.X_axis_address, p.Target.X_axis_address, p.Source.X_axis_length));
                writes.Add(Copy(file, p.Target.Varname + " Y axis", p.Source.Y_axis_address, p.Target.Y_axis_address, p.Source.Y_axis_length));
            }
            return writes;
        }

        static DurationExtrapolator.Write Copy(byte[] file, string name, int from, int to, int count)
        {
            if (from < 0 || to < 0 || from + 2 * count > file.Length || to + 2 * count > file.Length)
                throw new ArgumentException(name + " is outside the file");
            DurationExtrapolator.Write w = new DurationExtrapolator.Write();
            w.Name = name;
            w.Address = to;
            w.Raw = new short[count];
            for (int i = 0; i < count; i++) w.Raw[i] = (short)(file[from + 2 * i] | (file[from + 2 * i + 1] << 8));
            return w;
        }

        static bool Same(byte[] file, int a, int b, int length)
        {
            for (int i = 0; i < length; i++) if (file[a + i] != file[b + i]) return false;
            return true;
        }
    }
}
