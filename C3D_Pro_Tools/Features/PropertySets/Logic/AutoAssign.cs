using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Features.PropertySets
{
    /// <summary>A programme segment read from its name: "Along Txwy. L - 2650 to 3000" -> taxiway "L", 2650..3000.</summary>
    internal sealed class SegmentRef
    {
        public string Segment;     // the full WBS path (without "Construction > ")
        public string System;      // "MV", "LV", "ICT" (from the WBS), or null
        public string Taxiway;     // "L", "M12", "G01"; null when the name is not one taxiway with a range
        public string Qualifier;   // "(Upper Side)" etc.: a second line along the same taxiway, never chosen automatically
        public double From, To;
        public bool Along;         // "Along Txwy. L": beside the taxiway; else on / under it
        public string Side;        // "Airside", "Landside" from the WBS, or null
        public bool HasRange => Taxiway != null && !double.IsNaN(From);
    }

    /// <summary>A line of the learned key: the programme's taxiway name is this alignment, its chainage = station + Shift.</summary>
    internal sealed class TaxiwayKey
    {
        public string Taxiway { get; set; }
        public string Alignment { get; set; }
        public double Shift { get; set; }
        /// <summary>The shifts the learned parts allow (min..max); the key uses 0 when it is in range, else the middle.</summary>
        public double ShiftMin { get; set; }
        public double ShiftMax { get; set; }
        public bool Confirmed { get; set; }
        /// <summary>Which side of the alignment the programme calls Airside: +1 left, -1 right, 0 not known yet.</summary>
        public int AirsideSign { get; set; }
    }

    /// <summary>An alignment as stations and points (sampled every few metres): plain data, so the maths is testable.</summary>
    internal sealed class AlignmentLine
    {
        public string Name;
        public List<(double st, double x, double y)> Points = new List<(double, double, double)>();

        /// <summary>Station and offset of a point (offset: distance to the line, + left); null beyond the ends by more than 1 m.</summary>
        public (double station, double offset, double angle)? StationOffset(double x, double y)
        {
            (double d, double st, double side, double ang)? best = null;
            bool beyond = false;
            for (int i = 0; i < Points.Count - 1; i++)
            {
                (double s0, double x0, double y0) = Points[i]; (double s1, double x1, double y1) = Points[i + 1];
                double dx = x1 - x0, dy = y1 - y0, l2 = dx * dx + dy * dy;
                if (l2 < 1e-9) continue;
                double t = ((x - x0) * dx + (y - y0) * dy) / l2;
                double tc = Math.Max(0, Math.Min(1, t));
                double px = x0 + tc * dx, py = y0 + tc * dy, d = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                double side = dx * (y - y0) - dy * (x - x0) > 0 ? 1 : -1;
                // Off the start or the end of the whole line by more than 1 m: remembered, decided below.
                bool off = (i == 0 && t < 0 && -t * Math.Sqrt(l2) > 1) || (i == Points.Count - 2 && t > 1 && (t - 1) * Math.Sqrt(l2) > 1);
                if (best == null || d < best.Value.d) { best = (d, s0 + tc * (s1 - s0), side, Math.Atan2(dy, dx)); beyond = off; }
            }
            // The nearest place is past an end of the line: the point is not along it (review finding: an inner leg
            // clamped at its end must not stand in for it).
            if (best == null || beyond) return null;
            return (best.Value.st, best.Value.side * best.Value.d, best.Value.ang);
        }
    }

    /// <summary>A part to place: where it is and which way it runs (pipes).</summary>
    internal sealed class PartSpot
    {
        public string Handle;
        public bool Structure;
        public string System;      // "MV", "LV", "ICT" from the part's rule
        public double X, Y;
        public double? Angle;      // pipes: direction (radians)
    }

    internal static class AutoAssign
    {
        private static readonly Regex SegmentName = new Regex(
            @"^(?<along>Along\s+)?(?:Txwy\.?|Taxiway)\s*(?<tw>[A-Z]{1,2}\d{0,2})\b\s*(?<q>\([^)]*\))?\s*-\s*(?<from>-?\d+(?:\.\d+)?)\s*to\s*(?<to>-?\d+(?:\.\d+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Reads a segment's last level; names with two references or no range keep Taxiway null (never automatic).</summary>
        public static SegmentRef Parse(string segment)
        {
            string path = segment.StartsWith("Construction > ", StringComparison.Ordinal) ? segment.Substring(15) : segment;
            string last = path.Contains(" > ") ? path.Substring(path.LastIndexOf(" > ", StringComparison.Ordinal) + 3) : path;
            string up = " " + path.ToUpperInvariant() + " ";
            string system = up.Contains(" ICT ") ? "ICT" : up.Contains(" MV ") ? "MV" : up.Contains(" LV ") ? "LV" : null;
            var r = new SegmentRef { Segment = path, System = system, From = double.NaN, To = double.NaN,
                                     Side = up.Contains(" AIRSIDE ") ? "Airside" : up.Contains(" LANDSIDE ") ? "Landside" : null };
            if (last.Contains("&")) return r;                       // "Along Runway Start & Txwy. Y": two references
            Match m = SegmentName.Match(last.Trim());
            if (!m.Success) return r;
            r.Taxiway = Normal(m.Groups["tw"].Value);
            r.Along = m.Groups["along"].Success;
            r.Qualifier = m.Groups["q"].Success ? m.Groups["q"].Value.Trim() : null;
            double a = double.Parse(m.Groups["from"].Value, CultureInfo.InvariantCulture), b = double.Parse(m.Groups["to"].Value, CultureInfo.InvariantCulture);
            r.From = Math.Min(a, b); r.To = Math.Max(a, b);
            return r;
        }

        /// <summary>"m05" -> "M5", "E03" -> "E3", "G01" -> "G1": the programme pads numbers, the drawing does not.</summary>
        public static string Normal(string taxiway)
        {
            Match m = Regex.Match((taxiway ?? "").Trim().ToUpperInvariant(), @"^([A-Z]+)0*(\d*)$");
            return m.Success ? m.Groups[1].Value + m.Groups[2].Value : (taxiway ?? "").Trim().ToUpperInvariant();
        }

        /// <summary>
        /// Learns one taxiway's alignment from parts you assigned by hand to its segments: the alignment the parts lie closest
        /// to (median distance, within <paramref name="maxOffset"/>), and the station shifts that put every part inside its
        /// segment's range. Null when no alignment fits or the shifts disagree.
        /// </summary>
        public static TaxiwayKey Learn(string taxiway, IEnumerable<(SegmentRef seg, PartSpot part)> assigned, IList<AlignmentLine> lines, double maxOffset, out string why)
        {
            var items = assigned.Where(a => a.seg.HasRange && a.seg.Taxiway == taxiway && a.seg.Qualifier == null).ToList();
            why = null;
            if (items.Count == 0) { why = "no part assigned by hand to a segment of this taxiway"; return null; }
            (AlignmentLine line, double median, List<(SegmentRef seg, double st)> at, int airside)? best = null;
            foreach (AlignmentLine line in lines)
            {
                var at = new List<(SegmentRef, double)>(); var offs = new List<double>();
                int votes = 0;   // + : the Airside parts lie left of the line
                foreach ((SegmentRef seg, PartSpot part) in items)
                {
                    var so = line.StationOffset(part.X, part.Y);
                    if (so == null) { offs = null; break; }
                    at.Add((seg, so.Value.station)); offs.Add(Math.Abs(so.Value.offset));
                    if (seg.Side != null) votes += Math.Sign(so.Value.offset) * (seg.Side == "Airside" ? 1 : -1);
                }
                if (offs == null) continue;
                offs.Sort();
                double median = offs[offs.Count / 2];
                if (offs.Last() > maxOffset) continue;
                // A clear majority only (two thirds of the parts with a side): else the side stays unknown.
                int withSide = items.Count(i => i.seg.Side != null);
                int airside = withSide > 0 && Math.Abs(votes) * 3 >= withSide * 2 ? Math.Sign(votes) : 0;
                if (best == null || median < best.Value.median) best = (line, median, at, airside);
            }
            if (best == null) { why = $"no alignment within {maxOffset:0} m of all its assigned parts"; return null; }
            double lo = double.NegativeInfinity, hi = double.PositiveInfinity;
            foreach ((SegmentRef seg, double st) in best.Value.at) { lo = Math.Max(lo, seg.From - st); hi = Math.Min(hi, seg.To - st); }
            if (lo > hi + 1) { why = $"on {best.Value.line.Name} the parts' stations do not fit their segments' chainages with one shift ({lo:0} > {hi:0})"; return null; }
            double shift = lo <= 0 && hi >= 0 ? 0 : Math.Round((lo + hi) / 2);
            return new TaxiwayKey { Taxiway = taxiway, Alignment = best.Value.line.Name, Shift = shift, ShiftMin = lo, ShiftMax = hi, AirsideSign = best.Value.airside };
        }

        /// <summary>
        /// The segment of a part: of the segments of its system whose taxiway is in the key, the one whose alignment is nearest
        /// (within <paramref name="maxOffset"/>) and whose chainage range holds the part's station + shift. A second candidate
        /// within <paramref name="tie"/> metres of the nearest makes it a question for you. Returns the segment or why not.
        /// </summary>
        /// <summary>Beyond this distance from the centreline a part is beside the taxiway ("Along"), within it on / under it.</summary>
        public const double AlongBeyond = 30;

        public static (SegmentRef seg, string why) Place(PartSpot part, IList<SegmentRef> segments, IList<TaxiwayKey> keys, IDictionary<string, AlignmentLine> lines,
                                                         double maxOffset, double tie = 10)
        {
            // A part whose system is not known (no rule, no KSIA layer) is never placed: it could take another system's IDs (review finding).
            if (part.System == null) return (null, "its system (MV / LV / ICT) is not known: give its type a rule");
            var hits = new List<(SegmentRef seg, double off)>();
            var otherSide = new SortedSet<string>();
            var maybe = new List<(SegmentRef seg, double off)>();
            foreach (SegmentRef seg in segments)
            {
                if (!seg.HasRange || seg.Qualifier != null) continue;
                // Only segments of the part's own system: a utility segment, never the taxiway paving works (test 2026-11-25).
                if (seg.System == null || seg.System != part.System) continue;
                TaxiwayKey key = keys.FirstOrDefault(k => k.Taxiway == seg.Taxiway);
                if (key == null || !lines.TryGetValue(key.Alignment, out AlignmentLine line)) continue;
                var so = line.StationOffset(part.X, part.Y);
                if (so == null || Math.Abs(so.Value.offset) > maxOffset) continue;
                // Every shift the learned parts allow: the part's whole possible chainage must lie in the segment (review
                // finding: one hand-picked run leaves the shift open; the middle of it is not a fact).
                double lo = so.Value.station + (key.Confirmed ? key.Shift : key.ShiftMin), hi = so.Value.station + (key.Confirmed ? key.Shift : key.ShiftMax);
                if (hi < seg.From - 0.5 || lo > seg.To + 0.5) continue;
                // Airside / Landside: the side learned from your picks.
                if (seg.Side != null && key.AirsideSign != 0 && Math.Abs(so.Value.offset) > 1)
                {
                    bool airside = Math.Sign(so.Value.offset) == key.AirsideSign;
                    if ((seg.Side == "Airside") != airside) { otherSide.Add(seg.Side); continue; }
                }
                if (lo < seg.From - 0.5 || hi > seg.To + 0.5) maybe.Add((seg, Math.Abs(so.Value.offset)));
                else hits.Add((seg, Math.Abs(so.Value.offset)));
            }
            if (hits.Count == 0 && maybe.Count == 0 && otherSide.Count > 0)
                return (null, $"only {string.Join(" / ", otherSide)} segments at this chainage, the part is on the other side");
            if (hits.Count == 0 && maybe.Count == 0) return (null, "no segment of a known taxiway at this place");
            // Beside the taxiway: the "Along" segments win; on it: the others.
            bool beside = hits.Concat(maybe).Min(h => h.off) > AlongBeyond;
            if (hits.Concat(maybe).Select(h => h.seg.Along).Distinct().Count() > 1)
            {
                hits = hits.Where(h => h.seg.Along == beside).ToList();
                maybe = maybe.Where(h => h.seg.Along == beside).ToList();
            }
            // A segment the part may be in (the shift is not narrow enough) makes it a question, even beside a sure one.
            if (maybe.Count > 0)
                return (null, "its chainage is not certain near a segment limit: assign another run of this taxiway by hand to narrow the key");
            if (hits.Count == 0) return (null, "no segment of a known taxiway at this place");
            hits = hits.OrderBy(h => h.off).ToList();
            if (hits.Count > 1 && hits[1].off - hits[0].off < tie && hits[1].seg.Segment != hits[0].seg.Segment)
                return (null, $"between {Short(hits[0].seg)} and {Short(hits[1].seg)}");
            return (hits[0].seg, null);
        }

        private static string Short(SegmentRef s) => s.Segment.Contains(" > ") ? s.Segment.Substring(s.Segment.LastIndexOf(" > ", StringComparison.Ordinal) + 3) : s.Segment;
    }
}
