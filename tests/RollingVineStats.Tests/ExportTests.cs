using System.Text;
using ClosedXML.Excel;
using RollingVineStats.Core;

namespace RollingVineStats.Tests;

public class ExportTests
{
    private static readonly ExportRow[] Rows =
    [
        new(new DateOnly(2026, 11, 2), "111-0000000-0000001", "B000000001", "Mug, \"Large\", 16 oz", new DateOnly(2026, 11, 4),
            12.5m, true, new DateOnly(2026, 11, 10), 4, "=Nice mug", "Line one\nLine two ★", new DateOnly(2027, 5, 1)),
        new(new DateOnly(2025, 3, 1), "111-0000000-0000002", "B000000002", "Lamp", null,
            0m, false, null, null, null, null, null),
    ];

    [Fact]
    public void Csv_quotes_text_guards_formulas_and_has_a_bom()
    {
        using var t = new TempFolder();
        var path = t.File("items.csv");
        ItemsExporter.WriteCsv(path, Rows);

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var text = Encoding.UTF8.GetString(bytes[3..]);
        Assert.StartsWith("Order date,Order number,ASIN,Product,", text);
        Assert.Contains("2026-11-02,111-0000000-0000001,B000000001,\"Mug, \"\"Large\"\", 16 oz\",2026-11-04,12.50,Yes,2026-11-10,4,'=Nice mug,\"Line one\nLine two ★\",2027-05-01", text);
        Assert.Contains("2025-03-01,111-0000000-0000002,B000000002,Lamp,,0.00,No,,,,,", text);
    }

    [Fact]
    public void Xlsx_has_real_dates_numbers_and_all_rows()
    {
        using var t = new TempFolder();
        var path = t.File("items.xlsx");
        ItemsExporter.WriteXlsx(path, Rows);

        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        Assert.Equal("Order date", ws.Cell(1, 1).GetString());
        Assert.Equal(new DateTime(2026, 11, 2), ws.Cell(2, 1).GetDateTime());
        Assert.Equal(12.5, ws.Cell(2, 6).GetDouble());
        Assert.Equal(4, ws.Cell(2, 9).GetDouble());
        Assert.Equal("=Nice mug", ws.Cell(2, 10).GetString());
        Assert.False(ws.Cell(2, 10).HasFormula);
        Assert.Equal("Lamp", ws.Cell(3, 4).GetString());
        Assert.True(ws.Cell(3, 5).IsEmpty());
        Assert.True(ws.Cell(4, 1).IsEmpty());
    }
}
