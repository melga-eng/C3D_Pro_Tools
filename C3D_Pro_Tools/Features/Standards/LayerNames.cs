using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace C3DProTools.Features.Standards
{
    /// <summary>A KSIA layer name read into its parts: Role-Uniclass code-Presentation-Description (CAD standard 5.6).</summary>
    internal sealed class LayerNameParts
    {
        public bool Xref;            // XREF_ in front
        public string Role = "";     // E, C, IC, Z...
        public string Code = "";     // Ss_70_30_50
        public string Presentation = "";   // M, T, D, A, H, P, S
        public string Description = "";
        /// <summary>The character before the description: "-" (CAD standard 5.6), "_" in some template layers (C-Zz_20_10_45-T_Labels).</summary>
        public string Sep = "-";
        public bool IsKsia => Code.Length > 0;
        /// <summary>The Uniclass table and first group (Ss_70, Zz_20, EF_75): how layers group in the filter.</summary>
        public string Group
        {
            get
            {
                if (!IsKsia) return "";
                string[] p = Code.Split('_');
                return p.Length >= 2 ? p[0] + "_" + p[1] : p[0];
            }
        }
    }

    /// <summary>A named set of filters you saved for this drawing (kept in it).</summary>
    internal sealed class LayerFilter
    {
        public string Name { get; set; } = "";
        public int Show { get; set; }
        public string Find { get; set; } = "";
        public string Role { get; set; } = "";
        public string Group { get; set; } = "";
        public string Presentation { get; set; } = "";
        public override string ToString() => Name;
    }

    /// <summary>
    /// Layer names for Layer Manager (Release A, 2026-11-26): parts of a KSIA name, a search with wildcards and exclusions,
    /// renames of one part on many layers, saved filters. Plain data, unit tested.
    /// </summary>
    internal static class LayerNames
    {
        private static readonly Regex Ksia = new Regex(
            @"^(?<role>[A-Z]{1,2})-(?<code>(?:Pr|Ss|EF|Zz|SL|En|Co|Ac|PM|FI|Ma|PC|RK|Ro|TE)(?:_\d{2}){1,5})-(?<pres>[A-Z]{1,2})(?<sep>[-_])(?<desc>.+)$",
            RegexOptions.CultureInvariant);

        public static LayerNameParts Parse(string name)
        {
            var p = new LayerNameParts();
            string n = (name ?? "").Trim();
            if (n.StartsWith(NamePrefix.XrefLayer, StringComparison.OrdinalIgnoreCase)) { p.Xref = true; n = n.Substring(NamePrefix.XrefLayer.Length); }
            Match m = Ksia.Match(n);
            if (!m.Success) { p.Description = n; return p; }
            p.Role = m.Groups["role"].Value; p.Code = m.Groups["code"].Value; p.Presentation = m.Groups["pres"].Value; p.Sep = m.Groups["sep"].Value; p.Description = m.Groups["desc"].Value;
            return p;
        }

        public static string Compose(LayerNameParts p) =>
            (p.Xref ? NamePrefix.XrefLayer : "") + (p.IsKsia ? $"{p.Role}-{p.Code}-{p.Presentation}{p.Sep}{p.Description}" : p.Description);

        /// <summary>
        /// The search box: words must all match (* and ? wildcards; a plain word matches anywhere); a word starting with "-"
        /// must not match; commas give alternatives ("MV duct, ICT -prof").
        /// </summary>
        public static bool Matches(string name, string query)
        {
            string q = (query ?? "").Trim();
            if (q.Length == 0) return true;
            foreach (string alt in q.Split(','))
            {
                string[] words = alt.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0) continue;
                bool all = true;
                foreach (string w in words)
                {
                    bool not = w.StartsWith("-") && w.Length > 1;
                    bool hit = Word(name, not ? w.Substring(1) : w);
                    if (hit == not) { all = false; break; }
                }
                if (all) return true;
            }
            return false;
        }

        private static bool Word(string name, string word)
        {
            if (word.IndexOfAny(new[] { '*', '?' }) < 0) return (name ?? "").IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
            string rx = "^" + Regex.Escape(word).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return Regex.IsMatch(name ?? "", rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// <summary>
        /// A layer's new name with one or more parts changed (empty = unchanged): Role, Uniclass code, Presentation, and a
        /// find / replace inside the Description. Null when the layer is not KSIA-named or nothing changes.
        /// </summary>
        public static string RenamePart(string name, string role, string code, string presentation, string find, string replace)
        {
            LayerNameParts p = Parse(name);
            if (!p.IsKsia) return null;
            p.Sep = "-";   // a renamed layer comes out in the standard form (CAD standard 5.6)
            if (!string.IsNullOrWhiteSpace(role)) p.Role = role.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(code)) p.Code = code.Trim();
            if (!string.IsNullOrWhiteSpace(presentation)) p.Presentation = presentation.Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(find)) p.Description = Regex.Replace(p.Description, Regex.Escape(find), (replace ?? "").Replace("$", "$$"), RegexOptions.IgnoreCase);
            string to = Compose(p);
            return string.Equals(to, name, StringComparison.Ordinal) ? null : to;
        }

        /// <summary>
        /// The renames of a set of layers: each one's new name; a name another layer already has, or that two layers would
        /// both take, is refused with the reason (Merge is the tool for that).
        /// </summary>
        public static List<(string from, string to, string refused)> PlanRenames(IEnumerable<string> layers, IEnumerable<string> allNames, Func<string, string> rename)
        {
            var existing = new HashSet<string>(allNames, StringComparer.OrdinalIgnoreCase);
            var plan = layers.Select(l => (from: l, to: rename(l))).Where(x => x.to != null).ToList();
            var moving = new HashSet<string>(plan.Select(x => x.from), StringComparer.OrdinalIgnoreCase);
            var refused = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in plan)
            {
                if (plan.Count(y => string.Equals(y.to, x.to, StringComparison.OrdinalIgnoreCase)) > 1) refused[x.from] = "two layers would get this name: use Merge";
                else if (existing.Contains(x.to) && !moving.Contains(x.to)) refused[x.from] = "a layer of this name exists: use Merge";
            }
            // A layer whose own rename is refused keeps its name, so a rename into that name is refused too (and so on):
            // repeated until nothing changes (review finding: the preview accepted one the apply then refused).
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var x in plan)
                    if (!refused.ContainsKey(x.from) && refused.ContainsKey(x.to) && existing.Contains(x.to))
                    { refused[x.from] = $"{x.to} keeps its name (its own rename is refused)"; changed = true; }
            }
            return plan.Select(x => (x.from, x.to, refused.TryGetValue(x.from, out string why) ? why : null)).ToList();
        }

        /// <summary>A Uniclass code that the Uniclass tables do not have (when they are known).</summary>
        public static string CodeIssue(LayerNameParts p, IReadOnlyCollection<string> knownCodes) =>
            p.IsKsia && knownCodes != null && knownCodes.Count > 0 && !knownCodes.Contains(p.Code) ? $"{p.Code} is not in the Uniclass tables" : null;

        public static string WriteFilters(IEnumerable<LayerFilter> filters) => JsonSerializer.Serialize(filters.ToList());

        public static List<LayerFilter> ReadFilters(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<LayerFilter>();
            try { return JsonSerializer.Deserialize<List<LayerFilter>>(json) ?? new List<LayerFilter>(); }
            catch (JsonException) { return new List<LayerFilter>(); }
        }
    }
}
