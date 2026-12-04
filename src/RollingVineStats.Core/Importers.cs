using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace RollingVineStats.Core;

public sealed class ImportException(string message) : Exception(message);

/// <summary>Reads Amazon's "Vine Itemized Report" spreadsheet.</summary>
public static partial class AmazonReportReader
{
    private static readonly string[] RequiredHeaders =
        ["Order Number", "ASIN", "Product Name", "Order Type", "Order Date", "Shipped Date", "Cancelled Date", "Estimated Tax Value"];

    [GeneratedRegex(@"^\d{3}-\d{7}-\d{7}$")]
    private static partial Regex OrderNumberPattern();

    public static (List<OrderRow> Rows, List<string> Warnings) Read(string path)
    {
        // Open with FileShare.ReadWrite so the import still works while the file is open in Excel.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        XLWorkbook wb;
        try { wb = new XLWorkbook(stream); }
        catch (Exception ex) { throw new ImportException($"This file could not be opened as an Excel workbook: {ex.Message}"); }

        using (wb)
        {
            var ws = wb.Worksheets.First();
            var (headerRow, cols) = FindHeader(ws)
                ?? throw new ImportException("This doesn't look like an Amazon Vine itemized report (no \"Order Number\" header found).");

            var rows = new List<OrderRow>();
            var warnings = new List<string>();
            var seen = new HashSet<(string, string)>();
            var last = ws.LastRowUsed()?.RowNumber() ?? headerRow;
            for (var r = headerRow + 1; r <= last; r++)
            {
                string Text(string h) => ws.Cell(r, cols[h]).GetFormattedString().Trim();
                var orderNumber = Text("Order Number");
                var type = Text("Order Type").ToUpperInvariant();
                // Footnote rows at the bottom of Amazon's file have text only in column A.
                if (!OrderNumberPattern().IsMatch(orderNumber) || type.Length == 0) continue;

                try
                {
                    var row = new OrderRow(
                        orderNumber,
                        Text("ASIN"),
                        Text("Product Name"),
                        type,
                        ReadDate(ws.Cell(r, cols["Order Date"])) ?? throw new FormatException("missing Order Date"),
                        ReadDate(ws.Cell(r, cols["Shipped Date"])),
                        ReadDate(ws.Cell(r, cols["Cancelled Date"])),
                        ReadMoney(ws.Cell(r, cols["Estimated Tax Value"])));
                    if (!seen.Add((row.OrderNumber, row.OrderType)))
                    {
                        warnings.Add($"Row {r}: order {orderNumber} ({type}) appears twice in the file; using the first.");
                        continue;
                    }
                    if (type is not (OrderTypes.Order or OrderTypes.Cancellation))
                        warnings.Add($"Row {r}: unknown order type \"{type}\" for {orderNumber}; it was imported but is not counted.");
                    rows.Add(row);
                }
                catch (FormatException ex)
                {
                    warnings.Add($"Row {r}: skipped order {orderNumber} ({ex.Message}).");
                }
            }
            if (rows.Count == 0) throw new ImportException("No orders were found in this file.");
            return (rows, warnings);
        }
    }

    private static (int Row, Dictionary<string, int> Cols)? FindHeader(IXLWorksheet ws)
    {
        for (var r = 1; r <= 25; r++)
        {
            var cols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var lastCol = ws.Row(r).LastCellUsed()?.Address.ColumnNumber ?? 0;
            for (var c = 1; c <= lastCol; c++)
                cols.TryAdd(ws.Cell(r, c).GetString().Trim(), c);
            if (cols.ContainsKey("Order Number"))
            {
                var missing = RequiredHeaders.Where(h => !cols.ContainsKey(h)).ToList();
                if (missing.Count > 0)
                    throw new ImportException($"The report is missing these columns: {string.Join(", ", missing)}.");
                return (r, cols);
            }
        }
        return null;
    }

    private static readonly string[] DateFormats = ["MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd"];

    private static DateOnly? ReadDate(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        if (cell.DataType == XLDataType.DateTime) return DateOnly.FromDateTime(cell.GetDateTime());
        var s = cell.GetString().Trim();
        if (s.Length == 0) return null;
        if (DateOnly.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        throw new FormatException($"unreadable date \"{s}\"");
    }

    private static decimal ReadMoney(IXLCell cell)
    {
        if (cell.IsEmpty()) return 0m;
        if (cell.DataType == XLDataType.Number) return Math.Round((decimal)cell.GetDouble(), 2);
        var s = cell.GetString().Trim().Replace("$", "").Replace(",", "");
        if (s.Length == 0) return 0m;
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
            ? v : throw new FormatException($"unreadable value \"{s}\"");
    }
}
