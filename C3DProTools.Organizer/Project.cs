using System.Text.Json;
using C3DProTools.Navis.ClashMatrix;

namespace C3DProTools.Organizer;

/// <summary>This computer's settings: which clash folder, where downloads are, where Navisworks' helper is.</summary>
public sealed class AppSettings
{
    public string ProjectRoot { get; set; } = @"D:\Pinnacle Working Files\_General Files\01-Clash Matrix Models";
    public List<string> SourceRoots { get; set; } = new() { @"D:\Pinnacle Working Files", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"DC\ACCDocs") };
    /// <summary>Folder with ClashMatrix.Automation.exe and C3DProTools.Navis.dll; "" = find it.</summary>
    public string NavisFolder { get; set; } = "";

    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "C3DProTools", "NwcOrganizer.json");

    public static AppSettings Load()
    {
        if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        var s = new AppSettings();
        var old = Import.OldSettingsOf(Import.OldFolder);
        if (old != null) { if (old.Value.Root.Length > 0) s.ProjectRoot = old.Value.Root; if (old.Value.Sources.Count > 0) s.SourceRoots = old.Value.Sources; }
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, ProjectState.Json));
    }
}

/// <summary>A clash folder opened by the organizer: its register, its matrix and what is on disk.</summary>
public sealed class Project
{
    public string Root { get; }
    public ProjectState State { get; private set; }
    public MatrixDefinition? Matrix { get; private set; }
    public string MatrixError { get; private set; } = "";
    public List<FoundFile> OnDisk { get; private set; } = new();

    Project(string root, ProjectState state) { Root = root; State = state; }

    public const string DefaultMatrix = @"00-Clash Matrix\KSIA-Central Dry Networks-Clash Matrix_02.xlsx";
    public string MatrixPath => State.MatrixPath.Length > 0 ? State.MatrixPath : Path.Combine(Root, DefaultMatrix);
    public string BuildsFolder => Path.Combine(Root, "Builds");

    /// <summary>
    /// Opens the clash folder. The first time, the old NWC Organizer's decisions are taken over; models on disk that the
    /// register does not know yet are added as used, for the areas their folder names.
    /// </summary>
    public static Project Open(string root)
    {
        root = Path.GetFullPath(root);
        var onDisk = Inventory.Managed(root);
        ProjectState state;
        if (File.Exists(ProjectState.PathIn(root))) state = ProjectState.Load(root);
        else
        {
            state = Directory.Exists(Import.OldFolder) ? Import.From(Import.OldFolder, root, onDisk) : new ProjectState();
            // An old matrix path outside this folder (a test copy) is not taken over.
            if (state.MatrixPath.Length > 0 && !ProjectPaths.Inside(state.MatrixPath, root)) state.MatrixPath = "";
        }
        var p = new Project(root, state) { OnDisk = onDisk };
        foreach (var f in onDisk)
        {
            string rel = ProjectPaths.Relative(f.Path, root);
            if (state.Model(rel) != null) continue;
            var named = Docs.AreasInPath(rel);
            state.Models.Add(new ModelEntry { Path = rel, Areas = named.Count > 0 ? named : new List<string>(Areas.All) });
        }
        p.ReloadMatrix();
        state.Save(root);
        return p;
    }

    public void Save() => State.Save(Root);
    public void Rescan() => OnDisk = Inventory.Managed(Root);

    public void ReloadMatrix()
    {
        try { Matrix = MatrixWorkbook.Read(MatrixPath); MatrixError = ""; }
        catch (Exception ex) { Matrix = null; MatrixError = ex.Message; }
    }

    public string NetworkOf(string fullOrRelative)
    {
        if (Matrix == null) return "";
        string rel = Path.IsPathRooted(fullOrRelative) && ProjectPaths.Inside(fullOrRelative, Root) ? ProjectPaths.Relative(fullOrRelative, Root) : fullOrRelative;
        return Planner.NetworkOf(Matrix, fullOrRelative, State.FactsOf(rel));
    }

    public FoundFile? DiskFile(string relative) => OnDisk.FirstOrDefault(f => f.Path.Equals(ProjectPaths.Full(relative, Root), StringComparison.OrdinalIgnoreCase));

    public BuildPlan Plan(Setup setup) => Planner.Make(Matrix ?? throw new InvalidOperationException("The clash matrix could not be read: " + MatrixError), State, setup);

    public UpdateScan FindUpdates(AppSettings settings) =>
        Updates.Find(Root, State, OnDisk, Inventory.Scan(settings.SourceRoots, Root), Inventory.SameContent, NetworkOf);

    /// <summary>Models whose inside (source files, layers) Navisworks has not read yet, or read before the file changed.</summary>
    /// <summary>Models Navisworks could not open (with the reason), until the file changes.</summary>
    public List<ModelFacts> Unreadable() => State.Facts.Where(x => x.Error.Length > 0 && DiskFile(x.Path) is FoundFile f && f.Bytes == x.Bytes && f.ModifiedUtc == x.ModifiedUtc).ToList();

    public List<FoundFile> FactsToRead() => OnDisk.Where(f =>
    {
        var facts = State.FactsOf(ProjectPaths.Relative(f.Path, Root));
        return facts == null || facts.Bytes != f.Bytes || facts.ModifiedUtc != f.ModifiedUtc;
    }).ToList();

    public void StoreFacts(IEnumerable<ModelInside> profiles)
    {
        // A model Navisworks could not open is kept with its reason, so the Check screen says so instead of asking again.
        foreach (var p in profiles)
        {
            var f = OnDisk.FirstOrDefault(x => x.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase));
            if (f == null) continue;
            string rel = ProjectPaths.Relative(f.Path, Root);
            State.Facts.RemoveAll(x => x.Path.Equals(rel, StringComparison.OrdinalIgnoreCase));
            State.Facts.Add(new ModelFacts { Path = rel, Bytes = f.Bytes, ModifiedUtc = f.ModifiedUtc, Sources = p.Sources, Layers = p.Layers, Error = p.Error.Trim() });
        }
    }

    public string NewBuildPath(Setup setup, DateTime now)
    {
        string safe = string.Concat(setup.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Replace('·', '-').Trim();
        string path = Path.Combine(BuildsFolder, safe + "_" + now.ToString("yyyyMMdd-HHmm") + ".nwf");
        for (int i = 2; System.IO.File.Exists(path); i++) path = Path.Combine(BuildsFolder, safe + "_" + now.ToString("yyyyMMdd-HHmm") + "-" + i + ".nwf");
        return path;
    }

    /// <summary>The builds in the Builds folder, newest first.</summary>
    public List<string> Builds() => Directory.Exists(BuildsFolder)
        ? Directory.GetFiles(BuildsFolder, "*.nwf").OrderByDescending(System.IO.File.GetLastWriteTimeUtc).ToList() : new();
}
