using System;
using System.Collections.Generic;
using System.Linq;

namespace C3DProTools.Features.Standards
{
    /// <summary>
    /// Tells a revision cloud from an ordinary polyline (2026-11-28: the user's clouds were on layer 0 among other polylines).
    /// AutoCAD stores a cloud as a plain LWPOLYLINE with no xdata or dictionary (checked: REVCLOUD in AutoCAD 2026 on a copy of
    /// the KSIA template); what marks it is its shape: every segment an arc of the same size, bulging the same way, and every
    /// vertex a sharp point where two scallops meet. A polyline circle or smooth arc chain has equal arcs too, but its arcs flow
    /// into each other with no break (review finding), so it is not a cloud. Plain data; unit tested.
    /// </summary>
    internal static class RevisionClouds
    {
        /// <summary>The kind name Layer Manager shows for clouds on layer 0 / Defpoints (instead of LWPOLYLINE).</summary>
        public const string Kind = "REVCLOUD";

        /// <summary>
        /// The smallest direction change at a vertex that counts as a scallop point. A cloud's is the arc angle (about 110 deg)
        /// along an edge, and the arc angle minus the corner's turn at a corner (about 20 deg at a right angle); a smooth arc
        /// chain or polyline circle has 0.
        /// </summary>
        const double MinBreakDegrees = 5;
        /// <summary>Share of vertices that must be scallop points (a corner whose turn equals the arc angle can be smooth).</summary>
        const double MinSharpShare = 0.75;

        /// <param name="x">Vertex X, one per vertex.</param>
        /// <param name="y">Vertex Y, one per vertex.</param>
        /// <param name="bulges">Bulge per vertex (of the segment starting there); an open polyline's last one is unused.</param>
        public static bool IsCloud(IReadOnlyList<double> x, IReadOnlyList<double> y, IReadOnlyList<double> bulges, bool closed)
        {
            if (x == null || y == null || bulges == null || x.Count != y.Count || bulges.Count != x.Count) return false;
            int n = x.Count, segments = closed ? n : n - 1;
            if (segments < 4) return false;
            var used = bulges.Take(segments).ToList();
            if (used.Any(b => Math.Abs(b) < 1e-6)) return false;          // a straight segment: not a cloud
            if (used.Any(b => Math.Sign(b) != Math.Sign(used[0]))) return false;
            double first = Math.Abs(used[0]);
            if (!used.All(b => Math.Abs(Math.Abs(b) - first) <= first * 0.01)) return false;

            // Direction at each end of each arc: the chord direction turned by half the arc's angle (4 atan bulge).
            double StartDir(int i) => Chord(i) - 2 * Math.Atan(used[i]);
            double EndDir(int i) => Chord(i) + 2 * Math.Atan(used[i]);
            double Chord(int i) { int j = (i + 1) % n; return Math.Atan2(y[j] - y[i], x[j] - x[i]); }
            for (int i = 0; i < segments; i++)
            {
                if (Math.Abs(x[(i + 1) % n] - x[i]) < 1e-9 && Math.Abs(y[(i + 1) % n] - y[i]) < 1e-9) return false;   // zero-length arc
            }
            // The vertices where two arcs meet must be sharp points (open: the inner ones; closed: all, the closing one too).
            int joints = 0, sharp = 0;
            for (int v = closed ? 0 : 1; v < (closed ? n : n - 1); v++)
            {
                int before = (v - 1 + segments) % segments, after = v;
                double turn = EndDir(before) - StartDir(after);
                turn = Math.Atan2(Math.Sin(turn), Math.Cos(turn));
                joints++;
                if (Math.Abs(turn) * 180 / Math.PI >= MinBreakDegrees) sharp++;
            }
            return joints > 0 && sharp >= MinSharpShare * joints;
        }
    }
}
