using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

#if !PUBLIC
[assembly: CommandClass(typeof(C3DProTools.StyleBatchCommand))]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("StyleBatchFixture")]
#endif

namespace C3DProTools
{
    /// <summary>Host main thread only. Each drawing is atomic at the file boundary: failed steps never reach SaveAs.
    /// There is no Document/UNDO for these unopened databases; the original file or its .bak is the recovery point.</summary>
    internal static class StyleBatchOperation
    {
        public static IEnumerable<BatchFileResult> Run(StyleBatchSettings settings, Action<string> status = null, Func<bool> stop = null)
        {
            List<string> files = settings.DrawingFiles();
            BatchTargetPlan targets = settings.Validate(files); // validate the whole batch before writing anything
            BatchOptions o = settings.Options;
            using (StyleTemplate template = o.ImportMissing || o.OverwriteFromTemplate || (o.ApplyMapping && !string.IsNullOrWhiteSpace(o.TemplatePath))
                ? new StyleTemplate(o.TemplatePath) : null)
            {
                List<StyleMapEntry> mapping = o.ApplyMapping ? StyleOperations.LoadMapping(o.MappingPath) : null;
                foreach (string path in files)
                {
                    if (stop?.Invoke() == true) yield break;
                    // Re-read the document list for each drawing; the window pumps messages between items.
                    bool open = AcadApp.DocumentManager.Cast<Autodesk.AutoCAD.ApplicationServices.Document>()
                        .Any(d => string.Equals(Path.GetFullPath(d.Name), path, StringComparison.OrdinalIgnoreCase));
                    yield return open
                        ? new BatchFileResult { File = path, Status = "Skipped", Note = "open elsewhere/read-only (open in Civil 3D)" }
                        : StyleBatch.Process(path, o.Overwrite ? null : targets.Targets[path], o, template, mapping, status);
                }
            }
        }

        internal static List<BatchFileResult> RunFile(string path, Action<string> log)
        {
            var results = new List<BatchFileResult>();
            foreach (BatchFileResult result in Run(StyleBatchSettings.Load(path), log))
            {
                results.Add(result);
                log(result.ReportLine());
            }
            log($"Style batch finished: {results.Count(r => r.Status.StartsWith("Done", StringComparison.Ordinal))} done, " +
                $"{results.Count(r => r.Status == "Skipped")} skipped, {results.Count(r => r.Status.StartsWith("Failed", StringComparison.Ordinal))} failed.");
            return results;
        }
    }

#if !PUBLIC
    public sealed class StyleBatchCommand
    {
        [CommandMethod("C3DPRO", "C3DPROSTYLEBATCH", CommandFlags.Session)]
        public void Run()
        {
            var doc = AcadApp.DocumentManager.MdiActiveDocument;
            var ed = doc?.Editor;
            if (ed == null) return;
            PromptResult prompt = ed.GetString(new PromptStringOptions("\nStyle batch settings JSON: ") { AllowSpaces = true });
            if (prompt.Status != PromptStatus.OK) return;
            try
            {
                string path = StyleBatchSettings.ResolveSettingsPath(prompt.StringResult, doc.Database.Filename);
                StyleBatchOperation.RunFile(path, s => ed.WriteMessage("\n" + s));
            }
            catch (System.Exception ex) { ed.WriteMessage("\nStyle batch failed: " + ex.Message); }
        }
    }
#endif
}
