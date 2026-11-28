using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using C3DProTools;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.CleanBatchDrawingTest))]

namespace C3DProTools.DrawingTests
{
    // Test-only assembly. The script runs the registered command between Prepare and Verify.
    public sealed class CleanBatchDrawingTest
    {
        private static void Require(bool ok, string reason)
        { if (!ok) throw new InvalidOperationException(reason); }

        private static T Read<T>(string path, Func<Database, T> action)
        {
            Database previous = HostApplicationServices.WorkingDatabase;
            using (var db = new Database(false, true))
            {
                try
                {
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase = db;
                    return action(db);
                }
                finally { HostApplicationServices.WorkingDatabase = previous; }
            }
        }

        private sealed class Census
        {
            public int Sheets, Geometry;
            public readonly Dictionary<string, string> Networks = new Dictionary<string, string>();
            public readonly HashSet<string> ModelHandles = new HashSet<string>();
        }

        private static Census Count(Database db)
        {
            var result = new Census();
            CivilDocument civil = CivilDocument.GetCivilDocument(db);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                result.Sheets = ((DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead)).Count - 1;
                var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    if (id.IsErased) continue;
                    var obj = tr.GetObject(id, OpenMode.ForRead);
                    result.ModelHandles.Add(id.Handle.ToString());
                    if (DrawingCleanup.KindOf(obj) == DrawingCleanup.Kind.CadGeometry) result.Geometry++;
                }
                foreach (ObjectId id in civil.GetPipeNetworkIds())
                {
                    var net = (Network)tr.GetObject(id, OpenMode.ForRead);
                    result.Networks.Add("G/" + id.Handle, net.Name + "/" + net.GetPipeIds().Count + "/" + net.GetStructureIds().Count);
                }
                foreach (ObjectId id in civil.GetPressurePipeNetworkIds())
                {
                    var net = (PressurePipeNetwork)tr.GetObject(id, OpenMode.ForRead);
                    result.Networks.Add("P/" + id.Handle, net.Name + "/" + net.GetPipeIds().Count + "/" + net.GetFittingIds().Count + "/" + net.GetAppurtenanceIds().Count);
                }
            }
            return result;
        }

        private static byte[] Hash(string path)
        { using (var stream = File.OpenRead(path)) return SHA256.HashData(stream); }

        private static string work, readOnly, locked;
        private static CleanBatchSettings settings;
        private static List<string> copies;
        private static Dictionary<string, byte[]> hashes;
        private static Dictionary<string, Census> before;
        private static Process locker;
        private static bool prepared;

        private static void Release()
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

        [CommandMethod("C3DPROCLEANBATCHPREPARE", CommandFlags.Session)]
        public void Prepare()
        {
            var doc = AcadApp.DocumentManager.MdiActiveDocument;
            void Log(string s) => doc.Editor.WriteMessage("\n" + s);
            prepared = false;
            try
            {
                string manifest = Environment.GetEnvironmentVariable("C3DPRO_SETTINGS_FILE");
                Require(!string.IsNullOrEmpty(manifest), "Use drawing-test.ps1 -Settings tests/drawing/clean-batch.json.");
                string run = Path.GetDirectoryName(Path.GetFullPath(manifest));
                Require(Path.IsPathFullyQualified(doc.Database.Filename)
                    && string.Equals(Path.GetDirectoryName(Path.GetFullPath(doc.Database.Filename)), run, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(run).StartsWith("c3dpro-test-", StringComparison.OrdinalIgnoreCase),
                    "Fixture must run on the drawing-test runner's isolated copy.");
                var source = CleanBatchSettings.Load(manifest);
                Require(source.Files.Count >= 3, "At least three real drawings required.");
                work = Path.Combine(run, "clean-batch");
                Directory.CreateDirectory(work);
                hashes = source.Files.ToDictionary(p => p, Hash, StringComparer.OrdinalIgnoreCase);
                copies = new List<string>();
                for (int i = 0; i < source.Files.Count; i++)
                {
                    string copy = Path.Combine(work, i.ToString("00") + "-" + Path.GetFileName(source.Files[i]));
                    File.Copy(source.Files[i], copy);
                    File.SetAttributes(copy, FileAttributes.Normal);
                    copies.Add(copy);
                    hashes.Add(copy, Hash(copy));
                }
                before = copies.ToDictionary(p => p, p => Read(p, Count));
                readOnly = Path.Combine(work, "00-READONLY.dwg");
                locked = Path.Combine(work, "00-LOCKED.dwg");
                File.Copy(copies[0], readOnly); File.Copy(copies[0], locked);
                hashes.Add(readOnly, Hash(readOnly)); hashes.Add(locked, Hash(locked));
                File.SetAttributes(readOnly, FileAttributes.ReadOnly);
                settings = new CleanBatchSettings { Files = copies.Concat(new[] { readOnly, locked, doc.Database.Filename }).ToList(),
                    OutputFolder = Path.Combine(work, "output"), Suffix = "_clean", Options = source.Options };
                settings.Save(Path.Combine(work, "batch.json"));
                // A different process is required: same-process sharing probes can miss the lock.
                var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                start.Environment["C3DPRO_TEST_LOCK"] = locked;
                start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
                start.ArgumentList.Add("$f=[IO.File]::Open($env:C3DPRO_TEST_LOCK,'Open','ReadWrite','None'); [Console]::WriteLine('LOCKED'); [Console]::Out.Flush(); $null=[Console]::In.ReadLine(); $f.Dispose()");
                locker = Process.Start(start);
                var ready = locker.StandardOutput.ReadLineAsync();
                Require(ready.Wait(TimeSpan.FromSeconds(15)) && ready.Result == "LOCKED", "Lock helper did not acquire file.");
                string report = RunReport.File("C3DPROCLEANBATCH", "Batch");
                if (File.Exists(report)) File.Delete(report); // no stale command report can pass verification
                prepared = true;
                Log("CLEAN-BATCH-PREPARED");
            }
            catch (System.Exception ex) { Release(); Log("CLEAN-BATCH-FAIL: prepare: " + ex); }
        }

        private static List<CleanBatchResult> CommandResults()
        {
            string text = File.ReadAllText(RunReport.File("C3DPROCLEANBATCH", "Batch"));
            Require(text.Contains("Clean batch finished:"), "Registered command did not finish.");
            var input = new HashSet<string>(settings.Files, StringComparer.OrdinalIgnoreCase);
            var rows = new Dictionary<string, CleanBatchResult>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in text.Split('\n'))
            {
                string[] f = raw.TrimEnd('\r').Split(new[] { " | " }, 9, StringSplitOptions.None);
                if (f.Length != 9 || !input.Contains(f[0])) continue;
                int Number(int i, string prefix)
                { Require(f[i].StartsWith(prefix), "Malformed report: " + raw); return int.Parse(f[i].Substring(prefix.Length)); }
                string[] bytes = f[7].Substring("bytes=".Length).Split("->");
                rows.Add(f[0], new CleanBatchResult { File = f[0], Status = f[1], Output = f[2],
                    Deleted = Number(3, "deleted="), SheetsRemoved = Number(4, "sheets="), Purged = Number(5, "purged="),
                    NotDeleted = Number(6, "notDeleted="), BytesBefore = long.Parse(bytes[0]), BytesAfter = long.Parse(bytes[1]), Note = f[8] });
            }
            Require(rows.Count == settings.Files.Count, "Command did not report exactly one row per drawing.");
            return rows.Values.ToList();
        }

        [CommandMethod("C3DPROCLEANBATCHVERIFY", CommandFlags.Session)]
        public void Verify()
        {
            var doc = AcadApp.DocumentManager.MdiActiveDocument;
            void Log(string s) => doc.Editor.WriteMessage("\n" + s);
            try
            {
                Require(prepared, "Prepare did not complete.");
                Database previous = HostApplicationServices.WorkingDatabase;
                List<CleanBatchResult> results = CommandResults();
                foreach (string skip in new[] { readOnly, locked, doc.Database.Filename })
                {
                    var r = results.Single(x => x.File == skip);
                    Require(r.Status == "Skipped" && r.Note.Length > 0 && !File.Exists(r.Output), "Expected skip: " + skip + ": " + r.Status);
                }
                Release();
                foreach (string copy in copies)
                {
                    var r = results.Single(x => x.File == copy);
                    Require(r.Status.StartsWith("Done") && File.Exists(r.Output), copy + ": " + r.Status);
                    Census after = Read(r.Output, Count); // the saved file must reopen, not merely exist
                    Require(after.Geometry == 0, "CAD geometry remains: " + copy);
                    // By network name, each name's fullest copy: a dead data-shortcut network is listed twice under one name
                    // (000004, see Rebuild Network 2026-11-17) and the purge drops the phantom entry; its parts stay.
                    Dictionary<string, string> ByName(Census c) => c.Networks.Values.GroupBy(v => v.Substring(0, v.IndexOf('/')))
                        .ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.Split('/').Skip(1).Sum(n => int.Parse(n))).First());
                    var namesBefore = ByName(before[copy]); var namesAfter = ByName(after);
                    Require(namesBefore.Count == namesAfter.Count && namesBefore.All(p => namesAfter.TryGetValue(p.Key, out string value) && value == p.Value),
                        "Network/pipe/structure counts changed: " + copy + " BEFORE " + string.Join(", ", namesBefore.Values.OrderBy(v => v)) + " AFTER " + string.Join(", ", namesAfter.Values.OrderBy(v => v)));
                    Require(before[copy].Sheets - after.Sheets == r.SheetsRemoved, "Sheet removal count differs after reopen.");
                    Require(new FileInfo(copy).Length == r.BytesBefore && new FileInfo(r.Output).Length == r.BytesAfter, "Byte counts differ.");
                    // Independent replay on an unsaved side database checks every report counter, then compares its
                    // surviving model handles to the ACTUAL output. Never replay into a source or a final output.
                    var expected = new CleanupReport();
                    Census replay = Read(copy, db =>
                    {
                        DrawingCleanup.Clean(db, CleanBatchOperation.ToCleanup(settings.Options), expected,
                            Path.GetDirectoryName(copy), Path.GetDirectoryName(r.Output));
                        return Count(db);
                    });
                    Require(r.Deleted == expected.Deleted && r.Purged == expected.Purged && r.NotDeleted == expected.Failures.Count,
                        "Report counters differ from independent cleaning: " + copy);
                    Require(after.ModelHandles.SetEquals(replay.ModelHandles), "Reopened model differs from reported cleaning: " + copy);
                    Require(r.Status == (r.NotDeleted == 0 ? "Done" : "Done with problems"), "Wrong success status.");
                    Log(Path.GetFileName(copy) + $": deleted={r.Deleted}, purged={r.Purged}, sheets={r.SheetsRemoved}, networks={after.Networks.Count}, CAD={after.Geometry}");
                }
                // Corrupt input and failed promotion must leave existing outputs byte-for-byte intact and continue.
                string invalid = Path.Combine(work, "00-0-invalid.dwg"); File.WriteAllText(invalid, "not a drawing");
                string invalidTarget = Path.Combine(settings.OutputFolder, "00-0-invalid_clean.dwg"); File.WriteAllText(invalidTarget, "previous output");
                byte[] old = Hash(invalidTarget);
                var failureSettings = new CleanBatchSettings { Files = new List<string> { invalid, copies[0] },
                    OutputFolder = settings.OutputFolder, Suffix = "_clean", Options = settings.Options };
                var failureResults = CleanBatchOperation.Run(failureSettings).ToList();
                var failure = failureResults.Single(r => r.File == invalid);
                Require(failure.Status.StartsWith("Failed:") && failure.Deleted + failure.Purged + failure.SheetsRemoved + failure.NotDeleted == 0
                    && failure.BytesAfter == 0 && Hash(invalidTarget).SequenceEqual(old), "Failed input changed final output or reported saved changes.");
                Require(failureResults.Single(r => r.File == copies[0]).Status.StartsWith("Done"), "Run did not continue after failure.");
                string existingOutput = results.Single(r => r.File == copies[0]).Output;
                byte[] existingHash = Hash(existingOutput);
                failureSettings.Files = new List<string> { copies[0] };
                using (File.Open(existingOutput, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var promotion = CleanBatchOperation.Run(failureSettings).Single();
                    Require(promotion.Status.StartsWith("Failed:") && promotion.BytesAfter == 0
                        && promotion.Deleted + promotion.Purged + promotion.SheetsRemoved + promotion.NotDeleted == 0,
                        "Locked output did not fail promotion with zero saved counts.");
                }
                Require(Hash(existingOutput).SequenceEqual(existingHash), "Failed promotion changed existing output.");
                foreach (var p in hashes) Require(Hash(p.Key).SequenceEqual(p.Value), "Source hash changed: " + p.Key);
                Require(!Directory.EnumerateFiles(settings.OutputFolder, ".c3dpro-*").Any(), "Staging file leaked.");
                Require(HostApplicationServices.WorkingDatabase == previous, "WorkingDatabase was not restored.");
                Require(!CleanBatchOperation.Run(settings, stop: () => true).Any(), "Stop before start did not stop.");
                File.WriteAllText(Path.Combine(work, "results.json"), JsonSerializer.Serialize(results, CleanBatchOperation.Json));
                Log("CLEAN-BATCH-PASS");
            }
            catch (System.Exception ex) { Log("CLEAN-BATCH-FAIL: " + ex); }
            finally { Release(); prepared = false; }
        }
    }
}
