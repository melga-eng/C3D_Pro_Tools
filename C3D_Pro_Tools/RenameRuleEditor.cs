using System;
using System.Drawing;
using System.Windows.Forms;

namespace C3DProTools
{
    /// <summary>The same rule fields in the single-drawing and batch windows.</summary>
    internal sealed class RenameRuleEditor : TableLayoutPanel
    {
        private readonly TextBox find = StyleUi.Box(), replace = StyleUi.Box(), addPrefix = StyleUi.Box(), removePrefix = StyleUi.Box(),
            addSuffix = StyleUi.Box(), removeSuffix = StyleUi.Box();
        private readonly CheckBox matchCase = new CheckBox { Text = "Match case", AutoSize = true },
            regex = new CheckBox { Text = "Regular expression", AutoSize = true };
        private readonly ComboBox casing = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly RadioButton names = new RadioButton { Text = "Names", Checked = true, AutoSize = true },
            descriptions = new RadioButton { Text = "Descriptions", AutoSize = true };
        private bool loading;
        public event EventHandler RuleChanged;

        public RenameRuleEditor()
        {
            AutoSize = true;
            Dock = DockStyle.Top;
            ColumnCount = 4;
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            AddPair(0, "Find", find, "Replace with", replace);
            AddPair(1, "Add prefix", addPrefix, "Remove prefix", removePrefix);
            AddPair(2, "Add suffix", addSuffix, "Remove suffix", removeSuffix);
            casing.Items.AddRange(new object[] { "Keep as is", "UPPER CASE", "lower case", "Title Case" });
            AddPair(3, "Case", casing, "Change", StyleUi.Row(names, descriptions));
            var options = StyleUi.Row(matchCase, regex);
            Controls.Add(options, 0, 4);
            SetColumnSpan(options, 4);
            foreach (var box in new[] { find, replace, addPrefix, removePrefix, addSuffix, removeSuffix })
                box.TextChanged += Changed;
            matchCase.CheckedChanged += Changed;
            regex.CheckedChanged += Changed;
            casing.SelectedIndexChanged += Changed;
            descriptions.CheckedChanged += Changed;
            SetRule(new RenameRule());
        }

        private void AddPair(int row, string a, Control x, string b, Control y)
        {
            Controls.Add(StyleUi.Caption(a), 0, row);
            Controls.Add(x, 1, row);
            Controls.Add(StyleUi.Caption(b), 2, row);
            Controls.Add(y, 3, row);
            x.Dock = y.Dock = DockStyle.Fill;
        }

        public RenameRule ReadRule() => RenameRule.FromFields(find.Text, replace.Text, matchCase.Checked, regex.Checked,
            addPrefix.Text, removePrefix.Text, addSuffix.Text, removeSuffix.Text, casing.SelectedIndex, descriptions.Checked);

        public void SetRule(RenameRule rule)
        {
            loading = true;
            find.Text = rule.Find; replace.Text = rule.Replace;
            addPrefix.Text = rule.AddPrefix; removePrefix.Text = rule.RemovePrefix;
            addSuffix.Text = rule.AddSuffix; removeSuffix.Text = rule.RemoveSuffix;
            matchCase.Checked = rule.MatchCase; regex.Checked = rule.UseRegex;
            casing.SelectedIndex = Math.Clamp(rule.CaseMode, 0, 3);
            descriptions.Checked = rule.TargetDescription;
            names.Checked = !rule.TargetDescription;
            loading = false;
            Changed(this, EventArgs.Empty);
        }

        private void Changed(object sender, EventArgs e) { if (!loading) RuleChanged?.Invoke(this, EventArgs.Empty); }
    }
}
