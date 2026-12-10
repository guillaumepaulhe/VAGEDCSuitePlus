using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VAGSuite
{
    /// <summary>
    /// The codeblock the Tuning buttons open maps from. The active codeblock is chosen by the
    /// coding (VCDS Engine > Coding), which the ECU keeps in its EEPROM, not in the flash file,
    /// so it is picked by the user and remembered per file (and as the default for new files).
    /// </summary>
    public static class TuningCodeBlock
    {
        const string KeyPath = @"Software\VAGEDCSuitePlus\TuningCodeBlocks";
        const string LastValue = "_last";

        static string FileKey(string filename)
        {
            try { return Path.GetFullPath(filename).ToLowerInvariant(); }
            catch (Exception) { return filename.ToLowerInvariant(); }
        }

        static int Read(string name)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k == null) return -1;
                    object v = k.GetValue(name);
                    return v is int ? (int)v : -1;
                }
            }
            catch (Exception) { return -1; }
        }

        /// <summary>The codeblock to use for this file: the one chosen for it, else the last one
        /// chosen for any file, else codeblock 2, else the first one; always one that exists.</summary>
        public static int ForFile(string filename, List<CodeBlock> blocks)
        {
            List<int> ids = Ids(blocks);
            if (ids.Count == 0) return 2;
            foreach (int cb in new int[] { Read(FileKey(filename)), Read(LastValue), 2 })
                if (ids.Contains(cb)) return cb;
            return ids[0];
        }

        public static void Remember(string filename, int codeBlock)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    k.SetValue(FileKey(filename), codeBlock, RegistryValueKind.DWord);
                    k.SetValue(LastValue, codeBlock, RegistryValueKind.DWord);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("Failed to save the tuning codeblock: " + e.Message);
            }
        }

        public static List<int> Ids(List<CodeBlock> blocks)
        {
            List<int> ids = new List<int>();
            if (blocks != null)
                foreach (CodeBlock b in blocks)
                    if (!ids.Contains(b.CodeID)) ids.Add(b.CodeID);
            ids.Sort();
            return ids;
        }

        public static string Describe(int codeBlock, List<CodeBlock> blocks)
        {
            if (blocks != null)
                foreach (CodeBlock b in blocks)
                    if (b.CodeID == codeBlock)
                    {
                        // Same labels as the map names (EDC15PFileParser.DetermineNumberByFlashBank).
                        if (b.BlockGearboxType == GearboxType.Automatic) return codeBlock + " (automatic)";
                        if (codeBlock == 2) return codeBlock + " (manual)";
                        if (codeBlock == 3) return codeBlock + " (4x4)";
                        return codeBlock.ToString();
                    }
            return codeBlock.ToString();
        }

        /// <summary>Asks which codeblock to use; returns -1 when cancelled.</summary>
        public static int Ask(IWin32Window owner, List<CodeBlock> blocks, int current)
        {
            List<int> ids = Ids(blocks);
            using (Form f = new Form())
            {
                f.Text = "Tuning codeblock";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.ClientSize = new Size(360, 130);
                f.Font = new Font("Tahoma", 8.25f);
                Label lbl = new Label();
                lbl.Text = "Codeblock the Tuning buttons open maps from (the one the\nECU is coded to: VCDS Engine > Coding):";
                lbl.Location = new Point(12, 12);
                lbl.Size = new Size(336, 32);
                ComboBox cb = new ComboBox();
                cb.DropDownStyle = ComboBoxStyle.DropDownList;
                cb.Location = new Point(12, 52);
                cb.Width = 336;
                foreach (int id in ids) cb.Items.Add("Codeblock " + Describe(id, blocks));
                cb.SelectedIndex = Math.Max(0, ids.IndexOf(current));
                Button ok = new Button();
                ok.Text = "OK";
                ok.Location = new Point(188, 94);
                ok.DialogResult = DialogResult.OK;
                Button cancel = new Button();
                cancel.Text = "Cancel";
                cancel.Location = new Point(273, 94);
                cancel.DialogResult = DialogResult.Cancel;
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                f.Controls.AddRange(new Control[] { lbl, cb, ok, cancel });
                if (ids.Count == 0 || f.ShowDialog(owner) != DialogResult.OK) return -1;
                return ids[cb.SelectedIndex];
            }
        }
    }
}
