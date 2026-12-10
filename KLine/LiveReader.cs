// Reads measuring groups in a loop on a worker thread (KW1281, 9600 baud) and optionally records
// them with LiveLogWriter. Events are raised on the worker thread: the UI marshals them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace VAGSuite.KLine
{
    public class LiveReader
    {
        public delegate void TextHandler(string text);
        public delegate void GroupHandler(byte group, double time, List<MeasuredValue> values, string error, double rate);
        public delegate void RecordHandler(string path, int rows);

        /// <summary>The ECU identification (text lines only).</summary>
        public event TextHandler Connected;
        /// <summary>One group read: values, or the error of a refused group. Time in s since Start.</summary>
        public event GroupHandler GroupRead;
        public event TextHandler RecordingStarted;
        public event RecordHandler RecordingStopped;
        /// <summary>The link was lost after a good start; the reader reconnects by itself.</summary>
        public event TextHandler LinkLost;
        /// <summary>The worker ended: null after Stop, else the error.</summary>
        public event TextHandler Ended;

        readonly string port;
        readonly List<byte> sequence;
        readonly object sync = new object();
        Thread worker;
        volatile bool stopRequested;
        string recordStartPath;
        bool recordStopRequested;
        readonly Queue<string> markers = new Queue<string>();

        /// <summary>Fast group of a patched ECU (raw RAM block), null = standard groups only.</summary>
        public FastGroup Fast;

        /// <summary>Folder of the K-line traces: on a lost link or a stop on error, the last ~4000 trace lines (every
        /// byte, ~4 s) are written there as klinetrace-*.txt. null = no trace.</summary>
        public string TraceFolder;
        readonly Queue<string> trace = new Queue<string>();
        const int TraceLines = 4000;
        /// <summary>Path of the last trace written, null if none.</summary>
        public string LastTrace;

        void AddTrace(string line)
        {
            trace.Enqueue(line);
            while (trace.Count > TraceLines) trace.Dequeue();
        }

        void DumpTrace(string why)
        {
            if (TraceFolder == null || trace.Count == 0) return;
            try
            {
                Directory.CreateDirectory(TraceFolder);
                string path = Path.Combine(TraceFolder, "klinetrace-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
                var lines = new List<string>(trace);
                lines.Add("--- " + why);
                File.WriteAllLines(path, lines.ToArray());
                LastTrace = path;
            }
            catch (Exception) { }
            trace.Clear();
        }

        /// <summary>Channel names by "ggg.n" (live_labels.txt), null = plain "ggg.n".</summary>
        public Dictionary<string, string> Labels;

        /// <summary>Reads "ggg.n name" lines ('#' = comment). Null when the file is missing.</summary>
        public static Dictionary<string, string> LoadLabels(string path)
        {
            if (!File.Exists(path)) return null;
            var d = new Dictionary<string, string>();
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                line = line.Trim();
                int sp = line.IndexOf(' ');
                if (sp > 0) d[line.Substring(0, sp)] = line.Substring(sp + 1).Trim();
            }
            return d;
        }

        static readonly Regex SlotRef = new Regex(@"\bg(\d+)\.(\d+)\b");

        /// <summary>
        /// "001.1" -> "001.1 Engine speed". A fast-group value named after a group slot ("096.1 g1.1 ...")
        /// gets that slot's label: "096.1 Engine speed (g1.1)", or "(g1.1 raw)" when the vars file gives no scaling.
        /// </summary>
        List<MeasuredValue> ApplyLabels(byte g, List<MeasuredValue> values)
        {
            if (Labels == null || values == null) return values;
            for (int i = 0; i < values.Count; i++)
            {
                MeasuredValue m = values[i];
                string label;
                if (m.Name == null)
                {
                    string key = LiveLogWriter.FieldName(g, i);
                    if (Labels.TryGetValue(key, out label)) m.Name = key + " " + label;
                }
                else
                {
                    Match s = SlotRef.Match(m.Name);
                    int sp = m.Name.IndexOf(' ');
                    if (s.Success && sp > 0
                        && Labels.TryGetValue(int.Parse(s.Groups[1].Value).ToString("000") + "." + s.Groups[2].Value, out label))
                        m.Name = m.Name.Substring(0, sp) + " " + label + " (" + s.Value + (m.Unit == "raw" ? " raw)" : ")");
                }
                values[i] = m;
            }
            return values;
        }

        public const string EoiName = "End of injection (calc)";

        /// <summary>
        /// Values computed on the PC from the same read: end of injection = injector duration (g1.3, deg crank)
        /// - start of injection (g4.2, deg BTDC), in deg ATDC as edc15-eoi (utils.get_eoi). The ECU does not
        /// send it. Added only when both are in the read (fast group 96), so the K-line traffic is unchanged.
        /// </summary>
        public static List<MeasuredValue> AddDerived(List<MeasuredValue> values)
        {
            if (values == null) return values;
            double soi = double.NaN, dur = double.NaN;
            foreach (MeasuredValue m in values)
            {
                if (!m.Known || m.Name == null || m.Unit == "raw") continue;
                if (m.Name.EndsWith("(g4.2)")) soi = m.Value;
                else if (m.Name.EndsWith("(g1.3)")) dur = m.Value;
            }
            if (double.IsNaN(soi) || double.IsNaN(dur)) return values;
            MeasuredValue e = new MeasuredValue();
            e.Known = true;
            e.Formula = 0xFF;
            e.Name = EoiName;
            e.Unit = "degATDC";
            e.Value = dur - soi;
            values.Add(e);
            return values;
        }

        public LiveReader(string port, List<byte> sequence)
        {
            this.port = port;
            this.sequence = new List<byte>(sequence);
        }

        public void Start()
        {
            worker = new Thread(Work);
            worker.IsBackground = true;
            worker.Name = "K-line live reader";
            worker.Start();
        }

        public void Stop() { stopRequested = true; }

        public bool Join(int ms) { return worker == null || worker.Join(ms); }

        /// <summary>Recording starts once every group was read once (the header needs the value counts).</summary>
        public void StartRecording(string path) { lock (sync) { recordStartPath = path; recordStopRequested = false; } }

        public void StopRecording() { lock (sync) { recordStartPath = null; recordStopRequested = true; } }

        /// <summary>Written on the next recorded row (ignored when not recording).</summary>
        public void AddMarker(string text) { lock (sync) markers.Enqueue(text); }

        static string Printable(string s)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char ch in s) if (ch >= 0x20 && ch < 0x7F) sb.Append(ch);
            return sb.ToString().Trim();
        }

        void Work()
        {
            string error = null;
            LiveLogWriter writer = null;
            var distinct = new List<byte>();
            foreach (byte g in sequence) if (!distinct.Contains(g)) distinct.Add(g);
            var last = new Dictionary<byte, List<MeasuredValue>>();
            Stopwatch clock = null;                            // started at the first connection
            double logStart = 0;
            string ecu = "";
            int i = 0;
            int wakeFails = 0;                                 // failed wake-ups before the first connection
            try
            {
                while (!stopRequested)
                {
                    try
                    {
                        using (var link = new KLineLink(port, 9600, true, false))
                        {
                            if (TraceFolder != null) link.Trace = AddTrace;
                            // An ECU still sending (fast group stream, a repeated block: after a link loss, or a
                            // session left open when the suite was closed while reading) would garble the 5-baud
                            // wake-up. Wait for 300 ms of silence (at most 6 s), also before the first connection.
                            var quiet = Stopwatch.StartNew();
                            byte b;
                            int busy = 0;
                            while (link.TryReadByte(300, out b) && quiet.ElapsedMilliseconds < 6000) busy++;
                            if (busy > 0) AddTrace(busy + " byte(s) on the line before the wake-up");
                            IKLineSession s = KLineConnect.Open(link, 0x01, false, false);
                            try
                            {
                                if (s is Kw1281Session) ((Kw1281Session)s).Fast = Fast;
                                // the last ident block is the binary coding: keep the text lines only
                                var text = new List<string>();
                                foreach (string l in s.Identify()) if (l.Length > 0 && Printable(l) == l.Trim()) text.Add(l.Trim());
                                ecu = string.Join("  ", text.ToArray());
                                if (Connected != null) Connected(ecu);
                                if (clock == null) clock = Stopwatch.StartNew();

                                var recent = new Queue<double>();  // read times over the last 3 s
                                while (!stopRequested)
                                {
                                    byte g = sequence[i++ % sequence.Count];
                                    List<MeasuredValue> values = null;
                                    string groupError = null;
                                    try { values = AddDerived(ApplyLabels(g, s.ReadGroup(g))); }
                                    catch (KLineException e)
                                    {
                                        // out of step with the ECU (echo, complement, block end...): reconnect, as for no answer
                                        if (!e.InSync) throw;
                                        groupError = e.Message;
                                    }
                                    double t = clock.Elapsed.TotalSeconds;
                                    if (values != null) last[g] = values;

                                    string startPath = null, marker = null;
                                    bool stopRec;
                                    lock (sync)
                                    {
                                        stopRec = recordStopRequested;
                                        recordStopRequested = false;
                                        if (recordStartPath != null && writer == null && last.Count == distinct.Count)
                                        {
                                            startPath = recordStartPath;
                                            recordStartPath = null;
                                            markers.Clear();
                                        }
                                        if (markers.Count > 0 && values != null && writer != null) marker = markers.Dequeue();
                                        if (writer == null) markers.Clear();
                                    }
                                    if (stopRec && writer != null)
                                    {
                                        CloseWriter(writer);
                                        writer = null;
                                    }
                                    if (startPath != null)
                                    {
                                        Directory.CreateDirectory(Path.GetDirectoryName(startPath));
                                        writer = new LiveLogWriter(startPath, ecu, distinct, last);
                                        logStart = t;
                                        if (RecordingStarted != null) RecordingStarted(startPath);
                                    }
                                    if (writer != null && values != null) writer.Write(g, t - logStart, values, marker);

                                    recent.Enqueue(t);
                                    while (recent.Count > 1 && t - recent.Peek() > 3) recent.Dequeue();
                                    double rate = recent.Count > 1 ? (recent.Count - 1) / (t - recent.Peek()) : 0;
                                    if (GroupRead != null) GroupRead(g, t, values, groupError, rate);
                                }
                            }
                            finally
                            {
                                s.Dispose();                       // EndOutput
                            }
                        }
                    }
                    catch (KLineException e)
                    {
                        // Before the first connection, a failure is a setup problem: give up.
                        // Afterwards (a byte lost while driving, an ECU timeout), reconnect: the
                        // clock and the recording go on, the graphs just show a gap.
                        if (stopRequested) throw;
                        if (clock == null)
                        {
                            // Before the first connection a failure is a setup problem (port, cable, ignition), but a
                            // wrong or missing sync byte can also be an ECU not back to idle yet (a session left open
                            // by a suite closed while reading): try the wake-up 3 times, 3 s apart, then give up.
                            if (!e.WakeUp || ++wakeFails >= 3) throw;
                            DumpTrace("wake-up " + wakeFails + "/3: " + e.Message);
                            if (LinkLost != null) LinkLost("wake-up " + wakeFails + "/3 failed (" + e.Message + "), trying again in 3 s");
                            for (int w = 0; w < 30 && !stopRequested; w++) Thread.Sleep(100);
                            continue;
                        }
                        DumpTrace("link lost: " + e.Message);
                        if (LinkLost != null) LinkLost(e.Message + (LastTrace != null ? "  (trace: " + Path.GetFileName(LastTrace) + ")" : ""));
                        for (int w = 0; w < 30 && !stopRequested; w++) Thread.Sleep(100);   // the ECU's own timeout
                    }
                }
            }
            catch (Exception e)
            {
                error = e is KLineException || e is IOException || e is UnauthorizedAccessException
                    ? e.Message : e.GetType().Name + ": " + e.Message;
            }
            finally
            {
                if (error != null) DumpTrace("stopped: " + error);
                if (writer != null) CloseWriter(writer);
                if (Ended != null) Ended(error);
            }
        }

        void CloseWriter(LiveLogWriter w)
        {
            string path = w.Path;
            int rows = w.Rows;
            w.Dispose();
            if (RecordingStopped != null) RecordingStopped(path, rows);
        }
    }
}
