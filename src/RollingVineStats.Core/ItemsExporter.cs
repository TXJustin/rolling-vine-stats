using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace RollingVineStats.Core;

/// <summary>One line of an Items &amp; Reviews export.</summary>
public sealed record ExportRow(
    DateOnly OrderDate,
    string OrderNumber,
    string Asin,
    string Product,
    DateOnly? ShippedDate,
    decimal Etv,
    bool Reviewed,
    DateOnly? ReviewDate,
    int? Stars,
    string? ReviewTitle,
    string? ReviewText,
    DateOnly? RollOffDate);

/// <summary>Writes the Items &amp; Reviews list to CSV or to an Excel workbook.</summary>
public static class ItemsExporter
{
    private static readonly string[] Headers =
    [
        "Order date", "Order number", "ASIN", "Product", "Shipped date", "ETV", "Reviewed",
        "Review date", "Stars", "Review title", "Review text", "Roll-off date",
    ];

    /// <summary>
    /// CSV with a UTF-8 byte order mark (so Excel shows ★ and accented letters correctly) and ISO dates
    /// (yyyy-MM-dd, which every spreadsheet reads the same way).
    /// </summary>
    public static void WriteCsv(string path, IEnumerable<ExportRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Headers.Select(Csv)));
        foreach (var r in rows)
        {
            string[] cells =
            [
                Date(r.OrderDate), r.OrderNumber, r.Asin, r.Product, Date(r.ShippedDate),
                r.Etv.ToString("0.00", CultureInfo.InvariantCulture), r.Reviewed ? "Yes" : "No",
                Date(r.ReviewDate), r.Stars?.ToString(CultureInfo.InvariantCulture) ?? "",
                r.ReviewTitle ?? "", r.ReviewText ?? "", Date(r.RollOffDate),
            ];
            sb.AppendLine(string.Join(",", cells.Select(Csv)));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static void WriteXlsx(string path, IEnumerable<ExportRow> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Items & Reviews");
        for (var c = 0; c < Headers.Length; c++) ws.Cell(1, c + 1).Value = Headers[c];

        var row = 2;
        foreach (var r in rows)
        {
            ws.Cell(row, 1).Value = r.OrderDate.ToDateTime(TimeOnly.MinValue);
            ws.Cell(row, 2).Value = r.OrderNumber;
            ws.Cell(row, 3).Value = r.Asin;
            ws.Cell(row, 4).Value = r.Product;
            if (r.ShippedDate is { } shipped) ws.Cell(row, 5).Value = shipped.ToDateTime(TimeOnly.MinValue);
            ws.Cell(row, 6).Value = r.Etv;
            ws.Cell(row, 7).Value = r.Reviewed ? "Yes" : "No";
            if (r.ReviewDate is { } reviewed) ws.Cell(row, 8).Value = reviewed.ToDateTime(TimeOnly.MinValue);
            if (r.Stars is { } stars) ws.Cell(row, 9).Value = stars;
            ws.Cell(row, 10).Value = r.ReviewTitle ?? "";
            ws.Cell(row, 11).Value = r.ReviewText ?? "";
            if (r.RollOffDate is { } rollOff) ws.Cell(row, 12).Value = rollOff.ToDateTime(TimeOnly.MinValue);
            row++;
        }

        var last = Math.Max(row - 1, 1);
        foreach (var c in new[] { 1, 5, 8, 12 }) ws.Range(2, c, last, c).Style.DateFormat.Format = "mm/dd/yyyy";
        ws.Range(2, 6, last, 6).Style.NumberFormat.Format = "$#,##0.00";
        ws.Range(1, 1, last, Headers.Length).SetAutoFilter();
        ws.Row(1).Style.Font.Bold = true;
        ws.SheetView.FreezeRows(1);
        ws.Columns(1, Headers.Length).AdjustToContents(1, Math.Min(last, 500));
        // Long text would make columns hundreds of characters wide.
        ws.Column(4).Width = Math.Min(ws.Column(4).Width, 60);
        ws.Column(10).Width = Math.Min(ws.Column(10).Width, 40);
        ws.Column(11).Width = Math.Min(ws.Column(11).Width, 80);
        wb.SaveAs(path);
    }

    private static string Date(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static string Csv(string value)
    {
        // A cell starting with = + @ (or - followed by something other than a space) would be run as a formula
        // by Excel; a leading apostrophe keeps it as text.
        if (value.Length > 0 && (value[0] is '=' or '+' or '@' || (value[0] == '-' && value.Length > 1 && !char.IsWhiteSpace(value[1]))))
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
