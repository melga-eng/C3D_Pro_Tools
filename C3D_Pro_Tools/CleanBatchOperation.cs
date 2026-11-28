using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

#if !PUBLIC
[assembly: CommandClass(typeof(C3DProTools.CleanBatchCommand))]
#endif
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CleanBatchFixture")]

namespace C3DProTools
{
    // Host main thread only. Unopened databases have no document/UNDO; only the staged copy is written.
    internal static partial class CleanBatchOperation
    {
        public static IEnumerable<CleanBatchResult> Run(CleanBatchSettings s, Action<string> status = null, Func<bool> stop = null)
        {
            List<string> files = DrawingFiles(s);
            string error = Validate(s, files);
            if (error != null) throw new ArgumentException(error);
            CleanupOptions options = ToCleanup(s.Options);
            // Freeze targets before callbacks can pump the UI or change settings.
            var targets = files.ToDictionary(f => f, f => OutputPath(s, f), StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                if (stop?.Invoke() == true) yield break;
                status?.Invoke("Cleaning " + Path.GetFileName(file));
                yield return Process(file, targets[file], options);
            }
        }

        private static CleanBatchResult Process(string file, string output, CleanupOptions options)
        {
            var r = new CleanBatchResult { File = file, Output = output };
            string staging = null;
            try
            {
                bool open = AcadApp.DocumentManager.Cast<Autodesk.AutoCAD.ApplicationServices.Document>()
                    .Any(d => string.Equals(Path.GetFullPath(d.Name), file, StringComparison.OrdinalIgnoreCase));
                if (open) { r.Status = "Skipped"; r.Note = "Open in Civil 3D."; return r; }
                if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
                { r.Status = "Skipped"; r.Note = "Read-only drawing."; return r; }
                // Read access only: probe sharing without ever opening the source for writing.
                try { using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33)
                { r.Status = "Skipped"; r.Note = "Locked drawing: " + ex.Message; return r; }
                r.BytesBefore = new FileInfo(file).Length;
                string folder = Path.GetDirectoryName(output);
                Directory.CreateDirectory(folder);
                staging = Path.Combine(folder, ".c3dpro-clean-" + Guid.NewGuid().ToString("N") + ".dwg");
                var report = new CleanupReport();
                Database previous = HostApplicationServices.WorkingDatabase;
                using (var db = new Database(false, true))
                {
                    try
                    {
                        try { db.ReadDwgFile(file, FileOpenMode.OpenForReadAndAllShare, true, null); }
                        catch (Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus == ErrorStatus.FileSharingViolation
                            || ex.ErrorStatus == ErrorStatus.FileLockedByAutoCAD || ex.ErrorStatus == ErrorStatus.DwkLockFileFound)
                        { r.Status = "Skipped"; r.Note = "Locked drawing: " + ex.Message; return r; }
                        db.CloseInput(true);
                        HostApplicationServices.WorkingDatabase = db;
                        DrawingCleanup.Clean(db, options, report, Path.GetDirectoryName(file), folder);
                        db.SaveAs(staging, DwgVersion.Current);
                    }
                    finally { HostApplicationServices.WorkingDatabase = previous; }
                }
                // Only promote a complete, closed DWG, on the same volume. Existing output stays intact on failure.
                long bytes = new FileInfo(staging).Length;
                File.Move(staging, output, true);
                staging = null;
                r.Deleted = report.Deleted;
                r.SheetsRemoved = report.SheetsRemoved;
                r.Purged = report.Purged;
                r.NotDeleted = report.Failures.Count;
                r.BytesAfter = bytes;
                r.Status = r.NotDeleted == 0 ? "Done" : "Done with problems";
                r.Note = string.Join("; ", report.Notes.Concat(report.Failures));
            }
            catch (System.Exception ex)
            {
                r.Status = "Failed: " + ex.Message;
                r.Note = "Nothing saved.";
            }
            finally
            {
                if (staging != null)
                {
                    try { File.Delete(staging); }
                    catch (System.Exception ex) { r.Note += " Staging file could not be removed: " + ex.Message; }
                }
            }
            return r;
        }
    }

#if !PUBLIC
    public sealed class CleanBatchCommand
    {
        [CommandMethod("C3DPRO", "C3DPROCLEANBATCH", CommandFlags.Session)]
        public void Run()
        {
            var doc = AcadApp.DocumentManager.MdiActiveDocument;
            var ed = doc?.Editor;
            if (ed == null) return;
            PromptResult prompt = ed.GetString(new PromptStringOptions("\nClean batch settings JSON: ") { AllowSpaces = true });
            if (prompt.Status != PromptStatus.OK) return;
            var log = new StringBuilder();
            void Write(string line) { log.AppendLine(line); ed.WriteMessage("\n" + line); }
            try
            {
                string path = CleanBatchOperation.ResolveSettingsPath(prompt.StringResult, doc.Database.Filename);
                var results = new List<CleanBatchResult>();
                foreach (var result in CleanBatchOperation.Run(CleanBatchOperation.Load(path)))
                { results.Add(result); Write(CleanBatchOperation.ReportLine(result)); }
                Write($"Clean batch finished: {results.Count(r => r.Status.StartsWith("Done", StringComparison.Ordinal))} done, " +
                    $"{results.Count(r => r.Status == "Skipped")} skipped, {results.Count(r => r.Status.StartsWith("Failed", StringComparison.Ordinal))} failed.");
            }
            catch (System.Exception ex) { Write("Clean batch failed: " + ex.Message); }
            string report = RunReport.Write(log.ToString(), "C3DPROCLEANBATCH", "Batch");
            ed.WriteMessage("\n" + report.Split('\n').Last() + "\n");
        }
    }
#endif
}
