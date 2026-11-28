using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace C3DProTools.Tests
{
    public sealed class StyleBatchRenameMappingTests
    {
        private static StyleMappingRow Row(string collection, string name) => new StyleMappingRow
            { Collection = collection, Name = name, Category = collection };

        [Fact]
        public void UnionCountsDrawingsRatherThanRowsAndKeepsCollectionsSeparate()
        {
            var drawings = new[] {
                new[] { Row("Pipe", "custom"), Row("Pipe", "CUSTOM"), Row("Pipe", "Standard"), Row("Text", "custom") },
                new[] { Row("Pipe", "Custom"), Row("Pipe", "second") },
                new[] { Row("Pipe", "second") }
            };
            var result = StyleMappingRows.Union(drawings, new[] { Row("Pipe", "STANDARD") });
            Assert.Equal(3, result.Count);
            Assert.Equal(2, result.Single(s => s.Collection == "Pipe" && s.Name == "custom").Count);
            Assert.Equal(2, result.Single(s => s.Name == "second").Count);
            Assert.Equal(1, result.Single(s => s.Collection == "Text").Count);
            Assert.DoesNotContain(result, s => s.Name == "Standard");
            Assert.Equal(0, drawings[0][0].Count); // the union does not mutate input snapshots
        }

        [Fact]
        public void EmptyAndAllStandardDrawingsProduceNoMappingRows()
        {
            Assert.Empty(StyleMappingRows.Union(new[] { new StyleMappingRow[0] }, new StyleMappingRow[0]));
            Assert.Empty(StyleMappingRows.Union(new[] { new[] { Row("Pipe", "standard") } }, new[] { Row("Pipe", "Standard") }));
        }

        [Fact]
        public void FieldsRetainEveryOptionAndPersistAsBatchRule()
        {
            var rule = RenameRule.FromFields("^OLD-", "NEW-", true, true, "KSIA-", "NEW-", "-END", "-old", 1, true);
            Assert.True(rule.TargetDescription && rule.MatchCase && rule.UseRegex);
            Assert.Equal("KSIA-PIPE-END", rule.Apply("OLD-Pipe-old", out string error));
            Assert.Null(error);
            var batch = new StyleBatchSettings { Options = new BatchOptions { Rename = true, Rule = rule } };
            var saved = JsonSerializer.Deserialize<StyleBatchSettings>(JsonSerializer.Serialize(batch, StyleBatchSettings.Json), StyleBatchSettings.Json).Options.Rule;
            Assert.Equal(rule.Find, saved.Find);
            Assert.Equal(rule.Replace, saved.Replace);
            Assert.Equal(rule.RemovePrefix, saved.RemovePrefix);
            Assert.Equal(rule.RemoveSuffix, saved.RemoveSuffix);
            Assert.Equal(rule.AddPrefix, saved.AddPrefix);
            Assert.Equal(rule.AddSuffix, saved.AddSuffix);
            Assert.Equal(rule.CaseMode, saved.CaseMode);
            Assert.True(saved.TargetDescription && saved.MatchCase && saved.UseRegex);
        }

        [Fact]
        public void EmptyFieldsAreEmptyAndRegexErrorsReachThePreview()
        {
            Assert.True(RenameRule.FromFields(null, null, false, false, null, null, null, null, -1, false).IsEmpty);
            var rule = RenameRule.FromFields("[", "", false, true, "", "", "", "", 0, false);
            Assert.Null(rule.Apply("example", out string error));
            Assert.StartsWith("Invalid pattern:", error);
        }
    }
}
