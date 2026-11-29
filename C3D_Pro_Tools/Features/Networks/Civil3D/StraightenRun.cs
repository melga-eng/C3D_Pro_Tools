using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using C3DProTools.Features.Networks.Logic;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("StraightenFixture")]
#if !PUBLIC   // full edition only (see Edition.cs)
[assembly: CommandClass(typeof(C3DProTools.Features.Networks.Civil3D.StraightenCommand))]
#endif

// Straighten routes between manholes (your request 2026-11-29): after manholes are moved, the ducts between each two chosen
// manholes that are joined by a run are laid on the straight line between them, in plan only (every Z stays). Joints keep
// their share of the run; a structure on the run that was not chosen moves onto the line too; the alignment the run's joints
// lie on is made straight between the two manholes. Command C3DPROSTRAIGHTEN (no window), and Network Editor > Straighten.
namespace C3DProTools.Features.Networks.Civil3D
{
    /// <summary>What to straighten. The window and the command only fill this.</summary>
    internal sealed class StraightenSettings
    {
        /// <summary>The chosen manholes (handles). Runs are straightened between any two of them that a run of pipes joins.</summary>
        public List<string> Structures { get; set; } = new List<string>();
        /// <summary>Also make the alignments the runs follow straight between the manholes.</summary>
        public bool StraightenAlignments { get; set; } = true;
        /// <summary>An alignment follows a run when every joint of the run lies within this plan distance of it (m).</summary>
        public double AlignmentTolerance { get; set; } = 1.0;
        /// <summary>Alignment vertices within this distance of a manhole's centre are its old vertex and are replaced (m).</summary>
        public double ManholeRadius { get; set; } = 10.0;
        /// <summary>Pipe ends closer than this in plan (m) count as joined when no structure joins them...</summary>
        public double JointGap { get; set; } = 0.05;
        /// <summary>...and no further apart in level than this (m): a level step from editing inverts, not another duct above.</summary>
        public double JointStep { get; set; } = 1.5;
        /// <summary>
        /// How many structures that were not chosen a run may pass (each moved onto the line). More, and the run is left alone:
        /// two chosen manholes far apart along a route must not pull every manhole between them onto one line.
        /// </summary>
        public int MaxBetween { get; set; } = 1;
        /// <summary>A run whose points would all move less than this (m) is already straight and left alone.</summary>
        public double MinMove { get; set; } = 0.001;
        /// <summary>Only these runs (by <see cref="StraightenRunPlan.Key"/>); empty: every run found. Set by the window's preview.</summary>
        public List<string> OnlyRuns { get; set; } = new List<string>();
    }

    internal sealed class StraightenLeg
    {
        public ObjectId Pipe;
        public string Name;
        public int StartStop, EndStop;
        public ObjectId StartStructure, EndStructure;
    }

    /// <summary>One run between two chosen manholes, as found and as it would be straightened.</summary>
    internal sealed class StraightenRunPlan
    {
        public ObjectId From, To, Network;
        public string FromName, ToName, NetworkName;
        public List<StraightenLeg> Legs = new List<StraightenLeg>();
        public List<RouteStop> Stops = new List<RouteStop>();
        public P3[] NewStops;
        /// <summary>Structures on the run that were not chosen (moved onto the line), with their stop index.</summary>
        public List<(ObjectId id, string name, int stop)> Between = new List<(ObjectId, string, int)>();
        public double MaxMove;
        public List<string> Alignments = new List<string>();
        /// <summary>The alignments this run follows (the closest within the tolerance).</summary>
        public List<ObjectId> FollowedBy = new List<ObjectId>();
        /// <summary>Why the run is left alone; null when it can be straightened.</summary>
        public string Problem;
        public bool AlreadyStraight;
        public string Outcome;

        public string Key => string.Join("+", Legs.Select(l => l.Pipe.Handle.ToString()).OrderBy(h => h, StringComparer.Ordinal));
        public bool CanApply => Problem == null && !AlreadyStraight && NewStops != null;
        public string Title => $"{FromName} - {ToName} ({NetworkName})";
    }

    internal sealed class StraightenResult
    {
        public bool Applied;
        public List<StraightenRunPlan> Runs = new List<StraightenRunPlan>();
        public List<string> Notes = new List<string>();
        public int PipesMoved, StructuresMoved, AlignmentsChanged, RunsStraightened, RunsFailed;

        public string Text(string drawing)
        {
            StringBuilder b = new StringBuilder();
            b.AppendLine($"C3DPROSTRAIGHTEN {(Applied ? "Apply" : "Report")} on {drawing}: {Runs.Count} run(s) between the chosen manholes");
            foreach (StraightenRunPlan r in Runs)
            {
                string state = r.Outcome ?? (r.Problem != null ? "left alone: " + r.Problem
                    : r.AlreadyStraight ? "already straight"
                    : $"would move {r.Legs.Count} pipe(s), up to {r.MaxMove:0.000} m");
                b.AppendLine($"Run {r.Title}: {r.Legs.Count} pipe(s), {state}");
                // Not indented: the command line shows these too (it shows only unindented lines).
                foreach (var (_, name, _) in r.Between) b.AppendLine($"- structure between: {name} (moved onto the line, Z kept)");
                foreach (string a in r.Alignments) b.AppendLine($"- alignment: {a}");
            }
            foreach (string n in Notes) b.AppendLine(n);
            if (Applied)
                b.AppendLine($"Straightened {RunsStraightened} run(s): {PipesMoved} pipe(s) moved, {StructuresMoved} structure(s) moved, {AlignmentsChanged} alignment(s) made straight; " +
                             $"{RunsFailed} run(s) failed and were left as they were. Every Z kept. One UNDO reverses it.");
            return b.ToString();
        }
    }

    internal static class StraightenOperation
    {
        private const int MaxPipesPerRun = 500;

        private sealed class PipeRec
        {
            public ObjectId Id;
            public string Name;
            public Point3d Start, End;
            public ObjectId StartStructure, EndStructure;
            public bool Curved, Reference;
        }

        private sealed class StructRec
        {
            public ObjectId Id, Network;
            public string Name;
            public Point3d Location;
            public StructureFootprint Footprint;
            public bool Reference;
        }

        /// <summary>The drawing's network: its pipes and structures, read once.</summary>
        private sealed class NetData
        {
            public string Name;
            public List<PipeRec> Pipes = new List<PipeRec>();
            public Dictionary<ObjectId, StructRec> Structures = new Dictionary<ObjectId, StructRec>();
            /// <summary>The read transaction, for structures a pipe is attached to that are not in the network's own list.</summary>
            public Transaction Tr;

            /// <summary>
            /// The structure, read once. A pipe can be attached to a structure missing from its network's own structure list
            /// (cloned or imported parts); it is read on demand. Null when the id is not a live structure.
            /// </summary>
            public StructRec Get(ObjectId id)
            {
                if (id.IsNull) return null;
                if (Structures.TryGetValue(id, out StructRec rec)) return rec;
                rec = null;
                try
                {
                    if (Tr != null && id.IsValid && !id.IsErased && Tr.GetObject(id, OpenMode.ForRead) is Structure st) rec = Rec(st);
                }
                catch (System.Exception ex) when (ex is Autodesk.AutoCAD.Runtime.Exception || ex is ObjectDisposedException || ex is InvalidOperationException) { }
                Structures[id] = rec;
                return rec;
            }

            public static StructRec Rec(Structure st) => new StructRec
            {
                Id = st.ObjectId, Network = st.NetworkId, Name = st.Name, Location = st.Location, Footprint = StructureFootprint.Of(st),
                Reference = st.IsReferenceObject || st.IsReferenceSubObject
            };

            /// <summary>The structure a pipe end is at: the one it is attached to, else one whose footprint holds the end.</summary>
            private readonly Dictionary<(ObjectId, bool), ObjectId> _at = new Dictionary<(ObjectId, bool), ObjectId>();

            public ObjectId StructureAt(PipeRec p, bool atStart)
            {
                if (!_at.TryGetValue((p.Id, atStart), out ObjectId id)) _at[(p.Id, atStart)] = id = Find(p, atStart);
                return id;
            }

            private ObjectId Find(PipeRec p, bool atStart)
            {
                ObjectId attached = atStart ? p.StartStructure : p.EndStructure;
                if (Get(attached) != null) return attached;
                Point3d end = atStart ? p.Start : p.End;
                StructRec best = null;
                double bestD = double.MaxValue;
                foreach (StructRec s in Structures.Values)
                {
                    if (s == null || s.Footprint == null || !s.Footprint.Contains(end)) continue;
                    double d = Plan(s.Location, end);
                    if (d < bestD) { bestD = d; best = s; }
                }
                return best?.Id ?? ObjectId.Null;
            }
        }

        /// <summary>Finds the runs between the chosen manholes and, when <paramref name="apply"/>, straightens them (one UNDO).</summary>
        public static StraightenResult Run(Document doc, StraightenSettings s, bool apply)
        {
            Database db = doc.Database;
            StraightenResult result = new StraightenResult();
            Dictionary<ObjectId, NetData> nets = new Dictionary<ObjectId, NetData>();
            List<(ObjectId id, List<P2> pis, string name, string skip)> alignments = new List<(ObjectId, List<P2>, string, string)>();

            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                HashSet<ObjectId> chosen = new HashSet<ObjectId>();
                foreach (string h in s.Structures ?? new List<string>())
                {
                    if (!TryId(db, h, out ObjectId id) || !(tr.GetObject(id, OpenMode.ForRead) is Structure st)) { result.Notes.Add($"{h} is not a structure in this drawing; left out."); continue; }
                    chosen.Add(id);
                    if (!nets.ContainsKey(st.NetworkId)) nets[st.NetworkId] = ReadNetwork(tr, st.NetworkId);
                }
                if (chosen.Count < 2) { result.Notes.Add("Choose two or more manholes: runs are straightened between them."); return result; }

                List<StraightenRunPlan> runs = new List<StraightenRunPlan>();
                HashSet<string> keys = new HashSet<string>();
                foreach (ObjectId a in chosen)
                {
                    NetData net = nets[((Structure)tr.GetObject(a, OpenMode.ForRead)).NetworkId];
                    foreach ((PipeRec p, bool atStart) in PipesAt(net, a, null))
                    {
                        StraightenRunPlan run = Walk(net, a, p, atStart, chosen, s.JointGap, s.JointStep, out string deadEnd);
                        // The pipe does not lead to another chosen manhole. A run cut by a level step is named, the rest is normal.
                        if (run == null) { if (deadEnd != null && deadEnd.Contains("level step")) result.Notes.Add($"From {net.Get(a).Name}: {deadEnd}"); continue; }
                        if (keys.Add(run.Key)) runs.Add(run);
                    }
                }
                // A run through more manholes than allowed that were not chosen is left alone (it would pull them all onto one line).
                foreach (StraightenRunPlan r in runs.Where(r => r.Between.Count > s.MaxBetween))
                    r.Problem = $"it passes {r.Between.Count} structures you did not choose ({string.Join(", ", r.Between.Take(6).Select(b => b.name))}{(r.Between.Count > 6 ? ", ..." : "")}); " +
                                $"at most {s.MaxBetween} is moved onto the line. Choose the manholes between to straighten it";

                // Two separate runs between the same two manholes would end up on the same line.
                List<StraightenRunPlan> valid = runs.Where(r => r.Problem == null).ToList();
                foreach (var pair in valid.GroupBy(r => r.From.Handle.Value < r.To.Handle.Value ? (r.From, r.To) : (r.To, r.From)).Where(g => g.Count() > 1))
                    foreach (StraightenRunPlan r in pair) r.Problem = $"{pair.Count()} separate runs join these two manholes; straightening would lay them on one line";

                // Runs that share a pipe or a structure between (through a junction nobody chose) would move the same parts twice.
                valid = runs.Where(r => r.Problem == null).ToList();
                foreach (StraightenRunPlan r in valid)
                {
                    StraightenRunPlan other = valid.FirstOrDefault(o => o != r && (o.Legs.Any(l => r.Legs.Any(m => m.Pipe == l.Pipe)) || o.Between.Any(b => r.Between.Any(c => c.id == b.id))));
                    if (other != null) r.Problem = $"it shares pipes or a structure with the run {other.Title}; choose the manhole at the junction too";
                }
                foreach (StraightenRunPlan r in runs)
                {
                    NetData net = nets[r.Network];
                    if (r.Problem == null && net.Pipes.Any(p => p.Curved && r.Legs.Any(l => l.Pipe == p.Id))) r.Problem = "the run has a curved pipe";
                    if (r.Problem == null && (net.Pipes.Any(p => p.Reference && r.Legs.Any(l => l.Pipe == p.Id)) || net.Get(r.From).Reference))
                        r.Problem = "it comes from a data shortcut; change it in its source drawing";
                    if (r.Problem != null) continue;
                    P3 ca = P(net.Get(r.From).Location), cb = P(net.Get(r.To).Location);
                    r.NewStops = RouteStraighten.Straighten(ca, cb, r.Stops, out string problem);
                    if (r.NewStops == null) { r.Problem = problem; continue; }
                    // A structure on the run goes to its own point on the line (its centre stop).
                    r.MaxMove = RouteStraighten.MaxMove(r.Stops, r.NewStops);
                    r.AlreadyStraight = r.MaxMove < s.MinMove;
                }
                if (s.OnlyRuns != null && s.OnlyRuns.Count > 0)
                {
                    HashSet<string> only = new HashSet<string>(s.OnlyRuns);
                    runs.RemoveAll(r => !only.Contains(r.Key));
                }
                result.Runs = runs.OrderBy(r => r.NetworkName).ThenBy(r => r.FromName).ToList();

                if (s.StraightenAlignments)
                    foreach (ObjectId id in AlignmentIds(db))
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is Alignment al)) continue;
                        alignments.Add((id, PisOf(al, out string skip), al.Name, skip));
                    }
                foreach (StraightenRunPlan r in result.Runs.Where(r => r.CanApply))
                {
                    // Only the closest alignment (and any as close, within 5 cm): a parallel one a little further is not touched.
                    var near = alignments.Where(a => a.pis != null).Select(a => (a.id, a.name, a.skip, off: RouteStraighten.JointOffset(a.pis, r.Stops)))
                                         .Where(a => a.off <= s.AlignmentTolerance).ToList();
                    if (near.Count == 0) continue;
                    double best = near.Min(a => a.off);
                    foreach (var a in near.Where(a => a.off <= best + 0.05))
                    {
                        r.FollowedBy.Add(a.id);
                        r.Alignments.Add(a.skip == null ? $"{a.name} (made straight between the manholes; joints up to {a.off:0.000} m off it)" : $"{a.name} (left as it is: {a.skip})");
                    }
                }
                foreach (StraightenRunPlan r in result.Runs.Where(r => r.CanApply && r.Alignments.Count == 0 && s.StraightenAlignments))
                {
                    if (RouteStraighten.PlainJoints(r.Stops).Count == 0) { r.Alignments.Add("none: the run has no plain joint to tell which alignment it follows"); continue; }
                    // The nearest alignment, so a near miss is visible (ducts drawn off the alignment by more than the tolerance).
                    var near = alignments.Where(a => a.pis != null).Select(a => (a.name, off: RouteStraighten.JointOffset(a.pis, r.Stops))).OrderBy(a => a.off).FirstOrDefault();
                    r.Alignments.Add(near.name != null && near.off < 5
                        ? $"none followed (left as it is): the nearest, {near.name}, is up to {near.off:0.000} m from the run's joints; the limit is {s.AlignmentTolerance:0.###} m"
                        : "none found along the run's joints");
                }
                tr.Commit();
            }
            if (!apply || !result.Runs.Any(r => r.CanApply)) return result;

            result.Applied = true;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (StraightenRunPlan r in result.Runs.Where(r => r.CanApply))
                {
                    // Each run is all or nothing: a pipe that cannot be placed undoes the run's other changes.
                    using (Transaction one = db.TransactionManager.StartTransaction())
                    {
                        try
                        {
                            foreach ((ObjectId id, string name, int stop) in r.Between)
                            {
                                Structure st = (Structure)one.GetObject(id, OpenMode.ForWrite);
                                P3 to = r.NewStops[stop];
                                st.Location = new Point3d(to.X, to.Y, st.Location.Z);
                            }
                            foreach (StraightenLeg leg in r.Legs)
                            {
                                Pipe pipe = (Pipe)one.GetObject(leg.Pipe, OpenMode.ForWrite);
                                PlaceEnds(pipe, Pt(r.NewStops[leg.StartStop]), Pt(r.NewStops[leg.EndStop]), leg);
                            }
                            one.Commit();
                            r.Outcome = $"straightened: {r.Legs.Count} pipe(s) moved up to {r.MaxMove:0.000} m" + (r.Between.Count > 0 ? $", {r.Between.Count} structure(s) between moved onto the line" : "");
                            result.RunsStraightened++;
                            result.PipesMoved += r.Legs.Count;
                            result.StructuresMoved += r.Between.Count;
                        }
                        catch (System.Exception ex)
                        {
                            C3DProLogger.Warn($"Straighten {r.Title} failed", ex);
                            r.Outcome = $"failed and left as it was: {ex.Message}";
                            r.Alignments.Clear();
                            result.RunsFailed++;
                        }
                    }
                }

                if (s.StraightenAlignments)
                    foreach ((ObjectId id, List<P2> pis, string name, string skip) in alignments.Where(a => a.pis != null && a.skip == null))
                    {
                        List<StraightenRunPlan> along = result.Runs.Where(r => r.Outcome != null && r.Outcome.StartsWith("straightened") && r.FollowedBy.Contains(id)).ToList();
                        if (along.Count == 0) continue;
                        List<P2> now = pis;
                        foreach (StraightenRunPlan r in along)
                        {
                            NetData net = nets[r.Network];
                            now = RouteStraighten.ReplaceRun(now, r.Stops, P2.Of(P(net.Get(r.From).Location)), P2.Of(P(net.Get(r.To).Location)), s.ManholeRadius);
                        }
                        using (Transaction one = db.TransactionManager.StartTransaction())
                        {
                            try
                            {
                                Alignment al = (Alignment)one.GetObject(id, OpenMode.ForWrite);
                                Rebuild(al, now);
                                one.Commit();
                                result.AlignmentsChanged++;
                                double worst = along.SelectMany(r => r.NewStops).Max(p => RouteStraighten.Project(now, new P2(p.X, p.Y)).Offset);
                                result.Notes.Add($"Alignment {name}: {pis.Count} -> {now.Count} vertices; the moved ducts lie within {worst:0.000} m of it. Its profiles keep their stations; check them (TOP, EG).");
                            }
                            catch (System.Exception ex)
                            {
                                C3DProLogger.Warn($"Straighten: alignment {name} failed", ex);
                                result.Notes.Add($"Alignment {name} could not be changed ({ex.Message}); it is left as it was.");
                            }
                        }
                    }
                tr.Commit();
            }
            return result;
        }

        // ---------- Finding the runs ----------

        private static NetData ReadNetwork(Transaction tr, ObjectId netId)
        {
            Network n = (Network)tr.GetObject(netId, OpenMode.ForRead);
            NetData d = new NetData { Name = n.Name, Tr = tr };
            foreach (ObjectId id in n.GetStructureIds().Live())
                if (tr.GetObject(id, OpenMode.ForRead) is Structure st)
                    d.Structures[id] = NetData.Rec(st);
            foreach (ObjectId id in n.GetPipeIds().Live())
                if (tr.GetObject(id, OpenMode.ForRead) is Pipe p)
                    d.Pipes.Add(new PipeRec
                    {
                        Id = id, Name = p.Name, Start = p.StartPoint, End = p.EndPoint, StartStructure = p.StartStructureId, EndStructure = p.EndStructureId,
                        Curved = p.SubEntityType == PipeSubEntityType.Curved, Reference = p.IsReferenceObject || p.IsReferenceSubObject
                    });
            return d;
        }

        /// <summary>The pipes with an end at the structure (attached, or lying inside it), and which end.</summary>
        private static IEnumerable<(PipeRec pipe, bool atStart)> PipesAt(NetData net, ObjectId structure, HashSet<ObjectId> visited)
        {
            foreach (PipeRec p in net.Pipes)
            {
                if (visited != null && visited.Contains(p.Id)) continue;
                if (net.StructureAt(p, true) == structure) yield return (p, true);
                else if (net.StructureAt(p, false) == structure) yield return (p, false);
            }
        }

        /// <summary>
        /// Follows the pipes from manhole <paramref name="a"/> along <paramref name="first"/> until another chosen manhole: through
        /// plain joints (ends within the joint gap, no structure) and through structures that were not chosen (taking the
        /// straightest way on). Null when it ends anywhere else.
        /// </summary>
        private static StraightenRunPlan Walk(NetData net, ObjectId a, PipeRec first, bool firstAtStart, HashSet<ObjectId> chosen, double gap, double step, out string deadEnd)
        {
            deadEnd = null;
            StraightenRunPlan run = new StraightenRunPlan { From = a, FromName = net.Get(a).Name, Network = net.Get(a).Network, NetworkName = net.Name };
            HashSet<ObjectId> visited = new HashSet<ObjectId>();
            PipeRec cur = first;
            bool nearIsStart = firstAtStart;
            run.Stops.Add(new RouteStop(P(End(cur, nearIsStart)), false));
            while (true)
            {
                if (!visited.Add(cur.Id) || run.Legs.Count >= MaxPipesPerRun) { deadEnd = "loop"; return null; }
                int near = run.Stops.Count - 1;
                Point3d farPoint = End(cur, !nearIsStart);
                run.Stops.Add(new RouteStop(P(farPoint), false));
                int far = run.Stops.Count - 1;
                run.Legs.Add(new StraightenLeg
                {
                    Pipe = cur.Id, Name = cur.Name, StartStop = nearIsStart ? near : far, EndStop = nearIsStart ? far : near,
                    StartStructure = cur.StartStructure, EndStructure = cur.EndStructure
                });
                Vector3d arriving = farPoint - End(cur, nearIsStart);

                ObjectId t = net.StructureAt(cur, !nearIsStart);
                (PipeRec pipe, bool atStart) next;
                if (!t.IsNull)
                {
                    if (t == a) { deadEnd = "loop"; return null; }
                    if (chosen.Contains(t)) { run.To = t; run.ToName = net.Get(t).Name; return run; }
                    run.Stops.Add(new RouteStop(P(net.Get(t).Location), true));
                    run.Between.Add((t, net.Get(t).Name, run.Stops.Count - 1));
                    next = Straightest(PipesAt(net, t, visited), arriving);
                }
                else
                {
                    List<(PipeRec, bool)> touching = new List<(PipeRec, bool)>();
                    foreach (PipeRec p in net.Pipes)
                    {
                        if (visited.Contains(p.Id)) continue;
                        if (Joined(p.Start, farPoint, gap, step) && net.StructureAt(p, true).IsNull) touching.Add((p, true));
                        else if (Joined(p.End, farPoint, gap, step) && net.StructureAt(p, false).IsNull) touching.Add((p, false));
                    }
                    next = Straightest(touching, arriving);
                }
                if (next.pipe == null)
                {
                    deadEnd = "dead end";
                    // A duct meeting this end in plan but at another level: say so, it is why the run stops here.
                    PipeRec stepped = t.IsNull ? net.Pipes.FirstOrDefault(p => !visited.Contains(p.Id) && (Plan(p.Start, farPoint) <= gap || Plan(p.End, farPoint) <= gap)) : null;
                    if (stepped != null)
                    {
                        double dz = Math.Abs((Plan(stepped.Start, farPoint) <= gap ? stepped.Start.Z : stepped.End.Z) - farPoint.Z);
                        if (dz > step) deadEnd = $"the run stops where {cur.Name} meets {stepped.Name}: a {dz:0.00} m level step (more than {step:0.##} m), so they are not taken as joined";
                    }
                    return null;
                }
                cur = next.pipe;
                nearIsStart = next.atStart;
                run.Stops.Add(new RouteStop(P(End(cur, nearIsStart)), false));
            }
        }

        /// <summary>Of the pipes going on, the one that turns least from the direction the run arrives in.</summary>
        private static (PipeRec pipe, bool atStart) Straightest(IEnumerable<(PipeRec pipe, bool atStart)> candidates, Vector3d arriving)
        {
            (PipeRec, bool) best = (null, false);
            double bestTurn = double.MaxValue;
            Vector2d inDir = new Vector2d(arriving.X, arriving.Y);
            foreach ((PipeRec p, bool atStart) in candidates)
            {
                Vector3d d = End(p, !atStart) - End(p, atStart);
                Vector2d outDir = new Vector2d(d.X, d.Y);
                double turn = inDir.Length < 1e-9 || outDir.Length < 1e-9 ? Math.PI : inDir.GetAngleTo(outDir);
                if (turn < bestTurn) { bestTurn = turn; best = (p, atStart); }
            }
            return best;
        }

        // ---------- Writing ----------

        /// <summary>
        /// Puts the pipe's ends at their new points and keeps its structure connections: Civil 3D can drop a connection when an
        /// end moves, and reconnecting pulls the end to the centre, so ends are placed, lost connections remade, and placed again
        /// (as Fit does). Throws when an end is not where it should be, or a connection it had is gone.
        /// </summary>
        private static void PlaceEnds(Pipe pipe, Point3d start, Point3d end, StraightenLeg leg)
        {
            Tolerance same = new Tolerance(1e-6, 1e-6);
            for (int round = 0; round < 3; round++)
            {
                if (!pipe.StartPoint.IsEqualTo(start, same)) pipe.StartPoint = start;
                if (!pipe.EndPoint.IsEqualTo(end, same)) pipe.EndPoint = end;
                bool lostStart = !leg.StartStructure.IsNull && pipe.StartStructureId != leg.StartStructure;
                bool lostEnd = !leg.EndStructure.IsNull && pipe.EndStructureId != leg.EndStructure;
                if (!lostStart && !lostEnd) break;
                if (lostStart) NetworkEditOps.ConnectEnd(pipe, ConnectorPositionType.Start, leg.StartStructure);
                if (lostEnd) NetworkEditOps.ConnectEnd(pipe, ConnectorPositionType.End, leg.EndStructure);
            }
            if (!pipe.StartPoint.IsEqualTo(start, same)) pipe.StartPoint = start;
            if (!pipe.EndPoint.IsEqualTo(end, same)) pipe.EndPoint = end;
            if (pipe.StartPoint.DistanceTo(start) > 1e-4 || pipe.EndPoint.DistanceTo(end) > 1e-4)
                throw new InvalidOperationException($"{leg.Name} did not take its new position");
            if ((!leg.StartStructure.IsNull && pipe.StartStructureId != leg.StartStructure) || (!leg.EndStructure.IsNull && pipe.EndStructureId != leg.EndStructure))
                throw new InvalidOperationException($"{leg.Name} lost its connection to a structure");
        }

        // ---------- Alignments ----------

        private static IEnumerable<ObjectId> AlignmentIds(Database db)
        {
            CivilDocument civil = CivilDocument.GetCivilDocument(db);
            HashSet<ObjectId> seen = new HashSet<ObjectId>();
            foreach (ObjectId id in civil.GetAlignmentIds()) if (seen.Add(id)) yield return id;
            foreach (ObjectId id in civil.GetSitelessAlignmentIds()) if (seen.Add(id)) yield return id;
        }

        /// <summary>
        /// The alignment's vertices when it is made of straight lines only (first line's start, then each line's end); null
        /// when it has no lines. <paramref name="skip"/> says why it cannot be rebuilt (curves, a data shortcut, ...), with the
        /// vertices still returned when they can be read, so a run it follows is named in the report.
        /// </summary>
        private static List<P2> PisOf(Alignment al, out string skip)
        {
            skip = null;
            List<P2> pis = new List<P2>();
            try
            {
                int n = al.Entities.Count;
                if (n == 0) { skip = "no geometry"; return null; }
                bool curves = false;
                for (int i = 0; i < n; i++)
                {
                    AlignmentEntity e = al.Entities.GetEntityByOrder(i);
                    if (e is AlignmentLine line)
                    {
                        P2 a = new P2(line.StartPoint.X, line.StartPoint.Y), b = new P2(line.EndPoint.X, line.EndPoint.Y);
                        if (pis.Count == 0) pis.Add(a);
                        else if (pis[pis.Count - 1].DistanceTo(a) > 1e-4) curves = true;
                        pis.Add(b);
                    }
                    else curves = true;
                }
                if (curves) skip = "it has curves or gaps; only straight-line alignments are rebuilt";
                if (pis.Count < 2) return null;
            }
            catch (System.Exception ex) when (C3DProLogger.IsProbeFailure(ex)) { skip = "its geometry could not be read"; return null; }
            if (skip == null && (al.IsReferenceObject || al.IsReferenceSubObject)) skip = "a data shortcut; change it in its source drawing";
            if (skip == null)
            {
                try { if (al.IsOffsetAlignment) skip = "an offset alignment"; } catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
                try { if (al.IsConnectedAlignment) skip = "a connected alignment"; } catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
                try { if (al.StationEquations.Count > 0) skip = "it has station equations"; } catch (System.Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
            }
            return pis;
        }

        /// <summary>Replaces the alignment's lines by fixed lines through the vertices; its start station stays.</summary>
        private static void Rebuild(Alignment al, List<P2> pis)
        {
            double startStation = al.StartingStation;
            al.Entities.Clear();
            AlignmentLine previous = null;
            for (int i = 0; i + 1 < pis.Count; i++)
            {
                Point3d a = new Point3d(pis[i].X, pis[i].Y, 0), b = new Point3d(pis[i + 1].X, pis[i + 1].Y, 0);
                previous = previous == null ? al.Entities.AddFixedLine(a, b) : al.Entities.AddFixedLine(previous.EntityId, a, b);
            }
            al.ReferencePoint = new Point2d(pis[0].X, pis[0].Y);
            al.ReferencePointStation = startStation;
        }

        // ---------- Helpers ----------

        private static Point3d End(PipeRec p, bool start) => start ? p.Start : p.End;
        private static bool Joined(Point3d a, Point3d b, double gap, double step) => Plan(a, b) <= gap && Math.Abs(a.Z - b.Z) <= step;
        private static P3 P(Point3d p) => new P3(p.X, p.Y, p.Z);
        private static Point3d Pt(P3 p) => new Point3d(p.X, p.Y, p.Z);
        private static double Plan(Point3d a, Point3d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        internal static bool TryId(Database db, string handle, out ObjectId id)
        {
            id = ObjectId.Null;
            try
            {
                if (!db.TryGetObjectId(new Handle(Convert.ToInt64(handle.Trim(), 16)), out id) || id.IsNull || id.IsErased) { id = ObjectId.Null; return false; }
                return true;
            }
            catch (System.Exception ex) when (ex is FormatException || ex is OverflowException) { return false; }
        }
    }

    public sealed class StraightenCommand
    {
        /// <summary>
        /// C3DPROSTRAIGHTEN: select the manholes (or pick them first), Enter, and the runs between them are straightened. Names:
        /// type structure names instead (Network:Name when a name is used in more than one network), for presets and tests.
        /// </summary>
        [CommandMethod("C3DPRO", "C3DPROSTRAIGHTEN", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Run()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            List<ObjectId> picked = new List<ObjectId>();
            try
            {
                PromptSelectionResult implied = ed.SelectImplied();
                if (implied.Status == PromptStatus.OK) picked.AddRange(implied.Value.GetObjectIds());
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { /* no pick set (background console) */ }

            StraightenSettings s = new StraightenSettings { StraightenAlignments = LastAlignments(doc.Database) };
            if (picked.Count == 0)
            {
                // Select the manholes straight away; Names (typed) is there for presets and tests.
                bool names = false;
                PromptSelectionOptions so = new PromptSelectionOptions { MessageForAdding = "\nSelect the manholes (2 or more) or [Names]: " };
                so.Keywords.Add("Names");
                so.KeywordInput += (o, e) => { names = true; throw new Autodesk.AutoCAD.Runtime.Exception(ErrorStatus.OK); };
                PromptSelectionResult sr = null;
                try { sr = ed.GetSelection(so); }
                catch (Autodesk.AutoCAD.Runtime.Exception) when (names) { }
                if (names)
                {
                    PromptResult nr = ed.GetString(new PromptStringOptions("\nStructure names, comma separated (Network:Name when needed): ") { AllowSpaces = true });
                    if (nr.Status != PromptStatus.OK) return;
                    picked.AddRange(ByName(doc.Database, nr.StringResult, ed));
                }
                else
                {
                    if (sr == null || sr.Status != PromptStatus.OK) return;
                    picked.AddRange(sr.Value.GetObjectIds());
                }
            }
            using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in picked)
                    if (tr.GetObject(id, OpenMode.ForRead) is Structure) s.Structures.Add(id.Handle.ToString());
                tr.Commit();
            }

            // Enter applies; Alignments switches straightening the alignments on or off (kept in the drawing for next time).
            bool apply;
            while (true)
            {
                PromptKeywordOptions mode = new PromptKeywordOptions(
                    $"\n{s.Structures.Count} manhole(s), alignments {(s.StraightenAlignments ? "straightened too" : "left as they are")} [Apply/Report/Alignments] <Apply>: ") { AllowNone = true, AppendKeywordsToMessage = false };
                mode.Keywords.Add("Apply");
                mode.Keywords.Add("Report");
                mode.Keywords.Add("Alignments");
                PromptResult mr = ed.GetKeywords(mode);
                if (mr.Status != PromptStatus.OK && mr.Status != PromptStatus.None) return;
                if (mr.StringResult == "Alignments")
                {
                    PromptKeywordOptions yn = new PromptKeywordOptions($"\nStraighten the alignments the runs follow too? [Yes/No] <{(s.StraightenAlignments ? "Yes" : "No")}>: ") { AllowNone = true, AppendKeywordsToMessage = false };
                    yn.Keywords.Add("Yes");
                    yn.Keywords.Add("No");
                    PromptResult yr = ed.GetKeywords(yn);
                    if (yr.Status != PromptStatus.OK && yr.Status != PromptStatus.None) return;
                    bool want = string.IsNullOrEmpty(yr.StringResult) ? s.StraightenAlignments : yr.StringResult == "Yes";
                    if (want != s.StraightenAlignments) { s.StraightenAlignments = want; SaveAlignments(doc, want); }
                    continue;
                }
                apply = mr.StringResult != "Report";
                break;
            }

            StraightenResult result = StraightenOperation.Run(doc, s, apply);
            if (result.Applied) ViewHelper.Regen(doc);
            ed.WriteMessage("\n" + RunReport.Write(result.Text(Path.GetFileName(doc.Name)), "C3DPROSTRAIGHTEN", apply ? "Apply" : "Report") + "\n");
        }

        private const string LastKey = "C3DPRO_STRAIGHTEN";

        /// <summary>The last alignments choice, kept in the drawing (on when never set).</summary>
        private static bool LastAlignments(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                bool on = true;
                if (nod.Contains(LastKey) && tr.GetObject(nod.GetAt(LastKey), OpenMode.ForRead) is Xrecord x && x.Data != null)
                    foreach (TypedValue v in x.Data) if (v.TypeCode == (short)DxfCode.Int16) on = Convert.ToInt16(v.Value) != 0;
                tr.Commit();
                return on;
            }
        }

        private static void SaveAlignments(Document doc, bool on)
        {
            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                ResultBuffer data = new ResultBuffer(new TypedValue((short)DxfCode.Int16, (short)(on ? 1 : 0)));
                if (nod.Contains(LastKey)) ((Xrecord)tr.GetObject(nod.GetAt(LastKey), OpenMode.ForWrite)).Data = data;
                else
                {
                    nod.UpgradeOpen();
                    Xrecord x = new Xrecord { Data = data };
                    nod.SetAt(LastKey, x);
                    tr.AddNewlyCreatedDBObject(x, true);
                }
                tr.Commit();
            }
        }

        private static List<ObjectId> ByName(Database db, string text, Editor ed)
        {
            List<ObjectId> found = new List<ObjectId>();
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                List<(string net, string name, ObjectId id)> all = new List<(string, string, ObjectId)>();
                foreach (ObjectId netId in CivilDocument.GetCivilDocument(db).GetPipeNetworkIds())
                    if (tr.GetObject(netId, OpenMode.ForRead) is Network n)
                        foreach (ObjectId id in n.GetStructureIds().Live())
                            if (tr.GetObject(id, OpenMode.ForRead) is Structure st) all.Add((n.Name, st.Name, id));
                foreach (string raw in (text ?? "").Split(',').Select(t => t.Trim()).Where(t => t.Length > 0))
                {
                    int colon = raw.LastIndexOf(':');
                    string net = colon > 0 ? raw.Substring(0, colon) : null, name = colon > 0 ? raw.Substring(colon + 1) : raw;
                    List<ObjectId> match = all.Where(x => string.Equals(x.name, name, StringComparison.OrdinalIgnoreCase) && (net == null || string.Equals(x.net, net, StringComparison.OrdinalIgnoreCase)))
                                              .Select(x => x.id).ToList();
                    if (match.Count == 1) found.Add(match[0]);
                    else ed.WriteMessage(match.Count == 0 ? $"\nNo structure is named {raw}." : $"\n{raw} is in {match.Count} networks; write it as Network:Name.");
                }
                tr.Commit();
            }
            return found;
        }
    }
}
