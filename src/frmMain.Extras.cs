using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using DevExpress.XtraBars;
using DevExpress.XtraBars.Ribbon;

namespace VAGSuite
{
    /// <summary>Extra Tuning shortcuts (SVRL, PID, BIP, switches) and the symbol list's
    /// default group expansion. Buttons are built in code so the designer file stays as is.</summary>
    public partial class frmMain
    {
        private RibbonPageGroup rbnPageBip;
        private RibbonPageGroup rbnPageSwitches;
        private readonly List<BarButtonItem> m_switchButtons = new List<BarButtonItem>();

        private BarButtonItem AddMapButton(RibbonPageGroup group, string caption, string mapName)
        {
            BarButtonItem b = new BarButtonItem();
            b.Caption = caption;
            b.Hint = mapName;
            b.Id = ribbonControl1.MaxItemId++;
            ribbonControl1.Items.Add(b);
            group.ItemLinks.Add(b);
            b.ItemClick += delegate { StartTableViewer(mapName, m_tuningCodeBlock); };
            return b;
        }

        private RibbonPageGroup AddTuningGroup(string text)
        {
            RibbonPageGroup g = new RibbonPageGroup(text);
            g.AllowTextClipping = false;
            int tools = rbnPageTuning.Groups.IndexOf(rbnPageEoi);
            if (tools < 0) rbnPageTuning.Groups.Add(g);
            else rbnPageTuning.Groups.Insert(tools, g);
            return g;
        }

        /// <summary>Called once after InitializeComponent.</summary>
        private void SetupExtraTuningButtons()
        {
            AddMapButton(rbnPageInjection, "SVRL", "SVRL");

            AddMapButton(rbnPageTurbo, "PID P amplification", "PID map - P amplification");
            AddMapButton(rbnPageTurbo, "PID I amplification", "PID map - I amplification");
            AddMapButton(rbnPageTurbo, "PID D amplification", "PID map - D amplification");
            AddMapButton(rbnPageTurbo, "PID DT1 memory factor", "PID map - DT1 memory factor");

            rbnPageBip = AddTuningGroup("BIP");
            AddMapButton(rbnPageBip, "BIP SOI correction", "BIP SOI Correction Map");
            AddMapButton(rbnPageBip, "BIP basic line", "BIP Basic characteristic line");
            AddMapButton(rbnPageBip, "BIP temperature correction", "BIP temperature correction");

            BarButtonItem logViewer = new BarButtonItem();
            logViewer.Caption = "Log viewer / live";
            logViewer.Hint = "Graphs VCDS measuring-block logs (.CSV) and, with its Live button, reads measuring blocks through the KKL cable (KW1281), graphed and recorded.";
            logViewer.Id = ribbonControl1.MaxItemId++;
            ribbonControl1.Items.Add(logViewer);
            rbnPageGroupTools.ItemLinks.Add(logViewer, true);
            logViewer.ItemClick += delegate { frmLogViewer.ShowViewer(null); };

            BarButtonItem ecuFlash = new BarButtonItem();
            ecuFlash.Caption = "ECU read / write";
            ecuFlash.Hint = "Reads or writes the EDC15 flash through a KKL cable on the OBD socket (runs kw1281).";
            ecuFlash.Id = ribbonControl1.MaxItemId++;
            ribbonControl1.Items.Add(ecuFlash);
            rbnPageGroupTools.ItemLinks.Add(ecuFlash, true);
            ecuFlash.ItemClick += delegate { ShowEcuPanel(); };

            BarButtonItem fastDiag = new BarButtonItem();
            fastDiag.Caption = "Fast diag patch";
            fastDiag.Hint = "038906019EP family (45 software versions: EP, HJ, HK, HH, AT, FE, FG, FP, GQ...) 038906019LA family (36 versions: LA, KG, KJ, LC, LJ, NA..NT, 045906019B*...), 038906019KE family (7: KE, KH, KB, KP, BH...) 038906019HQ family (7: HQ, HR, HT, AG, FS, JM) and the 1.9 TDI families EA (EA, EB, DF, BM, EK, EM, FJ), DS (DS, DT, CK, BS, EH, BN), FC (FC, EF, CG, LQ), AF, CJ (CJ, AJ, AQ, AR, BK, CC, CD, CL, AB, J, ET) and AR, and the EDC15VM+ 038906012 / 074906018 programs (fastdiag_vars_vm.txt); only the EP family is car-tested: adds the fast measuring group 96 (raw RAM block for the live logger) and shortens the KW1281 byte timing (3.4 -> 8 groups/s).";
            fastDiag.Id = ribbonControl1.MaxItemId++;
            ribbonControl1.Items.Add(fastDiag);
            rbnPageGroupTools.ItemLinks.Add(fastDiag);
            fastDiag.ItemClick += delegate { ApplyFastDiagPatch(); };

            BarButtonItem fastDiagRemove = new BarButtonItem();
            fastDiagRemove.Caption = "Remove fast diag patch";
            fastDiagRemove.Hint = "Puts the original bytes back at every fast diag patch point (group 96 code and hooks, streaming, KW1281 timing) of the open file.";
            fastDiagRemove.Id = ribbonControl1.MaxItemId++;
            ribbonControl1.Items.Add(fastDiagRemove);
            rbnPageGroupTools.ItemLinks.Add(fastDiagRemove);
            fastDiagRemove.ItemClick += delegate { RemoveFastDiagPatch(); };

            rbnPageSwitches = AddTuningGroup("Switches");
            rbnPageSwitches.Visible = false; // filled when a file is opened

            SetupToolPanels();
        }

        /// <summary>Before an ECU write: true when the file's checksums are correct, after
        /// correcting them if the user agrees; false for an unknown checksum type.</summary>
        private bool ChecksumsReadyToWrite(string filename)
        {
            ChecksumResultDetails r = Tools.Instance.UpdateChecksum(filename, true);
            if (r.CalculationOk) return true;
            if (r.TypeResult == ChecksumType.Unknown) return false;
            string msg = r.NumberChecksumsFail + " of " + r.NumberChecksumsTotal + " checksums are wrong in "
                + System.IO.Path.GetFileName(filename) + ". Correct them in the file before writing?";
            if (System.Windows.Forms.MessageBox.Show(this, msg, "ECU write", System.Windows.Forms.MessageBoxButtons.YesNo,
                System.Windows.Forms.MessageBoxIcon.Question) != System.Windows.Forms.DialogResult.Yes) return false;
            Tools.Instance.UpdateChecksum(filename, false);
            r = Tools.Instance.UpdateChecksum(filename, true);
            return r.CalculationOk;
        }

        /// <summary>Tools > Fast diag patch: see FastDiagPatch. Writes through the transaction log.</summary>
        private void ApplyFastDiagPatch()
        {
            const string title = "Fast diag patch";
            string filename = Tools.Instance.m_currentfile;
            if (string.IsNullOrEmpty(filename) || !System.IO.File.Exists(filename))
            {
                System.Windows.Forms.MessageBox.Show(this, "Open a file first.", title);
                return;
            }
            byte[] before = System.IO.File.ReadAllBytes(filename);
            // Compatibility check up front, so the popup tells the user whether the open firmware is supported.
            try { Edc15pFamily.Of(before); }
            catch (ArgumentException ex)
            {
                System.Windows.Forms.MessageBox.Show(this,
                    "The open firmware is NOT compatible with the fast diag patch.\n\n" + ex.Message
                    + "\n\nOpen a supported EDC15 file (see the hint on the Fast diag patch button).",
                    title, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                return;
            }
            System.Windows.Forms.DialogResult mode = System.Windows.Forms.MessageBox.Show(this,
                "Firmware: " + Edc15pFamily.Label(before) + " — compatible.\n\n"
                + "Also add the fast group 96 (RAM values of " + Edc15pFamily.Of(before).VarsFile + ", which the live logger also needs)?\n\n"
                + "Yes: fast group + faster K-line timing.\n"
                + "No: faster K-line timing only (6 calibration bytes, no code added): about 8 groups/s with any group.",
                title, System.Windows.Forms.MessageBoxButtons.YesNoCancel, System.Windows.Forms.MessageBoxIcon.Question);
            if (mode == System.Windows.Forms.DialogResult.Cancel) return;
            KLine.FastGroup vars = null;
            bool continuous = false;
            if (mode == System.Windows.Forms.DialogResult.Yes)
            {
                Edc15pFamily.Platform platform = Edc15pFamily.Of(before);
                vars = frmLogViewer.LoadFastGroup(this, platform.VarsFile, delegate(KLine.FastGroup g) { return FastDiagPatch.Fits(g, platform); });
                if (vars == null) return;
                System.Windows.Forms.DialogResult cont = System.Windows.Forms.MessageBox.Show(this,
                    "Continuous fast groups (option 3)?\n\n"
                    + "Yes: after each fast-group answer the ECU sends the next one by itself (31 answers out of 32), "
                    + "no request in between. Needs this suite's live logger. Emulated, not bench-tested yet.\n"
                    + "No: one answer per request (option 2, bench-tested: 12.5 Hz per value with 13 values).",
                    title, System.Windows.Forms.MessageBoxButtons.YesNoCancel, System.Windows.Forms.MessageBoxIcon.Question);
                if (cont == System.Windows.Forms.DialogResult.Cancel) return;
                continuous = cont == System.Windows.Forms.DialogResult.Yes;
            }
            List<FastDiagPatch.Change> plan;
            try { plan = FastDiagPatch.Plan(before, vars, continuous); }
            catch (ArgumentException ex)
            {
                System.Windows.Forms.MessageBox.Show(this, "Cannot patch " + System.IO.Path.GetFileName(filename) + ":\n" + ex.Message, title,
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                return;
            }
            var ask = new System.Text.StringBuilder();
            ask.AppendLine("Patch " + System.IO.Path.GetFileName(filename) + " (" + Edc15pFamily.Label(before) + "):");
            ask.AppendLine();
            foreach (FastDiagPatch.Change c in plan)
                ask.AppendLine("  0x" + c.Offset.ToString("X5") + "  " + c.After.Length + " B  " + c.Name);
            ask.AppendLine();
            if (vars != null)
                ask.AppendLine("Groups " + FastDiagPatch.GroupList(vars) + " stream the " + vars.Vars.Count + " variables of " + System.IO.Path.GetFileName(vars.Path) + " (keep this file: the live logger decodes with it).");
            ask.AppendLine("Keep the original bin to flash back. First test engine off, ignition on.");
            ask.AppendLine();
            ask.Append("The open file is changed; each change is in the transaction log.");
            if (System.Windows.Forms.MessageBox.Show(this, ask.ToString(), title, System.Windows.Forms.MessageBoxButtons.OKCancel,
                System.Windows.Forms.MessageBoxIcon.Question) != System.Windows.Forms.DialogResult.OK) return;

            foreach (FastDiagPatch.Change c in plan)
            {
                byte[] data = FastDiagPatch.SuiteBytes(c.After);
                Tools.Instance.savedatatobinary(c.Offset, data.Length, data, filename, true, c.Name + " (fast diag patch)", Tools.Instance.m_currentFileType);
            }
            byte[] expected = (byte[])before.Clone();
            FastDiagPatch.ApplyTo(expected, plan);
            byte[] after = System.IO.File.ReadAllBytes(filename);
            bool same = after.Length == expected.Length;
            for (int i = 0; same && i < after.Length; i++) same = after[i] == expected[i];
            VerifyChecksum(filename, false, false);

            string done = (same ? "Fast diag patch written (" + plan.Count + " changes)." : "WARNING: the file does not read back as planned, do not flash it.")
                + "\n\n" + (m_appSettings.AutoChecksum ? "Checksum updated." : "Auto checksum is off: correct the checksum before flashing (ECU write offers it).")
                + (vars != null ? "\n\nLive logger: put " + FastDiagPatch.GroupList(vars) + " in Groups." : "");
            System.Windows.Forms.MessageBox.Show(this, done, title, System.Windows.Forms.MessageBoxButtons.OK,
                same ? System.Windows.Forms.MessageBoxIcon.Information : System.Windows.Forms.MessageBoxIcon.Warning);
        }

        /// <summary>Tools > Remove fast diag patch: see FastDiagPatch.RemovalPlan. Writes through the transaction log.</summary>
        private void RemoveFastDiagPatch()
        {
            const string title = "Remove fast diag patch";
            string filename = Tools.Instance.m_currentfile;
            if (string.IsNullOrEmpty(filename) || !System.IO.File.Exists(filename))
            {
                System.Windows.Forms.MessageBox.Show(this, "Open a file first.", title);
                return;
            }
            byte[] before = System.IO.File.ReadAllBytes(filename);
            List<FastDiagPatch.Change> plan;
            try { plan = FastDiagPatch.RemovalPlan(before); }
            catch (ArgumentException ex)
            {
                System.Windows.Forms.MessageBox.Show(this, "Cannot remove the patch from " + System.IO.Path.GetFileName(filename) + ":\n" + ex.Message, title,
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                return;
            }
            var ask = new System.Text.StringBuilder();
            ask.AppendLine("Put the original bytes back in " + System.IO.Path.GetFileName(filename) + ":");
            ask.AppendLine();
            foreach (FastDiagPatch.Change c in plan)
                ask.AppendLine("  0x" + c.Offset.ToString("X5") + "  " + c.After.Length + " B  " + c.Name);
            ask.AppendLine();
            ask.Append("The open file is changed; each change is in the transaction log.");
            if (System.Windows.Forms.MessageBox.Show(this, ask.ToString(), title, System.Windows.Forms.MessageBoxButtons.OKCancel,
                System.Windows.Forms.MessageBoxIcon.Question) != System.Windows.Forms.DialogResult.OK) return;

            foreach (FastDiagPatch.Change c in plan)
            {
                byte[] data = FastDiagPatch.SuiteBytes(c.After);
                Tools.Instance.savedatatobinary(c.Offset, data.Length, data, filename, true, c.Name + " (fast diag patch removed)", Tools.Instance.m_currentFileType);
            }
            byte[] expected = (byte[])before.Clone();
            FastDiagPatch.ApplyTo(expected, plan);
            byte[] after = System.IO.File.ReadAllBytes(filename);
            bool same = after.Length == expected.Length;
            for (int i = 0; same && i < after.Length; i++) same = after[i] == expected[i];
            VerifyChecksum(filename, false, false);

            string done = (same ? "Fast diag patch removed (" + plan.Count + " changes)." : "WARNING: the file does not read back as planned, do not flash it.")
                + "\n\n" + (m_appSettings.AutoChecksum ? "Checksum updated." : "Auto checksum is off: correct the checksum before flashing (ECU write offers it).");
            System.Windows.Forms.MessageBox.Show(this, done, title, System.Windows.Forms.MessageBoxButtons.OK,
                same ? System.Windows.Forms.MessageBoxIcon.Information : System.Windows.Forms.MessageBoxIcon.Warning);
        }

        static readonly Regex CodeBlockSuffix = new Regex(@"\s*\[?\s*codeblock [^\]]*\]?\s*$");

        /// <summary>The map name alone: "MAP/MAF switch (cowBEG_BOO/cowBEG_P_L) [codeblock 2, manual]"
        /// gives "MAP/MAF switch" (everything from the first parenthesis is dropped).</summary>
        private static string SwitchCaption(string varname)
        {
            string name = CodeBlockSuffix.Replace(varname, "");
            int paren = name.IndexOf('(');
            if (paren > 0) name = name.Substring(0, paren);
            return name.Trim();
        }

        /// <summary>One button per map of the Switches subcategory in the tuning codeblock.</summary>
        private void UpdateSwitchButtons()
        {
            if (rbnPageSwitches == null) return;
            foreach (BarButtonItem b in m_switchButtons)
            {
                rbnPageSwitches.ItemLinks.Remove(b);
                ribbonControl1.Items.Remove(b);
                b.Dispose();
            }
            m_switchButtons.Clear();
            List<SymbolHelper> switches = new List<SymbolHelper>();
            if (Tools.Instance.m_symbols != null)
                foreach (SymbolHelper sh in Tools.Instance.m_symbols)
                    if (sh.Subcategory == "Switches" && sh.CodeBlock == m_tuningCodeBlock) switches.Add(sh);
            switches.Sort(delegate(SymbolHelper a, SymbolHelper b) { return string.Compare(a.Varname, b.Varname, StringComparison.OrdinalIgnoreCase); });
            foreach (SymbolHelper sh in switches)
                m_switchButtons.Add(AddMapButton(rbnPageSwitches, SwitchCaption(sh.Varname), sh.Varname));
            rbnPageSwitches.Visible = m_switchButtons.Count > 0;
        }

        /// <summary>The map of the codeblock whose name, without its " [codeblock ...]" suffix, is exactly
        /// <paramref name="name"/>; null when none (the caller then takes the first name starting with it).</summary>
        private static SymbolHelper ExactMap(SymbolCollection symbols, string name, int codeblock)
        {
            foreach (SymbolHelper sh in symbols)
            {
                if (sh.CodeBlock != codeblock) continue;
                string v = sh.Varname;
                int i = v.IndexOf(" [");
                if (i > 0) v = v.Substring(0, i);
                if (string.Equals(v.Trim(), name, StringComparison.OrdinalIgnoreCase)) return sh;
            }
            return null;
        }

        /// <summary>Expands the symbol list's groups except the "Unknown maps" ones.</summary>
        private void ExpandSymbolGroups()
        {
            gridViewSymbols.ExpandAllGroups();
            for (int h = -1; gridViewSymbols.IsValidRowHandle(h); h--)
            {
                if (!gridViewSymbols.IsGroupRow(h)) continue;
                object v = gridViewSymbols.GetGroupRowValue(h);
                if (v != null && v.ToString() == "Unknown maps") gridViewSymbols.CollapseGroupRow(h);
            }
        }
    }
}
