using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>Stacked log panes on one time axis, with a cursor shared by every pane (as the
    /// MaxxECU log viewer). Channels of one unit in a pane share a scale.
    /// Mouse: left click/drag = cursor, Shift+drag = selection, wheel = zoom, right or middle drag
    /// = pan, Ctrl+drag = shift the active log in time, double click = fit.
    /// Keys: Left/Right = previous/next sample (Shift = x10), +/- = zoom, Home/End, Esc = clear selection.</summary>
    public class LogGraph : Control
    {
        public readonly List<LogFile> Logs = new List<LogFile>();
        public LogFile ActiveLog;
        int paneCount = 1;
        public int PaneCount { get { return paneCount; } set { paneCount = Math.Max(1, value); Invalidate(); } }
        public bool FitYToView;

        double viewStart, viewEnd = 1;
        double cursor = double.NaN;
        double selStart = double.NaN, selEnd = double.NaN;

        public double ViewStart { get { return viewStart; } }
        public double ViewEnd { get { return viewEnd; } }
        public double CursorTime { get { return cursor; } }
        public bool HasSelection { get { return !double.IsNaN(selStart) && selEnd > selStart; } }
        public double SelectionStart { get { return selStart; } }
        public double SelectionEnd { get { return selEnd; } }

        public event EventHandler CursorMoved;
        public event EventHandler ViewChanged;
        public event EventHandler SelectionChanged;
        public event EventHandler OffsetChanged;

        const int LeftMargin = 58, RightMargin = 58, TopMargin = 6, BottomMargin = 22, PaneGap = 6;

        static readonly Color Back = Color.FromArgb(22, 23, 27);
        static readonly Color PaneBack = Color.FromArgb(30, 32, 37);
        static readonly Color Grid = Color.FromArgb(48, 51, 58);
        static readonly Color AxisText = Color.FromArgb(160, 165, 175);
        static readonly Color CursorColor = Color.FromArgb(240, 240, 240);
        static readonly Color MarkerColor = Color.FromArgb(255, 200, 60);
        static readonly Color SelColor = Color.FromArgb(50, 120, 170, 255);

        public static readonly Color[] Palette = new Color[] {
            Color.FromArgb(255, 85, 85), Color.FromArgb(80, 200, 255), Color.FromArgb(255, 205, 60),
            Color.FromArgb(110, 225, 110), Color.FromArgb(210, 130, 255), Color.FromArgb(255, 150, 60),
            Color.FromArgb(235, 235, 235), Color.FromArgb(90, 140, 255), Color.FromArgb(255, 110, 180),
            Color.FromArgb(170, 210, 90), Color.FromArgb(60, 220, 190), Color.FromArgb(200, 170, 120) };

        public LogGraph()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.Opaque, true);
            BackColor = Back;
            Font = new Font("Tahoma", 8.25f);
            TabStop = true;
        }

        // ---------- data ranges ----------

        public void GetDataRange(out double t0, out double t1)
        {
            t0 = double.MaxValue; t1 = double.MinValue;
            foreach (LogFile log in Logs)
            {
                if (log.Channels.Count == 0) continue;
                t0 = Math.Min(t0, log.StartTime + log.Offset);
                t1 = Math.Max(t1, log.EndTime + log.Offset);
            }
            if (t0 == double.MaxValue) { t0 = 0; t1 = 1; }
            if (t1 <= t0) t1 = t0 + 1;
        }

        public void ZoomFit()
        {
            double t0, t1;
            GetDataRange(out t0, out t1);
            SetView(t0, t1);
        }

        public void SetView(double t0, double t1)
        {
            if (t1 - t0 < 0.05) { double m = (t0 + t1) / 2; t0 = m - 0.025; t1 = m + 0.025; }
            viewStart = t0; viewEnd = t1;
            Invalidate();
            if (ViewChanged != null) ViewChanged(this, EventArgs.Empty);
        }

        public void Zoom(double factor, double center)
        {
            SetView(center - (center - viewStart) * factor, center + (viewEnd - center) * factor);
        }

        public void ZoomToSelection()
        {
            if (HasSelection) SetView(selStart, selEnd);
        }

        public void ClearSelection()
        {
            selStart = selEnd = double.NaN;
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        public void SetCursor(double t)
        {
            cursor = t;
            // keep the cursor in view
            double w = viewEnd - viewStart;
            if (t < viewStart) SetView(t - w * 0.1, t + w * 0.9);
            else if (t > viewEnd) SetView(t - w * 0.9, t + w * 0.1);
            base.Invalidate(); // the cached background stays valid
            if (CursorMoved != null) CursorMoved(this, EventArgs.Empty);
        }

        // ---------- layout ----------

        Rectangle PlotArea
        {
            get { return new Rectangle(LeftMargin, TopMargin, Math.Max(10, Width - LeftMargin - RightMargin), Math.Max(10, Height - TopMargin - BottomMargin)); }
        }

        Rectangle PaneRect(int p)
        {
            Rectangle a = PlotArea;
            int h = (a.Height - PaneGap * (paneCount - 1)) / paneCount;
            return new Rectangle(a.Left, a.Top + p * (h + PaneGap), a.Width, Math.Max(4, h));
        }

        float X(double t)
        {
            Rectangle a = PlotArea;
            return (float)(a.Left + (t - viewStart) / (viewEnd - viewStart) * a.Width);
        }

        double T(int x)
        {
            Rectangle a = PlotArea;
            return viewStart + (x - a.Left) * (viewEnd - viewStart) / a.Width;
        }

        public IEnumerable<LogChannel> VisibleChannels()
        {
            foreach (LogFile log in Logs)
                foreach (LogChannel c in log.Channels)
                    if (c.Visible && c.Pane < paneCount) yield return c;
        }

        /// <summary>Channels of one pane that share a scale (same unit).</summary>
        class AxisScale
        {
            public string Unit;
            public List<LogChannel> Channels = new List<LogChannel>();
            public double Min, Max;
        }

        static string ScaleKey(LogChannel c)
        {
            return c.Unit.Length > 0 ? c.Unit.ToLowerInvariant() : "\0" + c.Name;
        }

        List<AxisScale> Scales(int pane)
        {
            List<AxisScale> scales = new List<AxisScale>();
            Dictionary<string, AxisScale> byKey = new Dictionary<string, AxisScale>();
            foreach (LogChannel c in VisibleChannels())
            {
                if (c.Pane != pane) continue;
                string key = ScaleKey(c);
                AxisScale s;
                if (!byKey.TryGetValue(key, out s))
                {
                    s = new AxisScale();
                    s.Unit = c.Unit;
                    s.Min = double.MaxValue; s.Max = double.MinValue;
                    byKey[key] = s;
                    scales.Add(s);
                }
                s.Channels.Add(c);
                double mn = c.Min, mx = c.Max, avg;
                if (FitYToView) c.RangeStats(viewStart - c.Log.Offset, viewEnd - c.Log.Offset, out mn, out mx, out avg);
                if (mn != double.MaxValue) { s.Min = Math.Min(s.Min, mn); s.Max = Math.Max(s.Max, mx); }
            }
            foreach (AxisScale s in scales)
            {
                if (s.Min == double.MaxValue) { s.Min = 0; s.Max = 1; }
                double span = s.Max - s.Min;
                if (span <= 0) span = Math.Max(1, Math.Abs(s.Max) * 0.1);
                double lo = s.Min - span * 0.06, hi = s.Max + span * 0.06;
                // round to the tick step so labels are clean
                double step = NiceStep(hi - lo, 5);
                s.Min = Math.Floor(lo / step) * step;
                s.Max = Math.Ceiling(hi / step) * step;
            }
            return scales;
        }

        static double NiceStep(double range, int ticks)
        {
            if (range <= 0) return 1;
            double raw = range / ticks;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double n = raw / mag;
            double nice = n < 1.5 ? 1 : n < 3 ? 2 : n < 7 ? 5 : 10;
            return nice * mag;
        }

        static string Fmt(double v, double step)
        {
            int dec = step >= 1 ? 0 : Math.Min(4, (int)Math.Ceiling(-Math.Log10(step) - 1e-9));
            return v.ToString("F" + dec, CultureInfo.InvariantCulture);
        }

        public static string FormatValue(double v)
        {
            if (double.IsNaN(v)) return "-";
            double a = Math.Abs(v);
            string f = a >= 1000 ? "F0" : a >= 100 ? "F1" : a >= 10 ? "F1" : "F2";
            return v.ToString(f, CultureInfo.InvariantCulture);
        }

        // ---------- painting ----------

        // Everything but the cursor and the legends is drawn once into a bitmap and reused while
        // the cursor moves, so dragging it only blits the bitmap.
        Bitmap cache;
        bool cacheValid;
        List<AxisScale>[] cachedScales = new List<AxisScale>[0];

        /// <summary>Redraws everything (data, view, layout or colors changed).</summary>
        public new void Invalidate()
        {
            cacheValid = false;
            base.Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            cacheValid = false;
            base.OnResize(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && cache != null) { cache.Dispose(); cache = null; }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (Logs.Count == 0 || Width < 1 || Height < 1)
            {
                g.Clear(Back);
                RenderBackground(g);
                return;
            }
            if (!cacheValid || cache == null || cache.Width != Width || cache.Height != Height)
            {
                if (cache == null || cache.Width != Width || cache.Height != Height)
                {
                    if (cache != null) cache.Dispose();
                    cache = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                }
                using (Graphics cg = Graphics.FromImage(cache))
                {
                    cg.Clear(Back);
                    RenderBackground(cg);
                }
                cacheValid = true;
            }
            // a plain copy: the cache is opaque, blending it costs about as much as drawing it
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(cache, 0, 0);
            g.CompositingMode = CompositingMode.SourceOver;
            for (int p = 0; p < paneCount && p < cachedScales.Length; p++) PaintLegend(g, p, cachedScales[p]);
            PaintCursor(g);
        }

        void RenderBackground(Graphics g)
        {
            Rectangle area = PlotArea;
            if (Logs.Count == 0)
            {
                using (Brush b = new SolidBrush(AxisText))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("Open a VCDS log (.CSV), or drop files here", Font, b, ClientRectangle, sf);
                }
                return;
            }

            // time grid
            double tStep = NiceStep(viewEnd - viewStart, Math.Max(2, area.Width / 90));
            using (Pen gridPen = new Pen(Grid))
            using (Brush textBrush = new SolidBrush(AxisText))
            {
                for (int p = 0; p < paneCount; p++)
                {
                    Rectangle r = PaneRect(p);
                    using (Brush pb = new SolidBrush(PaneBack)) g.FillRectangle(pb, r);
                }
                for (double t = Math.Ceiling(viewStart / tStep) * tStep; t <= viewEnd; t += tStep)
                {
                    float x = X(t);
                    for (int p = 0; p < paneCount; p++)
                    {
                        Rectangle r = PaneRect(p);
                        g.DrawLine(gridPen, x, r.Top, x, r.Bottom);
                    }
                    string s = Fmt(t, tStep) + " s";
                    SizeF sz = g.MeasureString(s, Font);
                    g.DrawString(s, Font, textBrush, x - sz.Width / 2, area.Bottom + 4);
                }
            }

            // selection
            if (HasSelection)
            {
                float x0 = Math.Max(area.Left, X(selStart)), x1 = Math.Min(area.Right, X(selEnd));
                if (x1 > x0)
                    using (Brush b = new SolidBrush(SelColor))
                        for (int p = 0; p < paneCount; p++)
                        {
                            Rectangle r = PaneRect(p);
                            g.FillRectangle(b, x0, r.Top, x1 - x0, r.Height);
                        }
            }

            cachedScales = new List<AxisScale>[paneCount];
            for (int p = 0; p < paneCount; p++) cachedScales[p] = PaintPane(g, p);

            // markers
            using (Pen mp = new Pen(MarkerColor))
            using (Brush mb = new SolidBrush(MarkerColor))
            {
                mp.DashStyle = DashStyle.Dash;
                foreach (LogFile log in Logs)
                    foreach (LogMarker m in log.Markers)
                    {
                        float x = X(m.Time + log.Offset);
                        if (x < area.Left || x > area.Right) continue;
                        g.DrawLine(mp, x, area.Top, x, area.Bottom);
                        g.DrawString(m.Text, Font, mb, x + 2, area.Bottom - 14);
                    }
            }
        }

        void PaintCursor(Graphics g)
        {
            Rectangle area = PlotArea;
            if (!double.IsNaN(cursor))
            {
                float x = X(cursor);
                if (x >= area.Left && x <= area.Right)
                {
                    using (Pen cp = new Pen(CursorColor))
                        g.DrawLine(cp, x, area.Top, x, area.Bottom);
                    string s = cursor.ToString("F2", CultureInfo.InvariantCulture) + " s";
                    SizeF sz = g.MeasureString(s, Font);
                    RectangleF lr = new RectangleF(x - sz.Width / 2 - 2, area.Bottom + 2, sz.Width + 4, sz.Height + 2);
                    g.FillRectangle(Brushes.WhiteSmoke, lr);
                    g.DrawString(s, Font, Brushes.Black, lr.X + 2, lr.Y + 1);
                }
            }
        }

        DashStyle DashFor(LogChannel c)
        {
            int i = Math.Max(0, Logs.IndexOf(c.Log));
            switch (i % 4)
            {
                case 1: return DashStyle.Dash;
                case 2: return DashStyle.Dot;
                case 3: return DashStyle.DashDot;
                default: return DashStyle.Solid;
            }
        }

        /// <summary>Grid, axes and traces of a pane; returns its scales for the legend.</summary>
        List<AxisScale> PaintPane(Graphics g, int p)
        {
            Rectangle r = PaneRect(p);
            List<AxisScale> scales = Scales(p);
            if (scales.Count == 0) return scales;

            // Y grid and labels: first scale on the left, second on the right
            using (Pen gridPen = new Pen(Grid))
            {
                for (int si = 0; si < scales.Count && si < 2; si++)
                {
                    AxisScale s = scales[si];
                    int ticks = Math.Max(2, r.Height / 30);
                    double step = NiceStep(s.Max - s.Min, ticks);
                    using (Brush b = new SolidBrush(si == 0 && scales.Count == 1 ? AxisText : s.Channels[0].Color))
                        for (double v = Math.Ceiling(s.Min / step) * step; v <= s.Max + step * 1e-6; v += step)
                        {
                            float y = (float)(r.Bottom - (v - s.Min) / (s.Max - s.Min) * r.Height);
                            if (si == 0) g.DrawLine(gridPen, r.Left, y, r.Right, y);
                            string txt = Fmt(v, step);
                            SizeF sz = g.MeasureString(txt, Font);
                            float ty = Math.Max(r.Top - 2, Math.Min(r.Bottom - sz.Height + 2, y - sz.Height / 2));
                            if (si == 0) g.DrawString(txt, Font, b, r.Left - sz.Width - 3, ty);
                            else g.DrawString(txt, Font, b, r.Right + 3, ty);
                        }
                }
            }

            // traces
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Region oldClip = g.Clip;
            g.SetClip(r);
            double secPerPx = (viewEnd - viewStart) / Math.Max(1, r.Width);
            foreach (AxisScale s in scales)
                foreach (LogChannel c in s.Channels)
                {
                    double t0 = viewStart - c.Log.Offset, t1 = viewEnd - c.Log.Offset;
                    int i0 = Math.Max(0, c.IndexAtOrBefore(t0) - 1);
                    int i1 = Math.Min(c.Time.Length - 1, c.IndexAtOrBefore(t1) + 1);
                    if (i1 < i0) continue;
                    List<PointF> pts = new List<PointF>(i1 - i0 + 1);
                    for (int i = i0; i <= i1; i++)
                    {
                        float x = X(c.Time[i] + c.Log.Offset);
                        float y = (float)(r.Bottom - (c.Value[i] - s.Min) / (s.Max - s.Min) * r.Height);
                        pts.Add(new PointF(x, y));
                    }
                    using (Pen pen = new Pen(c.Color, 1.6f))
                    {
                        pen.DashStyle = DashFor(c);
                        if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
                    }
                    // sample dots once zoomed in enough
                    double avgDt = c.Time.Length > 1 ? (c.Time[c.Time.Length - 1] - c.Time[0]) / (c.Time.Length - 1) : 1;
                    if (avgDt / secPerPx > 14)
                        using (Brush b = new SolidBrush(c.Color))
                            foreach (PointF pt in pts) g.FillEllipse(b, pt.X - 2.5f, pt.Y - 2.5f, 5, 5);
                }
            g.Clip = oldClip;
            g.SmoothingMode = SmoothingMode.None;
            return scales;
        }

        /// <summary>Legend of a pane with the values at the cursor.</summary>
        void PaintLegend(Graphics g, int p, List<AxisScale> scales)
        {
            Rectangle r = PaneRect(p);
            float ly = r.Top + 3;
            bool many = Logs.Count > 1;
            using (Brush bg = new SolidBrush(Color.FromArgb(190, 22, 23, 27)))
                foreach (AxisScale s in scales)
                    foreach (LogChannel c in s.Channels)
                    {
                        string v = double.IsNaN(cursor) ? "" : "  " + FormatValue(c.ValueAt(cursor - c.Log.Offset)) + (c.Unit.Length > 0 ? " " + c.Unit : "");
                        string txt = c.Name + (many ? " [" + c.Log.Name + "]" : "") + v;
                        SizeF sz = g.MeasureString(txt, Font);
                        if (ly + sz.Height > r.Bottom) break;
                        g.FillRectangle(bg, r.Left + 3, ly, sz.Width + 16, sz.Height);
                        using (Pen pen = new Pen(c.Color, 2f))
                        {
                            pen.DashStyle = DashFor(c);
                            g.DrawLine(pen, r.Left + 5, ly + sz.Height / 2, r.Left + 14, ly + sz.Height / 2);
                        }
                        using (Brush b = new SolidBrush(c.Color)) g.DrawString(txt, Font, b, r.Left + 16, ly);
                        ly += sz.Height;
                    }
        }

        // ---------- mouse and keys ----------

        enum Drag { None, Cursor, Select, Pan, Offset }
        Drag drag;
        int dragX;
        double dragViewStart, dragViewEnd, dragOffset, dragT;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (Logs.Count == 0) return;
            dragX = e.X;
            dragViewStart = viewStart; dragViewEnd = viewEnd;
            dragT = T(e.X);
            if (e.Button == MouseButtons.Left)
            {
                if ((ModifierKeys & Keys.Control) != 0 && ActiveLog != null)
                {
                    drag = Drag.Offset;
                    dragOffset = ActiveLog.Offset;
                    Cursor = Cursors.SizeWE;
                }
                else if ((ModifierKeys & Keys.Shift) != 0)
                {
                    drag = Drag.Select;
                    selStart = selEnd = dragT;
                }
                else
                {
                    drag = Drag.Cursor;
                    SetCursor(Clamp(dragT));
                }
            }
            else if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Middle)
            {
                drag = Drag.Pan;
                Cursor = Cursors.Hand;
            }
        }

        double Clamp(double t)
        {
            return Math.Max(viewStart, Math.Min(viewEnd, t));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            double t = T(e.X);
            double secPerPx = (dragViewEnd - dragViewStart) / Math.Max(1, PlotArea.Width);
            switch (drag)
            {
                case Drag.Cursor:
                    SetCursor(Clamp(t));
                    break;
                case Drag.Select:
                    selStart = Math.Min(dragT, t); selEnd = Math.Max(dragT, t);
                    Invalidate();
                    if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
                    break;
                case Drag.Pan:
                    double d = (e.X - dragX) * secPerPx;
                    SetView(dragViewStart - d, dragViewEnd - d);
                    break;
                case Drag.Offset:
                    ActiveLog.Offset = dragOffset + (e.X - dragX) * secPerPx;
                    Invalidate();
                    if (OffsetChanged != null) OffsetChanged(this, EventArgs.Empty);
                    if (CursorMoved != null) CursorMoved(this, EventArgs.Empty);
                    break;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (drag == Drag.Select && Math.Abs(e.X - dragX) < 3) ClearSelection();
            drag = Drag.None;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left) ZoomFit();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Logs.Count == 0) return;
            double factor = e.Delta > 0 ? 0.8 : 1.25;
            Zoom(factor, T(e.X));
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Logs.Count == 0) return;
            double center = double.IsNaN(cursor) ? (viewStart + viewEnd) / 2 : cursor;
            switch (e.KeyCode)
            {
                case Keys.Left: StepSample(e.Shift ? -10 : -1); break;
                case Keys.Right: StepSample(e.Shift ? 10 : 1); break;
                case Keys.Add: case Keys.Oemplus: case Keys.Up: Zoom(0.8, center); break;
                case Keys.Subtract: case Keys.OemMinus: case Keys.Down: Zoom(1.25, center); break;
                case Keys.Home: { double t0, t1; GetDataRange(out t0, out t1); SetCursor(t0); } break;
                case Keys.End: { double t0, t1; GetDataRange(out t0, out t1); SetCursor(t1); } break;
                case Keys.Escape: ClearSelection(); break;
                case Keys.Z: ZoomToSelection(); break;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>Moves the cursor by samples of the first visible channel (of the active log).</summary>
        void StepSample(int n)
        {
            LogChannel c = null;
            foreach (LogChannel v in VisibleChannels())
                if (ActiveLog == null || v.Log == ActiveLog) { c = v; break; }
            if (c == null) return;
            double t = double.IsNaN(cursor) ? viewStart : cursor;
            double lt = t - c.Log.Offset;
            int i = c.IndexAtOrBefore(lt);
            // cursor between samples: stepping back lands on the sample at or before it
            if (n < 0 && c.Time[i] < lt - 1e-9) n++;
            i = Math.Max(0, Math.Min(c.Time.Length - 1, i + n));
            SetCursor(c.Time[i] + c.Log.Offset);
        }
    }
}
