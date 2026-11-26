using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Features.Standards
{
    /// <summary>One named item (block, text style, linetype, dimension style) as the name tools see it: plain data.</summary>
    internal sealed class NamedItem
    {
        public string Kind;          // "block", "text style", "linetype", "dimension style"
        public string Name;
        public string Handle;
        /// <summary>What the item is made of (contents, pattern, font...): equal fingerprints = identical copies.</summary>
        public string Fingerprint;
        /// <summary>How many things use it (inserts, objects, layers, styles).</summary>
        public int Uses;
        /// <summary>Where it is used, for the report and the compare view ("model 12, sheets 3, in blocks 1").</summary>
        public string Where = "";
        /// <summary>Its KSIA_ name; null when it needs none (already KSIA_, AutoCAD's own, Standard...).</summary>
        public string Proposed;
    }

    internal enum NameAction { Keep, Rename, Merge }

    /// <summary>What happens to one item: rename to a name, merge into another item, or keep.</summary>
    internal sealed class NameDecision
    {
        public NamedItem Item;
        public NameAction Action;
        public string To;            // Rename: the new name; Merge: the name of the item it merges into
        public NamedItem Into;       // Merge: the item it merges into
        public string Why = "";
        /// <summary>The item the group keeps (the holder of the name, or the one renamed to it): what a merge goes into.</summary>
        public NamedItem Keeper;
        /// <summary>The group's target name.</summary>
        public string Target;
        /// <summary>Items that share a target name: the group shown and compared together.</summary>
        public string Group;
    }

    /// <summary>
    /// Names that would clash after KSIA_ (your rule 2026-11-26: "omit manual work as far as we can"): per group of items that
    /// would get the same name, the keeper (the item already named so, else the most used) takes the name; an identical copy
    /// merges into it; a different one gets the name with _2, _3. Blocks named only after a drawing get KSIA_XREF_ + its number.
    /// </summary>
    internal static class NameMergeRules
    {
        private static readonly Regex DrawingNo = new Regex(@"-(?<no>\d{6})(?:-(?<rev>[A-Z]\d+))?$", RegexOptions.CultureInvariant);

        /// <summary>KSIA_XREF_531101 for a block named only after drawing ...-531101 (revision kept when the name has one).</summary>
        public static string DrawingBlockName(string name)
        {
            // Only a block named after a whole drawing number (review finding: "Valve-531101" is a block name, not a drawing).
            if (!NamePrefix.IsDrawingName(name)) return null;
            Match m = DrawingNo.Match((name ?? "").Trim());
            if (!m.Success) return null;
            return NamePrefix.Ksia + "XREF_" + m.Groups["no"].Value + (m.Groups["rev"].Success ? "-" + m.Groups["rev"].Value : "");
        }

        /// <summary>
        /// The decisions for every item that has a proposed name. <paramref name="taken"/>: every name of each kind in the
        /// drawing (to keep new names unique).
        /// </summary>
        public static List<NameDecision> Plan(IList<NamedItem> items)
        {
            var result = new List<NameDecision>();
            foreach (IGrouping<string, NamedItem> byKind in items.GroupBy(i => i.Kind))
            {
                var taken = new HashSet<string>(byKind.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                // Every item wanting a name, plus the item that already holds that name.
                var wanting = byKind.Where(i => i.Proposed != null && !string.Equals(i.Proposed, i.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (IGrouping<string, NamedItem> g in wanting.GroupBy(i => i.Proposed, StringComparer.OrdinalIgnoreCase))
                {
                    string target = g.First().Proposed;
                    NamedItem holder = byKind.FirstOrDefault(i => string.Equals(i.Name, target, StringComparison.OrdinalIgnoreCase));
                    List<NamedItem> members = g.ToList();
                    NamedItem keeper = holder ?? members.OrderByDescending(i => i.Uses).ThenBy(i => i.Name.Length).ThenBy(i => i.Name, StringComparer.Ordinal).First();
                    string group = $"{byKind.Key}: {target}";
                    if (keeper != holder)
                    {
                        result.Add(new NameDecision { Item = keeper, Keeper = keeper, Target = target, Action = NameAction.Rename, To = target, Group = group, Why = members.Count > 1 ? "the most used of the copies" : "KSIA_ name" });
                        taken.Add(target);
                    }
                    int n = 2;
                    foreach (NamedItem other in members.Where(i => i != keeper))
                    {
                        if (!string.IsNullOrEmpty(other.Fingerprint) && other.Fingerprint == keeper.Fingerprint)
                            result.Add(new NameDecision { Item = other, Keeper = keeper, Target = target, Action = NameAction.Merge, Into = keeper, To = target, Group = group, Why = "identical to " + target });
                        else
                        {
                            string to;
                            do { to = $"{target}_{n++}"; } while (taken.Contains(to));
                            taken.Add(to);
                            result.Add(new NameDecision { Item = other, Keeper = keeper, Target = target, Action = NameAction.Rename, To = to, Group = group, Why = $"different from {target}: kept as its own" });
                        }
                    }
                }
            }
            return result;
        }

        /// <summary>The decisions in the order they can be applied: merges (into keepers under their old names) before renames.</summary>
        public static List<NameDecision> Ordered(IEnumerable<NameDecision> decisions) =>
            decisions.Where(d => d.Action == NameAction.Merge).Concat(decisions.Where(d => d.Action == NameAction.Rename)).ToList();
    }
}
