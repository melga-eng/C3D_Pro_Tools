using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace C3DProTools.Organizer;

/// <summary>A model in the clash folder: which areas it is used for, and how it shows in Navisworks.</summary>
public sealed class ModelEntry
{
    /// <summary>Relative to the clash folder.</summary>
    public string Path { get; set; } = "";
    public List<string> Areas { get; set; } = new();
    /// <summary>False: left out of every NWF (kept on disk).</summary>
    public bool Use { get; set; } = true;
    public bool Hide { get; set; }
    public bool Transparent { get; set; }
    /// <summary>An IFC model the shop drawings replace everywhere is hidden, unless you asked to keep it visible.</summary>
    public bool KeepVisible { get; set; }
    /// <summary>Where its newer copies come from (full path of the download), "" when unknown.</summary>
    public string Source { get; set; } = "";
}

/// <summary>A downloaded model, or a whole folder of them, that is not part of clash coordination.</summary>
public sealed class LeftOut
{
    public string Key { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime Utc { get; set; } = DateTime.UtcNow;
}

public enum ModelsChoice { Both, Latest, Ifc }

/// <summary>A saved way to build an NWF.</summary>
public sealed class Setup
{
    public string Name { get; set; } = "All areas · full";
    public List<string> Areas { get; set; } = new(Organizer.Areas.All);
    /// <summary>Network labels ("04 ICT"); empty = every network of the matrix.</summary>
    public List<string> Networks { get; set; } = new();
    public ModelsChoice Models { get; set; } = ModelsChoice.Both;
    /// <summary>Models (relative paths) left out of this setup only.</summary>
    public List<string> ModelsOff { get; set; } = new();
    /// <summary>Planned test keys (matrix test id | area | Latest/IFC) turned off in this setup.</summary>
    public List<string> TestsOff { get; set; } = new();
    /// <summary>Clearance in mm for this setup only: by planned test key (one test), or by matrix test id (all its areas).</summary>
    public Dictionary<string, double> Clearances { get; set; } = new();
    /// <summary>Clearance tests added in this setup to hard-only pairs, by the hard test's planned key, in mm.</summary>
    public Dictionary<string, double> AddedClearances { get; set; } = new();
    public Setup Copy(string name)
    {
        var json = JsonSerializer.Serialize(this, ProjectState.Json);
        var copy = JsonSerializer.Deserialize<Setup>(json, ProjectState.Json)!;
        copy.Name = name; return copy;
    }
}

public sealed class UpdateRecord
{
    public DateTime Utc { get; set; } = DateTime.UtcNow;
    public string Model { get; set; } = "";
    public string Source { get; set; } = "";
    /// <summary>The copy it replaced, kept under _Archive.</summary>
    public string Archive { get; set; } = "";
    public bool Undone { get; set; }
}

/// <summary>What is inside a model (from Navisworks): its source files and layers, for search sets that look inside.</summary>
public sealed class ModelFacts
{
    public string Path { get; set; } = "";
    public long Bytes { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public List<string> Sources { get; set; } = new();
    public List<string> Layers { get; set; } = new();
    /// <summary>Why Navisworks could not open the model ("" when it could): not asked again until the file changes.</summary>
    public string Error { get; set; } = "";
}

/// <summary>Everything the organizer keeps for a clash project, in 00-Clash Matrix\NWC Organizer\organizer.json.</summary>
public sealed class ProjectState
{
    public const string Folder = @"00-Clash Matrix\NWC Organizer";
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public int Version { get; set; } = 1;
    public string MatrixPath { get; set; } = "";
    public List<ModelEntry> Models { get; set; } = new();
    public List<LeftOut> LeftOut { get; set; } = new();
    public List<Setup> Setups { get; set; } = new() { new Setup() };
    public string LastSetup { get; set; } = "All areas · full";
    public List<UpdateRecord> History { get; set; } = new();
    /// <summary>
    /// Document numbers that are the same deliverable under another number, so the shop drawing (FCC) replaces the IFC
    /// model (JCB) across numbers: AGL primary is 048491 (JCB, all areas) and 048498 (FCC, South).
    /// </summary>
    public Dictionary<string, string> Components { get; set; } = new()
    {
        ["048490"] = "AGL equipment", ["048491"] = "AGL primary", ["048498"] = "AGL primary", ["048493"] = "AGL pits",
        ["048492"] = "AGL secondary", ["048494"] = "AGL secondary", ["048495"] = "AGL secondary", ["048496"] = "AGL secondary", ["048497"] = "AGL secondary",
    };
    public List<ModelFacts> Facts { get; set; } = new();

    public static string PathIn(string root) => System.IO.Path.Combine(root, Folder, "organizer.json");

    public static ProjectState Load(string root)
    {
        string path = PathIn(root);
        if (!File.Exists(path)) return new ProjectState();
        return JsonSerializer.Deserialize<ProjectState>(File.ReadAllText(path), Json) ?? new ProjectState();
    }

    /// <summary>Written to a temporary file first, so a crash never leaves half a file.</summary>
    public void Save(string root)
    {
        string path = PathIn(root);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, true);
    }

    public ModelEntry? Model(string relative) => Models.FirstOrDefault(m => m.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
    public Setup Setup(string name) => Setups.FirstOrDefault(s => s.Name == name) ?? Setups[0];

    /// <summary>The deliverable a model is: its component when known, else its document number, else null (never replaced).</summary>
    public string? Component(string path)
    {
        string number = Docs.Number(path);
        if (number.Length == 0) return null;
        return Components.TryGetValue(number, out var c) ? c : number;
    }

    public bool IsLeftOut(string fullPath) => LeftOut.Any(l =>
        (l.Key.Length > 0 && l.Key.Equals(Docs.Key(fullPath), StringComparison.OrdinalIgnoreCase)) ||
        (l.Key.Length > 0 && l.Key.Equals(System.IO.Path.GetFileName(fullPath), StringComparison.OrdinalIgnoreCase)) ||
        (l.Folder.Length > 0 && fullPath.StartsWith(l.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));

    public ModelFacts? FactsOf(string relative) => Facts.FirstOrDefault(f => f.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
}
