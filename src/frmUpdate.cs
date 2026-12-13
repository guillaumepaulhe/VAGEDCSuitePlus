using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;

namespace VAGSuite
{
    /// <summary>
    /// "An update is available" dialog: the release notes, then Install (download the Setup exe from
    /// GitHub and run it), Release page, Skip this version or Later. DialogResult.OK means the
    /// installer was started in update mode and the app must exit.
    /// </summary>
    public class frmUpdate : XtraForm
    {
        readonly UpdateInfo m_info;
        readonly LabelControl lblTitle = new LabelControl();
        readonly MemoEdit memoNotes = new MemoEdit();
        readonly ProgressBarControl progress = new ProgressBarControl();
        readonly LabelControl lblStatus = new LabelControl();
        readonly SimpleButton btnInstall = new SimpleButton();
        readonly SimpleButton btnPage = new SimpleButton();
        readonly SimpleButton btnSkip = new SimpleButton();
        readonly SimpleButton btnLater = new SimpleButton();
        volatile bool m_cancel;
        bool m_downloading;

        /// <summary>
        /// Asked before a silent update starts the installer, which waits only a short time for the app
        /// to exit: settles anything that could hold up closing (an unsaved live run). False = do not install.
        /// </summary>
        public Func<bool> BeforeInstall;

        /// <summary>True when the user chose "Skip this version".</summary>
        public bool SkipThisVersion { get; private set; }

        public frmUpdate(UpdateInfo info)
        {
            m_info = info;
            Text = "VAGEDCSuite+ update";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(620, 440);
            MinimumSize = new Size(480, 320);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (Exception) { }

            lblTitle.AutoSizeMode = LabelAutoSizeMode.None;
            lblTitle.Appearance.Font = new Font(Font.FontFamily, 10f, FontStyle.Bold);
            lblTitle.SetBounds(12, 12, 596, 20);
            lblTitle.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lblTitle.Text = "VAGEDCSuite+ " + info.Version + " is available (you have " + Application.ProductVersion + ").";

            memoNotes.SetBounds(12, 40, 596, 300);
            memoNotes.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            memoNotes.Properties.ReadOnly = true;
            memoNotes.Properties.ScrollBars = ScrollBars.Vertical;
            memoNotes.Properties.WordWrap = true;
            memoNotes.Text = info.Notes.Trim().Length > 0 ? info.Notes : "(No release notes.)";

            progress.SetBounds(12, 350, 596, 18);
            progress.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            progress.Properties.ShowTitle = true;
            progress.Visible = false;

            lblStatus.AutoSizeMode = LabelAutoSizeMode.None;
            lblStatus.SetBounds(12, 374, 596, 18);
            lblStatus.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            if (!info.HasInstaller)
                lblStatus.Text = "This release has no installer: download it from the release page.";
            else if (!GitHubUpdater.IsInstalled)
                lblStatus.Text = "This copy was not installed with the installer: Install opens the setup wizard.";

            btnInstall.Text = info.HasInstaller ? "Install update" : "Open download page";
            btnInstall.SetBounds(12, 404, 130, 25);
            btnInstall.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnInstall.Click += btnInstall_Click;

            btnPage.Text = "Release page";
            btnPage.SetBounds(150, 404, 110, 25);
            btnPage.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnPage.Click += delegate { GitHubUpdater.OpenUrl(m_info.PageUrl); };

            btnSkip.Text = "Skip this version";
            btnSkip.SetBounds(380, 404, 120, 25);
            btnSkip.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnSkip.Click += delegate { SkipThisVersion = true; DialogResult = DialogResult.Cancel; };

            btnLater.Text = "Later";
            btnLater.SetBounds(508, 404, 100, 25);
            btnLater.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnLater.Click += delegate
            {
                if (m_downloading) m_cancel = true;
                else DialogResult = DialogResult.Cancel;
            };
            CancelButton = btnLater;
            AcceptButton = btnInstall;

            Controls.AddRange(new Control[] { lblTitle, memoNotes, progress, lblStatus, btnInstall, btnPage, btnSkip, btnLater });
            // Focus the button, not the notes (a focused MemoEdit selects all its text).
            memoNotes.TabStop = false;
            ActiveControl = btnInstall;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            memoNotes.SelectionLength = 0;
            btnInstall.Focus();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Closing during the download cancels it; the worker then closes the form.
            if (m_downloading)
            {
                m_cancel = true;
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        void btnInstall_Click(object sender, EventArgs e)
        {
            if (!m_info.HasInstaller)
            {
                GitHubUpdater.OpenUrl(m_info.PageUrl);
                DialogResult = DialogResult.Cancel;
                return;
            }

            m_downloading = true;
            m_cancel = false;
            btnInstall.Enabled = btnPage.Enabled = btnSkip.Enabled = false;
            btnLater.Text = "Cancel";
            progress.Visible = true;
            progress.Properties.Maximum = 100;
            progress.Position = 0;
            lblStatus.Text = "Downloading " + m_info.InstallerName + "...";

            Thread t = new Thread(DownloadWorker);
            t.IsBackground = true;
            t.Start();
        }

        void DownloadWorker()
        {
            string path = null;
            Exception error = null;
            try
            {
                path = GitHubUpdater.DownloadInstaller(m_info, OnProgress, delegate { return m_cancel; });
            }
            catch (Exception ex)
            {
                error = ex;
            }
            try
            {
                BeginInvoke(new MethodInvoker(delegate { DownloadFinished(path, error); }));
            }
            catch (Exception) { }
        }

        void OnProgress(long done, long total)
        {
            int pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
            string text = (done / 1048576.0).ToString("0.0") + " MB" + (total > 0 ? " of " + (total / 1048576.0).ToString("0.0") + " MB" : "");
            try
            {
                BeginInvoke(new MethodInvoker(delegate
                {
                    progress.Position = pct;
                    lblStatus.Text = "Downloading " + m_info.InstallerName + "... " + text;
                }));
            }
            catch (Exception) { }
        }

        void DownloadFinished(string path, Exception error)
        {
            m_downloading = false;
            if (m_cancel || error is OperationCanceledException)
            {
                DialogResult = DialogResult.Cancel;
                return;
            }
            if (error != null)
            {
                progress.Visible = false;
                lblStatus.Text = "";
                btnInstall.Enabled = btnPage.Enabled = btnSkip.Enabled = true;
                btnLater.Text = "Later";
                XtraMessageBox.Show(this, "The update could not be downloaded:\n\n" + error.Message
                    + "\n\nYou can download it from the release page.", "VAGEDCSuite+ update",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (GitHubUpdater.IsInstalled && BeforeInstall != null && !BeforeInstall())
            {
                progress.Visible = false;
                lblStatus.Text = "Update cancelled.";
                btnInstall.Enabled = btnPage.Enabled = btnSkip.Enabled = true;
                btnLater.Text = "Later";
                return;
            }
            lblStatus.Text = "Starting the installer...";
            try
            {
                bool mustExit = GitHubUpdater.RunInstaller(path);
                DialogResult = mustExit ? DialogResult.OK : DialogResult.Cancel;
            }
            catch (Exception ex)
            {
                // E.g. the user refused the SmartScreen / UAC prompt.
                XtraMessageBox.Show(this, "The installer could not be started:\n\n" + ex.Message + "\n\n" + path,
                    "VAGEDCSuite+ update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.Cancel;
            }
        }
    }
}
