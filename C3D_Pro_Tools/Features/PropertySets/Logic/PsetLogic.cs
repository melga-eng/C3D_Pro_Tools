using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace C3DProTools.Features.PropertySets
{
    /// <summary>
    /// The KSIADC property set and field names (template "KSIADC C3D Template-9 sep 2026"): two sets. Element Description
    /// (almost every object, pipes too) holds classification, cost and the activity IDs; Element Operations (structures and
    /// appurtenances) the asset fields. The 3 June template's four sets are moved into these and deleted.
    /// </summary>
    internal static class Ksi
    {
        public const string DescSet = "Element Description", OpsSet = "Element Operations";
        public static readonly string[] Sets = { DescSet, OpsSet };
        /// <summary>The 3 June 2026 template's sets: their values move to the new sets by field name, then they are deleted.</summary>
        public static readonly string[] OldSets = { "Asset Management", "Classification", "Cost & Estimating", "Planning and Monitoring" };
        /// <summary>Sets holding cost and activity fields: made to apply to pipes when a template leaves them out (your choice a, 2026-11-25).</summary>
        public static readonly string[] ExtendedSets = { DescSet };
        public static readonly string[] PipeClasses = { "AeccDbPipe", "AeccDbPressurePipe" };
        // Kept for code that names a set (Assign writes the construction field).
        public const string PlanSet = DescSet;

        public const string EfCode = "KSI_CL_Uniclass 2015 EF Code", EfDesc = "KSI_CL_Uniclass 2015 EF Description";
        public const string SsCode = "KSI_CL_Uniclass 2015 Ss Code", SsDesc = "KSI_CL_Uniclass 2015 Ss Description";
        public const string PrCode = "KSI_CL_Uniclass 2015 Pr Code", PrDesc = "KSI_CL_Uniclass 2015 Pr Description";
        public const string Boq = "KSI_CE_BOQ Code", Nrm = "KSI_CE_NRM Code";
        public const string Engineering = "KSI_PM_Engineering Activity ID", Procurement = "KSI_PM_Procurement Activity ID";
        public const string Construction = "KSI_PM_Construction Activity ID", Handover = "KSI_PM_Handover Activity ID";
        public const string DataClassCode = "KSI_CL_Data Classification Code", DataClassDesc = "KSI_CL_Data Classification Description", InterfaceTag = "KSI_Interface Tag";
        public const string AssetId = "KSI_AM_Unique Asset ID", Maintainable = "KSI_AM_Maintainable Asset", WbsCode = "KSI_AM_WBS Code";

        /// <summary>Which set holds a field.</summary>
        public static string SetOf(string field) => field.StartsWith("KSI_AM_") ? OpsSet : DescSet;

        /// <summary>The fields read and shown per part (filled or not).</summary>
        public static readonly string[] Shown = { EfCode, EfDesc, SsCode, SsDesc, PrCode, PrDesc, DataClassCode, DataClassDesc, Boq, Nrm, Engineering, Procurement, Construction, Handover, InterfaceTag, WbsCode };

        /// <summary>
        /// The fields a shop drawing must have filled (EIR Appendix S at SDR). Left empty by decision: asset fields, Procurement,
        /// Handover; not required until you say what they hold: Data Classification, Interface Tag (new in the 9 Sep template).
        /// </summary>
        public static readonly string[] Required = { EfCode, EfDesc, SsCode, SsDesc, PrCode, PrDesc, Boq, Nrm, Engineering, Construction };
    }

    /// <summary>One BOQ pay item, remembered with its CESMM reference and text so a renumbered BOQ can be followed.</summary>
    internal sealed class BoqItem
    {
        public string Item { get; set; }
        public string Description { get; set; }
        public string Cesmm { get; set; }
        public string Unit { get; set; }
        public override string ToString() => $"{Item} {Description}";
    }

    /// <summary>The rule of one part type: what its property sets get. Kept in the drawing as JSON.</summary>
    internal sealed class PsetRule
    {
        public string Key { get; set; }               // "pipe | MV 5X3 WAY DUCT BANK TYPE-1"
        public string Ef { get; set; } = "";
        public string Ss { get; set; } = "";
        public string Pr { get; set; } = "";
        public List<BoqItem> BoqInside { get; set; } = new List<BoqItem>();
        public List<BoqItem> BoqOutside { get; set; } = new List<BoqItem>();
        public string Nrm { get; set; } = "";
        public string Engineering { get; set; } = "";
    }

    /// <summary>Everything the tool keeps in a drawing: the files it reads and the rules.</summary>
    internal sealed class PsetSettings
    {
        public string TemplatePath { get; set; } = "";
        public string BoqPath { get; set; } = "";
        public string ProgrammePath { get; set; } = "";
        public string UniclassFolder { get; set; } = "";
        public string BoundaryPath { get; set; } = "";
        public string BoundaryLayer { get; set; } = "";
        public string EngineeringArea { get; set; } = "";      // e.g. "Center Airside": the engineering packages of this drawing
        public List<string> Networks { get; set; } = new List<string>();   // the networks this drawing fills (ours)
        public List<string> DeleteSets { get; set; } = new List<string>(); // old definitions to delete (CHE_*)
        public List<PsetRule> Rules { get; set; } = new List<PsetRule>();
        /// <summary>The drawing with the taxiway centreline alignments (KSIA-NCR_ALIGNMENTS.dwg).</summary>
        public string AlignmentsPath { get; set; } = "";
        /// <summary>Programme taxiway name -> alignment and station shift, learned from parts you assigned by hand.</summary>
        public List<TaxiwayKey> Keys { get; set; } = new List<TaxiwayKey>();
        /// <summary>The farthest a part may be from its taxiway's alignment to be placed automatically (m).</summary>
        public double MaxOffset { get; set; } = 150;

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = false };
        public string Write() => JsonSerializer.Serialize(this, Options);
        public static PsetSettings Read(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new PsetSettings();
            try { return JsonSerializer.Deserialize<PsetSettings>(json) ?? new PsetSettings(); }
            catch (JsonException) { return new PsetSettings(); }
        }

        public PsetRule RuleFor(string key) => Rules.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A programme activity: its ID, name and WBS path ("Construction > North > ... > Duct bank").</summary>
    internal sealed class Activity
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Wbs { get; set; }
        /// <summary>The WBS without its last level: the segment a construction activity belongs to.</summary>
        public string Segment => Wbs.Contains(" > ") ? Wbs.Substring(0, Wbs.LastIndexOf(" > ", StringComparison.Ordinal)) : Wbs;
        public string Group => Wbs.Contains(" > ") ? Wbs.Substring(Wbs.LastIndexOf(" > ", StringComparison.Ordinal) + 3) : "";
        public override string ToString() => $"{Id}  {Name}";
    }

    internal static class PsetLogic
    {
        // =====================================================================================
        // BOQ
        // =====================================================================================

        private static readonly Regex ItemNo = new Regex(@"^\d+(\.\d+){2,}$", RegexOptions.CultureInvariant);

        /// <summary>The pay items of a BOQ workbook: rows whose cell is an item number (6.2.13), then description, CESMM ref, unit.</summary>
        public static List<BoqItem> ParseBoq(IEnumerable<string[]> rows)
        {
            var items = new List<BoqItem>();
            var seen = new HashSet<string>();
            foreach (string[] r in rows)
            {
                int i = Array.FindIndex(r, c => ItemNo.IsMatch((c ?? "").Trim()));
                if (i < 0) continue;
                List<string> after = r.Skip(i + 1).Select(c => (c ?? "").Trim()).ToList();
                string desc = after.ElementAtOrDefault(0) ?? "";
                if (desc.Length == 0) continue;
                string item = r[i].Trim();
                if (!seen.Add(item)) continue;
                items.Add(new BoqItem { Item = item, Description = Clean(desc), Cesmm = after.ElementAtOrDefault(1) ?? "", Unit = after.ElementAtOrDefault(2) ?? "" });
            }
            return items;
        }

        private static string Clean(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();

        /// <summary>
        /// Where a remembered item is in a new BOQ: the same CESMM ref and text (renumbered or not), else the same number with
        /// the same text, else nothing (removed or changed: the user decides).
        /// </summary>
        public static (BoqItem now, string change) Follow(BoqItem old, IList<BoqItem> boq)
        {
            // The CESMM ref is checked first: a duct item and its bed-and-surround twin share their text (review finding 2026-11-25).
            BoqItem exact = boq.FirstOrDefault(b => b.Item == old.Item && b.Cesmm == old.Cesmm && Same(b.Description, old.Description));
            if (exact != null) return (exact, null);
            BoqItem moved = boq.FirstOrDefault(b => Same(b.Description, old.Description) && b.Cesmm == old.Cesmm);
            if (moved != null) return (moved, $"{old.Item} renumbered to {moved.Item}");
            BoqItem same = boq.FirstOrDefault(b => b.Item == old.Item && Same(b.Description, old.Description));
            if (same != null) return (same, $"{old.Item}: CESMM ref {old.Cesmm} -> {same.Cesmm}");
            moved = boq.Count(b => Same(b.Description, old.Description)) == 1 ? boq.First(b => Same(b.Description, old.Description)) : null;
            if (moved != null) return (moved, $"{old.Item} renumbered to {moved.Item}");
            BoqItem byNo = boq.FirstOrDefault(b => b.Item == old.Item);
            if (byNo != null) return (null, $"{old.Item} text changed to \"{Short(byNo.Description)}\": check it");
            return (null, $"{old.Item} is not in the new BOQ");
        }

        private static bool Same(string a, string b) => string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
        private static string Short(string s) => s.Length > 70 ? s.Substring(0, 70) + "..." : s;

        /// <summary>
        /// The BOQ items a part type is paid under, guessed from its description: system (MV / LV), duct bank type number and
        /// ways (5x3 = 15-way), manhole type and loading. Duct banks get the duct item and the concrete bed and surround item;
        /// inside and outside the NCRD plot are told apart; provisional and HDD items only when the description says so.
        /// </summary>
        public static (List<BoqItem> inside, List<BoqItem> outside) SuggestBoq(string key, IList<BoqItem> boq)
        {
            string k = (key ?? "").ToUpperInvariant();
            bool structure = k.StartsWith("STRUCTURE");
            string system = Regex.IsMatch(k, @"\bLV\b|LOW VOLTAGE") ? "LV" : Regex.IsMatch(k, @"\bMV\b|MEDIUM VOLTAGE") ? "MV" : null;
            Match t = Regex.Match(k, @"TYPE[\s\-]*0*(\d)\b|\bT0*(\d)\b");
            string type = t.Success ? (t.Groups[1].Success ? t.Groups[1].Value : t.Groups[2].Value) : null;
            Match w = Regex.Match(k, @"(\d+)\s*X\s*(\d+)");
            int ways = w.Success ? int.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture) * int.Parse(w.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            bool hdd = k.Contains("HDD");
            bool provisional = k.Contains("PROVISIONAL") || k.Contains("EXISTING PACKAGE");
            string loading = k.Contains("AIR") ? "AIRCRAFT" : k.Contains("VEHIC") ? "VEHICULAR" : null;
            if (system == null || type == null) return (new List<BoqItem>(), new List<BoqItem>());

            IEnumerable<BoqItem> hits = boq.Where(b =>
            {
                string d = b.Description.ToUpperInvariant();
                if (d.Contains("PROVISIONAL") != provisional) return false;
                if (structure)
                {
                    if (!d.Contains("MANHOLE")) return false;
                    if (!Regex.IsMatch(d, $@"TYPE[\s\-]*0*{type}\b")) return false;
                    if (system == "LV" ? !d.StartsWith("LV") : !Regex.IsMatch(d, @"\bMV\b|5X3 DUCT|TYPE-0")) return false;
                    return loading == null || d.Contains(loading);
                }
                if (d.Contains("MANHOLE") || !d.Contains("DUCT BANK")) return false;
                if (!Regex.IsMatch(d, $@"\b{system}\b")) return false;
                if (!Regex.IsMatch(d, $@"\bTYPE\s*{type}\b")) return false;
                if (ways > 0 && !Regex.IsMatch(d, $@"\b{ways}[\s\-]*WAY")) return false;
                return d.Contains("HDD") == hdd;
            }).ToList();
            var inside = hits.Where(b => !b.Description.ToUpperInvariant().Contains("OUTSIDE")).ToList();
            var outside = hits.Where(b => b.Description.ToUpperInvariant().Contains("OUTSIDE")).ToList();
            // A type the BOQ does not split by boundary is paid the same outside.
            if (outside.Count == 0) outside = inside.ToList();
            return (inside, outside);
        }

        /// <summary>The value written to the BOQ field: the items joined by "; " (one field in the client's schema).</summary>
        public static string BoqValue(IEnumerable<BoqItem> items) => string.Join("; ", items.Select(b => b.Item));

        // =====================================================================================
        // Programme (Primavera export to Excel: indented WBS rows, then activity rows)
        // =====================================================================================

        private static readonly Regex Number = new Regex(@"^-?\d+(\.\d+)?$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Activities with their WBS: a row whose second cell is a number (a duration) is a WBS level, indented two spaces per
        /// level; a row whose second cell is text is an activity (ID, name) under the last levels.
        /// </summary>
        public static List<Activity> ParseProgramme(IEnumerable<string[]> rows)
        {
            var list = new List<Activity>();
            var path = new List<(int indent, string name)>();
            int col = -1;   // the "Activity ID" column (B in the BL3.01 export: column A is empty)
            foreach (string[] r in rows)
            {
                if (col < 0) { col = Array.FindIndex(r, c => (c ?? "").Trim().Equals("Activity ID", StringComparison.OrdinalIgnoreCase)); continue; }
                string a = r.ElementAtOrDefault(col) ?? "", b = (r.ElementAtOrDefault(col + 1) ?? "").Trim();
                if (a.Trim().Length == 0) continue;
                int indent = a.Length - a.TrimStart(' ').Length;
                string name = a.Trim();
                if (b.Length == 0 || Number.IsMatch(b))
                {
                    while (path.Count > 0 && path[path.Count - 1].indent >= indent) path.RemoveAt(path.Count - 1);
                    path.Add((indent, Clean(name)));
                    continue;
                }
                // The top level (the project) is left out of the path.
                IEnumerable<string> levels = path.Where(p => p.indent < indent).Skip(1).Select(p => p.name);
                list.Add(new Activity { Id = name, Name = Clean(b), Wbs = string.Join(" > ", levels) });
            }
            return list;
        }

        /// <summary>The construction segments (WBS without the work group), in programme order, each with its activities.</summary>
        public static List<(string segment, List<Activity> activities)> Segments(IEnumerable<Activity> activities) =>
            activities.Where(a => a.Wbs.StartsWith("Construction", StringComparison.OrdinalIgnoreCase))
                      .GroupBy(a => a.Segment).Select(g => (g.Key, g.ToList())).ToList();

        /// <summary>
        /// The activities of a segment a part takes by default: a structure its manhole steps and the shared finishes; a pipe
        /// its duct bank steps and the shared finishes. Cable installation is left out (no cables in the model).
        /// </summary>
        public static bool TakesByDefault(Activity a, bool structure)
        {
            string g = a.Group.ToUpperInvariant(), n = a.Name.ToUpperInvariant();
            if (g.Contains("CABLE") || n.Contains("CABLE PULLING") || n.StartsWith("INSTALLATION OF CABLE")) return false;
            // The shared finishes: each takes the steps that name it ("Waterproofing of Manholes & duct banks" both, "Cover
            // installation of Manholes" the manholes only).
            if (g.Contains("BACKFILL") || g.Contains("FINISH")) return structure ? n.Contains("MANHOLE") : n.Contains("DUCT");
            return structure ? g.Contains("MANHOLE") || n.Contains("MANHOLE") : g.Contains("DUCT") || n.Contains("DUCT") || n.Contains("CONDUIT");
        }

        /// <summary>IDs written in one field, in order, without repeats.</summary>
        public static string JoinIds(IEnumerable<string> ids) => string.Join("; ", ids.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).Distinct());
        public static List<string> SplitIds(string value) =>
            (value ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

        /// <summary>
        /// The engineering submission a part type belongs to: in the drawing's area, the "Submission of" activity of its system
        /// (Medium Voltage, Low Voltage, ICT) whose name best fits the part (manholes: manhole of the same loading; ducts: trench).
        /// </summary>
        public static Activity SuggestEngineering(string key, string area, IEnumerable<Activity> activities)
        {
            string k = (key ?? "").ToUpperInvariant();
            bool structure = k.StartsWith("STRUCTURE");
            string system = Regex.IsMatch(k, @"\bLV\b|LOW VOLTAGE") ? "LOW VOLTAGE" : Regex.IsMatch(k, @"\bMV\b|MEDIUM VOLTAGE") ? "MEDIUM VOLTAGE" : Regex.IsMatch(k, @"\bICT\b|\bIC-") ? "ICT" : null;
            if (system == null) return null;
            string areaKey = Regex.Replace((area ?? "").ToUpperInvariant(), @"\s+", " ").Trim();
            var pool = activities.Where(a => a.Name.StartsWith("Submission of", StringComparison.OrdinalIgnoreCase)
                                          && a.Name.ToUpperInvariant().Contains(system)
                                          && (areaKey.Length == 0 || Regex.Replace(a.Wbs.ToUpperInvariant(), @"\s+", " ").Contains(areaKey))).ToList();
            string loading = k.Contains("AIR") ? "AIRCRAFT" : k.Contains("VEHIC") ? "VEHICULAR" : null;
            Activity pick = structure
                ? pool.FirstOrDefault(a => a.Name.ToUpperInvariant().Contains("MANHOLE") && (loading == null || a.Name.ToUpperInvariant().Contains(loading)))
                  ?? pool.FirstOrDefault(a => a.Name.ToUpperInvariant().Contains("MANHOLE"))
                : (k.Contains("HDD") ? pool.FirstOrDefault(a => a.Name.ToUpperInvariant().Contains("HDD")) : null)
                  ?? pool.FirstOrDefault(a => a.Name.ToUpperInvariant().Contains("TRENCH"));
            return pick ?? pool.FirstOrDefault(a => a.Name.ToUpperInvariant().Contains("OVERALL PLAN"));
        }

        // =====================================================================================
        // Uniclass
        // =====================================================================================

        private static readonly Regex UniCode = new Regex(@"^(EF|Ss|Pr|Ac|Co|En|SL|Zz|PM|FI|Ma|PC|RK|Ro|TE)(_\d{2})+$", RegexOptions.CultureInvariant);

        /// <summary>Code -> title from a Uniclass table sheet (Code in the first column, Title in the column headed "Title").</summary>
        public static Dictionary<string, string> ParseUniclass(IEnumerable<string[]> rows)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int title = -1;
            foreach (string[] r in rows)
            {
                if (title < 0) { title = Array.FindIndex(r, c => string.Equals((c ?? "").Trim(), "Title", StringComparison.OrdinalIgnoreCase)); continue; }
                string code = (r.ElementAtOrDefault(0) ?? "").Trim();
                if (UniCode.IsMatch(code) && title < r.Length) d[code] = Clean(r[title]);
            }
            return d;
        }

        private static readonly Regex LayerSs = new Regex(@"-(Ss(?:_\d{2})+)-", RegexOptions.CultureInvariant);

        /// <summary>The Ss code in a KSIA layer name (E-Ss_70_30_50-M-MvDss -> Ss_70_30_50); null when it has none.</summary>
        public static string SsFromLayer(string layer)
        {
            Match m = LayerSs.Match(layer ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>The EF code of an Ss code: the longest EF code with the same numbers that the EF table has (Ss_70_30_50 -> EF_70_30_50).</summary>
        public static string EfFromSs(string ss, IReadOnlyDictionary<string, string> ef)
        {
            if (string.IsNullOrEmpty(ss) || !ss.StartsWith("Ss_")) return null;
            string[] parts = ss.Substring(3).Split('_');
            for (int n = Math.Min(parts.Length, 3); n >= 1; n--)
            {
                string code = "EF_" + string.Join("_", parts.Take(n));
                if (ef == null || ef.ContainsKey(code)) return code;
            }
            return null;
        }

        /// <summary>The Pr code of a part type, for the dry-utility parts this tool knows (duct banks, ducts, cable chambers).</summary>
        public static string SuggestPr(string key)
        {
            string k = (key ?? "").ToUpperInvariant();
            if (k.StartsWith("STRUCTURE")) return k.Contains("MANHOLE") || k.Contains("CHAMBER") || k.Contains("PIT") || k.Contains("HANDHOLE") ? "Pr_65_70_11_21" : null;
            if (k.Contains("DUCT BANK") || k.Contains("DUCTBANK") || Regex.IsMatch(k, @"\d\s*X\s*\d")) return "Pr_65_70_11_25";
            if (k.Contains("CONDUIT") || k.Contains("DUCT") || (k.Contains("UPVC") && (k.Contains("SS_70") || k.Contains("SS_75")))) return "Pr_65_70_11_62";   // uPVC pipes of a cable network are its conduits
            return null;
        }

        /// <summary>NRM1 element by system (your rule 2026-11-25): electricity 8.7.2, telecommunications 8.7.6.</summary>
        public static string SuggestNrm(string ss)
        {
            if (string.IsNullOrEmpty(ss)) return null;
            if (ss.StartsWith("Ss_70")) return "8.7.2";
            if (ss.StartsWith("Ss_75")) return "8.7.6";
            return null;
        }

        // =====================================================================================
        // Plot boundary
        // =====================================================================================

        /// <summary>True when (x, y) is inside the closed outline (even-odd rule).</summary>
        public static bool Inside(IList<(double x, double y)> poly, double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                (double xi, double yi) = poly[i]; (double xj, double yj) = poly[j];
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
            }
            return inside;
        }
    }
}
