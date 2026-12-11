using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>
    /// Startup splash in the style of the logo and docs/social-preview.png: dark background, the
    /// logo tile (Resources\splash-logo.png = docs/logo.png), the name with its blue underline, the
    /// tagline, then the version and a loading line. Drawn in code, so it stays sharp.
    /// </summary>
    public class frmSplash : Form
    {
        static readonly Color Background = Color.FromArgb(26, 29, 34);    // #1A1D22
        static readonly Color Outline = Color.FromArgb(42, 47, 55);       // #2A2F37
        static readonly Color Accent = Color.FromArgb(0, 137, 253);       // #0089FD
        static readonly Color Muted = Color.FromArgb(160, 168, 180);      // tagline grey
        static readonly Color Faint = Color.FromArgb(128, 136, 148);

        readonly Image m_logo;
        string m_status = "Loading…";

        public frmSplash()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(640, 360);
            BackColor = Background;
            Text = "VAGEDCSuite+";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            try
            {
                using (System.IO.Stream s = typeof(frmSplash).Assembly.GetManifestResourceStream("VAGSuite.Resources.splash-logo.png"))
                {
                    if (s != null) m_logo = new Bitmap(Image.FromStream(s));
                }
            }
            catch (Exception) { }
        }

        /// <summary>The text of the bottom-left line ("Loading…" by default).</summary>
        public void SetStatus(string status)
        {
            m_status = status;
            Invalidate();
            Update();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Windows 11: rounded corners (DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND). No effect before.
            try
            {
                int round = 2;
                DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            }
            catch (Exception) { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int w = ClientSize.Width, h = ClientSize.Height;

            g.Clear(Background);
            using (Pen p = new Pen(Outline))
                g.DrawRectangle(p, 0, 0, w - 1, h - 1);

            // Logo tile, left, centred a little above the middle.
            const int logoSize = 168;
            int logoX = 56, logoY = (h - 40 - logoSize) / 2 + 4;
            if (m_logo != null)
            {
                // High-quality scaling for the logo only: its half-pixel offset would blur the text.
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(m_logo, new Rectangle(logoX, logoY, logoSize, logoSize));
                g.PixelOffsetMode = PixelOffsetMode.Default;
            }

            // Name, blue underline and tagline, as on the social preview.
            int textX = logoX + logoSize + 36;
            using (Font title = new Font("Segoe UI", 40f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font tagline = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Point))
            using (Brush white = new SolidBrush(Color.White))
            using (Brush accent = new SolidBrush(Accent))
            {
                // Large title: GDI+ anti-aliasing at whole pixels.
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                const string name = "VAGEDCSuite+";
                SizeF nameSize = g.MeasureString(name, title, PointF.Empty, StringFormat.GenericTypographic);
                int nameY = (int)Math.Round(logoY + logoSize / 2f - nameSize.Height + 6);
                g.DrawString(name, title, white, textX, nameY, StringFormat.GenericTypographic);
                int lineY = nameY + (int)Math.Ceiling(nameSize.Height) + 4;
                g.FillRectangle(accent, textX, lineY, (int)Math.Ceiling(nameSize.Width) + 4, 4);
                // Small text: GDI (TextRenderer) with native ClearType, crisp at small sizes.
                TextRenderer.DrawText(g, "Bosch EDC15P tuning \u00b7 live logging \u00b7 flashing", tagline,
                    new Point(textX - 2, lineY + 12), Muted, Background, TextFormatFlags.NoPadding);
            }

            // Bottom line: status left, version right, over a thin blue bar.
            using (Font small = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point))
            using (Brush accent = new SolidBrush(Accent))
            {
                Rectangle line = new Rectangle(24, h - 36, w - 48, 20);
                TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
                TextRenderer.DrawText(g, m_status, small, line, Muted, Background, f | TextFormatFlags.Left);
                TextRenderer.DrawText(g, "v" + Application.ProductVersion, small, line, Faint, Background, f | TextFormatFlags.Right);
                g.FillRectangle(accent, 1, h - 4, w - 2, 3);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && m_logo != null) m_logo.Dispose();
            base.Dispose(disposing);
        }
    }
}
