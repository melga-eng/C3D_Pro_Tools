using System.IO;
using System.IO.Compression;
using C3DProTools.Features.PropertySets;

namespace C3DProTools.Tests;

public class XlsxReaderTests
{
    private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    // Build the XML parts in memory; no Excel, external workbook or package is needed.
    private static List<(string sheet, List<string[]> rows)> Read(string rows, string shared = null)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "xl/workbook.xml", $"""
                <workbook xmlns="{Ns}" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Cells" sheetId="1" r:id="rId1"/></sheets></workbook>
                """);
            Add(zip, "xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Target="worksheets/sheet1.xml" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"/></Relationships>
                """);
            Add(zip, "xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{Ns}\"><sheetData>{rows}</sheetData></worksheet>");
            if (shared != null) Add(zip, "xl/sharedStrings.xml", $"<sst xmlns=\"{Ns}\">{shared}</sst>");
        }
        stream.Position = 0;
        using var reader = new ZipArchive(stream, ZipArchiveMode.Read);
        return XlsxReader.Read(reader);
    }

    private static void Add(ZipArchive zip, string path, string xml)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open());
        writer.Write(xml);
    }

    [Fact]
    public void Shared_strings_keep_consecutive_items_and_rich_text_but_exclude_phonetics()
    {
        var sheets = Read("""
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="s"><v>2</v></c></row>
            """, """
            <si><t>plain</t></si><si><r><t xml:space="preserve">rich </t></r><rPh sb="0" eb="4"><t>PHONETIC</t></rPh><r><t>text</t></r></si><si><t>last</t></si>
            """);
        Assert.Equal("Cells", Assert.Single(sheets).sheet);
        Assert.Equal(new[] { "plain", "rich text", "last" }, Assert.Single(sheets[0].rows));
    }

    [Fact]
    public void Inline_strings_preserve_spaces_and_join_rich_text_runs()
    {
        var sheets = Read("""
            <row r="1"><c r="A1" t="inlineStr"><is><t xml:space="preserve">  MV &amp; LV  </t></is></c><c r="B1" t="inlineStr"><is><r><t>Duct</t></r><r><t xml:space="preserve"> bank</t></r></is></c></row>
            """);
        Assert.Equal(new[] { "  MV & LV  ", "Duct bank" }, Assert.Single(sheets[0].rows));
    }

    [Fact]
    public void Missing_B5_between_A5_and_C5_is_an_empty_cell()
    {
        var sheets = Read("""
            <row r="5"><c r="A5" t="inlineStr"><is><t>first</t></is></c><c r="C5" t="inlineStr"><is><t>third</t></is></c></row>
            """);
        Assert.Equal(new[] { "first", "", "third" }, Assert.Single(sheets[0].rows));
    }

    [Fact]
    public void Booleans_numbers_and_formula_cached_values_are_read_as_text()
    {
        var sheets = Read("""
            <row r="1"><c r="A1" t="b"><v>1</v></c><c r="B1" t="b"><v>0</v></c><c r="C1"><v>15.25</v></c><c r="D1"><f>1+2</f><v>3</v></c></row>
            """);
        Assert.Equal(new[] { "TRUE", "FALSE", "15.25", "3" }, Assert.Single(sheets[0].rows));
    }

    [Fact]
    public void Empty_cells_and_rows_do_not_lose_the_following_value()
    {
        var sheets = Read("""
            <row r="1"/><row r="2"><c r="A2"/><c r="B2"><v/></c><c r="C2"><v>7</v></c></row>
            """);
        Assert.Equal(2, sheets[0].rows.Count);
        Assert.Empty(sheets[0].rows[0]);
        Assert.Equal(new[] { "", "", "7" }, sheets[0].rows[1]);
    }

    [Theory]
    [InlineData("A1", 0)]
    [InlineData("C12", 2)]
    [InlineData("Z9", 25)]
    [InlineData("AA1", 26)]
    [InlineData("az99", 51)]
    [InlineData("XFD1048576", 16383)]
    [InlineData(null, -1)]
    [InlineData("", -1)]
    [InlineData("123", -1)]
    public void Column_returns_the_zero_based_index(string reference, int expected) =>
        Assert.Equal(expected, XlsxReader.Column(reference));

    [Fact]
    public void An_archive_without_a_workbook_is_rejected()
    {
        using var stream = new MemoryStream();
        using (var writer = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)) { }
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Assert.Throws<InvalidDataException>(() => XlsxReader.Read(zip));
    }
}
