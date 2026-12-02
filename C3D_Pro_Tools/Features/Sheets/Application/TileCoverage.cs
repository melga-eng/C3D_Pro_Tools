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

        /// <summary>
        /// True when two parts share an edge (two outline corners in common, within <paramref name="tol"/>): side by side in a
        /// tile, or across the edge of two tiles. Parts that only touch at a corner are not neighbours.
        /// </summary>
        public static bool Neighbours(TilePart a, TilePart b, double tol = 1.0) =>
            a != null && b != null && !a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)
            && a.Outline.Count(p => b.Outline.Any(q => Math.Abs(p.X - q.X) <= tol && Math.Abs(p.Y - q.Y) <= tol)) >= 2;

        /// <summary>
        /// The side of a sheet, as it is seen on paper, that the neighbour part lies on: "R", "L", "U" or "D". The model
        /// direction from this part's centre to the neighbour's is turned by the viewport's twist (paper = model turned by it).
        /// </summary>
        public static string Side(TilePart from, TilePart to, double twist)
        {
            Pt a = Centre(from.Outline), b = Centre(to.Outline);
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double px = dx * Math.Cos(twist) - dy * Math.Sin(twist), py = dx * Math.Sin(twist) + dy * Math.Cos(twist);
            return Math.Abs(px) >= Math.Abs(py) ? (px >= 0 ? "R" : "L") : (py >= 0 ? "U" : "D");
        }

        private static Pt Centre(IReadOnlyList<Pt> poly) => new Pt(poly.Average(p => p.X), poly.Average(p => p.Y));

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
