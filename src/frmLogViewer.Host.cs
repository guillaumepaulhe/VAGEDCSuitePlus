using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using VAGSuite.KLine;

namespace VAGSuite
{
    /// <summary>
    /// The viewer inside the suite: shown in the main window's free centre area (frmMain sets Host), or
    /// detached into its own window (Detach), which F11 turns full screen. The live reading keeps going
    /// through these moves: the same viewer only changes parent. While the live reading is connected the
    /// PC does not go to sleep and the screen stays on.
    /// </summary>
    public partial class frmLogViewer
    {
        /// <summary>Set by frmMain: embeds a new viewer in its centre area, or brings it back to the front.</summary>
        public static Action<frmLogViewer> Host;

        /// <summary>The open viewer, null when none.</summary>
        public static frmLogViewer Instance { get { return instance == null || instance.IsDisposed ? null : instance; } }

        readonly ToolStripButton btnDetach = new ToolStripButton("Detach");
        readonly ToolStripButton btnFullScreen = new ToolStripButton("Full screen");
        readonly ToolStripButton btnClose = new ToolStripButton("✕");
        /// <summary>The suite's centre area the viewer sits in when attached; null when not hosted.</summary>
        Control home;
        Form detached;
        bool fullScreen;
        Rectangle windowBounds;
        FormWindowState windowState;

        void InitHost(ToolStrip tools)
        {
            btnClose.ToolTipText = "Close the log viewer (stops the live reading)";
            btnClose.Alignment = ToolStripItemAlignment.Right;
            btnClose.Click += delegate { Close(); };
            btnFullScreen.ToolTipText = "Full screen in its own window (F11; Esc leaves)";
            btnFullScreen.Alignment = ToolStripItemAlignment.Right;
            btnFullScreen.Click += delegate { ToggleFullScreen(); };
            btnDetach.ToolTipText = "Own window, to put it on another screen; Attach puts it back in the suite";
            btnDetach.Alignment = ToolStripItemAlignment.Right;
            btnDetach.Click += delegate { if (detached == null) Detach(); else Attach(); };
            int at = tools.Items.Count;                  // right-aligned items: the first one is the rightmost
            for (int i = 0; i < tools.Items.Count; i++)
                if (tools.Items[i].Alignment == ToolStripItemAlignment.Right) { at = i; break; }
            foreach (ToolStripButton b in new ToolStripButton[] { btnDetach, btnFullScreen, btnClose })
            {
                b.Visible = false;                       // only when hosted by the suite
                tools.Items.Insert(at, b);
                LogViewerTheme.StyleItem(b);
            }
            TextChanged += delegate { if (detached != null) detached.Text = Text; };
            KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.F11 && home != null) { ToggleFullScreen(); e.Handled = true; }
                else if (e.KeyCode == Keys.Escape && fullScreen) { ToggleFullScreen(); e.Handled = true; }
            };
            FormClosed += delegate
            {
                KeepAwake(false);
                if (detached != null)
                {
                    Form w = detached;
                    detached = null;
                    w.Close();
                }
            };
        }

        /// <summary>Called by the host once the viewer is in its centre area.</summary>
        public void SetHome(Control area)
        {
            home = area;
            btnClose.Visible = btnFullScreen.Visible = btnDetach.Visible = true;
            if (LiveSetting("Detached", "0") == "1") Detach();
        }

        /// <summary>True when the viewer is in its own window.</summary>
        public bool IsDetached { get { return detached != null; } }

        /// <summary>Brings the viewer to the front: its own window when detached.</summary>
        public void BringViewerToFront()
        {
            if (detached != null)
            {
                if (detached.WindowState == FormWindowState.Minimized) detached.WindowState = FormWindowState.Normal;
                detached.Activate();
            }
        }

        void Detach()
        {
            if (home == null || detached != null) return;
            Form w = new Form();
            w.Text = Text;
            w.BackColor = LogViewerTheme.Back;
            w.Icon = Icon;
            w.KeyPreview = false;
            w.StartPosition = FormStartPosition.Manual;
            w.ShowInTaskbar = true;
            Rectangle saved = ParseBounds(LiveSetting("WindowBounds", ""));
            if (saved.Width > 200 && saved.Height > 150 && OnScreen(saved)) w.Bounds = saved;
            else
            {
                Rectangle wa = Screen.FromControl(home).WorkingArea;
                w.Bounds = new Rectangle(wa.X + 40, wa.Y + 40, Math.Min(1400, wa.Width - 80), Math.Min(860, wa.Height - 80));
            }
            if (LiveSetting("WindowMaximized", "0") == "1") w.WindowState = FormWindowState.Maximized;
            w.HandleCreated += delegate { frmEcuFlash.DarkTitleBar(w); };
            w.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                SaveWindowBounds(w);
                if (detached == w)                       // closed by the user: back into the suite
                {
                    detached = null;
                    Parent = home;
                    AfterMove(false);
                }
            };
            Parent = null;
            w.Controls.Add(this);
            detached = w;
            AfterMove(true);
            w.Show();
        }

        void Attach()
        {
            if (detached == null) return;
            Form w = detached;
            if (fullScreen) ToggleFullScreen();
            SaveWindowBounds(w);
            detached = null;
            w.Controls.Remove(this);
            Parent = home;
            AfterMove(false);
            w.Close();
        }

        void AfterMove(bool isDetached)
        {
            Dock = DockStyle.Fill;
            Visible = true;
            if (home != null) home.Visible = !isDetached;
            btnDetach.Text = isDetached ? "Attach" : "Detach";
            btnDetach.ToolTipText = isDetached ? "Put the viewer back in the suite" : "Own window, to put it on another screen; Attach puts it back in the suite";
            SaveLiveSetting("Detached", isDetached ? "1" : "0");
            Focus();
        }

        /// <summary>Full screen: borderless over the whole screen the viewer is on (detaching it first).</summary>
        void ToggleFullScreen()
        {
            if (home == null) return;
            if (detached == null) Detach();
            Form w = detached;
            if (!fullScreen)
            {
                windowBounds = w.WindowState == FormWindowState.Normal ? w.Bounds : w.RestoreBounds;
                windowState = w.WindowState;
                w.WindowState = FormWindowState.Normal;
                w.FormBorderStyle = FormBorderStyle.None;
                w.Bounds = Screen.FromControl(w).Bounds;
                w.TopMost = true;
                fullScreen = true;
                btnFullScreen.Text = "Exit full screen";
            }
            else
            {
                w.TopMost = false;
                w.FormBorderStyle = FormBorderStyle.Sizable;
                w.Bounds = windowBounds;
                w.WindowState = windowState;
                fullScreen = false;
                btnFullScreen.Text = "Full screen";
            }
        }

        void SaveWindowBounds(Form w)
        {
            if (fullScreen) return;
            Rectangle r = w.WindowState == FormWindowState.Normal ? w.Bounds : w.RestoreBounds;
            SaveLiveSetting("WindowBounds", r.X + "," + r.Y + "," + r.Width + "," + r.Height);
            SaveLiveSetting("WindowMaximized", w.WindowState == FormWindowState.Maximized ? "1" : "0");
        }

        static Rectangle ParseBounds(string s)
        {
            string[] p = s.Split(',');
            int x, y, w, h;
            if (p.Length == 4 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y) && int.TryParse(p[2], out w) && int.TryParse(p[3], out h))
                return new Rectangle(x, y, w, h);
            return Rectangle.Empty;
        }

        static bool OnScreen(Rectangle r)
        {
            foreach (Screen s in Screen.AllScreens)
                if (s.WorkingArea.IntersectsWith(new Rectangle(r.X, r.Y, Math.Min(r.Width, 200), 40))) return true;
            return false;
        }

        // ---------- the KKL cable for other tools ----------

        /// <summary>
        /// Before another tool opens the KKL cable on <paramref name="port"/>: when the live reading uses it,
        /// asks, stops it and waits for the port (up to 5 s). False = the user said no, or the reading did
        /// not stop: the caller then does not start.
        /// </summary>
        public static bool ReleasePort(string port, IWin32Window owner)
        {
            frmLogViewer v = Instance;
            if (v == null || v.live == null || port == null) return true;
            if (!string.Equals(v.livePort, port, StringComparison.OrdinalIgnoreCase)) return true;
            if (MessageBox.Show(owner, "The live logger is reading through " + port + ". Stop it to use the cable here?",
                    "KKL cable in use", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return false;
            LiveReader r = v.live;
            r.Stop();
            bool stopped = r.Join(5000);
            if (!stopped) MessageBox.Show(owner, "The live reading did not stop: try again in a few seconds.", "KKL cable in use",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return stopped;
        }

        // ---------- no sleep while connected ----------

        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);
        const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001, EsDisplayRequired = 0x00000002;
        static bool awake;

        /// <summary>While the live reading is connected (or reconnecting): no sleep, screen on. Called on the UI
        /// thread, which lives as long as the suite.</summary>
        static void KeepAwake(bool on)
        {
            if (on == awake) return;
            awake = on;
            try { SetThreadExecutionState(on ? EsContinuous | EsSystemRequired | EsDisplayRequired : EsContinuous); }
            catch (Exception) { }
        }
    }
}
