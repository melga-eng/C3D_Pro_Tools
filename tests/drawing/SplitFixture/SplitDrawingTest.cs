using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using C3DProTools.Features.Networks.Civil3D;
using C3DProTools.Features.Networks.Contracts;
using C3DProTools.Features.Shared.Contracts;
using Autodesk.Civil.DatabaseServices.Styles;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.SplitDrawingTest))]

namespace C3DProTools.DrawingTests;

/// <summary>
/// Test only, on a drawing copy through drawing-test.ps1. SETUP picks real pipes in the drawing: a straight one whose part
/// has no family (duct banks: the failure the user reported), a straight one built from a family, and a curved one, each
/// as long as possible and connected to structures where the drawing has such. APPLY splits each into three through
/// SplitCommand.SplitAt (what C3DPROSPLIT runs after its prompts). VERIFY reads the committed drawing: three pieces end to end
/// from the old start to the old end, on the old 3D line, all members of the old network, same size, style and layer,
/// the old structure connections kept, nothing else in the network changed. The script then undoes (VERIFYUNDO) and runs
/// the real command with typed answers.
/// </summary>
public sealed class SplitDrawingTest
{
    private sealed class Case
    {
        public string Kind = "";
        public ObjectId Id, Network, Ss, Es;
        public Point3d S, E;
        public string Name = "", Size = "", Layer = "";
        public ObjectId Style;
        public double Length;
        public bool Curved;
        public int NetworkPipes;
        public List<ObjectId> Pieces = new();
        public List<Point3d> Picks = new();
        public SplitStructureChoice Structure;
        /// <summary>Every other pipe's ends and every structure's place in the network, before the split.</summary>
        public Dictionary<ObjectId, (Point3d s, Point3d e, ObjectId ss, ObjectId es)> Others = new();
        public Dictionary<ObjectId, Point3d> Structures = new();
    }

    private static void Snapshot(Transaction tr, Case c)
    {
        Network n = (Network)tr.GetObject(c.Network, OpenMode.ForRead);
        foreach (ObjectId id in n.GetPipeIds())
            if (id != c.Id && !id.IsErased && tr.GetObject(id, OpenMode.ForRead) is Pipe p) c.Others[id] = (p.StartPoint, p.EndPoint, p.StartStructureId, p.EndStructureId);
        foreach (ObjectId id in n.GetStructureIds())
            if (!id.IsErased && tr.GetObject(id, OpenMode.ForRead) is Structure st) c.Structures[id] = st.Location;
    }

    private static string Name(Transaction tr, ObjectId id) => id.IsNull ? "none" : ((Structure)tr.GetObject(id, OpenMode.ForRead)).Name;

    /// <summary>Nothing else in the network moved.</summary>
    private static void Unmoved(Transaction tr, Case c)
    {
        foreach (var kv in c.Others.Where(o => Cases.All(k => k.Id != o.Key)))
        {
            Pipe p = (Pipe)tr.GetObject(kv.Key, OpenMode.ForRead);
            double ds = p.StartPoint.DistanceTo(kv.Value.s), de = p.EndPoint.DistanceTo(kv.Value.e);
            Require(ds < 1e-6 && de < 1e-6, $"another pipe moved: {p.Name} start {ds:0.000000} m, end {de:0.000000} m (start structure {Name(tr, p.StartStructureId)}, end {Name(tr, p.EndStructureId)})");
            Require(p.StartStructureId == kv.Value.ss && p.EndStructureId == kv.Value.es, $"another pipe lost a connection: {p.Name}");
        }
        foreach (var kv in c.Structures)
        {
            Structure st = (Structure)tr.GetObject(kv.Key, OpenMode.ForRead);
            Require(st.Location.DistanceTo(kv.Value) < 1e-6, $"a structure moved: {st.Name}");
        }
    }

    private static Document Doc => AcApp.DocumentManager.MdiActiveDocument;
    private const string NoStructure = "no-structure-network", WithStructures = "with-structures";
    private static readonly List<Case> Cases = new();

    private static void Log(string text)
    {
        Doc.Editor.WriteMessage("\n" + text);
        try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(Doc.Name) ?? "", "trail.txt"), DateTime.Now.ToString("HH:mm:ss ") + text + Environment.NewLine); }
        catch (Exception) { }
    }
    private static void Require(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    private static void Guard(string step, Action action)
    {
        try { action(); Log($"SPLIT-{step}-PASS"); }
        catch (Exception ex) { Log($"SPLIT-FAIL ({step}): {ex.Message}"); }
    }

    private static bool IsFamily(Transaction tr, ObjectId id)
    {
        try { return !id.IsNull && id.IsValid && !id.IsErased && tr.GetObject(id, OpenMode.ForRead) is PartFamily; }
        catch (Exception) { return false; }
    }
    private static string Safe(Func<string> get) { try { return get() ?? ""; } catch (Exception) { return ""; } }
    private static double Plan(Point3d a, Point3d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    [CommandMethod("C3DPROSPLITSETUP", CommandFlags.Modal)]
    public void Setup() => Guard("SETUP", () =>
    {
        Database db = Doc.Database;
        Cases.Clear();
        using Transaction tr = db.TransactionManager.StartTransaction();
        List<(Pipe pipe, Network net, bool family, int count, int structures)> all = new();
        foreach (ObjectId nid in CivilDocument.GetCivilDocument(db).GetPipeNetworkIds())
        {
            Network n = (Network)tr.GetObject(nid, OpenMode.ForRead);
            if (n.IsReferenceObject) continue;
            ObjectIdCollection ids = n.GetPipeIds();
            int structures = n.GetStructureIds().Count;
            foreach (ObjectId id in ids)
                if (!id.IsErased && tr.GetObject(id, OpenMode.ForRead) is Pipe p && p.Length2D > 6) all.Add((p, n, IsFamily(tr, p.PartFamilyId), ids.Count, structures));
        }
        // Connected at both ends first, then the longest.
        static int Ends(Pipe p) => (p.StartStructureId.IsNull ? 0 : 1) + (p.EndStructureId.IsNull ? 0 : 1);
        void Take(string kind, Func<(Pipe pipe, Network net, bool family, int count, int structures), bool> where)
        {
            var c = all.Where(where).OrderByDescending(x => Ends(x.pipe)).ThenByDescending(x => x.pipe.Length2D).FirstOrDefault();
            if (c.pipe == null) { Log($"SPLIT-CASE {kind}: none in this drawing"); return; }
            Pipe p = c.pipe;
            Case k = new()
            {
                Kind = kind, Id = p.ObjectId, Network = c.net.ObjectId, Ss = p.StartStructureId, Es = p.EndStructureId, S = p.StartPoint, E = p.EndPoint,
                Name = p.Name, Size = Safe(() => p.PartSizeName), Layer = p.Layer, Style = p.StyleId, Length = p.Length2D,
                Curved = p.SubEntityType == PipeSubEntityType.Curved, NetworkPipes = c.count
            };
            Snapshot(tr, k);
            Cases.Add(k);
            Log($"SPLIT-CASE {kind}: {k.Name} handle {p.Handle} in {c.net.Name}, {k.Size}, {k.Length:0.00} m, family {(c.family ? "yes" : "no")}, structures {Ends(p)}");
        }
        Take("no-family", x => !x.family && x.pipe.SubEntityType != PipeSubEntityType.Curved && x.structures > 0);
        Take("family", x => x.family && x.pipe.SubEntityType != PipeSubEntityType.Curved && x.structures > 0);
        Take("curved", x => x.pipe.SubEntityType == PipeSubEntityType.Curved && x.structures > 0);
        // A family-less pipe in a network with no structure: no real new piece can be made; the split must refuse it.
        Take(NoStructure, x => !x.family && x.pipe.SubEntityType != PipeSubEntityType.Curved && x.structures == 0);
        Require(Cases.Any(c => c.Kind == "no-family"), "no straight pipe without a family in this drawing");
        // A second family-less pipe for the real command, at 40 % of its length.
        var cmd = all.Where(x => !x.family && x.pipe.SubEntityType != PipeSubEntityType.Curved && x.structures > 0 && Cases.All(c => c.Id != x.pipe.ObjectId))
                     .OrderByDescending(x => x.pipe.Length2D).First().pipe;
        Point3d at = cmd.StartPoint + (cmd.EndPoint - cmd.StartPoint) * 0.4;
        Log($"SPLIT-COMMAND-PIPE {cmd.Handle} {cmd.Name} pick {at.X:0.000},{at.Y:0.000} ({cmd.Length2D * 0.4:0.00} m from the start)");
        // A family-less duct split with structures at the split points, copying one of its network's structures (review 1).
        Take(WithStructures, x => !x.family && x.pipe.SubEntityType != PipeSubEntityType.Curved && x.structures > 0 && !x.pipe.StartStructureId.IsNull
                                  && x.pipe.ObjectId != cmd.ObjectId && Cases.All(k => k.Id != x.pipe.ObjectId));
        // Its structure: the first structure family and size of a parts list in the drawing, as the part chooser gives it.
        Case ws = Cases.FirstOrDefault(k => k.Kind == WithStructures);
        if (ws != null)
        {
            foreach (ObjectId listId in CivilDocument.GetCivilDocument(db).Styles.PartsListSet)
            {
                foreach (PartFamily fam in C3DProTools.PartsListTools.Families(tr, listId, Autodesk.Civil.DatabaseServices.DomainType.Structure))
                {
                    var size = C3DProTools.PartsListTools.ListSizes(tr, fam).FirstOrDefault();
                    if (size.id.IsNull) continue;
                    ws.Structure = new SplitStructureChoice(DrawingObjectRef.Of(listId.Handle.ToString()), fam.GUID ?? "", fam.Name, size.name)
                    {
                        PartsListName = ((Autodesk.Civil.DatabaseServices.Styles.PartsList)tr.GetObject(listId, OpenMode.ForRead)).Name,
                        Family = DrawingObjectRef.Of(fam.ObjectId.Handle.ToString()),
                        Size = DrawingObjectRef.Of(size.id.Handle.ToString()),
                        Dimensions = size.values.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value)
                    };
                    Log($"SPLIT-STRUCTURE {fam.Name} {size.name} from {ws.Structure.PartsListName}");
                    break;
                }
                if (ws.Structure != null) break;
            }
            if (ws.Structure == null) { Cases.Remove(ws); Log("SPLIT-CASE with-structures: no structure part in any parts list"); }
        }
        tr.Commit();
    });

    [CommandMethod("C3DPROSPLITAPPLY", CommandFlags.Modal)]
    public void Apply() => Guard("APPLY", () =>
    {
        foreach (Case c in Cases)
        {
            // Two points beside the pipe (0.3 m off its chord), at a third and two thirds: the split takes them onto it.
            Vector3d side = new Vector3d(-(c.E.Y - c.S.Y), c.E.X - c.S.X, 0).GetNormal() * 0.3;
            List<Point3d> picks = new() { c.S + (c.E - c.S) / 3 + side, c.S + (c.E - c.S) * 2 / 3 + side };
            c.Picks = picks;
            SplitResult r = SplitCommand.SplitAt(Doc, c.Id, picks, out SplitPreview preview, c.Structure);
            string report = SplitCommand.Report(Doc.Database, preview, r).Trim();
            Log(report);
            if (c.Kind == NoStructure)
            {
                Require(r != null && r.PipesSplit == 0 && report.Contains("has no structure"), $"{c.Kind}: {c.Name} was not refused with the reason");
                c.Pieces = new List<ObjectId> { c.Id };
                Log("SPLIT-REFUSED-PASS");
                continue;
            }
            Require(r != null && r.PipesSplit == 1, $"{c.Kind}: {c.Name} was not split");
            c.Pieces = new List<ObjectId> { c.Id };
            foreach (DrawingObjectRef p in r.Items[0].NewPipes)
                c.Pieces.Add(Doc.Database.GetObjectId(false, new Handle(Convert.ToInt64(p.Handle, 16)), 0));
        }
    });

    [CommandMethod("C3DPROSPLITVERIFY", CommandFlags.Modal)]
    public void Verify()
    {
        foreach (Case c in Cases.Where(k => k.Kind != NoStructure)) Guard("VERIFY-" + c.Kind, () =>
        {
            using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
            Network net = (Network)tr.GetObject(c.Network, OpenMode.ForRead);
            ObjectIdCollection members = net.GetPipeIds();
            Require(c.Pieces.Count == 3, $"{c.Pieces.Count} pieces, not 3");
            int expected = c.NetworkPipes + 2 * Cases.Count(o => o.Network == c.Network && o.Kind != NoStructure);
            Require(members.Count == expected, $"network has {members.Count} pipes, not {expected}");
            List<Pipe> pieces = c.Pieces.Select(id => (Pipe)tr.GetObject(id, OpenMode.ForRead)).ToList();
            foreach (Pipe p in pieces)
            {
                Require(members.Contains(p.ObjectId), $"{p.Name} is not a member of {net.Name}");
                Require(Safe(() => p.PartSizeName) == c.Size, $"{p.Name} is {Safe(() => p.PartSizeName)}, not {c.Size}");
                Require(p.Layer == c.Layer && p.StyleId == c.Style, $"{p.Name} lost the layer or style");
                Require(p.Length2D >= c.Length / 3 - 0.5 && p.Length2D <= c.Length / 3 + 0.5, $"{p.Name} is {p.Length2D:0.00} m, not about {c.Length / 3:0.00}");
            }
            double total = pieces.Sum(p => p.Length2D);
            Require(Math.Abs(total - c.Length) < (c.Curved ? 0.02 : 1e-4), $"pieces add up to {total:0.0000} m, not {c.Length:0.0000}");
            // End to end from the old start to the old end.
            List<Pipe> chain = new() { pieces.FirstOrDefault(p => p.StartPoint.DistanceTo(c.S) < 1e-6) };
            Require(chain[0] != null, "no piece starts at the old start");
            while (chain.Count < pieces.Count)
            {
                Pipe next = pieces.FirstOrDefault(p => !chain.Contains(p) && p.StartPoint.DistanceTo(chain[^1].EndPoint) < 1e-6);
                Require(next != null, $"gap after {chain[^1].Name}");
                chain.Add(next);
            }
            Require(chain[^1].EndPoint.DistanceTo(c.E) < 1e-6, "the last piece does not end at the old end");
            Require(chain[0].StartStructureId == c.Ss, "the start structure connection was lost");
            Require(chain[^1].EndStructureId == c.Es, "the end structure connection did not move to the last piece");
            for (int i = 0; i + 1 < chain.Count; i++)
                Require(c.Kind == WithStructures
                    ? !chain[i].EndStructureId.IsNull && chain[i].EndStructureId == chain[i + 1].StartStructureId && !c.Structures.ContainsKey(chain[i].EndStructureId)
                    : chain[i].EndStructureId.IsNull && chain[i + 1].StartStructureId.IsNull,
                    c.Kind == WithStructures ? $"split point {i + 1} is not joined by a new structure" : "a split point is connected to a structure (none asked)");
            Unmoved(tr, c);
            if (!c.Curved)
            {
                using Line3d line = new Line3d(c.S, c.E);
                // Each joint exactly where its pick lies on the pipe (in plan).
                for (int i = 0; i + 1 < chain.Count; i++)
                {
                    Point3d joint = chain[i].EndPoint, pick = c.Picks[i] - (c.Picks[i] - c.S).DotProduct((c.E - c.S).GetNormal().CrossProduct(Vector3d.ZAxis).GetNormal()) * (c.E - c.S).GetNormal().CrossProduct(Vector3d.ZAxis).GetNormal();
                    Require(Plan(joint, pick) < 1e-6, $"joint {i + 1} is {Plan(joint, pick):0.000000} m from the picked point");
                }
                foreach (Pipe p in pieces)
                    Require(line.GetDistanceTo(p.StartPoint) < 1e-6 && line.GetDistanceTo(p.EndPoint) < 1e-6, $"{p.Name} is off the old line (Z or plan)");
            }
            tr.Commit();
        });
    }

    [CommandMethod("C3DPROSPLITVERIFYUNDO", CommandFlags.Modal)]
    public void VerifyUndo() => Guard("UNDO", () =>
    {
        using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
        foreach (Case c in Cases)
        {
            Network net = (Network)tr.GetObject(c.Network, OpenMode.ForRead);
            Require(net.GetPipeIds().Count == c.NetworkPipes, $"{c.Kind}: network has {net.GetPipeIds().Count} pipes after UNDO, not {c.NetworkPipes}");
            Pipe p = (Pipe)tr.GetObject(c.Id, OpenMode.ForRead);
            Require(p.StartPoint.DistanceTo(c.S) < 1e-6 && p.EndPoint.DistanceTo(c.E) < 1e-6, $"{c.Kind}: {c.Name} not back to its old ends");
            Require(p.StartStructureId == c.Ss && p.EndStructureId == c.Es, $"{c.Kind}: {c.Name} connections not back");
            foreach (ObjectId id in c.Pieces.Skip(1)) Require(id.IsErased, $"{c.Kind}: a new piece is still there after UNDO");
            Unmoved(tr, c);
        }
        tr.Commit();
    });

    /// <summary>After the real command split the command pipe once: two pieces, end to end.</summary>
    [CommandMethod("C3DPROSPLITVERIFYCMD", CommandFlags.Modal)]
    public void VerifyCommand() => Guard("COMMAND", () =>
    {
        string handle = Doc.Editor.GetString("\nCommand pipe handle: ").StringResult;
        using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
        Pipe p = (Pipe)tr.GetObject(Doc.Database.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0), OpenMode.ForRead);
        Network net = (Network)tr.GetObject(p.NetworkId, OpenMode.ForRead);
        Pipe next = net.GetPipeIds().Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead) as Pipe)
                       .FirstOrDefault(q => q != null && q.ObjectId != p.ObjectId && q.StartPoint.DistanceTo(p.EndPoint) < 1e-6);
        Log($"SPLIT-COMMAND-INFO {p.Name} member of {net.Name}: {net.GetPipeIds().Contains(p.ObjectId)}");
        Pipe near = net.GetPipeIds().Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead) as Pipe).Where(q => q != null && q.ObjectId != p.ObjectId)
                       .OrderBy(q => Math.Min(q.StartPoint.DistanceTo(p.EndPoint), q.EndPoint.DistanceTo(p.EndPoint))).First();
        Require(next != null, $"{p.Name} has no piece after it; nearest {near.Name} start {near.StartPoint.DistanceTo(p.EndPoint):0.000000} m, end {near.EndPoint.DistanceTo(p.EndPoint):0.000000} m; {p.Name} is {p.Length2D:0.00} m");
        double share = p.Length2D / (p.Length2D + next.Length2D);
        Require(Math.Abs(share - 0.4) < 0.001, $"split at {share:P1} of the length, not 40 %");
        tr.Commit();
    });

}
