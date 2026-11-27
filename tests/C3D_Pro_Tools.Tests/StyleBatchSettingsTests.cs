using System.IO;
using System.Text.Json;

namespace C3DProTools.Tests
{
    public sealed class StyleBatchSettingsTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "style-batch-" + Guid.NewGuid().ToString("N"));
        public StyleBatchSettingsTests() => Directory.CreateDirectory(root);
        public void Dispose() => Directory.Delete(root, true);
        private string FileAt(string name)
        {
            string path = Path.GetFullPath(Path.Combine(root, name));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "fixture");
            return path;
        }

        [Fact]
        public void CommandSettingsPathFollowsSavedDrawingFolder()
        {
            string drawing = Path.Combine(root, "project", "plan.dwg");
            Assert.Equal(Path.Combine(root, "project", "style-batch", "batch.json"),
                StyleBatchSettings.ResolveSettingsPath("style-batch\\batch.json", drawing));
            Assert.Equal(Path.Combine(root, "batch.json"), StyleBatchSettings.ResolveSettingsPath("../batch.json", drawing));
            string absolute = Path.Combine(root, "other", "batch.json");
            Assert.Equal(absolute, StyleBatchSettings.ResolveSettingsPath(" \"" + absolute + "\" ", "Drawing1.dwg"));
            Assert.Throws<ArgumentException>(() => StyleBatchSettings.ResolveSettingsPath("batch.json", "Drawing1.dwg"));
        }

        [Fact]
        public void JsonRoundTrip_PreservesAllStepsAndResolvesRelativePaths()
        {
            string path = Path.Combine(root, "batch.json");
            File.WriteAllText(path, """
                {"files":["one.dwg"],"folder":"jobs","includeSubfolders":true,"options":{
                  "importMissing":true,"overwriteFromTemplate":true,"applyMapping":true,"mergeDuplicates":true,
                  "rename":true,"deleteUnused":true,"repeatPurge":false,"templatePath":"standard.dwt",
                  "mappingPath":"map.json","rule":{"AddPrefix":"ABC_"},"overwrite":false,"outputFolder":"out"}}
                """);
            var s = StyleBatchSettings.Load(path);
            s.Save(path);
            var again = StyleBatchSettings.Load(path);
            Assert.Equal(Path.Combine(root, "one.dwg"), Assert.Single(again.Files));
            Assert.Equal(Path.Combine(root, "jobs"), again.Folder);
            Assert.True(again.IncludeSubfolders);
            var o = again.Options;
            Assert.True(o.ImportMissing && o.OverwriteFromTemplate && o.ApplyMapping && o.MergeDuplicates && o.Rename && o.DeleteUnused);
            Assert.False(o.RepeatPurge || o.Overwrite);
            Assert.Equal(Path.Combine(root, "out"), o.OutputFolder);
            Assert.Equal(Path.Combine(root, "standard.dwt"), o.TemplatePath);
            Assert.Equal(Path.Combine(root, "map.json"), o.MappingPath);
            Assert.Equal("ABC_", o.Rule.AddPrefix);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("{\"files\":null}")]
        [InlineData("{\"options\":null}")]
        [InlineData("{\"files\":[\"\"]}")]
        public void NullAndEmptySettingsAreRejected(string json)
        {
            string path = FileAt("settings.json");
            File.WriteAllText(path, json);
            Assert.Throws<ArgumentException>(() => StyleBatchSettings.Load(path));
        }

        [Fact]
        public void UnknownStepCannotSilentlyUseDefaults()
        {
            string path = FileAt("settings.json");
            File.WriteAllText(path, "{\"options\":{\"mergeDuplicate\":true}}");
            Assert.Throws<JsonException>(() => StyleBatchSettings.Load(path));
        }

        [Fact]
        public void FolderAddsOnlyDrawings_RecursionOptional_ExplicitFilesDeduplicated()
        {
            string a = FileAt("A.DWG"), b = FileAt("sub/B.dwg");
            FileAt("ignore.bak");
            FileAt(".c3dpro-0123456789abcdef.dwg");
            FileAt("sub/.C3DPRO-crash.DWG");
            var s = new StyleBatchSettings { Files = new() { a, a.ToLowerInvariant() }, Folder = root };
            Assert.Equal(new[] { a }, s.DrawingFiles());
            s.IncludeSubfolders = true;
            Assert.Equal(new[] { a, b }, s.DrawingFiles());
        }

        [Fact]
        public void OutputCannotReplaceTemplateOrAnyInput()
        {
            string source = FileAt("in/A.dwg"), template = FileAt("out/A.dwg");
            var s = new StyleBatchSettings { Files = new() { source }, Options = new()
                { MergeDuplicates = true, ImportMissing = true, TemplatePath = template, Overwrite = false, OutputFolder = Path.GetDirectoryName(template) } };
            Assert.Throws<ArgumentException>(() => s.Validate(s.DrawingFiles()));
            s.Options.TemplatePath = source;
            s.Options.Overwrite = true;
            Assert.Throws<ArgumentException>(() => s.Validate(s.DrawingFiles()));
            s.Options.ImportMissing = false; // a remembered template is not an input to a cleanup-only run
            Assert.True(s.Validate(s.DrawingFiles()).Ok);
        }

        [Fact]
        public void InvalidRuleAndMissingRequiredInputsRejectedBeforeRunning()
        {
            var s = new StyleBatchSettings { Files = new() { FileAt("A.dwg") } };
            Assert.Throws<ArgumentException>(() => s.Validate(s.DrawingFiles()));
            s.Options.ImportMissing = true;
            Assert.Throws<ArgumentException>(() => s.Validate(s.DrawingFiles()));
            s.Options.ImportMissing = false;
            s.Options.Rename = true;
            s.Options.Rule = new RenameRule { Find = "[", UseRegex = true };
            Assert.Throws<ArgumentException>(() => s.Validate(s.DrawingFiles()));
        }

        [Fact]
        public void ReportIsOneLineAndIncludesSavedCountsAndSkipReason()
        {
            var r = new BatchFileResult { File = "A.dwg", Status = "Skipped", Note = "open elsewhere/read-only\r\nlocked" };
            string line = r.ReportLine();
            Assert.Contains("A.dwg | Skipped | imported=0 | merged=0 | renamed=0 | deleted=0", line);
            Assert.Contains("open elsewhere/read-only", line);
            Assert.DoesNotContain('\n', line);
            Assert.DoesNotContain('\r', line);
            Assert.Equal("\"style \"\"A\"\"\nused\"", BatchFileResult.CsvCell("style \"A\"\nused"));
        }
    }
}
