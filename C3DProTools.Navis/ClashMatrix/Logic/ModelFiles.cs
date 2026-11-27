using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace C3DProTools.Navis.ClashMatrix
{
    /// <summary>
    /// Run Clash Tests (2026-11-27, your request): model files put in the project folders but never appended to the NWF, and
    /// the text of a search set as the Sets page shows it. Plain data.
    /// </summary>
    public static class ModelFiles
    {
        /// <summary>
        /// A model file the NWF should load: .nwc / .nwd under the project folder, not in an archive, the "00-Clash Matrix"
        /// data folder or a backup copy. <paramref name="relative"/> is relative to the project folder.
        /// </summary>
        public static bool IsModelFile(string relative)
        {
            string ext = Path.GetExtension(relative ?? "");
            if (!ext.Equals(".nwc", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".nwd", StringComparison.OrdinalIgnoreCase)) return false;
            string[] parts = relative.Split('\\', '/');
            if (parts.Take(parts.Length - 1).Any(p => p.Equals("_Archive", StringComparison.OrdinalIgnoreCase) || p.Equals("00-Clash Matrix", StringComparison.OrdinalIgnoreCase))) return false;
            return parts[parts.Length - 1].IndexOf("_backup_", StringComparison.OrdinalIgnoreCase) < 0;
        }

        /// <summary>
        /// The files on disk (relative to <paramref name="project"/>) the model does not load, compared by folder and file name
        /// without extension: a DWG appended to the NWF and its .nwc cache beside it are the same model, but a same-named file
        /// loaded from another folder (an older revision) is not (review finding).
        /// </summary>
        public static List<string> Missing(string project, IEnumerable<string> onDisk, IEnumerable<string> loaded)
        {
            string Key(string full) { full = Path.GetFullPath(full); return Path.Combine(Path.GetDirectoryName(full), Path.GetFileNameWithoutExtension(full)); }
            var have = new HashSet<string>(loaded.Where(p => !string.IsNullOrEmpty(p)).Select(p => { try { return Key(p); } catch (Exception) { return ""; } }), StringComparer.OrdinalIgnoreCase);
            return onDisk.Where(p => !have.Contains(Key(Path.Combine(project, p)))).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>A search set's text on the Sets page: the looked-for values with ";" between, then "|!" and the excluded layers.</summary>
        public static string SetText(IEnumerable<string> includes, IEnumerable<string> excludedLayers)
        {
            string text = string.Join(";", includes.Distinct(StringComparer.OrdinalIgnoreCase));
            var ex = excludedLayers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return ex.Count == 0 ? text : text + "|!" + string.Join(";", ex);
        }

        /// <summary>The short name the Sets page shows for a model: the last two dash parts of the file name ("EL-XX-460204" → "XX-460204").</summary>
        public static string Short(string path)
        {
            string stem = Path.GetFileNameWithoutExtension(path ?? "");
            string[] parts = stem.Split('-');
            return parts.Length >= 2 && parts[parts.Length - 1].Length >= 4 ? parts[parts.Length - 2] + "-" + parts[parts.Length - 1] : stem;
        }
    }
}
