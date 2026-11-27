using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace C3DProTools
{
    // Plain contracts shared by the command, window and offline tests.
    internal sealed class BatchOptions
    {
        public bool ImportMissing { get; set; }
        public bool OverwriteFromTemplate { get; set; }
        public bool ApplyMapping { get; set; }
        public bool MergeDuplicates { get; set; }
        public bool Rename { get; set; }
        public bool DeleteUnused { get; set; }
        public bool RepeatPurge { get; set; } = true;
        public string TemplatePath { get; set; } = "";
        public string MappingPath { get; set; } = "";
        public RenameRule Rule { get; set; } = new RenameRule();
        public bool Overwrite { get; set; } = true;
        public string OutputFolder { get; set; } = "";
    }

    internal sealed class BatchFileResult
    {
        public string File { get; set; } = "";
        public string Output { get; set; } = "";
        public string Status { get; set; } = "";
        public int Imported { get; set; }
        public int Merged { get; set; }
        public int Renamed { get; set; }
        public int Deleted { get; set; }
        public int StylesBefore { get; set; }
        public int StylesAfter { get; set; }
        public string Note { get; set; } = "";
        public string ReportLine() => string.Join(" | ", new[] { File, Status, $"imported={Imported}", $"merged={Merged}",
            $"renamed={Renamed}", $"deleted={Deleted}", $"styles={StylesBefore}->{StylesAfter}", Note }
            .Select(s => (s ?? "").Replace("\r", " ").Replace("\n", " ")));
        public static string CsvCell(string value) => string.IsNullOrEmpty(value) ? "" :
            value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    internal sealed class StyleBatchSettings
    {
        public List<string> Files { get; set; } = new List<string>();
        public string Folder { get; set; } = "";
        public bool IncludeSubfolders { get; set; }
        public BatchOptions Options { get; set; } = new BatchOptions();
        internal static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, WriteIndented = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        public static StyleBatchSettings Load(string path)
        {
            var settings = JsonSerializer.Deserialize<StyleBatchSettings>(System.IO.File.ReadAllText(path), Json)
                ?? throw new ArgumentException("Settings JSON must contain an object.");
            settings.ResolvePaths(Path.GetDirectoryName(Path.GetFullPath(path)));
            return settings;
        }

        // A command's relative settings path follows the saved drawing, not the host's working directory.
        public static string ResolveSettingsPath(string input, string drawingPath)
        {
            string path = (input ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Enter the settings JSON path.");
            if (Path.IsPathFullyQualified(path)) return Path.GetFullPath(path);
            if (string.IsNullOrWhiteSpace(drawingPath) || !Path.IsPathFullyQualified(drawingPath))
                throw new ArgumentException("Save the active drawing first, or enter an absolute settings JSON path.");
            return Path.GetFullPath(path, Path.GetDirectoryName(drawingPath));
        }

        public void Save(string path) => System.IO.File.WriteAllText(path, JsonSerializer.Serialize(this, Json));

        // Paths in JSON are relative to that JSON, never Civil 3D's changing current folder.
        public void ResolvePaths(string directory)
        {
            string Full(string p) => string.IsNullOrWhiteSpace(p) ? "" : Path.GetFullPath(p, directory);
            if (Files == null || Options == null) throw new ArgumentException("Files and Options cannot be null.");
            Files = Files.Select(p => string.IsNullOrWhiteSpace(p) ? throw new ArgumentException("A drawing path is empty.") : Full(p)).ToList();
            Folder = Full(Folder);
            Options.TemplatePath = Full(Options.TemplatePath);
            Options.MappingPath = Full(Options.MappingPath);
            Options.OutputFolder = Full(Options.OutputFolder);
        }

        public List<string> DrawingFiles()
        {
            if (Files == null) throw new ArgumentException("Files cannot be null.");
            var files = new List<string>(Files);
            if (!string.IsNullOrWhiteSpace(Folder))
                files.AddRange(Directory.EnumerateFiles(Folder, "*", IncludeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                    .Where(f => string.Equals(Path.GetExtension(f), ".dwg", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(f).StartsWith(".c3dpro-", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            var full = files.Select(f => string.IsNullOrWhiteSpace(f) ? throw new ArgumentException("A drawing path is empty.") : Path.GetFullPath(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (full.Any(f => !new[] { ".dwg", ".dwt" }.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
                throw new ArgumentException("Choose DWG or DWT files only.");
            return full;
        }

        public BatchTargetPlan Validate(IReadOnlyList<string> files)
        {
            var o = Options ?? throw new ArgumentException("Options cannot be null.");
            if (files.Count == 0) throw new ArgumentException("Choose at least one drawing.");
            if (!(o.ImportMissing || o.OverwriteFromTemplate || o.ApplyMapping || o.MergeDuplicates || o.Rename || o.DeleteUnused))
                throw new ArgumentException("Choose at least one step.");
            if ((o.ImportMissing || o.OverwriteFromTemplate) && !System.IO.File.Exists(o.TemplatePath))
                throw new ArgumentException("The template file is needed for the template steps.");
            if (o.ApplyMapping && !System.IO.File.Exists(o.MappingPath)) throw new ArgumentException("The mapping file is needed for the mapping step.");
            if (o.Rename && (o.Rule == null || o.Rule.IsEmpty)) throw new ArgumentException("Set the rename rule first.");
            if (o.Rename)
            {
                if (o.Rule.CaseMode < 0 || o.Rule.CaseMode > 3) throw new ArgumentException("Rename CaseMode must be 0 to 3.");
                o.Rule.Apply("", out string error);
                if (error != null) throw new ArgumentException(error);
            }
            if (!o.Overwrite && string.IsNullOrWhiteSpace(o.OutputFolder)) throw new ArgumentException("Choose the output folder.");
            var targets = o.Overwrite ? new BatchTargetPlan() : BatchTargets.Plan(files, o.OutputFolder);
            // The template is also an input: a batch must never replace it with one of its outputs.
            var outputs = o.Overwrite ? files : targets.Targets.Values.ToList();
            if ((o.ImportMissing || o.OverwriteFromTemplate || o.ApplyMapping) && !string.IsNullOrWhiteSpace(o.TemplatePath)
                && outputs.Any(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(o.TemplatePath), StringComparison.OrdinalIgnoreCase)))
                targets.Problems.Add("An output would replace the template. Choose another output folder or remove the template from the drawings.");
            if (!targets.Ok) throw new ArgumentException(string.Join(Environment.NewLine, targets.Problems));
            return targets;
        }
    }
}
