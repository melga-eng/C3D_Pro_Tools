using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace C3DProTools
{
    internal sealed class BatchMappingCollection
    {
        public List<StyleMappingRow> Sources = new List<StyleMappingRow>();
        public List<StyleMappingRow> Template = new List<StyleMappingRow>();
        public List<BatchFileResult> Files = new List<BatchFileResult>();
    }

    /// <summary>Host main thread only. Reads names, never scans references, modifies or saves drawings.</summary>
    internal static class StyleBatchMapping
    {
        internal static StyleMappingRow Row(StyleItem s) => new StyleMappingRow
            { Collection = s.CollectionKey, Name = s.Name, Category = s.FullCategory, Count = s.Uses };

        public static BatchMappingCollection Collect(string templatePath, IEnumerable<string> paths,
            Action<BatchFileResult> progress = null)
        {
            var result = new BatchMappingCollection();
            foreach (var file in Read(templatePath, paths, result)) progress?.Invoke(file);
            return result;
        }

        /// <summary>Yields only after a file is closed, so the form can repaint between drawings on the host thread.</summary>
        public static IEnumerable<BatchFileResult> Read(string templatePath, IEnumerable<string> paths,
            BatchMappingCollection result, Func<bool> stop = null)
        {
            if (!File.Exists(templatePath)) throw new ArgumentException("Choose the template first");
            using (var template = new StyleTemplate(templatePath))
                result.Template = template.Items.Where(s => !s.IsChild).Select(Row).ToList();
            var drawings = new List<List<StyleMappingRow>>();
            foreach (string path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (stop?.Invoke() == true) break;
                var file = new BatchFileResult { File = path };
                Database previous = HostApplicationServices.WorkingDatabase;
                try
                {
                    bool open = AcadApp.DocumentManager.Cast<Autodesk.AutoCAD.ApplicationServices.Document>()
                        .Any(d => string.Equals(Path.GetFullPath(d.Name), path, StringComparison.OrdinalIgnoreCase));
                    if (open || (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                    {
                        file.Status = "Skipped";
                        file.Note = "open elsewhere/read-only";
                    }
                    else
                    {
                        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                        using (var db = new Database(false, true))
                        {
                            try
                            {
                                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndReadShare, true, "");
                                db.CloseInput(true);
                                HostApplicationServices.WorkingDatabase = db;
                                _ = Autodesk.Civil.ApplicationServices.CivilDocument.GetCivilDocument(db).Styles;
                                drawings.Add(StyleSession.ItemsOf(db).Where(s => !s.IsChild).Select(Row).ToList());
                                file.Status = "Read";
                            }
                            finally { HostApplicationServices.WorkingDatabase = previous; }
                        }
                    }
                }
                catch (Exception ex)
                {
                    file.Status = "Skipped";
                    file.Note = "Could not read (open/locked/read-only or invalid drawing): " + ex.Message;
                }
                finally { HostApplicationServices.WorkingDatabase = previous; }
                result.Files.Add(file);
                yield return file; // all file handles and databases are closed before the caller resumes
            }
            result.Sources = StyleMappingRows.Union(drawings, result.Template);
        }
    }
}
