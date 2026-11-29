using System.Collections.Generic;
using System.Linq;
using C3DProTools.Features.Networks.Logic;
using Xunit;

namespace C3D_Pro_Tools.Tests
{
    public class RouteStraightenTests
    {
        private static RouteStop End(double x, double y, double z = 0) => new RouteStop(new P3(x, y, z), false);
        private static RouteStop Box(double x, double y, double z = 0) => new RouteStop(new P3(x, y, z), true);

        // A route along X: manhole A at 0, manhole B at 30, three 10 m ducts (joints at 10 and 20), ends 1 m inside the
        // manholes' centres (trimmed to the wall). Manhole B was then moved 4 m north; the last duct's end went with it.
        private static List<RouteStop> MovedB() => new List<RouteStop>
        {
            End(1, 0, 10.0), End(10, 0, 9.9), End(10, 0, 9.9), End(20, 0, 9.8), End(20, 0, 9.8), End(29, 4, 9.7)
        };

        [Fact]
        public void PutsEveryStopOnTheLineBetweenTheManholes()
        {
            P3 a = new P3(0, 0, 0), b = new P3(30, 4, 0);
            P3[] moved = RouteStraighten.Straighten(a, b, MovedB(), out string problem);
            Assert.Null(problem);
            foreach (P3 p in moved)
            {
                double cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
                Assert.True(System.Math.Abs(cross) / a.PlanDistanceTo(b) < 1e-9, $"{p} is off the line");
            }
        }

        [Fact]
        public void KeepsEveryZ()
        {
            List<RouteStop> stops = MovedB();
            P3[] moved = RouteStraighten.Straighten(new P3(0, 0, 0), new P3(30, 4, 0), stops, out _);
            Assert.Equal(stops.Select(s => s.Point.Z), moved.Select(p => p.Z));
        }

        [Fact]
        public void EndsKeepTheirDistanceFromTheManholeCentre()
        {
            P3 a = new P3(0, 0, 0), b = new P3(30, 4, 0);
            P3[] moved = RouteStraighten.Straighten(a, b, MovedB(), out _);
            Assert.Equal(1.0, moved[0].PlanDistanceTo(a), 9);
            Assert.Equal(1.0, moved[^1].PlanDistanceTo(b), 9);
        }

        [Fact]
        public void JointsKeepTheirShareOfTheRun()
        {
            // Old plan lengths: 9, 10, ~9.85 (joints touching) -> shares of the old length, laid on the new line between the ends.
            List<RouteStop> stops = MovedB();
            P3 a = new P3(0, 0, 0), b = new P3(30, 4, 0);
            P3[] moved = RouteStraighten.Straighten(a, b, stops, out _);
            double old1 = 9, old2 = 19, oldTotal = 19 + stops[4].Point.PlanDistanceTo(stops[5].Point);
            double newTotal = moved[0].PlanDistanceTo(moved[^1]);
            Assert.Equal(old1 / oldTotal, moved[0].PlanDistanceTo(moved[1]) / newTotal, 9);
            Assert.Equal(old2 / oldTotal, moved[0].PlanDistanceTo(moved[3]) / newTotal, 9);
            // Touching ends stay touching.
            Assert.Equal(0.0, moved[1].PlanDistanceTo(moved[2]), 9);
        }

        [Fact]
        public void AStraightRunDoesNotMove()
        {
            List<RouteStop> stops = new List<RouteStop> { End(1, 0), End(15, 0), End(15, 0), End(29, 0) };
            P3[] moved = RouteStraighten.Straighten(new P3(0, 0, 0), new P3(30, 0, 0), stops, out _);
            Assert.True(RouteStraighten.MaxMove(stops, moved) < 1e-9);
        }

        [Fact]
        public void AStructureBetweenGoesOntoTheLine()
        {
            List<RouteStop> stops = new List<RouteStop> { End(1, 0), End(14, 0), Box(15, 1, 8.0), End(16, 1), End(29, 0) };
            P3[] moved = RouteStraighten.Straighten(new P3(0, 0, 0), new P3(30, 0, 0), stops, out _);
            Assert.Equal(0.0, moved[2].Y, 9);
            Assert.Equal(8.0, moved[2].Z, 9);
            // The ends beside it keep their distance from its centre (1.414 m before), on the line.
            Assert.Equal(System.Math.Sqrt(2), moved[2].PlanDistanceTo(moved[1]), 9);
            Assert.Equal(1.0, moved[2].PlanDistanceTo(moved[3]), 9);
            Assert.True(moved[1].X < moved[2].X && moved[3].X > moved[2].X);
        }

        [Fact]
        public void RefusesManholesTooCloseForTheirEnds()
        {
            // Ends 1 m inside each manhole; manhole B moved to 1.5 m from A (its end went with it).
            List<RouteStop> stops = new List<RouteStop> { End(1, 0), End(10, 0), End(10, 0), End(0.5, 0) };
            Assert.Null(RouteStraighten.Straighten(new P3(0, 0, 0), new P3(1.5, 0, 0), stops, out string problem));
            Assert.Contains("too close", problem);
        }

        // ---------- Alignments ----------

        [Fact]
        public void FollowsOnlyWhenEveryJointIsOnTheAlignment()
        {
            List<P2> alignment = new List<P2> { new P2(0, 0), new P2(30, 0) };
            Assert.True(RouteStraighten.Follows(alignment, MovedB(), 0.25));
            List<P2> parallel = new List<P2> { new P2(0, 0.6), new P2(30, 0.6) };
            Assert.False(RouteStraighten.Follows(parallel, MovedB(), 0.25));
        }

        [Fact]
        public void OnePipeRunNeverMatchesAnAlignment()
        {
            List<P2> alignment = new List<P2> { new P2(0, 0), new P2(30, 0) };
            Assert.False(RouteStraighten.Follows(alignment, new List<RouteStop> { End(1, 0), End(29, 0) }, 0.25));
        }

        [Fact]
        public void ReplacesTheOldManholeVertexAndTheBendsBetween()
        {
            // Old alignment: Z (before A), A at 0, a bend at 15, B at 30, C after. Manhole B moved to (30, 4).
            List<P2> pis = new List<P2> { new P2(-40, 0), new P2(0, 0), new P2(15, 0.1), new P2(30, 0), new P2(70, 0) };
            List<P2> result = RouteStraighten.ReplaceRun(pis, MovedB(), new P2(0, 0), new P2(30, 4), 5.0);
            Assert.Equal(new[] { new P2(-40, 0), new P2(0, 0), new P2(30, 4), new P2(70, 0) }, result);
        }

        [Fact]
        public void WorksWhenTheAlignmentRunsTheOtherWay()
        {
            List<P2> pis = new List<P2> { new P2(70, 0), new P2(30, 0), new P2(15, 0.1), new P2(0, 0), new P2(-40, 0) };
            List<P2> result = RouteStraighten.ReplaceRun(pis, MovedB(), new P2(0, 0), new P2(30, 4), 5.0);
            Assert.Equal(new[] { new P2(70, 0), new P2(30, 4), new P2(0, 0), new P2(-40, 0) }, result);
        }

        [Fact]
        public void AddsAManholeVertexWhenTheAlignmentPassedStraightThrough()
        {
            // No PI at A or B: the alignment runs from -40 to 70 straight; both manhole centres are put in.
            List<P2> pis = new List<P2> { new P2(-40, 0), new P2(70, 0) };
            List<P2> result = RouteStraighten.ReplaceRun(pis, MovedB(), new P2(0, 0), new P2(30, 4), 5.0);
            Assert.Equal(new[] { new P2(-40, 0), new P2(0, 0), new P2(30, 4), new P2(70, 0) }, result);
        }

        [Fact]
        public void AManholeAtTheAlignmentEndBecomesItsEnd()
        {
            List<P2> pis = new List<P2> { new P2(0, 0), new P2(15, 0.1), new P2(30, 0) };
            List<P2> result = RouteStraighten.ReplaceRun(pis, MovedB(), new P2(0, 0), new P2(30, 4), 5.0);
            Assert.Equal(new[] { new P2(0, 0), new P2(30, 4) }, result);
        }
        [Fact]
        public void EndsAtAMovedStructureBetweenAreNoEvidence()
        {
            // B (not chosen) was moved 4 m south with its pipe ends; the plain joints still lie on the old alignment.
            List<RouteStop> stops = new List<RouteStop> { End(1, 0), End(10, 0), End(10, 0), End(29, -4), Box(30, -4), End(31, -4), End(50, 0), End(50, 0), End(59, 0) };
            List<P2> pis = new List<P2> { new P2(-20, 0), new P2(0, 0), new P2(30, 0), new P2(60, 0), new P2(80, 0) };
            Assert.True(RouteStraighten.Follows(pis, stops, 0.25));
            List<P2> result = RouteStraighten.ReplaceRun(pis, stops, new P2(0, 0), new P2(60, 0), 5.0);
            Assert.Equal(new[] { new P2(-20, 0), new P2(0, 0), new P2(60, 0), new P2(80, 0) }, result);
        }
        [Fact]
        public void ACrossingAlignmentIsNotFollowed()
        {
            // Review: two pipes meeting at (15, 0); an unrelated north-south alignment through that joint.
            List<RouteStop> stops = new List<RouteStop> { End(1, 0), End(15, 0), End(15, 0), End(29, 4) };
            List<P2> crossing = new List<P2> { new P2(15, -20), new P2(15, 20) };
            Assert.False(RouteStraighten.Follows(crossing, stops, 0.25));
        }

        [Fact]
        public void OneJointTakesTheDirectionFromTheManholes()
        {
            // Review: one joint; the alignment runs from B's side to A's.
            List<RouteStop> stops = new List<RouteStop> { End(1, 0), End(15, 0), End(15, 0), End(29, 4) };
            List<P2> pis = new List<P2> { new P2(30, 0), new P2(0, 0) };
            List<P2> result = RouteStraighten.ReplaceRun(pis, stops, new P2(0, 0), new P2(30, 4), 5.0);
            Assert.Equal(new[] { new P2(30, 4), new P2(0, 0) }, result);
        }
    }
}
