using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VAGSuite
{
    /// <summary>Log viewer for VCDS measuring-block logs, laid out like the MaxxECU one:
    /// channel list with the values at the cursor on the left, stacked panes on the right.</summary>
    public partial class frmLogViewer : Form
    {
        static frmLogViewer instance;

        /// <summary>Shows the viewer (one window), optionally loading files into it.</summary>
        public static void ShowViewer(string[] files)
        {
            if (instance == null || instance.IsDisposed) instance = new frmLogViewer();
            if (Host != null) Host(instance);              // in the suite's centre area (or its own window when detached)
            else
            {
                instance.Show();
                if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
                instance.Activate();
            }
            if (files != null && files.Length > 0) instance.AddFiles(files);
        }

        readonly LogGraph graph = new LogGraph();
        readonly ListView list = new ListView();
        readonly ImageList swatches = new ImageList();
        readonly Label info = new Label();
        readonly ToolStripStatusLabel status = new ToolStripStatusLabel();
        StatusStrip statusStrip;
        readonly ToolStripButton btnFitY = new ToolStripButton("Fit Y to view");
        readonly ContextMenuStrip listMenu = new ContextMenuStrip();
        // The list follows the cursor at most every 25 ms, from the cursor event itself: redrawing
        // it on every mouse move made dragging jerky, and a timer alone lags (WM_TIMER waits while
        // mouse moves keep arriving). The timer only shows the last position once the mouse stops.
        readonly Timer valuesTimer = new Timer();
        readonly System.Diagnostics.Stopwatch sinceValues = System.Diagnostics.Stopwatch.StartNew();
        bool filling;

        public frmLogViewer()
        {
            Text = "Log viewer";
            Font = new Font("Tahoma", 8.25f);
            Size = new Size(1280, 780);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // toolbar
            ToolStrip tools = new ToolStrip();
            tools.GripStyle = ToolStripGripStyle.Hidden;
            tools.Items.Add(Button("Open...", "Open logs, closing the current ones", delegate { OpenLogs(true); }));
            tools.Items.Add(Button("Add...", "Add logs to compare (drawn dashed, Ctrl+drag lines them up)", delegate { OpenLogs(false); }));
            tools.Items.Add(Button("Close log", "Close the log of the selected channel", delegate { CloseActiveLog(); }));
            tools.Items.Add(new ToolStripSeparator());
            tools.Items.Add(Button("Fit", "Show the whole log (double click)", delegate { graph.ZoomFit(); }));
            tools.Items.Add(Button("Zoom +", "Zoom in (wheel, + key)", delegate { graph.Zoom(0.67, Center()); }));
            tools.Items.Add(Button("Zoom -", "Zoom out (wheel, - key)", delegate { graph.Zoom(1.5, Center()); }));
            tools.Items.Add(Button("Zoom to selection", "Shift+drag selects a range (Z key)", delegate { graph.ZoomToSelection(); }));
            btnFitY.CheckOnClick = true;
            btnFitY.ToolTipText = "Scale the Y axes on the visible range instead of the whole log";
            btnFitY.CheckedChanged += delegate { graph.FitYToView = btnFitY.Checked; graph.Invalidate(); };
            tools.Items.Add(btnFitY);
            tools.Items.Add(new ToolStripSeparator());
            tools.Items.Add(Button("One pane per unit", "Lay the channels out again, one pane per unit", delegate { AutoLayout(); }));
            tools.Items.Add(Button("All in one pane", "Put every channel in one pane", delegate { OnePane(); }));
            ToolStripLabel help = new ToolStripLabel("click: cursor   ←/→: sample   wheel: zoom   right drag: pan   Shift+drag: select   Ctrl+drag: shift log");
            help.Alignment = ToolStripItemAlignment.Right;
            help.ForeColor = LogViewerTheme.Dim;
            tools.Items.Add(help);
            for (int i = 3; i < tools.Items.Count; i++) graphItems.Add(tools.Items[i]);   // Fit... to the help
            // shown with the dashboard too (the trace follows a replay there)
            ToolStripButton btnTrace = new ToolStripButton("Map trace");
            btnTrace.CheckOnClick = true;
            btnTrace.Checked = LogTrace.Enabled;
            btnTrace.ToolTipText = "Trace the logs on every open map viewer (cursor, trail, interpolated value)";
            btnTrace.CheckedChanged += delegate { LogTrace.Enabled = btnTrace.Checked; };
            EventHandler traceSync = delegate { if (btnTrace.Checked != LogTrace.Enabled) btnTrace.Checked = LogTrace.Enabled; };
            LogTrace.Changed += traceSync;
            FormClosed += delegate { LogTrace.Changed -= traceSync; };
            tools.Items.Insert(3, new ToolStripSeparator());   // before Fit...: after the Live, Graph / Dashboard and Replay items inserted later
            tools.Items.Insert(4, btnTrace);

            // channel list
            list.View = View.Details;
            list.CheckBoxes = true;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = true;
            list.Dock = DockStyle.Fill;
            swatches.ColorDepth = ColorDepth.Depth32Bit;
            list.SmallImageList = swatches;
            list.ShowItemToolTips = true;
            list.Columns.Add("Channel", 150);
            list.Columns.Add("Value", 58, HorizontalAlignment.Right);
            list.Columns.Add("Unit", 56);
            list.Columns.Add("Min", 52, HorizontalAlignment.Right);
            list.Columns.Add("Max", 52, HorizontalAlignment.Right);
            list.Columns.Add("Avg", 52, HorizontalAlignment.Right);
            list.Columns.Add("Pane", 44, HorizontalAlignment.Right);
            list.ItemChecked += list_ItemChecked;
            list.SelectedIndexChanged += delegate { UpdateActiveLog(); };
            list.DoubleClick += delegate { PickColor(); };
            list.ContextMenuStrip = listMenu;
            listMenu.Opening += listMenu_Opening;

            info.Dock = DockStyle.Bottom;
            info.Height = 64;
            info.Padding = new Padding(4);
            info.ForeColor = LogViewerTheme.Dim;
            info.BackColor = LogViewerTheme.Panel;

            graph.Dock = DockStyle.Fill;
            valuesTimer.Interval = 30;
            valuesTimer.Tick += delegate { valuesTimer.Stop(); UpdateValues(); };
            graph.CursorMoved += delegate
            {
                traceDirty = true;
                if (sinceValues.ElapsedMilliseconds >= 25)
                {
                    valuesTimer.Stop();
                    UpdateValues();
                    list.Update();
                    statusStrip.Update();
                }
                else if (!valuesTimer.Enabled) valuesTimer.Start();
            };
            FormClosed += delegate { valuesTimer.Dispose(); };
            graph.ViewChanged += delegate { if (!settingView) UpdateStats(); traceDirty = true; };   // live follow: LiveFrame updates them
            graph.SelectionChanged += delegate { UpdateStats(); traceDirty = true; };
            graph.OffsetChanged += delegate { UpdateInfo(); traceDirty = true; };
            traceTimer.Interval = 40;   // the map viewers redraw the trace at most 25 times a second
            traceTimer.Tick += delegate { if (traceDirty) PublishTrace(); };
            traceTimer.Start();
            FormClosed += delegate { traceTimer.Dispose(); LogTrace.Publish(new List<LogFile>(), double.NaN, 0, 0); };

            split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.BackColor = LogViewerTheme.Line;   // the splitter: a thin line between list and graph
            split.SplitterWidth = 3;
            split.Panel1.BackColor = LogViewerTheme.Panel;
            split.FixedPanel = FixedPanel.Panel1;
            split.Panel1.Controls.Add(list);
            split.Panel1.Controls.Add(info);
            split.Panel2.Controls.Add(graph);

            statusStrip = new StatusStrip();
            status.Spring = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            statusStrip.Items.Add(status);

            BackColor = LogViewerTheme.Back;
            ForeColor = LogViewerTheme.Text;
            LogViewerTheme.StyleStrip(tools);
            LogViewerTheme.StyleStrip(statusStrip);
            LogViewerTheme.StyleList(list);
            listMenu.Renderer = tools.Renderer;
            Controls.Add(split);
            Controls.Add(CreateLiveBar(tools));
            InitDashboard(tools);
            InitReplay(tools);
            InitHost(tools);
            Controls.Add(tools);
            Controls.Add(statusStrip);
            split.SplitterDistance = 470;

            DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += delegate(object s, DragEventArgs e) { AddFiles((string[])e.Data.GetData(DataFormats.FileDrop)); };
            UpdateInfo();
        }

        static ToolStripButton Button(string text, string tip, EventHandler click)
        {
            ToolStripButton b = new ToolStripButton(text);
            b.ToolTipText = tip;
            b.Click += click;
            return b;
        }

        double Center()
        {
            return double.IsNaN(graph.CursorTime) ? (graph.ViewStart + graph.ViewEnd) / 2 : graph.CursorTime;
        }

        readonly Timer traceTimer = new Timer();
        bool traceDirty;

        /// <summary>Tells the open map viewers what to trace: the logs, the cursor (while following
        /// a live run: the newest sample), and the selection (or the visible range).</summary>
        void PublishTrace()
        {
            traceDirty = false;
            double t0 = graph.HasSelection ? graph.SelectionStart : graph.ViewStart;
            double t1 = graph.HasSelection ? graph.SelectionEnd : graph.ViewEnd;
            double cursor = live != null && liveLog != null && btnFollow.Checked && !replaying ? liveLastT : graph.CursorTime;
            LogTrace.Publish(graph.Logs, cursor, t0, t1);
        }

        // ---------- files ----------

        static string LastFolder
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\VAGEDCSuitePlus"))
                        if (k != null) return k.GetValue("LogViewerFolder", "") as string;
                }
                catch { }
                return "";
            }
            set
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\VAGEDCSuitePlus"))
                        k.SetValue("LogViewerFolder", value);
                }
                catch { }
            }
        }

        void OpenLogs(bool replace)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = replace ? "Open logs" : "Add logs";
                dlg.Filter = "VCDS logs (*.csv)|*.csv|All files (*.*)|*.*";
                dlg.Multiselect = true;
                string folder = LastFolder;
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) dlg.InitialDirectory = folder;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                LastFolder = Path.GetDirectoryName(dlg.FileNames[0]);
                if (replace)
                {
                    if (liveLog != null && graph.Logs.Contains(liveLog) && !IsLiveRunning(liveLog) && !ConfirmDiscardLive()) return;
                    graph.Logs.RemoveAll(delegate(LogFile l) { return !IsLiveRunning(l); });
                    UpdateLiveButtons();
                }
                AddFiles(dlg.FileNames);
            }
        }

        public void AddFiles(string[] files)
        {
            List<string> errors = new List<string>();
            foreach (string f in files)
            {
                try
                {
                    LogFile log = VcdsLogReader.Read(f);
                    // a second log starts where the first does, so pulls overlay
                    if (graph.Logs.Count > 0) log.Offset = graph.Logs[0].StartTime + graph.Logs[0].Offset - log.StartTime;
                    AssignLayout(log);
                    graph.Logs.Add(log);
                }
                catch (Exception ex)
                {
                    errors.Add(Path.GetFileName(f) + ": " + ex.Message);
                }
            }
            if (errors.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, errors.ToArray()), "Log viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Reload(true);
        }

        void CloseActiveLog()
        {
            LogFile log = SelectedLog();
            if (log == null && graph.Logs.Count > 0) log = graph.Logs[graph.Logs.Count - 1];
            if (log == null) return;
            if (IsLiveRunning(log)) { status.Text = "Stop the live reading before closing its log."; return; }
            if (log == liveLog && !ConfirmDiscardLive()) return;
            graph.Logs.Remove(log);
            CompactPanes();
            Reload(false);
            UpdateLiveButtons();
        }

        LogFile SelectedLog()
        {
            if (list.SelectedItems.Count > 0) return ((LogChannel)list.SelectedItems[0].Tag).Log;
            return null;
        }

        // ---------- layout ----------

        IEnumerable<LogChannel> AllChannels()
        {
            foreach (LogFile log in graph.Logs)
                foreach (LogChannel c in log.Channels) yield return c;
        }

        /// <summary>Colors and panes for a new log: a channel already shown by another log keeps
        /// its color and pane; otherwise one pane per unit.</summary>
        void AssignLayout(LogFile log)
        {
            int usedColors = 0;
            foreach (LogChannel c in AllChannels()) usedColors++;
            Dictionary<string, int> unitPane = new Dictionary<string, int>();
            foreach (LogChannel c in log.Channels)
            {
                LogChannel same = null;
                foreach (LogChannel o in AllChannels())
                    if (o.Name == c.Name && o.Unit == c.Unit) { same = o; break; }
                if (same != null)
                {
                    c.Color = same.Color;
                    c.Pane = same.Pane;
                    c.Visible = same.Visible;
                    continue;
                }
                c.Color = LogGraph.Palette[usedColors++ % LogGraph.Palette.Length];
                string key = c.Unit.Length > 0 ? c.Unit.ToLowerInvariant() : "\0" + c.Name;
                int pane;
                if (!unitPane.TryGetValue(key, out pane))
                {
                    pane = graph.Logs.Count == 0 ? unitPane.Count : graph.PaneCount + unitPane.Count;
                    unitPane[key] = pane;
                }
                c.Pane = pane;
            }
            int max = 0;
            foreach (LogChannel c in log.Channels) max = Math.Max(max, c.Pane + 1);
            if (graph.Logs.Count == 0) graph.PaneCount = Math.Max(1, max);
            else graph.PaneCount = Math.Max(graph.PaneCount, max);
        }

        void AutoLayout()
        {
            Dictionary<string, int> unitPane = new Dictionary<string, int>();
            foreach (LogChannel c in AllChannels())
            {
                if (!c.Visible) continue;
                string key = c.Unit.Length > 0 ? c.Unit.ToLowerInvariant() : "\0" + c.Name;
                int pane;
                if (!unitPane.TryGetValue(key, out pane)) { pane = unitPane.Count; unitPane[key] = pane; }
                c.Pane = pane;
            }
            foreach (LogChannel c in AllChannels()) if (!c.Visible) c.Pane = 0;
            graph.PaneCount = Math.Max(1, unitPane.Count);
            Reload(false);
        }

        void OnePane()
        {
            foreach (LogChannel c in AllChannels()) c.Pane = 0;
            graph.PaneCount = 1;
            Reload(false);
        }

        /// <summary>Removes panes no visible channel uses.</summary>
        void CompactPanes()
        {
            int n = graph.PaneCount;
            bool[] used = new bool[n];
            foreach (LogChannel c in AllChannels()) if (c.Visible && c.Pane < n) used[c.Pane] = true;
            int[] map = new int[n];
            int k = 0;
            for (int p = 0; p < n; p++) map[p] = used[p] ? k++ : -1;
            foreach (LogChannel c in AllChannels())
                c.Pane = c.Pane < n && map[c.Pane] >= 0 ? map[c.Pane] : 0;
            graph.PaneCount = Math.Max(1, k);
        }

        void MoveSelected(int pane)
        {
            foreach (ListViewItem it in list.SelectedItems)
            {
                LogChannel c = (LogChannel)it.Tag;
                c.Pane = pane;
                c.Visible = true;
            }
            if (pane >= graph.PaneCount) graph.PaneCount = pane + 1;
            CompactPanes();
            Reload(false);
        }

        void listMenu_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            listMenu.Items.Clear();
            if (list.SelectedItems.Count == 0) { e.Cancel = true; return; }
            ToolStripMenuItem move = new ToolStripMenuItem("Move to pane");
            for (int p = 0; p < graph.PaneCount; p++)
            {
                int pane = p;
                move.DropDownItems.Add("Pane " + (p + 1), null, delegate { MoveSelected(pane); });
            }
            move.DropDownItems.Add("New pane", null, delegate { MoveSelected(graph.PaneCount); });
            listMenu.Items.Add(move);
            listMenu.Items.Add("Color...", null, delegate { PickColor(); });
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add("Show only these", null, delegate
            {
                List<LogChannel> keep = new List<LogChannel>();
                foreach (ListViewItem it in list.SelectedItems) keep.Add((LogChannel)it.Tag);
                foreach (LogChannel c in AllChannels()) c.Visible = keep.Contains(c);
                CompactPanes();
                Reload(false);
            });
            listMenu.Items.Add("Show all", null, delegate
            {
                foreach (LogChannel c in AllChannels()) c.Visible = true;
                Reload(false);
            });
        }

        void PickColor()
        {
            if (list.SelectedItems.Count == 0) return;
            LogChannel first = (LogChannel)list.SelectedItems[0].Tag;
            using (ColorDialog dlg = new ColorDialog())
            {
                dlg.Color = first.Color;
                dlg.FullOpen = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                foreach (ListViewItem it in list.SelectedItems) ((LogChannel)it.Tag).Color = dlg.Color;
            }
            Reload(false);
        }

        // ---------- list ----------

        void Reload(bool fit)
        {
            filling = true;
            UpdateReplayButtons();
            list.BeginUpdate();
            list.Items.Clear();
            list.Groups.Clear();
            foreach (Image im in swatches.Images) im.Dispose();
            swatches.Images.Clear();
            foreach (LogFile log in graph.Logs)
            {
                ListViewGroup grp = new ListViewGroup(log.Name + "   (" + log.Ecu + ")");
                list.Groups.Add(grp);
                foreach (LogChannel c in log.Channels)
                {
                    Bitmap bmp = new Bitmap(16, 16);
                    using (Graphics g = Graphics.FromImage(bmp))
                    using (Brush b = new SolidBrush(c.Color))
                    {
                        g.Clear(Color.Transparent);
                        g.FillRectangle(b, 2, 4, 12, 8);
                        g.DrawRectangle(Pens.DimGray, 2, 4, 11, 7);
                    }
                    swatches.Images.Add(bmp);
                    ListViewItem it = new ListViewItem(c.Name, swatches.Images.Count - 1, grp);
                    it.SubItems.Add("");
                    it.SubItems.Add(c.Unit);
                    it.SubItems.Add("");
                    it.SubItems.Add("");
                    it.SubItems.Add("");
                    it.SubItems.Add((c.Pane + 1).ToString());
                    it.Checked = c.Visible;
                    it.Tag = c;
                    it.ToolTipText = c.Name + (c.Group.Length > 0 ? "  (group " + c.Group + ")" : "") +
                        (c.Spec.Length > 0 ? "\nSpec: " + c.Spec : "") + "\n" + c.Time.Length + " samples";
                    list.Items.Add(it);
                }
            }
            list.EndUpdate();
            filling = false;
            UpdateActiveLog();
            if (fit) graph.ZoomFit();
            graph.Invalidate();
            UpdateValues();
            UpdateStats();
            UpdateInfo();
            UpdateDashChannels();
            traceDirty = true;
        }

        void list_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (filling) return;
            LogChannel c = (LogChannel)e.Item.Tag;
            c.Visible = e.Item.Checked;
            graph.Invalidate();
        }

        void UpdateActiveLog()
        {
            LogFile log = SelectedLog();
            graph.ActiveLog = log ?? (graph.Logs.Count > 0 ? graph.Logs[graph.Logs.Count - 1] : null);
            UpdateInfo();
        }

        void UpdateValues()
        {
            sinceValues.Reset();
            sinceValues.Start();
            double t = graph.CursorTime;
            foreach (ListViewItem it in list.Items)
            {
                LogChannel c = (LogChannel)it.Tag;
                string v = LiveValue(c) ?? (double.IsNaN(t) ? "" : LogGraph.FormatValue(c.ValueAt(t - c.Log.Offset)));
                if (it.SubItems[1].Text != v) it.SubItems[1].Text = v;
            }
            if (dash.Visible) dash.Invalidate();
            UpdateStatus();
        }

        /// <summary>Min / max / average over the selection, or the visible range without one.</summary>
        void UpdateStats()
        {
            double t0 = graph.HasSelection ? graph.SelectionStart : graph.ViewStart;
            double t1 = graph.HasSelection ? graph.SelectionEnd : graph.ViewEnd;
            list.BeginUpdate();
            foreach (ListViewItem it in list.Items)
            {
                LogChannel c = (LogChannel)it.Tag;
                double mn, mx, avg;
                bool any = c.RangeStats(t0 - c.Log.Offset, t1 - c.Log.Offset, out mn, out mx, out avg);
                SetText(it, 3, any ? LogGraph.FormatValue(mn) : "");
                SetText(it, 4, any ? LogGraph.FormatValue(mx) : "");
                SetText(it, 5, any ? LogGraph.FormatValue(avg) : "");
                SetText(it, 6, (c.Pane + 1).ToString());
            }
            list.EndUpdate();
            list.Columns[3].Text = graph.HasSelection ? "Min (sel)" : "Min";
            list.Columns[4].Text = graph.HasSelection ? "Max (sel)" : "Max";
            list.Columns[5].Text = graph.HasSelection ? "Avg (sel)" : "Avg";
            UpdateStatus();
        }

        static void SetText(ListViewItem it, int i, string s)
        {
            if (it.SubItems[i].Text != s) it.SubItems[i].Text = s;
        }

        void UpdateStatus()
        {
            string s = "";
            if (!double.IsNaN(graph.CursorTime)) s += "Cursor " + graph.CursorTime.ToString("F2", CultureInfo.InvariantCulture) + " s";
            if (graph.HasSelection)
                s += "    Selection " + graph.SelectionStart.ToString("F2", CultureInfo.InvariantCulture) + " - " +
                     graph.SelectionEnd.ToString("F2", CultureInfo.InvariantCulture) + " s  (" +
                     (graph.SelectionEnd - graph.SelectionStart).ToString("F2", CultureInfo.InvariantCulture) + " s, Z to zoom, Esc to clear)";
            s += "    View " + graph.ViewStart.ToString("F2", CultureInfo.InvariantCulture) + " - " + graph.ViewEnd.ToString("F2", CultureInfo.InvariantCulture) + " s";
            status.Text = s;
        }

        void UpdateInfo()
        {
            if (graph.Logs.Count == 0)
            {
                info.Text = "Open VCDS measuring-block logs (.CSV) with Open..., or drop them on this window.";
                Text = "Log viewer";
                return;
            }
            LogFile log = graph.ActiveLog ?? graph.Logs[0];
            string s = log.Name + "\n" + LogDate(log.Header) + "\n" + log.Ecu;
            if (graph.Logs.Count > 1) s += "\nOffset " + log.Offset.ToString("F2", CultureInfo.InvariantCulture) + " s (Ctrl+drag in the graph to line it up)";
            info.Text = s;
            Text = "Log viewer - " + (graph.Logs.Count == 1 ? graph.Logs[0].Name : graph.Logs.Count + " logs");
        }

        /// <summary>"Friday,07,November,2025,16:34:46:00009-VCID..." gives "07 November 2025 16:34:46".</summary>
        static string LogDate(string header)
        {
            if (header == null) return "";
            string[] p = header.Split(',');
            if (p.Length < 5) return header;
            string time = p[4].Length >= 8 ? p[4].Substring(0, 8) : p[4];
            return p[1] + " " + p[2] + " " + p[3] + " " + time;
        }
    }
}
