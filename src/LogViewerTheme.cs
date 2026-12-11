using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>
    /// The log viewer's own dark look, on the colors of <see cref="LogGraph"/>. It does not depend on
    /// the DevExpress skin: the suite's global ToolStrip renderer takes the skin's Control color for the
    /// strip background (dark with Sharp Plus) but leaves the text black, so every strip, the list and
    /// the panels of the viewer get their colors here.
    /// </summary>
    static class LogViewerTheme
    {
        public static readonly Color Back = Color.FromArgb(22, 23, 27);      // = LogGraph background
        public static readonly Color Panel = Color.FromArgb(30, 32, 37);     // list, = LogGraph pane
        public static readonly Color Bar = Color.FromArgb(36, 38, 44);       // tool bars
        public static readonly Color Field = Color.FromArgb(46, 49, 56);     // combo / text box
        public static readonly Color Hover = Color.FromArgb(54, 58, 66);
        public static readonly Color Pressed = Color.FromArgb(64, 69, 79);
        public static readonly Color Line = Color.FromArgb(52, 55, 63);
        public static readonly Color Text = Color.FromArgb(222, 225, 232);
        public static readonly Color Dim = Color.FromArgb(138, 143, 154);
        public static readonly Color Disabled = Color.FromArgb(86, 90, 100);
        public static readonly Color Accent = Color.FromArgb(80, 170, 255);
        public static readonly Color Green = Color.FromArgb(90, 205, 120);
        public static readonly Color Red = Color.FromArgb(240, 85, 85);
        public static readonly Color Amber = Color.FromArgb(255, 192, 64);

        public static void StyleStrip(ToolStrip ts)
        {
            ts.Renderer = new Renderer();
            ts.BackColor = ts is StatusStrip ? Back : Bar;
            ts.ForeColor = Text;
            if (ts is StatusStrip) return;   // a padding pushes its spring label out of the strip
            ts.Padding = new Padding(4, 2, 4, 2);
            foreach (ToolStripItem it in ts.Items) StyleItem(it);
        }

        public static void StyleItem(ToolStripItem it)
        {
            ToolStripComboBox combo = it as ToolStripComboBox;
            if (combo != null)
            {
                combo.FlatStyle = FlatStyle.Flat;
                combo.BackColor = Field;
                combo.ForeColor = Text;
            }
            ToolStripTextBox text = it as ToolStripTextBox;
            if (text != null)
            {
                text.BorderStyle = BorderStyle.FixedSingle;
                text.BackColor = Field;
                text.ForeColor = Text;
            }
            it.Margin = new Padding(1, 1, 1, 1);
        }

        /// <summary>Dark list with drawn column headers and dark scroll bars; rows draw as usual.</summary>
        public static void StyleList(ListView lv)
        {
            lv.BackColor = Panel;
            lv.ForeColor = Text;
            lv.BorderStyle = BorderStyle.None;
            lv.OwnerDraw = true;
            lv.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = true; };
            lv.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e) { e.DrawDefault = true; };
            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                using (Brush b = new SolidBrush(Bar)) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Line))
                {
                    e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
                }
                TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                if (e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
                else if (e.Header.TextAlign == HorizontalAlignment.Center) flags |= TextFormatFlags.HorizontalCenter;
                TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, Rectangle.Inflate(e.Bounds, -5, 0), Dim, flags);
            };
            if (lv.IsHandleCreated) DarkNative(lv);
            else lv.HandleCreated += delegate { DarkNative(lv); };
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        const int LVM_GETHEADER = 0x101F;

        /// <summary>Windows 10 1809+ dark scroll bars, check boxes and group headers; ignored elsewhere.</summary>
        static void DarkNative(ListView lv)
        {
            try
            {
                SetWindowTheme(lv.Handle, "DarkMode_ItemsView", null);
                IntPtr header = SendMessage(lv.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero) SetWindowTheme(header, "DarkMode_ItemsView", null);
            }
            catch (Exception) { }
        }

        /// <summary>Flat strips: no gradients or rounded borders, light text, checked = accent underline.</summary>
        class Renderer : ToolStripProfessionalRenderer
        {
            public Renderer() : base(new Colors()) { RoundedEdges = false; }

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBackground(e); return; }
                using (Brush b = new SolidBrush(e.ToolStrip.BackColor)) e.Graphics.FillRectangle(b, e.AffectedBounds);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBorder(e); return; }
                Rectangle r = e.AffectedBounds;
                using (Pen p = new Pen(Line))
                {
                    if (e.ToolStrip is StatusStrip) e.Graphics.DrawLine(p, r.Left, r.Top, r.Right, r.Top);
                    else e.Graphics.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
                }
            }

            protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
            {
                ToolStripButton b = e.Item as ToolStripButton;
                Rectangle r = new Rectangle(Point.Empty, e.Item.Size);
                Color fill = Color.Empty;
                if (e.Item.Pressed) fill = Pressed;
                else if (e.Item.Selected && e.Item.Enabled) fill = Hover;
                else if (b != null && b.Checked) fill = Field;
                if (!fill.IsEmpty)
                    using (Brush br = new SolidBrush(fill)) e.Graphics.FillRectangle(br, r);
                if (b != null && b.Checked)
                    using (Brush br = new SolidBrush(e.Item.Enabled ? Accent : Disabled))
                        e.Graphics.FillRectangle(br, r.Left + 2, r.Bottom - 2, r.Width - 4, 2);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                // an item's own color (Start green, Stop red...) wins over the strip's, except when disabled
                Color c = e.Item.ForeColor;
                if (c.IsSystemColor || c == Color.Empty) c = c.ToKnownColor() == KnownColor.GrayText ? Dim : Text;
                if (!e.Item.Enabled) c = Disabled;
                if (e.ToolStrip is ToolStripDropDown && e.Item.Selected) c = Text;
                e.TextColor = c;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown) { base.OnRenderSeparator(e); return; }
                Rectangle r = new Rectangle(Point.Empty, e.Item.Size);
                int x = r.Width / 2;
                using (Pen p = new Pen(Line)) e.Graphics.DrawLine(p, x, r.Top + 4, x, r.Bottom - 4);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = e.Item != null && e.Item.Enabled ? Dim : Disabled;
                base.OnRenderArrow(e);
            }
        }

        class Colors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Bar; } }
            public override Color ImageMarginGradientBegin { get { return Bar; } }
            public override Color ImageMarginGradientMiddle { get { return Bar; } }
            public override Color ImageMarginGradientEnd { get { return Bar; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
            public override Color MenuItemPressedGradientBegin { get { return Pressed; } }
            public override Color MenuItemPressedGradientEnd { get { return Pressed; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Bar; } }
            public override Color CheckBackground { get { return Field; } }
            public override Color CheckSelectedBackground { get { return Hover; } }
            public override Color CheckPressedBackground { get { return Pressed; } }
            public override Color ButtonSelectedBorder { get { return Hover; } }
            public override Color OverflowButtonGradientBegin { get { return Bar; } }
            public override Color OverflowButtonGradientMiddle { get { return Bar; } }
            public override Color OverflowButtonGradientEnd { get { return Bar; } }
        }
    }
}
