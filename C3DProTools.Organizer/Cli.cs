using System.Text;

namespace C3DProTools.Organizer;

/// <summary>
/// The organizer without its window, for background tests and scripts. Writes a plain-text answer to --out.
///   --plan    [--root R] [--setup S]   what a build would contain
///   --updates [--root R]               newer copies and new models in the download folders
///   --inside  [--root R]               read the inside of changed models in Navisworks
///   --build   [--root R] [--setup S]   build an NWF into R\Builds
///   --results --nwf N [--root R]       step 4 for a saved NWF
/// </summary>
public static class Cli
{
    public static int Run(string[] args)
    {
        string Arg(string name, string fallback = "") { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback; }
        var settings = AppSettings.Load();
        string outPath = Arg("--out", Path.Combine(AppContext.BaseDirectory, "organizer-cli.txt"));
        var text = new StringBuilder();
        int code = 0;
        try
        {
            var p = Project.Open(Arg("--root", settings.ProjectRoot));
            var setup = p.State.Setup(Arg("--setup", p.State.LastSetup));
            text.AppendLine("Clash folder: " + p.Root);
            text.AppendLine("Models in register: " + p.State.Models.Count + " (" + p.State.Models.Count(m => m.Use) + " used), on disk " + p.OnDisk.Count);
            if (p.Matrix == null) text.AppendLine("MATRIX ERROR: " + p.MatrixError);
            Navis Need() => Navis.Find(settings) ?? throw new InvalidOperationException("The Navisworks helper (ClashMatrix.Automation.exe with C3DProTools.Navis.dll) was not found.");
            void Progress(string s) { try { File.WriteAllText(outPath + ".progress", s); } catch (IOException) { } }
            switch (args[0])
            {
                case "--plan": Describe(text, p.Plan(setup)); break;
                case "--updates":
                    var scan = p.FindUpdates(settings);
                    text.AppendLine("Newer copies: " + scan.Updates.Count + ", same content skipped: " + scan.SameContent + ", missing: " + scan.Missing.Count);
                    foreach (var u in scan.Updates) text.AppendLine("  UPDATE " + u.Model.Path + " " + u.Current.ModifiedUtc.ToLocalTime().ToString("d MMM") + " -> " + u.Newer.ModifiedUtc.ToLocalTime().ToString("d MMM") + (u.Newer.OnlineOnly ? " (online only)" : "") + "  from " + u.Newer.Path);
                    text.AppendLine("New models: " + scan.New.Count);
                    foreach (var n in scan.New) text.AppendLine("  NEW " + Path.GetFileName(n.File.Path) + " | " + (n.Network.Length > 0 ? n.Network : "?") + " | " + Areas.Letters(n.Areas) + " | " + n.Folder + (n.Note.Length > 0 ? " | " + n.Note : "") + "  from " + n.File.Path);
                    break;
                case "--update":
                    // Every newer copy found, as the window's Update button (tests: on a copy of the clash folder).
                    var found = p.FindUpdates(settings);
                    var o = Updates.ApplyAll(p.Root, p.State, found.Updates, DateTime.Now, Inventory.SameContent, Progress, p.Save);
                    text.AppendLine("Updated " + o.Updated + ", same content after download " + o.Same + ", failed " + o.Failed.Count);
                    foreach (string f in o.Failed) text.AppendLine("  FAILED " + f);
                    foreach (var u in found.Updates) text.AppendLine("  " + (u.Newer.OnlineOnly ? "cloud " : "local ") + u.Model.Path);
                    break;
                case "--inside":
                    int read = Operations.ReadInsides(p, Need(), Progress, CancellationToken.None).GetAwaiter().GetResult();
                    text.AppendLine("Models read inside: " + read + "; facts kept: " + p.State.Facts.Count);
                    Describe(text, p.Plan(setup));
                    break;
                case "--build":
                    var outcome = Operations.Build(p, Need(), setup, Progress, CancellationToken.None).GetAwaiter().GetResult();
                    Describe(text, outcome.Plan);
                    text.AppendLine("NWF: " + outcome.Nwf);
                    text.AppendLine("Built: ok=" + outcome.Report.Ok + " models=" + outcome.Report.Models + " sets=" + outcome.Report.Sets + " tests=" + outcome.Report.Tests);
                    if (outcome.Report.Error.Length > 0) text.AppendLine("ERROR: " + outcome.Report.Error);
                    foreach (string e in outcome.Report.EmptyTests) text.AppendLine("  EMPTY TEST " + e);
                    foreach (string e in outcome.Report.EmptySets) text.AppendLine("  EMPTY SET " + e);
                    code = outcome.Report.Ok ? 0 : 1;
                    break;
                case "--results":
                    var (report, check) = Operations.Results(p, Need(), Arg("--nwf"), Progress, CancellationToken.None).GetAwaiter().GetResult();
                    if (check == null) { text.AppendLine("ERROR: " + report.Error); code = 1; break; }
                    text.AppendLine("Tests: " + check.Tests + ", not run on today's models: " + check.NotRun.Count + " (never " + check.NotRun.Count(n => n.Never) + ")");
                    text.AppendLine("Matrix tests not made: " + check.NotMade.Count);
                    text.AppendLine("Models in no test: " + check.InNoTest.Count + " (" + string.Join(", ", check.InNoTest) + "); look only: " + check.LookOnly.Count);
                    text.AppendLine("Clashes not reviewed: " + check.Unreviewed + " in " + check.TestsWithUnreviewed + " tests");
                    foreach (var r in check.Review) text.AppendLine("  " + r.Network + ": new " + r.New + ", active " + r.Active + " (" + r.Tests + " tests)");
                    foreach (var n in check.NotRun.Take(15)) text.AppendLine("  NOT RUN " + n.Name + " | " + n.Why);
                    break;
                default: throw new ArgumentException("Unknown option " + args[0]);
            }
        }
        catch (Exception ex) { text.AppendLine("FAILED: " + ex); code = 1; }
        File.WriteAllText(outPath, text.ToString());
        return code;
    }

    static void Describe(StringBuilder text, BuildPlan plan)
    {
        var made = plan.InNwf.ToList();
        text.AppendLine("Setup: " + plan.Setup.Name + " | areas " + string.Join(",", plan.Setup.Areas) + " | models " + plan.Setup.Models);
        text.AppendLine("Matrix tests: " + plan.Tests.Count + ", in NWF: " + made.Count + ", not made: " + plan.NotMade.Count() + ", off: " + plan.Tests.Count(t => t.Off));
        text.AppendLine("  hard " + made.Count(t => !t.Clearance) + ", clearance " + made.Count(t => t.Clearance) + ", latest " + made.Count(t => !t.Ifc) + ", IFC " + made.Count(t => t.Ifc));
        foreach (string a in Areas.All) text.AppendLine("  " + a + ": " + made.Count(t => t.Area == a));
        text.AppendLine("Models loaded: " + plan.Models.Count + ", HIDE " + plan.Hide.Count + ", Transparant " + plan.Transparent.Count + ", sets " + plan.Sets.Count);
        foreach (var g in plan.NotMade.GroupBy(t => t.Missing.Substring(0, t.Missing.LastIndexOf(" in ", StringComparison.Ordinal))).OrderByDescending(g => g.Count()))
            text.AppendLine("  NOT MADE " + g.Count() + ": " + g.Key + " (" + string.Join(",", g.Select(t => t.Area).Distinct()) + ")");
        foreach (var row in plan.Coverage)
            text.AppendLine("  GRID " + row.Name + ": " + string.Join(" | ", row.Latest.Select(kv => kv.Key[0] + "=" + kv.Value.Count + (row.Ifc[kv.Key].SequenceEqual(kv.Value) ? "" : "/ifc" + row.Ifc[kv.Key].Count))));
    }
}
