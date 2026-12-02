using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.DatabaseServices;
using C3DProTools.Features.Networks.Application;
using C3DProTools.Features.Networks.Contracts;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SplitFixture")]
[assembly: CommandClass(typeof(C3DProTools.Features.Networks.Civil3D.SplitCommand))]

// C3DPROSPLIT (your request 2026-11-30): run it, pick the pipe, pick the split points, done. The split itself is the same
// workflow Network Editor uses (SplitWorkflow): one pipe at a time, all of it or none of it.
namespace C3DProTools.Features.Networks.Civil3D
{
    public sealed class SplitCommand
    {
        /// <summary>
        /// C3DPROSPLIT: select a pipe (or pick it first), pick the split points on it, Enter splits it. Then the next pipe, or
        /// Enter to end. Handle: type a pipe's handle instead of selecting it (for tests).
        /// </summary>
        [CommandMethod("C3DPRO", "C3DPROSPLIT", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Run()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            ObjectId pipeId = ObjectId.Null;
            try
            {
                PromptSelectionResult implied = ed.SelectImplied();
                if (implied.Status == PromptStatus.OK) pipeId = implied.Value.GetObjectIds().FirstOrDefault(id => id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Pipe))));
                ed.SetImpliedSelection(Array.Empty<ObjectId>());
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { /* no pick set (background console) */ }

            int split = 0;
            while (true)
            {
                if (pipeId.IsNull) pipeId = AskPipe(ed, doc.Database, split > 0);
                if (pipeId.IsNull) break;
                List<Point3d> picks = AskPoints(ed, doc.Database, pipeId);
                Highlight(doc.Database, pipeId, false);
                if (picks.Count > 0)
                {
                    SplitResult result = SplitAt(doc, pipeId, picks, out SplitPreview preview);
                    ed.WriteMessage(Report(doc.Database, preview, result));
                    if (result?.PipesSplit > 0) split++;
                }
                else ed.WriteMessage("\nNo point picked; the pipe is left as it was.");
                pipeId = ObjectId.Null;
            }
            if (split > 0) ViewHelper.Regen(doc);
        }

        /// <summary>
        /// Splits one pipe at the points (each taken to the nearest point on the pipe), as the command does after its prompts.
        /// Null when nothing could be split; the preview then says why.
        /// </summary>
        internal static SplitResult SplitAt(Document doc, ObjectId pipeId, IList<Point3d> picks, out SplitPreview preview, SplitStructureChoice structure = null)
        {
            ISplitOperation op = new SplitWorkflow(new SplitCivil3DAccess());
            SplitRequest request = new SplitRequest
            {
                Drawing = DrawingRefs3D.Identity(doc),
                Mode = SplitMode.AtPoints,
                Pipes = new[] { DrawingRefs3D.Ref(pipeId) },
                Picks = picks.Select(DrawingRefs3D.Point).ToList(),
                // Only the chosen pipe can be split, so a point is taken to it from wherever it was picked near it.
                PickTolerance = SplitLimits.MaxPickTolerance,
                Structure = structure
            };
            preview = op.Preview(request, CancellationToken.None);
            if (preview.Status != OperationStatus.Succeeded || preview.Items.Count == 0) return null;
            return op.Apply(new SplitApplyRequest(preview, preview.Items.Select(i => i.Pipe).ToList()), null, CancellationToken.None);
        }

        // ---------- Prompts ----------

        private static ObjectId AskPipe(Editor ed, Database db, bool next)
        {
            while (true)
            {
                PromptEntityOptions o = new PromptEntityOptions(next ? "\nSelect the next pipe to split or [Handle] <done>: " : "\nSelect the pipe to split or [Handle]: ")
                {
                    AllowNone = true,
                    AppendKeywordsToMessage = false
                };
                o.SetRejectMessage("\nThat is not a pipe.");
                o.AddAllowedClass(typeof(Pipe), false);
                o.Keywords.Add("Handle");
                PromptEntityResult r = ed.GetEntity(o);
                if (r.Status == PromptStatus.OK) { Highlight(db, r.ObjectId, true); return r.ObjectId; }
                if (r.Status != PromptStatus.Keyword) return ObjectId.Null;
                PromptResult h = ed.GetString(new PromptStringOptions("\nPipe handle: "));
                if (h.Status != PromptStatus.OK) return ObjectId.Null;
                if (StraightenOperation.TryId(db, h.StringResult, out ObjectId id) && id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Pipe))))
                {
                    Highlight(db, id, true);
                    return id;
                }
                ed.WriteMessage($"\nNo pipe has the handle {h.StringResult}.");
            }
        }

        /// <summary>The split points picked on the pipe, each marked and echoed with its distance from the pipe's start.</summary>
        private static List<Point3d> AskPoints(Editor ed, Database db, ObjectId pipeId)
        {
            string name;
            Point3d s, e;
            bool curved;
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                Pipe pipe = (Pipe)tr.GetObject(pipeId, OpenMode.ForRead);
                (name, s, e, curved) = (pipe.Name, pipe.StartPoint, pipe.EndPoint, pipe.SubEntityType == PipeSubEntityType.Curved);
                tr.Commit();
            }
            Vector2d run = new Point2d(e.X, e.Y) - new Point2d(s.X, s.Y);
            double length = run.Length;
            double mark = Math.Max(0.1, ViewSize() / 80.0);
            List<Point3d> picks = new List<Point3d>();
            ed.WriteMessage($"\n{name}: {(curved ? "curved" : $"{length:0.00} m long")}.");
            while (true)
            {
                PromptPointOptions o = new PromptPointOptions($"\nPick split point {picks.Count + 1} on {name} <{(picks.Count == 0 ? "cancel" : "split")}>: ") { AllowNone = true };
                PromptPointResult r = ed.GetPoint(o);
                if (r.Status == PromptStatus.None) return picks;
                if (r.Status != PromptStatus.OK) return new List<Point3d>();
                Point3d at = r.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                Point3d shown = at;
                if (!curved && length > 1e-9)
                {
                    // Where the point lands on a straight pipe, and how far that is from its start (in plan).
                    double t = Math.Max(0, Math.Min(1, (new Point2d(at.X, at.Y) - new Point2d(s.X, s.Y)).DotProduct(run) / (length * length)));
                    shown = s + (e - s) * t;
                    double along = t * length;
                    if (along < SplitLimits.MinPieceLength || length - along < SplitLimits.MinPieceLength)
                    {
                        ed.WriteMessage("\nThat is at the pipe's end; pick a point along it.");
                        continue;
                    }
                    ed.WriteMessage($"\n  at {along:0.00} m from the start");
                }
                picks.Add(at);
                Cross(ed, shown, mark);
            }
        }

        private static void Cross(Editor ed, Point3d p, double size)
        {
            try
            {
                Matrix3d toUcs = ed.CurrentUserCoordinateSystem.Inverse();
                Point3d c = p.TransformBy(toUcs);
                ed.DrawVector(new Point3d(c.X - size, c.Y - size, c.Z), new Point3d(c.X + size, c.Y + size, c.Z), 1, false);
                ed.DrawVector(new Point3d(c.X - size, c.Y + size, c.Z), new Point3d(c.X + size, c.Y - size, c.Z), 1, false);
            }
            catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { /* no screen (background console) */ }
        }

        private static double ViewSize()
        {
            try { return Convert.ToDouble(AcadApp.GetSystemVariable("VIEWSIZE")); }
            catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { return 10; }
        }

        private static void Highlight(Database db, ObjectId id, bool on)
        {
            try
            {
                using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is Autodesk.AutoCAD.DatabaseServices.Entity ent) { if (on) ent.Highlight(); else ent.Unhighlight(); }
                    tr.Commit();
                }
            }
            catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
        }

        // ---------- Report ----------

        /// <summary>What was split into which pieces (names and plan lengths), and every note the split gave.</summary>
        internal static string Report(Database db, SplitPreview preview, SplitResult result)
        {
            List<string> lines = new List<string>();
            IEnumerable<OperationIssue> issues = (preview?.Issues ?? Array.Empty<OperationIssue>()).Concat(result?.Issues ?? Array.Empty<OperationIssue>());
            if (result != null)
                foreach (SplitItemOutcome item in result.Items)
                {
                    if (item.Status == ItemStatus.Committed)
                    {
                        List<string> pieces = new List<string> { Piece(db, item.Pipe) };
                        pieces.AddRange(item.NewPipes.Select(p => Piece(db, p)));
                        lines.Add($"Split {item.PipeName} into {pieces.Count} pieces: {string.Join(", ", pieces)}");
                    }
                    else lines.Add($"Not split: {item.PipeName}{(item.Issue != null ? " - " + item.Issue.Message : "")}");
                }
            foreach (OperationIssue issue in issues.Where(i => i.Severity != IssueSeverity.Info || i.Code != SplitIssueCodes.PartsListChanged))
                if (!lines.Any(l => l.Contains(issue.Message))) lines.Add(issue.Message);
            if (result == null && lines.Count == 0) lines.Add("Nothing was split.");
            return string.Concat(lines.Select(l => "\nSPLIT " + l));
        }

        private static string Piece(Database db, DrawingObjectRef r)
        {
            if (!DrawingRefs3D.TryResolve(db, r, out ObjectId id)) return r.Handle;
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                // A straight piece by the plan distance between its ends (as the prompt measures), a curved one along its arc.
                string text = tr.GetObject(id, OpenMode.ForRead) is Pipe p
                    ? $"{p.Name} ({(p.SubEntityType == PipeSubEntityType.Curved ? p.Length2D : new Point2d(p.StartPoint.X, p.StartPoint.Y).GetDistanceTo(new Point2d(p.EndPoint.X, p.EndPoint.Y))):0.00} m)"
                    : r.Handle;
                tr.Commit();
                return text;
            }
        }
    }
}
