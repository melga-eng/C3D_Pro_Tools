using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

// Which tile part a sheet shows (your rule 2026-12-02): a viewport rarely sits inside one part; it covers one part by a large
// share and its neighbours by a little. The part it covers most is the sheet's part. Tiles and their part labels come from
// the project's tiles drawing (AF00020136002C-C00110-FCC-000001-Tiles No.dwg: 4-corner tile outlines, "183-A" labels).
// Plain data, unit tested.
namespace C3DProTools.Features.Sheets.Application
{
    public readonly record struct Pt(double X, double Y);

    /// <summary>One part of a tile: its tile number, letter and outline in model space.</summary>
    public sealed record TilePart(string Tile, string Part, IReadOnlyList<Pt> Outline)
    {
        public string Name => $"{Tile}-{Part}";
    }

    /// <summary>What a viewport covers: the part it covers most, its share of the viewport, and the runner-up.</summary>
    public sealed record Coverage(TilePart Best, double Share, TilePart Second, double SecondShare);

    public static class TileCoverage
    {
        private static readonly Regex Label = new Regex(@"^\s*(?<tile>\d+)\s*-\s*(?<part>[A-Za-z])\s*$");

        /// <summary>
        /// The parts of every tile: each 4-corner tile outline is cut into quarters (corner, the two edge midpoints, the
        /// centre), and each quarter is named by the "tile-part" label inside it. A quarter with no label (or two different
        /// ones) is left out.
        /// </summary>
        public static List<TilePart> Parts(IEnumerable<IReadOnlyList<Pt>> tiles, IEnumerable<(string text, Pt at)> labels)
        {
            var named = labels.Select(l => (m: Label.Match(l.text ?? ""), l.at)).Where(l => l.m.Success)
                              .Select(l => (tile: l.m.Groups["tile"].Value, part: l.m.Groups["part"].Value.ToUpperInvariant(), l.at)).ToList();
            var parts = new List<TilePart>();
            foreach (IReadOnlyList<Pt> t in tiles)
            {
                if (t == null || t.Count != 4) continue;
                Pt c = new Pt(t.Average(p => p.X), t.Average(p => p.Y));
                for (int i = 0; i < 4; i++)
                {
                    Pt a = t[i], next = t[(i + 1) % 4], prev = t[(i + 3) % 4];
                    var quarter = new List<Pt> { a, Mid(a, next), c, Mid(a, prev) };
                    var inside = named.Where(l => Inside(quarter, l.at)).Select(l => (l.tile, l.part)).Distinct().ToList();
                    if (inside.Count == 1) parts.Add(new TilePart(inside[0].tile, inside[0].part, quarter));
                }
            }
            return parts;
        }

        /// <summary>The part the outline covers most, with its share of the outline's area; null when it covers none.</summary>
        public static Coverage Best(IReadOnlyList<Pt> view, IEnumerable<TilePart> parts)
        {
            double area = Math.Abs(Area(view));
            if (area <= 0) return null;
            // A tile drawn twice gives its parts twice: one share per part name.
            var shares = parts.Select(p => (p, share: Math.Abs(Area(Clip(view, p.Outline))) / area)).Where(x => x.share > 1e-9)
                              .GroupBy(x => x.p.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(x => x.share).First())
                              .OrderByDescending(x => x.share).ToList();
            if (shares.Count == 0) return null;
            return new Coverage(shares[0].p, shares[0].share, shares.Count > 1 ? shares[1].p : null, shares.Count > 1 ? shares[1].share : 0);
        }

        private static Pt Centre(IReadOnlyList<Pt> poly) => new Pt(poly.Average(p => p.X), poly.Average(p => p.Y));

        /// <summary>
        /// The sheets whose views continue this one's (your sheets 2026-12-02: a route sheet continues on the sheet whose view
        /// meets its own, whatever tile parts they show). Two views are beside each other when they overlap or touch along at
        /// least <paramref name="minShare"/> of the side they meet on (a corner touch is not enough). The side is where the
        /// meeting lies on this sheet's paper (model turned by the twist), measured against this view's own width and height,
        /// so a wide view's top neighbour is never taken for a right one (second review 1). Views lying over each other (the
        /// meeting is half of either or more: a duplicate or an inset) are not neighbours (2). A view clipped to a concave
        /// outline takes no part: its links stay as you set them (3). Returns every view meeting each side; one per side is
        /// the tool's to write, two are left to you.
        /// </summary>
        public static Dictionary<string, List<int>> ViewNeighbours(IReadOnlyList<Pt> mine, double twist, IList<IReadOnlyList<Pt>> others, double minShare = 0.3)
        {
            var found = new Dictionary<string, List<int>>();
            if (mine == null || mine.Count < 3 || !Convex(mine)) return found;
            List<Pt> Paper(IEnumerable<Pt> pts) => pts.Select(p => new Pt(p.X * Math.Cos(twist) - p.Y * Math.Sin(twist), p.X * Math.Sin(twist) + p.Y * Math.Cos(twist))).ToList();
            List<Pt> me = Paper(mine);
            double w = me.Max(p => p.X) - me.Min(p => p.X), h = me.Max(p => p.Y) - me.Min(p => p.Y);
            if (w <= 0 || h <= 0) return found;
            double myArea = Math.Abs(Area(me));
            Pt c = new Pt((me.Max(p => p.X) + me.Min(p => p.X)) / 2, (me.Max(p => p.Y) + me.Min(p => p.Y)) / 2);
            for (int j = 0; j < others.Count; j++)
            {
                if (others[j] == null || others[j].Count < 3 || !Convex(others[j])) continue;
                List<Pt> them = Paper(others[j]);
                // Views that only touch get a hair's width (a thousandth of this view's size) so their meeting has an area.
                List<Pt> meet = Clip(me, Grow(Hull(them), 0.001 * Math.Max(w, h)));
                double meetArea = Math.Abs(Area(meet));
                if (meet.Count < 3 || meetArea <= 0) continue;
                if (meetArea >= 0.5 * Math.Min(myArea, Math.Abs(Area(them)))) continue;
                // Where the meeting lies, as a share of half this view's width and height from its centre.
                double mx = (meet.Max(p => p.X) + meet.Min(p => p.X)) / 2, my = (meet.Max(p => p.Y) + meet.Min(p => p.Y)) / 2;
                double u = (mx - c.X) / (w / 2), v = (my - c.Y) / (h / 2);
                string side = Math.Abs(u) >= Math.Abs(v) ? (u >= 0 ? "R" : "L") : (v >= 0 ? "U" : "D");
                double share = side == "R" || side == "L" ? (meet.Max(p => p.Y) - meet.Min(p => p.Y)) / h : (meet.Max(p => p.X) - meet.Min(p => p.X)) / w;
                if (share < minShare) continue;
                if (!found.TryGetValue(side, out var list)) found[side] = list = new List<int>();
                list.Add(j);
            }
            return found;
        }

        private static bool Convex(IReadOnlyList<Pt> poly) => Math.Abs(Area(poly)) >= 0.98 * Math.Abs(Area(Hull(poly)));

        /// <summary>The convex hull (monotone chain), counter-clockwise.</summary>
        private static List<Pt> Hull(IReadOnlyList<Pt> pts)
        {
            var p = pts.Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
            if (p.Count < 3) return p;
            double Cross3(Pt o, Pt a, Pt b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
            var lower = new List<Pt>();
            foreach (Pt q in p) { while (lower.Count >= 2 && Cross3(lower[^2], lower[^1], q) <= 0) lower.RemoveAt(lower.Count - 1); lower.Add(q); }
            var upper = new List<Pt>();
            for (int i = p.Count - 1; i >= 0; i--) { Pt q = p[i]; while (upper.Count >= 2 && Cross3(upper[^2], upper[^1], q) <= 0) upper.RemoveAt(upper.Count - 1); upper.Add(q); }
            lower.RemoveAt(lower.Count - 1); upper.RemoveAt(upper.Count - 1);
            return lower.Concat(upper).ToList();
        }

        /// <summary>A convex outline pushed out by about <paramref name="by"/> (scaled about its centre).</summary>
        private static List<Pt> Grow(List<Pt> poly, double by)
        {
            if (poly.Count < 3) return poly;
            Pt c = Centre(poly);
            double r = poly.Min(p => Math.Sqrt((p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y)));
            double k = r > 0 ? 1 + by / r : 1;
            return poly.Select(p => new Pt(c.X + (p.X - c.X) * k, c.Y + (p.Y - c.Y) * k)).ToList();
        }

        // ---------- Geometry ----------

        private static Pt Mid(Pt a, Pt b) => new Pt((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        /// <summary>Signed area (shoelace).</summary>
        public static double Area(IReadOnlyList<Pt> poly)
        {
            if (poly == null || poly.Count < 3) return 0;
            double s = 0;
            for (int i = 0; i < poly.Count; i++) { Pt a = poly[i], b = poly[(i + 1) % poly.Count]; s += a.X * b.Y - b.X * a.Y; }
            return s / 2;
        }

        /// <summary>True when the point is inside the polygon (ray casting).</summary>
        public static bool Inside(IReadOnlyList<Pt> poly, Pt p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                    inside = !inside;
            return inside;
        }

        /// <summary>The part of <paramref name="subject"/> inside the convex <paramref name="clip"/> (Sutherland-Hodgman).</summary>
        public static List<Pt> Clip(IReadOnlyList<Pt> subject, IReadOnlyList<Pt> clip)
        {
            var output = subject.ToList();
            if (clip.Count < 3) return new List<Pt>();
            double orient = Math.Sign(Area(clip));
            if (orient == 0) return new List<Pt>();
            for (int i = 0; i < clip.Count && output.Count > 0; i++)
            {
                Pt a = clip[i], b = clip[(i + 1) % clip.Count];
                bool In(Pt p) => orient * ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X)) >= 0;
                var input = output;
                output = new List<Pt>();
                for (int k = 0; k < input.Count; k++)
                {
                    Pt cur = input[k], prev = input[(k + input.Count - 1) % input.Count];
                    bool ci = In(cur), pi = In(prev);
                    if (ci) { if (!pi) output.Add(Cross(prev, cur, a, b)); output.Add(cur); }
                    else if (pi) output.Add(Cross(prev, cur, a, b));
                }
            }
            return output;
        }

        private static Pt Cross(Pt p, Pt q, Pt a, Pt b)
        {
            double a1 = q.Y - p.Y, b1 = p.X - q.X, c1 = a1 * p.X + b1 * p.Y;
            double a2 = b.Y - a.Y, b2 = a.X - b.X, c2 = a2 * a.X + b2 * a.Y;
            double d = a1 * b2 - a2 * b1;
            return Math.Abs(d) < 1e-15 ? q : new Pt((b2 * c1 - b1 * c2) / d, (a1 * c2 - a2 * c1) / d);
        }
    }
}
