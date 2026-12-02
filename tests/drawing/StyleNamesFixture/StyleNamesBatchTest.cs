using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;
using C3DProTools.Features.Standards;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.StyleNamesBatchTest))]

namespace C3DProTools.DrawingTests
{
    /// <summary>
    /// Batch drawing test for style names. Prepare creates two copies of the current drawing in names-in with opposite
    /// pipe-style use counts for JCB_NAMEBATCH / FCC_NAMEBATCH, then Verify checks both outputs in names-out and source hashes.
    /// </summary>
    public sealed class StyleNamesBatchTest
    {
        private sealed class SeededDrawing
        {
            public string Path = "";
            public byte[] SourceHash = Array.Empty<byte>();
            public string KeptStyleName = "";
            public string RemovedStyleName = "";
            public Handle KeptHandle;
            public Handle RemovedHandle;
            public readonly List<Handle> PipeHandles = new List<Handle>();
        }

        private static readonly List<SeededDrawing> Drawings = new List<SeededDrawing>();
        private static string _namesInDir = "";
        private static string _outDir = "";
        private static bool _prepared;

        private static void Say(string message) =>
            AcadApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n" + message);

        private static byte[] HashFile(string path)
        {
            using (FileStream stream = File.OpenRead(path))
                return SHA256.HashData(stream);
        }

        private static void CopyShared(string source, string destination)
        {
            using (FileStream src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (FileStream dst = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                src.CopyTo(dst);
        }

        private static T WithDatabase<T>(string path, Func<Database, T> action)
        {
            Database previous = HostApplicationServices.WorkingDatabase;
            using (Database db = new Database(false, true))
            {
                try
                {
                    db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase = db;
                    _ = CivilDocument.GetCivilDocument(db).Styles;
                    return action(db);
                }
                finally
                {
                    HostApplicationServices.WorkingDatabase = previous;
                }
            }
        }

        private static SeededDrawing SeedDrawing(string sourceDwg, string targetDwg, int jcbCount, int fccCount)
        {
            CopyShared(sourceDwg, targetDwg);
            SeededDrawing seeded = new SeededDrawing
            {
                Path = targetDwg,
                KeptStyleName = jcbCount >= fccCount ? "JCB_NAMEBATCH" : "FCC_NAMEBATCH",
                RemovedStyleName = jcbCount >= fccCount ? "FCC_NAMEBATCH" : "JCB_NAMEBATCH"
            };

            WithDatabase(targetDwg, db =>
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    List<ObjectId> pipes = new List<ObjectId>();
                    foreach (ObjectId id in model)
                    {
                        if (!id.IsErased && id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Pipe))))
                            pipes.Add(id);
                    }
                    int needed = jcbCount + fccCount;
                    if (pipes.Count < needed)
                        throw new InvalidOperationException($"{System.IO.Path.GetFileName(targetDwg)} needs {needed} pipes, drawing has {pipes.Count}");

                    ObjectId baseId = pipes
                        .Select(p => ((Pipe)tr.GetObject(p, OpenMode.ForRead)).StyleId)
                        .Where(s => !s.IsNull && !s.IsErased)
                        .GroupBy(s => s)
                        .OrderByDescending(g => g.Count())
                        .First().Key;
                    PipeStyle based = (PipeStyle)tr.GetObject(baseId, OpenMode.ForRead);

                    ObjectId jcbId = based.CopyAsSibling("JCB_NAMEBATCH");
                    ObjectId fccId = based.CopyAsSibling("FCC_NAMEBATCH");
                    seeded.KeptHandle = jcbCount >= fccCount ? jcbId.Handle : fccId.Handle;
                    seeded.RemovedHandle = jcbCount >= fccCount ? fccId.Handle : jcbId.Handle;

                    for (int i = 0; i < needed; i++)
                    {
                        Pipe pipe = (Pipe)tr.GetObject(pipes[i], OpenMode.ForWrite);
                        pipe.StyleId = i < jcbCount ? jcbId : fccId;
                        seeded.PipeHandles.Add(pipe.Handle);
                    }

                    string lookJcb = StyleLook.Of(tr, tr.GetObject(jcbId, OpenMode.ForRead));
                    string lookFcc = StyleLook.Of(tr, tr.GetObject(fccId, OpenMode.ForRead));
                    if (lookJcb == null || lookJcb != lookFcc)
                        throw new InvalidOperationException($"Seeded pipe styles in {System.IO.Path.GetFileName(targetDwg)} do not share the same look.");

                    tr.Commit();
                }
                db.SaveAs(targetDwg, DwgVersion.Current);
                return true;
            });

            seeded.SourceHash = HashFile(targetDwg);
            return seeded;
        }

        [CommandMethod("C3DPROSTYLENAMESBATCHPREPARE", CommandFlags.Session)]
        public void Prepare()
        {
            _prepared = false;
            Drawings.Clear();
            try
            {
                var doc = AcadApp.DocumentManager.MdiActiveDocument;
                string drawingPath = doc.Database.Filename;
                string runDir = Path.GetDirectoryName(Path.GetFullPath(drawingPath));
                _namesInDir = Path.Combine(runDir, "names-in");
                _outDir = Path.Combine(_namesInDir, "names-out");
                Directory.CreateDirectory(_namesInDir);

                string drawingA = Path.Combine(_namesInDir, "drawing-a.dwg");
                string drawingB = Path.Combine(_namesInDir, "drawing-b.dwg");
                Drawings.Add(SeedDrawing(drawingPath, drawingA, 3, 1));
                Drawings.Add(SeedDrawing(drawingPath, drawingB, 1, 3));

                StyleNamesSettings settings = new StyleNamesSettings
                {
                    Files = Drawings.Select(d => d.Path).ToList(),
                    OutputFolder = "names-out",
                    Apply = true,
                    Rule = new StyleNameRule
                    {
                        Remove = new List<string> { "JCB_", "FCC_" },
                        NewPrefix = "KSIA_"
                    }
                };
                string settingsPath = Path.Combine(_namesInDir, "names-batch.json");
                JsonSerializerOptions json = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new JsonStringEnumConverter() }
                };
                File.WriteAllText(settingsPath, JsonSerializer.Serialize(settings, json));
                _prepared = true;
                Say($"STYLE-NAMES-BATCH-PREPARED {settingsPath}");
            }
            catch (System.Exception ex)
            {
                Say("STYLE-NAMES-BATCH-FAIL prepare: " + ex.Message);
            }
        }

        [CommandMethod("C3DPROSTYLENAMESBATCHVERIFY", CommandFlags.Session)]
        public void Verify()
        {
            List<string> fail = new List<string>();
            try
            {
                var doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (!_prepared)
                {
                    Say("STYLE-NAMES-BATCH-FAIL prepare did not complete");
                    return;
                }
                if (HostApplicationServices.WorkingDatabase != doc.Database)
                    fail.Add("WorkingDatabase was not restored");

                foreach (SeededDrawing d in Drawings)
                {
                    string name = Path.GetFileName(d.Path);
                    if (!File.Exists(d.Path))
                    {
                        fail.Add($"{name}: source drawing missing");
                        continue;
                    }
                    if (!HashFile(d.Path).SequenceEqual(d.SourceHash))
                        fail.Add($"{name}: source drawing in names-in was modified");

                    string outPath = Path.Combine(_outDir, name);
                    if (!File.Exists(outPath))
                    {
                        fail.Add($"{name}: output missing at {outPath}");
                        continue;
                    }

                    WithDatabase(outPath, db =>
                    {
                        CivilDocument civil = CivilDocument.GetCivilDocument(db);
                        using (Transaction tr = db.TransactionManager.StartTransaction())
                        {
                            Dictionary<string, ObjectId> pipeStyles = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                            foreach (ObjectId id in civil.Styles.PipeStyles)
                                pipeStyles[((StyleBase)tr.GetObject(id, OpenMode.ForRead)).Name] = id;

                            if (!pipeStyles.TryGetValue("KSIA_NAMEBATCH", out ObjectId ksiaId))
                                fail.Add($"{name}: KSIA_NAMEBATCH missing");
                            else if (ksiaId.Handle != d.KeptHandle)
                                fail.Add($"{name}: KSIA_NAMEBATCH handle {ksiaId.Handle} != expected kept {d.KeptStyleName} handle {d.KeptHandle}");

                            if (pipeStyles.ContainsKey("JCB_NAMEBATCH"))
                                fail.Add($"{name}: JCB_NAMEBATCH still present");
                            if (pipeStyles.ContainsKey("FCC_NAMEBATCH"))
                                fail.Add($"{name}: FCC_NAMEBATCH still present");

                            if (db.TryGetObjectId(d.RemovedHandle, out ObjectId removedId) && !removedId.IsErased)
                                fail.Add($"{name}: {d.RemovedStyleName} ({d.RemovedHandle}) was not erased");

                            foreach (Handle h in d.PipeHandles)
                            {
                                if (!db.TryGetObjectId(h, out ObjectId pipeId) || pipeId.IsErased)
                                {
                                    fail.Add($"{name}: recorded pipe {h} missing or erased");
                                    continue;
                                }
                                Pipe pipe = (Pipe)tr.GetObject(pipeId, OpenMode.ForRead);
                                if (pipe.StyleId != ksiaId)
                                {
                                    string actual = pipe.StyleId.IsNull || pipe.StyleId.IsErased
                                        ? "none"
                                        : ((StyleBase)tr.GetObject(pipe.StyleId, OpenMode.ForRead)).Name;
                                    fail.Add($"{name}: pipe {h} has style {actual} instead of KSIA_NAMEBATCH");
                                }
                            }

                            BlockTableRecord model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                            foreach (ObjectId id in model)
                            {
                                if (id.IsErased || !id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Pipe)))) continue;
                                Pipe pipe = (Pipe)tr.GetObject(id, OpenMode.ForRead);
                                if (pipe.StyleId.IsNull || pipe.StyleId.IsErased)
                                    fail.Add($"{name}: pipe {id.Handle} has null/erased style");
                            }
                            tr.Commit();
                        }
                        return true;
                    });
                }

                Say(fail.Count == 0 ? "STYLE-NAMES-BATCH-PASS" : "STYLE-NAMES-BATCH-FAIL " + string.Join("; ", fail));
            }
            catch (System.Exception ex)
            {
                Say("STYLE-NAMES-BATCH-FAIL verify: " + ex.Message);
            }
            finally
            {
                _prepared = false;
            }
        }
    }
}
