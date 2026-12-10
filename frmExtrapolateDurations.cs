using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>Asks for the target IQ and the codeblocks for the duration map extrapolation,
    /// and previews the new IQ axis of each map.</summary>
    public class frmExtrapolateDurations : Form
    {
        readonly byte[] file;
        readonly SymbolCollection symbols;
        readonly List<int> blocks;
        readonly NumericUpDown numIQ = new NumericUpDown();
        readonly ComboBox cbBlocks = new ComboBox();
        readonly TextBox txtPreview = new TextBox();
        readonly Button btnOK = new Button();
        readonly CheckBox chkSoi = new CheckBox();
        List<DurationExtrapolator.SoiAxisResult> soiResults = new List<DurationExtrapolator.SoiAxisResult>();

        /// <param name="selectedBlock">Codeblock selected first (the tuning one); codeblock 2
        /// (manual) when it has no duration maps, else all codeblocks.</param>
        public frmExtrapolateDurations(byte[] file, SymbolCollection symbols, int selectedBlock)
        {
            this.file = file;
            this.symbols = symbols;
            blocks = DurationExtrapolator.CodeBlocks(symbols);

            Text = "Extrapolate injector durations";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 356);
            Font = new Font("Tahoma", 8.25f);

            Label lblIQ = new Label();
            lblIQ.Text = "Extrapolate up to (mg/stroke):";
            lblIQ.Location = new Point(12, 15);
            lblIQ.AutoSize = true;
            numIQ.Location = new Point(200, 12);
            numIQ.Width = 70;
            numIQ.Minimum = 1;
            numIQ.Maximum = 300;
            numIQ.Value = 70;
            numIQ.ValueChanged += delegate { UpdatePreview(); };

            Label lblBlocks = new Label();
            lblBlocks.Text = "Codeblocks:";
            lblBlocks.Location = new Point(12, 44);
            lblBlocks.AutoSize = true;
            cbBlocks.Location = new Point(200, 41);
            cbBlocks.Width = 160;
            cbBlocks.DropDownStyle = ComboBoxStyle.DropDownList;
            cbBlocks.Items.Add("All codeblocks");
            foreach (int b in blocks) cbBlocks.Items.Add("Codeblock " + TuningCodeBlock.Describe(b, Tools.Instance.codeBlockList));
            int first = blocks.IndexOf(selectedBlock);
            if (first < 0) first = blocks.IndexOf(2);
            cbBlocks.SelectedIndex = first + 1; // 0 = all codeblocks
            cbBlocks.SelectedIndexChanged += delegate { UpdatePreview(); };

            chkSoi.Text = "Extend the SOI maps' IQ axis up to the target too (as the durations; values resampled)";
            chkSoi.Location = new Point(12, 68);
            chkSoi.AutoSize = true;
            chkSoi.Checked = true;
            chkSoi.CheckedChanged += delegate { UpdatePreview(); };

            Label lblInfo = new Label();
            lblInfo.Text = "Duration maps 00 to 04 get their IQ axis extended up to the target, with values "
                + "interpolated below the stock top IQ and extrapolated above it (as eoi.py -x). "
                + "The open file is changed; each change is in the transaction log.";
            lblInfo.Location = new Point(12, 96);
            lblInfo.Size = new Size(536, 44);

            txtPreview.Location = new Point(12, 144);
            txtPreview.Size = new Size(536, 164);
            txtPreview.Multiline = true;
            txtPreview.ReadOnly = true;
            txtPreview.ScrollBars = ScrollBars.Both;
            txtPreview.WordWrap = false;
            txtPreview.Font = new Font("Consolas", 8.25f);

            btnOK.Text = "Extrapolate";
            btnOK.Location = new Point(380, 322);
            btnOK.Width = 80;
            btnOK.DialogResult = DialogResult.OK;
            Button btnCancel = new Button();
            btnCancel.Text = "Cancel";
            btnCancel.Location = new Point(468, 322);
            btnCancel.Width = 80;
            btnCancel.DialogResult = DialogResult.Cancel;
            AcceptButton = btnOK;
            CancelButton = btnCancel;

            Controls.AddRange(new Control[] { lblIQ, numIQ, lblBlocks, cbBlocks, chkSoi, lblInfo, txtPreview, btnOK, btnCancel });
            UpdatePreview();
        }

        public int TargetIQ { get { return (int)numIQ.Value; } }

        /// <summary>The SOI IQ axes of the last Plan (empty when the box is unchecked).</summary>
        public List<DurationExtrapolator.SoiAxisResult> SoiResults { get { return soiResults; } }

        public List<int> SelectedBlocks
        {
            get
            {
                if (cbBlocks.SelectedIndex <= 0) return new List<int>(blocks);
                return new List<int>(new int[] { blocks[cbBlocks.SelectedIndex - 1] });
            }
        }

        /// <summary>What would be written; throws ArgumentException when it cannot be done.</summary>
        public List<DurationExtrapolator.Write> Plan(List<DurationExtrapolator.MapResult> results)
        {
            List<DurationExtrapolator.Write> writes = DurationExtrapolator.Plan(file, symbols, SelectedBlocks, TargetIQ, results);
            soiResults = new List<DurationExtrapolator.SoiAxisResult>();
            if (chkSoi.Checked)
                writes.AddRange(DurationExtrapolator.PlanSoiAxes(file, symbols, SelectedBlocks, TargetIQ, soiResults));
            return writes;
        }

        void UpdatePreview()
        {
            List<DurationExtrapolator.MapResult> results = new List<DurationExtrapolator.MapResult>();
            try
            {
                Plan(results);
                List<string> lines = new List<string>();
                foreach (DurationExtrapolator.MapResult r in results)
                {
                    lines.Add(r.Name);
                    lines.Add("  stock IQ: " + DurationExtrapolator.AxisText(r.StockIq));
                    lines.Add("  new IQ:   " + DurationExtrapolator.AxisText(r.NewIq));
                }
                foreach (DurationExtrapolator.SoiAxisResult r in soiResults)
                {
                    lines.Add(r.Name);
                    lines.Add("  stock IQ: " + DurationExtrapolator.AxisText(r.Stock));
                    lines.Add(r.New != null ? "  new IQ:   " + DurationExtrapolator.AxisText(r.New) + "   (" + r.Maps + " SOI maps resampled)" : "  " + r.Skipped);
                }
                txtPreview.Lines = lines.ToArray();
                btnOK.Enabled = true;
            }
            catch (ArgumentException e)
            {
                txtPreview.Text = "Cannot extrapolate: " + e.Message;
                btnOK.Enabled = false;
            }
        }
    }
}
