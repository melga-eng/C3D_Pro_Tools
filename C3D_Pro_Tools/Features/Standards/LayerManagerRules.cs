using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace C3DProTools.Features.Standards
{
    /// <summary>One layer as Layer Manager shows it: plain data read from the drawing.</summary>
    internal sealed class LayerFacts
    {
        public string Name = "";
        /// <summary>Objects drawn in model, on sheets, and inside the drawing's own blocks (attributes included).</summary>
        public int Model, Sheets, InBlocks;
        /// <summary>AutoCAD's purge allows it and no Civil style/settings layer reference was found.</summary>
        public bool Unused;
        public string CivilUse;
        public bool IsXref, IsCurrent, IsOff, IsFrozen, IsLocked, Plot = true;
        public int FrozenInViewports;
        public string Color = "", Linetype = "";
        /// <summary>Hundredths of a mm; negative: default / by layer / by block.</summary>
        public int LineWeight = -3;
        /// <summary>The name is in the KSIA form, a KSIA template layer, or XREF_name.</summary>
        public bool Standard;
        public int Objects => Model + Sheets + InBlocks;
        public bool IsProtected => Name == "0" || Name.Equals("Defpoints", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Layer Manager's logic, without Autodesk types: what is wrong with a layer, and which layers are the same layer written
    /// differently (consistency). Unit tested.
    /// </summary>
    internal static class LayerManagerRules
    {
        /// <summary>The issues of one layer, short, for the list; empty when none.</summary>
        public static List<string> Issues(LayerFacts f, IReadOnlyDictionary<string, List<string>> lookAlikes = null)
        {
            var list = new List<string>();
            if (f.IsXref) return list;   // an attached xref's layer belongs to the other drawing
            string xref = NamePrefix.XrefTarget(f.Name);
            if (xref != null) list.Add(f.Name.IndexOf('$') >= 0 ? $"bound xref layer: {xref}" : $"XREF_ twice: {xref}");
            else if (!f.Standard && !f.IsProtected) list.Add("name not in the KSIA form");
            if (!StandardRules.LineWeightAllowed(f.LineWeight))
                list.Add($"line weight {f.LineWeight / 100.0:0.00} (allowed: {StandardRules.NearestLineWeight(f.LineWeight) / 100.0:0.00})".Replace(',', '.'));
            if (f.Unused && !f.IsProtected && !f.IsCurrent) list.Add("unused");
            if (lookAlikes != null && lookAlikes.TryGetValue(f.Name, out List<string> same) && same.Count > 0)
                list.Add("same as " + string.Join(", ", same.Take(3)) + (same.Count > 3 ? "…" : ""));
            if (f.Objects > 0 && (f.IsOff || f.IsFrozen)) list.Add($"{f.Objects} objects hidden ({(f.IsFrozen ? "frozen" : "off")})");
            return list;
        }

        /// <summary>
        /// The key two names share when they are the same layer written differently: case, spaces, "-" and "_" ignored, and a
        /// bound xref's or a repeated XREF_ prefix read as the XREF_ layer it belongs to.
        /// </summary>
        public static string LookAlikeKey(string name)
        {
            string n = NamePrefix.XrefTarget(name) ?? name ?? "";
            return new string(n.ToUpper(CultureInfo.InvariantCulture).Where(char.IsLetterOrDigit).ToArray());
        }

        /// <summary>For each layer, the other layers that look like the same one (empty key or a lone name: none).</summary>
        public static Dictionary<string, List<string>> LookAlikes(IEnumerable<string> names)
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (IGrouping<string, string> g in names.Where(n => !string.IsNullOrEmpty(n)).GroupBy(LookAlikeKey).Where(g => g.Key.Length > 0 && g.Count() > 1))
                foreach (string n in g) result[n] = g.Where(o => !o.Equals(n, StringComparison.OrdinalIgnoreCase)).ToList();
            return result;
        }

        /// <summary>
        /// Why a layer cannot be deleted, or null when it can: 0, Defpoints, the current layer, an xref's layer, or a layer
        /// something still uses.
        /// </summary>
        public static string CannotDelete(LayerFacts f) =>
            f.IsProtected ? "AutoCAD's own layer" : f.IsCurrent ? "the current layer" : f.IsXref ? "an xref's layer" :
            f.CivilUse != null ? f.CivilUse :
            !f.Unused ? (f.Objects > 0 ? $"{f.Objects} objects on it (merge it instead)" : "still used (by a style, block or viewport)") : null;

        /// <summary>Why the layers cannot be merged into <paramref name="target"/>, or null when they can.</summary>
        public static string CannotMerge(IReadOnlyCollection<LayerFacts> sources, string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return "choose the layer they go to";
            if (sources.Count == 0) return "select the layers to merge";
            LayerFacts bad = sources.FirstOrDefault(f => f.IsProtected || f.IsXref);
            if (bad != null) return $"{bad.Name} is {(bad.IsXref ? "an xref's layer" : "AutoCAD's own layer")}";
            bad = sources.FirstOrDefault(f => f.FrozenInViewports > 0);
            if (bad != null) return $"{bad.Name} is frozen in {bad.FrozenInViewports} viewport(s): its objects would show there on the merged layer";
            return null;
        }
    }
}
