using System;
using System.Collections.Generic;
using System.Linq;

// Straighten a duct route between manholes (plain maths, no Autodesk types; unit tested).
// A run is the chain of pipes between two chosen manholes A and B, listed from A to B as stops: the pipe end at A, then
// each pipe's far end and the next pipe's near end (and the centre of any structure the run passes through), last the
// pipe end at B. Straightening moves every stop in plan onto the straight line from A to B; every Z stays as it is.
namespace C3DProTools.Features.Networks.Logic
{
    internal readonly record struct P3(double X, double Y, double Z)
    {
        public double PlanDistanceTo(P3 o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
    }

    internal readonly record struct P2(double X, double Y)
    {
        public double DistanceTo(P2 o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
        public static P2 Of(P3 p) => new P2(p.X, p.Y);
    }

    /// <summary>One point of a run: a pipe end, or the centre of a structure the run passes through.</summary>
    internal readonly record struct RouteStop(P3 Point, bool IsStructure);

    /// <summary>Where a point lies along a polyline: plan station from its start, and plan distance off it.</summary>
    internal readonly record struct PolylineHit(double Station, double Offset, int Segment);

    internal static class RouteStraighten
    {
        private const double Tiny = 1e-9;

        /// <summary>
        /// The run's stops moved onto the straight line between the two manholes, in the same order (Z unchanged). Each stop
        /// keeps its share of the run's plan length: a joint 40 % of the way along the old route is 40 % along the new line.
        /// The ends at A and B go onto the line at their old distance from the manhole centre, so an end trimmed to a round
        /// manhole's wall stays at the wall. Null when it cannot be done (the reason in <paramref name="problem"/>).
        /// </summary>
        public static P3[] Straighten(P3 centreA, P3 centreB, IReadOnlyList<RouteStop> stops, out string problem)
        {
            problem = null;
            if (stops == null || stops.Count < 2) { problem = "the run has no pipe"; return null; }
            double span = centreA.PlanDistanceTo(centreB);
            if (span < 1e-6) { problem = "the two manholes are at the same place"; return null; }

            P3 endA = stops[0].Point, endB = stops[stops.Count - 1].Point;
            (double ux, double uy) = ((centreB.X - centreA.X) / span, (centreB.Y - centreA.Y) / span);
            P2 newEndA = KeepInManhole(centreA, endA, ux, uy);
            P2 newEndB = KeepInManhole(centreB, endB, -ux, -uy);
            // The ends at the manholes must still be in order along the new line (manholes moved too close together).
            if ((newEndB.X - newEndA.X) * ux + (newEndB.Y - newEndA.Y) * uy <= 1e-6)
            {
                problem = "the manholes are now too close together for the pipe ends inside them";
                return null;
            }

            double[] s = new double[stops.Count];
            for (int i = 1; i < stops.Count; i++) s[i] = s[i - 1] + stops[i - 1].Point.PlanDistanceTo(stops[i].Point);
            double total = s[stops.Count - 1];
            if (total < 1e-6) { problem = "the run has no length"; return null; }

            P3[] result = new P3[stops.Count];
            result[0] = new P3(newEndA.X, newEndA.Y, endA.Z);
            result[stops.Count - 1] = new P3(newEndB.X, newEndB.Y, endB.Z);
            for (int i = 1; i < stops.Count - 1; i++)
            {
                double t = s[i] / total;
                result[i] = new P3(newEndA.X + (newEndB.X - newEndA.X) * t, newEndA.Y + (newEndB.Y - newEndA.Y) * t, stops[i].Point.Z);
            }
            // At a structure between, the pipe ends on each side keep their exact distance from its centre (inside its walls,
            // so they stay connected); the structure itself is at its share of the run.
            for (int i = 1; i < stops.Count - 1; i++)
            {
                if (!stops[i].IsStructure) continue;
                foreach (int j in new[] { i - 1, i + 1 })
                {
                    if (stops[j].IsStructure || j == 0 || j == stops.Count - 1) continue;
                    double d = stops[i].Point.PlanDistanceTo(stops[j].Point) * (j < i ? -1 : 1);
                    result[j] = new P3(result[i].X + ux * d, result[i].Y + uy * d, stops[j].Point.Z);
                }
            }
            return result;
        }

        /// <summary>The furthest any stop moves in plan.</summary>
        public static double MaxMove(IReadOnlyList<RouteStop> stops, IReadOnlyList<P3> moved)
        {
            double max = 0;
            for (int i = 0; i < stops.Count && i < moved.Count; i++) max = Math.Max(max, stops[i].Point.PlanDistanceTo(moved[i]));
            return max;
        }

        /// <summary>
        /// The end on the new line, in front of the manhole centre (toward the run) at its old plan distance from it. A sideways
        /// offset is not kept: a pipe that moved with its manhole is turned, so its old side offset means nothing.
        /// </summary>
        private static P2 KeepInManhole(P3 centre, P3 end, double ux, double uy)
        {
            double r = centre.PlanDistanceTo(end);
            return new P2(centre.X + ux * r, centre.Y + uy * r);
        }

        // ---------- Alignments (tangent-only polylines of their PIs) ----------

        /// <summary>The station and offset of the point on the polyline nearest to p.</summary>
        public static PolylineHit Project(IReadOnlyList<P2> pis, P2 p)
        {
            PolylineHit best = new PolylineHit(0, double.MaxValue, -1);
            double s0 = 0;
            for (int i = 0; i + 1 < pis.Count; i++)
            {
                P2 a = pis[i], b = pis[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy, len = Math.Sqrt(len2);
                double t = len2 < Tiny ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2));
                double off = p.DistanceTo(new P2(a.X + dx * t, a.Y + dy * t));
                if (off < best.Offset - 1e-12) best = new PolylineHit(s0 + t * len, off, i);
                s0 += len;
            }
            return best;
        }

        /// <summary>Plan station of each PI along the polyline.</summary>
        public static double[] Stations(IReadOnlyList<P2> pis)
        {
            double[] s = new double[pis.Count];
            for (int i = 1; i < pis.Count; i++) s[i] = s[i - 1] + pis[i - 1].DistanceTo(pis[i]);
            return s;
        }

        /// <summary>
        /// True when the alignment follows the run: every plain joint of the old run lies within <paramref name="tolerance"/>
        /// of it. Only plain joints count: the ends at the manholes, and a structure between with the pipe ends at it, may
        /// have moved with their structure. A run with no plain joint gives no evidence, so it never matches.
        /// </summary>
        public static bool Follows(IReadOnlyList<P2> pis, IReadOnlyList<RouteStop> oldStops, double tolerance) => JointOffset(pis, oldStops) <= tolerance;

        /// <summary>Largest angle (degrees) between the run and the alignment at a joint for the alignment to follow it.</summary>
        public const double MaxJointAngle = 20.0;

        /// <summary>
        /// How far the run's joints are from the alignment at most; infinity when there is no joint, no alignment, or the
        /// alignment crosses the run at a joint instead of running along it (more than <see cref="MaxJointAngle"/> apart).
        /// </summary>
        public static double JointOffset(IReadOnlyList<P2> pis, IReadOnlyList<RouteStop> oldStops)
        {
            List<int> joints = PlainJoints(oldStops);
            if (pis == null || pis.Count < 2 || joints.Count == 0) return double.PositiveInfinity;
            double max = 0;
            foreach (int i in joints)
            {
                PolylineHit hit = Project(pis, P2.Of(oldStops[i].Point));
                P2 a = pis[hit.Segment], b = pis[hit.Segment + 1];
                P3 back = Distinct(oldStops, i, -1), ahead = Distinct(oldStops, i, +1);
                double rx = ahead.X - back.X, ry = ahead.Y - back.Y, ax = b.X - a.X, ay = b.Y - a.Y;
                double rl = Math.Sqrt(rx * rx + ry * ry), al = Math.Sqrt(ax * ax + ay * ay);
                if (rl > 1e-9 && al > 1e-9)
                {
                    double cos = Math.Abs(rx * ax + ry * ay) / (rl * al);
                    if (cos < Math.Cos(MaxJointAngle * Math.PI / 180.0)) return double.PositiveInfinity;
                }
                max = Math.Max(max, hit.Offset);
            }
            return max;
        }

        // The nearest stop before (step -1) or after (+1) stop i that is not at the same place in plan; stop i itself at the run's end.
        private static P3 Distinct(IReadOnlyList<RouteStop> stops, int i, int step)
        {
            for (int j = i + step; j >= 0 && j < stops.Count; j += step)
                if (stops[j].Point.PlanDistanceTo(stops[i].Point) > 1e-6) return stops[j].Point;
            return stops[i].Point;
        }

        /// <summary>The stops that are plain joints: not the run's ends, not a structure, not a pipe end at a structure between.</summary>
        public static List<int> PlainJoints(IReadOnlyList<RouteStop> stops)
        {
            List<int> joints = new List<int>();
            for (int i = 1; i < stops.Count - 1; i++)
                if (!stops[i].IsStructure && !stops[i - 1].IsStructure && !stops[i + 1].IsStructure) joints.Add(i);
            return joints;
        }

        /// <summary>
        /// The alignment's PIs with the stretch of the run made straight from manhole A to manhole B. The stretch is found from
        /// the old run's plain joints (which the alignment follows): every PI between the first and last joint goes; walking out
        /// from there, PIs within <paramref name="radius"/> of a manhole's centre go too (the old manhole vertex); then the
        /// two manhole centres are put in. PIs outside the stretch stay. Works whichever way the alignment runs.
        /// </summary>
        public static List<P2> ReplaceRun(IReadOnlyList<P2> pis, IReadOnlyList<RouteStop> oldStops, P2 centreA, P2 centreB, double radius)
        {
            double[] st = Stations(pis);
            List<double> joints = new List<double>();
            foreach (int i in PlainJoints(oldStops)) joints.Add(Project(pis, P2.Of(oldStops[i].Point)).Station);
            if (joints.Count == 0) return pis.ToList();
            // The alignment runs from A to B when the run's joints climb in station; with one joint (or joints at one station)
            // the manhole centres tell.
            bool forward = Math.Abs(joints[joints.Count - 1] - joints[0]) > 1e-6
                ? joints[joints.Count - 1] > joints[0]
                : Project(pis, centreB).Station >= Project(pis, centreA).Station;
            double lo = joints.Min(), hi = joints.Max();
            P2 low = forward ? centreA : centreB, high = forward ? centreB : centreA;

            int first = 0;
            while (first < pis.Count && st[first] < lo - 1e-9) first++;      // first PI at or after the lowest joint
            int last = pis.Count - 1;
            while (last >= 0 && st[last] > hi + 1e-9) last--;               // last PI at or before the highest joint
            int before = first - 1;                                          // PIs before..: walk back from the stretch
            while (before >= 0 && pis[before].DistanceTo(low) <= radius) before--;
            int after = last + 1;
            while (after < pis.Count && pis[after].DistanceTo(high) <= radius) after++;

            List<P2> result = new List<P2>();
            for (int i = 0; i <= before; i++) result.Add(pis[i]);
            AddDistinct(result, low);
            AddDistinct(result, high);
            for (int i = after; i < pis.Count; i++) AddDistinct(result, pis[i]);
            return result;
        }

        private static void AddDistinct(List<P2> list, P2 p)
        {
            if (list.Count == 0 || list[list.Count - 1].DistanceTo(p) > 1e-4) list.Add(p);
        }
    }
}
