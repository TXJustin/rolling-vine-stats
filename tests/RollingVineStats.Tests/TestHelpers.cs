using ClosedXML.Excel;
using RollingVineStats.Core;

namespace RollingVineStats.Tests;

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rvs-tests-" + Guid.NewGuid().ToString("N"));
    public TempFolder() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public Database NewDatabase() => new(new AppPaths(System.IO.Path.Combine(Path, "data")));
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

public static class Fixtures
{
    /// <summary>Writes a spreadsheet laid out like Amazon's: title, blank row, headers on row 3, footnotes at the end.</summary>
    public static string AmazonReport(string path, params object?[][] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("2026");
        ws.Cell(1, 1).Value = "Amazon Vine Itemized Report for 2026";
        string[] headers = ["Order Number", "ASIN", "Product Name", "Order Type", "Order Date", "Shipped Date", "Cancelled Date", "Estimated Tax Value"];
        for (var c = 0; c < headers.Length; c++) ws.Cell(3, c + 1).Value = headers[c];
        var r = 4;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Length; c++)
                ws.Cell(r, c + 1).Value = row[c] switch
                {
                    null => Blank.Value,
                    double d => d,
                    _ => row[c]!.ToString(),
                };
            r++;
        }
        ws.Cell(r + 1, 1).Value = "Important:";
        ws.Cell(r + 2, 1).Value = "Information in this document does not constitute tax, legal, or other professional advice.";
        wb.SaveAs(path);
        return path;
    }

    public static object?[] Order(string num, string asin, string ordered, string? shipped, double etv) =>
        [num, asin, "Product " + asin, "ORDER", ordered, shipped ?? "", "", etv];

    public static object?[] Cancel(string num, string asin, string ordered, string cancelled, double etv) =>
        [num, asin, "Product " + asin, "CANCELLATION", ordered, "", cancelled, -etv];

    public static Item Item(string date, bool reviewed, decimal etv = 10m, string? shipped = null) =>
        new(Guid.NewGuid().ToString(), "B000000000", "x", DateOnly.Parse(date),
            shipped is null ? null : DateOnly.Parse(shipped), etv, reviewed);
}
