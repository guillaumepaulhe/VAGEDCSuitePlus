using System.Collections.Generic;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>
    /// Graph | Dashboard switch of the log viewer. The dashboard shows the live log's channels (or, without
    /// one, the active log's at the cursor) as big tiles; while live it is repainted from the same display
    /// frames as the graph, when a read came in or every 250 ms (for the "no update" greying).
    /// </summary>
    public partial class frmLogViewer
    {
        readonly LiveDashboard dash = new LiveDashboard();
        readonly List<ToolStripItem> graphItems = new List<ToolStripItem>();   // hidden with the graph
        readonly ToolStripButton btnGraphView = new ToolStripButton("Graph");
        readonly ToolStripButton btnDashView = new ToolStripButton("Dashboard");
        readonly ToolStripButton btnResetMinMax = new ToolStripButton("Reset min / max");
        readonly ToolStripButton btnEditDash = new ToolStripButton("Edit");
        SplitContainer split;
        bool dashDirty;
        long lastDashMs;

        void InitDashboard(ToolStrip tools)
        {
            dash.Dock = DockStyle.Fill;
            dash.Visible = false;
            split.Panel2.Controls.Add(dash);
            dash.TileMenu.Renderer = tools.Renderer;
            dash.ValueOf = DashValue;
            dash.AgeOf = DashAge;
            dash.ReloadMapLimits = RefreshMapLimits;

            btnGraphView.ToolTipText = "Channels and graph";
            btnDashView.ToolTipText = "Big values, one tile per channel (right click a tile: size, alerts, hide)";
            btnResetMinMax.ToolTipText = "Min / max of the tiles from now on";
            btnGraphView.Click += delegate { SetDashboard(false); };
            btnDashView.Click += delegate { SetDashboard(true); };
            btnResetMinMax.Click += delegate { dash.ResetMinMax(); };
            btnEditDash.ToolTipText = "Rearrange the tiles: drag a tile onto another to move it; Wide / Narrow and Hide / Show on each tile";
            btnEditDash.CheckOnClick = true;
            btnEditDash.CheckedChanged += delegate
            {
                dash.EditMode = btnEditDash.Checked;
                btnEditDash.Text = btnEditDash.Checked ? "Done" : "Edit";
            };
            int at = tools.Items.IndexOf(btnLiveBar) + 1;
            ToolStripItem[] items = { new ToolStripSeparator(), btnGraphView, btnDashView, btnResetMinMax, btnEditDash };
            foreach (ToolStripItem it in items)
            {
                LogViewerTheme.StyleItem(it);
                tools.Items.Insert(at++, it);
            }
            SetDashboard(LiveSetting("View", "Graph") == "Dashboard");
        }

        void SetDashboard(bool on)
        {
            btnGraphView.Checked = !on;
            btnDashView.Checked = on;
            btnResetMinMax.Visible = on;
            btnEditDash.Visible = on;
            if (!on) btnEditDash.Checked = false;
            foreach (ToolStripItem it in graphItems) it.Visible = !on;
            graph.Visible = !on;
            dash.Visible = on;
            split.Panel1Collapsed = on;
            SaveLiveSetting("View", on ? "Dashboard" : "Graph");
            if (on)
            {
                RefreshMapLimits();
                UpdateDashChannels();
                dash.Focus();
            }
            else graph.Focus();
        }

        /// <summary>The live log while there is one, else the log of the selected channel.</summary>
        IList<LogChannel> DashChannels()
        {
            LogFile log = liveLog != null && graph.Logs.Contains(liveLog) ? liveLog
                : SelectedLog() ?? graph.ActiveLog ?? (graph.Logs.Count > 0 ? graph.Logs[0] : null);
            return log == null ? new List<LogChannel>() : log.Channels;
        }

        /// <summary>Gauges and alerts from the maps of the file open in the suite.</summary>
        void RefreshMapLimits()
        {
            Dictionary<string, MapLimit> limits;
            try { limits = DashMapLimits.Read(); }
            catch (System.Exception) { limits = new Dictionary<string, MapLimit>(); }
            dash.SetMapLimits(limits, DashMapLimits.FileName);
        }

        void UpdateDashChannels()
        {
            dash.SetChannels(DashChannels());
            dash.UpdateMinMax();
            dash.Invalidate();
        }

        double DashValue(LogChannel c)
        {
            int n = c.Value.Length;
            if (IsLiveRunning(c.Log)) return n > 0 ? c.Value[n - 1] : double.NaN;
            double t = graph.CursorTime;
            if (!double.IsNaN(t)) return c.ValueAt(t - c.Log.Offset);
            return n > 0 ? c.Value[n - 1] : double.NaN;
        }

        double DashAge(LogChannel c)
        {
            int n = c.Time.Length;
            return IsLiveRunning(c.Log) && n > 0 ? LiveNow() - c.Time[n - 1] : double.NaN;
        }

        /// <summary>Called on each live display frame.</summary>
        void DashFrame(long ms)
        {
            if (!dash.Visible) return;
            if (!dashDirty && ms - lastDashMs < 250) return;
            dashDirty = false;
            lastDashMs = ms;
            dash.UpdateMinMax();
            dash.Invalidate();
            dash.Update();
        }
    }
}
