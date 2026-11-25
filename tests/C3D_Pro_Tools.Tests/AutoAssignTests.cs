using C3DProTools.Features.PropertySets;
using Xunit;

namespace C3DProTools.Tests;

public class AutoAssignTests
{
    private static AlignmentLine Straight(string name = "P", double y = 0) => new()
    {
        Name = name,
        Points = new() { (0, 0, y), (4000, 4000, y) }
    };

    private static PartSpot Part(double station, double offset, string system = "MV") => new()
    {
        Handle = "synthetic", Structure = true, X = station, Y = offset, System = system
    };

    private static SegmentRef Segment(string name = "Txwy. L - 2650 to 3000",
        string system = "MV", string side = "Airside") =>
        AutoAssign.Parse($"Construction > Central > {side} > Phase 2 > {system} Network > {name}");

    private static (SegmentRef seg, string why) Place(PartSpot part, SegmentRef[] segments, int airsideSign = 1) =>
        AutoAssign.Place(part, segments,
            new[] { new TaxiwayKey { Taxiway = "L", Alignment = "P", Shift = 0, AirsideSign = airsideSign } },
            new Dictionary<string, AlignmentLine> { ["P"] = Straight() }, maxOffset: 100);

    [Fact]
    public void Parse_reads_full_path_system_side_and_along_range()
    {
        const string path = "Construction > Central Airside > Airside > Phase 2 & 3 > MV Network > Along Txwy. L - 2650 to 3000";
        var segment = AutoAssign.Parse(path);

        Assert.Equal(path.Substring("Construction > ".Length), segment.Segment);
        Assert.True(segment.HasRange);
        Assert.Equal("L", segment.Taxiway);
        Assert.True(segment.Along);
        Assert.Equal(2650, segment.From);
        Assert.Equal(3000, segment.To);
        Assert.Equal("MV", segment.System);
        Assert.Equal("Airside", segment.Side);
        Assert.Null(segment.Qualifier);
    }

    [Fact]
    public void Parse_reads_numbered_taxiway_without_along()
    {
        var segment = AutoAssign.Parse("Construction > Central Airside > Airside > Phase 2 & 3 > MV Network > Txwy. M12 - 0050 to 0232");

        Assert.True(segment.HasRange);
        Assert.Equal("M12", segment.Taxiway);
        Assert.False(segment.Along);
        Assert.Equal(50, segment.From);
        Assert.Equal(232, segment.To);
        Assert.Equal("MV", segment.System);
        Assert.Equal("Airside", segment.Side);
    }

    [Fact]
    public void Parse_preserves_qualifier_and_negative_chainages()
    {
        var segment = AutoAssign.Parse("Along Txwy. L (Upper Side) - -0400 to -0100");

        Assert.True(segment.HasRange);
        Assert.Equal("L", segment.Taxiway);
        Assert.True(segment.Along);
        Assert.Equal("(Upper Side)", segment.Qualifier);
        Assert.Equal(-400, segment.From);
        Assert.Equal(-100, segment.To);
    }

    [Fact]
    public void Parse_multiple_references_without_range_are_not_automatic()
    {
        var segment = AutoAssign.Parse("Along Runway Start & Txwy. Y");

        Assert.False(segment.HasRange);
        Assert.Null(segment.Taxiway);
        Assert.True(double.IsNaN(segment.From));
        Assert.True(double.IsNaN(segment.To));
    }

    [Fact]
    public void Parse_paving_range_has_no_utility_system()
    {
        var segment = AutoAssign.Parse("Multiple Airside > Phase 04 > Taxiway > Txwy. L - 1900 to 3400 - Asphalt");

        Assert.True(segment.HasRange);
        Assert.Equal("L", segment.Taxiway);
        Assert.False(segment.Along);
        Assert.Equal(1900, segment.From);
        Assert.Equal(3400, segment.To);
        Assert.Null(segment.System);
    }

    [Theory]
    [InlineData("ICT")]
    [InlineData("LV")]
    public void Parse_reads_other_utility_systems(string system)
    {
        var segment = Segment(system: system);

        Assert.True(segment.HasRange);
        Assert.Equal(system, segment.System);
    }

    [Theory]
    [InlineData("M05", "M5")]
    [InlineData("E03", "E3")]
    [InlineData("G01", "G1")]
    public void Normal_removes_numeric_padding(string input, string expected) =>
        Assert.Equal(expected, AutoAssign.Normal(input));

    [Theory]
    [InlineData(12, 12)]
    [InlineData(-12, -12)]
    [InlineData(0, 0)]
    public void StationOffset_interpolates_station_and_signed_offset(double y, double expectedOffset)
    {
        var line = new AlignmentLine { Name = "P", Points = new() { (1000, 0, 0), (1200, 100, 0) } };

        var result = line.StationOffset(25, y);

        Assert.True(result.HasValue);
        Assert.Equal(1050, result.Value.station, 8);
        Assert.Equal(expectedOffset, result.Value.offset, 8);
        Assert.Equal(0, result.Value.angle, 8);
    }

    [Theory]
    [InlineData(-1.01)]
    [InlineData(4001.01)]
    public void StationOffset_rejects_points_more_than_one_metre_beyond_either_end(double x) =>
        Assert.Null(Straight().StationOffset(x, 10));

    [Theory]
    [InlineData(80, 5, 80, 5, 0)]
    [InlineData(95, 60, 160, 5, Math.PI / 2)]
    public void StationOffset_uses_nearer_leg_of_L_shape(double x, double y,
        double station, double offset, double angle)
    {
        var line = new AlignmentLine
        {
            Name = "L-shape", Points = new() { (0, 0, 0), (100, 100, 0), (200, 100, 100) }
        };

        var result = line.StationOffset(x, y);

        Assert.True(result.HasValue);
        Assert.Equal(station, result.Value.station, 8);
        Assert.Equal(offset, result.Value.offset, 8);
        Assert.Equal(angle, result.Value.angle, 8);
    }

    [Fact]
    public void Learn_chooses_P_and_intersects_shift_limits_from_all_parts()
    {
        var segment = Segment();
        var assigned = new[] { (segment, Part(1700, 50)), (segment, Part(1870, 50)), (segment, Part(2040, 50)) };

        var key = AutoAssign.Learn("L", assigned, new[] { Straight("Q", 1000), Straight() }, 100, out var why);

        Assert.NotNull(key);
        Assert.Null(why);
        Assert.Equal("L", key.Taxiway);
        Assert.Equal("P", key.Alignment);
        // max(2650 - station) = 950; min(3000 - station) = 960.
        Assert.Equal(950, key.ShiftMin);
        Assert.Equal(960, key.ShiftMax);
        Assert.Equal(955, key.Shift);
        Assert.Equal(1, key.AirsideSign);
    }

    [Fact]
    public void Learn_prefers_zero_when_it_is_inside_the_allowed_shift_range()
    {
        var segment = Segment();

        var key = AutoAssign.Learn("L", new[] { (segment, Part(2700, 50)), (segment, Part(2900, 50)) },
            new[] { Straight() }, 100, out var why);

        Assert.NotNull(key);
        Assert.Null(why);
        Assert.Equal(-50, key.ShiftMin);
        Assert.Equal(100, key.ShiftMax);
        Assert.Equal(0, key.Shift); // The midpoint would be 25.
    }

    [Fact]
    public void Learn_rejects_an_alignment_if_even_one_part_exceeds_maxOffset()
    {
        var segment = Segment();

        var key = AutoAssign.Learn("L", new[] { (segment, Part(1700, 50)), (segment, Part(1870, 50)), (segment, Part(2040, 101)) },
            new[] { Straight() }, 100, out var why);

        Assert.Null(key);
        Assert.False(string.IsNullOrWhiteSpace(why));
        Assert.Contains("no alignment within", why);
    }

    [Fact]
    public void Learn_rejects_shifts_with_no_common_value()
    {
        var segment = Segment();

        var key = AutoAssign.Learn("L", new[] { (segment, Part(1700, 50)), (segment, Part(2100, 50)) },
            new[] { Straight() }, 100, out var why);

        Assert.Null(key); // Required shift >= 950 and <= 900.
        Assert.False(string.IsNullOrWhiteSpace(why));
        Assert.Contains("one shift", why);
    }

    [Fact]   // Codex flagged this as a bug; it is the 1 m tolerance for parts sitting at a segment's chainage limit (kept, 2026-11-25)
    public void Learn_accepts_a_half_metre_miss_at_the_segment_limits()
    {
        var segment = Segment();

        var key = AutoAssign.Learn("L", new[] { (segment, Part(1700, 50)), (segment, Part(2050.5, 50)) },
            new[] { Straight() }, 100, out _);

        Assert.NotNull(key);
        Assert.Equal(950, key.Shift);
    }

    [Fact]
    public void Learn_rejects_a_miss_beyond_one_metre()
    {
        var segment = Segment();

        var key = AutoAssign.Learn("L", new[] { (segment, Part(1700, 50)), (segment, Part(2052, 50)) },
            new[] { Straight() }, 100, out var why);

        Assert.Null(key); // shift >= 950 and <= 948: no common shift
        Assert.False(string.IsNullOrWhiteSpace(why));
    }

    [Fact]
    public void Place_ICT_part_cannot_take_an_MV_segment()
    {
        var result = Place(Part(2800, 20, "ICT"), new[] { Segment() });

        Assert.Null(result.seg);
        Assert.False(string.IsNullOrWhiteSpace(result.why));
    }

    [Fact]
    public void Place_ICT_part_takes_its_own_system_despite_an_overlapping_MV_segment()
    {
        var ict = Segment(system: "ICT");

        var result = Place(Part(2800, 20, "ICT"), new[] { Segment(), ict });

        Assert.Same(ict, result.seg);
        Assert.Null(result.why);
    }

    [Fact]
    public void Place_never_takes_a_segment_without_a_system()
    {
        var paving = AutoAssign.Parse("Multiple Airside > Phase 04 > Taxiway > Txwy. L - 1900 to 3400 - Asphalt");

        var result = Place(Part(2800, 20), new[] { paving });

        Assert.Null(paving.System);
        Assert.Null(result.seg);
        Assert.False(string.IsNullOrWhiteSpace(result.why));
    }

    [Theory]
    [InlineData(1, 20, "Airside")]
    [InlineData(1, -20, "Landside")]
    [InlineData(-1, -20, "Airside")]
    [InlineData(-1, 20, "Landside")]
    public void Place_uses_learned_airside_sign(int sign, double offset, string expectedSide)
    {
        var airside = Segment();
        var landside = Segment(side: "Landside");

        var result = Place(Part(2800, offset), new[] { airside, landside }, sign);

        Assert.Same(expectedSide == "Airside" ? airside : landside, result.seg);
        Assert.Null(result.why);
    }

    [Theory]
    [InlineData(30.01, true)]
    [InlineData(30, false)]
    [InlineData(29.99, false)]
    [InlineData(-50, true)]
    [InlineData(-20, false)]
    public void Place_prefers_along_only_beyond_thirty_metres(double offset, bool expectedAlong)
    {
        var on = Segment(side: null);
        var along = Segment("Along Txwy. L - 2650 to 3000", side: null);

        var result = Place(Part(2800, offset), new[] { on, along });

        Assert.Same(expectedAlong ? along : on, result.seg);
        Assert.Null(result.why);
    }

    [Theory]
    [InlineData(false, 20)]
    [InlineData(true, 50)]
    public void Place_reports_between_for_overlapping_same_kind_at_equal_offsets(bool along, double offset)
    {
        string prefix = along ? "Along " : "";
        var first = Segment($"{prefix}Txwy. L - 2650 to 3000");
        var second = Segment($"{prefix}Txwy. L - 2700 to 3100");

        var result = Place(Part(2800, offset), new[] { first, second });

        Assert.Null(result.seg);
        Assert.Contains("between", result.why);
    }

    [Fact]
    public void Place_explains_when_only_segments_on_the_other_side_exist()
    {
        var result = Place(Part(2800, -20), new[] { Segment() });

        Assert.Null(result.seg);
        Assert.Contains("other side", result.why);
    }

    [Fact]
    public void Place_never_chooses_a_qualified_segment()
    {
        var qualified = Segment("Txwy. L (Upper Side) - 2650 to 3000");

        var result = Place(Part(2800, 20), new[] { qualified });

        Assert.Equal("(Upper Side)", qualified.Qualifier);
        Assert.Null(result.seg);
        Assert.False(string.IsNullOrWhiteSpace(result.why));
    }

    [Fact]
    public void Place_ignores_a_qualified_segment_when_an_unqualified_one_fits()
    {
        var plain = Segment();

        var result = Place(Part(2800, 20), new[] { Segment("Txwy. L (Upper Side) - 2650 to 3000"), plain });

        Assert.Same(plain, result.seg);
        Assert.Null(result.why);
    }

    // Review findings 2026-11-25 (Codex end review of the automatic assignment).

    [Fact]
    public void Place_leaves_a_part_whose_chainage_is_not_certain()
    {
        // One hand-picked run allows shifts 0..400: a part at station 2800 could be in 2650-3000 or 3000-3400.
        var key = new TaxiwayKey { Taxiway = "L", Alignment = "P", Shift = 200, ShiftMin = 0, ShiftMax = 400, AirsideSign = 1 };
        var result = AutoAssign.Place(Part(2800, 50), new[] { Segment("Along Txwy. L - 2650 to 3000"), Segment("Along Txwy. L - 3000 to 3400") },
            new[] { key }, new Dictionary<string, AlignmentLine> { ["P"] = Straight() }, maxOffset: 100);

        Assert.Null(result.seg);
        Assert.Contains("not certain", result.why);
    }

    [Fact]
    public void Place_never_places_a_part_of_unknown_system()
    {
        var result = Place(Part(2800, 20, system: null), new[] { Segment() });

        Assert.Null(result.seg);
        Assert.Contains("system", result.why);
    }

    [Fact]
    public void StationOffset_is_null_beyond_the_end_even_with_short_inner_legs()
    {
        var line = new AlignmentLine { Name = "P", Points = new() { (0, 0, 0), (96, 96, 0), (98, 98, 0), (100, 100, 0) } };

        Assert.Null(line.StationOffset(110, 0));
        Assert.NotNull(line.StationOffset(100.5, 0));
    }
}
