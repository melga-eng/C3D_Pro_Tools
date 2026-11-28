using System;
using System.Collections.Generic;
using System.Linq;

namespace C3DProTools.Features.Standards
{
    /// <summary>
    /// Tells a revision cloud from an ordinary polyline (2026-11-28: the user's clouds were on layer 0 among other polylines).
    /// AutoCAD stores a cloud as a plain LWPOLYLINE with no xdata or dictionary (checked: REVCLOUD in AutoCAD 2026 on a copy of
    /// the KSIA template); what marks it is its shape: every segment an arc, all bulging the same way by the same amount.
    /// Plain data; unit tested.
    /// </summary>
    internal static class RevisionClouds
    {
        /// <summary>The kind name Layer Manager shows for clouds on layer 0 / Defpoints (instead of LWPOLYLINE).</summary>
        public const string Kind = "REVCLOUD";

        /// <summary>
        /// True when the polyline's segment bulges look like REVCLOUD made them: at least 4 arc segments, one direction, the
        /// same bulge within 1 %. <paramref name="bulges"/> holds one value per vertex; an open polyline's last one is unused.
        /// </summary>
        public static bool IsCloud(IReadOnlyList<double> bulges, bool closed)
        {
            if (bulges == null) return false;
            int segments = closed ? bulges.Count : bulges.Count - 1;
            if (segments < 4) return false;
            var used = bulges.Take(segments).ToList();
            if (used.Any(b => Math.Abs(b) < 1e-6)) return false;          // a straight segment: not a cloud
            if (used.Any(b => Math.Sign(b) != Math.Sign(used[0]))) return false;
            double first = Math.Abs(used[0]);
            return used.All(b => Math.Abs(Math.Abs(b) - first) <= first * 0.01);
        }
    }
}
