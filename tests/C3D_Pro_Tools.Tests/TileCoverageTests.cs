using System;
using System.Collections.Generic;
using System.Linq;
using C3DProTools.Features.Sheets.Application;
using Xunit;

namespace C3DProTools.Tests
{
    public class TileCoverageTests
    {
        // A tile like the project's: 690 x 544 m, turned 30 degrees, corners in order. Parts: A, B on top, C, D below.
        private static readonly double Turn = 30 * Math.PI / 180;
        private static Pt At(double u, double v) => new Pt(673000 + u * Math.Cos(Turn) - v * Math.Sin(Turn), 2761000 + u * Math.Sin(Turn) + v * Math.Cos(Turn));
        private static readonly Pt[] Tile = { At(0, 0), At(690, 0), At(690, 544), At(0, 544) };
        private static List<(string, Pt)> Labels(string tile = "120") => new List<(string, Pt)>
        {
            (tile + "-A", At(172, 408)), (tile + "-B", At(517, 408)), (tile + "-C", At(172, 136)), (tile + "-D", At(517, 136))
        };
        private static List<Pt> Box(double u0, double v0, double u1, double v1) => new List<Pt> { At(u0, v0), At(u1, v0), At(u1, v1), At(u0, v1) };

        [Fact]
        public void ATurnedTile_IsCutIntoItsFourLabelledParts()
        {
            List<TilePart> parts = TileCoverage.Parts(new[] { Tile }, Labels());
            Assert.Equal(new[] { "120-A", "120-B", "120-C", "120-D" }, parts.Select(p => p.Name).OrderBy(n => n));
            foreach (TilePart p in parts) Assert.Equal(690 * 544 / 4.0, Math.Abs(TileCoverage.Area(p.Outline)), 3);
        }

        [Fact]
        public void AViewportOverTwoParts_GoesToThePartItCoversMost()
        {
            List<TilePart> parts = TileCoverage.Parts(new[] { Tile }, Labels());
            // Mostly over D (bottom right), reaching a little into B above it and C to its left.
            Coverage c = TileCoverage.Best(Box(300, 40, 680, 320), parts);
            Assert.Equal("120-D", c.Best.Name);
            Assert.True(c.Share > 0.6 && c.Share < 1, $"share {c.Share}");
            Assert.NotNull(c.Second);
        }

        [Fact]
        public void AViewportOutsideEveryTile_HasNoPart()
        {
            List<TilePart> parts = TileCoverage.Parts(new[] { Tile }, Labels());
            Assert.Null(TileCoverage.Best(Box(2000, 2000, 2100, 2100), parts));
        }

        [Fact]
        public void AQuarterWithoutALabel_IsLeftOut()
        {
            List<TilePart> parts = TileCoverage.Parts(new[] { Tile }, Labels().Where(l => l.Item1 != "120-C").Append(("note", At(172, 136))));
            Assert.Equal(new[] { "120-A", "120-B", "120-D" }, parts.Select(p => p.Name).OrderBy(n => n));
        }

        [Fact]
        public void ATileDrawnTwice_CountsEachPartOnce()
        {
            List<TilePart> parts = TileCoverage.Parts(new[] { Tile, Tile }, Labels());
            Coverage c = TileCoverage.Best(Box(300, 40, 680, 320), parts);
            Assert.Equal("120-D", c.Best.Name);
            Assert.NotEqual("120-D", c.Second.Name);
        }

        [Fact]
        public void ViewsThatMeet_AreNeighbours_OnTheSideSeenOnPaper()
        {
            // Four sheet views along and across a turned tile, each a bit bigger than its part so they overlap; twist lays the
            // tile level on paper. A route view further on meets the right-hand view though their parts are not side by side.
            double twist = -Turn;
            List<Pt> a = Box(-10, 262, 355, 554), b = Box(335, 262, 700, 554), c = Box(-10, -10, 355, 282), far = Box(690, 280, 1050, 560);
            var others = new List<IReadOnlyList<Pt>> { b, c, far };
            Dictionary<string, List<int>> n = TileCoverage.ViewNeighbours(a, twist, others);
            Assert.Equal(new[] { 0 }, n["R"]);
            Assert.Equal(new[] { 1 }, n["D"]);
            Assert.False(n.ContainsKey("L") || n.ContainsKey("U"));
            // The route view meets b's right side.
            Assert.Equal(new[] { 0 }, TileCoverage.ViewNeighbours(b, twist, new List<IReadOnlyList<Pt>> { far })["R"]);
            // Corner to corner (c and b) is not a neighbour.
            Assert.Empty(TileCoverage.ViewNeighbours(c, twist, new List<IReadOnlyList<Pt>> { b }));
            // Views that only touch (no overlap) still meet.
            Assert.Equal(new[] { 0 }, TileCoverage.ViewNeighbours(Box(0, 0, 100, 100), twist, new List<IReadOnlyList<Pt>> { Box(100, 0, 200, 100) })["R"]);
            // Turned the other way round, right and left swap.
            Assert.Equal(new[] { 0 }, TileCoverage.ViewNeighbours(a, twist + Math.PI, others)["L"]);
        }

        [Fact]
        public void SecondReview_WideViews_Duplicates_TwoOnOneSide_ConcaveClips()
        {
            double twist = -Turn;
            // A wide view (500 x 250) and one the same size over the outer half of its top edge, overlapping 30 % of its height:
            // it is above (U), not to the right.
            List<Pt> wide = Box(0, 0, 500, 250);
            var n = TileCoverage.ViewNeighbours(wide, twist, new List<IReadOnlyList<Pt>> { Box(250, 175, 750, 425) });
            Assert.True(n.ContainsKey("U") && !n.ContainsKey("R"), string.Join(",", n.Keys));
            // A duplicate view of the same area is no neighbour.
            Assert.Empty(TileCoverage.ViewNeighbours(wide, twist, new List<IReadOnlyList<Pt>> { Box(0, 0, 500, 250) }));
            // Two views each meeting the right side: both listed (left to you).
            var two = TileCoverage.ViewNeighbours(wide, twist, new List<IReadOnlyList<Pt>> { Box(490, 0, 900, 120), Box(490, 130, 900, 250) });
            Assert.Equal(2, two["R"].Count);
            // An L-shaped (concave) clipped view takes no part.
            List<Pt> ell = new List<Pt> { At(500, 0), At(900, 0), At(900, 250), At(700, 250), At(700, 100), At(500, 100) };
            Assert.Empty(TileCoverage.ViewNeighbours(wide, twist, new List<IReadOnlyList<Pt>> { ell }));
        }

        [Fact]
        public void Clip_GivesTheOverlapOfTwoSquares()
        {
            var a = new List<Pt> { new Pt(0, 0), new Pt(10, 0), new Pt(10, 10), new Pt(0, 10) };
            var b = new List<Pt> { new Pt(5, 5), new Pt(15, 5), new Pt(15, 15), new Pt(5, 15) };
            Assert.Equal(25, Math.Abs(TileCoverage.Area(TileCoverage.Clip(a, b))), 9);
            // Clockwise clip outline too.
            Assert.Equal(25, Math.Abs(TileCoverage.Area(TileCoverage.Clip(a, b.AsEnumerable().Reverse().ToList()))), 9);
        }
    }
}
