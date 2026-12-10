using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DevExpress.LookAndFeel;
using DevExpress.Skins;
using Nevron.Chart;
using Nevron.Chart.WinForm;
using Nevron.GraphicsCore;

namespace VAGSuite
{
    /// <summary>Dark theme built on the Sharp Plus skin: the ribbon panel (light in Sharp Plus) is
    /// recolored dark, and the parts the skin doesn't reach (map viewer cells and axis headers,
    /// Nevron graphs, WinForms windows written in code, hex viewer) get the same palette.
    /// Everything is skipped when the user picks a light skin.</summary>
    public static class DarkTheme
    {
        /// <summary>Skin used when none was saved yet.</summary>
        public const string BaseSkin = "Sharp Plus";

        // The suite palette = the tool windows' one (LogViewerTheme); Sharp Plus is recolored onto it (ApplySuiteTheme)
        public static readonly Color Back = LogViewerTheme.Panel;            // Sharp Plus Control
        public static readonly Color Window = LogViewerTheme.Back;           // Sharp Plus Window (grids, cells)
        public static readonly Color Deep = Color.FromArgb(17, 18, 21);      // graph backgrounds
        public static readonly Color Text = LogViewerTheme.Text;
        public static readonly Color Dim = LogViewerTheme.Dim;
        public static readonly Color Line = LogViewerTheme.Line;
        public static readonly Color Header = LogViewerTheme.Bar;            // axis header cells
        public static readonly Color Accent = Color.FromArgb(255, 196, 64);  // selected cell
        public static readonly Color GridLine = Color.FromArgb(56, 60, 68);  // row / column lines of the grids (maps list, map viewer)

        public static readonly Pen LinePen = new Pen(Line);
        public static readonly Brush TextBrush = new SolidBrush(Text);
        public static readonly Brush DimBrush = new SolidBrush(Dim);

        /// <summary>True when the current skin is dark (Sharp Plus or another dark skin).</summary>
        public static bool Active
        {
            get
            {
                try
                {
                    Color c = CommonSkins.GetSkin(UserLookAndFeel.Default).TranslateColor(SystemColors.Control);
                    return c.GetBrightness() < 0.5f;
                }
                catch (Exception) { return false; }
            }
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        // ---------------------------------------------------------------- skin

        /// <summary>The skin to start with: the saved one, Sharp Plus when there is none.</summary>
        public static string StartupSkin(string saved)
        {
            return string.IsNullOrEmpty(saved) ? BaseSkin : saved;
        }

        static readonly Dictionary<string, bool> themed = new Dictionary<string, bool>();

        /// <summary>
        /// Recolors the whole Sharp Plus skin (every product: common, editors, grid, bars, docking, ribbon,
        /// form, tabs...) onto the tool windows' palette (<see cref="LogViewerTheme"/>): the slate grays are
        /// moved along one luminance curve (Window -> Back, Control -> Panel, borders and selection stay in
        /// the same order), colored pixels and colors are kept. The ribbon's light panel and buttons are
        /// inverted (light face -> Bar, dark text -> Text). Call it <b>before</b> SetSkinStyle(skinName): the
        /// ribbon caches what it painted. Once per skin, Sharp Plus only; other skins stay as they are.
        /// </summary>
        public static void ApplySuiteTheme(string skinName)
        {
            if (skinName != BaseSkin || themed.ContainsKey(skinName)) return;
            themed[skinName] = true;
            foreach (SkinProductId id in Enum.GetValues(typeof(SkinProductId)))
            {
                Skin skin;
                try { skin = SkinManager.Default.GetSkin(id, skinName); }
                catch (Exception) { continue; }
                if (skin == null) continue;
                try
                {
                    RemapDictionary(skin.Colors, false);
                    RemapDictionary(skin.Properties, false);
                    foreach (SkinElement el in skin.GetElements()) RemapElement(el, id == SkinProductId.Ribbon);
                    if (id == SkinProductId.Grid)
                    {
                        // grid lines: darker than the rows in Sharp Plus, so the curve made them nearly invisible;
                        // lighter than the rows here, as the tool windows' separators
                        SkinElement gridLine = skin["GridLine"];
                        if (gridLine != null) gridLine.Color.BackColor = GridLine;
                        skin.Colors["HeaderLeftRightBorder"] = GridLine;
                    }
                }
                catch (Exception e) { Console.WriteLine("DarkTheme.ApplySuiteTheme " + id + ": " + e.Message); }
            }
        }

        static void RemapElement(SkinElement el, bool ribbon)
        {
            // the ribbon's light parts (panel, buttons, galleries, File tab, popup galleries) are inverted
            bool light = ribbon && el.Image != null && el.Image.Image != null && AverageLum(el.Image.Image) >= 130;
            if (ribbon && !light && !el.Color.BackColor.IsEmpty && !el.Color.BackColor.IsSystemColor && Lum(el.Color.BackColor) >= 180) light = true;
            if (el.Image != null && el.Image.Image != null)
                el.Image.SetImage(Recolor(el.Image.Image, light), el.Image.TransparentColor);
            if (el.Glyph != null && el.Glyph.Image != null && !ribbon)
                el.Glyph.SetImage(Recolor(el.Glyph.Image, false), el.Glyph.TransparentColor);
            SkinColor c = el.Color;
            c.BackColor = Map(c.BackColor, light);
            c.BackColor2 = Map(c.BackColor2, light);
            c.SolidImageCenterColor = Map(c.SolidImageCenterColor, light);
            c.SolidImageCenterColor2 = Map(c.SolidImageCenterColor2, light);
            c.ForeColor = MapFore(c.ForeColor, light || ribbon);
            SkinBorder b = el.Border;
            if (!b.IsEmpty)
            {
                b.Left = Map(b.Left, light);
                b.Top = Map(b.Top, light);
                b.Right = Map(b.Right, light);
                b.Bottom = Map(b.Bottom, light);
            }
            RemapDictionary(el.Properties, light || ribbon);
        }

        /// <summary>Colors stored by name in a skin's Colors / Properties (the dictionary is not public).</summary>
        static void RemapDictionary(object properties, bool lightFore)
        {
            System.Collections.IDictionary d = null;
            for (Type t = properties.GetType(); t != null && d == null; t = t.BaseType)
                foreach (System.Reflection.FieldInfo f in t.GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
                    if (typeof(System.Collections.IDictionary).IsAssignableFrom(f.FieldType)) { d = (System.Collections.IDictionary)f.GetValue(properties); break; }
            if (d == null) return;
            var keys = new List<object>();
            foreach (object k in d.Keys) keys.Add(k);
            foreach (object k in keys)
            {
                if (!(d[k] is Color)) continue;
                string name = k.ToString();
                bool fore = name.IndexOf("Fore", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0;
                d[k] = fore ? MapFore((Color)d[k], lightFore) : Map((Color)d[k], false);
            }
        }

        /// <summary>Call after SetSkinStyle: the ribbon keeps the text colors it read when it was
        /// created (with the designer's skin), so tell every control the look changed.</summary>
        public static void SkinApplied()
        {
            LookAndFeelHelper.ForceDefaultLookAndFeelChanged();
        }

        static int Lum(Color c) { return (c.R * 299 + c.G * 587 + c.B * 114) / 1000; }

        static bool IsGray(int r, int g, int b)
        {
            int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            return max - min <= 40;
        }

        // Sharp Plus luminance -> suite luminance: 70 (Window) -> 23 (LogViewerTheme.Back), 82 (Control) -> 31
        // (Panel), 96 (Highlight) -> 48 (Field), 232 (text) -> 225 (Text). Monotonic: borders and selections
        // keep their order against the faces.
        static readonly int[] curveIn = { 0, 45, 55, 70, 82, 88, 96, 104, 120, 147, 175, 205, 232, 255 };
        static readonly int[] curveOut = { 0, 13, 17, 23, 31, 36, 48, 56, 70, 128, 168, 200, 225, 250 };
        // inverted ribbon parts: light face (204) -> 37 (Bar), lighter hot / pressed states a bit lighter
        static readonly int[] flipIn = { 0, 60, 102, 150, 175, 204, 215, 235, 255 };
        static readonly int[] flipOut = { 225, 150, 70, 54, 46, 37, 44, 52, 58 };

        static int Curve(int[] xin, int[] xout, int v)
        {
            for (int i = 1; i < xin.Length; i++)
                if (v <= xin[i]) return xout[i - 1] + (xout[i] - xout[i - 1]) * (v - xin[i - 1]) / (xin[i] - xin[i - 1]);
            return xout[xout.Length - 1];
        }

        /// <summary>A gray of the target luminance with the palette's slight blue tint.</summary>
        static Color Tinted(int a, int d)
        {
            float t = d / 225f;
            int r = (int)Math.Round(d * (0.955f + 0.035f * t)), b = (int)Math.Round(d * (1.17f - 0.14f * t));
            return Color.FromArgb(a, Math.Max(0, Math.Min(255, r)), d, Math.Max(0, Math.Min(255, b)));
        }

        static Color Map(Color c, bool flip)
        {
            if (c.IsEmpty || c.IsSystemColor || c.A == 0) return c;
            if (!IsGray(c.R, c.G, c.B)) return c;
            int l = Lum(c);
            return Tinted(c.A, flip ? Curve(flipIn, flipOut, l) : Curve(curveIn, curveOut, l));
        }

        /// <summary>Text colors: dark text (drawn on the ribbon's light faces) becomes light.</summary>
        static Color MapFore(Color c, bool onLight)
        {
            if (c.IsEmpty || c.IsSystemColor || c.A == 0) return c;
            if (onLight && IsGray(c.R, c.G, c.B))
            {
                int l = Lum(c);
                if (l < 80) return Text;                                   // 42,44,54 on the light panel
                if (l < 140) return Dim;                                   // 57..70 group captions
            }
            return Map(c, false);
        }

        static int AverageLum(Image img)
        {
            using (Bitmap b = new Bitmap(img))
            {
                long sum = 0, n = 0;
                for (int y = 0; y < b.Height; y++)
                    for (int x = 0; x < b.Width; x++)
                    {
                        Color c = b.GetPixel(x, y);
                        if (c.A < 128) continue;
                        sum += Lum(c);
                        n++;
                    }
                return n == 0 ? 0 : (int)(sum / n);
            }
        }

        static Bitmap Recolor(Image src, bool flip)
        {
            Bitmap bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp)) g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int[] px = new int[bmp.Width * bmp.Height];
            Marshal.Copy(data.Scan0, px, 0, px.Length);
            for (int i = 0; i < px.Length; i++)
            {
                Color c = Color.FromArgb(px[i]);
                if (c.A == 0) continue;
                px[i] = Map(c, flip).ToArgb();
            }
            Marshal.Copy(px, 0, data.Scan0, px.Length);
            bmp.UnlockBits(data);
            return bmp;
        }

        // ---------------------------------------------------------------- map viewer

        /// <summary>Map cell color: the heat color laid over the dark cell background, so the
        /// light cell text stays readable.</summary>
        public static Color Cell(Color heat)
        {
            return Mix(Window, heat, 0.58f);
        }

        /// <summary>Nevron graph: dark background, walls, light labels and axes.</summary>
        public static void StyleChart(NChartControl control)
        {
            if (control == null || !Active) return;
            try
            {
                control.BackgroundStyle.FillStyle = new NColorFillStyle(Deep);
                for (int i = 0; i < control.Labels.Count; i++)
                {
                    NLabel label = control.Labels[i];
                    label.TextStyle.FillStyle = new NColorFillStyle(Text);
                    label.TextStyle.FontStyle = new NFontStyle("Tahoma", 12, FontStyle.Bold);
                }
                for (int ci = 0; ci < control.Charts.Count; ci++)
                {
                    NChart chart = control.Charts[ci];
                    foreach (ChartWallType w in new ChartWallType[] { ChartWallType.Back, ChartWallType.Left, ChartWallType.Floor, ChartWallType.Right, ChartWallType.Front, ChartWallType.Top })
                    {
                        NChartWall wall = chart.Wall(w);
                        if (wall == null) continue;
                        wall.FillStyle = new NColorFillStyle(Window);
                        wall.BorderStyle.Color = Line;
                    }
                    foreach (StandardAxis id in new StandardAxis[] { StandardAxis.PrimaryX, StandardAxis.PrimaryY, StandardAxis.Depth, StandardAxis.SecondaryX, StandardAxis.SecondaryY })
                    {
                        NAxis axis = chart.Axis(id);
                        if (axis == null) continue;
                        NStandardScaleConfigurator sc = axis.ScaleConfigurator as NStandardScaleConfigurator;
                        if (sc == null) continue;
                        sc.LabelStyle.TextStyle.FillStyle = new NColorFillStyle(Text);
                        sc.Title.TextStyle.FillStyle = new NColorFillStyle(Text);
                        sc.RulerStyle.BorderStyle.Color = Line;
                        sc.RulerStyle.FillStyle = new NColorFillStyle(Back);
                        sc.MajorGridStyle.LineStyle.Color = Line;
                        sc.MinorGridStyle.LineStyle.Color = Line;
                        sc.InnerMajorTickStyle.LineStyle.Color = Dim;
                        sc.OuterMajorTickStyle.LineStyle.Color = Dim;
                        sc.InnerMinorTickStyle.LineStyle.Color = Dim;
                        sc.OuterMinorTickStyle.LineStyle.Color = Dim;
                        for (int si = 0; si < sc.StripStyles.Count; si++)
                            ((NScaleStripStyle)sc.StripStyles[si]).FillStyle = new NColorFillStyle(Mix(Window, Text, 0.06f));
                    }
                    for (int si = 0; si < chart.Series.Count; si++)
                    {
                        NSeries series = chart.Series[si] as NSeries;
                        if (series == null) continue;
                        series.DataLabelStyle.TextStyle.FillStyle = new NColorFillStyle(Text);
                        series.DataLabelStyle.TextStyle.BackplaneStyle.FillStyle = new NColorFillStyle(Back);
                        series.DataLabelStyle.TextStyle.BackplaneStyle.StandardFrameStyle.InnerBorderColor = Line;
                        series.DataLabelStyle.TextStyle.BackplaneStyle.StandardFrameStyle.OuterBorderColor = Line;
                    }
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("DarkTheme.StyleChart: " + e.Message);
            }
        }

        // ---------------------------------------------------------------- WinForms controls

        // ---------------------------------------------------------------- every window of the suite

        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        static WinEventProc winEventProc;     // kept alive: the hook calls it
        static IntPtr winEventHook;
        static readonly Dictionary<Form, bool> watched = new Dictionary<Form, bool>();

        /// <summary>
        /// From now on, every WinForms window the suite opens (designer dialogs, message-like forms, forms
        /// written in code) gets, as soon as it is created or shown: the dark Windows title bar, the dark
        /// palette when it is a plain light WinForms form (<see cref="StyleTree"/>), and its hard-coded black
        /// text / white faces turned light / dark (<see cref="FixHardColors"/>). Windows that are not WinForms
        /// forms (message boxes, file dialogs) stay as Windows draws them. Only while the skin is dark.
        /// </summary>
        public static void WatchWindows()
        {
            if (winEventHook != IntPtr.Zero) return;
            winEventProc = OnWinEvent;
            // EVENT_OBJECT_CREATE .. EVENT_OBJECT_SHOW, this process, out of context (delivered on the UI thread)
            winEventHook = SetWinEventHook(0x8000, 0x8002, IntPtr.Zero, winEventProc,
                (uint)System.Diagnostics.Process.GetCurrentProcess().Id, 0, 0);
        }

        static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (ev == 0x8001 || idObject != 0 || hwnd == IntPtr.Zero) return;
            ThemeWindow(Control.FromHandle(hwnd) as Form);
        }

        /// <summary>What WatchWindows does to each new window; also called for the main window, whose
        /// handle exists before the watch starts.</summary>
        public static void ThemeWindow(Form f)
        {
            try
            {
                if (f == null || !f.TopLevel || f.IsDisposed || watched.ContainsKey(f) || !Active) return;
                watched[f] = true;
                f.Disposed += delegate { watched.Remove(f); };
                frmEcuFlash.DarkTitleBar(f);
                if (!IsDevExpress(f) && f.BackColor.GetBrightness() > 0.3f) StyleTree(f);   // the tool windows are dark already
                FixHardColors(f);
            }
            catch (Exception e) { Console.WriteLine("DarkTheme.OnWinEvent: " + e.Message); }
        }

        /// <summary>Hard-coded colors of the original designer files: black text becomes light, white or
        /// light gray faces become dark (DevExpress appearances and plain controls).</summary>
        public static void FixHardColors(Control root)
        {
            if (!Active) return;
            if (root is LogGraph || root is NChartControl) return;
            if (IsDevExpress(root))
            {
                System.Reflection.PropertyInfo p = root.GetType().GetProperty("Appearance", typeof(DevExpress.Utils.AppearanceObject));
                DevExpress.Utils.AppearanceObject a = p == null ? null : p.GetValue(root, null) as DevExpress.Utils.AppearanceObject;
                if (a != null)
                {
                    if (IsHardDark(a.ForeColor)) a.ForeColor = Text;
                    if (IsHardLight(a.BackColor)) a.BackColor = Window;
                    if (IsHardLight(a.BackColor2)) a.BackColor2 = Window;
                }
            }
            else
            {
                if (IsHardDark(root.ForeColor)) root.ForeColor = Text;
                if (IsHardLight(root.BackColor)) root.BackColor = Window;
            }
            foreach (Control c in root.Controls) FixHardColors(c);
        }

        static bool IsHardDark(Color c)
        {
            return !c.IsEmpty && !c.IsSystemColor && c.A > 0 && IsGray(c.R, c.G, c.B) && Lum(c) < 70;
        }

        static bool IsHardLight(Color c)
        {
            return !c.IsEmpty && c.A > 0 && IsGray(c.R, c.G, c.B) && Lum(c) > 200
                && (!c.IsSystemColor || c.ToKnownColor() == KnownColor.Window || c.ToKnownColor() == KnownColor.Control);
        }

        /// <summary>Colors a form written in code (and its controls) when it loads.</summary>
        public static void Attach(Form f)
        {
            f.Load += delegate { StyleTree(f); };
        }

        /// <summary>Dark colors for the plain WinForms controls under <paramref name="root"/>
        /// (DevExpress controls follow the skin by themselves).</summary>
        public static void StyleTree(Control root)
        {
            if (!Active) return;
            Style(root);
            foreach (Control c in root.Controls)
                if (!(c is LogGraph) && !(c is NChartControl)) StyleTree(c);
        }

        static bool IsDevExpress(Control c)
        {
            return c.GetType().Namespace != null && c.GetType().Namespace.StartsWith("DevExpress");
        }

        static void Style(Control c)
        {
            if (c.ContextMenuStrip != null)
            {
                c.ContextMenuStrip.Renderer = new Renderer();
                StyleItems(c.ContextMenuStrip.Items);
            }
            if (IsDevExpress(c)) return;   // the skin colors them
            if (c is TextBoxBase || c is ListBox || c is NumericUpDown || c is ComboBox || c is ListView || c is TreeView)
            {
                c.BackColor = Window;
                c.ForeColor = Text;
                if (c is ComboBox) ((ComboBox)c).FlatStyle = FlatStyle.Flat;
                if (c is ListView) DrawHeaders((ListView)c);
                NativeDark(c);
            }
            else if (c is ScrollBar) NativeDark(c);           // e.g. the hex viewer's
            else if (c is Button)
            {
                Button b = (Button)c;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Line;
                b.BackColor = Header;
                b.ForeColor = Text;
            }
            else if (c is ToolStrip)
            {
                ToolStrip ts = (ToolStrip)c;
                ts.Renderer = new Renderer();
                ts.ForeColor = Text;
                StyleItems(ts.Items);
            }
            else if (c is Form || c is Panel || c is SplitContainer || c is SplitterPanel || c is GroupBox || c is TabPage || c is UserControl)
            {
                c.BackColor = Back;
                c.ForeColor = Text;
            }
            else if (c is Label || c is CheckBox || c is RadioButton)
            {
                if (IsGray(c.ForeColor)) c.ForeColor = Dim;
                else c.ForeColor = Text;
            }
        }

        static void StyleItems(ToolStripItemCollection items)
        {
            foreach (ToolStripItem it in items)
            {
                it.ForeColor = IsGray(it.ForeColor) ? Dim : Text;
                ToolStripComboBox combo = it as ToolStripComboBox;
                if (combo != null)
                {
                    combo.BackColor = Window;
                    combo.ComboBox.FlatStyle = FlatStyle.Flat;
                }
                ToolStripTextBox text = it as ToolStripTextBox;
                if (text != null)
                {
                    text.BackColor = Window;
                    text.BorderStyle = BorderStyle.FixedSingle;
                }
                ToolStripDropDownItem dd = it as ToolStripDropDownItem;
                if (dd != null && dd.HasDropDownItems)
                {
                    dd.DropDown.BackColor = Back;
                    StyleItems(dd.DropDownItems);
                }
            }
        }

        static bool IsGray(Color c)
        {
            return c.IsSystemColor && c.ToKnownColor() == KnownColor.GrayText;
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        /// <summary>List view column headers can't be colored: draw them (rows draw as usual).</summary>
        static void DrawHeaders(ListView lv)
        {
            if (lv.View != View.Details || lv.OwnerDraw) return;
            lv.OwnerDraw = true;
            lv.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { e.DrawDefault = true; };
            lv.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e) { e.DrawDefault = true; };
            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                using (Brush b = new SolidBrush(Header)) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(Line))
                {
                    e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + 3, e.Bounds.Right - 1, e.Bounds.Bottom - 4);
                }
                TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                if (e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
                else if (e.Header.TextAlign == HorizontalAlignment.Center) flags |= TextFormatFlags.HorizontalCenter;
                TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, Rectangle.Inflate(e.Bounds, -4, 0), Text, flags);
            };
        }

        const int LVM_GETHEADER = 0x101F;

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>Tool strip and menu colors for every strip of the suite (the ToolStripManager
        /// renderer while a dark skin is active).</summary>
        public class ColorTable : ProfessionalColorTable
        {
            public ColorTable() { UseSystemColors = false; }
            public override Color ToolStripGradientBegin { get { return Back; } }
            public override Color ToolStripGradientMiddle { get { return Back; } }
            public override Color ToolStripGradientEnd { get { return Back; } }
            public override Color ToolStripBorder { get { return Line; } }
            public override Color StatusStripGradientBegin { get { return Back; } }
            public override Color StatusStripGradientEnd { get { return Back; } }
            public override Color ToolStripDropDownBackground { get { return Back; } }
            public override Color ImageMarginGradientBegin { get { return Back; } }
            public override Color ImageMarginGradientMiddle { get { return Back; } }
            public override Color ImageMarginGradientEnd { get { return Back; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuStripGradientBegin { get { return Back; } }
            public override Color MenuStripGradientEnd { get { return Back; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Back; } }
            public override Color MenuItemBorder { get { return Line; } }
            public override Color MenuItemSelected { get { return Header; } }
            public override Color MenuItemSelectedGradientBegin { get { return Header; } }
            public override Color MenuItemSelectedGradientEnd { get { return Header; } }
            public override Color MenuItemPressedGradientBegin { get { return Window; } }
            public override Color MenuItemPressedGradientEnd { get { return Window; } }
            public override Color ButtonSelectedBorder { get { return Line; } }
            public override Color ButtonSelectedHighlight { get { return Header; } }
            public override Color ButtonSelectedGradientBegin { get { return Header; } }
            public override Color ButtonSelectedGradientMiddle { get { return Header; } }
            public override Color ButtonSelectedGradientEnd { get { return Header; } }
            public override Color ButtonPressedGradientBegin { get { return Window; } }
            public override Color ButtonPressedGradientMiddle { get { return Window; } }
            public override Color ButtonPressedGradientEnd { get { return Window; } }
            public override Color ButtonCheckedGradientBegin { get { return Window; } }
            public override Color ButtonCheckedGradientMiddle { get { return Window; } }
            public override Color ButtonCheckedGradientEnd { get { return Window; } }
            public override Color ButtonCheckedHighlight { get { return Window; } }
            public override Color ButtonCheckedHighlightBorder { get { return Line; } }
            public override Color CheckBackground { get { return Window; } }
            public override Color CheckSelectedBackground { get { return Header; } }
            public override Color GripDark { get { return Line; } }
            public override Color GripLight { get { return Back; } }
            public override Color OverflowButtonGradientBegin { get { return Back; } }
            public override Color OverflowButtonGradientMiddle { get { return Back; } }
            public override Color OverflowButtonGradientEnd { get { return Back; } }
        }

        /// <summary>Tool strip and menu renderer of the suite: the dark color table, and item text / arrows
        /// light (the items keep the system's black ControlText unless a window colors them).</summary>
        public class Renderer : ToolStripProfessionalRenderer
        {
            public Renderer() : base(new ColorTable()) { RoundedEdges = false; }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                Color c = e.TextColor;
                if (!e.Item.Enabled) e.TextColor = LogViewerTheme.Disabled;
                else if (c.IsSystemColor || c.GetBrightness() < 0.35f) e.TextColor = Text;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = e.Item != null && !e.Item.Enabled ? LogViewerTheme.Disabled : Dim;
                base.OnRenderArrow(e);
            }
        }

        /// <summary>Dark native scroll bars (Windows 10 1809+; ignored elsewhere).</summary>
        static void NativeDark(Control c)
        {
            if (c is ComboBox || c is NumericUpDown) return;
            try
            {
                if (c is ListView)
                {
                    SetWindowTheme(c.Handle, "DarkMode_ItemsView", null);
                    IntPtr header = SendMessage(c.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                    if (header != IntPtr.Zero) SetWindowTheme(header, "DarkMode_ItemsView", null);
                }
                else SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            }
            catch (Exception) { }
        }
    }
}
