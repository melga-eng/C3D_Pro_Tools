using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace C3DProTools.Organizer;

/// <summary>
/// One-time start from the old NWC Organizer's decisions (%LOCALAPPDATA%\Pinnacle\NwcOrganizer), so nothing is decided
/// twice: each model's areas, whether it is used, HIDE / Transparant, where it was downloaded from, and the downloads left
/// out with their reasons. The old files are only read.
/// </summary>
public static class Import
{
    public static string OldFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pinnacle", "NwcOrganizer");

    sealed class OldAssignment { public string RelativePath { get; set; } = ""; public string StableId { get; set; } = ""; public string SourcePath { get; set; } = ""; public string Area { get; set; } = ""; }
    sealed class OldChoice { public string StableId { get; set; } = ""; public bool Include { get; set; } = true; public List<string> Areas { get; set; } = new(); public bool Hide { get; set; } public bool Transparent { get; set; } public bool KeepVisible { get; set; } }
    sealed class OldDecision { public string Key { get; set; } = ""; public string Folder { get; set; } = ""; public string Reason { get; set; } = ""; public DateTime Utc { get; set; } }
    sealed class OldSettings { public string MatrixWorkbookPath { get; set; } = ""; public string ManagedRoot { get; set; } = ""; public List<string> SourceRoots { get; set; } = new(); }

    static T? Read<T>(string folder, string name) where T : class
    {
        string path = Path.Combine(folder, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
    }

    public static (string Root, List<string> Sources, string Matrix)? OldSettingsOf(string folder)
    {
        var s = Read<OldSettings>(folder, "settings.json");
        return s == null ? null : (s.ManagedRoot, s.SourceRoots, s.MatrixWorkbookPath);
    }

    /// <summary>
    /// Builds the register from the old decisions for the models now in the clash folder. A model with no old decision is
    /// used, for the areas its folder names (all three when none).
    /// </summary>
    public static ProjectState From(string folder, string root, IEnumerable<FoundFile> managed)
    {
        var state = new ProjectState();
        var settings = Read<OldSettings>(folder, "settings.json");
        if (settings != null) state.MatrixPath = settings.MatrixWorkbookPath;
        var assignments = (Read<List<OldAssignment>>(folder, "assignments.json") ?? new()).ToDictionary(a => a.RelativePath, StringComparer.OrdinalIgnoreCase);
        var choices = (Read<List<OldChoice>>(folder, "coordination-choices.json") ?? new()).ToDictionary(c => c.StableId);
        foreach (var file in managed)
        {
            string rel = ProjectPaths.Relative(file.Path, root);
            var entry = new ModelEntry { Path = rel };
            if (assignments.TryGetValue(rel, out var a))
            {
                entry.Source = a.SourcePath ?? "";
                if (choices.TryGetValue(a.StableId, out var c))
                {
                    entry.Use = c.Include; entry.Areas = Areas.All.Where(c.Areas.Contains).ToList();
                    entry.Hide = c.Hide; entry.Transparent = c.Transparent; entry.KeepVisible = c.KeepVisible;
                }
            }
            if (entry.Areas.Count == 0) { var named = Docs.AreasInPath(rel); entry.Areas = named.Count > 0 ? named : new List<string>(Areas.All); }
            state.Models.Add(entry);
        }
        foreach (var d in Read<List<OldDecision>>(folder, "source-decisions.json") ?? new())
            state.LeftOut.Add(new LeftOut { Key = d.Key ?? "", Folder = d.Folder ?? "", Reason = d.Reason ?? "", Utc = d.Utc });
        return state;
    }
}
