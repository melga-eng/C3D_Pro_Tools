using System.Collections.Generic;
using C3DProTools.Features.Sheets.Application;
using Xunit;

namespace C3DProTools.Tests
{
    /// <summary>The key map in 460204's title block: tile numbers 5.18 across and 4.07 down (2026-11-26).</summary>
    public class KeyMapGeometryTests
    {
        private static readonly List<(double x, double y)> Grid = new List<(double, double)>
        {
            (754.9, 553.55), (760.1, 553.55), (765.3, 553.55), (786.3, 553.55),
            (760.1, 549.48), (765.3, 549.48), (770.5, 557.62),
        };

        [Fact]
        public void Pitch_is_the_nearest_neighbour_in_a_row_and_a_column()
        {
            var (dx, dy) = KeyMapGeometry.Pitch(Grid, 1.5);
            Assert.Equal(5.2, dx, 2);
            Assert.Equal(4.07, dy, 2);
        }

        [Fact]
        public void The_cell_of_tile_126_matches_the_correct_sheets_hatch()
        {
            var cell = KeyMapGeometry.Cell((786.3, 553.55), (5.2, 4.1));
            // The hatch on sheet 126-A, drawn by hand: (783.7, 551.5) - (788.9, 555.6).
            Assert.True(KeyMapGeometry.Covers((783.7, 551.5, 788.9, 555.6), cell, (5.2, 4.1)));
        }

        [Fact]
        public void A_part_only_hatch_does_not_cover_the_tile()
        {
            var cell = KeyMapGeometry.Cell((765.6, 553.55), (5.2, 4.1));
            // The stale hatch on part 122-A only: (763, 553.6) - (765.6, 555.6).
            Assert.False(KeyMapGeometry.Covers((763, 553.6, 765.6, 555.6), cell, (5.2, 4.1)));
        }

        [Fact]   // review finding 2026-11-26: scales a millionth apart must not split the vote
        public void Nearly_equal_scales_count_as_one_look()
        {
            HatchLook L(double s) => new HatchLook { Pattern = "ANSI31", Scale = s, Color = "white", Layer = "L" };
            var looks = new[] { L(0.11100049), L(0.11100049), L(0.11100049), L(0.11100051), L(0.11100051), L(0.11100051), L(0.261), L(0.261), L(0.261), L(0.261) };
            Assert.True(System.Math.Abs(KeyMapGeometry.Standard(looks).Scale - 0.111) < 1e-5);
        }

        [Fact]
        public void The_standard_look_is_the_most_common_one()
        {
            HatchLook a = new HatchLook { Pattern = "ANSI31", Scale = 0.111, Color = "white", Layer = "L" };
            HatchLook b = new HatchLook { Pattern = "ANSI31", Scale = 0.261, Color = "255,255,255", Layer = "L" };
            HatchLook std = KeyMapGeometry.Standard(new[] { a, b, new HatchLook { Pattern = "ANSI31", Scale = 0.111, Color = "white", Layer = "L" } });
            Assert.Equal(a, std);
            Assert.Equal("scale 0.261 not 0.111; colour 255,255,255 not white", b.Differences(std));
        }
    }
}
