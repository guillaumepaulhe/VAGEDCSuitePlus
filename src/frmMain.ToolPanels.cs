using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DevExpress.XtraBars;
using DevExpress.XtraBars.Docking;
using Microsoft.Win32;

namespace VAGSuite
{
    /// <summary>
    /// The tools open inside the suite: ECU read / write and Fault codes in dock panels (like the maps, one
    /// of each, layout remembered per tool), the log viewer / live logger in the free centre area. While an
    /// ECU job (identify, read, write) runs, everything else is locked and its progress is shown in the
    /// status bar and on the task bar button.
    /// </summary>
    public partial class frmMain
    {
        const string PanelsKey = @"Software\VAGEDCSuitePlus\Panels";

        readonly Dictionary<string, DockPanel> toolPanels = new Dictionary<string, DockPanel>();
        Panel liveHost;
        frmEcuFlash ecuPanel;
        BarStaticItem barJob;
        bool ecuLocked;

        /// <summary>Called once from SetupExtraTuningButtons.</summary>
        private void SetupToolPanels()
        {
            liveHost = new Panel();
            liveHost.Dock = DockStyle.Fill;
            liveHost.BackColor = LogViewerTheme.Back;
            liveHost.Visible = false;
            Controls.Add(liveHost);
            liveHost.BringToFront();        // laid out last: the space the ribbon, status bar and dock panels leave
            frmLogViewer.Host = HostViewer;

            barJob = new BarStaticItem();
            barJob.Id = ribbonControl1.MaxItemId++;
            barJob.Visibility = BarItemVisibility.Never;
            ribbonControl1.Items.Add(barJob);
            ribbonStatusBar1.ItemLinks.Add(barJob, true);
        }

        // ---------- the log viewer in the centre ----------

        private void HostViewer(frmLogViewer v)
        {
            if (v.IsDetached) { v.BringViewerToFront(); return; }
            if (v.Parent != liveHost)
            {
                v.TopLevel = false;
                v.FormBorderStyle = FormBorderStyle.None;
                v.Dock = DockStyle.Fill;
                liveHost.Controls.Add(v);
                v.FormClosed += delegate { liveHost.Visible = false; };
                v.Enabled = !ecuLocked;
                liveHost.Visible = true;
                v.Show();
                v.SetHome(liveHost);
                if (v.IsDetached) return;
            }
            liveHost.Visible = true;
            liveHost.BringToFront();
            v.Focus();
        }

        // ---------- dock panels ----------

        private void ShowEcuPanel()
        {
            if (ecuPanel == null || ecuPanel.IsDisposed)
            {
                string file = Tools.Instance.m_currentfile;
                if (string.IsNullOrEmpty(file)) file = null;
                ecuPanel = new frmEcuFlash(file, ChecksumsReadyToWrite);
                ecuPanel.BusyChanged += SetEcuLock;
                ecuPanel.ProgressChanged += ShowJobProgress;
            }
            ShowToolPanel("EcuReadWrite", "ECU read / write", ecuPanel, "Top");
        }

        /// <summary>The suite opened another file: the tools follow it.</summary>
        private void ToolPanelsFileOpened()
        {
            string file = Tools.Instance.m_currentfile;
            if (ecuPanel != null && !ecuPanel.IsDisposed) ecuPanel.SetOpenFile(file);
        }

        /// <summary>One panel per tool: shows the open one, or makes it where it was last time. Default:
        /// <paramref name="defaultDock"/>; Right / Left as wide as the tool's own size, Top / Bottom half the
        /// free height (between the ribbon and the status bar).</summary>
        private void ShowToolPanel(string key, string caption, Control content, string defaultDock)
        {
            DockPanel dp;
            if (toolPanels.TryGetValue(key, out dp) && !dp.IsDisposed)
            {
                dockManager1.ActivePanel = dp;
                return;
            }
            int free = ClientSize.Height - ribbonControl1.Height - ribbonStatusBar1.Height;
            int width = Math.Max(400, content.Width), height = Math.Max(250, free / 2);
            dockManager1.BeginUpdate();
            try
            {
                string dock = PanelSetting(key, "Dock", defaultDock);
                int w = PanelInt(key, "Width", width), h = PanelInt(key, "Height", height);
                if (dock == "Float")
                {
                    Rectangle r = new Rectangle(PanelInt(key, "X", 100), PanelInt(key, "Y", 100), w, h);
                    if (!OnAnyScreen(r)) r.Location = new Point(Left + 100, Top + 100);
                    dp = dockManager1.AddPanel(r.Location);
                    dp.FloatSize = r.Size;
                }
                else
                {
                    DockingStyle style = DockingStyle.Right;
                    if (dock == "Left") style = DockingStyle.Left;
                    else if (dock == "Top") style = DockingStyle.Top;
                    else if (dock == "Bottom") style = DockingStyle.Bottom;
                    dp = dockManager1.AddPanel(style);
                    if (style == DockingStyle.Left || style == DockingStyle.Right) dp.Width = Math.Min(w, Math.Max(400, ClientSize.Width / 2));
                    else dp.Height = Math.Min(h, Math.Max(250, free - 150));
                    // another tool docked on the same side: a tab next to it, not one more column
                    foreach (DockPanel other in toolPanels.Values)
                    {
                        if (other.IsDisposed) continue;
                        DockPanel root = other;
                        while (root.ParentPanel != null) root = root.ParentPanel;
                        if (root.Dock == style) { dp.DockAsTab(other); break; }
                    }
                }
                dp.Text = caption;
                dp.Tag = "tool:" + key;     // the map code reads Tag of every panel
                Form f = content as Form;
                if (f != null)
                {
                    f.TopLevel = false;
                    f.FormBorderStyle = FormBorderStyle.None;
                }
                content.Dock = DockStyle.Fill;
                dp.Controls.Add(content);
                content.Visible = true;
                dp.ClosingPanel += delegate(object s, DockPanelCancelEventArgs e)
                {
                    SavePanelLayout(key, dp);
                    if (f != null)
                    {
                        f.Close();                          // a running ECU job says no (frmEcuFlash.FormClosing)
                        if (!f.IsDisposed) { e.Cancel = true; return; }
                    }
                };
                dp.ClosedPanel += delegate
                {
                    toolPanels.Remove(key);
                    dockManager1.RemovePanel(dp);
                    if (!content.IsDisposed) content.Dispose();
                };
            }
            finally { dockManager1.EndUpdate(); }
            toolPanels[key] = dp;
            dockManager1.ActivePanel = dp;
        }

        static string PanelSetting(string key, string name, string fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(PanelsKey + "\\" + key))
                    return (k == null ? null : k.GetValue(name) as string) ?? fallback;
            }
            catch (Exception) { return fallback; }
        }

        static int PanelInt(string key, string name, int fallback)
        {
            int v;
            return int.TryParse(PanelSetting(key, name, ""), out v) ? v : fallback;
        }

        static bool OnAnyScreen(Rectangle r)
        {
            foreach (Screen s in Screen.AllScreens)
                if (s.WorkingArea.IntersectsWith(new Rectangle(r.X, r.Y, Math.Min(r.Width, 200), 40))) return true;
            return false;
        }

        /// <summary>Where the panel is (docked side and size, or floating window bounds), for next time.</summary>
        private static void SavePanelLayout(string key, DockPanel dp)
        {
            try
            {
                DockPanel root = dp;
                while (root.ParentPanel != null) root = root.ParentPanel;      // tabbed / split with others: their side
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(PanelsKey + "\\" + key))
                {
                    if (root.Dock == DockingStyle.Float)
                    {
                        Rectangle r = new Rectangle(root.FloatLocation, root.FloatSize);
                        k.SetValue("Dock", "Float");
                        k.SetValue("X", r.X.ToString());
                        k.SetValue("Y", r.Y.ToString());
                        k.SetValue("Width", r.Width.ToString());
                        k.SetValue("Height", r.Height.ToString());
                    }
                    else if (root.Dock == DockingStyle.Left || root.Dock == DockingStyle.Right
                        || root.Dock == DockingStyle.Top || root.Dock == DockingStyle.Bottom)
                    {
                        k.SetValue("Dock", root.Dock.ToString());
                        if (root.Dock == DockingStyle.Left || root.Dock == DockingStyle.Right) k.SetValue("Width", root.Width.ToString());
                        else k.SetValue("Height", root.Height.ToString());
                    }
                }
            }
            catch (Exception) { }
        }

        // ---------- ECU job: lock, progress ----------

        /// <summary>While an ECU job runs: only the ECU panel stays usable (its Stop button). The ribbon is
        /// greyed; clicks and keys anywhere else in the suite's windows are dropped (EcuLockFilter), which
        /// keeps the other panels readable (a disabled list draws white).</summary>
        private void SetEcuLock(bool locked)
        {
            if (locked == ecuLocked) return;
            ecuLocked = locked;
            ribbonControl1.Enabled = !locked;
            if (locked)
            {
                if (ecuLockFilter == null) ecuLockFilter = new EcuLockFilter(this);
                Application.AddMessageFilter(ecuLockFilter);
            }
            else if (ecuLockFilter != null) Application.RemoveMessageFilter(ecuLockFilter);
            if (locked)
            {
                barJob.Caption = "ECU: busy";
                barJob.Visibility = BarItemVisibility.Always;
                Taskbar.SetState(Handle, Taskbar.Indeterminate);
            }
            else
            {
                barJob.Visibility = BarItemVisibility.Never;
                Taskbar.SetState(Handle, Taskbar.None);
            }
        }

        private void ShowJobProgress(string job, int percent)
        {
            if (!ecuLocked) return;
            barJob.Caption = "ECU: " + job + " " + percent + " %";
            barJob.Visibility = BarItemVisibility.Always;
            Taskbar.SetValue(Handle, percent);
        }

        /// <summary>From frmMain_FormClosing: no closing during an ECU job; otherwise remembers where the tool
        /// panels are and closes the log viewer (stops the live reading). False = closing cancelled.</summary>
        private bool ToolPanelsClosing(FormClosingEventArgs e)
        {
            if (ecuPanel != null && !ecuPanel.IsDisposed && ecuPanel.Busy)
            {
                MessageBox.Show(this, "An ECU job is running: wait until it is done (or Stop it) before closing the suite.",
                    "ECU read / write", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
                return false;
            }
            foreach (KeyValuePair<string, DockPanel> kv in toolPanels)
                if (!kv.Value.IsDisposed) SavePanelLayout(kv.Key, kv.Value);
            frmLogViewer v = frmLogViewer.Instance;
            if (v != null && !v.IsDisposed)
            {
                // an unrecorded live run: save it, discard it, or Cancel keeps the suite open
                if (!v.ConfirmDiscardLive()) { e.Cancel = true; return false; }
                v.Close();
            }
            return true;
        }

        EcuLockFilter ecuLockFilter;

        /// <summary>Drops clicks and keys aimed at the suite's own windows outside the ECU panel. Message
        /// boxes and file dialogs (not WinForms forms) and the title bars (move, minimise; closing is guarded)
        /// still work.</summary>
        sealed class EcuLockFilter : IMessageFilter
        {
            readonly frmMain main;
            public EcuLockFilter(frmMain main) { this.main = main; }

            [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
            [DllImport("user32.dll")] static extern bool IsChild(IntPtr parent, IntPtr hwnd);

            public bool PreFilterMessage(ref Message m)
            {
                int msg = m.Msg;
                bool input = (msg >= 0x100 && msg <= 0x109) || (msg >= 0x201 && msg <= 0x20E);   // keys, client mouse (not moves)
                if (!input) return false;
                DockPanel ecuDock;
                if (main.toolPanels.TryGetValue("EcuReadWrite", out ecuDock) && !ecuDock.IsDisposed && ecuDock.IsHandleCreated
                    && (m.HWnd == ecuDock.Handle || IsChild(ecuDock.Handle, m.HWnd)))
                    return false;
                IntPtr root = GetAncestor(m.HWnd, 2);                                    // GA_ROOT
                return Control.FromHandle(root) is Form;                                  // one of the suite's windows
            }
        }

        /// <summary>Progress on the task bar button (ITaskbarList3, Windows 7 and later).</summary>
        static class Taskbar
        {
            public const int None = 0, Indeterminate = 1, Normal = 2;
            static ITaskbarList3 list;
            static bool failed;

            static ITaskbarList3 List()
            {
                if (list == null && !failed)
                {
                    try
                    {
                        list = (ITaskbarList3)new TaskbarListCom();
                        list.HrInit();
                    }
                    catch (Exception) { failed = true; list = null; }
                }
                return list;
            }

            public static void SetState(IntPtr window, int state)
            {
                try { ITaskbarList3 l = List(); if (l != null) l.SetProgressState(window, state); }
                catch (Exception) { }
            }

            public static void SetValue(IntPtr window, int percent)
            {
                try
                {
                    ITaskbarList3 l = List();
                    if (l == null) return;
                    l.SetProgressState(window, Normal);
                    l.SetProgressValue(window, (ulong)Math.Max(0, Math.Min(100, percent)), 100);
                }
                catch (Exception) { }
            }
        }

        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList3
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
            void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
            void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
            void SetProgressState(IntPtr hwnd, int state);
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
        class TaskbarListCom { }
    }
}
