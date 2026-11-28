using System;
using System.Text;
using System.Text.RegularExpressions;

namespace C3DProTools
{
    /// <summary>Find/replace, prefix, suffix and case rules applied to names or descriptions.</summary>
    internal sealed class RenameRule
    {
        public bool TargetDescription { get; set; }
        public string Find { get; set; } = "";
        public string Replace { get; set; } = "";
        public bool MatchCase { get; set; }
        public bool UseRegex { get; set; }
        public string AddPrefix { get; set; } = "";
        public string RemovePrefix { get; set; } = "";
        public string AddSuffix { get; set; } = "";
        public string RemoveSuffix { get; set; } = "";
        /// <summary>0 = keep, 1 = UPPER, 2 = lower, 3 = Title Case.</summary>
        public int CaseMode { get; set; }

        public bool IsEmpty => string.IsNullOrEmpty(Find) && string.IsNullOrEmpty(AddPrefix) && string.IsNullOrEmpty(RemovePrefix)
                               && string.IsNullOrEmpty(AddSuffix) && string.IsNullOrEmpty(RemoveSuffix) && CaseMode == 0;

        /// <summary>Returns the new text, or null with an error when the find pattern is not a valid expression.</summary>
        public string Apply(string text, out string error)
        {
            error = null;
            string s = text ?? "";
            StringComparison cmp = MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (!string.IsNullOrEmpty(Find))
            {
                if (UseRegex)
                {
                    try { s = Regex.Replace(s, Find, Replace ?? "", MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase); }
                    catch (ArgumentException ex) { error = "Invalid pattern: " + ex.Message; return null; }
                }
                else s = ReplaceAll(s, Find, Replace ?? "", cmp);
            }
            if (!string.IsNullOrEmpty(RemovePrefix) && s.StartsWith(RemovePrefix, cmp)) s = s.Substring(RemovePrefix.Length);
            if (!string.IsNullOrEmpty(RemoveSuffix) && s.EndsWith(RemoveSuffix, cmp)) s = s.Substring(0, s.Length - RemoveSuffix.Length);
            // Names that already carry the prefix/suffix are left alone, so running the rule twice changes nothing.
            if (!string.IsNullOrEmpty(AddPrefix) && !s.StartsWith(AddPrefix, cmp)) s = AddPrefix + s;
            if (!string.IsNullOrEmpty(AddSuffix) && !s.EndsWith(AddSuffix, cmp)) s += AddSuffix;
            switch (CaseMode)
            {
                case 1: s = s.ToUpperInvariant(); break;
                case 2: s = s.ToLowerInvariant(); break;
                case 3: s = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant()); break;
            }
            return s;
        }

        private static string ReplaceAll(string source, string find, string replace, StringComparison cmp)
        {
            StringBuilder sb = new StringBuilder();
            int start = 0, index;
            while ((index = source.IndexOf(find, start, cmp)) >= 0)
            {
                sb.Append(source, start, index - start).Append(replace);
                start = index + find.Length;
            }
            return sb.Append(source, start, source.Length - start).ToString();
        }

        public RenameRule Clone() => (RenameRule)MemberwiseClone();

        public static RenameRule FromFields(string find, string replace, bool matchCase, bool regex,
            string addPrefix, string removePrefix, string addSuffix, string removeSuffix, int caseMode, bool descriptions) => new RenameRule
        {
            Find = find ?? "", Replace = replace ?? "", MatchCase = matchCase, UseRegex = regex,
            AddPrefix = addPrefix ?? "", RemovePrefix = removePrefix ?? "", AddSuffix = addSuffix ?? "", RemoveSuffix = removeSuffix ?? "",
            CaseMode = Math.Clamp(caseMode, 0, 3), TargetDescription = descriptions
        };
    }

}
