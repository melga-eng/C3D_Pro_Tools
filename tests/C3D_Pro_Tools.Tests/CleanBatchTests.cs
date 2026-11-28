using System.IO;
using System.Text.Json;

namespace C3DProTools.Tests
{
    public sealed class CleanBatchTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "clean-batch-" + Guid.NewGuid().ToString("N"));
        public CleanBatchTests() => Directory.CreateDirectory(root);
        public void Dispose() => Directory.Delete(root, true);
        private string At(string path) => Path.GetFullPath(Path.Combine(root, path));
        private string Touch(string path)
        {
            path = At(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "fixture");
            return path;
        }

        [Fact]
        public void DiscoveryFiltersExplicitAndFolderFilesAndSortsWithoutDuplicates()
        {
            string a = Touch("A.DWG"), z = Touch("Z.dwg"), b = Touch("sub/B.dwg");
            string hidden = Touch(".C3DPRO-stage.dwg"), backup = Touch("_BACKUP_old.dwg"), template = Touch("plan.dwt");
            Touch("sub/.c3dpro-stage.dwg"); Touch("sub/_backup_old.dwg"); Touch("plan.bak");
            var s = new CleanBatchSettings { Folder = root, Files = new() { z, z.ToLowerInvariant(), hidden, backup, template } };
            Assert.Equal(new[] { a, z }, CleanBatchOperation.DrawingFiles(s));
            s.IncludeSubfolders = true;
            Assert.Equal(new[] { a, b, z }, CleanBatchOperation.DrawingFiles(s));
        }

        [Fact]
        public void ValidationRejectsMissingDrawingsFolderCollisionsAndAnySourceOverwrite()
        {
            var s = new CleanBatchSettings();
            Assert.Contains("drawing", CleanBatchOperation.Validate(s, new()));
            var files = new List<string> { At("in/A.dwg") };
            Assert.Contains("output folder", CleanBatchOperation.Validate(s, files));
            s.OutputFolder = At("out");
            Assert.Null(CleanBatchOperation.Validate(s, files));
            files.Add(At("other/a.DWG"));
            Assert.Contains("same name", CleanBatchOperation.Validate(s, files));
            files.RemoveAt(1);
            s.OutputFolder = At("in");
            Assert.Contains("source", CleanBatchOperation.Validate(s, files));
            s.Suffix = "_clean";
            Assert.Null(CleanBatchOperation.Validate(s, files));
            files.Add(At("in/A_clean.dwg"));
            Assert.Contains("source", CleanBatchOperation.Validate(s, files));
            s.Suffix = "../escape";
            Assert.Contains("suffix", CleanBatchOperation.Validate(s, files));
        }

        [Fact]
        public void MappingCopiesEveryFlagAndCaseInsensitiveNetworkNameSet()
        {
            // Check each switch alone as well as all together: crossed flags cannot pass this test.
            var flags = typeof(CleanBatchOptions).GetProperties().Where(p => p.PropertyType == typeof(bool)).ToList();
            foreach (var flag in flags)
            {
                var plain = new CleanBatchOptions { DeepPurge = false };
                flag.SetValue(plain, true);
                var mapped = CleanBatchOperation.ToCleanup(plain);
                foreach (var other in flags)
                    Assert.Equal(other == flag, (bool)typeof(CleanupOptions).GetField(other.Name).GetValue(mapped));
            }
            var o = new CleanBatchOptions { Xrefs = "bind", DataReferences = "Strip",
                GravityNetworks = new() { "MV", "mv" }, PressureNetworks = new() { "Water" } };
            var result = CleanBatchOperation.ToCleanup(o);
            Assert.Equal(XrefHandling.Bind, result.Xrefs);
            Assert.Equal(DataReferenceHandling.Strip, result.DataReferences);
            Assert.Single(result.GravityNetworks);
            Assert.Contains("water", result.PressureNetworks);
            o.GravityNetworks.Clear();
            Assert.Single(result.GravityNetworks);
        }

        [Theory]
        [InlineData("DetachAl", "Leave")]
        [InlineData("1", "Leave")]
        [InlineData("Keep", "Unknown")]
        [InlineData("Keep", "0")]
        [InlineData(null, "Leave")]
        public void UnknownOrNumericEnumsAreRefused(string xrefs, string references) =>
            Assert.Throws<ArgumentException>(() => CleanBatchOperation.ToCleanup(new() { Xrefs = xrefs, DataReferences = references }));

        [Fact]
        public void JsonRoundTripResolvesAllPathsBesideSettingsAndPreservesOptions()
        {
            string path = At("batch.json");
            var s = new CleanBatchSettings { Files = new() { "one.dwg", "sub/two.dwg" }, Folder = "jobs",
                OutputFolder = "out", IncludeSubfolders = true, Suffix = "_clean", Options = new() {
                    Corridors = true, Surfaces = true, Alignments = true, CogoPoints = true, FeatureLines = true,
                    Parcels = true, LabelsTables = true, Annotations = true, Blocks = true, CadGeometry = true,
                    Sheets = true, DeepPurge = false, Xrefs = "DetachAll", DataReferences = "Strip",
                    GravityNetworks = new() { "MV" }, PressureNetworks = new() { "Water" } } };
            s.Save(path);
            var loaded = CleanBatchSettings.Load(path);
            loaded.Save(path);
            var again = CleanBatchOperation.Load(path);
            Assert.Equal(new[] { At("one.dwg"), At("sub/two.dwg") }, again.Files);
            Assert.Equal(At("jobs"), again.Folder);
            Assert.Equal(At("out"), again.OutputFolder);
            Assert.True(again.IncludeSubfolders);
            Assert.Equal("_clean", again.Suffix);
            Assert.Equal(JsonSerializer.Serialize(s.Options), JsonSerializer.Serialize(again.Options));
        }

        [Fact]
        public void CommandPathUsesDrawingFolderAndRejectsUnsavedRelativePath()
        {
            Assert.Equal(At("settings/batch.json"), CleanBatchOperation.ResolveSettingsPath("settings/batch.json", At("plan.dwg")));
            Assert.Equal(At("batch.json"), CleanBatchOperation.ResolveSettingsPath(" \"" + At("batch.json") + "\" ", "Drawing1.dwg"));
            Assert.Throws<ArgumentException>(() => CleanBatchOperation.ResolveSettingsPath("batch.json", "Drawing1.dwg"));
        }

        [Theory]
        [InlineData("null")]
        [InlineData("{\"Options\":null}")]
        [InlineData("{\"Files\":null}")]
        public void NullJsonMembersRefused(string json)
        {
            string path = Touch("batch.json"); File.WriteAllText(path, json);
            Assert.Throws<ArgumentException>(() => CleanBatchOperation.Load(path));
        }

        [Fact]
        public void MisspelledOptionRefused()
        {
            string path = Touch("batch.json"); File.WriteAllText(path, "{\"Options\":{\"CadGeomtry\":true}}");
            Assert.Throws<JsonException>(() => CleanBatchOperation.Load(path));
        }
    }
}
