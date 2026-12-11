using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using VAGSuite.KLine;

namespace VAGSuite
{
    /// <summary>
    /// Reads and writes the EDC15 flash through a KKL cable with the bundled kw1281.exe
    /// (fork of https://github.com/gmenounos/kw1281test, MIT, source in the kw1281\ folder; build.ps1
    /// publishes it next to VAGSuite.exe). It uploads its RAM loader over the K-line and refuses an
    /// image whose checksums are wrong. The suite checks and corrects the checksums of the open file
    /// before handing it over. kw1281test is .NET 11, so it runs as a hidden child process: the
    /// suite (.NET 3.5) cannot load it as a library.
    ///
    /// Before a read or a write, the suite opens a short KW1281 session of its own (9600 baud, the
    /// one the live logger uses) to read the ECU's supply voltage (group 012), closes it, waits,
    /// then starts kw1281test. Identify uses the same session. After a read or a write, a dialog
    /// asks for an ignition off / on cycle, as MPPS does.
    /// </summary>
    public class frmEcuFlash : Form
    {
        public const string ExeName = "kw1281.exe";
        const string KeyPath = @"Software\VAGEDCSuitePlus\EcuFlash";
        const int Edc15FlashSize = 0x80000;
        /// <summary>Below this the OBD voltage shows red (engine off, battery only).</summary>
        const double LowVolts = 12.0;
        /// <summary>Below this (on battery) the PC battery shows red.</summary>
        const int LowPcPercent = 30;
        /// <summary>Wait between the end of the suite's voltage session and kw1281test's wake-up.</summary>
        const int SessionGapMs = 500;   // kw1281test then pulses DTR (600 ms) and idles the bus 300 ms

        readonly ToolStrip bar = new ToolStrip();
        readonly ToolStripComboBox cbPort = new ToolStripComboBox();
        readonly ToolStripComboBox cbSpeed = new ToolStripComboBox();
        readonly ToolStripComboBox cbEcu = new ToolStripComboBox();
        readonly ToolStripButton btnRefresh = new ToolStripButton("Refresh");
        readonly ToolStripButton btnIdentify = new ToolStripButton("Identify");
        readonly ToolStripButton btnRead = new ToolStripButton("Read ECU...");
        readonly ToolStripButton btnWrite = new ToolStripButton("Write ECU...");
        readonly ToolStripButton btnStop = new ToolStripButton("Stop");
        /// <summary>Debug: kw1281test runs with --debug (every trace line, KW1281Test.log next to
        /// VAGSuite.exe, rewritten on each job) and the log shows every line.</summary>
        readonly CheckBox chkDebug = new CheckBox();
        readonly InfoTile tileObd = new InfoTile("OBD voltage");
        readonly InfoTile tilePc = new InfoTile("PC battery");
        readonly FlatProgress progress = new FlatProgress();
        readonly Label lblStatus = new Label();
        readonly RichTextBox txtLog = new RichTextBox();
        readonly IgnitionBar ignition = new IgnitionBar();
        readonly System.Windows.Forms.Timer pcTimer = new System.Windows.Forms.Timer();
        string openFile;
        readonly Func<string, bool> checkChecksums;

        /// <summary>Every line, shown or not: Debug shows them all again.</summary>
        readonly List<string> lines = new List<string>();

        Process process;
        string jobName;
        bool jobIsWrite;
        string readTarget;
        /// <summary>True while the suite's own KW1281 session (voltage / ident) holds the port.</summary>
        bool sessionBusy;
        /// <summary>kw1281test job waiting for the voltage check (name, arguments, write); null = none.</summary>
        string[] pending;
        bool pendingIsWrite;

        /// <param name="openFile">The file open in the suite (written by Write ECU).</param>
        /// <param name="checkChecksums">Checks, and with the user's agreement corrects, the
        /// checksums of a file; true when they are correct.</param>
        public frmEcuFlash(string openFile, Func<string, bool> checkChecksums)
        {
            this.openFile = openFile;
            this.checkChecksums = checkChecksums;
            Text = "ECU read / write (K-line, kw1281)";
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 500);
            MinimumSize = new Size(660, 380);
            Font = new Font("Segoe UI", 9f);
            BackColor = LogViewerTheme.Back;
            ForeColor = LogViewerTheme.Text;

            // ---- tool bar: port, speed, ECU type, jobs
            cbPort.DropDownStyle = ComboBoxStyle.DropDownList;
            cbPort.AutoSize = false;
            cbPort.Width = 80;
            cbPort.ToolTipText = "KKL cable COM port";
            btnRefresh.ToolTipText = "List the COM ports again";
            btnRefresh.Click += delegate { ListPorts(); };

            cbSpeed.DropDownStyle = ComboBoxStyle.DropDownList;
            cbSpeed.AutoSize = false;
            cbSpeed.Width = 80;
            // turbo = 250000, opt-in (kw1281test FlashSpeed.Turbo); recovery = forced recovery mode
            // (KWP2000 wakeup only, 10400 baud) for an ECU stuck in its boot stub
            cbSpeed.Items.AddRange(new object[] { "low", "medium", "high", "turbo", "recovery" });
            cbSpeed.SelectedItem = Setting("Speed", "medium");
            if (cbSpeed.SelectedIndex < 0) cbSpeed.SelectedIndex = 1;
            cbSpeed.ToolTipText = "Link speed of the flash loader. recovery: forces the recovery mode (ECU stuck "
                + "in its boot stub; 10400 baud, slow). A normal speed already detects recovery by itself.";

            // The ECU type picks the security key kw1281test answers a real seed with. A normal
            // session gets seed 00 00 and needs no key; an ECU stuck in recovery (bootblock) mode
            // sends a real seed, and a wrong key (the V key on an EDC15P) locks it out for a while.
            cbEcu.DropDownStyle = ComboBoxStyle.DropDownList;
            cbEcu.AutoSize = false;
            cbEcu.Width = 80;
            cbEcu.Items.AddRange(new object[] { "EDC15P", "EDC15V", "EDC15VM" });
            cbEcu.SelectedItem = DefaultEcu();
            if (cbEcu.SelectedIndex < 0) cbEcu.SelectedIndex = 0;
            cbEcu.ToolTipText = "ECU type (security key in recovery mode)";

            btnIdentify.ToolTipText = "Reads the ECU identification and the supply voltage";
            btnIdentify.Click += delegate { Identify(); };
            btnRead.Click += delegate { ReadEcu(); };
            btnWrite.Click += delegate { WriteEcu(); };
            btnStop.Click += delegate { StopProcess(); };
            chkDebug.Text = "Debug";
            chkDebug.AutoSize = true;
            chkDebug.FlatStyle = FlatStyle.Flat;
            chkDebug.BackColor = LogViewerTheme.Bar;
            chkDebug.ForeColor = LogViewerTheme.Text;
            chkDebug.Checked = Setting("Debug", "0") == "1";
            chkDebug.CheckedChanged += delegate { SaveSetting("Debug", chkDebug.Checked ? "1" : "0"); ShowLog(); };
            ToolStripControlHost debugHost = new ToolStripControlHost(chkDebug);
            debugHost.Alignment = ToolStripItemAlignment.Right;
            debugHost.Margin = new Padding(6, 1, 2, 1);
            // a hosted control eats the mouse, so the strip's item tool tip never shows: own ToolTip
            new ToolTip().SetToolTip(chkDebug, "Show every line, and kw1281 writes its full trace to "
                + "KW1281Test.log next to VAGSuite.exe (rewritten on each read / write). Leave it off normally.");

            bar.GripStyle = ToolStripGripStyle.Hidden;
            bar.Items.AddRange(new ToolStripItem[] {
                Caption("Port"), cbPort, btnRefresh, new ToolStripSeparator(),
                Caption("Speed"), cbSpeed, new ToolStripSeparator(),
                Caption("ECU"), cbEcu, new ToolStripSeparator(),
                btnIdentify, btnRead, btnWrite, btnStop, debugHost });
            LogViewerTheme.StyleStrip(bar);

            // ---- info panel: voltages left, status and progress right
            Panel info = new Panel();
            info.Dock = DockStyle.Top;
            info.Height = 66;
            info.BackColor = LogViewerTheme.Panel;
            tileObd.Location = new Point(10, 8);
            tileObd.Size = new Size(160, 50);
            tileObd.Value = "--";
            tilePc.Location = new Point(178, 8);
            tilePc.Size = new Size(170, 50);
            lblStatus.Location = new Point(362, 10);
            lblStatus.Size = new Size(info.Width - 372, 20);
            lblStatus.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            lblStatus.ForeColor = LogViewerTheme.Text;
            lblStatus.AutoEllipsis = true;
            progress.Location = new Point(362, 36);
            progress.Size = new Size(info.Width - 372, 14);
            progress.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            info.Controls.AddRange(new Control[] { tileObd, tilePc, lblStatus, progress });
            info.Resize += delegate
            {
                lblStatus.Width = Math.Max(50, info.ClientSize.Width - 372);
                progress.Width = lblStatus.Width;
            };
            SetStatus("Ignition on, engine off, cable in the OBD socket. Close VCDS first.", LogViewerTheme.Dim);

            // ---- log
            Panel logBox = new Panel();
            logBox.Dock = DockStyle.Fill;
            logBox.Padding = new Padding(10, 8, 4, 4);
            logBox.BackColor = LogViewerTheme.Back;
            txtLog.Dock = DockStyle.Fill;
            txtLog.ReadOnly = true;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.BackColor = LogViewerTheme.Back;
            txtLog.ForeColor = LogViewerTheme.Text;
            txtLog.Font = new Font("Consolas", 9f);
            txtLog.WordWrap = false;
            txtLog.DetectUrls = false;
            txtLog.HideSelection = false;
            logBox.Controls.Add(txtLog);
            txtLog.HandleCreated += delegate
            {
                try { SetWindowTheme(txtLog.Handle, "DarkMode_Explorer", null); } catch (Exception) { }   // dark scroll bars
            };

            Controls.Add(logBox);
            Controls.Add(ignition);
            ignition.ActiveChanged += delegate { UpdateButtons(); };
            ignition.Progress += delegate(int pct) { if (ProgressChanged != null) ProgressChanged("ignition off", pct); };
            Controls.Add(info);
            Controls.Add(bar);

            pcTimer.Interval = 5000;
            pcTimer.Tick += delegate { UpdatePcBattery(); };
            pcTimer.Start();
            UpdatePcBattery();

            FormClosing += Form_Closing;
            FormClosed += delegate { pcTimer.Dispose(); };
            ListPorts();
            UpdateButtons();
        }

        static ToolStripLabel Caption(string text)
        {
            ToolStripLabel l = new ToolStripLabel(text);
            l.ForeColor = LogViewerTheme.Dim;
            return l;
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DarkTitleBar(this);
        }

        /// <summary>Dark title bar on Windows 10 2004+ / 11 (DWMWA_USE_IMMERSIVE_DARK_MODE); ignored elsewhere.</summary>
        internal static void DarkTitleBar(Form f)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4);
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------ settings

        static string Setting(string name, string fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v as string ?? fallback;
                }
            }
            catch (Exception) { return fallback; }
        }

        static void SaveSetting(string name, string value)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue(name, value);
            }
            catch (Exception) { }
        }

        /// <summary>The ECU type of the open file when the suite knows it, else the last one used.</summary>
        static string DefaultEcu()
        {
            switch (Tools.Instance.m_currentFileType)
            {
                case EDCFileType.EDC15P:
                case EDCFileType.EDC15P6:
                    if (Tools.Instance.m_currentfile != string.Empty) return "EDC15P";
                    break;
                case EDCFileType.EDC15V:
                    if (Tools.Instance.m_currentfile != string.Empty) return "EDC15V";
                    break;
            }
            return Setting("Ecu", "EDC15P");
        }

        /// <summary>kw1281test.exe next to VAGSuite.exe (put there by build.ps1).</summary>
        static string ExePath { get { return Path.Combine(Application.StartupPath, ExeName); } }

        void ListPorts()
        {
            string last = cbPort.SelectedItem as string ?? Setting("Port", "");
            cbPort.Items.Clear();
            string[] ports = SerialPort.GetPortNames();
            Array.Sort(ports, delegate(string a, string b)
            {
                int na, nb;
                if (int.TryParse(a.Replace("COM", ""), out na) && int.TryParse(b.Replace("COM", ""), out nb)) return na.CompareTo(nb);
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });
            foreach (string p in ports) cbPort.Items.Add(p);
            if (cbPort.Items.Contains(last)) cbPort.SelectedItem = last;
            else if (cbPort.Items.Count > 0) cbPort.SelectedIndex = cbPort.Items.Count - 1;
            if (cbPort.Items.Count == 0) AppendLog("No COM port: plug the KKL cable in (FTDI virtual COM port driver), then Refresh.");
            UpdateButtons();
        }

        // ------------------------------------------------------------------ voltages

        /// <summary>PC battery from Windows; red when on battery and low.</summary>
        void UpdatePcBattery()
        {
            PowerStatus ps = SystemInformation.PowerStatus;
            bool noBattery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0
                || ps.BatteryLifePercent > 1f;                              // 255 % = unknown
            if (noBattery)
            {
                tilePc.Set("mains", "", LogViewerTheme.Text);
                return;
            }
            int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
            bool charging = (ps.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;
            string note = charging ? "charging" : onAc ? "on mains" : "on battery";
            tilePc.Set(pct + " %", note, PcBatteryLow ? LogViewerTheme.Red : LogViewerTheme.Text);
        }

        static bool PcBatteryLow
        {
            get
            {
                PowerStatus ps = SystemInformation.PowerStatus;
                if ((ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0) return false;
                if (ps.PowerLineStatus == PowerLineStatus.Online || ps.BatteryLifePercent > 1f) return false;
                return ps.BatteryLifePercent * 100 < LowPcPercent;
            }
        }

        void ShowVolts(double volts, string note)
        {
            if (double.IsNaN(volts)) tileObd.Set("--", note, LogViewerTheme.Dim);
            else tileObd.Set(volts.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " V", note,
                volts < LowVolts ? LogViewerTheme.Red : LogViewerTheme.Green);
        }

        /// <summary>
        /// One KW1281 session at 9600 baud (as the live logger): the ident when asked, then group 012,
        /// whose supply voltage field (formula 06, V) is returned; NaN when the group has none.
        /// The session ends with EndOutput, so the ECU is back to idle for kw1281test.
        /// </summary>
        static double ReadSupplyVoltage(string port, List<string> ident)
        {
            using (KLineLink link = new KLineLink(port, 9600, true, false))
            {
                IKLineSession s = KLineConnect.Open(link, 0x01, false, false);
                try
                {
                    if (ident != null)
                        foreach (string l in s.Identify())
                        {
                            string t = Printable(l);
                            if (t.Length > 0 && t == l.Trim()) ident.Add(t);
                        }
                    List<MeasuredValue> g = s.ReadGroup(12);
                    // 012.3 "Supply voltage" (live_labels.txt); else the first value in volts
                    if (g.Count > 2 && g[2].Known && g[2].Unit == "V") return g[2].Value;
                    foreach (MeasuredValue m in g) if (m.Known && m.Unit == "V") return m.Value;
                    return double.NaN;
                }
                finally { s.Dispose(); }
            }
        }

        static string Printable(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s) if (c >= ' ' && c < 127) sb.Append(c);
            return sb.ToString().Trim();
        }

        /// <summary>Runs the suite's KW1281 session on a worker thread; done(volts, ident, error) on the UI thread.</summary>
        void StartSession(bool withIdent, Action<double, List<string>, string> done)
        {
            string port = Port;
            sessionBusy = true;
            UpdateButtons();
            Thread t = new Thread(delegate()
            {
                double volts = double.NaN;
                List<string> ident = withIdent ? new List<string>() : null;
                string error = null;
                try { volts = ReadSupplyVoltage(port, ident); }
                catch (Exception ex) { error = ex.Message; }
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        sessionBusy = false;
                        UpdateButtons();
                        done(volts, ident, error);
                    }));
                }
                catch (InvalidOperationException) { }   // form closed meanwhile
            });
            t.IsBackground = true;
            t.Start();
        }

        // ------------------------------------------------------------------ jobs

        /// <summary>The suite opened another file: Write ECU writes that one.</summary>
        public void SetOpenFile(string file)
        {
            openFile = string.IsNullOrEmpty(file) ? null : file;
            UpdateButtons();
        }

        /// <summary>True while Identify, Read or Write runs (voltage session, gap, kw1281test).</summary>
        public bool Busy { get { return process != null || sessionBusy || pending != null || ignition.Active; } }

        /// <summary>Raised when Busy changes: the suite locks everything else meanwhile.</summary>
        public event Action<bool> BusyChanged;
        /// <summary>Job progress for the suite's status bar and the task bar: (job name, percent).</summary>
        public event Action<string, int> ProgressChanged;
        bool lastBusy;

        void UpdateButtons()
        {
            if (Busy != lastBusy)
            {
                lastBusy = Busy;
                if (BusyChanged != null) BusyChanged(lastBusy);
            }
            bool ready = !Busy && cbPort.SelectedItem != null;
            btnIdentify.Enabled = ready;
            btnRead.Enabled = ready;
            btnWrite.Enabled = ready && openFile != null && File.Exists(openFile);
            btnRefresh.Enabled = !Busy;
            cbPort.Enabled = !Busy;
            cbSpeed.Enabled = !Busy;
            cbEcu.Enabled = !Busy;
            // a write is never interrupted from here: a half-written flash needs boot mode
            btnStop.Enabled = process != null ? !jobIsWrite : pending != null;
        }

        bool CheckExe()
        {
            if (File.Exists(ExePath)) return true;
            MessageBox.Show(this, ExeName + " is missing next to VAGSuite.exe (" + Application.StartupPath + ").\n\n"
                + "Build the suite with build.ps1: it publishes kw1281 from the kw1281 folder into the output folder.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        string Port { get { return (string)cbPort.SelectedItem; } }
        string Speed { get { return (string)cbSpeed.SelectedItem; } }
        /// <summary>kw1281test's key=P|V|VM token for the selected ECU type.</summary>
        string KeyArg { get { return "key=" + ((string)cbEcu.SelectedItem).Replace("EDC15", ""); } }

        static string Quote(string s) { return "\"" + s + "\""; }

        void SaveSettings()
        {
            SaveSetting("Port", Port);
            SaveSetting("Speed", Speed);
            SaveSetting("Ecu", (string)cbEcu.SelectedItem);
        }

        void Identify()
        {
            if (!frmLogViewer.ReleasePort(Port, this)) return;
            SaveSettings();
            SetStatus("Identify...", LogViewerTheme.Text);
            AppendLog("Identify", LogViewerTheme.Accent);
            StartSession(true, delegate(double volts, List<string> ident, string error)
            {
                if (error != null)
                {
                    ShowVolts(double.NaN, "no answer");
                    AppendLog("No answer from the ECU: " + error, LogViewerTheme.Red);
                    SetStatus("Identify failed: ignition on? cable in the OBD socket? VCDS closed?", LogViewerTheme.Red);
                    return;
                }
                foreach (string l in ident) AppendLog("  " + l);
                ShowVolts(volts, "");
                if (!double.IsNaN(volts)) AppendLog("  Supply voltage " + tileObd.Value, volts < LowVolts ? LogViewerTheme.Red : LogViewerTheme.Text);
                SetStatus("ECU identified.", LogViewerTheme.Green);
            });
        }

        void ReadEcu()
        {
            if (!CheckExe()) return;
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Filter = "Binary files|*.bin|All files|*.*";
                sfd.Title = "Save the ECU read as";
                sfd.FileName = "ECU read " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".bin";
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                readTarget = sfd.FileName;
            }
            if (File.Exists(readTarget)) File.Delete(readTarget);
            Start("Read", Port + " 10400 1 DumpEdc15Flash " + Speed + " " + KeyArg + " " + Quote(readTarget), false);
        }

        void WriteEcu()
        {
            if (!CheckExe()) return;
            FileInfo fi = new FileInfo(openFile);
            if (fi.Length != Edc15FlashSize)
            {
                MessageBox.Show(this, Path.GetFileName(openFile) + " is " + fi.Length / 1024 + " KB; only 512 KB EDC15 flash files can be written.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!checkChecksums(openFile))
            {
                MessageBox.Show(this, "The checksums of " + Path.GetFileName(openFile) + " are not correct: nothing is written.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string question = "Write " + Path.GetFileName(openFile) + " into the ECU?\n\n"
                + "- Read the ECU and keep that .bin first, if not done yet.\n"
                + "- Battery charged or on a charger, ignition on, engine off, lights and fan off.\n"
                + "- Do not unplug the cable or turn the ignition off until it is done: "
                + "an interrupted write needs the ECU opened and put in boot mode to recover.";
            if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            if (PcBatteryLow && MessageBox.Show(this, "The PC runs on its battery (" + tilePc.Value + "). Plug the charger in before a write.\n\nWrite anyway?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            Start("Write", Port + " 10400 1 LoadEdc15Flash " + Speed + " " + KeyArg + " " + Quote(openFile), true);
        }

        /// <summary>Reads the supply voltage, then (a low voltage before a write asks first) starts kw1281test.</summary>
        void Start(string name, string arguments, bool isWrite)
        {
            if (!frmLogViewer.ReleasePort(Port, this)) return;
            SaveSettings();
            pending = new string[] { name, arguments };
            pendingIsWrite = isWrite;
            progress.Value = 0;
            AppendLog(name, LogViewerTheme.Accent);
            if (Speed == "recovery")
            {
                // an ECU in recovery mode does not answer the KW1281 voltage session: straight to kw1281test
                ShowVolts(double.NaN, "not read");
                AppendLog("Recovery mode: supply voltage not read.", LogViewerTheme.Amber);
                string[] job = pending;
                pending = null;
                Run(job[0], job[1], pendingIsWrite);
                return;
            }
            SetStatus("Reading the supply voltage...", LogViewerTheme.Text);
            StartSession(false, delegate(double volts, List<string> ident, string error)
            {
                if (pending == null) return;                         // stopped meanwhile
                if (error != null)
                {
                    // an ECU in recovery mode does not answer KW1281 at 9600: kw1281test handles it
                    ShowVolts(double.NaN, "not read");
                    AppendLog("Supply voltage not read (" + error + ").", LogViewerTheme.Amber);
                }
                else
                {
                    ShowVolts(volts, "");
                    if (!double.IsNaN(volts))
                        AppendLog("Supply voltage " + tileObd.Value, volts < LowVolts ? LogViewerTheme.Red : LogViewerTheme.Text);
                    if (pendingIsWrite && !double.IsNaN(volts) && volts < LowVolts
                        && MessageBox.Show(this, "The ECU reads " + tileObd.Value + ": the battery is low. Put it on a charger before a write.\n\nWrite anyway?",
                            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        pending = null;
                        AppendLog("Write cancelled.", LogViewerTheme.Amber);
                        SetStatus("Write cancelled: battery low.", LogViewerTheme.Red);
                        UpdateButtons();
                        return;
                    }
                }
                // let the ECU drop the KW1281 session before kw1281test wakes it up again
                System.Windows.Forms.Timer gap = new System.Windows.Forms.Timer();
                gap.Interval = SessionGapMs;
                gap.Tick += delegate
                {
                    gap.Stop();
                    gap.Dispose();
                    if (pending == null || IsDisposed) return;
                    string[] job = pending;
                    pending = null;
                    Run(job[0], job[1], pendingIsWrite);
                };
                gap.Start();
                UpdateButtons();
            });
        }

        void Run(string name, string arguments, bool isWrite)
        {
            if (chkDebug.Checked) arguments += " --debug";
            ProcessStartInfo psi = new ProcessStartInfo(ExePath, arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = true;
            psi.WorkingDirectory = Application.StartupPath;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            Process p = new Process();
            p.StartInfo = psi;
            p.EnableRaisingEvents = true;
            p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) OnOutput(e.Data); };
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) AppendLog(e.Data); };
            p.Exited += delegate { BeginInvoke(new MethodInvoker(Finished)); };

            jobName = name;
            jobIsWrite = isWrite;
            progress.Value = 0;
            AppendLog("> kw1281 " + arguments);
            try
            {
                p.Start();
            }
            catch (Exception ex)
            {
                AppendLog("Could not start kw1281: " + ex.Message, LogViewerTheme.Red);
                UpdateButtons();
                return;
            }
            p.StandardInput.Close(); // never wait for a key press
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            process = p;
            SetStatus(name + (isWrite ? " in progress: do not unplug the cable or turn the ignition off." : " in progress..."),
                isWrite ? LogViewerTheme.Amber : LogViewerTheme.Text);
            UpdateButtons();
        }

        /// <summary>kw1281test prints its progress as lines like "42%": they drive the bar instead of
        /// filling the log.</summary>
        void OnOutput(string line)
        {
            string t = line.Trim();
            int percent;
            if (t.Length >= 2 && t.Length <= 4 && t.EndsWith("%") && int.TryParse(t.Substring(0, t.Length - 1), out percent))
            {
                SetProgress(Math.Max(0, Math.Min(100, percent)));
                return;
            }
            AppendLog(line);
        }

        void SetProgress(int percent)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action<int>(SetProgress), percent); return; }
            progress.Value = percent;
            if (ProgressChanged != null) ProgressChanged(jobName, percent);
            SetStatus(jobName + " " + percent + " %" + (jobIsWrite ? ": do not unplug the cable or turn the ignition off." : ""),
                jobIsWrite ? LogViewerTheme.Amber : LogViewerTheme.Text);
        }

        void Finished()
        {
            if (process == null) return;
            process.WaitForExit(); // flushes the output events
            int code = process.ExitCode;
            process.Dispose();
            process = null;
            UpdateButtons();
            bool ok = code == 0;
            AppendLog(jobName + (ok ? " done." : " failed (exit code " + code + ")."), ok ? LogViewerTheme.Green : LogViewerTheme.Red);

            if (jobName == "Read")
            {
                ok = ok && File.Exists(readTarget) && new FileInfo(readTarget).Length == Edc15FlashSize;
                if (ok)
                {
                    progress.Value = 100;
                    SetStatus("Read saved to " + Path.GetFileName(readTarget), LogViewerTheme.Green);
                    CompareWithOpenFile(readTarget);
                }
                else SetStatus("Read failed: see the log (tick Debug and retry for the full trace).", LogViewerTheme.Red);
            }
            else if (ok)
            {
                progress.Value = 100;
                SetStatus(jobName + " done.", LogViewerTheme.Green);
            }
            else SetStatus(jobName + " failed: see the log (tick Debug and retry for the full trace).", LogViewerTheme.Red);

            if (ok) ignition.Begin(jobName);
        }

        void CompareWithOpenFile(string read)
        {
            if (openFile == null || !File.Exists(openFile)) return;
            byte[] a = File.ReadAllBytes(openFile), b = File.ReadAllBytes(read);
            if (a.Length != b.Length) { AppendLog("The open file is " + a.Length / 1024 + " KB, the read " + b.Length / 1024 + " KB."); return; }
            int diff = 0;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) diff++;
            AppendLog(diff == 0 ? "The read is identical to the open file." : diff + " bytes differ from the open file.",
                diff == 0 ? LogViewerTheme.Green : LogViewerTheme.Text);
        }

        void StopProcess()
        {
            if (pending != null)
            {
                pending = null;
                AppendLog("Stopped.", LogViewerTheme.Amber);
                SetStatus("Stopped.", LogViewerTheme.Dim);
                UpdateButtons();
                return;
            }
            if (process == null || jobIsWrite) return;
            try { process.Kill(); } catch (Exception) { }
            AppendLog("Stopped.", LogViewerTheme.Amber);
        }

        /// <summary>Closing (the panel's close box, or the suite) is refused while a job runs: a write must
        /// finish, a read or an identify is stopped with Stop first.</summary>
        void Form_Closing(object sender, FormClosingEventArgs e)
        {
            if (!Busy) return;
            e.Cancel = true;
            MessageBox.Show(this, jobIsWrite && process != null ? "The ECU is being written: wait until it is done."
                : ignition.Active ? "Finish the ignition off / on cycle first."
                : "A job is running: wait for the end, or click Stop.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ------------------------------------------------------------------ log

        void SetStatus(string text, Color color)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = color;
        }

        /// <summary>
        /// kw1281test lines hidden unless Debug is on: start-up banner, port opening, wake-up and
        /// block traffic, raw bytes, stack traces. Without Debug kw1281test already drops most of them
        /// (QuietLog); with Debug they are also in KW1281Test.log next to VAGSuite.exe.
        /// </summary>
        static readonly string[] NoisePrefixes = {
            "Version ", "Command Line:", "OSVersion:", ".NET Version:", "Culture:", "Opening ", "Setting FTDI",
            "Sending wakeup", "Retrying wakeup", "Reading sync byte", "SEND ", "Received:", "  RX:", "Sent:",
            "Dropped before request:", "Block:", "Blocks received:", "Partial block:", "Read timeout:", "Write timeout:",
            "KW Version:", "Done!", "Unhandled exception:", "   at ", "--- End of", "Warning: Unable to disable GC",
            "Erasing sector at", "> kw1281",
        };

        internal static bool IsNoise(string line)
        {
            if (line.Trim().Length == 0) return true;
            foreach (string p in NoisePrefixes) if (line.StartsWith(p, StringComparison.Ordinal)) return true;
            // "Sending ReadIdent block", "Sending EndCommunication block", ... (not "Sending flash loader...")
            if (line.StartsWith("Sending ", StringComparison.Ordinal) && (line.EndsWith(" block") || line.Contains(" block (")))
                return true;
            if (line.StartsWith("Sector ", StringComparison.Ordinal) && line.Contains("ECU checksum")) return true;
            return false;
        }

        /// <summary>Red for failures, amber for retries / warnings, green for success, else the text color.</summary>
        internal static Color ColorOf(string line)
        {
            string l = line.ToLowerInvariant();
            if (l.StartsWith("caught:") || l.Contains("fail") || l.Contains("error") || l.Contains("unable")
                || l.Contains("did not") || l.Contains("mismatch") || l.Contains("refus"))
                return l.Contains("retrying") || l.Contains("trying next") ? LogViewerTheme.Amber : LogViewerTheme.Red;
            if (l.Contains("retry") || l.Contains("warning") || l.Contains("declined") || l.Contains("soft-brick"))
                return LogViewerTheme.Amber;
            if (l.StartsWith("verified") || l.Contains("successful") || l.Contains("identical") || l.StartsWith("saved ")
                || l.Contains("rebooted to normal"))
                return LogViewerTheme.Green;
            return LogViewerTheme.Text;
        }

        void AppendLog(string line) { AppendLog(line, Color.Empty); }

        /// <summary>Suite lines carry their color; kw1281test lines (Color.Empty) get ColorOf.</summary>
        void AppendLog(string line, Color color)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action<string, Color>(AppendLog), line, color); return; }
            string entry = (color.IsEmpty ? "k" : color.ToArgb().ToString("X8")) + "|" + line;
            lines.Add(entry);
            if (lines.Count > 20000) { lines.RemoveRange(0, 10000); ShowLog(); return; }
            Write(entry);
        }

        void Write(string entry)
        {
            int sep = entry.IndexOf('|');
            string tag = entry.Substring(0, sep), line = entry.Substring(sep + 1);
            bool suite = tag != "k";
            if (!suite && !chkDebug.Checked && IsNoise(line)) return;
            if (suite && !chkDebug.Checked && line.StartsWith("> ")) return;
            Color c = suite ? Color.FromArgb(int.Parse(tag, System.Globalization.NumberStyles.HexNumber)) : ColorOf(line);
            if (suite && c == LogViewerTheme.Accent && txtLog.TextLength > 0) txtLog.AppendText(Environment.NewLine);  // a job starts
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.SelectionLength = 0;
            txtLog.SelectionColor = c;
            txtLog.AppendText((suite || chkDebug.Checked ? "" : "  ") + line + Environment.NewLine);
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.ScrollToCaret();
        }

        void ShowLog()
        {
            txtLog.SuspendLayout();
            txtLog.Clear();
            foreach (string e in lines) Write(e);
            txtLog.ResumeLayout();
        }
    }

    /// <summary>Caption on top, big value below (OBD voltage, PC battery).</summary>
    class InfoTile : Control
    {
        readonly string caption;
        string value = "", note = "";
        Color valueColor = LogViewerTheme.Text;

        public InfoTile(string caption)
        {
            this.caption = caption;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = LogViewerTheme.Field;
        }

        public string Value { get { return value; } set { this.value = value; Invalidate(); } }
        public Color ValueColor { get { return valueColor; } }

        public void Set(string value, string note, Color color)
        {
            this.value = value;
            this.note = note;
            valueColor = color;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (Pen p = new Pen(LogViewerTheme.Line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            using (Font small = new Font("Segoe UI", 8f))
            using (Font big = new Font("Segoe UI", 15f, FontStyle.Bold))
            {
                TextRenderer.DrawText(g, caption.ToUpperInvariant(), small, new Rectangle(8, 4, Width - 16, 16), LogViewerTheme.Dim,
                    TextFormatFlags.Left | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, note, small, new Rectangle(8, 4, Width - 16, 16), LogViewerTheme.Dim,
                    TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, value, big, new Rectangle(6, 18, Width - 12, Height - 20), valueColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }

    /// <summary>Flat dark progress bar (the native one ignores colors under visual styles).</summary>
    class FlatProgress : Control
    {
        int value;

        public FlatProgress()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = LogViewerTheme.Field;
        }

        public int Value
        {
            get { return value; }
            set { this.value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int w = (Width - 2) * value / 100;
            using (Brush b = new SolidBrush(value >= 100 ? LogViewerTheme.Green : LogViewerTheme.Accent))
                if (w > 0) e.Graphics.FillRectangle(b, 1, 1, w, Height - 2);
            using (Pen p = new Pen(LogViewerTheme.Line)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    /// <summary>
    /// After a read or a write, as MPPS: "turn the ignition OFF" and an Ignition is OFF button, then a
    /// progress bar of <see cref="OffSeconds"/> s (the ECU powers down completely), then "turn the ignition
    /// back ON" and an Ignition is ON button. While it is shown the ECU panel counts as busy: the suite stays
    /// locked and the panel cannot be closed.
    /// </summary>
    class IgnitionBar : Panel
    {
        public const int OffSeconds = 5;
        readonly Label title = new Label();
        readonly Label hint = new Label();
        readonly FlatProgress bar = new FlatProgress();
        readonly Button button = new Button();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        int step, tenths;

        /// <summary>Raised when the cycle starts and when the user ends it (Busy changes).</summary>
        public event EventHandler ActiveChanged;
        /// <summary>Progress of the ignition-off wait, 0..100.</summary>
        public event Action<int> Progress;

        public IgnitionBar()
        {
            Dock = DockStyle.Top;
            Height = 78;
            BackColor = LogViewerTheme.Panel;
            Visible = false;
            Padding = new Padding(16, 10, 12, 10);

            title.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            title.ForeColor = LogViewerTheme.Text;
            title.Dock = DockStyle.Top;
            title.Height = 24;
            hint.ForeColor = LogViewerTheme.Dim;
            hint.Dock = DockStyle.Top;
            hint.Height = 20;
            bar.Dock = DockStyle.Top;
            bar.Height = 10;
            Panel text = new Panel();
            text.Dock = DockStyle.Fill;
            text.Controls.Add(bar);
            text.Controls.Add(hint);
            text.Controls.Add(title);
            Panel right = new Panel();
            right.Dock = DockStyle.Right;
            right.Width = 170;
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = LogViewerTheme.Field;
            button.ForeColor = LogViewerTheme.Text;
            button.FlatAppearance.BorderColor = LogViewerTheme.Line;
            button.FlatAppearance.MouseOverBackColor = LogViewerTheme.Hover;
            button.FlatAppearance.MouseDownBackColor = LogViewerTheme.Pressed;
            button.SetBounds(14, 12, 150, 34);
            button.Click += delegate { if (step == 0) StartWait(); else if (step == 2) End(); };
            right.Controls.Add(button);
            Controls.Add(text);
            Controls.Add(right);

            timer.Interval = 100;
            timer.Tick += delegate
            {
                tenths++;
                int pct = tenths * 100 / (OffSeconds * 10);
                bar.Value = pct;
                if (Progress != null) Progress(Math.Min(100, pct));
                int left = OffSeconds - tenths / 10;
                if (tenths >= OffSeconds * 10) ShowOn();
                else hint.Text = "Keep the ignition off: " + left + " s.";
            };
            Disposed += delegate { timer.Dispose(); };
        }

        /// <summary>True from Begin until the user confirms the ignition is back on.</summary>
        public bool Active { get { return Visible; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Brush b = new SolidBrush(step == 2 ? LogViewerTheme.Green : LogViewerTheme.Accent))
                e.Graphics.FillRectangle(b, 0, 0, 4, Height);
            using (Pen p = new Pen(LogViewerTheme.Line)) e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }

        public void Begin(string jobName)
        {
            step = 0;
            tenths = 0;
            title.Text = jobName + " done: turn the ignition OFF";
            hint.Text = "Leave the cable plugged in. Click the button once the ignition is off.";
            bar.Value = 0;
            button.Text = "Ignition is OFF";
            button.Visible = true;
            Invalidate();
            Visible = true;
            button.Focus();
            if (ActiveChanged != null) ActiveChanged(this, EventArgs.Empty);
        }

        void StartWait()
        {
            step = 1;
            tenths = 0;
            title.Text = "Keep the ignition OFF";
            hint.Text = "Keep the ignition off: " + OffSeconds + " s.";
            button.Visible = false;            // nothing to click while the bar runs
            timer.Start();
        }

        void ShowOn()
        {
            timer.Stop();
            step = 2;
            bar.Value = 100;
            title.Text = "Turn the ignition back ON";
            hint.Text = "Then click the button: the ECU starts again from a clean power-up.";
            button.Text = "Ignition is ON";
            button.Visible = true;
            button.Focus();
            Invalidate();
        }

        void End()
        {
            timer.Stop();
            Visible = false;
            if (ActiveChanged != null) ActiveChanged(this, EventArgs.Empty);
        }
    }
}
