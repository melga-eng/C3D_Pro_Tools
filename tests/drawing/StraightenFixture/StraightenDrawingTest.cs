using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.StraightenDrawingTest))]

namespace C3DProTools.DrawingTests;

/// <summary>
/// Test only, on a drawing copy through drawing-test.ps1. SETUP finds a real route in the drawing: manholes A - B - C, where
/// B has exactly two ducts and A-B and B-C are runs of straight ducts with plain joints (its own walk, not the product's).
/// It draws an alignment along A, B, C, then moves A 3 m north and B 2 m east, 4 m south, as the user does (connected ducts
/// follow). The script straightens A, B, C (VERIFY1), checks a second run changes nothing, undoes, then straightens A and C
/// only, so B is a structure between that moves onto the line (VERIFY2). Every check reopens the committed drawing.
/// </summary>
public sealed class StraightenDrawingTest
{
    private sealed record Leg(ObjectId Id, Point3d Start, Point3d End, ObjectId Ss, ObjectId Es, Point3d Far);
    private sealed class P { public ObjectId Id; public Point3d S, E; public ObjectId Ss, Es; public bool Curved; }

    private static Document Doc => AcApp.DocumentManager.MdiActiveDocument;
    private static ObjectId _a, _b, _c, _alignment;
    private static List<Leg> _ab = new(), _bc = new();
    private static readonly Dictionary<ObjectId, (Point3d start, Point3d end)> Before = new();
    private static readonly Dictionary<ObjectId, Point3d> Centres = new();
    private static Point2d _extA, _extC;
    private static double _startStation;
    private static int _pisBefore;
    private static bool _failed;

    private static void Log(string text)
    {
        Doc.Editor.WriteMessage("\n" + text);
        try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(Doc.Name) ?? "", "trail.txt"), DateTime.Now.ToString("HH:mm:ss ") + text + Environment.NewLine); }
        catch (Exception) { }
    }
    private static void Require(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    private static void Guard(string step, Action action)
    {
        try { action(); Log($"STRAIGHTEN-{step}-OK"); }
        catch (Exception ex) { _failed = true; Log($"STRAIGHTEN-FAIL ({step}): {ex.Message}"); }
    }

    /// <summary>From structure a along pipe p: the structure the run of plain joints reaches, and its pipes; null if none.</summary>
    private static (ObjectId to, List<Leg> legs)? Walk(List<P> pipes, ObjectId a, P p)
    {
        List<Leg> legs = new();
        HashSet<ObjectId> seen = new();
        bool fromStart = p.Ss == a;
        while (true)
        {
            if (p.Curved || !seen.Add(p.Id) || legs.Count > 50) return null;
            ObjectId far = fromStart ? p.Es : p.Ss;
            Point3d farPt = fromStart ? p.E : p.S;
            legs.Add(new Leg(p.Id, p.S, p.E, p.Ss, p.Es, farPt));
            if (!far.IsNull) return far == a ? null : (far, legs);
            P next = pipes.FirstOrDefault(q => !seen.Contains(q.Id) && ((q.Ss.IsNull && Plan(q.S, farPt) < 0.05) || (q.Es.IsNull && Plan(q.E, farPt) < 0.05)));
            if (next == null) return null;
            fromStart = next.Ss.IsNull && Plan(next.S, farPt) < 0.05;
            p = next;
        }
    }

    [CommandMethod("C3DPROSTRAIGHTENSETUP", CommandFlags.Modal)]
    public void Setup() => Guard("SETUP", () =>
    {
        Database db = Doc.Database;
        using DocumentLock docLock = Doc.LockDocument();
        CivilDocument civil = CivilDocument.GetCivilDocument(db);
        string names = null;
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            foreach (ObjectId nid in civil.GetPipeNetworkIds())
            {
                Network n = (Network)tr.GetObject(nid, OpenMode.ForRead);
                if (n.IsReferenceObject) continue;
                List<P> pipes = n.GetPipeIds().Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead) as Pipe).Where(p => p != null)
                    .Select(p => new P { Id = p.ObjectId, S = p.StartPoint, E = p.EndPoint, Ss = p.StartStructureId, Es = p.EndStructureId, Curved = p.SubEntityType == PipeSubEntityType.Curved }).ToList();
                foreach (ObjectId mid in n.GetStructureIds().Cast<ObjectId>())
                {
                    List<P> at = pipes.Where(p => p.Ss == mid || p.Es == mid).ToList();
                    if (at.Count != 2) continue;
                    var one = Walk(pipes, mid, at[0]); var two = Walk(pipes, mid, at[1]);
                    if (one == null || two == null || one.Value.to == two.Value.to || one.Value.legs.Count < 2 || two.Value.legs.Count < 2) continue;
                    _a = one.Value.to; _b = mid; _c = two.Value.to;
                    _ab = one.Value.legs; _bc = two.Value.legs;
                    string Name(ObjectId id) => $"{n.Name}:{((Structure)tr.GetObject(id, OpenMode.ForRead)).Name}";
                    names = $"{Name(_a)},{Name(_b)},{Name(_c)}";
                    Log($"Route: A {Name(_a)} -({_ab.Count} ducts)- B {Name(_b)} -({_bc.Count} ducts)- C {Name(_c)}");
                    break;
                }
                if (names != null) break;
            }
            Require(names != null, "the drawing has no route A - B - C of straight ducts with plain joints");

            Point3d a = Loc(tr, _a), b = Loc(tr, _b), c = Loc(tr, _c);
            Vector3d da = (a - b).GetNormal() * 20, dc = (c - b).GetNormal() * 20;
            _extA = new Point2d((a + da).X, (a + da).Y); _extC = new Point2d((c + dc).X, (c + dc).Y);
            _alignment = Alignment.Create(civil, "STRFIX_ALIGN_" + Guid.NewGuid().ToString("N")[..6], ObjectId.Null, db.Clayer,
                civil.Styles.AlignmentStyles[0], civil.Styles.LabelSetStyles.AlignmentLabelSetStyles[0]);
            Alignment al = (Alignment)tr.GetObject(_alignment, OpenMode.ForWrite);
            // As the user's alignments do: a vertex at each manhole and at each joint of the ducts (walks go out from B).
            List<Point3d> pis = new() { a + da, a };
            pis.AddRange(_ab.Take(_ab.Count - 1).Select(l => l.Far).Reverse());
            pis.Add(b);
            pis.AddRange(_bc.Take(_bc.Count - 1).Select(l => l.Far));
            pis.Add(c); pis.Add(c + dc);
            _pisBefore = pis.Count;
            AlignmentLine prev = null;
            for (int i = 0; i + 1 < pis.Count; i++)
            {
                Point3d p0 = new(pis[i].X, pis[i].Y, 0), p1 = new(pis[i + 1].X, pis[i + 1].Y, 0);
                prev = prev == null ? al.Entities.AddFixedLine(p0, p1) : al.Entities.AddFixedLine(prev.EntityId, p0, p1);
            }
            _startStation = al.StartingStation;
            tr.Commit();
        }

        // The user's move: A and B shifted (each its own transaction, as a MOVE is); the ducts connected to them follow.
        // A 0.40 m level step at the first plain joint of A-B, as found in the user's drawing 008106 (CMH-98 - CMH-99).
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            Leg first = _ab[0];
            Pipe p = (Pipe)tr.GetObject(first.Id, OpenMode.ForWrite);
            bool farIsEnd = p.EndPoint.DistanceTo(first.Far) < 1e-6;
            if (farIsEnd) p.EndPoint = p.EndPoint + new Vector3d(0, 0, 0.4); else p.StartPoint = p.StartPoint + new Vector3d(0, 0, 0.4);
            tr.Commit();
            Log("Level step of 0.40 m made at the first joint of A-B");
        }
        Move(db, _a, new Vector3d(0, 3, 0));
        Move(db, _b, new Vector3d(2, -4, 0));
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            Centres.Clear();
            foreach (ObjectId id in new[] { _a, _b, _c }) Centres[id] = Loc(tr, id);
            Before.Clear();
            foreach (Leg l in _ab.Concat(_bc))
            {
                Pipe p = (Pipe)tr.GetObject(l.Id, OpenMode.ForRead);
                Before[l.Id] = (p.StartPoint, p.EndPoint);
            }
            tr.Commit();
        }
        Log($"STRAIGHTEN-NAMES {names}");
    });

    // The product's operation, as C3DPROSTRAIGHTEN runs it after its prompts, on the manholes SETUP found.
    private static void Straighten(bool apply, params ObjectId[] ids) => Straighten(apply, true, ids);
    private static void Straighten(bool apply, bool alignments, params ObjectId[] ids)
    {
        var s = new C3DProTools.Features.Networks.Civil3D.StraightenSettings { Structures = ids.Select(i => i.Handle.ToString()).ToList(), StraightenAlignments = alignments };
        var result = C3DProTools.Features.Networks.Civil3D.StraightenOperation.Run(Doc, s, apply);
        Log(result.Text(Path.GetFileName(Doc.Name)));
    }

    [CommandMethod("C3DPROSTRAIGHTENREPORTABC", CommandFlags.Modal)]
    public void ReportAbc() => Guard("REPORT", () => Straighten(false, _a, _b, _c));

    [CommandMethod("C3DPROSTRAIGHTENAPPLYABC", CommandFlags.Modal)]
    public void ApplyAbc() => Guard("APPLY", () => Straighten(true, _a, _b, _c));

    [CommandMethod("C3DPROSTRAIGHTENAPPLYNOALIGN", CommandFlags.Modal)]
    public void ApplyNoAlign() => Guard("APPLY", () => Straighten(true, false, _a, _b, _c));

    [CommandMethod("C3DPROSTRAIGHTENVERIFYNOALIGN", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
    public void VerifyNoAlign() => Guard("NOALIGN", () =>
    {
        using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
        CheckRun(tr, _ab, Loc(tr, _a), Loc(tr, _b));
        Require(((Alignment)tr.GetObject(_alignment, OpenMode.ForRead)).Entities.Count == _pisBefore - 1, "the alignment changed with alignments turned off");
        tr.Commit();
        Log(_failed ? "STRAIGHTEN-FAIL (an earlier step failed)" : "STRAIGHTEN-NOALIGN-PASS");
    });

    [CommandMethod("C3DPROSTRAIGHTENAPPLYAC", CommandFlags.Modal)]
    public void ApplyAc() => Guard("APPLY", () => Straighten(true, _a, _c));

    // Your crash 2026-11-29: a duct attached to a structure that is not in its network's own structure list. C is copied (a
    // clone is not in the list), the last B-C duct is moved from C to the copy, and A, B and the copy are straightened.
    [CommandMethod("C3DPROSTRAIGHTENNONMEMBER", CommandFlags.Modal)]
    public void NonMember() => Guard("NONMEMBER", () =>
    {
        Database db = Doc.Database;
        ObjectId copy;
        using (DocumentLock docLock = Doc.LockDocument())
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            Structure c = (Structure)tr.GetObject(_c, OpenMode.ForRead);
            Network n = (Network)tr.GetObject(c.NetworkId, OpenMode.ForRead);
            copy = C3DProTools.PartCopy.Structure(tr, n, ObjectId.Null, ObjectId.Null, c, c.Location, c.Rotation, out _);
            Require(!n.GetStructureIds().Contains(copy), "the copy is in the network's list; the case is not reproduced");
            Leg last = _bc[^1];
            Pipe p = (Pipe)tr.GetObject(last.Id, OpenMode.ForWrite);
            bool atStart = p.StartStructureId == _c;
            Point3d s0 = p.StartPoint, e0 = p.EndPoint;
            p.Disconnect(atStart ? ConnectorPositionType.Start : ConnectorPositionType.End);
            try { p.ConnectToStructure(atStart ? ConnectorPositionType.Start : ConnectorPositionType.End, copy, false); } catch (Exception) { }
            p.StartPoint = s0; p.EndPoint = e0;
            Require((atStart ? p.StartStructureId : p.EndStructureId) == copy, "the duct could not be attached to the copy");
            tr.Commit();
        }
        var set = new C3DProTools.Features.Networks.Civil3D.StraightenSettings { Structures = new[] { _a, _b, copy }.Select(i => i.Handle.ToString()).ToList() };
        var result = C3DProTools.Features.Networks.Civil3D.StraightenOperation.Run(Doc, set, false);
        Log(result.Text(Path.GetFileName(Doc.Name)));
        Require(result.Runs.Count == 2, $"expected 2 runs through the copy, found {result.Runs.Count}");
        Log("STRAIGHTEN-NONMEMBER-PASS");
    });

    private static void Move(Database db, ObjectId id, Vector3d by)
    {
        using Transaction tr = db.TransactionManager.StartTransaction();
        Structure st = (Structure)tr.GetObject(id, OpenMode.ForWrite);
        st.Location += by;
        foreach (Leg l in _ab.Concat(_bc))
        {
            Pipe p = (Pipe)tr.GetObject(l.Id, OpenMode.ForRead);
            if (l.Ss == id) Require(p.StartPoint.DistanceTo(l.Start + by) < 1e-3, $"{p.Name} did not follow {st.Name}");
            if (l.Es == id) Require(p.EndPoint.DistanceTo(l.End + by) < 1e-3, $"{p.Name} did not follow {st.Name}");
        }
        tr.Commit();
    }

    [CommandMethod("C3DPROSTRAIGHTENVERIFY1", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
    public void Verify1() => Guard("VERIFY1", () =>
    {
        using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
        Point3d a = Loc(tr, _a), b = Loc(tr, _b), c = Loc(tr, _c);
        Require(a.DistanceTo(Centres[_a]) < 1e-9 && b.DistanceTo(Centres[_b]) < 1e-9 && c.DistanceTo(Centres[_c]) < 1e-9, "a chosen manhole moved");
        CheckRun(tr, _ab, a, b);
        CheckRun(tr, _bc, b, c);
        CheckAlignment(tr, new[] { _extA, P2(a), P2(b), P2(c), _extC });
        tr.Commit();
        Log(_failed ? "STRAIGHTEN-FAIL (an earlier step failed)" : "STRAIGHTEN-PASS1");
    });

    [CommandMethod("C3DPROSTRAIGHTENVERIFYUNDO", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
    public void VerifyUndo() => Guard("UNDO", () =>
    {
        using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
        foreach (Leg l in _ab.Concat(_bc))
        {
            Pipe p = (Pipe)tr.GetObject(l.Id, OpenMode.ForRead);
            Require(p.StartPoint.DistanceTo(Before[l.Id].start) < 1e-6 && p.EndPoint.DistanceTo(Before[l.Id].end) < 1e-6, $"UNDO did not put {p.Name} back");
        }
        Require(((Alignment)tr.GetObject(_alignment, OpenMode.ForRead)).Entities.Count == _pisBefore - 1, "UNDO did not put the alignment back");
        tr.Commit();
        Log(_failed ? "STRAIGHTEN-FAIL (an earlier step failed)" : "STRAIGHTEN-UNDO-PASS");
    });

    [CommandMethod("C3DPROSTRAIGHTENVERIFY2", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
    public void Verify2() => Guard("VERIFY2", () =>
    {
        using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
        Point3d a = Loc(tr, _a), b = Loc(tr, _b), c = Loc(tr, _c);
        Require(OffLine(b, a, c) < 1e-3, $"B (between, not chosen) is {OffLine(b, a, c):0.0000} m off the line A-C");
        Require(Math.Abs(b.Z - Centres[_b].Z) < 1e-6, "B changed level");
        Log($"B moved {Plan(b, Centres[_b]):0.000} m onto the line A-C");
        CheckRun(tr, _ab, a, c);
        CheckRun(tr, _bc, a, c);
        CheckAlignment(tr, new[] { _extA, P2(a), P2(c), _extC });
        tr.Commit();
        Log(_failed ? "STRAIGHTEN-FAIL (an earlier step failed)" : "STRAIGHTEN-PASS2");
    });

    private static void CheckRun(Transaction tr, List<Leg> run, Point3d a, Point3d b)
    {
        double worst = 0;
        foreach (Leg l in run)
        {
            Pipe p = (Pipe)tr.GetObject(l.Id, OpenMode.ForRead);
            (Point3d start, Point3d end) was = Before[l.Id];
            foreach (Point3d e in new[] { p.StartPoint, p.EndPoint })
                Require(OffLine(e, a, b) < 1e-3, $"{p.Name}: an end is {OffLine(e, a, b):0.0000} m off the line between its manholes");
            Require(Math.Abs(p.StartPoint.Z - was.start.Z) < 1e-6 && Math.Abs(p.EndPoint.Z - was.end.Z) < 1e-6, $"{p.Name} changed Z");
            Require(p.StartStructureId == l.Ss && p.EndStructureId == l.Es, $"{p.Name} lost or changed a structure connection");
            worst = Math.Max(worst, Math.Max(Plan(p.StartPoint, was.start), Plan(p.EndPoint, was.end)));
            // An end at a structure keeps its plan distance from the structure's centre.
            foreach ((ObjectId at, Point3d now, Point3d old) in new[] { (l.Ss, p.StartPoint, was.start), (l.Es, p.EndPoint, was.end) })
            {
                if (at.IsNull) continue;
                double before = Plan(old, Centres[at]), after = Plan(now, Loc(tr, at));
                Require(Math.Abs(before - after) < 1e-3, $"{p.Name}: its end at a structure was {before:0.000} m from the centre, now {after:0.000} m");
            }
            // A plain joint still meets the duct it met before (within the gap it had).
            foreach ((ObjectId at, Point3d now, Point3d old) in new[] { (l.Ss, p.StartPoint, was.start), (l.Es, p.EndPoint, was.end) })
            {
                if (!at.IsNull) continue;
                foreach (Leg m in run.Where(m => m.Id != l.Id))
                    foreach ((Point3d mOld, bool mStart) in new[] { (Before[m.Id].start, true), (Before[m.Id].end, false) })
                    {
                        double gap = Plan(mOld, old);
                        if (gap >= 0.05) continue;
                        Pipe q = (Pipe)tr.GetObject(m.Id, OpenMode.ForRead);
                        Require(Plan(mStart ? q.StartPoint : q.EndPoint, now) <= gap + 1e-3, $"{p.Name} and {q.Name} no longer meet at their joint");
                    }
            }
        }
        Log($"Run checked: {run.Count} ducts on the line, Z, connections and joints kept; largest move {worst:0.000} m");
    }

    private static void CheckAlignment(Transaction tr, Point2d[] want)
    {
        Alignment al = (Alignment)tr.GetObject(_alignment, OpenMode.ForRead);
        List<Point2d> pis = new();
        for (int i = 0; i < al.Entities.Count; i++)
        {
            AlignmentLine line = (AlignmentLine)al.Entities.GetEntityByOrder(i);
            if (i == 0) pis.Add(line.StartPoint);
            pis.Add(line.EndPoint);
        }
        Require(pis.Count == want.Length && pis.Zip(want).All(z => z.First.GetDistanceTo(z.Second) < 1e-3),
            $"alignment has {pis.Count} vertices, wanted {want.Length}: " + string.Join(" ", pis.Zip(want).Select(z => z.First.GetDistanceTo(z.Second).ToString("0.000"))));
        Require(Math.Abs(al.StartingStation - _startStation) < 1e-6, "the alignment's start station changed");
        foreach (Leg l in _ab.Concat(_bc))
        {
            Pipe p = (Pipe)tr.GetObject(l.Id, OpenMode.ForRead);
            foreach (Point3d e in new[] { p.StartPoint, p.EndPoint })
            {
                double off = pis.Zip(pis.Skip(1)).Min(seg => new LineSegment2d(seg.First, seg.Second).GetDistanceTo(new Point2d(e.X, e.Y)));
                Require(off < 1e-3, $"{p.Name} is {off:0.0000} m off the alignment");
            }
        }
        Log($"Alignment checked: {pis.Count} vertices through the manholes, every duct end on it");
    }

    private static Point2d P2(Point3d p) => new(p.X, p.Y);
    private static Point3d Loc(Transaction tr, ObjectId id) => ((Structure)tr.GetObject(id, OpenMode.ForRead)).Location;
    private static double Plan(Point3d a, Point3d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private static double OffLine(Point3d p, Point3d a, Point3d b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Abs(dx * (p.Y - a.Y) - dy * (p.X - a.X)) / Math.Sqrt(dx * dx + dy * dy);
    }
}
