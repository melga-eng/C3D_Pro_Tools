using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace C3DProTools
{
    // No Autodesk dependencies: the window and offline tests share the actual planning and option mapping.
    internal static partial class CleanBatchOperation
    {
        internal static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, WriteIndented = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        public static List<string> DrawingFiles(CleanBatchSettings s)
        {
            ArgumentNullException.ThrowIfNull(s);
            if (s.Files == null) throw new ArgumentException("Files cannot be null.");
            IEnumerable<string> files = s.Files;
            if (!string.IsNullOrWhiteSpace(s.Folder))
                files = files.Concat(Directory.EnumerateFiles(s.Folder, "*", s.IncludeSubfolders
                    ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly));
            return files.Where(p => !string.IsNullOrWhiteSpace(p)
                    && string.Equals(Path.GetExtension(p), ".dwg", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(p).StartsWith(".c3dpro-", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(p).StartsWith("_backup_", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static string OutputPath(CleanBatchSettings s, string file) => Path.GetFullPath(Path.Combine(
            s.OutputFolder, Path.GetFileNameWithoutExtension(file) + s.Suffix + ".dwg"));

        public static string Validate(CleanBatchSettings s, List<string> files)
        {
            if (s == null) return "Settings cannot be null.";
            if (files == null || files.Count == 0) return "Choose at least one drawing.";
            if (string.IsNullOrWhiteSpace(s.OutputFolder)) return "Choose the output folder.";
            if ((s.Suffix ?? "").IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return "The suffix contains an invalid file name character.";
            try
            {
                ToCleanup(s.Options);
                var sources = new HashSet<string>(files.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    string target = OutputPath(s, file);
                    if (sources.Contains(target)) return "An output would replace a source drawing: " + target;
                    if (!targets.Add(target)) return "Two outputs have the same name: " + target;
                }
                return null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            { return ex.Message; }
        }

        public static CleanupOptions ToCleanup(CleanBatchOptions o)
        {
            if (o == null) throw new ArgumentException("Options cannot be null.");
            T Named<T>(string name) where T : struct, Enum =>
                Enum.GetNames<T>().Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                    ? Enum.Parse<T>(name, true) : throw new ArgumentException($"Unknown {typeof(T).Name}: {name}");
            var result = new CleanupOptions
            {
                Corridors = o.Corridors, Surfaces = o.Surfaces, Alignments = o.Alignments,
                CogoPoints = o.CogoPoints, FeatureLines = o.FeatureLines, Parcels = o.Parcels,
                LabelsTables = o.LabelsTables, Annotations = o.Annotations, Blocks = o.Blocks,
                CadGeometry = o.CadGeometry, Sheets = o.Sheets, DeepPurge = o.DeepPurge,
                Xrefs = Named<XrefHandling>(o.Xrefs), DataReferences = Named<DataReferenceHandling>(o.DataReferences)
            };
            if (o.GravityNetworks == null || o.PressureNetworks == null)
                throw new ArgumentException("Network name lists cannot be null.");
            result.GravityNetworks.UnionWith(o.GravityNetworks);
            result.PressureNetworks.UnionWith(o.PressureNetworks);
            return result;
        }

        public static CleanBatchSettings Load(string path)
        {
            var settings = JsonSerializer.Deserialize<CleanBatchSettings>(File.ReadAllText(path), Json)
                ?? throw new ArgumentException("Settings JSON must contain an object.");
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            string Full(string p) => string.IsNullOrWhiteSpace(p) ? "" : Path.GetFullPath(p, directory);
            if (settings.Files == null) throw new ArgumentException("Files cannot be null.");
            settings.Files = settings.Files.Select(Full).ToList();
            settings.Folder = Full(settings.Folder);
            settings.OutputFolder = Full(settings.OutputFolder);
            ToCleanup(settings.Options);
            return settings;
        }

        public static void Save(string path, CleanBatchSettings settings) =>
            File.WriteAllText(path, JsonSerializer.Serialize(settings ?? throw new ArgumentNullException(nameof(settings)), Json));

        public static string ResolveSettingsPath(string input, string drawingPath)
        {
            string path = (input ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Enter the settings JSON path.");
            if (Path.IsPathFullyQualified(path)) return Path.GetFullPath(path);
            if (string.IsNullOrWhiteSpace(drawingPath) || !Path.IsPathFullyQualified(drawingPath))
                throw new ArgumentException("Save the active drawing first, or enter an absolute settings JSON path.");
            return Path.GetFullPath(path, Path.GetDirectoryName(drawingPath));
        }

        public static string ReportLine(CleanBatchResult r) => string.Join(" | ", new[]
        {
            r.File, r.Status, r.Output, $"deleted={r.Deleted}", $"sheets={r.SheetsRemoved}",
            $"purged={r.Purged}", $"notDeleted={r.NotDeleted}", $"bytes={r.BytesBefore}->{r.BytesAfter}", r.Note
        }.Select(p => (p ?? "").Replace("\r", " ").Replace("\n", " ")));
    }
}
