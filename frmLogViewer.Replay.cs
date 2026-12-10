using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>
    /// Replay of the open logs at their recorded speed (or x0.25..x8): the cursor moves on the time axis, so the list, the
    /// graph and the dashboard (which shows the values at the cursor when no live run is going) play the log back as it was
    /// recorded. Driven by the live display frames (DwmFlush pump, ~60 frames/s): the cursor time comes from a stopwatch,
    /// not from counting frames, so the speed does not depend on the frame rate. The view slides with the cursor once it
    /// reaches the right edge. A click on the graph while playing goes on from there. Space plays / pauses.
    /// Not while a live run is going.
    /// </summary>
    public partial class frmLogViewer
    {
        readonly ToolStripButton btnReplay = new ToolStripButton();
        readonly ToolStripDropDownButton btnReplaySpeed = new ToolStripDropDownButton();
        readonly ToolStripLabel lblReplay = new ToolStripLabel();
        readonly Stopwatch replayClock = new Stopwatch();
        static readonly double[] ReplaySpeeds = { 0.25, 0.5, 1, 2, 4, 8 };
        bool replaying, settingCursor;
        double replayFrom, replaySpeed = 1;
        long lastReplayDashMs;

        void InitReplay(ToolStrip tools)
        {
            btnReplay.ToolTipText = "Play the logs back at their recorded speed from the cursor (Space); the dashboard follows";
            btnReplay.Click += delegate { if (replaying) ReplayPause(); else ReplayPlay(); };
            btnReplaySpeed.ToolTipText = "Replay speed";
            foreach (double s in ReplaySpeeds)
            {
                double speed = s;
                ToolStripItem it = btnReplaySpeed.DropDownItems.Add(SpeedText(s));
                it.Click += delegate { SetReplaySpeed(speed); };
            }
            double saved;
            if (!double.TryParse(LiveSetting("ReplaySpeed", "1"), NumberStyles.Float, CultureInfo.InvariantCulture, out saved)
                || Array.IndexOf(ReplaySpeeds, saved) < 0) saved = 1;
            replaySpeed = saved;
            btnReplaySpeed.Text = SpeedText(replaySpeed);
            lblReplay.ForeColor = LogViewerTheme.Dim;

            int at = tools.Items.IndexOf(btnEditDash) + 1;
            ToolStripItem[] items = { new ToolStripSeparator(), btnReplay, btnReplaySpeed, lblReplay };
            foreach (ToolStripItem it in items)
            {
                LogViewerTheme.StyleItem(it);
                tools.Items.Insert(at++, it);
            }
            btnReplaySpeed.DropDown.Renderer = tools.Renderer;

            graph.CursorMoved += delegate
            {
                if (replaying && !settingCursor) { replayFrom = graph.CursorTime; replayClock.Reset(); replayClock.Start(); }
                if (!replaying) ShowReplayTime();
            };
            KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Space || e.Modifiers != Keys.None || list.Focused || txtLiveGroups.Focused) return;
                if (replaying) ReplayPause(); else ReplayPlay();
                e.Handled = e.SuppressKeyPress = true;
            };
            FormClosing += delegate { ReplayPause(); };
            UpdateReplayButtons();
        }

        static string SpeedText(double s) { return "x" + s.ToString("0.##", CultureInfo.InvariantCulture); }

        void SetReplaySpeed(double s)
        {
            if (replaying) { replayFrom = ReplayTime(); replayClock.Reset(); replayClock.Start(); }
            replaySpeed = s;
            btnReplaySpeed.Text = SpeedText(s);
            SaveLiveSetting("ReplaySpeed", s.ToString(CultureInfo.InvariantCulture));
        }

        void UpdateReplayButtons()
        {
            btnReplay.Text = replaying ? "❚❚  Pause" : "►  Replay";
            btnReplay.ForeColor = replaying ? LogViewerTheme.Amber : LogViewerTheme.Green;
            btnReplay.Enabled = live == null && graph.Logs.Count > 0;
            ShowReplayTime();
        }

        void ShowReplayTime()
        {
            double t0, t1;
            if (graph.Logs.Count == 0 || live != null) { lblReplay.Text = ""; return; }
            graph.GetDataRange(out t0, out t1);
            double t = double.IsNaN(graph.CursorTime) ? t0 : graph.CursorTime;
            lblReplay.Text = (t - t0).ToString("0.0", CultureInfo.InvariantCulture) + " / " + (t1 - t0).ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        double ReplayTime() { return replayFrom + replayClock.Elapsed.TotalSeconds * replaySpeed; }

        void ReplayPlay()
        {
            if (replaying || live != null || graph.Logs.Count == 0) return;
            double t0, t1;
            graph.GetDataRange(out t0, out t1);
            if (!(t1 > t0)) return;
            double t = graph.CursorTime;
            bool fromStart = double.IsNaN(t) || t < t0 || t >= t1 - 1e-6;
            replayFrom = fromStart ? t0 : t;
            if (fromStart && dash.Visible) dash.ResetMinMax();
            replaying = true;
            replayClock.Reset();
            replayClock.Start();
            lastReplayDashMs = 0;
            KeepAwake(true);
            StartFramePump();
            UpdateReplayButtons();
        }

        void ReplayPause()
        {
            if (!replaying) return;
            replaying = false;
            replayClock.Stop();
            if (live == null) { StopFramePump(); KeepAwake(false); }
            UpdateReplayButtons();
            UpdateValues();
            UpdateStats();
            if (dash.Visible) { dash.UpdateMinMax(); dash.Invalidate(); }
        }

        /// <summary>One display frame while replaying: cursor at the replay clock, view slid with it, list and dashboard.</summary>
        void ReplayFrame()
        {
            if (graph.Logs.Count == 0 || live != null) { ReplayPause(); return; }
            double t0, t1;
            graph.GetDataRange(out t0, out t1);
            double t = ReplayTime();
            bool end = t >= t1;
            if (end) t = t1;
            settingCursor = true;
            graph.SetCursor(t);
            settingCursor = false;
            if (graph.Visible)
            {
                double w = graph.ViewEnd - graph.ViewStart;
                if (w > 0 && (t > graph.ViewEnd - w * 0.1 || t < graph.ViewStart))
                {
                    settingView = true;
                    graph.SetView(t - w * 0.9, t + w * 0.1);
                    settingView = false;
                }
                graph.Update();
            }
            long ms = liveClock.ElapsedMilliseconds;
            if (dash.Visible && ms - lastReplayDashMs >= 33)       // ~30 dashboard frames/s
            {
                lastReplayDashMs = ms;
                dash.UpdateMinMax();
                dash.Invalidate();
                dash.Update();
            }
            if (ms - lastListMs >= 100) { lastListMs = ms; ShowReplayTime(); }
            if (end) ReplayPause();
        }
    }
}
