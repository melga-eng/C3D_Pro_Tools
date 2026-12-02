using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Features.Standards
{
    /// <summary>One style as the name tool sees it (any named style: Civil 3D style, label style, parts list, text style...). Plain data.</summary>
    internal sealed class StyleNameEntry
    {
        /// <summary>The style's handle: unique in its drawing.</summary>
        public string Id = "";
        /// <summary>The sibling set its name must be unique in (a Civil 3D collection, a parent label style, a symbol table).</summary>
        public string Collection = "";
        /// <summary>Shown to the user: "Label Styles › Pipe › Plan Profile", "Text Styles"...</summary>
        public string Category = "";
        /// <summary>The style's own kind (object type); only styles of the same kind can be merged.</summary>
        public string Kind = "";
        public string Name = "";
        /// <summary>How many objects, styles and settings use it.</summary>
        public int Uses;
        /// <summary>A child label style: named under its parent, cannot be merged on its own.</summary>
        public bool Child;
        /// <summary>A child label style's parent (its <see cref="Id"/>); empty otherwise. Removing a parent removes its children.</summary>
        public string Parent = "";
        /// <summary>Cannot be renamed or removed (AutoCAD's Standard, a style Civil 3D needs).</summary>
        public bool Protected;
        /// <summary>What the style looks like (its content without name, dates or handles); equal = same look. Null = not compared.</summary>
        public string Look;
    }

    /// <summary>A prefix found in the drawing's style names, shown for the user to tick.</summary>
    internal sealed class FoundPrefix
    {
        /// <summary>The text removed from the start of a name: "JCB_", "FCC-", or one of the markers below.</summary>
        public string Prefix = "";
        /// <summary>How the row reads: "JCB_", "Bound xref (drawing$0$)", "Drawing number".</summary>
        public string Label = "";
        public int Styles;
        /// <summary>How many kinds of style carry it (text styles, pipe styles...).</summary>
        public int Kinds;
        public List<string> Examples = new List<string>();
        /// <summary>Looks like another company's or a drawing's prefix: ticked to replace at first.</summary>
        public bool Suggested;
        /// <summary>The prefix the user wants (already right).</summary>
        public bool IsTarget;
    }

    internal enum DifferentLook { Merge, KeepWithSuffix }

    /// <summary>What the user chose on the prefix step. Saved with the tool's settings and used unchanged for every drawing of a batch.</summary>
    internal sealed class StyleNameRule
    {
        /// <summary>Prefixes to take off (exact text, any case), or <see cref="StyleNameRules.BoundXref"/> / <see cref="StyleNameRules.DrawingNumber"/>.</summary>
        public List<string> Remove { get; set; } = new List<string>();
        /// <summary>The prefix every renamed style gets ("KSIA_"); empty = only take prefixes off.</summary>
        public string NewPrefix { get; set; } = "";
        /// <summary>Also give the new prefix to names that had none of the removed prefixes.</summary>
        public bool AddToOthers { get; set; }
        /// <summary>Two styles that end with the same name but look different: merge by use (the default), or keep both with a suffix.</summary>
        public DifferentLook WhenDifferent { get; set; } = DifferentLook.Merge;
        /// <summary>Added to the name of a style that is kept beside the one holding the name ("_1", "_Copy").</summary>
        public string Suffix { get; set; } = "_1";
    }

    internal enum StyleNameAct
    {
        /// <summary>Gets a new name.</summary>
        Rename,
        /// <summary>Its users move to <see cref="StyleNameDecision.Into"/>, then it is removed.</summary>
        Merge,
        /// <summary>Kept beside the style that holds the name, renamed to the name with the suffix.</summary>
        Suffix
    }

    internal sealed class StyleNameDecision
    {
        public StyleNameEntry Item;
        public StyleNameAct Act;
        /// <summary>Rename / Suffix: the new name. Merge: the name the kept style ends with.</summary>
        public string NewName = "";
        /// <summary>In a clash group: the style that keeps the name (what a merge goes into, what a suffixed style is kept beside).</summary>
        public StyleNameEntry Into;
        /// <summary>In a clash group: the name the group ends with (the kept style's name).</summary>
        public string GroupName = "";
        /// <summary>Styles that end with the same name share a group (shown together); empty when it has no clash.</summary>
        public string Group = "";
        /// <summary>In a clash group: the style that keeps the name.</summary>
        public bool Keeper;
        /// <summary>In a clash group: its look differs from the kept style, or could not be compared. The review asks about these.</summary>
        public bool LooksDifferent;
        /// <summary>Why this style cannot be merged into the kept one (then only a suffix is possible); null when it can.</summary>
        public string NoMerge;
        /// <summary>Why this was decided, in the user's words.</summary>
        public string Why = "";
    }

    /// <summary>
    /// Style names (your request 2026-12-02): find the prefixes in the drawing's style names (JCB_, FCC_, a bound xref, a drawing
    /// number...), give the chosen ones the new prefix, and where two styles end with the same name keep one: the used one, or the
    /// more used one, whose name it takes; the other's users move to it and it is removed. A tie keeps the one already named so.
    /// Styles that look different are marked for the review and merged or kept with a suffix as the rule says. Plain text; unit tested.
    /// </summary>
    internal static class StyleNameRules
    {
        /// <summary>Marker: the "drawing$0$" part a bound xref leaves in front of a name (up to the last "$n$").</summary>
        public const string BoundXref = "[bound xref]";
        /// <summary>Marker: a project drawing number in front of a name ("SW00650052000D-C00002-JCB-ZZ-DWG-EL-XX-462124 Legend").</summary>
        public const string DrawingNumber = "[drawing number]";

        private static readonly Regex Bound = new Regex(@"\$\d+\$", RegexOptions.CultureInvariant);
        private static readonly Regex DrawingNo = new Regex(@"^[A-Z]{2}\d{11}[A-Z]-[A-Z]\d{5}-[A-Z]{3}-[A-Z]{2}-[A-Z]{3}-[A-Z]{2}-[A-Z]{2}-\d{6}(?:-[A-Z]\d+)?[-_ ]+", RegexOptions.CultureInvariant);
        /// <summary>A leading code joined by _ or - ("JCB_", "FCC-", "C-", "KSIA_").</summary>
        private static readonly Regex Joined = new Regex(@"^(?<t>[A-Za-z0-9&]{1,10})(?<s>[_-]+)(?=\S)", RegexOptions.CultureInvariant);
        /// <summary>A capital code followed by a space ("JCB Duct"); lower-case words before a space are words, not prefixes.</summary>
        private static readonly Regex Spaced = new Regex(@"^(?<t>[A-Z][A-Z0-9&]{1,5})(?<s> +)(?=\S)", RegexOptions.CultureInvariant);
        private static readonly Regex CompanyCode = new Regex(@"^[A-Z]{2,6}$", RegexOptions.CultureInvariant);

        /// <summary>The prefix at the start of a name as it is written ("JCB_"), a marker, or null when the name has none.</summary>
        public static string PrefixOf(string name)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith("$", StringComparison.Ordinal)) return null;
            if (Bound.IsMatch(name)) return BoundXref;
            if (DrawingNo.IsMatch(name)) return DrawingNumber;
            Match m = Joined.Match(name);
            if (!m.Success) m = Spaced.Match(name);
            if (!m.Success || !m.Groups["t"].Value.Any(char.IsLetter)) return null;
            return m.Groups["t"].Value + m.Groups["s"].Value;
        }

        /// <summary>
        /// The prefixes in these styles' names, most used first. A prefix on fewer than <paramref name="minStyles"/> styles is left
        /// out (one-off words), except the markers and the target. Prefixes that differ only in case are one row.
        /// </summary>
        public static List<FoundPrefix> FindPrefixes(IEnumerable<StyleNameEntry> styles, string target, int minStyles = 2)
        {
            Dictionary<string, (string text, List<StyleNameEntry> items)> rows = new Dictionary<string, (string, List<StyleNameEntry>)>(StringComparer.OrdinalIgnoreCase);
            foreach (StyleNameEntry s in styles)
            {
                if (s.Protected) continue;
                string p = PrefixOf(s.Name);
                if (p == null) continue;
                if (!rows.TryGetValue(p, out var row)) rows[p] = row = (p, new List<StyleNameEntry>());
                row.items.Add(s);
            }
            List<FoundPrefix> found = new List<FoundPrefix>();
            foreach (var (text, items) in rows.Values)
            {
                bool marker = text == BoundXref || text == DrawingNumber;
                bool isTarget = !string.IsNullOrEmpty(target) && string.Equals(text, target, StringComparison.OrdinalIgnoreCase);
                if (items.Count < minStyles && !marker && !isTarget) continue;
                string token = text.TrimEnd('_', '-', ' ');
                found.Add(new FoundPrefix
                {
                    Prefix = text,
                    Label = text == BoundXref ? "Bound xref (drawing$0$name)" : text == DrawingNumber ? "Drawing number in front" : text,
                    Styles = items.Count,
                    Kinds = items.Select(i => i.Category).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    Examples = items.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList(),
                    IsTarget = isTarget,
                    // A code before a space is listed but not ticked: Civil 3D's own names start so ("PI Point", "EG Elevations",
                    // "LDT Sections", seen on Test.dwg 2026-12-02). Company prefixes are joined with _ or -.
                    Suggested = !isTarget && (marker || (CompanyCode.IsMatch(token) && !text.EndsWith(" ", StringComparison.Ordinal)))
                });
            }
            return found.OrderByDescending(f => f.IsTarget ? -1 : f.Styles).ThenBy(f => f.Prefix, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// The prefixes found across several drawings: the same prefix in each drawing is one row, counted per drawing. A prefix is
        /// ticked at first only when one drawing has it on at least <paramref name="minStyles"/> styles: a one-off name repeated in
        /// every drawing ("ISO-25", "KSIA-G-TITLEBLOCK", seen in the batch test 2026-12-02) is listed, not ticked.
        /// </summary>
        public static List<(FoundPrefix prefix, int drawings)> FindPrefixes(IEnumerable<IEnumerable<StyleNameEntry>> drawings, string target, int minStyles = 2)
        {
            Dictionary<string, (FoundPrefix sum, int drawings)> all = new Dictionary<string, (FoundPrefix, int)>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> most = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (IEnumerable<StyleNameEntry> drawing in drawings)
                foreach (FoundPrefix f in FindPrefixes(drawing, target, 1))
                {
                    most[f.Prefix] = Math.Max(most.TryGetValue(f.Prefix, out int m) ? m : 0, f.Styles);
                    if (!all.TryGetValue(f.Prefix, out var row)) { all[f.Prefix] = (FoundPrefixCopy(f), 1); continue; }
                    row.sum.Styles += f.Styles;
                    row.sum.Kinds = Math.Max(row.sum.Kinds, f.Kinds);
                    foreach (string e in f.Examples)
                        if (row.sum.Examples.Count < 3 && !row.sum.Examples.Contains(e, StringComparer.OrdinalIgnoreCase)) row.sum.Examples.Add(e);
                    all[f.Prefix] = (row.sum, row.drawings + 1);
                }
            return all.Values
                .Where(r => r.sum.Styles >= minStyles || r.sum.IsTarget || r.sum.Prefix == BoundXref || r.sum.Prefix == DrawingNumber)
                .Select(r =>
                {
                    bool marker = r.sum.Prefix == BoundXref || r.sum.Prefix == DrawingNumber;
                    r.sum.Suggested = r.sum.Suggested && (marker || most[r.sum.Prefix] >= minStyles);
                    return r;
                })
                .OrderByDescending(r => r.sum.IsTarget ? -1 : r.sum.Styles).ThenBy(r => r.sum.Prefix, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static FoundPrefix FoundPrefixCopy(FoundPrefix f) => new FoundPrefix
        {
            Prefix = f.Prefix, Label = f.Label, Styles = f.Styles, Kinds = f.Kinds, Examples = new List<string>(f.Examples),
            Suggested = f.Suggested, IsTarget = f.IsTarget
        };

        /// <summary>The name a style gets under the rule (its own name when nothing applies).</summary>
        public static string NewName(string name, StyleNameRule rule)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith("$", StringComparison.Ordinal)) return name;
            string rest = name;
            bool stripped = false;
            List<string> plain = rule.Remove.Where(p => !string.IsNullOrEmpty(p) && p != BoundXref && p != DrawingNumber)
                .OrderByDescending(p => p.Length).ToList();
            for (int guard = 0; guard < 10; guard++)
            {
                bool again = false;
                if (rule.Remove.Contains(BoundXref))
                {
                    MatchCollection bound = Bound.Matches(rest);
                    if (bound.Count > 0)
                    {
                        Match last = bound[bound.Count - 1];
                        if (last.Index + last.Length < rest.Length) { rest = rest.Substring(last.Index + last.Length); again = stripped = true; }
                    }
                }
                if (rule.Remove.Contains(DrawingNumber))
                {
                    Match m = DrawingNo.Match(rest);
                    if (m.Success && m.Length < rest.Length) { rest = rest.Substring(m.Length); again = stripped = true; }
                }
                foreach (string p in plain)
                {
                    if (rest.Length > p.Length && rest.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    {
                        rest = rest.Substring(p.Length);
                        again = stripped = true;
                        break;
                    }
                }
                if (!again) break;
            }
            rest = rest.TrimStart('_', '-', ' ');
            if (rest.Length == 0) return name;

            string add = rule.NewPrefix ?? "";
            if (!stripped && !rule.AddToOthers) return name;
            if (add.Length == 0 || rest.StartsWith(add, StringComparison.OrdinalIgnoreCase)) return stripped ? rest : name;
            return add + rest;
        }

        /// <summary>
        /// What happens to each style whose name changes or that ends with the same name as another style. Styles left as they are
        /// are not listed. Merges come first in the list, then the suffixed styles, then the renames: the order they can be applied in.
        /// </summary>
        public static List<StyleNameDecision> Plan(IList<StyleNameEntry> styles, StyleNameRule rule)
        {
            Dictionary<StyleNameEntry, string> target = styles.ToDictionary(s => s, s => s.Protected ? s.Name : NewName(s.Name, rule));
            // Every name each collection will hold, to keep a suffixed name unique.
            Dictionary<string, HashSet<string>> taken = styles.GroupBy(s => s.Collection, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new HashSet<string>(g.Select(s => target[s]), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

            // A parent label style whose children label something is never removed: its children go with it (review finding 2).
            HashSet<string> usedChildren = new HashSet<string>(styles.Where(c => c.Child && c.Uses > 0 && c.Parent.Length > 0).Select(c => c.Parent));
            List<StyleNameDecision> merges = new List<StyleNameDecision>(), suffixed = new List<StyleNameDecision>(), renames = new List<StyleNameDecision>();
            foreach (var group in styles.GroupBy(s => s.Collection + "\n" + target[s].ToUpperInvariant()))
            {
                List<StyleNameEntry> members = group.ToList();
                string name = target[members[0]];   // the group's name in any case; the kept style's own spelling is taken below
                if (members.Count == 1)
                {
                    StyleNameEntry only = members[0];
                    if (!string.Equals(only.Name, name, StringComparison.Ordinal))
                        renames.Add(new StyleNameDecision { Item = only, Act = StyleNameAct.Rename, NewName = name, Why = "New prefix" });
                    continue;
                }

                // Only a clash the rule makes is the rule's to settle: styles that already shared a name (in different case) are left.
                if (members.All(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))) continue;

                StyleNameEntry keeper = members
                    .OrderByDescending(m => m.Protected)
                    .ThenByDescending(m => m.Uses)
                    .ThenByDescending(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(m => !string.IsNullOrEmpty(rule.NewPrefix) && m.Name.StartsWith(rule.NewPrefix, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(m => m.Child)
                    .First();
                // The kept style's own spelling: a protected one keeps its name, a tie never re-cases the one already named so.
                name = target[keeper];
                string groupId = members[0].Category + " › " + name;
                bool tie = members.Count(m => m.Uses == keeper.Uses) > 1;
                string keepWhy = keeper.Protected ? "Cannot be renamed or removed: keeps the name"
                    : keeper.Uses == 0 ? (tie ? "None of them is used: keeps the one already named so" : "Not used, like the others")
                    : tie ? $"Used as much as another ({keeper.Uses}): keeps the one already named so"
                    : $"Most used ({keeper.Uses})";
                if (!string.Equals(keeper.Name, name, StringComparison.Ordinal))
                    renames.Add(new StyleNameDecision { Item = keeper, Act = StyleNameAct.Rename, NewName = name, Group = groupId, GroupName = name, Keeper = true, Why = keepWhy });

                foreach (StyleNameEntry other in members.Where(m => m != keeper))
                {
                    if (other.Protected) continue;
                    bool same = !string.IsNullOrEmpty(other.Look) && other.Look == keeper.Look;
                    string cannot = WhyNoMerge(other, keeper) ?? (usedChildren.Contains(other.Id) ? "Its child label styles are used by labels" : null);
                    string uses = other.Uses == 0 ? "not used" : $"used {other.Uses}, the kept one {keeper.Uses}";
                    if (cannot == null && (same || rule.WhenDifferent == DifferentLook.Merge))
                    {
                        merges.Add(new StyleNameDecision
                        {
                            Item = other, Act = StyleNameAct.Merge, NewName = name, Into = keeper, Group = groupId, GroupName = name, LooksDifferent = !same,
                            Why = (same ? "Same look" : other.Look == null || keeper.Look == null ? "Look not compared" : "Looks different") + ", " + uses
                        });
                        continue;
                    }
                    string suffixed1 = UniqueName(name, rule.Suffix, taken[other.Collection]);
                    suffixed.Add(new StyleNameDecision
                    {
                        Item = other, Act = StyleNameAct.Suffix, NewName = suffixed1, Into = keeper, Group = groupId, GroupName = name, LooksDifferent = !same, NoMerge = cannot,
                        Why = (cannot ?? (other.Look == null || keeper.Look == null ? "Look not compared" : "Looks different")) + ", kept beside it"
                    });
                }
            }
            // The children of a merged parent are removed with it: nothing to rename there.
            HashSet<string> removed = new HashSet<string>(merges.Select(m => m.Item.Id));
            bool Gone(StyleNameDecision d) => d.Item.Parent.Length > 0 && removed.Contains(d.Item.Parent);
            return merges.Concat(suffixed.Where(d => !Gone(d))).Concat(renames.Where(d => !Gone(d))).ToList();
        }

        /// <summary>The child label styles removed with a merged parent (for the count check and the report).</summary>
        public static List<StyleNameEntry> GoneWithParent(IEnumerable<StyleNameEntry> styles, IEnumerable<StyleNameDecision> plan)
        {
            HashSet<string> merged = new HashSet<string>(plan.Where(d => d.Act == StyleNameAct.Merge).Select(d => d.Item.Id));
            List<StyleNameEntry> all = styles.ToList();
            List<StyleNameEntry> gone = new List<StyleNameEntry>();
            // Children of children too (a removed child's own children).
            for (bool more = true; more;)
            {
                more = false;
                foreach (StyleNameEntry c in all.Where(c => c.Parent.Length > 0 && merged.Contains(c.Parent) && !merged.Contains(c.Id)))
                {
                    merged.Add(c.Id);
                    gone.Add(c);
                    more = true;
                }
            }
            return gone;
        }

        /// <summary>The name with the suffix, made unique in its collection ("_1", then "_1_2"...). The name is added to <paramref name="taken"/>.</summary>
        public static string UniqueName(string name, string suffix, HashSet<string> taken)
        {
            string s = string.IsNullOrEmpty(suffix) ? "_1" : suffix;
            string candidate = name + s;
            for (int n = 2; taken.Contains(candidate); n++) candidate = name + s + "_" + n;
            taken.Add(candidate);
            return candidate;
        }

        /// <summary>Why a style cannot be merged into the kept one, or null when it can.</summary>
        public static string WhyNoMerge(StyleNameEntry other, StyleNameEntry keeper) =>
            other.Protected ? "Cannot be renamed or removed"
            : other.Child || keeper.Child ? "A child label style cannot be merged on its own"
            : !string.Equals(other.Kind, keeper.Kind, StringComparison.Ordinal) ? "A different kind of style"
            : null;

        /// <summary>
        /// The review's choice for one style of a clash group: merge it into the kept style, or keep it beside with the suffix.
        /// Returns false (nothing changed) for the kept style itself or a merge that is not possible.
        /// </summary>
        public static bool SetAct(StyleNameDecision d, StyleNameAct act, StyleNameRule rule, IList<StyleNameEntry> styles, IEnumerable<StyleNameDecision> plan)
        {
            if (d.Keeper || d.Into == null || d.Act == act || act == StyleNameAct.Rename) return false;
            if (act == StyleNameAct.Merge)
            {
                if (d.NoMerge != null || WhyNoMerge(d.Item, d.Into) != null) return false;
                d.Act = StyleNameAct.Merge;
                d.NewName = d.GroupName;
                return true;
            }
            HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (StyleNameEntry s in styles)
                if (s.Collection == d.Item.Collection && s != d.Item && !plan.Any(p => p.Item == s)) taken.Add(s.Name);
            foreach (StyleNameDecision p in plan)
                if (p != d && p.Item.Collection == d.Item.Collection && p.Act != StyleNameAct.Merge) taken.Add(p.NewName);
            taken.Add(d.GroupName);
            d.NewName = UniqueName(d.GroupName, rule.Suffix, taken);
            d.Act = StyleNameAct.Suffix;
            return true;
        }
    }
}
