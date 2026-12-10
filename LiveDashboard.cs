using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VAGSuite
{
    /// <summary>
    /// Big-number view of the log viewer: one tile per channel (value, unit, min / max since the reset, a gauge
    /// with the peak), drawn with GDI+ like <see cref="LogGraph"/>. Boost actual and specified share a tile
    /// that shows the difference. Tiles turn amber / red past their alert limits and grey when the channel
    /// stops updating. Right click: big tile, hide, alerts and gauge range; saved per channel key ("g11.3",
    /// the same for group 011 and fast group 96) under LiveLogger\Dashboard.
    /// </summary>
    public class LiveDashboard : Control
    {
        const string KeyPath = @"Software\VAGEDCSuitePlus\LiveLogger\Dashboard";

        /// <summary>Value shown for a channel (newest while live, else at the cursor).</summary>
        public Func<LogChannel, double> ValueOf;
        /// <summary>Seconds since the channel's last sample while live; NaN otherwise.</summary>
        public Func<LogChannel, double> AgeOf;
        /// <summary>Called by the menu's "Reload limits from the map".</summary>
        public MethodInvoker ReloadMapLimits;

        // ---------- edit mode: drag the tiles, Wide / Hide buttons on each tile ----------
        const string OrderValue = "(order)";               // registry: tile keys in the user's order
        bool editMode;
        Tile dragTile, dropTarget;
        bool dragging, dropAfter;
        Point dragStart, dragAt;

        /// <summary>Edit mode: drag a tile onto another to move it; Wide / Narrow and Hide / Show on each tile;
        /// hidden tiles are shown faded so they can be brought back. The order is saved at each move.</summary>
        public bool EditMode
        {
            get { return editMode; }
            set
            {
                editMode = value;
                dragTile = dropTarget = null;
                dragging = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        class Config
        {
            public bool Big, Hidden;
            public double AmberHi = double.NaN, RedHi = double.NaN, AmberLo = double.NaN, RedLo = double.NaN;
            public double GaugeLo = double.NaN, GaugeHi = double.NaN;
            public double ActAmberHi = double.NaN, ActRedHi = double.NaN;   // pair tiles: on the actual value

            public Config Clone() { return (Config)MemberwiseClone(); }

            /// <summary>"name=value" pairs, the format saved in the registry.</summary>
            public Dictionary<string, string> Fields()
            {
                var f = new Dictionary<string, string>();
                f["big"] = Big ? "1" : "0"; f["hide"] = Hidden ? "1" : "0";
                f["ah"] = Num(AmberHi); f["rh"] = Num(RedHi); f["al"] = Num(AmberLo); f["rl"] = Num(RedLo);
                f["lo"] = Num(GaugeLo); f["hi"] = Num(GaugeHi); f["aah"] = Num(ActAmberHi); f["arh"] = Num(ActRedHi);
                return f;
            }

            public void Set(string name, string val)
            {
                double x;
                if (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) x = double.NaN;
                switch (name)
                {
                    case "big": Big = val == "1"; break;
                    case "hide": Hidden = val == "1"; break;
                    case "ah": AmberHi = x; break;
                    case "rh": RedHi = x; break;
                    case "al": AmberLo = x; break;
                    case "rl": RedLo = x; break;
                    case "lo": GaugeLo = x; break;
                    case "hi": GaugeHi = x; break;
                    case "aah": ActAmberHi = x; break;
                    case "arh": ActRedHi = x; break;
                }
            }
        }

        // limits read from the open file's maps (DashMapLimits), between the built-in defaults and the user's own
        Dictionary<string, MapLimit> mapLimits = new Dictionary<string, MapLimit>();
        string mapFile = "";

        /// <summary>New limits from the maps; the tiles take them, except the values the user set himself.</summary>
        public void SetMapLimits(Dictionary<string, MapLimit> limits, string file)
        {
            mapLimits = limits ?? new Dictionary<string, MapLimit>();
            mapFile = file ?? "";
            foreach (Tile t in tiles) t.Cfg = LoadConfig(t.Key);
            Invalidate();
        }

        /// <summary>Built-in defaults, then the map's limits.</summary>
        Config Base(string key)
        {
            Config d;
            Config c = Defaults.TryGetValue(key, out d) ? d.Clone() : new Config();
            MapLimit m;
            if (!mapLimits.TryGetValue(key, out m)) return c;
            if (!double.IsNaN(m.GaugeLo)) c.GaugeLo = m.GaugeLo;
            if (!double.IsNaN(m.GaugeHi)) c.GaugeHi = m.GaugeHi;
            if (Pairs.ContainsKey(key))
            {
                if (!double.IsNaN(m.AmberHi)) c.ActAmberHi = m.AmberHi;
                if (!double.IsNaN(m.RedHi)) c.ActRedHi = m.RedHi;
            }
            else
            {
                if (!double.IsNaN(m.AmberHi)) c.AmberHi = m.AmberHi;
                if (!double.IsNaN(m.RedHi)) c.RedHi = m.RedHi;
            }
            return c;
        }

        class Tile
        {
            public string Key;              // "g11.3"
            public LogChannel C, Spec;      // Spec: the specified value shown with an actual one
            public Config Cfg;
            public double Min = double.NaN, Max = double.NaN;
            public int Seen;                // samples already in Min / Max
            public Rectangle Rect;
        }

        // actual -> specified, shown in one tile with the difference
        static readonly Dictionary<string, string> Pairs = new Dictionary<string, string>();
        static readonly Dictionary<string, Config> Defaults = new Dictionary<string, Config>();
        // tiles in this order first, the others by group and index
        // Default tile order for VAGEDCSuite+ (group 96 fast logger).
        static readonly string[] Order = { "g1.1", "g11.3", "g11.4", "g96.4", "g4.2", "g1.3", VAGSuite.KLine.LiveReader.EoiName, "g4.4", "g1.4", "g7.3", "g7.1", "g6.1", "g2.2" };

        static Config Def(string key, bool big, double glo, double ghi, double amberHi, double redHi)
        {
            Config c = new Config();
            c.Big = big; c.GaugeLo = glo; c.GaugeHi = ghi; c.AmberHi = amberHi; c.RedHi = redHi;
            Defaults[key] = c;
            return c;
        }

        static LiveDashboard()
        {
            const double N = double.NaN;
            Pairs["g11.3"] = "g11.2";   // boost actual / specified (alerts on the difference)
            Pairs["g3.3"] = "g3.2";     // MAF actual / specified
            Def("g1.1", true, 0, 5000, N, N);
            Def("g11.3", true, 900, 2600, 150, 300);
            Def("g3.3", false, 0, 1100, N, N);
            Def("g96.4", false, 0, 60, N, N);
            Def("g4.2", false, -5, 25, N, N);
            Def("g11.4", false, 0, 100, N, N);
            Def("g1.3", false, 0, 35, N, N);
            Def(VAGSuite.KLine.LiveReader.EoiName, false, -10, 25, N, N);
            Def("g1.4", false, -20, 120, 105, 110);
            Def("g7.1", false, -20, 100, 80, 90);
            Def("g7.3", false, -20, 90, 60, 70);
            Def("g6.1", false, 0, 200, N, N);
        }

        readonly List<Tile> tiles = new List<Tile>();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Dictionary<float, Font> fonts = new Dictionary<float, Font>();
        readonly Font labelFont = new Font("Segoe UI", 9f);
        readonly Font smallFont = new Font("Segoe UI", 8.25f);

        public LiveDashboard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = LogViewerTheme.Back;
            menu.Renderer = new ToolStrip().Renderer;   // replaced by the viewer's dark renderer
        }

        public ContextMenuStrip TileMenu { get { return menu; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (Font f in fonts.Values) f.Dispose();
                labelFont.Dispose();
                smallFont.Dispose();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------- channels ----------

        /// <summary>"096.1 Engine speed (g1.1)" and "001.1 Engine speed" both give "g1.1"; null when neither.</summary>
        public static string KeyOf(LogChannel c)
        {
            Match m = Regex.Match(c.Name, @"\(g(\d+)\.(\d+)\)");
            if (m.Success) return "g" + int.Parse(m.Groups[1].Value) + "." + m.Groups[2].Value;
            m = Regex.Match(c.Name, @"^(\d{1,3})\.(\d+)\b");
            if (m.Success) return "g" + int.Parse(m.Groups[1].Value) + "." + m.Groups[2].Value;
            return null;
        }

        /// <summary>Title of a tile: the name without its "ggg.n " prefix and "(gX.Y)" suffix.</summary>
        static string Title(LogChannel c)
        {
            string s = Regex.Replace(c.Name, @"\s*\(g\d+\.\d+\)\s*$", "");
            s = Regex.Replace(s, @"^\d{1,3}\.\d+\s+", "");
            return s.Length > 0 ? s : c.Name;
        }

        static string Prefix(LogChannel c)
        {
            Match m = Regex.Match(c.Name, @"^\d{1,3}\.\d+");
            return m.Success ? m.Value : "";
        }

        /// <summary>Rebuilds the tiles when the channel set changed; keeps min / max otherwise.</summary>
        public void SetChannels(IList<LogChannel> channels)
        {
            bool same = true;
            int n = 0;
            foreach (Tile t in tiles) { n++; if (t.Spec != null) n++; }
            if (n != channels.Count) same = false;
            else
                foreach (LogChannel c in channels)
                    if (!tiles.Exists(delegate(Tile t) { return t.C == c || t.Spec == c; })) { same = false; break; }
            if (same) return;

            tiles.Clear();
            Dictionary<string, LogChannel> byKey = new Dictionary<string, LogChannel>();
            foreach (LogChannel c in channels)
            {
                string k = KeyOf(c);
                if (k != null && !byKey.ContainsKey(k)) byKey[k] = c;
            }
            List<LogChannel> specs = new List<LogChannel>();
            foreach (KeyValuePair<string, string> p in Pairs)
                if (byKey.ContainsKey(p.Key) && byKey.ContainsKey(p.Value)) specs.Add(byKey[p.Value]);
            foreach (LogChannel c in channels)
            {
                if (specs.Contains(c)) continue;
                Tile t = new Tile();
                t.C = c;
                t.Key = KeyOf(c) ?? c.Name;
                string spec;
                if (Pairs.TryGetValue(t.Key, out spec) && byKey.ContainsKey(spec)) t.Spec = byKey[spec];
                t.Cfg = LoadConfig(t.Key);
                tiles.Add(t);
            }
            userOrder = LoadOrder();
            tiles.Sort(CompareTiles);
            Invalidate();
        }

        static List<string> LoadOrder()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    string[] v = k == null ? null : k.GetValue(OrderValue) as string[];
                    if (v != null) return new List<string>(v);
                }
            }
            catch (Exception) { }
            return new List<string>();
        }

        /// <summary>Saves the current order; keys of channels not in this log keep their place after them.</summary>
        void SaveOrder()
        {
            var o = new List<string>();
            foreach (Tile t in tiles) if (!o.Contains(t.Key)) o.Add(t.Key);
            foreach (string k in userOrder) if (!o.Contains(k)) o.Add(k);
            userOrder = o;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                    k.SetValue(OrderValue, o.ToArray(), RegistryValueKind.MultiString);
            }
            catch (Exception) { }
        }

        List<string> userOrder = new List<string>();

        int Rank(Tile t)
        {
            int u = userOrder.IndexOf(t.Key);
            if (u >= 0) return u;
            int i = Array.IndexOf(Order, t.Key);
            return userOrder.Count + (i < 0 ? Order.Length : i);
        }

        int CompareTiles(Tile a, Tile b)
        {
            int r = Rank(a).CompareTo(Rank(b));
            if (r != 0) return r;
            Match ma = Regex.Match(a.Key, @"^g(\d+)\.(\d+)$"), mb = Regex.Match(b.Key, @"^g(\d+)\.(\d+)$");
            if (ma.Success && mb.Success)
            {
                r = int.Parse(ma.Groups[1].Value).CompareTo(int.Parse(mb.Groups[1].Value));
                if (r == 0) r = int.Parse(ma.Groups[2].Value).CompareTo(int.Parse(mb.Groups[2].Value));
                return r;
            }
            return string.CompareOrdinal(a.C.Name, b.C.Name);
        }

        /// <summary>Min / max from now on.</summary>
        public void ResetMinMax()
        {
            foreach (Tile t in tiles)
            {
                t.Min = t.Max = double.NaN;
                t.Seen = Math.Max(0, t.C.Value.Length - 1);
            }
            UpdateMinMax();
            Invalidate();
        }

        /// <summary>Takes the samples read since the last call into min / max.</summary>
        public void UpdateMinMax()
        {
            foreach (Tile t in tiles)
            {
                double[] v = t.C.Value;
                if (t.Seen > v.Length) { t.Seen = 0; t.Min = t.Max = double.NaN; }
                for (int i = t.Seen; i < v.Length; i++)
                {
                    if (double.IsNaN(t.Min) || v[i] < t.Min) t.Min = v[i];
                    if (double.IsNaN(t.Max) || v[i] > t.Max) t.Max = v[i];
                }
                t.Seen = v.Length;
            }
        }

        // ---------- settings ----------

        Config LoadConfig(string key)
        {
            Config c = Base(key);
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    string s = k == null ? null : k.GetValue(key) as string;
                    if (s == null) return c;
                    // only what the user changed is saved ("ah=" = no limit); the rest follows the map / defaults
                    foreach (string part in s.Split(';'))
                    {
                        int eq = part.IndexOf('=');
                        if (eq > 0) c.Set(part.Substring(0, eq), part.Substring(eq + 1));
                    }
                }
            }
            catch (Exception) { }
            return c;
        }

        static string Num(double x) { return double.IsNaN(x) ? "" : x.ToString("R", CultureInfo.InvariantCulture); }

        /// <summary>Saves the fields that differ from the map / defaults, so later map changes still apply.</summary>
        void SaveConfig(string key, Config c)
        {
            try
            {
                Dictionary<string, string> b = Base(key).Fields(), f = c.Fields();
                string s = "";
                foreach (KeyValuePair<string, string> p in f)
                    if (b[p.Key] != p.Value) s += (s.Length > 0 ? ";" : "") + p.Key + "=" + p.Value;
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (s.Length > 0) k.SetValue(key, s);
                    else k.DeleteValue(key, false);
                }
            }
            catch (Exception) { }
        }

        void ResetTile(Tile t)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                    if (k != null) k.DeleteValue(t.Key, false);
            }
            catch (Exception) { }
            t.Cfg = LoadConfig(t.Key);
            Invalidate();
        }

        void ResetLayout()
        {
            try { Registry.CurrentUser.DeleteSubKey(KeyPath, false); } catch (Exception) { }
            foreach (Tile t in tiles) t.Cfg = LoadConfig(t.Key);
            userOrder = new List<string>();
            tiles.Sort(CompareTiles);
            Invalidate();
        }

        // ---------- layout ----------

        const int Pad = 8;
        const int CompactWidth = 900;   // narrower (a map viewer docked beside): compact layout
        bool compact;

        void LayoutTiles(out int rowH)
        {
            List<Tile> shown = tiles.FindAll(delegate(Tile t) { return editMode || !t.Cfg.Hidden; });
            int w = ClientSize.Width, h = ClientSize.Height;
            compact = w < CompactWidth;
            // compact: narrower tiles (4 columns at 700 px), no min / max line, and a wide tile that
            // doesn't fit the rest of a row leaves the gap to the next narrow tiles (no hole)
            int cols = compact ? Math.Max(2, Math.Min(4, (w - Pad) / 165)) : Math.Max(2, Math.Min(6, (w - Pad) / 230));
            int col = 0, row = 0;
            var place = new List<KeyValuePair<Tile, Point>>();   // x = column, y = row
            var span = new Dictionary<Tile, int>();
            var used = new List<bool[]>();                       // compact: cells taken, by row
            foreach (Tile t in shown)
            {
                int s = Math.Min(t.Cfg.Big ? 2 : 1, cols);
                if (compact)
                {
                    bool found = false;
                    for (int rr = 0; !found; rr++)
                    {
                        if (rr == used.Count) used.Add(new bool[cols]);
                        for (int cc = 0; cc + s <= cols && !found; cc++)
                        {
                            bool free = true;
                            for (int k = 0; k < s; k++) if (used[rr][cc + k]) free = false;
                            if (!free) continue;
                            for (int k = 0; k < s; k++) used[rr][cc + k] = true;
                            place.Add(new KeyValuePair<Tile, Point>(t, new Point(cc, rr)));
                            row = Math.Max(row, rr);
                            found = true;
                        }
                    }
                    span[t] = s;
                    continue;
                }
                if (col + s > cols) { col = 0; row++; }
                place.Add(new KeyValuePair<Tile, Point>(t, new Point(col, row)));
                span[t] = s;
                col += s;
            }
            int rows = shown.Count == 0 ? 1 : row + 1;
            rowH = compact ? Math.Max(64, Math.Min(160, (h - Pad * (rows + 1)) / rows))
                : Math.Max(84, Math.Min(230, (h - Pad * (rows + 1)) / rows));
            float cw = (w - Pad * (cols + 1)) / (float)cols;
            foreach (Tile t in tiles) t.Rect = Rectangle.Empty;
            foreach (KeyValuePair<Tile, Point> p in place)
            {
                int x = (int)(Pad + p.Value.X * (cw + Pad));
                int x2 = (int)(Pad + (p.Value.X + span[p.Key]) * (cw + Pad) - Pad);
                p.Key.Rect = new Rectangle(x, Pad + p.Value.Y * (rowH + Pad), x2 - x, rowH);
            }
        }

        // ---------- painting ----------

        Font ValueFont(float px)
        {
            px = (float)Math.Round(Math.Max(10, px));
            Font f;
            if (!fonts.TryGetValue(px, out f)) { f = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel); fonts[px] = f; }
            return f;
        }

        /// <summary>1234.5 -> "1 235"; small values keep the log viewer's decimals.</summary>
        static string Fmt(double v) { return Fmt(v, false); }

        static string Fmt(double v, bool integer)
        {
            if (double.IsNaN(v)) return "-";
            if (integer || Math.Abs(v) >= 1000)
                return v.ToString("#,0", CultureInfo.InvariantCulture).Replace(",", " ");
            return LogGraph.FormatValue(v);
        }

        /// <summary>Units shown without decimals.</summary>
        static bool IntegerUnit(string unit)
        {
            string u = unit.ToLowerInvariant();
            return u == "/min" || u == "rpm" || u == "mbar" || u == "km/h" || u == "bits";
        }

        /// <summary>"degC" -> "°C", "degBTDC" -> "°BTDC".</summary>
        static string ShowUnit(string unit)
        {
            return unit.StartsWith("deg", StringComparison.OrdinalIgnoreCase) ? "°" + unit.Substring(3) : unit;
        }

        enum Level { None, Amber, Red }

        static Level Alert(Config c, double v)
        {
            if (double.IsNaN(v)) return Level.None;
            if ((!double.IsNaN(c.RedHi) && v >= c.RedHi) || (!double.IsNaN(c.RedLo) && v <= c.RedLo)) return Level.Red;
            if ((!double.IsNaN(c.AmberHi) && v >= c.AmberHi) || (!double.IsNaN(c.AmberLo) && v <= c.AmberLo)) return Level.Amber;
            return Level.None;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            if (tiles.Count == 0)
            {
                TextRenderer.DrawText(g, "No channels yet: open a log, or start the live reading.", labelFont, ClientRectangle,
                    LogViewerTheme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            int rowH;
            LayoutTiles(out rowH);
            foreach (Tile t in tiles)
                if (!t.Rect.IsEmpty && t.Rect.IntersectsWith(e.ClipRectangle)) PaintTile(g, t, rowH);
        }

        void PaintTile(Graphics g, Tile t, int rowH)
        {
            Rectangle r = t.Rect;
            double v = ValueOf != null ? ValueOf(t.C) : double.NaN;
            double spec = t.Spec != null && ValueOf != null ? ValueOf(t.Spec) : double.NaN;
            double delta = v - spec;
            Level level = Alert(t.Cfg, t.Spec != null ? Math.Abs(delta) : v);
            if (t.Spec != null)
            {
                // the actual value against the map's limits (boost limiter, SVBL)
                if (!double.IsNaN(t.Cfg.ActRedHi) && v >= t.Cfg.ActRedHi) level = Level.Red;
                else if (level == Level.None && !double.IsNaN(t.Cfg.ActAmberHi) && v >= t.Cfg.ActAmberHi) level = Level.Amber;
            }
            double age = AgeOf != null ? AgeOf(t.C) : double.NaN;
            bool stale = age > 1;

            Color text = stale ? LogViewerTheme.Disabled : LogViewerTheme.Text;
            Color dim = stale ? LogViewerTheme.Disabled : LogViewerTheme.Dim;
            Color faint = stale ? LogViewerTheme.Line : Color.FromArgb(108, 113, 124);
            Color alert = level == Level.Red ? LogViewerTheme.Red : level == Level.Amber ? LogViewerTheme.Amber : Color.Empty;
            if (stale) alert = Color.Empty;

            using (Brush b = new SolidBrush(LogViewerTheme.Panel)) g.FillRectangle(b, r);
            using (Pen p = new Pen(alert.IsEmpty ? Color.FromArgb(44, 47, 54) : Mix(alert, LogViewerTheme.Panel, 0.55f), alert.IsEmpty ? 1 : 2))
                g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);

            int ix = r.X + 10, iw = r.Width - 20;
            if (editMode)
            {
                PaintEditTile(g, t, rowH);
                return;
            }
            // top line: title left; source, difference or "no update" right
            string right = stale ? "no update " + Math.Floor(age).ToString(CultureInfo.InvariantCulture) + " s" : Prefix(t.C);
            Color rightColor = faint;
            if (t.Spec != null && !stale && !double.IsNaN(delta))
            {
                right = (delta >= 0 ? "+" : "−") + Fmt(Math.Abs(delta), IntegerUnit(t.C.Unit)) + " " + ShowUnit(t.C.Unit);
                rightColor = alert.IsEmpty ? dim : alert;
            }
            Size rs = TextRenderer.MeasureText(g, right, labelFont, Size.Empty, TextFormatFlags.NoPadding);
            if (right.Length == 0) rs = new Size(0, TextRenderer.MeasureText(g, "A", labelFont, Size.Empty, TextFormatFlags.NoPadding).Height);   // computed channels: no "ggg.n"
            Rectangle top = new Rectangle(ix, r.Y + 7, iw, rs.Height);
            TextRenderer.DrawText(g, right, labelFont, top, rightColor, TextFormatFlags.Right | TextFormatFlags.NoPadding);
            string title = Title(t.C) + (t.Spec != null ? "  /  " + Title(t.Spec) : "");
            TextRenderer.DrawText(g, title, labelFont, new Rectangle(ix, top.Y, iw - rs.Width - 8, top.Height), dim,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            // value + unit (+ " / spec")
            int bottomH = compact ? 12 : 30;                   // gauge + min / max (compact: the gauge only)
            int valTop = top.Bottom + 2, valH = r.Bottom - bottomH - valTop;
            float px = Math.Min(valH * 0.95f, (t.Cfg.Big ? 0.62f : 0.5f) * rowH);
            bool integer = IntegerUnit(t.C.Unit);
            string vs = Fmt(v, integer), unit = ShowUnit(t.C.Unit), specText = t.Spec != null ? "/ " + Fmt(spec, integer) : "";
            Font vf = ValueFont(px);
            Font uf = ValueFont(Math.Max(11, px * 0.3f)), sf = ValueFont(px * 0.45f);
            // shrink until it fits the width
            for (int i = 0; i < 12; i++)
            {
                float wv = g.MeasureString(vs, vf, PointF.Empty, StringFormat.GenericTypographic).Width;
                float wu = unit.Length > 0 ? g.MeasureString(unit, uf, PointF.Empty, StringFormat.GenericTypographic).Width + 6 : 0;
                float ws = specText.Length > 0 ? g.MeasureString(specText, sf, PointF.Empty, StringFormat.GenericTypographic).Width + 12 : 0;
                if (wv + wu + ws <= iw || px < 12) break;
                px *= 0.88f;
                vf = ValueFont(px); uf = ValueFont(Math.Max(11, px * 0.3f)); sf = ValueFont(px * 0.45f);
            }
            float baseline = valTop + valH / 2f + vf.Size * 0.36f;   // digits sit around the middle
            float x = ix;
            x += DrawOnBaseline(g, vs, vf, alert.IsEmpty ? text : alert, x, baseline);
            if (unit.Length > 0) x += 6 + DrawOnBaseline(g, unit, uf, dim, x + 6, baseline);
            if (specText.Length > 0) DrawOnBaseline(g, specText, sf, dim, x + 12, baseline);

            // gauge: fill to the value, tick at the max since the reset
            double lo = t.Cfg.GaugeLo, hi = t.Cfg.GaugeHi;
            if (double.IsNaN(lo) || double.IsNaN(hi) || hi <= lo) { lo = t.C.Min; hi = t.C.Max; }
            int gy = r.Bottom - bottomH + 4;
            using (Brush b = new SolidBrush(Color.FromArgb(44, 47, 54))) g.FillRectangle(b, ix, gy, iw, 4);
            if (hi > lo && !double.IsNaN(v))
            {
                float f = (float)Math.Max(0, Math.Min(1, (v - lo) / (hi - lo)));
                Color fill = stale ? LogViewerTheme.Disabled : alert.IsEmpty ? LogViewerTheme.Accent : alert;
                using (Brush b = new SolidBrush(fill)) g.FillRectangle(b, ix, gy, iw * f, 4);
                if (!double.IsNaN(t.Max))
                {
                    float m = (float)Math.Max(0, Math.Min(1, (t.Max - lo) / (hi - lo)));
                    using (Brush b = new SolidBrush(text)) g.FillRectangle(b, ix + iw * m - 1, gy - 3, 2, 10);
                }
            }
            if (compact) return;
            Rectangle mm = new Rectangle(ix, gy + 9, iw, 14);
            TextRenderer.DrawText(g, "min " + Fmt(t.Min, integer), smallFont, mm, faint, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "max " + Fmt(t.Max, integer), smallFont, mm, faint, TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }

        /// <summary>Tile buttons in edit mode: [Wide|Narrow] [Hide|Show], top right.</summary>
        void EditButtons(Tile t, out Rectangle size, out Rectangle hide)
        {
            Rectangle r = t.Rect;
            hide = new Rectangle(r.Right - 10 - 52, r.Y + 8, 52, 22);
            size = new Rectangle(hide.X - 6 - 62, r.Y + 8, 62, 22);
        }

        void PaintEditTile(Graphics g, Tile t, int rowH)
        {
            Rectangle r = t.Rect;
            bool hidden = t.Cfg.Hidden, moving = dragging && t == dragTile;
            Color back = moving ? Mix(LogViewerTheme.Accent, LogViewerTheme.Panel, 0.18f) : LogViewerTheme.Panel;
            using (Brush b = new SolidBrush(back)) g.FillRectangle(b, r);
            using (Pen p = new Pen(moving ? LogViewerTheme.Accent : Color.FromArgb(90, 96, 110), moving ? 2 : 1))
            {
                p.DashStyle = DashStyle.Dash;
                g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
            Color text = hidden ? LogViewerTheme.Disabled : LogViewerTheme.Text;
            Rectangle size, hide;
            EditButtons(t, out size, out hide);
            TextRenderer.DrawText(g, "\u2630  " + Title(t.C), labelFont, new Rectangle(r.X + 10, r.Y + 11, size.X - r.X - 16, 18),
                text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            EditButton(g, size, t.Cfg.Big ? "Narrow" : "Wide", false);
            EditButton(g, hide, hidden ? "Show" : "Hide", hidden);
            string hint = hidden ? "hidden" : (t.Cfg.Big ? "wide tile" : "") ;
            TextRenderer.DrawText(g, "drag to move" + (hint.Length > 0 ? "  \u00B7  " + hint : ""), smallFont,
                new Rectangle(r.X + 10, r.Bottom - 22, r.Width - 20, 14), LogViewerTheme.Dim, TextFormatFlags.NoPadding);
            if (dragging && t == dropTarget && dropTarget != dragTile)
            {
                int x = dropAfter ? r.Right + Pad / 2 - 2 : r.X - Pad / 2 - 2;
                using (Brush b = new SolidBrush(LogViewerTheme.Accent)) g.FillRectangle(b, x, r.Y, 4, r.Height);
            }
        }

        void EditButton(Graphics g, Rectangle b, string text, bool accent)
        {
            using (Brush br = new SolidBrush(LogViewerTheme.Field)) g.FillRectangle(br, b);
            using (Pen p = new Pen(accent ? LogViewerTheme.Accent : LogViewerTheme.Line)) g.DrawRectangle(p, b.X, b.Y, b.Width - 1, b.Height - 1);
            TextRenderer.DrawText(g, text, smallFont, b, accent ? LogViewerTheme.Accent : LogViewerTheme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        // ---------- edit mode: mouse ----------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!editMode || e.Button != MouseButtons.Left) return;
            Tile t = TileAt(e.Location);
            if (t == null) return;
            Rectangle size, hide;
            EditButtons(t, out size, out hide);
            if (size.Contains(e.Location)) { t.Cfg.Big = !t.Cfg.Big; SaveConfig(t.Key, t.Cfg); Invalidate(); return; }
            if (hide.Contains(e.Location)) { t.Cfg.Hidden = !t.Cfg.Hidden; SaveConfig(t.Key, t.Cfg); Invalidate(); return; }
            dragTile = t;
            dragStart = e.Location;
            dragging = false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!editMode) return;
            if (dragTile == null)
            {
                Tile over = TileAt(e.Location);
                Cursor = over != null ? Cursors.SizeAll : Cursors.Default;
                return;
            }
            if (!dragging && Math.Abs(e.X - dragStart.X) + Math.Abs(e.Y - dragStart.Y) < 5) return;
            dragging = true;
            dragAt = e.Location;
            Tile target = TileAt(e.Location);
            if (target == null)
            {
                // between tiles or past the last one: the nearest tile, after it when right / below
                double best = double.MaxValue;
                foreach (Tile t in tiles)
                {
                    if (t.Rect.IsEmpty) continue;
                    double dx = Math.Max(0, Math.Max(t.Rect.X - e.X, e.X - t.Rect.Right)), dy = Math.Max(0, Math.Max(t.Rect.Y - e.Y, e.Y - t.Rect.Bottom));
                    double d = dx * dx + dy * dy;
                    if (d < best) { best = d; target = t; }
                }
            }
            dropTarget = target;
            dropAfter = target != null && e.X > target.Rect.X + target.Rect.Width / 2;
            Invalidate();
        }

        static float DrawOnBaseline(Graphics g, string s, Font f, Color c, float x, float baseline)
        {
            FontFamily ff = f.FontFamily;
            float ascent = f.Size * ff.GetCellAscent(f.Style) / ff.GetEmHeight(f.Style);
            using (Brush b = new SolidBrush(c))
                g.DrawString(s, f, b, x, baseline - ascent, StringFormat.GenericTypographic);
            return g.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic).Width;
        }

        static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R * t + b.R * (1 - t)), (int)(a.G * t + b.G * (1 - t)), (int)(a.B * t + b.B * (1 - t)));
        }

        // ---------- menu ----------

        Tile TileAt(Point p)
        {
            foreach (Tile t in tiles) if (t.Rect.Contains(p)) return t;
            return null;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && dragTile != null)
            {
                if (dragging && dropTarget != null && dropTarget != dragTile)
                {
                    tiles.Remove(dragTile);
                    int i = tiles.IndexOf(dropTarget) + (dropAfter ? 1 : 0);
                    tiles.Insert(i, dragTile);
                    SaveOrder();
                }
                dragTile = dropTarget = null;
                dragging = false;
                Invalidate();
                return;
            }
            if (e.Button != MouseButtons.Right) return;
            Tile t = TileAt(e.Location);
            menu.Items.Clear();
            if (t != null)
            {
                ToolStripMenuItem big = new ToolStripMenuItem("Big tile");
                big.Checked = t.Cfg.Big;
                big.Click += delegate { t.Cfg.Big = !t.Cfg.Big; SaveConfig(t.Key, t.Cfg); Invalidate(); };
                menu.Items.Add(big);
                menu.Items.Add("Alerts and gauge...", null, delegate { EditAlerts(t); });
                menu.Items.Add("Back to the map / default limits", null, delegate { ResetTile(t); });
                menu.Items.Add("Hide", null, delegate { t.Cfg.Hidden = true; SaveConfig(t.Key, t.Cfg); Invalidate(); });
                menu.Items.Add(new ToolStripSeparator());
            }
            List<Tile> hidden = tiles.FindAll(delegate(Tile x) { return x.Cfg.Hidden; });
            ToolStripMenuItem show = new ToolStripMenuItem("Show hidden");
            show.Enabled = hidden.Count > 0;
            foreach (Tile h in hidden)
            {
                Tile ht = h;
                show.DropDownItems.Add(Title(ht.C), null, delegate { ht.Cfg.Hidden = false; SaveConfig(ht.Key, ht.Cfg); Invalidate(); });
            }
            show.DropDown.Renderer = menu.Renderer;
            menu.Items.Add(show);
            menu.Items.Add("Reset min / max", null, delegate { ResetMinMax(); });
            ToolStripMenuItem from = new ToolStripMenuItem(mapLimits.Count > 0 ? "Limits from the map: " + mapFile : "No map limits (no file open in the suite)");
            from.Enabled = false;
            menu.Items.Add(from);
            menu.Items.Add("Reload limits from the map", null, delegate { if (ReloadMapLimits != null) ReloadMapLimits(); });
            menu.Items.Add("Reset layout and alerts", null, delegate { ResetLayout(); });
            menu.Show(this, e.Location);
        }

        void EditAlerts(Tile t)
        {
            string what = t.Spec != null ? "the difference actual - specified (both signs)" : "the value";
            MapLimit ml;
            string fromMap = mapLimits.TryGetValue(t.Key, out ml) ? "From the map (" + mapFile + "): " + ml.Source + "." : "No map limit for this channel.";
            using (Form f = new Form())
            {
                f.Text = "Alerts: " + Title(t.C);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.BackColor = LogViewerTheme.Bar;
                f.ForeColor = LogViewerTheme.Text;
                f.Font = new Font("Segoe UI", 9f);
                bool pair = t.Spec != null;
                int extra = pair ? 2 : 0;
                f.ClientSize = new Size(380, 334 + extra * 28);

                Label info = new Label();
                info.Text = "Alerts apply to " + what + ". Leave a box empty for no limit.\n" + fromMap;
                info.ForeColor = LogViewerTheme.Dim;
                info.SetBounds(12, 10, 356, 94);
                f.Controls.Add(info);

                List<string> names = new List<string>(new string[] { "Amber at or above", "Red at or above", "Amber at or below", "Red at or below", "Gauge from", "Gauge to" });
                List<double> vals = new List<double>(new double[] { t.Cfg.AmberHi, t.Cfg.RedHi, t.Cfg.AmberLo, t.Cfg.RedLo, t.Cfg.GaugeLo, t.Cfg.GaugeHi });
                if (pair)
                {
                    for (int i = 0; i < 4; i++) names[i] = "Difference: " + names[i].ToLowerInvariant();
                    names.Insert(4, "Actual: amber at or above"); vals.Insert(4, t.Cfg.ActAmberHi);
                    names.Insert(5, "Actual: red at or above"); vals.Insert(5, t.Cfg.ActRedHi);
                }
                TextBox[] boxes = new TextBox[names.Count];
                for (int i = 0; i < names.Count; i++)
                {
                    int y = 110 + i * 28 + (i >= 4 ? 8 : 0) + (i >= 4 + extra ? 8 : 0);
                    Label l = new Label();
                    l.Text = names[i];
                    l.SetBounds(12, y + 3, 190, 20);
                    f.Controls.Add(l);
                    TextBox b = new TextBox();
                    b.BorderStyle = BorderStyle.FixedSingle;
                    b.BackColor = LogViewerTheme.Field;
                    b.ForeColor = LogViewerTheme.Text;
                    b.Text = Num(vals[i]);
                    b.SetBounds(210, y, 90, 22);
                    f.Controls.Add(b);
                    Label u = new Label();
                    u.Text = t.C.Unit;
                    u.ForeColor = LogViewerTheme.Dim;
                    u.SetBounds(306, y + 3, 70, 20);
                    f.Controls.Add(u);
                    boxes[i] = b;
                }
                int by = f.ClientSize.Height - 38;
                Button ok = DialogButton("OK", DialogResult.OK, 200, by);
                Button cancel = DialogButton("Cancel", DialogResult.Cancel, 288, by);
                f.Controls.Add(ok);
                f.Controls.Add(cancel);
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                f.FormClosing += delegate(object s, FormClosingEventArgs e)
                {
                    if (f.DialogResult != DialogResult.OK) return;
                    foreach (TextBox b in boxes)
                    {
                        double x;
                        if (b.Text.Trim().Length > 0 && !double.TryParse(b.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out x))
                        {
                            MessageBox.Show(f, "\"" + b.Text + "\" is not a number.", "Alerts");
                            b.Focus();
                            e.Cancel = true;
                            return;
                        }
                    }
                };
                if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
                double[] r = new double[boxes.Length];
                for (int i = 0; i < boxes.Length; i++)
                {
                    string s = boxes[i].Text.Trim().Replace(',', '.');
                    r[i] = s.Length == 0 ? double.NaN : double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
                }
                t.Cfg.AmberHi = r[0]; t.Cfg.RedHi = r[1]; t.Cfg.AmberLo = r[2]; t.Cfg.RedLo = r[3];
                if (pair) { t.Cfg.ActAmberHi = r[4]; t.Cfg.ActRedHi = r[5]; }
                t.Cfg.GaugeLo = r[4 + extra]; t.Cfg.GaugeHi = r[5 + extra];
                SaveConfig(t.Key, t.Cfg);
                Invalidate();
            }
        }

        static Button DialogButton(string text, DialogResult result, int x, int y)
        {
            Button b = new Button();
            b.Text = text;
            b.DialogResult = result;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = LogViewerTheme.Line;
            b.BackColor = LogViewerTheme.Field;
            b.ForeColor = LogViewerTheme.Text;
            b.SetBounds(x, y, 80, 26);
            return b;
        }
    }
}
