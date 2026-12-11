// Console test for KLine.cs: wakes the ECU, prints its identification, reads a few measuring
// groups and how many per second the link gives. Read only.
//
//   KLineTest [COM5] [auto|10400|9600|4800] [--addr 01] [--groups 1,3,4] [--count 20] [--fast] [--kwp] [--p3 55] [--p4 5]
//   --ram C030:32[,EC2E:2]: stock KW1281 ReadRam (block 01, NAK'd on this ECU).
//   --fastmem C030:32[,...]: custom 0x30 read-memory (needs an ECU flashed with patch_fastlog.py);
//     --count also times it (reads/s, bytes/s) to compare against groups.
//   --fastvars fastdiag_vars.txt: group 96 is the fast group of the rea-edc15p fastdiag patch
//     (raw RAM words decoded with this file). Example: --groups 96 --count 50 --fastvars fastdiag_vars.txt
//   --live: reads the groups in turn and redraws their values until q, Esc or Ctrl+C.
//             [--dtr 0|1] [--rts 0|1] [--live]
//
// Every byte is written with its time to KLineTest.log next to the exe.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using VAGSuite.KLine;

static class KLineTest
{
    static StreamWriter logFile;
    static bool live;
    static List<string> ramReads = new List<string>();   // "C030:32"
    static List<string> fastReads = new List<string>();   // "C030:32" via the custom 0x30 command
    static string fastVars;                                // vars file of the fast group 96
    static volatile bool stop;

    static void Trace(string s)
    {
        if (logFile != null) logFile.WriteLine(s);
    }

    static void Say(string s)
    {
        Console.WriteLine(s);
        Trace("          # " + s);
    }

    static int Main(string[] args)
    {
        string port = "COM5";
        string baudArg = "auto";
        byte addr = 0x01;
        var groups = new List<byte>(new byte[] { 1 });
        int count = 20;
        bool fast = false, kwp = false, dtr = true, rts = false;
        int p3 = 55, p4 = 5;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            if (a == "--addr") addr = byte.Parse(args[++i], NumberStyles.HexNumber);
            else if (a == "--groups") { groups.Clear(); foreach (string g in args[++i].Split(',')) groups.Add(byte.Parse(g)); }
            else if (a == "--count") count = int.Parse(args[++i]);
            else if (a == "--fast") fast = true;
            else if (a == "--live") live = true;
            else if (a == "--fastvars") fastVars = args[++i];
            else if (a == "--ram") ramReads.AddRange(args[++i].Split(','));
            else if (a == "--fastmem") fastReads.AddRange(args[++i].Split(','));
            else if (a == "--kwp") kwp = true;
            else if (a == "--p3") p3 = int.Parse(args[++i]);
            else if (a == "--p4") p4 = int.Parse(args[++i]);
            else if (a == "--dtr") dtr = args[++i] == "1";
            else if (a == "--rts") rts = args[++i] == "1";
            else if (a.StartsWith("com")) port = args[i].ToUpperInvariant();
            else if (a == "auto" || char.IsDigit(a[0])) baudArg = a;
            else { Console.WriteLine("unknown argument " + args[i]); return 2; }
        }

        string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "KLineTest.log");
        logFile = new StreamWriter(logPath, false);
        logFile.AutoFlush = true;

        var bauds = new List<int>();
        if (baudArg == "auto") bauds.AddRange(fast ? new int[] { 10400 } : kwp ? new int[] { 10400 } : new int[] { 9600, 10400 });
        else bauds.Add(int.Parse(baudArg));

        Say("K-line test  " + port + "  address " + addr.ToString("X2") + (fast ? "  fast init" : kwp ? "  KW1281 then KWP2000" : "  5-baud init")
            + "  DTR=" + (dtr ? 1 : 0) + " RTS=" + (rts ? 1 : 0) + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        try
        {
            foreach (int baud in bauds)
            {
                Say("");
                Say("--- " + baud + " baud ---");
                try
                {
                    if (Run(port, baud, addr, fast, kwp, p3, p4, dtr, rts, groups, count)) return 0;
                }
                catch (KLineException e) { Say("FAILED: " + e.Message); }
                // The ECU only accepts a new wake-up after its own timeout.
                if (baud != bauds[bauds.Count - 1]) { Say("waiting 3 s before the next try"); KLineLink.Sleep(3000); }
            }
            return 1;
        }
        catch (Exception e)
        {
            Say("ERROR: " + e.GetType().Name + ": " + e.Message);
            return 1;
        }
        finally
        {
            Console.WriteLine("Trace: " + logPath);
            logFile.Close();
        }
    }

    static bool Run(string port, int baud, byte addr, bool fast, bool kwp, int p3, int p4, bool dtr, bool rts, List<byte> groups, int count)
    {
        using (var link = new KLineLink(port, baud, dtr, rts))
        {
            link.Trace = Trace;
            using (IKLineSession s = KLineConnect.Open(link, addr, fast, kwp))
            {
                if (s is Kwp2000Session) { ((Kwp2000Session)s).P3 = p3; ((Kwp2000Session)s).P4 = p4; }
                if (fastVars != null && s is Kw1281Session) ((Kw1281Session)s).Fast = FastGroup.Load(fastVars);
                if (live)
                {
                    link.Trace = null;                        // no byte trace: it would grow ~4 KB/s
                    foreach (string l in s.Identify()) Say("  ident  " + l);
                    Live(s, groups);
                    Say("closing the session");
                    return true;
                }
                Say("CONNECTED: " + s.Protocol + " at " + baud + " baud, cable echo " + (link.Echo ? "yes" : "no"));
                foreach (string l in s.Identify()) Say("  ident  " + l);

                foreach (byte g in groups)
                {
                    try
                    {
                        List<MeasuredValue> v = s.ReadGroup(g);
                        Say("  group " + g.ToString("000") + "  " + string.Join("  |  ", v.ConvertAll(x => x.ToString()).ToArray()));
                    }
                    catch (KLineException e) { Say("  group " + g.ToString("000") + "  " + e.Message); }
                }

                if (ramReads.Count > 0)
                {
                    var kw = s as Kw1281Session;
                    if (kw == null) Say("ReadRam: KW1281 only");
                    else
                    {
                        Say("");
                        foreach (string r in ramReads) RamRead(kw, r);
                        if (count > 0)
                        {
                            string[] p = ramReads[0].Split(':');
                            ushort a0 = ushort.Parse(p[0], NumberStyles.HexNumber);
                            byte n0 = byte.Parse(p[1]);
                            var swr = Stopwatch.StartNew();
                            int ok = 0;
                            for (int k = 0; k < count; k++) if (kw.ReadRam(a0, n0) != null) ok++;
                            double secs = swr.Elapsed.TotalSeconds;
                            Say("Speed: " + count + " ReadRam of " + n0 + " bytes at " + p[0] + ": "
                                + (count / secs).ToString("0.0", CultureInfo.InvariantCulture) + " reads/s ("
                                + (secs * 1000 / count).ToString("0", CultureInfo.InvariantCulture) + " ms), "
                                + (n0 * count / secs).ToString("0", CultureInfo.InvariantCulture) + " bytes/s, " + ok + " ok");
                        }
                        count = 0;
                    }
                }

                if (fastReads.Count > 0)
                {
                    var kw = s as Kw1281Session;
                    if (kw == null) Say("ReadMemoryFast: KW1281 only");
                    else
                    {
                        Say("");
                        foreach (string r in fastReads) FastRead(kw, r);
                        if (count > 0)
                        {
                            string[] p = fastReads[0].Split(':');
                            ushort a0 = ushort.Parse(p[0], NumberStyles.HexNumber);
                            byte n0 = byte.Parse(p[1]);
                            var swf = Stopwatch.StartNew();
                            int ok = 0;
                            for (int k = 0; k < count; k++) if (kw.ReadMemoryFast(a0, n0) != null) ok++;
                            double secs = swf.Elapsed.TotalSeconds;
                            Say("Speed: " + count + " ReadMemoryFast of " + n0 + " bytes at " + p[0] + ": "
                                + (count / secs).ToString("0.0", CultureInfo.InvariantCulture) + " reads/s ("
                                + (secs * 1000 / count).ToString("0", CultureInfo.InvariantCulture) + " ms), "
                                + (n0 * count / secs).ToString("0", CultureInfo.InvariantCulture) + " bytes/s, " + ok + " ok");
                        }
                        count = 0;
                    }
                }

                if (count > 0 && groups.Count > 0)
                {
                    Say("");
                    Say("Speed: " + count + " reads of group " + groups[0]);
                    var sw = Stopwatch.StartNew();
                    List<MeasuredValue> last = null;
                    for (int i = 0; i < count; i++) last = s.ReadGroup(groups[0]);
                    double secs = sw.Elapsed.TotalSeconds;
                    Say("  " + (count / secs).ToString("0.0", CultureInfo.InvariantCulture) + " groups/s ("
                        + (secs * 1000 / count).ToString("0", CultureInfo.InvariantCulture) + " ms per group)");
                    Say("  last: " + string.Join("  |  ", last.ConvertAll(x => x.ToString()).ToArray()));
                }
                Say("closing the session");
            }
        }
        return true;
    }

    static bool KeyStop()
    {
        try
        {
            while (Console.KeyAvailable)
            {
                ConsoleKey k = Console.ReadKey(true).Key;
                if (k == ConsoleKey.Q || k == ConsoleKey.Escape) return true;
            }
        }
        catch (InvalidOperationException) { }             // input redirected: Ctrl+C only
        return false;
    }

    static void Live(IKLineSession s, List<byte> groups)
    {
        Console.CancelKeyPress += delegate(object o, ConsoleCancelEventArgs e) { e.Cancel = true; stop = true; };
        Console.WriteLine();
        Console.WriteLine("Live: q / Esc / Ctrl+C to stop");
        Console.WriteLine();
        int top = Console.CursorTop;
        // Reserve the lines so the redraw does not scroll.
        for (int i = 0; i < groups.Count + 3; i++) Console.WriteLine();
        if (Console.CursorTop - (groups.Count + 3) < top) top = Console.CursorTop - (groups.Count + 3);

        var reads = new int[groups.Count];
        var last = new List<MeasuredValue>[groups.Count];
        var errors = new string[groups.Count];
        var sw = Stopwatch.StartNew();
        int total = 0;
        var recent = new Queue<double>();                 // times of the reads in the last 2 s
        try { Console.CursorVisible = false; } catch { }
        try
        {
            while (!stop && !KeyStop())
            {
                for (int g = 0; g < groups.Count && !stop; g++)
                {
                    try
                    {
                        last[g] = s.ReadGroup(groups[g]); errors[g] = null; reads[g]++; total++;
                        recent.Enqueue(sw.Elapsed.TotalSeconds);
                    }
                    catch (KLineException e)
                    {
                        errors[g] = e.Message;
                        if (e.Message.StartsWith("no answer")) throw;   // link lost
                    }
                    double now = sw.Elapsed.TotalSeconds;
                    while (recent.Count > 0 && recent.Peek() < now - 2.0) recent.Dequeue();
                    double window = Math.Min(2.0, now);
                    Draw(top, groups, last, errors, reads, total, now, window > 0 ? recent.Count / window : 0);
                }
            }
        }
        finally
        {
            try { Console.CursorVisible = true; } catch { }
            Console.SetCursorPosition(0, top + groups.Count + 3);
        }
    }

    static void Draw(int top, List<byte> groups, List<MeasuredValue>[] last, string[] errors, int[] reads, int total, double secs, double rateNow)
    {
        int width = Math.Max(40, Console.WindowWidth - 1);
        Console.SetCursorPosition(0, top);
        Line(string.Format(CultureInfo.InvariantCulture,
            "{0,6:0.0} s   now {1:0.0} groups/s (last 2 s)   avg {2:0.0} groups/s   {3} reads",
            secs, rateNow, total / secs, total), width);
        Line("", width);
        for (int g = 0; g < groups.Count; g++)
        {
            string row = "Group " + groups[g].ToString("000") + "  ";
            if (last[g] != null)
                foreach (MeasuredValue v in last[g]) row += Cell(v).PadLeft(17);
            if (errors[g] != null) row += "   ! " + errors[g];
            Line(row, width);
        }
        Line("", width);
    }

    static string Cell(MeasuredValue v)
    {
        if (!v.Known) return v.ToString();
        double a = Math.Abs(v.Value);
        string f = a >= 1000 ? "0" : a >= 100 ? "0.0" : a >= 10 ? "0.00" : "0.000";
        return v.Value.ToString(f, CultureInfo.InvariantCulture) + " " + v.Unit;
    }

    static void Line(string s, int width)
    {
        if (s.Length > width) s = s.Substring(0, width);
        Console.Write(s.PadRight(width));
        Console.WriteLine();
    }

    static void RamRead(Kw1281Session kw, string spec)
    {
        string[] p = spec.Split(':');
        ushort addr = ushort.Parse(p[0], NumberStyles.HexNumber);
        byte n = p.Length > 1 ? byte.Parse(p[1]) : (byte)16;
        try
        {
            byte[] d = kw.ReadRam(addr, n);
            if (d == null) { Say("  RAM " + addr.ToString("X4") + " x" + n + ": refused (NAK)"); return; }
            Say("  RAM " + addr.ToString("X4") + " x" + n + ": " + d.Length + " bytes  " + KLineLink.Hex(d));
            var words = new System.Text.StringBuilder();
            for (int i = 0; i + 1 < d.Length; i += 2)
                words.Append("  " + (addr + i).ToString("X4") + "=" + (d[i] | (d[i + 1] << 8)));
            Say("      words (LE):" + words);
        }
        catch (KLineException e) { Say("  RAM " + addr.ToString("X4") + ": " + e.Message); throw; }
    }

    // Custom 0x30 "read memory" command (needs an ECU flashed with patch_fastlog.py).
    static void FastRead(Kw1281Session kw, string spec)
    {
        string[] p = spec.Split(':');
        ushort addr = ushort.Parse(p[0], NumberStyles.HexNumber);
        byte n = p.Length > 1 ? byte.Parse(p[1]) : (byte)16;
        try
        {
            byte[] d = kw.ReadMemoryFast(addr, n);
            if (d == null) { Say("  FAST " + addr.ToString("X4") + " x" + n + ": refused (NAK) - ECU not patched?"); return; }
            Say("  FAST " + addr.ToString("X4") + " x" + n + ": " + d.Length + " bytes  " + KLineLink.Hex(d));
            var words = new System.Text.StringBuilder();
            for (int i = 0; i + 1 < d.Length; i += 2)
                words.Append("  " + (addr + i).ToString("X4") + "=" + (d[i] | (d[i + 1] << 8)));
            Say("      words (LE):" + words);
        }
        catch (KLineException e) { Say("  FAST " + addr.ToString("X4") + ": " + e.Message); throw; }
    }
}
