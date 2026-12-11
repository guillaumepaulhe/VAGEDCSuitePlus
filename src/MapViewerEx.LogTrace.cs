using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using DevExpress.XtraGrid.Views.Grid.ViewInfo;

namespace VAGSuite
{
    /// <summary>Log trace on the table (as MaxxECU): the samples of the logs open in the log
    /// viewer, placed by their axis channels (Engine speed x IQ on an SOI map, ...), and the log
    /// cursor as a ring that follows the cursor of the log viewer, with the trail of the last
    /// seconds and the table value interpolated there.</summary>
    public partial class MapViewerEx
    {
        ToolStripDropDownButton m_logTraceButton;
        ToolStripMenuItem m_logTraceShow;
        const double TrailSeconds = 2.0;

        static readonly Color[] TraceColors = new Color[] {
            Color.FromArgb(0, 50, 200), Color.FromArgb(200, 0, 160), Color.FromArgb(0, 140, 140), Color.FromArgb(120, 60, 0) };
        // dark skin: light colors that stand out on the dark heat cells
        static readonly Color[] TraceColorsDark = new Color[] {
            Color.FromArgb(90, 200, 255), Color.FromArgb(255, 110, 230), Color.FromArgb(120, 255, 160), Color.FromArgb(255, 200, 90) };

        /// <summary>Called from the constructor.</summary>
        void SetupLogTrace()
        {
            m_logTraceButton = new ToolStripDropDownButton("Log trace");
            m_logTraceButton.ToolTipText = "Trace the logs open in the Log viewer on this table";
            m_logTraceButton.DropDownOpening += delegate { FillLogTraceMenu(); };
            m_logTraceButton.Visible = LogTrace.Logs.Count > 0;
            m_logTraceShow = new ToolStripMenuItem("Show log trace (all maps)");
            m_logTraceShow.Checked = LogTrace.Enabled;
            m_logTraceShow.Click += delegate { LogTrace.Enabled = !LogTrace.Enabled; };
            m_logTraceButton.DropDownItems.Add(m_logTraceShow);
            toolStrip1.Items.Add(m_logTraceButton);

            gridControl1.Paint += gridControl1_PaintLogTrace;
            LogTrace.Changed += LogTrace_Changed;
            HandleDestroyed += delegate { LogTrace.Changed -= LogTrace_Changed; };
        }

        void LogTrace_Changed(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            m_logTraceButton.Visible = LogTrace.Logs.Count > 0;
            m_logTraceShow.Checked = LogTrace.Enabled;
            gridControl1.Invalidate();
        }

        void FillLogTraceMenu()
        {
            while (m_logTraceButton.DropDownItems.Count > 1) m_logTraceButton.DropDownItems.RemoveAt(1);
            m_logTraceButton.DropDownItems.Add(new ToolStripSeparator());
            AddAxisMenu("Columns", m_x_axis_name, m_xaxisUnits);
            AddAxisMenu("Rows", m_y_axis_name, m_yaxisUnits);
        }

        void AddAxisMenu(string what, string axisName, string axisUnits)
        {
            string key = axisName ?? "";
            ToolStripMenuItem menu = new ToolStripMenuItem(what + ": " + (key.Length > 0 ? key : "(no name)"));
            LogChannel auto = LogTrace.Logs.Count > 0 ? LogTrace.AutoChannel(LogTrace.Logs[0], axisName, axisUnits) : null;
            string chosen;
            bool manual = LogTrace.AxisChannel.TryGetValue(key, out chosen);

            ToolStripMenuItem autoItem = new ToolStripMenuItem("Automatic" + (auto != null ? " (" + auto.Name + ")" : " (none found)"));
            autoItem.Checked = !manual;
            autoItem.Click += delegate { LogTrace.AxisChannel.Remove(key); gridControl1.Invalidate(); };
            menu.DropDownItems.Add(autoItem);
            ToolStripMenuItem none = new ToolStripMenuItem(LogTrace.NoChannel);
            none.Checked = manual && chosen == LogTrace.NoChannel;
            none.Click += delegate { LogTrace.AxisChannel[key] = LogTrace.NoChannel; gridControl1.Invalidate(); };
            menu.DropDownItems.Add(none);
            menu.DropDownItems.Add(new ToolStripSeparator());

            List<string> names = new List<string>();
            foreach (LogFile log in LogTrace.Logs)
                foreach (LogChannel c in log.Channels)
                    if (!names.Contains(c.Name)) names.Add(c.Name);
            foreach (string n in names)
            {
                string name = n;
                ToolStripMenuItem it = new ToolStripMenuItem(name);
                it.Checked = manual && chosen == name;
                it.Click += delegate { LogTrace.AxisChannel[key] = name; gridControl1.Invalidate(); };
                menu.DropDownItems.Add(it);
            }
            m_logTraceButton.DropDownItems.Add(menu);
        }

        // ---------- geometry ----------

        /// <summary>Axis value as the headers show it (the factor and offset apply only when the
        /// factor isn't 1, as in ConvertXAxisValue).</summary>
        static double AxisReal(int raw, double factor, double offset)
        {
            return factor == 1 ? raw : raw * factor + offset;
        }

        /// <summary>Fractional index of v on the axis (clamped to its ends).</summary>
        static double AxisIndex(double[] axis, double v)
        {
            int n = axis.Length;
            if (n <= 1) return 0;
            bool up = axis[n - 1] >= axis[0];
            if (up ? v <= axis[0] : v >= axis[0]) return 0;
            if (up ? v >= axis[n - 1] : v <= axis[n - 1]) return n - 1;
            for (int i = 0; i < n - 1; i++)
            {
                double a = axis[i], b = axis[i + 1];
                bool inside = up ? (v >= a && v <= b) : (v <= a && v >= b);
                if (inside) return b == a ? i : i + (v - a) / (b - a);
            }
            return n - 1;
        }

        /// <summary>Screen position of a fractional index between the cell centers.</summary>
        static float Lerp(float[] centers, double fi)
        {
            int i = (int)Math.Floor(fi);
            if (i >= centers.Length - 1) return centers[centers.Length - 1];
            if (i < 0) return centers[0];
            return (float)(centers[i] + (centers[i + 1] - centers[i]) * (fi - i));
        }

        class TraceGrid
        {
            public double[] X, Y;        // axis values
            public float[] Cx, Cy;       // cell centers by axis index
            public Rectangle[,] Cells;   // [x index, y index]
            public Rectangle Visible;    // the cells on screen
        }

        /// <summary>Places the rows (or columns) not on screen next to the ones that are, one
        /// row height (column width) apart, following the order on screen. False if none is seen.</summary>
        static bool FillMissing(Rectangle[] r, bool[] seen, bool horizontal)
        {
            int first = Array.IndexOf(seen, true);
            if (first < 0) return false;
            // direction on screen: +1 if index+1 is further right/down
            int dir = 1;
            for (int k = first + 1; k < r.Length; k++)
                if (seen[k]) { dir = (horizontal ? r[k].Left > r[first].Left : r[k].Top > r[first].Top) ? 1 : -1; break; }
            for (int k = first + 1; k < r.Length; k++)
                if (!seen[k]) r[k] = Step(r[k - 1], dir, horizontal);
            for (int k = first - 1; k >= 0; k--)
                if (!seen[k]) r[k] = Step(r[k + 1], -dir, horizontal);
            return true;
        }

        static Rectangle Step(Rectangle r, int dir, bool horizontal)
        {
            if (horizontal) r.Offset(dir * r.Width, 0);
            else r.Offset(0, dir * r.Height);
            return r;
        }

        TraceGrid BuildTraceGrid()
        {
            if (x_axisvalues == null || y_axisvalues == null || gridView1.Columns.Count == 0 || gridView1.RowCount == 0) return null;
            GridViewInfo vi = gridView1.GetViewInfo() as GridViewInfo;
            if (vi == null) return null;
            int nx = Math.Min(x_axisvalues.Length, gridView1.Columns.Count);
            int ny = Math.Min(y_axisvalues.Length, gridView1.RowCount);
            if (nx < 1 || ny < 1) return null;
            TraceGrid g = new TraceGrid();
            g.X = new double[nx];
            g.Y = new double[ny];
            for (int i = 0; i < nx; i++) g.X[i] = AxisReal((int)x_axisvalues.GetValue(i), m_Xaxiscorrectionfactor, m_Xaxiscorrectionoffset);
            for (int j = 0; j < ny; j++) g.Y[j] = AxisReal((int)y_axisvalues.GetValue(j), m_Yaxiscorrectionfactor, m_Yaxiscorrectionoffset);
            g.Cx = new float[nx];
            g.Cy = new float[ny];
            g.Cells = new Rectangle[nx, ny];
            // Rows scrolled out of view have no cell info: their place is extrapolated from the
            // visible ones (rows have one height), and drawing is clipped to the visible cells.
            Rectangle[] colRect = new Rectangle[nx];
            Rectangle[] rowRect = new Rectangle[ny];
            bool[] rowSeen = new bool[ny];
            bool[] colSeen = new bool[nx];
            Rectangle visible = Rectangle.Empty;
            for (int j = 0; j < ny; j++)
            {
                int row = m_isUpsideDown ? ny - 1 - j : j;
                for (int i = 0; i < nx; i++)
                {
                    GridCellInfo ci = vi.GetGridCellInfo(row, gridView1.Columns[i]);
                    if (ci == null) continue;
                    Rectangle b = ci.Bounds;
                    if (!rowSeen[j]) { rowRect[j] = b; rowSeen[j] = true; }
                    if (!colSeen[i]) { colRect[i] = b; colSeen[i] = true; }
                    visible = visible.IsEmpty ? b : Rectangle.Union(visible, b);
                }
            }
            if (visible.IsEmpty || !FillMissing(rowRect, rowSeen, false) || !FillMissing(colRect, colSeen, true)) return null;
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < ny; j++)
                    g.Cells[i, j] = new Rectangle(colRect[i].Left, rowRect[j].Top, colRect[i].Width, rowRect[j].Height);
            for (int i = 0; i < nx; i++) g.Cx[i] = colRect[i].Left + colRect[i].Width / 2f;
            for (int j = 0; j < ny; j++) g.Cy[j] = rowRect[j].Top + rowRect[j].Height / 2f;
            g.Visible = visible;
            return g;
        }

        /// <summary>Table value (real units) at axis indexes, interpolated between the 4 cells.</summary>
        double TableValueAt(TraceGrid g, double fx, double fy)
        {
            int nx = g.X.Length, ny = g.Y.Length;
            int i0 = Math.Min((int)Math.Floor(fx), nx - 1), j0 = Math.Min((int)Math.Floor(fy), ny - 1);
            int i1 = Math.Min(i0 + 1, nx - 1), j1 = Math.Min(j0 + 1, ny - 1);
            double ax = fx - i0, ay = fy - j0;
            double v00 = CellReal(i0, j0, ny), v10 = CellReal(i1, j0, ny), v01 = CellReal(i0, j1, ny), v11 = CellReal(i1, j1, ny);
            return (v00 * (1 - ax) + v10 * ax) * (1 - ay) + (v01 * (1 - ax) + v11 * ax) * ay;
        }

        double CellReal(int i, int j, int ny)
        {
            int row = m_isUpsideDown ? ny - 1 - j : j;
            object o = gridView1.GetRowCellValue(row, gridView1.Columns[i]);
            if (o == null || o == DBNull.Value) return double.NaN;
            string s = o.ToString().Trim();
            double raw;
            if (m_viewtype == ViewType.Hexadecimal)
            {
                int h;
                if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h)) return double.NaN;
                raw = h;
            }
            else if (!double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out raw)) return double.NaN;
            return raw * correction_factor + correction_offset;
        }

        // ---------- painting ----------

        void gridControl1_PaintLogTrace(object sender, PaintEventArgs e)
        {
            if (!LogTrace.Enabled || LogTrace.Logs.Count == 0) return;
            try { PaintLogTrace(e.Graphics); }
            catch (Exception ex) { Console.WriteLine("Log trace: " + ex.Message); }
        }

        void PaintLogTrace(Graphics gr)
        {
            TraceGrid g = BuildTraceGrid();
            if (g == null) return;
            gr.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle all = g.Visible;
            Region oldClip = gr.Clip;
            gr.SetClip(all);
            bool dark = DarkTheme.Active;
            Color[] colors = dark ? TraceColorsDark : TraceColors;
            Color ink = dark ? DarkTheme.Text : Color.Black;
            Color paper = dark ? DarkTheme.Deep : Color.White;
            int logIndex = 0;
            foreach (LogFile log in LogTrace.Logs)
            {
                Color color = colors[logIndex++ % colors.Length];
                // an axis with one value needs no channel
                LogChannel cx = g.X.Length > 1 ? LogTrace.ChannelFor(log, m_x_axis_name, m_xaxisUnits) : null;
                LogChannel cy = g.Y.Length > 1 ? LogTrace.ChannelFor(log, m_y_axis_name, m_yaxisUnits) : null;
                if ((g.X.Length > 1 && cx == null) || (g.Y.Length > 1 && cy == null)) continue;
                LogChannel clock = cx ?? cy;
                if (clock == null) continue;

                // samples of the range, at the clock channel's times
                List<PointF> pts = new List<PointF>();
                List<double> times = new List<double>();
                double t0 = LogTrace.RangeStart - log.Offset, t1 = LogTrace.RangeEnd - log.Offset;
                for (int i = 0; i < clock.Time.Length; i++)
                {
                    double t = clock.Time[i];
                    if (t < t0 || t > t1) continue;
                    PointF p;
                    if (Place(g, cx, cy, t, out p)) { pts.Add(p); times.Add(t); }
                }
                using (Pen path = new Pen(Color.FromArgb(70, color), 1f))
                    if (pts.Count > 1) gr.DrawLines(path, pts.ToArray());
                using (Brush dot = new SolidBrush(Color.FromArgb(150, color)))
                    foreach (PointF p in pts) gr.FillEllipse(dot, p.X - 2.5f, p.Y - 2.5f, 5, 5);

                // cursor, its trail and the value there
                if (double.IsNaN(LogTrace.Cursor)) continue;
                double tc = LogTrace.Cursor - log.Offset;
                PointF pc;
                if (!Place(g, cx, cy, tc, out pc)) continue;
                List<PointF> trail = new List<PointF>();
                for (int i = clock.IndexAtOrBefore(tc - TrailSeconds); i >= 0 && i < clock.Time.Length && clock.Time[i] < tc; i++)
                {
                    PointF p;
                    if (clock.Time[i] >= tc - TrailSeconds && Place(g, cx, cy, clock.Time[i], out p)) trail.Add(p);
                }
                trail.Add(pc);
                using (Pen tp = new Pen(color, 2.5f))
                    if (trail.Count > 1) gr.DrawLines(tp, trail.ToArray());

                double fx = cx != null ? AxisIndex(g.X, cx.ValueAt(tc)) : 0;
                double fy = cy != null ? AxisIndex(g.Y, cy.ValueAt(tc)) : 0;
                // the cell nearest to the point
                Rectangle near = g.Cells[(int)Math.Round(fx), (int)Math.Round(fy)];
                using (Pen np = new Pen(ink, 2f)) gr.DrawRectangle(np, near.X + 1, near.Y + 1, near.Width - 2, near.Height - 2);
                using (Pen ring = new Pen(paper, 3f)) gr.DrawEllipse(ring, pc.X - 6, pc.Y - 6, 12, 12);
                using (Pen ring = new Pen(color, 2f)) gr.DrawEllipse(ring, pc.X - 6, pc.Y - 6, 12, 12);

                string label = (cx != null ? LogGraph.FormatValue(cx.ValueAt(tc)) + " " + cx.Unit : "") +
                    (cx != null && cy != null ? " · " : "") +
                    (cy != null ? LogGraph.FormatValue(cy.ValueAt(tc)) + " " + cy.Unit : "") +
                    "  → " + LogGraph.FormatValue(TableValueAt(g, fx, fy));
                SizeF sz = gr.MeasureString(label, Font);
                float lx = pc.X + 10, ly = pc.Y - sz.Height - 8;
                if (lx + sz.Width > all.Right) lx = pc.X - sz.Width - 10;
                if (ly < all.Top) ly = pc.Y + 8;
                using (Brush bg = new SolidBrush(Color.FromArgb(225, paper))) gr.FillRectangle(bg, lx - 2, ly - 1, sz.Width + 4, sz.Height + 2);
                using (Pen bp = new Pen(color)) gr.DrawRectangle(bp, lx - 2, ly - 1, sz.Width + 4, sz.Height + 2);
                using (Brush tb = new SolidBrush(ink)) gr.DrawString(label, Font, tb, lx, ly);
            }
            gr.Clip = oldClip;
            gr.SmoothingMode = SmoothingMode.None;
        }

        bool Place(TraceGrid g, LogChannel cx, LogChannel cy, double t, out PointF p)
        {
            p = PointF.Empty;
            double fx = 0, fy = 0;
            if (cx != null)
            {
                double v = cx.ValueAt(t);
                if (double.IsNaN(v)) return false;
                fx = AxisIndex(g.X, v);
            }
            if (cy != null)
            {
                double v = cy.ValueAt(t);
                if (double.IsNaN(v)) return false;
                fy = AxisIndex(g.Y, v);
            }
            p = new PointF(Lerp(g.Cx, fx), Lerp(g.Cy, fy));
            return true;
        }
    }
}
