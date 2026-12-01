using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using C3DProTools.Organizer.Protocol;

namespace C3DProTools.Organizer;

/// <summary>Written beside each NWF the organizer builds (&lt;nwf&gt;.organizer.json): how it was made.</summary>
public sealed class BuildManifest
{
    public Setup Setup { get; set; } = new();
    public DateTime BuiltUtc { get; set; }
    public string MatrixPath { get; set; } = "";
    public List<string> Models { get; set; } = new();
    public List<PlannedTest> Tests { get; set; } = new();

    public static string PathFor(string nwf) => nwf + ".organizer.json";
    public void Save(string nwf) => File.WriteAllText(PathFor(nwf), JsonSerializer.Serialize(this, ProjectState.Json));
    public static BuildManifest? Load(string nwf) => File.Exists(PathFor(nwf)) ? JsonSerializer.Deserialize<BuildManifest>(File.ReadAllText(PathFor(nwf)), ProjectState.Json) : null;
}

public sealed class NotRunTest
{
    public string Name { get; set; } = "";
    /// <summary>"Never run", or "ICT … updated 29 Nov, run 28 Nov".</summary>
    public string Why { get; set; } = "";
    public bool Never { get; set; }
}

public sealed class NetworkReview
{
    public string Network { get; set; } = "";
    public int New { get; set; }
    public int Active { get; set; }
    public int Tests { get; set; }
    /// <summary>False for an NWF the organizer did not build: which matrix tests are missing is then unknown.</summary>
    public bool FromOrganizer { get; set; }
}

/// <summary>Step 4: what in an NWF is not done yet.</summary>
public sealed class ResultsCheck
{
    public List<NotRunTest> NotRun { get; } = new();
    public List<PlannedTest> NotMade { get; } = new();
    /// <summary>Model files no clash test looks at (file names).</summary>
    public List<string> InNoTest { get; } = new();
    /// <summary>Of those, the ones only there to look at (in HIDE or Transparant).</summary>
    public List<string> LookOnly { get; } = new();
    public List<NetworkReview> Review { get; } = new();
    public int Tests { get; set; }
    /// <summary>False for an NWF the organizer did not build: which matrix tests are missing is then unknown.</summary>
    public bool FromOrganizer { get; set; }
    public int Unreviewed => Review.Sum(r => r.New + r.Active);
    public int TestsWithUnreviewed { get; set; }

    /// <param name="modifiedUtc">When a model file (by file name) last changed on disk; null when unknown.</param>
    /// <param name="lookOnly">Models (file names) in the HIDE or Transparant set.</param>
    public static ResultsCheck Make(Report report, BuildManifest? manifest, Func<string, DateTime?> modifiedUtc, ICollection<string> lookOnly)
    {
        var check = new ResultsCheck { Tests = report.Results.Count };
        foreach (var r in report.Results.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (r.LastRunUtc == null) { check.NotRun.Add(new NotRunTest { Name = r.Name, Why = "Never run", Never = true }); continue; }
            var changed = r.ModelsA.Concat(r.ModelsB).Select(f => (File: f, When: modifiedUtc(f))).Where(x => x.When > r.LastRunUtc).OrderByDescending(x => x.When).FirstOrDefault();
            if (changed.File != null)
                check.NotRun.Add(new NotRunTest { Name = r.Name, Why = Docs.Short(changed.File) + " updated " + changed.When!.Value.ToLocalTime().ToString("d MMM HH:mm") + ", run " + r.LastRunUtc.Value.ToLocalTime().ToString("d MMM HH:mm") });
        }
        if (manifest != null)
        {
            check.FromOrganizer = true;
            check.NotMade.AddRange(manifest.Tests.Where(t => t.Missing.Length > 0));
            // A test the build made that is no longer in the NWF (deleted or renamed in Navisworks) is not done either.
            var present = new HashSet<string>(report.Results.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var t in manifest.Tests.Where(t => t.InNwf && !present.Contains(t.Name)))
                check.NotMade.Add(new PlannedTest { Name = t.Name, MatrixId = t.MatrixId, Network = t.Network, Partner = t.Partner, Area = t.Area, Ifc = t.Ifc, Clearance = t.Clearance, ValueMm = t.ValueMm, Missing = "No longer in the NWF (deleted or renamed after the build)" });
        }
        var used = new HashSet<string>(report.Results.SelectMany(r => r.ModelsA.Concat(r.ModelsB)), StringComparer.OrdinalIgnoreCase);
        foreach (string file in report.ModelFiles.Select(Path.GetFileName).OfType<string>().Where(f => !used.Contains(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            (lookOnly.Contains(file, StringComparer.OrdinalIgnoreCase) ? check.LookOnly : check.InNoTest).Add(file);
        foreach (var g in report.Results.GroupBy(r => Network(r.Name)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            check.Review.Add(new NetworkReview { Network = g.Key, New = g.Sum(r => r.New), Active = g.Sum(r => r.Active), Tests = g.Count() });
        check.TestsWithUnreviewed = report.Results.Count(r => r.New + r.Active > 0);
        return check;
    }

    /// <summary>"04 ICT" from "04 ICT | B_ICT vs DRY-MV [Central]".</summary>
    public static string Network(string test) { int i = test.IndexOf(" | ", StringComparison.Ordinal); return i > 0 ? test.Substring(0, i) : "Other"; }
}
