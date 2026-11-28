using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using C3DProTools;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.StyleBatchDrawingTest))]

namespace C3DProTools.DrawingTests
{
    // Separate test-only DLL. Prepare and Verify bracket the REAL registered product command in style-batch.scr.
    public sealed class StyleBatchDrawingTest
    {
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static T Read<T>(string path, Func<Database, T> read)
        {
            Database previous = HostApplicationServices.WorkingDatabase;
            using (var db = new Database(false, true))
            {
                try
                {
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase = db;
                    _ = Autodesk.Civil.ApplicationServices.CivilDocument.GetCivilDocument(db).Styles;
                    return read(db);
                }
                finally { HostApplicationServices.WorkingDatabase = previous; }
            }
        }

        private static int Count(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction()) return StyleCatalog.Build(db, tr).Count;
        }

        // Seed only the disposable copy: guarantee a used duplicate and an unused style, even on a tidy real drawing.
        private static string Seed(string path, bool template)
        {
            return Read(path, db =>
            {
                string textHandle = "";
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
                    ObjectId Add(string name)
                    {
                        var style = new TextStyleTableRecord { Name = name };
                        ObjectId id = styles.Add(style);
                        tr.AddNewlyCreatedDBObject(style, true);
                        return id;
                    }
                    if (template) Add("C3DPRO_BATCH_TEMPLATE");
                    else
                    {
                        Add("C3DPRO_BATCH_TEST");
                        ObjectId duplicate = Add("C3DPRO_BATCH_TEST (1)");
                        Add("C3DPRO_BATCH_UNUSED");
                        var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        var model = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                        var text = new DBText { TextString = "Style batch regression", Height = 1, TextStyleId = duplicate };
                        model.AppendEntity(text);
                        tr.AddNewlyCreatedDBObject(text, true);
                        textHandle = text.Handle.ToString();
                    }
                    tr.Commit();
                }
                db.SaveAs(path, DwgVersion.Current);
                return textHandle;
            });
        }

        private static byte[] Hash(string path)
        {
            using (var stream = File.OpenRead(path)) return SHA256.HashData(stream);
        }

        private static string work, textHandle, template, readOnly, locked, settingsPath, logFile;
        private static List<string> copies;
        private static Dictionary<string, byte[]> originals;
        private static Dictionary<string, (int count, StyleBatchIntegrity integrity)> before;
        private static byte[] readOnlyHash, lockedHash;
        private static StyleBatchSettings settings;
        private static Process locker;
        private static bool prepared;

        private static void ReleaseLock()
        {
            if (locker != null)
            {
                try
                {
                    locker.StandardInput.Close();
                    if (!locker.WaitForExit(5000)) { locker.Kill(); locker.WaitForExit(); }
                }
                finally { locker.Dispose(); locker = null; }
            }
            if (readOnly != null && File.Exists(readOnly)) File.SetAttributes(readOnly, FileAttributes.Normal);
        }

        [CommandMethod("C3DPROSTYLEBATCHPREPARE", CommandFlags.Session)]
        public void Prepare()
        {
            var doc = AcadApp.DocumentManager.MdiActiveDocument;
            void Log(string message) => doc.Editor.WriteMessage("\n" + message);
            prepared = false;
            try
            {
                // drawing-test.ps1 copies this manifest into its isolated run folder first.
                string manifest = Environment.GetEnvironmentVariable("C3DPRO_SETTINGS_FILE");
                Require(!string.IsNullOrEmpty(manifest), "Use tools/drawing-test.ps1 -Settings tests/drawing/style-batch.json.");
                manifest = Path.GetFullPath(manifest);
                string run = Path.GetDirectoryName(manifest);
                string drawingPath = doc.Database.Filename;
                Log($"Fixture paths: drawing={drawingPath}; manifest={manifest}; process temp={Path.GetTempPath()}");
                Require(Path.IsPathFullyQualified(drawingPath)
                    && string.Equals(Path.GetDirectoryName(Path.GetFullPath(drawingPath)), run, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(run).StartsWith("c3dpro-test-", StringComparison.OrdinalIgnoreCase),
                    "Drawing tests require the drawing and C3DPRO_SETTINGS_FILE in the same c3dpro-test- runner folder.");
                work = Path.Combine(run, "style-batch");
                Directory.CreateDirectory(work);
                StyleBatchSettings source = StyleBatchSettings.Load(manifest);
                Require(source.Files.Count >= 3, "At least three real drawings are required.");
                originals = source.Files.ToDictionary(p => p, Hash);
                copies = new List<string>();
                for (int i = 0; i < source.Files.Count; i++)
                {
                    string copy = Path.Combine(work, i.ToString("00") + "-" + Path.GetFileName(source.Files[i]));
                    File.Copy(source.Files[i], copy);
                    File.SetAttributes(copy, FileAttributes.Normal);
                    copies.Add(copy);
                }
                textHandle = Seed(copies[0], false);
                template = "";
                if (!string.IsNullOrEmpty(source.Options.TemplatePath))
                {
                    template = Path.Combine(work, "template.dwg");
                    File.Copy(source.Options.TemplatePath, template);
                    File.SetAttributes(template, FileAttributes.Normal);
                    Seed(template, true);
                }
                before = copies.ToDictionary(p => p, p => Read(p, db => (count: Count(db), integrity: StyleBatchIntegrity.Read(db))));
                if (template.Length > 0)
                    foreach (string copy in copies)
                        Read(copy, db =>
                        {
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                                Require(!((TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead)).Has("C3DPRO_BATCH_TEMPLATE"),
                                    "Template regression style already exists before import.");
                            return true;
                        });
                readOnly = Path.Combine(work, "read-only.dwg");
                locked = Path.Combine(work, "locked.dwg");
                File.Copy(copies[1], readOnly);
                File.Copy(copies[1], locked);
                readOnlyHash = Hash(readOnly);
                lockedHash = Hash(locked);
                File.SetAttributes(readOnly, FileAttributes.ReadOnly);
                settings = new StyleBatchSettings
                {
                    Files = new List<string> { readOnly, locked },
                    Options = new BatchOptions { MergeDuplicates = true, DeleteUnused = true, RepeatPurge = true,
                        ImportMissing = template.Length > 0, TemplatePath = template, Overwrite = true }
                };
                settings.Files.AddRange(copies); // big drawing stays last
                settingsPath = Path.Combine(work, "batch.json");
                settings.Save(settingsPath);
                logFile = (string)AcadApp.GetSystemVariable("LOGFILENAME");
                // A separate process holds an exclusive OS lock until this test closes its stdin.
                var start = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                start.Environment["C3DPRO_TEST_LOCK"] = locked;
                start.ArgumentList.Add("-NoProfile");
                start.ArgumentList.Add("-NonInteractive");
                start.ArgumentList.Add("-Command");
                start.ArgumentList.Add("$f=[IO.File]::Open($env:C3DPRO_TEST_LOCK,'Open','ReadWrite','None'); [Console]::WriteLine('LOCKED'); [Console]::Out.Flush(); $null=[Console]::In.ReadLine(); $f.Dispose()");
                locker = Process.Start(start);
                var ready = locker.StandardOutput.ReadLineAsync();
                Require(ready.Wait(TimeSpan.FromSeconds(15)) && ready.Result == "LOCKED", "Lock helper did not acquire the test file.");
                prepared = true;
                Log("STYLE-BATCH-PREPARED: " + settingsPath);
            }
            catch (System.Exception ex)
            {
                ReleaseLock();
                Log("STYLE-BATCH-FAIL: prepare: " + ex);
            }
        }

        // The native AutoCAD log is closed/flushed by LOGFILEOFF before Verify. Parse only report lines matching the
        // prepared inputs, so no direct operation call can hide a missing command registration or broken JSON prompt.
        private static List<BatchFileResult> CommandResults()
        {
            Require(!string.IsNullOrEmpty(logFile) && File.Exists(logFile), "AutoCAD command log is missing.");
            string log = File.ReadAllText(logFile);
            Require(log.Contains("Style batch finished:"), "The REAL batch command did not finish; check registration and the JSON prompt.");
            var reports = new Dictionary<string, BatchFileResult>(StringComparer.OrdinalIgnoreCase);
            var input = new HashSet<string>(settings.Files, StringComparer.OrdinalIgnoreCase);
            foreach (string raw in log.Split('\n'))
            {
                string[] fields = raw.TrimStart().TrimEnd('\r').Split(new[] { " | " }, 8, StringSplitOptions.None);
                if (fields.Length != 8 || !input.Contains(fields[0])) continue;
                int Number(string value, string prefix)
                {
                    Require(value.StartsWith(prefix, StringComparison.Ordinal), "Malformed batch report: " + raw);
                    return int.Parse(value.Substring(prefix.Length), System.Globalization.CultureInfo.InvariantCulture);
                }
                Match counts = Regex.Match(fields[6], @"^styles=(\d+)->(\d+)$");
                Require(counts.Success, "Missing style counts in command report: " + raw);
                Require(!reports.ContainsKey(fields[0]), "Duplicate report for " + fields[0]);
                reports.Add(fields[0], new BatchFileResult
                {
                    File = fields[0], Output = fields[0], Status = fields[1], Imported = Number(fields[2], "imported="),
                    Merged = Number(fields[3], "merged="), Renamed = Number(fields[4], "renamed="), Deleted = Number(fields[5], "deleted="),
                    StylesBefore = int.Parse(counts.Groups[1].Value), StylesAfter = int.Parse(counts.Groups[2].Value), Note = fields[7]
                });
            }
            Require(reports.Count == settings.Files.Count, "The REAL command did not report every prepared drawing.");
            return settings.Files.Select(f => reports[f]).ToList();
        }

        // The same real-project copies, with two deterministic rename candidates and a used mapping source in each.
        private static string SeedMapping(string path) => Read(path, db =>
        {
            string handle;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
                ObjectId source = ObjectId.Null;
                foreach (string name in new[] { "C3DPRO_BATCH_MAP_SOURCE", "C3DPRO_BATCH_MAP_UNUSED" })
                {
                    var style = new TextStyleTableRecord { Name = name };
                    ObjectId id = styles.Add(style);
                    tr.AddNewlyCreatedDBObject(style, true);
                    if (name.EndsWith("SOURCE")) source = id;
                }
                var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var model = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                var text = new DBText { TextString = "Batch mapping regression", Height = 1, TextStyleId = source };
                model.AppendEntity(text);
                tr.AddNewlyCreatedDBObject(text, true);
                handle = text.Handle.ToString();
                tr.Commit();
            }
            db.SaveAs(path, DwgVersion.Current);
            return handle;
        });

        private static void VerifyRenameAndMapping(Action<string> log)
        {
            Require(File.Exists(template), "Rename/mapping regression requires a template in style-batch.json.");
            var handles = copies.ToDictionary(p => p, SeedMapping);
            var start = copies.ToDictionary(p => p, p => Read(p, StyleBatchIntegrity.Read));
            var rule = new RenameRule { Find = "^C3DPRO_BATCH_MAP_(SOURCE|UNUSED)$", Replace = "ZZ-C3DPRO_BATCH_MAP_$1", UseRegex = true };
            var run = new StyleBatchSettings { Files = copies.ToList(), Options = new BatchOptions { Rename = true, Rule = rule, Overwrite = true } };
            var renamed = StyleBatchOperation.Run(run, log).ToList();
            foreach (var r in renamed)
            {
                Require(r.Status == "Done" && r.Renamed == 2, "Rename counts failed: " + r.ReportLine());
                Read(r.Output, db =>
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                        Require(styles.Has("ZZ-C3DPRO_BATCH_MAP_SOURCE") && styles.Has("ZZ-C3DPRO_BATCH_MAP_UNUSED")
                            && !styles.Has("C3DPRO_BATCH_MAP_SOURCE") && !styles.Has("C3DPRO_BATCH_MAP_UNUSED"), "Rename missing after reopen.");
                    }
                    Require(Count(db) == r.StylesAfter && r.StylesBefore == r.StylesAfter, "Rename report differs after reopen.");
                    start[r.File].RequirePreserved(StyleBatchIntegrity.Read(db));
                    return true;
                });
            }
            Require(renamed.Count == copies.Count, "Rename did not process every drawing.");

            var snapshots = copies.Concat(new[] { template, readOnly, locked }).ToDictionary(p => p, Hash);
            BatchMappingCollection collected;
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            try
            {
                using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    collected = StyleBatchMapping.Collect(template,
                        copies.Concat(new[] { copies[0], readOnly, locked, AcadApp.DocumentManager.MdiActiveDocument.Database.Filename }), file =>
                        {
                            Require(HostApplicationServices.WorkingDatabase == AcadApp.DocumentManager.MdiActiveDocument.Database,
                                "Collector callback received a side WorkingDatabase.");
                            if (file.Status == "Read") using (File.Open(file.File, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                        });
            }
            finally { File.SetAttributes(readOnly, FileAttributes.Normal); }
            foreach (var snapshot in snapshots) Require(Hash(snapshot.Key).SequenceEqual(snapshot.Value), "Make mapping changed a file: " + snapshot.Key);
            using (File.Open(template, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Require(collected.Files.Count(f => f.Status == "Read") == copies.Count && collected.Files.Count(f => f.Status == "Skipped") == 3,
                "Collector did not skip open/locked/read-only drawings or deduplicate paths.");
            Require(collected.Files.Where(f => f.Status == "Skipped").All(f => f.Note.Length > 0), "Skipped collection file needs a note.");
            var source = collected.Sources.Single(s => s.Collection == "AutoCAD/Text Styles" && s.Name == "ZZ-C3DPRO_BATCH_MAP_SOURCE");
            Require(source.Count == copies.Count, "Non-standard union drawing count differs.");
            Require(!collected.Sources.Any(s => s.Collection == "AutoCAD/Text Styles" && s.Name == "C3DPRO_BATCH_TEMPLATE"), "Template style marked non-standard.");
            var target = collected.Template.Single(s => s.Collection == source.Collection && s.Name == "C3DPRO_BATCH_TEMPLATE");
            string mapPath = Path.Combine(work, "collected-map.json");
            StyleOperations.SaveMapping(mapPath, new List<StyleMapEntry> { new StyleMapEntry { Collection = source.Collection, From = source.Name, To = target.Name } });
            run.Options = new BatchOptions { ApplyMapping = true, MappingPath = mapPath, TemplatePath = template, Overwrite = true };
            var mapped = StyleBatchOperation.Run(run, log).ToList();
            Require(mapped.Count == copies.Count, "Mapping did not process every drawing.");
            foreach (var r in mapped)
            {
                Require(r.Status == "Done" && r.Merged == 1, "Mapping counts failed: " + r.ReportLine());
                Read(r.Output, db =>
                {
                    Require(Count(db) == r.StylesAfter && r.StylesBefore + r.Imported - r.Merged == r.StylesAfter,
                        "Mapping report differs after reopen.");
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                        Require(!styles.Has(source.Name), "Mapped source still exists.");
                        Require(db.TryGetObjectId(new Handle(Convert.ToInt64(handles[r.File], 16)), out ObjectId id), "Mapping text missing.");
                        var text = (DBText)tr.GetObject(id, OpenMode.ForRead);
                        Require(!text.TextStyleId.IsNull && !text.TextStyleId.IsErased
                            && ((TextStyleTableRecord)tr.GetObject(text.TextStyleId, OpenMode.ForRead)).Name == target.Name,
                            "Mapped text did not move to the standard style.");
                    }
                    var integrity = StyleBatchIntegrity.Read(db);
                    start[r.File].RequirePreserved(integrity);
                    Require(integrity.InvalidObjects == start[r.File].InvalidObjects, "Mapping lost a Civil object style.");
                    return true;
                });
                log("RENAME/MAPPING REOPEN VERIFIED " + Path.GetFileName(r.File));
            }
        }

        [CommandMethod("C3DPROSTYLEBATCHVERIFY", CommandFlags.Session)]
        public void Verify()
        {
            var doc = AcadApp.DocumentManager.MdiActiveDocument;
            void Log(string message) => doc.Editor.WriteMessage("\n" + message);
            try
            {
                Require(prepared, "Fixture preparation failed; no drawing proof is available.");
                ReleaseLock();
                List<BatchFileResult> results = CommandResults();
                Require(results.Count == copies.Count + 2, "Batch did not continue after skipped drawings.");
                foreach (var r in results.Take(2))
                    Require(r.Status == "Skipped" && r.Note.Contains("open elsewhere/read-only")
                        && r.Imported + r.Merged + r.Renamed + r.Deleted == 0, "Expected skipped: open elsewhere/read-only.");
                Require(Hash(readOnly).SequenceEqual(readOnlyHash) && Hash(locked).SequenceEqual(lockedHash), "Skipped files changed.");
                Require(HostApplicationServices.WorkingDatabase == doc.Database, "WorkingDatabase was not restored.");
                foreach (BatchFileResult r in results.Skip(2))
                {
                    Require(r.Status.StartsWith("Done", StringComparison.Ordinal), r.File + ": " + r.Status + "; " + r.Note);
                    var b = before[r.File];
                    Require(r.StylesBefore == b.count, "Before style count differs from report.");
                    Read(r.Output, db =>
                    {
                        Require(Count(db) == r.StylesAfter, "Reopened style count differs from report.");
                        Require(r.StylesBefore + r.Imported - r.Merged - r.Deleted == r.StylesAfter, "Reported changes do not reconcile.");
                        if (template.Length > 0)
                        {
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                                Require(styles.Has("C3DPRO_BATCH_TEMPLATE") && !styles["C3DPRO_BATCH_TEMPLATE"].IsErased,
                                    "Imported standard style was deleted by purge: " + r.File);
                            }
                            Require(Regex.IsMatch(r.Note, @"\b[1-9]\d* standard style\(s\) kept\b"), "Missing standard-retention report.");
                        }
                        var after = StyleBatchIntegrity.Read(db);
                        b.integrity.RequirePreserved(after);
                        Require(after.InvalidObjects == b.integrity.InvalidObjects, "Null/erased style object count changed.");
                        Log($"REOPEN VERIFIED {Path.GetFileName(r.File)}: styles {b.count}->{r.StylesAfter}; invalid Civil objects {b.integrity.InvalidObjects}->{after.InvalidObjects}; entities {after.Entities.Count}");
                        return true;
                    });
                    string backup = Path.ChangeExtension(r.File, ".bak");
                    Require(File.Exists(backup), "Backup missing.");
                    Read(backup, db => { Require(Count(db) == b.count, "Backup differs from pre-run style count."); return true; });
                }
                Require(results[2].Merged > 0 && results[2].Deleted > 0, "Seeded merge/purge did not run.");
                if (template.Length > 0) Require(results[2].Imported > 0, "Template import did not run.");
                Read(copies[0], db =>
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        Require(db.TryGetObjectId(new Handle(Convert.ToInt64(textHandle, 16)), out ObjectId id), "Seeded text missing.");
                        var text = (DBText)tr.GetObject(id, OpenMode.ForRead);
                        Require(!text.TextStyleId.IsNull && !text.TextStyleId.IsErased, "Seeded text lost its style.");
                        Require(((TextStyleTableRecord)tr.GetObject(text.TextStyleId, OpenMode.ForRead)).Name == "C3DPRO_BATCH_TEST", "Used duplicate was not retargeted.");
                    }
                    return true;
                });
                // Exercise copy output separately on a small real drawing; source and existing output replacement are checked.
                byte[] unchanged = Hash(copies[0]);
                settings.Files = new List<string> { copies[0] };
                settings.Options.Overwrite = false;
                settings.Options.OutputFolder = Path.Combine(work, "output");
                settings.Save(settingsPath);
                foreach (int pass in new[] { 1, 2 })
                {
                    var copyResult = StyleBatchOperation.RunFile(settingsPath, Log).Single();
                    Require(copyResult.Status.StartsWith("Done") && File.Exists(copyResult.Output), "Copy output failed.");
                    Read(copyResult.Output, db => { Require(Count(db) == copyResult.StylesAfter, "Copy report differs after reopen."); return true; });
                    Require(Hash(copies[0]).SequenceEqual(unchanged), "Copy output replaced its source.");
                }
                // A required mapping failure must leave both the drawing and its previous backup untouched.
                string mappingPath = Path.Combine(work, "missing-target.json");
                StyleOperations.SaveMapping(mappingPath, new List<StyleMapEntry> { new StyleMapEntry
                    { Collection = "AutoCAD/Text Styles", From = "C3DPRO_BATCH_TEST", To = "C3DPRO_BATCH_MISSING" } });
                byte[] backupBeforeFailure = Hash(Path.ChangeExtension(copies[0], ".bak"));
                settings.Options = new BatchOptions { ApplyMapping = true, MappingPath = mappingPath, DeleteUnused = true };
                settings.Save(settingsPath);
                BatchFileResult failure = StyleBatchOperation.RunFile(settingsPath, Log).Single();
                Require(failure.Status.StartsWith("Failed") && failure.Note.Contains("not saved")
                    && failure.Imported + failure.Merged + failure.Renamed + failure.Deleted == 0, "Required failure did not report zero saved changes.");
                Require(Hash(copies[0]).SequenceEqual(unchanged)
                    && Hash(Path.ChangeExtension(copies[0], ".bak")).SequenceEqual(backupBeforeFailure), "Failed operation saved a drawing or backup.");
                VerifyRenameAndMapping(Log);
                foreach (var original in originals) Require(Hash(original.Key).SequenceEqual(original.Value), "Original drawing changed: " + original.Key);
                File.WriteAllText(Path.Combine(work, "results.json"), JsonSerializer.Serialize(results, StyleBatchSettings.Json));
                Require(HostApplicationServices.WorkingDatabase == doc.Database, "WorkingDatabase changed after reopen checks.");
                Log("STYLE-BATCH-PASS");
            }
            catch (System.Exception ex) { Log("STYLE-BATCH-FAIL: " + ex); }
            finally { ReleaseLock(); prepared = false; }
        }
    }
}
