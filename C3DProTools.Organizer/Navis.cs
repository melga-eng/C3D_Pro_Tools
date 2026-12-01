using System.Diagnostics;
using System.Xml.Linq;
using C3DProTools.Organizer.Protocol;

namespace C3DProTools.Organizer;

/// <summary>
/// Navisworks in the background (no window, your own Navisworks is never touched): ClashMatrix.Automation.exe with the
/// C3D Pro add-in, both from the installed plugin folder or, for the dev build, from the repository.
/// </summary>
public sealed class Navis
{
    public string Folder { get; }
    public string Host => Path.Combine(Folder, "ClashMatrix.Automation.exe");
    public string Plugin => Path.Combine(Folder, "C3DProTools.NavisOrganizer.dll");
    const string OrganizerId = "C3DProTools.NwcOrganizer.C3DPro", MatrixId = OrganizerId;

    Navis(string folder) { Folder = folder; }

    public static Navis? Find(AppSettings settings)
    {
        var places = new List<string>();
        if (settings.NavisFolder.Length > 0) places.Add(settings.NavisFolder);
        // Shipped beside the app; else the dev build when run from the repository.
        places.Add(Path.Combine(AppContext.BaseDirectory, "navis"));
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            places.Add(Path.Combine(dir.FullName, @"C3DProTools.NavisOrganizer\bin\Debug\net48"));
            places.Add(Path.Combine(dir.FullName, @"C3DProTools.NavisOrganizer\bin\Release\net48"));
        }
        var hit = places.FirstOrDefault(p => File.Exists(Path.Combine(p, "ClashMatrix.Automation.exe")) && File.Exists(Path.Combine(p, "C3DProTools.NavisOrganizer.dll")));
        return hit == null ? null : new Navis(hit);
    }

    static string Work()
    {
        string dir = Path.Combine(Path.GetTempPath(), "NwcOrganizer", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(dir); return dir;
    }

    async Task<int> Run(string[] args, string? progressFile, Action<string>? progress, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(Host) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Folder };
        foreach (string a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Navisworks could not be started.");
        var errors = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        string last = "";
        while (!process.HasExited)
        {
            if (cancel.IsCancellationRequested) { try { process.Kill(true); } catch (InvalidOperationException) { } cancel.ThrowIfCancellationRequested(); }
            if (progressFile != null && progress != null && File.Exists(progressFile))
                try { string text = File.ReadAllText(progressFile); if (text != last) { last = text; progress(text); } } catch (IOException) { }
            await Task.Delay(400, CancellationToken.None);
        }
        LastError = await errors;
        return process.ExitCode;
    }

    public string LastError { get; private set; } = "";

    public async Task<Report> Build(BuildRequest request, Action<string>? progress, CancellationToken cancel)
    {
        string work = Work(), req = Path.Combine(work, "build.xml"), rep = Path.Combine(work, "report.xml");
        request.Progress = Path.Combine(work, "progress.txt");
        request.Save(req);
        int code = await Run(new[] { "build", Plugin, OrganizerId, req, rep }, request.Progress, progress, cancel);
        var report = File.Exists(rep) ? Report.Load(rep) : new Report { Ok = false, Error = Clean(LastError, "Navisworks stopped before it reported.") };
        // The build stage writes a report before saving: only a clean exit means the saved NWF was reopened and checked.
        if (code != 0 && report.Ok) { report.Ok = false; report.Error = Clean(LastError, "Navisworks stopped while saving or reopening the NWF."); }
        return report;
    }

    public async Task<Report> Results(string nwf, Action<string>? progress, CancellationToken cancel)
    {
        string work = Work(), rep = Path.Combine(work, "report.xml");
        progress?.Invoke("Reading " + Path.GetFileName(nwf) + " in Navisworks");
        await Run(new[] { "results", nwf, Plugin, OrganizerId, rep }, null, null, cancel);
        return File.Exists(rep) ? Report.Load(rep) : new Report { Ok = false, Error = Clean(LastError, "Navisworks stopped before it reported.") };
    }

    /// <summary>What is inside each model: its source files and layers (one model at a time; a model that fails is skipped).</summary>
    public async Task<List<ModelInside>> Inside(IList<string> files, Action<string>? progress, CancellationToken cancel)
    {
        var all = new List<ModelInside>();
        // In small batches, so progress shows and one bad model costs little.
        for (int i = 0; i < files.Count; i += 5)
        {
            var batch = files.Skip(i).Take(5).ToList();
            progress?.Invoke("Looking inside models " + (i + 1) + "–" + (i + batch.Count) + " of " + files.Count + ": " + Path.GetFileName(batch[0]));
            string work = Work(), list = Path.Combine(work, "files.xml"), output = Path.Combine(work, "profiles.xml");
            new XDocument(new XElement("Files", batch.Select(f => new XElement("File", f)))).Save(list);
            await Run(new[] { "inspect", list, Plugin, MatrixId, output }, null, null, cancel);
            if (File.Exists(output)) all.AddRange(ModelInside.Read(output));
        }
        return all;
    }

    static string Clean(string error, string fallback)
    {
        string first = (error ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
        return first.Length > 0 ? first : fallback;
    }
}

/// <summary>What Navisworks found inside a model (the host's inspect answer).</summary>
public sealed class ModelInside
{
    public string Path { get; set; } = "";
    public List<string> Sources { get; set; } = new();
    public List<string> Layers { get; set; } = new();
    public string Error { get; set; } = "";
    public static List<ModelInside> Read(string path) => XDocument.Load(path).Root!.Elements("Model").Select(e => new ModelInside
    {
        Path = (string?)e.Attribute("Path") ?? "", Error = (string?)e.Attribute("Error") ?? "",
        Sources = e.Elements("Source").Select(x => x.Value).ToList(), Layers = e.Elements("Layer").Select(x => x.Value).ToList(),
    }).ToList();
}
