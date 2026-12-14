using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using VAGSuite.KLine;

namespace VAGSuite
{
    /// <summary>
    /// Live measuring blocks in the log viewer: a second tool bar reads groups over the KKL cable
    /// (KW1281, ~3.4 groups/s on the EDC15) into a log that grows while it is drawn. Follow keeps
    /// the newest samples in view; Record writes a VCDS-style .CSV at the same time. A run that was
    /// not recorded stays in memory once stopped: Save... writes it to the same kind of .CSV, and
    /// the viewer asks before discarding it.
    /// </summary>
    public partial class frmLogViewer
    {
        const string LiveKeyPath = @"Software\VAGEDCSuitePlus\LiveLogger";

        /// <summary>Shows the viewer with the live bar open.</summary>
        public static void ShowLive()
        {
            ShowViewer(null);
            instance.btnLiveBar.Checked = true;
        }

        class LiveSeries
        {
            public LogChannel Channel;
            public byte Group;
            public int Index;            // position of the value in its group's read
            public readonly List<double> T = new List<double>();
            public readonly List<double> V = new List<double>();
        }

        ToolStrip liveBar;
        readonly ToolStripButton btnLiveBar = new ToolStripButton("Live");
        readonly ToolStripDropDownButton btnLivePort = new ToolStripDropDownButton();   // a combo box can't be themed
        string livePort;
        readonly ToolStripTextBox txtLiveGroups = new ToolStripTextBox();
        readonly ToolStripButton btnLiveStart = new ToolStripButton("Start");
        readonly ToolStripButton btnFollow = new ToolStripButton("Follow");
        readonly ToolStripButton btnRecord = new ToolStripButton("Record");
        readonly ToolStripButton btnMarker = new ToolStripButton("Marker");
        readonly ToolStripButton btnSaveLive = new ToolStripButton("Save...");
        readonly ToolStripLabel lblLiveState = new ToolStripLabel();   // "Reading", "Link lost"... in color
        readonly ToolStripLabel lblLive = new ToolStripLabel();        // rate, recording, last error

        LiveReader live;
        LogFile liveLog;
        Dictionary<string, LiveSeries> liveSeries = new Dictionary<string, LiveSeries>();
        double liveLastT;
        DateTime liveStarted;
        bool liveUnsaved;            // the live run has reads made while not recording, and was not saved since
        bool liveJustStarted, settingView, recording, recordPending;
        double lastViewWidth;
        int markerCount;
        string liveRate = "";
        // Rate shown as "X Hz per value, Y values/s": reads of the last 3 s with their known value count,
        // and the share of the least frequent group in the Groups sequence (e.g. 96,96,11: group 11 = 1/3).
        readonly Queue<KeyValuePair<double, int>> liveReads = new Queue<KeyValuePair<double, int>>();
        double liveMinShare = 1;
        string recordInfo = "";      // "recording to ..." / "saved ... to ...", kept next to the rate

        // Smooth follow: the reads come in steps (uneven when a group sequence repeats unevenly), so moving the view on each read
        // jerks. A thread waits for each display refresh (DwmFlush returns after the next DWM composition,
        // i.e. at the monitor's rate) and posts a frame; the frame slides the view to the reader's clock
        // as it is now, so the time axis scrolls at a steady speed and new samples appear at the edge.
        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();
        volatile Thread framePump;                        // the running pump; an older one sees it changed and ends
        int framePosted;                                  // 1 while a frame waits in the message queue
        readonly Stopwatch liveClock = Stopwatch.StartNew();
        double readerOffset = double.NaN;                 // reader time - liveClock time (largest seen = least delayed)
        double lastFrameT;                                // the followed time never goes back
        bool listDirty;                                   // values / stats to show, at most every 100 ms
        long lastListMs;

        // ---------- settings ----------

        internal static string LiveSetting(string name, string fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(LiveKeyPath))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v as string ?? fallback;
                }
            }
            catch (Exception) { return fallback; }
        }

        internal static void SaveLiveSetting(string name, string value)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(LiveKeyPath)) k.SetValue(name, value);
            }
            catch (Exception) { }
        }

        static string LiveFolder
        {
            get { return LiveSetting("Folder", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VAGEDCSuitePlus logs")); }
        }

        // ---------- bar ----------

        /// <summary>The live tool bar (hidden until the Live button is pressed) and the Live button of the main bar.</summary>
        ToolStrip CreateLiveBar(ToolStrip tools)
        {
            btnLiveBar.CheckOnClick = true;
            btnLiveBar.ToolTipText = "Live measuring blocks through the KKL cable (KW1281)";
            btnLiveBar.CheckedChanged += delegate
            {
                liveBar.Visible = btnLiveBar.Checked;
                if (liveBar.Visible) ListLivePorts();
                SaveLiveSetting("BarVisible", btnLiveBar.Checked ? "1" : "0");   // Tools > Log viewer / live reopens it so
            };
            tools.Items.Insert(3, btnLiveBar);

            liveBar = new ToolStrip();
            liveBar.GripStyle = ToolStripGripStyle.Hidden;
            liveBar.Visible = false;

            liveBar.Items.Add(DimLabel("Port"));
            btnLivePort.ToolTipText = "COM port of the KKL cable";
            btnLivePort.DropDownOpening += delegate { if (live == null) ListLivePorts(); };
            liveBar.Items.Add(btnLivePort);
            liveBar.Items.Add(DimLabel("Groups"));
            txtLiveGroups.Width = 110;
            txtLiveGroups.Text = LiveSetting("Groups", "96");   // VAGEDCSuite+ fast logger default: the fast diag group
            txtLiveGroups.ToolTipText = "Read in this order, in a loop. Repeat a group to read it more often: 1,1,11 reads group 1 twice per turn.";
            liveBar.Items.Add(txtLiveGroups);

            btnLiveStart.Font = new Font(Font, FontStyle.Bold);
            btnLiveStart.ToolTipText = "Connect and read the groups (ignition on, VCDS closed)";
            btnLiveStart.Click += delegate { if (live == null) LiveStart(); else LiveStop(); };
            liveBar.Items.Add(new ToolStripSeparator());
            liveBar.Items.Add(btnLiveStart);
            btnFollow.CheckOnClick = true;
            btnFollow.ToolTipText = "Keep the newest samples in view; the wheel sets how many seconds. Panning back turns it off.";
            btnFollow.CheckedChanged += delegate { if (btnFollow.Checked && liveLog != null) Follow(); UpdateValues(); };
            liveBar.Items.Add(btnFollow);
            liveBar.Items.Add(new ToolStripSeparator());
            btnRecord.Click += delegate { ToggleRecord(); };
            liveBar.Items.Add(btnRecord);
            btnMarker.ToolTipText = "Add a marker M1, M2... (F2): a dashed line, also written to the recording";
            btnMarker.Click += delegate { AddLiveMarker(); };
            liveBar.Items.Add(btnMarker);
            btnSaveLive.ToolTipText = "Save the stopped live run (kept in memory) to a VCDS-style .CSV, as Record does";
            btnSaveLive.Click += delegate { SaveLiveRun(); };
            liveBar.Items.Add(btnSaveLive);
            ToolStripButton folder = new ToolStripButton("Folder...");
            folder.ToolTipText = "Folder of the recordings";
            folder.Click += delegate { ChooseLiveFolder(); };
            liveBar.Items.Add(folder);
            liveBar.Items.Add(new ToolStripSeparator());
            lblLiveState.Font = new Font(Font, FontStyle.Bold);
            liveBar.Items.Add(lblLiveState);
            lblLive.Alignment = ToolStripItemAlignment.Right;
            lblLive.ForeColor = LogViewerTheme.Dim;
            liveBar.Items.Add(lblLive);
            LogViewerTheme.StyleStrip(liveBar);
            btnLivePort.DropDown.Renderer = liveBar.Renderer;
            LogViewerTheme.StyleItem(btnLiveBar);
            SetLiveState("Not connected", LogViewerTheme.Dim);
            btnLiveBar.Checked = LiveSetting("BarVisible", "1") == "1";               // as left last time (shown the first time)

            KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.F2) { AddLiveMarker(); e.Handled = true; } };
            FormClosing += delegate(object o, FormClosingEventArgs e) { if (!e.Cancel && !ConfirmDiscardLive()) e.Cancel = true; };
            FormClosing += delegate(object o, FormClosingEventArgs e)
            {
                if (e.Cancel) return;
                StopFramePump();
                if (live != null) { live.Stop(); live.Join(3000); }
            };
            graph.ViewChanged += delegate { LiveViewChanged(); };

            UpdateLiveButtons();
            return liveBar;
        }

        void ListLivePorts()
        {
            string[] ports = SerialPort.GetPortNames();
            Array.Sort(ports);
            string saved = livePort ?? LiveSetting("Port", null);
            if (saved == null)
                try
                {
                    // the ECU read / write window keeps the same cable's port
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\VAGEDCSuitePlus\EcuFlash"))
                        saved = k == null ? null : k.GetValue("Port") as string;
                }
                catch (Exception) { }
            if (saved == null || Array.IndexOf(ports, saved) < 0) saved = ports.Length > 0 ? ports[0] : null;
            SelectLivePort(saved);
            btnLivePort.DropDownItems.Clear();
            foreach (string p in ports)
            {
                string port = p;
                ToolStripMenuItem it = new ToolStripMenuItem(port);
                it.Checked = port == livePort;
                it.Click += delegate { SelectLivePort(port); };
                btnLivePort.DropDownItems.Add(it);
            }
            if (ports.Length == 0) btnLivePort.DropDownItems.Add(new ToolStripMenuItem("no COM port") { Enabled = false });
        }

        void SelectLivePort(string port)
        {
            livePort = port;
            btnLivePort.Text = port ?? "none";
            foreach (ToolStripItem it in btnLivePort.DropDownItems)
            {
                ToolStripMenuItem m = it as ToolStripMenuItem;
                if (m != null) m.Checked = m.Text == port;
            }
        }

        void ChooseLiveFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Folder for the live recordings";
                d.SelectedPath = LiveFolder;
                if (d.ShowDialog(this) == DialogResult.OK) SaveLiveSetting("Folder", d.SelectedPath);
            }
        }

        static ToolStripLabel DimLabel(string text)
        {
            ToolStripLabel l = new ToolStripLabel(text);
            l.ForeColor = LogViewerTheme.Dim;
            return l;
        }

        void UpdateLiveButtons()
        {
            bool running = live != null;
            KeepAwake(running);
            btnLiveStart.Text = running ? "\u25A0  Stop" : "\u25BA  Start";
            btnLiveStart.ForeColor = running ? LogViewerTheme.Red : LogViewerTheme.Green;
            btnLivePort.Enabled = !running;
            txtLiveGroups.Enabled = !running;
            btnFollow.Enabled = running;
            btnRecord.Enabled = running;
            btnRecord.Text = recording ? "\u25CF  REC" : recordPending ? "\u25CF  Waiting..." : "\u25CF  Record";
            btnRecord.ForeColor = recording ? LogViewerTheme.Red : recordPending ? LogViewerTheme.Amber : SystemColors.ControlText;
            btnRecord.ToolTipText = recording || recordPending ? "Stop the recording"
                : "Write the live values to a VCDS-style .CSV (starts once every group was read)";
            btnMarker.Enabled = running;
            btnSaveLive.Enabled = !running && LiveRunHasData();
            UpdateReplayButtons();
        }

        /// <summary>Rate, recording file and last error, on the right of the bar.</summary>
        void SetLiveStatus(string text) { lblLive.Text = text; }

        /// <summary>Connection state, in color, after the buttons.</summary>
        void SetLiveState(string text, Color color)
        {
            lblLiveState.Text = text;
            lblLiveState.ForeColor = color;
        }

        static List<byte> ParseGroups(string text)
        {
            var groups = new List<byte>();
            foreach (string part in text.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int g;
                if (!int.TryParse(part, out g) || g < 1 || g > 255) throw new FormatException("\"" + part + "\" is not a group number (1-255).");
                groups.Add((byte)g);
            }
            if (groups.Count == 0) throw new FormatException("No group to read.");
            return groups;
        }

        void Post(MethodInvoker m)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(m); }
            catch (InvalidOperationException) { }
        }

        // ---------- start / stop ----------

        void LiveStart()
        {
            string port = livePort;
            if (port == null) { MessageBox.Show(this, "No COM port: plug the KKL cable in.", "Live"); return; }
            ReplayPause();
            List<byte> groups;
            try { groups = ParseGroups(txtLiveGroups.Text); }
            catch (FormatException e) { MessageBox.Show(this, e.Message, "Live"); return; }
            SaveLiveSetting("Port", port);
            SaveLiveSetting("Groups", txtLiveGroups.Text.Trim());
            FastGroup fast = null;
            if (groups.Exists(delegate(byte g) { return g >= 0x56 && g <= 0x7C; }))
            {
                fast = LoadFastGroup(this);
                if (fast == null) return;
                foreach (byte g in groups)
                    if (g >= 0x56 && g <= 0x7C && !fast.Has(g))
                    {
                        MessageBox.Show(this, "Group " + g + " is not in " + Path.GetFileName(fast.Path) + " (fast groups: " + FastDiagPatch.GroupList(fast) + ").", "Live");
                        return;
                    }
            }

            // the previous live run goes away: asks to save it first when it was not recorded
            if (!ConfirmDiscardLive()) return;
            if (liveLog != null) graph.Logs.Remove(liveLog);
            DateTime now = DateTime.Now;
            liveStarted = now;
            liveUnsaved = false;
            liveLog = new LogFile();
            liveLog.Name = "Live " + now.ToString("HH:mm:ss");
            liveLog.Header = now.ToString("dddd,dd,MMMM,yyyy,HH:mm:ss", CultureInfo.GetCultureInfo("en-US"));
            liveLog.Ecu = "connecting on " + port + "...";
            liveSeries = new Dictionary<string, LiveSeries>();
            if (graph.Logs.Count == 0) graph.PaneCount = 1;
            graph.Logs.Add(liveLog);
            liveLastT = 0;
            readerOffset = double.NaN;
            lastFrameT = 0;
            markerCount = 0;
            recordInfo = "";
            recording = recordPending = false;

            liveReads.Clear();
            var counts = new Dictionary<byte, int>();
            foreach (byte g in groups) { int n; counts.TryGetValue(g, out n); counts[g] = n + 1; }
            liveMinShare = 1;
            foreach (int n in counts.Values) liveMinShare = Math.Min(liveMinShare, (double)n / groups.Count);

            LiveReader r = new LiveReader(port, groups);
            r.Fast = fast;
            r.Labels = LiveReader.LoadLabels(Path.Combine(Application.StartupPath, "live_labels.txt"));
            r.TraceFolder = LiveFolder;                 // klinetrace-*.txt next to the recordings on a lost link
            r.Connected += delegate(string ecu)
            {
                Post(delegate
                {
                    if (r == live) SetLiveState("\u25CF  Reading", LogViewerTheme.Green);
                    if (liveLog != null) { liveLog.Ecu = ecu; Reload(false); }
                });
            };
            r.GroupRead += delegate(byte g, double t, List<MeasuredValue> v, string err, double rate)
            {
                Post(delegate { if (r == live) LiveGroup(g, t, v, err, rate); });
            };
            r.RecordingStarted += delegate(string path) { Post(delegate { recording = true; recordPending = false; recordInfo = "recording to " + Path.GetFileName(path); SetLiveStatus(liveRate + "   |   " + recordInfo); UpdateLiveButtons(); }); };
            r.RecordingStopped += delegate(string path, int rows)
            {
                Post(delegate { recording = false; recordInfo = "saved " + rows + " reads to " + path; SetLiveStatus((live != null ? liveRate + "   |   " : "") + recordInfo); UpdateLiveButtons(); });
            };
            r.LinkLost += delegate(string why)
            {
                Post(delegate
                {
                    if (r != live) return;
                    SetLiveState("\u25CF  Link lost, reconnecting...", LogViewerTheme.Red);
                    SetLiveStatus(why + (recordInfo.Length > 0 ? "   |   " + recordInfo : ""));
                });
            };
            r.Ended += delegate(string error)
            {
                Post(delegate
                {
                    if (r != live) return;
                    live = null;
                    StopFramePump();
                    recording = recordPending = false;
                    if (error == null) SetLiveState("Stopped", LogViewerTheme.Dim);
                    else SetLiveState("\u25CF  Stopped: " + error, LogViewerTheme.Red);
                    SetLiveStatus(recordInfo);
                    UpdateLiveButtons();
                    UpdateValues();
                });
            };
            live = r;
            if (dash.Visible) RefreshMapLimits();   // the file open in the suite may have changed
            liveJustStarted = true;
            btnFollow.Checked = true;
            r.Start();
            StartFramePump();
            SetLiveState("\u25CF  Connecting on " + port + "...", LogViewerTheme.Amber);
            SetLiveStatus("");
            UpdateLiveButtons();
            Reload(false);
        }

        /// <summary>
        /// Groups 86..124 (96) are the fast groups of a patched ECU: their raw RAM blocks are decoded with the vars file
        /// used to build the patch (fastdiag_vars.txt). Looked for in the LiveLogger "FastVars" setting,
        /// then next to the exe, else asked for. Null when cancelled or invalid.
        /// </summary>
        internal static FastGroup LoadFastGroup(IWin32Window owner) { return LoadFastGroup(owner, "fastdiag_vars.txt", null); }

        /// <summary>
        /// As LoadFastGroup(owner), for patching a program: the saved file is used only when fits accepts it, else
        /// defaultName next to the exe (e.g. fastdiag_vars_vm.txt for the EDC15VM+), else the user picks a file.
        /// </summary>
        internal static FastGroup LoadFastGroup(IWin32Window owner, string defaultName, Predicate<FastGroup> fits)
        {
            string path = LiveSetting("FastVars", "");
            if (path.Length > 0 && File.Exists(path) && fits != null)
            {
                try { if (!fits(FastGroup.Load(path))) path = ""; }
                catch (Exception) { path = ""; }
            }
            if (path.Length == 0 || !File.Exists(path))
                path = Path.Combine(Application.StartupPath, defaultName);
            if (!File.Exists(path))
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "Fast group 96: pick the vars file the patch was built with";
                    dlg.Filter = "Fast group vars (*.txt)|*.txt|All files|*.*";
                    if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
                    path = dlg.FileName;
                }
            }
            try
            {
                FastGroup f = FastGroup.Load(path);
                SaveLiveSetting("FastVars", path);
                return f;
            }
            catch (Exception e)
            {
                MessageBox.Show(owner, e.Message, "Fast group vars");
                return null;
            }
        }

        void LiveStop()
        {
            if (live == null) return;
            live.Stop();
            SetLiveState("Stopping...", LogViewerTheme.Amber);
        }

        void ToggleRecord()
        {
            if (live == null) return;
            if (recording || recordPending)
            {
                live.StopRecording();
                recordPending = false;
            }
            else
            {
                string groups = string.Join("-", ParseGroups(txtLiveGroups.Text).ConvertAll(g => g.ToString("000")).ToArray());
                if (groups.Length > 40) groups = groups.Substring(0, 40);
                string path = Path.Combine(LiveFolder, "LOG-01-" + groups + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".CSV");
                live.StartRecording(path);
                recordPending = true;
                SetLiveStatus(liveRate + "   |   recording starts after one read of every group");
            }
            UpdateLiveButtons();
        }

        void AddLiveMarker()
        {
            if (live == null || liveLog == null) return;
            markerCount++;
            string text = "M" + markerCount;
            LogMarker m = new LogMarker();
            m.Time = liveLastT;
            m.Text = text;
            liveLog.Markers.Add(m);
            live.AddMarker(text);
            graph.Invalidate();
        }

        // ---------- data ----------

        LogChannel NewLiveChannel(string name, string unit, byte group)
        {
            LogChannel c = new LogChannel();
            c.Log = liveLog;
            c.Name = name;
            c.Unit = unit ?? "";
            c.Spec = "";
            c.Group = group.ToString("000");
            c.Visible = true;
            c.Time = new double[0];
            c.Value = new double[0];
            c.Min = double.MaxValue;
            c.Max = double.MinValue;

            int count = 0;
            foreach (LogChannel o in AllChannels()) count++;
            c.Color = LogGraph.Palette[count % LogGraph.Palette.Length];
            // one pane per unit, as for a file
            string key = c.Unit.Length > 0 ? c.Unit.ToLowerInvariant() : "\0" + c.Name;
            int pane = -1;
            foreach (LogChannel o in liveLog.Channels)
                if ((o.Unit.Length > 0 ? o.Unit.ToLowerInvariant() : "\0" + o.Name) == key) { pane = o.Pane; break; }
            if (pane < 0) pane = count == 0 ? 0 : graph.PaneCount;
            if (count == 0) graph.PaneCount = 1;
            c.Pane = pane;
            if (pane >= graph.PaneCount) graph.PaneCount = pane + 1;
            liveLog.Channels.Add(c);
            return c;
        }

        void LiveGroup(byte g, double t, List<MeasuredValue> values, string error, double rate)
        {
            if (liveLog == null) return;
            liveLastT = t;
            double offset = t - liveClock.Elapsed.TotalSeconds;
            if (double.IsNaN(readerOffset) || offset > readerOffset) readerOffset = offset;
            int known = 0;
            if (values != null) foreach (MeasuredValue mv in values) if (mv.Known) known++;
            liveReads.Enqueue(new KeyValuePair<double, int>(t, known));
            while (liveReads.Count > 1 && t - liveReads.Peek().Key > 3) liveReads.Dequeue();
            double span = t - liveReads.Peek().Key, perSec = 0;
            if (span > 0)
            {
                int sum = 0;
                bool first = true;
                foreach (KeyValuePair<double, int> e in liveReads) { if (!first) sum += e.Value; first = false; }
                perSec = sum / span;
            }
            liveRate = (rate * liveMinShare).ToString("0.0", CultureInfo.InvariantCulture) + " Hz per value, "
                + perSec.ToString("0", CultureInfo.InvariantCulture) + " values/s";
            if (error == null && live != null) SetLiveState("\u25CF  Reading", LogViewerTheme.Green);
            if (!recordPending) SetLiveStatus(liveRate + (recordInfo.Length > 0 ? "   |   " + recordInfo : "")
                + (error != null ? "   |   group " + g.ToString("000") + ": " + error : ""));
            if (values == null) return;

            bool added = false;
            for (int i = 0; i < values.Count; i++)
            {
                MeasuredValue v = values[i];
                if (!v.Known) continue;
                string name = v.Name ?? LiveLogWriter.FieldName(g, i);
                LiveSeries s;
                if (!liveSeries.TryGetValue(name, out s))
                {
                    s = new LiveSeries();
                    s.Channel = NewLiveChannel(name, v.Unit, g);
                    s.Group = g;
                    s.Index = i;
                    liveSeries[name] = s;
                    added = true;
                }
                s.T.Add(t);
                s.V.Add(v.Value);
                LogChannel c = s.Channel;
                c.Time = s.T.ToArray();
                c.Value = s.V.ToArray();
                if (v.Value < c.Min) c.Min = v.Value;
                if (v.Value > c.Max) c.Max = v.Value;
            }
            if (!recording) liveUnsaved = true;
            if (!graph.Logs.Contains(liveLog)) return;
            if (added)
            {
                liveLog.Channels.Sort(delegate(LogChannel a, LogChannel b) { return string.CompareOrdinal(a.Name, b.Name); });
                Reload(false);
            }
            if (!btnFollow.Checked) graph.Invalidate();   // following: the next frame draws it
            listDirty = true;
            dashDirty = true;
        }

        /// <summary>The reader's clock now: the newest sample time plus the time since it was read.</summary>
        double LiveNow()
        {
            if (live == null || double.IsNaN(readerOffset)) return liveLastT;
            return Math.Max(liveLastT, liveClock.Elapsed.TotalSeconds + readerOffset);
        }

        /// <summary>Slides the view to the reader's clock, keeping its width (30 s at the start).</summary>
        void Follow()
        {
            double now = Math.Max(LiveNow(), lastFrameT);
            lastFrameT = now;
            double w = graph.ViewEnd - graph.ViewStart;
            if (liveJustStarted || !(w > 0)) { w = 30; liveJustStarted = false; }
            settingView = true;
            graph.SetView(now - w * 0.98, now + w * 0.02);
            settingView = false;
            lastViewWidth = w;
            listDirty = true;
        }

        void StartFramePump()
        {
            framePosted = 0;
            Thread pump = null;
            pump = new Thread(delegate()
            {
                // One frame every k refreshes, k chosen for ~60 frames/s (60 Hz: every refresh, 144: every
                // 2nd, 240: every 4th): a steady cadence locked to the screen. The view moves ~50 px/s, so more
                // frames would only load the UI thread (a full-screen frame takes ~7 ms).
                Stopwatch clock = Stopwatch.StartNew();
                double last = 0, period = 1000.0 / 60;   // refresh period in ms, averaged
                int count = 0;
                while (framePump == pump)
                {
                    bool vsync;
                    try { vsync = DwmFlush() == 0; } catch (Exception) { vsync = false; }
                    if (!vsync) Thread.Sleep(15);   // composition off (not on Windows 8+): ~60 Hz anyway
                    double now = clock.Elapsed.TotalMilliseconds;
                    period = Math.Max(2, Math.Min(50, period * 0.95 + (now - last) * 0.05));
                    last = now;
                    int k = Math.Max(1, (int)Math.Round(1000.0 / 60 / period));
                    if (++count < k) continue;
                    count = 0;
                    if (framePump == pump && Interlocked.CompareExchange(ref framePosted, 1, 0) == 0)
                        try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new MethodInvoker(LiveFrame)); else framePosted = 0; }
                        catch (InvalidOperationException) { framePosted = 0; }
                }
            });
            pump.IsBackground = true;
            pump.Name = "Live frames";
            framePump = pump;
            pump.Start();
        }

        void StopFramePump()
        {
            framePump = null;
        }

        /// <summary>One display refresh while live: the followed view, then the list at most 10 times a second.</summary>
        void LiveFrame()
        {
            framePosted = 0;
            if (replaying) { ReplayFrame(); return; }
            if (live == null || liveLog == null || !graph.Logs.Contains(liveLog)) return;
            if (btnFollow.Checked && !double.IsNaN(readerOffset))
            {
                Follow();
                graph.Update();   // paint now, in step with the refresh
            }
            long ms = liveClock.ElapsedMilliseconds;
            DashFrame(ms);
            if (listDirty) traceDirty = true;   // new samples: the map viewers redraw the trace
            if (listDirty && ms - lastListMs >= 100)
            {
                listDirty = false;
                lastListMs = ms;
                UpdateValues();
                UpdateStats();
            }
        }

        /// <summary>A pan (same width, end moved back) turns Follow off; a zoom keeps it.</summary>
        void LiveViewChanged()
        {
            if (settingView || live == null || !btnFollow.Checked) return;
            double w = graph.ViewEnd - graph.ViewStart;
            bool sameWidth = Math.Abs(w - lastViewWidth) <= lastViewWidth * 0.01;
            if (sameWidth && graph.ViewEnd < liveLastT - w * 0.05) btnFollow.Checked = false;
            lastViewWidth = w;
        }

        /// <summary>While following a live run, the list shows the newest value of each live channel.</summary>
        string LiveValue(LogChannel c)
        {
            if (live == null || c.Log != liveLog || !btnFollow.Checked || c.Value.Length == 0) return null;
            return LogGraph.FormatValue(c.Value[c.Value.Length - 1]);
        }

        bool IsLiveRunning(LogFile log) { return live != null && log == liveLog; }

        // ---------- save a stopped run ----------

        /// <summary>The live run is still shown and has values.</summary>
        bool LiveRunHasData()
        {
            if (liveLog == null || !graph.Logs.Contains(liveLog)) return false;
            foreach (LiveSeries s in liveSeries.Values) if (s.T.Count > 0) return true;
            return false;
        }

        /// <summary>
        /// Before the live run is discarded (new Start, closing it or the viewer, Open): when it has reads
        /// that were not recorded nor saved, asks to save it. False = the user cancelled, keep it.
        /// </summary>
        internal bool ConfirmDiscardLive()
        {
            if (!liveUnsaved || !LiveRunHasData()) return true;
            DialogResult r = MessageBox.Show(this, "The live run " + liveLog.Name + " was not recorded.\n\nSave it before it is discarded?",
                "Live", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return SaveLiveRun();
            liveUnsaved = false;   // No: discarded, do not ask again
            return true;
        }

        /// <summary>
        /// Writes the live run from memory to a VCDS-style .CSV with LiveLogWriter (same layout as Record):
        /// one row per group read, markers on the read they were added at. False when cancelled or failed.
        /// </summary>
        bool SaveLiveRun()
        {
            // Save... is only enabled once stopped; closing the viewer while reading saves what was read so far
            if (!LiveRunHasData()) return false;

            string path;
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                var groups = new List<byte>();
                foreach (LiveSeries s in liveSeries.Values) if (s.T.Count > 0 && !groups.Contains(s.Group)) groups.Add(s.Group);
                groups.Sort();
                string names = string.Join("-", groups.ConvertAll(g => g.ToString("000")).ToArray());
                if (names.Length > 40) names = names.Substring(0, 40);
                dlg.Title = "Save the live run";
                dlg.Filter = "VCDS logs (*.csv)|*.csv|All files (*.*)|*.*";
                dlg.FileName = "LOG-01-" + names + "-" + liveStarted.ToString("yyyyMMdd-HHmmss") + ".CSV";
                try
                {
                    Directory.CreateDirectory(LiveFolder);
                    dlg.InitialDirectory = LiveFolder;
                }
                catch (Exception) { }
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;
                path = dlg.FileName;
            }

            try
            {
                int rows = WriteLiveRun(path, liveLog.Ecu, liveStarted, liveSeries.Values, liveLog.Markers);
                recordInfo = "saved " + rows + " reads to " + path;
                liveUnsaved = false;
                SetLiveStatus(recordInfo);
                return true;
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "The live run could not be saved:\n\n" + e.Message, "Live", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        /// <summary>
        /// Writes live series to a VCDS-style .CSV with LiveLogWriter (same layout as Record): groups in the
        /// order they were first read, one row per group read in time order, each marker on the first read
        /// at or after it (markers on the same read are joined; markers after the last read go on it).
        /// Returns the number of rows.
        /// </summary>
        static int WriteLiveRun(string path, string ecu, DateTime started, ICollection<LiveSeries> series, IList<LogMarker> logMarkers)
        {
            var first = new Dictionary<byte, double>();
            var byGroup = new Dictionary<byte, List<LiveSeries>>();
            foreach (LiveSeries s in series)
            {
                if (s.T.Count == 0) continue;
                double t0;
                if (!first.TryGetValue(s.Group, out t0) || s.T[0] < t0) first[s.Group] = s.T[0];
                List<LiveSeries> l;
                if (!byGroup.TryGetValue(s.Group, out l)) byGroup[s.Group] = l = new List<LiveSeries>();
                l.Add(s);
            }
            var groups = new List<byte>(first.Keys);
            groups.Sort(delegate(byte a, byte b) { int c = first[a].CompareTo(first[b]); return c != 0 ? c : a.CompareTo(b); });

            // header: per group, one field per value position (a position never known stays empty)
            var fields = new Dictionary<byte, List<MeasuredValue>>();
            foreach (byte g in groups)
            {
                int n = 0;
                foreach (LiveSeries s in byGroup[g]) n = Math.Max(n, s.Index + 1);
                var f = new List<MeasuredValue>();
                for (int i = 0; i < n; i++) f.Add(new MeasuredValue());
                foreach (LiveSeries s in byGroup[g])
                {
                    MeasuredValue v = new MeasuredValue();
                    v.Known = true;
                    v.Unit = s.Channel.Unit;
                    v.Name = s.Channel.Name == LiveLogWriter.FieldName(g, s.Index) ? null : s.Channel.Name;
                    f[s.Index] = v;
                }
                fields[g] = f;
            }

            // rows: every read time of every group, in time order
            var rows = new List<KeyValuePair<double, byte>>();
            var valueAt = new Dictionary<LiveSeries, Dictionary<double, double>>();
            foreach (byte g in groups)
            {
                var times = new SortedDictionary<double, bool>();
                foreach (LiveSeries s in byGroup[g])
                {
                    var d = new Dictionary<double, double>();
                    for (int i = 0; i < s.T.Count; i++) { d[s.T[i]] = s.V[i]; times[s.T[i]] = true; }
                    valueAt[s] = d;
                }
                foreach (double t in times.Keys) rows.Add(new KeyValuePair<double, byte>(t, g));
            }
            rows.Sort(delegate(KeyValuePair<double, byte> a, KeyValuePair<double, byte> b)
            {
                int c = a.Key.CompareTo(b.Key);
                return c != 0 ? c : groups.IndexOf(a.Value).CompareTo(groups.IndexOf(b.Value));
            });
            var markers = new List<LogMarker>(logMarkers);
            markers.Sort(delegate(LogMarker a, LogMarker b) { return a.Time.CompareTo(b.Time); });

            int m = 0, r = 0;
            using (LiveLogWriter w = new LiveLogWriter(path, ecu, groups, fields, started))
            {
                foreach (KeyValuePair<double, byte> row in rows)
                {
                    List<MeasuredValue> values = new List<MeasuredValue>(fields[row.Value]);
                    for (int i = 0; i < values.Count; i++)
                    {
                        MeasuredValue v = values[i];
                        v.Known = false;
                        values[i] = v;
                    }
                    foreach (LiveSeries s in byGroup[row.Value])
                    {
                        double v;
                        if (!valueAt[s].TryGetValue(row.Key, out v)) continue;
                        MeasuredValue mv = values[s.Index];
                        mv.Known = true;
                        mv.Value = v;
                        values[s.Index] = mv;
                    }
                    bool last = ++r == rows.Count;
                    var due = new List<string>();
                    while (m < markers.Count && (last || markers[m].Time <= row.Key + 1e-9)) due.Add(markers[m++].Text);
                    string marker = due.Count > 0 ? string.Join(" ", due.ToArray()) : null;
                    w.Write(row.Value, row.Key, values, marker);
                }
                return w.Rows;
            }
        }
    }
}
