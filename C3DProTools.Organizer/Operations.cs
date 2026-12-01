using C3DProTools.Organizer.Protocol;

namespace C3DProTools.Organizer;

/// <summary>The organizer's jobs without a window: the window and the command line both call these.</summary>
public static class Operations
{
    public sealed class BuildOutcome
    {
        public string Nwf { get; set; } = "";
        public Report Report { get; set; } = new();
        public BuildPlan Plan { get; set; } = new();
    }

    /// <summary>Reads the inside of every model that changed since last time (source files and layers), and keeps it.</summary>
    public static async Task<int> ReadInsides(Project p, Navis navis, Action<string>? progress, CancellationToken cancel)
    {
        var todo = p.FactsToRead().Where(f => !f.OnlineOnly).Select(f => f.Path).ToList();
        if (todo.Count == 0) return 0;
        var profiles = await navis.Inside(todo, progress, cancel);
        p.StoreFacts(profiles); p.Save();
        return profiles.Count(x => x.Error.Length == 0);
    }

    public static BuildRequest Request(Project p, BuildPlan plan, string nwf)
    {
        string Full(string rel) => ProjectPaths.Full(rel, p.Root);
        var req = new BuildRequest { Output = nwf, Models = plan.Models.Select(Full).ToList() };
        var used = new HashSet<string>(plan.InNwf.SelectMany(t => t.SetsA.Concat(t.SetsB)));
        foreach (var s in plan.Sets.Where(s => !s.Folder.StartsWith("99 ", StringComparison.Ordinal) || used.Contains(s.Id)))
            req.Sets.Add(new SetSpec { Id = s.Id, Folder = s.Folder, Name = s.Name, Property = s.Property, Patterns = s.Patterns, Models = s.Models.Select(Full).ToList() });
        foreach (var t in plan.InNwf.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            req.Tests.Add(new TestSpec { Name = t.Name, Clearance = t.Clearance, ValueMm = t.ValueMm, SetsA = t.SetsA, SetsB = t.SetsB });
        return req;
    }

    /// <summary>A new NWF in the Builds folder from a setup, checked after reopening; its manifest is written beside it.</summary>
    public static async Task<BuildOutcome> Build(Project p, Navis navis, Setup setup, Action<string>? progress, CancellationToken cancel)
    {
        var plan = p.Plan(setup);
        string nwf = p.NewBuildPath(setup, DateTime.Now);
        Directory.CreateDirectory(Path.GetDirectoryName(nwf)!);
        var report = await navis.Build(Request(p, plan, nwf), progress, cancel);
        if (File.Exists(nwf))
            new BuildManifest { Setup = setup, BuiltUtc = DateTime.UtcNow, MatrixPath = p.MatrixPath, Models = plan.Models, Tests = plan.Tests }.Save(nwf);
        return new BuildOutcome { Nwf = nwf, Report = report, Plan = plan };
    }

    public static async Task<(Report Report, ResultsCheck? Check)> Results(Project p, Navis navis, string nwf, Action<string>? progress, CancellationToken cancel)
    {
        var report = await navis.Results(nwf, progress, cancel);
        if (!report.Ok) return (report, null);
        // Dates read now from the files the NWF loads (review finding: a cached list misses an update made meanwhile).
        var byName = report.ModelFiles.Where(File.Exists).GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(f => File.GetLastWriteTimeUtc(f)), StringComparer.OrdinalIgnoreCase);
        var lookOnly = p.State.Models.Where(m => m.Hide || m.Transparent).Select(m => Path.GetFileName(m.Path)).ToList();
        return (report, ResultsCheck.Make(report, BuildManifest.Load(nwf), f => byName.TryGetValue(f, out var d) ? d : null, lookOnly));
    }
}
