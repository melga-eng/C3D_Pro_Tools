namespace C3DProTools.Tests
{
    public sealed class StyleOperationResultTests
    {
        [Fact]
        public void ReportOnlyPurgeSkipsRemainNotesWithoutProblemsAcrossPasses()
        {
            var total = new OpResult("Purge");
            var pass = new OpResult("Delete") { Changed = 3, Skipped = 2, InformationalSkipped = 2 };
            pass.Log.Add("Grass Hatch: kept (report only)");
            total.Add(pass);
            total.Add(new OpResult("Delete") { Skipped = 1, InformationalSkipped = 1 });
            Assert.False(total.HasProblems);
            Assert.Equal(3, total.Changed);
            Assert.Contains("3 skipped", total.Summary("changed"));
            Assert.Contains("Grass Hatch: kept (report only)", total.Log);
        }

        [Theory]
        [InlineData(3, 2, 0)] // A real skip alongside report-only notes.
        [InlineData(2, 2, 1)] // An erase error alongside report-only notes.
        [InlineData(1, 0, 0)] // A rename conflict or incomplete merge.
        public void ActionableSkipsAndErrorsRemainProblems(int skipped, int reportOnly, int failed)
        {
            var total = new OpResult("Purge");
            total.Add(new OpResult("Delete") { Skipped = skipped, InformationalSkipped = reportOnly, Failed = failed });
            Assert.True(total.HasProblems);
        }
    }
}
