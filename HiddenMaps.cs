using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VAGSuite
{
    /// <summary>
    /// Maps hidden from the symbol list, for every file. A map is identified by its name without
    /// the trailing "[codeblock ...]" part, so hiding it hides it in all codeblocks and all bins.
    /// Hidden maps stay loaded: the tools and the Tuning buttons still use them.
    /// </summary>
    public static class HiddenMaps
    {
        const string KeyPath = @"Software\VAGEDCSuitePlus";
        const string ValueName = "HiddenMaps";
        static readonly Regex Suffix = new Regex(@"\s*\[[^\]]*\]\s*$");
        static List<string> names;

        /// <summary>"Injector duration 03 [codeblock 2, manual]" -> "Injector duration 03".</summary>
        public static string BaseName(string varname)
        {
            if (varname == null) return string.Empty;
            return Suffix.Replace(varname, "").Trim();
        }

        public static List<string> Names
        {
            get
            {
                if (names == null) names = Load();
                return new List<string>(names);
            }
        }

        public static bool IsHidden(SymbolHelper sh)
        {
            if (names == null) names = Load();
            return sh != null && names.Count > 0 && names.Contains(BaseName(sh.Varname));
        }

        static List<string> Load()
        {
            List<string> list = new List<string>();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    string[] v = k == null ? null : k.GetValue(ValueName) as string[];
                    if (v != null)
                    {
                        foreach (string s in v) if (s.Trim() != "" && !list.Contains(s.Trim())) list.Add(s.Trim());
                        return list;      // a saved choice (even empty) wins over the shipped default
                    }
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("Failed to read the hidden maps: " + e.Message);
            }
            return LoadDefaults();        // first run, no saved value: the maps hidden by default in this release
        }

        /// <summary>The default hidden-maps list shipped next to the exe (hidden_maps_default.txt).</summary>
        static List<string> LoadDefaults()
        {
            List<string> list = new List<string>();
            try
            {
                string path = System.IO.Path.Combine(Application.StartupPath, "hidden_maps_default.txt");
                if (System.IO.File.Exists(path))
                    foreach (string s in System.IO.File.ReadAllLines(path))
                        if (s.Trim() != "" && !list.Contains(s.Trim())) list.Add(s.Trim());
            }
            catch (Exception e)
            {
                Console.WriteLine("Failed to read the default hidden maps: " + e.Message);
            }
            return list;
        }

        public static void Save(List<string> list)
        {
            List<string> clean = new List<string>();
            foreach (string s in list) if (s.Trim() != "" && !clean.Contains(s.Trim())) clean.Add(s.Trim());
            clean.Sort(StringComparer.OrdinalIgnoreCase);
            names = clean;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                    k.SetValue(ValueName, clean.ToArray(), RegistryValueKind.MultiString);
            }
            catch (Exception e)
            {
                Console.WriteLine("Failed to save the hidden maps: " + e.Message);
            }
        }

        public static void Hide(IEnumerable<SymbolHelper> symbols)
        {
            List<string> list = Names;
            foreach (SymbolHelper sh in symbols)
            {
                string n = BaseName(sh.Varname);
                if (n != "" && !list.Contains(n)) list.Add(n);
            }
            Save(list);
        }

        /// <summary>Lets the user tick the maps to hide among those of the open file (and those
        /// already hidden). Returns true when the list was changed.</summary>
        public static bool Edit(IWin32Window owner, SymbolCollection symbols)
        {
            List<string> hidden = Names;
            List<string> all = new List<string>(hidden);
            if (symbols != null)
                foreach (SymbolHelper sh in symbols)
                {
                    string n = BaseName(sh.Varname);
                    if (n != "" && !all.Contains(n)) all.Add(n);
                }
            all.Sort(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, bool> state = new Dictionary<string, bool>();
            foreach (string n in all) state[n] = hidden.Contains(n);

            using (Form f = new Form())
            {
                f.Text = "Hidden maps";
                f.StartPosition = FormStartPosition.CenterParent;
                f.ClientSize = new Size(480, 560);
                f.MinimumSize = new Size(360, 300);
                f.Font = new Font("Tahoma", 8.25f);
                f.MinimizeBox = false;

                Label lbl = new Label();
                lbl.Text = "Ticked maps are hidden from the symbol list for every file (all codeblocks).";
                lbl.Location = new Point(12, 10);
                lbl.Size = new Size(456, 16);
                lbl.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                TextBox filter = new TextBox();
                filter.Location = new Point(12, 32);
                filter.Width = 456;
                filter.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                CheckedListBox list = new CheckedListBox();
                list.Location = new Point(12, 60);
                list.Size = new Size(456, 446);
                list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
                list.CheckOnClick = true;
                list.IntegralHeight = false;
                Label count = new Label();
                count.Location = new Point(12, 525);
                count.AutoSize = true;
                count.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;

                bool filling = false;
                EventHandler updateCount = delegate
                {
                    int n = 0;
                    foreach (bool v in state.Values) if (v) n++;
                    count.Text = n + " hidden";
                };
                EventHandler fill = delegate
                {
                    filling = true;
                    list.BeginUpdate();
                    list.Items.Clear();
                    string q = filter.Text.Trim();
                    foreach (string n in all)
                        if (q == "" || n.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                            list.Items.Add(n, state[n]);
                    list.EndUpdate();
                    filling = false;
                    updateCount(null, null);
                };
                list.ItemCheck += delegate(object s, ItemCheckEventArgs e)
                {
                    if (filling) return;
                    state[(string)list.Items[e.Index]] = e.NewValue == CheckState.Checked;
                    updateCount(null, null);
                };
                filter.TextChanged += fill;
                filter.Text = "";

                Button ok = new Button();
                ok.Text = "OK";
                ok.Location = new Point(308, 520);
                ok.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
                ok.DialogResult = DialogResult.OK;
                Button cancel = new Button();
                cancel.Text = "Cancel";
                cancel.Location = new Point(393, 520);
                cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
                cancel.DialogResult = DialogResult.Cancel;
                // Check / uncheck every map listed (all of them, or those matching the search).
                Button none = new Button();
                none.Text = "Uncheck all";
                none.Location = new Point(96, 520);
                none.Width = 84;
                none.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
                Button every = new Button();
                every.Text = "Check all";
                every.Location = new Point(186, 520);
                every.Width = 84;
                every.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
                EventHandler setAll = delegate(object s, EventArgs e)
                {
                    bool value = s == every;
                    foreach (object item in list.Items) state[(string)item] = value;
                    fill(null, null);
                };
                none.Click += setAll;
                every.Click += setAll;
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                f.Controls.AddRange(new Control[] { lbl, filter, list, count, none, every, ok, cancel });
                fill(null, null);

                if (f.ShowDialog(owner) != DialogResult.OK) return false;
                List<string> result = new List<string>();
                foreach (KeyValuePair<string, bool> kv in state) if (kv.Value) result.Add(kv.Key);
                result.Sort(StringComparer.OrdinalIgnoreCase);
                List<string> before = new List<string>(hidden);
                before.Sort(StringComparer.OrdinalIgnoreCase);
                if (string.Join("\n", result.ToArray()) == string.Join("\n", before.ToArray())) return false;
                Save(result);
                return true;
            }
        }
    }
}
