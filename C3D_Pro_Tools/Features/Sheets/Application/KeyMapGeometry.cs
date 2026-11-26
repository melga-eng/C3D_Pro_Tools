using System;
using System.Collections.Generic;
using System.Linq;

namespace C3DProTools.Features.Sheets.Application
{
    /// <summary>A hatch's look: what must be the same on every sheet (your rule 2026-11-26).</summary>
    public sealed class HatchLook : IEquatable<HatchLook>
    {
        public string Pattern = "", Color = "", Layer = "";
        public double Scale, Angle;
        public bool Equals(HatchLook o) => o != null && string.Equals(Pattern, o.Pattern, StringComparison.OrdinalIgnoreCase) && Color == o.Color &&
                                           string.Equals(Layer, o.Layer, StringComparison.OrdinalIgnoreCase) && Math.Abs(Scale - o.Scale) < 1e-6 && Math.Abs(Angle - o.Angle) < 1e-6;
        // Equal looks may hash apart at the tolerance edge: Standard groups with Equals, never by this hash alone.
        public override bool Equals(object obj) => Equals(obj as HatchLook);
        public override int GetHashCode() => (Pattern.ToUpperInvariant(), Color, Layer.ToUpperInvariant(), Math.Round(Scale, 6), Math.Round(Angle, 6)).GetHashCode();
        public override string ToString() => $"{Pattern} scale {Scale:0.###}, angle {Angle * 180 / Math.PI:0.#}°, colour {Color}, layer {Layer}";

        /// <summary>What differs from the standard, in words ("scale 0.261 not 0.111; colour 255,255,255 not white").</summary>
        public string Differences(HatchLook std)
        {
            var d = new List<string>();
            if (!string.Equals(Pattern, std.Pattern, StringComparison.OrdinalIgnoreCase)) d.Add($"pattern {Pattern} not {std.Pattern}");
            if (Math.Abs(Scale - std.Scale) >= 1e-6) d.Add($"scale {Scale:0.###} not {std.Scale:0.###}");
            if (Math.Abs(Angle - std.Angle) >= 1e-6) d.Add($"angle {Angle * 180 / Math.PI:0.#}° not {std.Angle * 180 / Math.PI:0.#}°");
            if (Color != std.Color) d.Add($"colour {Color} not {std.Color}");
            if (!string.Equals(Layer, std.Layer, StringComparison.OrdinalIgnoreCase)) d.Add($"layer {Layer} not {std.Layer}");
            return string.Join("; ", d);
        }
    }

    /// <summary>
    /// The overall key map of the title block (a grid of tile numbers): where a tile's cell is, so the hatch that marks the
    /// sheet's tile covers the whole tile (2026-11-26: on copied sheets it stayed on the source sheet's part). Plain data.
    /// </summary>
    public static class KeyMapGeometry
    {
        /// <summary>
        /// The grid step across and down: the smallest distance between tile numbers in the same row / column (a row: centres
        /// within a tenth of a text height in Y).
        /// </summary>
        public static (double dx, double dy) Pitch(IList<(double x, double y)> centres, double textHeight)
        {
            double tol = Math.Max(textHeight * 0.3, 1e-6);
            double dx = double.MaxValue, dy = double.MaxValue;
            for (int i = 0; i < centres.Count; i++)
                for (int j = 0; j < centres.Count; j++)
                {
                    if (i == j) continue;
                    double ax = Math.Abs(centres[i].x - centres[j].x), ay = Math.Abs(centres[i].y - centres[j].y);
                    if (ay < tol && ax > tol && ax < dx) dx = ax;
                    if (ax < tol && ay > tol && ay < dy) dy = ay;
                }
            return (dx == double.MaxValue ? 0 : dx, dy == double.MaxValue ? 0 : dy);
        }

        /// <summary>A tile's cell: its number's centre ± half a step.</summary>
        public static (double minX, double minY, double maxX, double maxY) Cell((double x, double y) centre, (double dx, double dy) pitch) =>
            (centre.x - pitch.dx / 2, centre.y - pitch.dy / 2, centre.x + pitch.dx / 2, centre.y + pitch.dy / 2);

        /// <summary>True when a hatch's box is the cell (each side within a tenth of a step).</summary>
        public static bool Covers((double minX, double minY, double maxX, double maxY) box, (double minX, double minY, double maxX, double maxY) cell, (double dx, double dy) pitch)
        {
            double tx = pitch.dx * 0.1, ty = pitch.dy * 0.1;
            return Math.Abs(box.minX - cell.minX) <= tx && Math.Abs(box.maxX - cell.maxX) <= tx && Math.Abs(box.minY - cell.minY) <= ty && Math.Abs(box.maxY - cell.maxY) <= ty;
        }

        /// <summary>The look most sheets' hatches already have (ties: the first seen): the standard the others are set to.</summary>
        public static HatchLook Standard(IEnumerable<HatchLook> looks)
        {
            // Grouped with Equals (a tolerance), not by hash: scales a millionth apart are one look (review finding).
            var groups = new List<(HatchLook look, int count)>();
            foreach (HatchLook l in looks.Where(x => x != null))
            {
                int i = groups.FindIndex(g => g.look.Equals(l));
                if (i < 0) groups.Add((l, 1)); else groups[i] = (groups[i].look, groups[i].count + 1);
            }
            return groups.OrderByDescending(g => g.count).Select(g => g.look).FirstOrDefault();
        }
    }
}
