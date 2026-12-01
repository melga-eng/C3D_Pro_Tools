using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using C3DProTools.Navis.ClashMatrix;
using C3DProTools.Shared;

namespace C3DProTools.Organizer;

/// <summary>One clash test as it will be in the NWF, or why it cannot be made.</summary>
public sealed class PlannedTest
{
    public string MatrixId { get; set; } = "";
    public string Network { get; set; } = "";
    public string Partner { get; set; } = "";
    public string Name { get; set; } = "";
    public string Area { get; set; } = "";
    public bool Ifc { get; set; }
    public bool Clearance { get; set; }
    public double ValueMm { get; set; }
    /// <summary>The clearance was changed in the setup (the matrix value is <see cref="MatrixValueMm"/>).</summary>
    public bool Changed { get; set; }
    public double MatrixValueMm { get; set; }
    public string Priority { get; set; } = "";
    public List<string> SetsA { get; set; } = new();
    public List<string> SetsB { get; set; } = new();
    public List<string> ModelsA { get; set; } = new();
    public List<string> ModelsB { get; set; } = new();
    /// <summary>"" when both sides have models, else what is missing, in plain words.</summary>
    public string Missing { get; set; } = "";
    /// <summary>Turned off in the setup.</summary>
    public bool Off { get; set; }
    public bool InNwf => Missing.Length == 0 && !Off;
    /// <summary>A clearance test added in the setup to a hard-only pair.</summary>
    public bool Added { get; set; }
    /// <summary>Wet, Dry or Other: the partner's kind.</summary>
    public string Kind => PartnerKind.Of(Partner);
    public string Key => PlanKey(MatrixId, Area, Ifc);
    public static string PlanKey(string id, string area, bool ifc) => id + "|" + area + "|" + (ifc ? "IFC" : "Latest");
}

/// <summary>A selection set: a matrix search set, looked for only inside the listed models.</summary>
public sealed class PlannedSet
{
    public string Id { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>SRC, LAYER, NAME (a matrix search), or FILES (whole models).</summary>
    public string Property { get; set; } = "SRC";
    public string Patterns { get; set; } = "";
    /// <summary>Relative paths of the models the search looks in. Empty with SRC/LAYER/NAME = every model.</summary>
    public List<string> Models { get; set; } = new();
}

/// <summary>Which models a network or partner has in each area (the Check screen's grid).</summary>
public sealed class CoverageRow
{
    public string Name { get; set; } = "";
    public bool Network { get; set; }
    public Dictionary<string, List<string>> Latest { get; } = new();
    public Dictionary<string, List<string>> Ifc { get; } = new();
}

public sealed class BuildPlan
{
    public Setup Setup { get; set; } = new();
    public List<PlannedTest> Tests { get; } = new();
    public List<PlannedSet> Sets { get; } = new();
    /// <summary>Every model the NWF loads (relative paths).</summary>
    public List<string> Models { get; } = new();
    public List<string> Hide { get; } = new();
    public List<string> Transparent { get; } = new();
    public List<CoverageRow> Coverage { get; } = new();
    public IEnumerable<PlannedTest> InNwf => Tests.Where(t => t.InNwf);
    public IEnumerable<PlannedTest> NotMade => Tests.Where(t => t.Missing.Length > 0);
}

public static class Planner
{
    /// <summary>
    /// The models used for one area: the ones in use for that area, not left out of the setup, with your rule for shop
    /// drawings and IFC: for Latest an FCC model replaces the JCB model of the same deliverable in that area, for IFC the JCB
    /// model replaces the FCC one. A model for all areas fills an area that has no model of its own (it simply covers it).
    /// </summary>
    public static List<ModelEntry> Scope(ProjectState state, string area, bool ifc, ICollection<string>? off = null)
    {
        var used = state.Models.Where(m => m.Use && m.Areas.Contains(area) && (off == null || !off.Contains(m.Path, StringComparer.OrdinalIgnoreCase))).ToList();
        string keep = ifc ? "JCB" : "FCC", drop = ifc ? "FCC" : "JCB";
        var preferred = new HashSet<string>(used.Where(m => Docs.Issuer(m.Path) == keep).Select(m => state.Component(m.Path)).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        return used.Where(m => !(Docs.Issuer(m.Path) == drop && state.Component(m.Path) is string c && preferred.Contains(c))).ToList();
    }

    /// <summary>Whether a matrix search set finds anything in a model: by the file name, and by what Navisworks found inside it.</summary>
    public static bool Matches(MatrixSet set, string path, ModelFacts? facts)
    {
        var p = SearchPatterns.Parse(set.Patterns);
        string name = Path.GetFileName(path);
        bool Has(IEnumerable<string> values, string s) => values.Any(v => v.Contains(s, StringComparison.OrdinalIgnoreCase));
        return set.Property switch
        {
            "SRC" => p.Includes.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase) || (facts != null && Has(facts.Sources, s))),
            "LAYER" => facts != null && p.Includes.Any(s => Has(facts.Layers, s)),
            _ => false,
        };
    }

    /// <summary>The network or partner (as the matrix names it) a model file belongs to, "" when no search set finds it.</summary>
    public static string NetworkOf(MatrixDefinition m, string path, ModelFacts? facts = null)
    {
        foreach (var n in m.Networks) if (Matches(m.Sets.First(s => s.Key == n.SetKey), path, facts)) return n.Label;
        foreach (var t in m.Targets) if (MatrixDefinition.Keys(t.SetKeys).Any(k => Matches(m.Sets.First(s => s.Key == k), path, facts))) return t.Name;
        foreach (var s in m.Sets) if (Matches(s, path, facts)) return MatrixDefinition.Stem(s.Name);
        return "";
    }

    public static BuildPlan Make(MatrixDefinition matrix, ProjectState state, Setup setup)
    {
        var plan = new BuildPlan { Setup = setup };
        var areas = Areas.All.Where(setup.Areas.Contains).ToList();
        var off = new HashSet<string>(setup.ModelsOff, StringComparer.OrdinalIgnoreCase);
        var sets = matrix.Sets.ToDictionary(s => s.Key);
        var scopes = new Dictionary<(string, bool), List<ModelEntry>>();
        foreach (string a in areas) { scopes[(a, false)] = Scope(state, a, false, off); scopes[(a, true)] = Scope(state, a, true, off); }

        // Which models each search set finds, per area and model choice.
        var found = new Dictionary<(string, string, bool), List<string>>();
        List<string> Found(string key, string area, bool ifc)
        {
            if (!found.TryGetValue((key, area, ifc), out var list))
                found[(key, area, ifc)] = list = scopes[(area, ifc)].Where(m => Matches(sets[key], m.Path, state.FactsOf(m.Path))).Select(m => m.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            return list;
        }

        var setIds = new Dictionary<string, PlannedSet>();
        string SetFor(string key, string area, bool ifc)
        {
            var models = Found(key, area, ifc);
            bool differs = ifc && !models.SequenceEqual(Found(key, area, false), StringComparer.OrdinalIgnoreCase);
            string id = key + "|" + area + (differs ? "|IFC" : "");
            if (!setIds.ContainsKey(id))
            {
                var s = sets[key];
                var planned = new PlannedSet { Id = id, Folder = "99 Test sides/" + area, Name = MatrixDefinition.Stem(s.Name) + (differs ? " [IFC]" : "") + " [" + area + "]", Property = s.Property, Patterns = s.Patterns, Models = models };
                setIds[id] = planned; plan.Sets.Add(planned);
            }
            return id;
        }

        bool latest = setup.Models != ModelsChoice.Ifc, ifcToo = setup.Models != ModelsChoice.Latest;
        var networks = setup.Networks.Count == 0 ? null : new HashSet<string>(setup.Networks);
        var generated = matrix.Generate();
        var matrixClearances = new HashSet<string>(generated.Where(g => g.Clearance).Select(g => g.Id));
        foreach (var t in generated.Where(t => networks == null || networks.Contains(t.Network)))
            foreach (string area in areas)
            {
                // added: a clearance test added in the setup to this hard-only pair (its value in mm).
                PlannedTest Make(bool ifc, double? added = null)
                {
                    bool clr = t.Clearance || added != null;
                    string id = added != null ? t.Id.Replace("|HARD|", "|CLR+|") : t.Id;
                    var p = new PlannedTest { MatrixId = id, Network = t.Network, Partner = t.Partner, Area = area, Ifc = ifc, Clearance = clr, Priority = t.Priority, MatrixValueMm = added != null ? 0 : t.ValueMm, ValueMm = added ?? t.ValueMm, Added = added != null, Changed = added != null };
                    // One test's own value first, then the value for all areas of the matrix test.
                    if (t.Clearance && (setup.Clearances.TryGetValue(p.Key, out double mm) || setup.Clearances.TryGetValue(t.Id, out mm)) && Math.Abs(mm - t.ValueMm) > 1e-9) { p.ValueMm = mm; p.Changed = true; }
                    string value = p.ValueMm.ToString("0.###", CultureInfo.InvariantCulture);
                    string name = t.Clearance ? Regex.Replace(t.Name, @"\[CLR [\d.,]+mm\]$", "[CLR " + value + "mm]") : added != null ? t.Name + " [CLR " + value + "mm]" : t.Name;
                    p.Name = name + (ifc ? " [IFC]" : "") + " [" + area + "]";
                    var a = t.SideA.Where(k => Found(k, area, ifc).Count > 0).ToList();
                    var b = t.SideB.Where(k => Found(k, area, ifc).Count > 0).ToList();
                    p.ModelsA = a.SelectMany(k => Found(k, area, ifc)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    p.ModelsB = b.SelectMany(k => Found(k, area, ifc)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (a.Count == 0) p.Missing = "No model for " + t.Network + " in " + area;
                    else if (b.Count == 0) p.Missing = "No model for " + t.Partner + " in " + area;
                    else { p.SetsA = a.Select(k => SetFor(k, area, ifc)).ToList(); p.SetsB = b.Select(k => SetFor(k, area, ifc)).ToList(); }
                    p.Off = setup.TestsOff.Contains(p.Key);
                    return p;
                }
                PlannedTest? first = null;
                var made = new List<PlannedTest>();
                if (latest) made.Add(first = Make(false));
                if (ifcToo)
                {
                    var copy = Make(true);
                    // With both, an [IFC] copy only where the IFC models differ from the latest ones.
                    if (first == null || !copy.ModelsA.SequenceEqual(first.ModelsA, StringComparer.OrdinalIgnoreCase) || !copy.ModelsB.SequenceEqual(first.ModelsB, StringComparer.OrdinalIgnoreCase))
                        made.Add(copy);
                }
                plan.Tests.AddRange(made);
                // Clearance tests you added to hard-only pairs (none where the matrix already has one).
                if (!t.Clearance && !matrixClearances.Contains(t.Id.Replace("|HARD|", "|CLR|")))
                    foreach (var hard in made)
                        if (setup.AddedClearances.TryGetValue(hard.Key, out double extra)) plan.Tests.Add(Make(hard.Ifc, extra));
            }

        // The models the NWF loads: every model in use for a chosen area (not only the ones in tests).
        foreach (var m in state.Models.Where(m => m.Use && !off.Contains(m.Path) && m.Areas.Intersect(areas).Any()).OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase))
            plan.Models.Add(m.Path);
        var usedLatest = new HashSet<string>(areas.SelectMany(a => scopes[(a, false)]).Select(m => m.Path), StringComparer.OrdinalIgnoreCase);
        foreach (string path in plan.Models)
        {
            var m = state.Model(path)!;
            // An IFC model the shop drawings replace in every chosen area is hidden, so you look at the latest.
            bool replaced = latest && !m.KeepVisible && Docs.Issuer(path) == "JCB" && !usedLatest.Contains(path);
            if (m.Hide || replaced) plan.Hide.Add(path);
            if (m.Transparent) plan.Transparent.Add(path);
        }

        // Handy sets at the top of the Sets window.
        plan.Sets.Insert(0, new PlannedSet { Id = "HIDE", Folder = "", Name = "HIDE", Property = "FILES", Models = plan.Hide.ToList() });
        plan.Sets.Insert(1, new PlannedSet { Id = "Transparant", Folder = "", Name = "Transparant", Property = "FILES", Models = plan.Transparent.ToList() });
        int at = 2;
        // Only sets that find something in the loaded models (an empty set in Navisworks is only noise).
        bool Finds(string key) => plan.Models.Any(path => Matches(sets[key], path, state.FactsOf(path)));
        foreach (var n in matrix.Networks.Where(n => Finds(n.SetKey)))
            plan.Sets.Insert(at++, new PlannedSet { Id = "NET|" + n.SetKey, Folder = "01 Networks", Name = n.Label, Property = sets[n.SetKey].Property, Patterns = sets[n.SetKey].Patterns });
        foreach (var t in matrix.Targets)
            foreach (string k in MatrixDefinition.Keys(t.SetKeys).Where(Finds))
                plan.Sets.Insert(at++, new PlannedSet { Id = "UTIL|" + k, Folder = "02 Utilities/" + t.Name, Name = MatrixDefinition.Stem(sets[k].Name), Property = sets[k].Property, Patterns = sets[k].Patterns });
        plan.Sets.Insert(at++, new PlannedSet { Id = "LATEST", Folder = "03 Latest - IFC", Name = "Latest (FCC)", Property = "FILES", Models = plan.Models.Where(p => Docs.Issuer(p) == "FCC").ToList() });
        plan.Sets.Insert(at++, new PlannedSet { Id = "IFC", Folder = "03 Latest - IFC", Name = "IFC (JCB)", Property = "FILES", Models = plan.Models.Where(p => Docs.Issuer(p) == "JCB").ToList() });
        foreach (string a in areas)
            plan.Sets.Insert(at++, new PlannedSet { Id = "AREA|" + a, Folder = "04 Areas", Name = a, Property = "FILES", Models = scopes[(a, false)].Select(m => m.Path).ToList() });
        plan.Sets.RemoveAll(s => s.Property == "FILES" && s.Models.Count == 0 && s.Id != "HIDE" && s.Id != "Transparant");

        // The grid: each network and partner, per area.
        foreach (var n in matrix.Networks)
        {
            var row = new CoverageRow { Name = n.Label, Network = true };
            foreach (string a in areas) { row.Latest[a] = Found(n.SetKey, a, false); row.Ifc[a] = Found(n.SetKey, a, true); }
            plan.Coverage.Add(row);
        }
        foreach (var t in matrix.Targets)
        {
            var row = new CoverageRow { Name = t.Name };
            foreach (string a in areas)
            {
                row.Latest[a] = MatrixDefinition.Keys(t.SetKeys).SelectMany(k => Found(k, a, false)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                row.Ifc[a] = MatrixDefinition.Keys(t.SetKeys).SelectMany(k => Found(k, a, true)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            plan.Coverage.Add(row);
        }
        return plan;
    }
}
