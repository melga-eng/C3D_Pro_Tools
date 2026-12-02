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
        public void Neighbours_AndTheirSideOnPaper_FollowTheTwist()
        {
            // Tile 120 and tile 121 to its right (along the tile's long side); the view twisted so the tiles lie level on paper.
            Pt[] next = { At(690, 0), At(1380, 0), At(1380, 544), At(690, 544) };
            var labels = Labels().Concat(new List<(string, Pt)> { ("121-A", At(862, 408)), ("121-B", At(1207, 408)), ("121-C", At(862, 136)), ("121-D", At(1207, 136)) });
            Dictionary<string, TilePart> parts = TileCoverage.Parts(new[] { Tile, next }, labels).ToDictionary(p => p.Name);
            double twist = -Turn;
            Assert.True(TileCoverage.Neighbours(parts["120-A"], parts["120-B"]));
            Assert.Equal("R", TileCoverage.Side(parts["120-A"], parts["120-B"], twist));
            Assert.Equal("D", TileCoverage.Side(parts["120-A"], parts["120-C"], twist));
            Assert.Equal("U", TileCoverage.Side(parts["120-D"], parts["120-B"], twist));
            // Across the tiles: 120-B continues into 121-A on its right.
            Assert.True(TileCoverage.Neighbours(parts["120-B"], parts["121-A"]));
            Assert.Equal("R", TileCoverage.Side(parts["120-B"], parts["121-A"], twist));
            Assert.Equal("L", TileCoverage.Side(parts["121-A"], parts["120-B"], twist));
            // Corner to corner is not a neighbour.
            Assert.False(TileCoverage.Neighbours(parts["120-A"], parts["120-D"]));
            // Without the twist (paper = model), "right" is the model's east: 120-B lies up and right of 120-A, more right.
            Assert.Equal("R", TileCoverage.Side(parts["120-A"], parts["120-B"], 0));
            // Turned the other way round (180 degrees), right and left swap.
            Assert.Equal("L", TileCoverage.Side(parts["120-A"], parts["120-B"], twist + Math.PI));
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
