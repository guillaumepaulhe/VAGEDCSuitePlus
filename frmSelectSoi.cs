using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>Picks the SOI map the EOI map is computed with (90 degC by default).</summary>
    public class frmSelectSoi : Form
    {
        readonly ComboBox cbSoi = new ComboBox();
        readonly List<SymbolHelper> maps;

        public frmSelectSoi(List<SymbolHelper> maps, SymbolHelper selected)
        {
            this.maps = maps;
            Text = "End of injection";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(440, 112);
            Font = new Font("Tahoma", 8.25f);

            Label lbl = new Label();
            lbl.Text = "End of injection (degrees ATDC) from the duration maps and this SOI map:";
            lbl.Location = new Point(12, 12);
            lbl.AutoSize = true;
            cbSoi.Location = new Point(12, 36);
            cbSoi.Width = 416;
            cbSoi.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (SymbolHelper sh in maps) cbSoi.Items.Add(sh.Varname);
            int index = maps.IndexOf(selected);
            cbSoi.SelectedIndex = index >= 0 ? index : 0;

            Button ok = new Button();
            ok.Text = "Show";
            ok.Location = new Point(268, 76);
            ok.Width = 76;
            ok.DialogResult = DialogResult.OK;
            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.Location = new Point(352, 76);
            cancel.Width = 76;
            cancel.DialogResult = DialogResult.Cancel;
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { lbl, cbSoi, ok, cancel });
        }

        public SymbolHelper SelectedSoi { get { return maps[cbSoi.SelectedIndex]; } }
    }
}
