using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

namespace RollingVineStats.Core;

/// <summary>
/// The app's local SQLite store. Uses the classic rollback journal (not WAL) so the
/// database is always a single file, which plays nicer with sync tools like Nextcloud.
/// </summary>
public sealed class Database
{
    private const string DateFormat = "yyyy-MM-dd";
    private readonly string _connectionString;

    public Database(AppPaths paths)
    {
        Paths = paths;
        paths.EnsureCreated();
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            Pooling = false, // release the file handle when idle so backups/sync are not blocked
        }.ToString();
        Migrate();
    }

    public AppPaths Paths { get; }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        c.Execute("PRAGMA foreign_keys = ON;");
        return c;
    }

    // ---------------------------------------------------------------- schema

    private void Migrate()
    {
        using var c = Open();
        var version = c.ExecuteScalar<long>("PRAGMA user_version;");
        if (version < 1)
        {
            using var tx = c.BeginTransaction();
            c.Execute("""
                CREATE TABLE orders (
                    order_number    TEXT NOT NULL,
                    order_type      TEXT NOT NULL,
                    asin            TEXT NOT NULL,
                    product_name    TEXT NOT NULL,
                    order_date      TEXT NOT NULL,
                    shipped_date    TEXT NULL,
                    cancelled_date  TEXT NULL,
                    etv             TEXT NOT NULL,
                    first_imported  TEXT NOT NULL,
                    last_imported   TEXT NOT NULL,
                    PRIMARY KEY (order_number, order_type)
                );
                CREATE INDEX ix_orders_asin ON orders(asin);

                CREATE TABLE reviews (
                    id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    order_number  TEXT NULL,
                    asin          TEXT NOT NULL,
                    product_name  TEXT NOT NULL DEFAULT '',
                    review_date   TEXT NULL,
                    stars         INTEGER NULL,
                    title         TEXT NOT NULL DEFAULT '',
                    body          TEXT NOT NULL DEFAULT '',
                    source        TEXT NOT NULL,
                    external_id   TEXT NULL UNIQUE,
                    created_utc   TEXT NOT NULL,
                    updated_utc   TEXT NOT NULL
                );
                CREATE INDEX ix_reviews_asin ON reviews(asin);
                CREATE UNIQUE INDEX ux_reviews_order ON reviews(order_number) WHERE order_number IS NOT NULL;

                CREATE TABLE settings (
                    key   TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                PRAGMA user_version = 1;
                """, transaction: tx);
            tx.Commit();
        }
    }

    // ---------------------------------------------------------------- orders

    public ImportResult UpsertOrders(IEnumerable<OrderRow> rows, IReadOnlyList<string>? warnings = null)
    {
        int added = 0, updated = 0, unchanged = 0;
        var now = DateTime.UtcNow.ToString("O");
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var r in rows)
        {
            var p = new
            {
                n = r.OrderNumber, t = r.OrderType, a = r.Asin, pn = r.ProductName,
                od = D(r.OrderDate), sd = D(r.ShippedDate), cd = D(r.CancelledDate),
                e = r.EstimatedTaxValue.ToString(CultureInfo.InvariantCulture), now,
            };
            var existing = c.QuerySingleOrDefault<OrderDto>(
                "SELECT * FROM orders WHERE order_number=@n AND order_type=@t", p, tx);
            if (existing is null)
            {
                c.Execute("""
                    INSERT INTO orders VALUES (@n,@t,@a,@pn,@od,@sd,@cd,@e,@now,@now)
                    """, p, tx);
                added++;
            }
            else if (existing.asin != p.a || existing.product_name != p.pn || existing.order_date != p.od
                     || existing.shipped_date != p.sd || existing.cancelled_date != p.cd
                     || decimal.Parse(existing.etv, CultureInfo.InvariantCulture) != r.EstimatedTaxValue)
            {
                c.Execute("""
                    UPDATE orders SET asin=@a, product_name=@pn, order_date=@od, shipped_date=@sd,
                        cancelled_date=@cd, etv=@e, last_imported=@now
                    WHERE order_number=@n AND order_type=@t
                    """, p, tx);
                updated++;
            }
            else
            {
                c.Execute("UPDATE orders SET last_imported=@now WHERE order_number=@n AND order_type=@t", p, tx);
                unchanged++;
            }
        }
        LinkReviews(c, tx);
        tx.Commit();
        return new ImportResult(added, updated, unchanged, 0, warnings ?? []);
    }

    /// <summary>All requested items that were not cancelled, with their reviewed flag.</summary>
    public IReadOnlyList<Item> GetActiveItems()
    {
        using var c = Open();
        return c.Query<ItemDto>("""
            SELECT o.order_number, o.asin, o.product_name, o.order_date, o.shipped_date, o.etv,
                   EXISTS (SELECT 1 FROM reviews r WHERE r.order_number = o.order_number) AS reviewed
            FROM orders o
            WHERE o.order_type = 'ORDER'
              AND NOT EXISTS (SELECT 1 FROM orders x
                              WHERE x.order_number = o.order_number AND x.order_type = 'CANCELLATION')
            ORDER BY o.order_date DESC, o.order_number
            """).Select(d => new Item(
                d.order_number, d.asin, d.product_name, P(d.order_date)!.Value, P(d.shipped_date),
                decimal.Parse(d.etv, CultureInfo.InvariantCulture), d.reviewed != 0)).ToList();
    }

    public int CountOrderRows()
    {
        using var c = Open();
        return c.ExecuteScalar<int>("SELECT COUNT(*) FROM orders");
    }

    // ---------------------------------------------------------------- reviews

    /// <summary>Adds reviews from an outside source; ones already imported (same ExternalId) are skipped.</summary>
    public ImportResult ImportReviews(IEnumerable<Review> reviews, IReadOnlyList<string>? warnings = null)
    {
        int added = 0, skipped = 0;
        var now = DateTime.UtcNow.ToString("O");
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var r in reviews)
        {
            if (r.ExternalId is not null &&
                c.ExecuteScalar<int>("SELECT COUNT(*) FROM reviews WHERE external_id=@x", new { x = r.ExternalId }, tx) > 0)
            {
                skipped++;
                continue;
            }
            c.Execute("""
                INSERT INTO reviews (order_number, asin, product_name, review_date, stars, title, body,
                                     source, external_id, created_utc, updated_utc)
                VALUES (NULL, @Asin, @ProductName, @rd, @Stars, @Title, @Body, @Source, @ExternalId, @now, @now)
                """, new { r.Asin, r.ProductName, rd = D(r.ReviewDate), r.Stars, r.Title, r.Body, r.Source, r.ExternalId, now }, tx);
            added++;
        }
        LinkReviews(c, tx);
        tx.Commit();
        return new ImportResult(added, 0, 0, skipped, warnings ?? []);
    }

    public IReadOnlyList<Review> GetReviews()
    {
        using var c = Open();
        return c.Query<ReviewDto>("SELECT * FROM reviews ORDER BY review_date DESC, id DESC")
            .Select(ToReview).ToList();
    }

    /// <summary>Reviews that could not be matched to an order (e.g. the order is in a report not yet imported).</summary>
    public IReadOnlyList<Review> GetUnlinkedReviews() =>
        GetReviews().Where(r => r.OrderNumber is null).ToList();

    /// <summary>
    /// Matches reviews without an order to a non-cancelled, not-yet-reviewed order of the same ASIN.
    /// Prefers the most recent order placed on or before the review date, then the earliest order.
    /// </summary>
    private static void LinkReviews(SqliteConnection c, SqliteTransaction tx)
    {
        var unlinked = c.Query<ReviewDto>(
            "SELECT * FROM reviews WHERE order_number IS NULL ORDER BY review_date, id", transaction: tx).ToList();
        foreach (var r in unlinked)
        {
            var candidates = c.Query<(string order_number, string order_date)>("""
                SELECT o.order_number, o.order_date FROM orders o
                WHERE o.order_type='ORDER' AND o.asin=@asin
                  AND NOT EXISTS (SELECT 1 FROM orders x WHERE x.order_number=o.order_number AND x.order_type='CANCELLATION')
                  AND NOT EXISTS (SELECT 1 FROM reviews v WHERE v.order_number=o.order_number)
                ORDER BY o.order_date
                """, new { r.asin }, tx).ToList();
            if (candidates.Count == 0) continue;
            // ISO dates compare correctly as strings.
            var before = r.review_date is null
                ? []
                : candidates.Where(o => string.CompareOrdinal(o.order_date, r.review_date) <= 0).ToList();
            var pick = before.Count > 0 ? before[^1] : candidates[0];
            c.Execute("UPDATE reviews SET order_number=@n WHERE id=@id", new { n = pick.order_number, r.id }, tx);
        }
    }

    // ---------------------------------------------------------------- settings

    public AppSettings LoadSettings()
    {
        using var c = Open();
        var json = c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key='app'");
        if (json is null) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings(); }
        catch (JsonException) { return new AppSettings(); }
    }

    public void SaveSettings(AppSettings s)
    {
        using var c = Open();
        c.Execute("INSERT INTO settings(key,value) VALUES('app',@v) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
            new { v = JsonSerializer.Serialize(s) });
    }

    // ---------------------------------------------------------------- backups

    /// <summary>Copies the database into the Backups folder using SQLite's online backup, then prunes old copies.</summary>
    public string Backup(string reason, int keep)
    {
        var file = Path.Combine(Paths.BackupFolder,
            $"RollingVineStats_{DateTime.Now:yyyy-MM-dd_HHmmss}_{reason}.db");
        using (var src = Open())
        using (var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
        {
            dst.Open();
            src.BackupDatabase(dst);
        }
        foreach (var old in new DirectoryInfo(Paths.BackupFolder).GetFiles("RollingVineStats_*.db")
                     .OrderByDescending(f => f.Name).Skip(Math.Max(1, keep)))
        {
            try { old.Delete(); } catch (IOException) { /* in use by sync; try next time */ }
        }
        return file;
    }

    /// <summary>Makes one backup per day (called at start-up).</summary>
    public void BackupIfDue(int keep)
    {
        var today = $"RollingVineStats_{DateTime.Now:yyyy-MM-dd}_";
        if (!Directory.EnumerateFiles(Paths.BackupFolder, today + "*.db").Any())
            Backup("daily", keep);
    }

    // ---------------------------------------------------------------- helpers

    private static string? D(DateOnly? d) => d?.ToString(DateFormat, CultureInfo.InvariantCulture);
    private static DateOnly? P(string? s) =>
        s is null ? null : DateOnly.ParseExact(s, DateFormat, CultureInfo.InvariantCulture);

    private static Review ToReview(ReviewDto d) => new()
    {
        Id = d.id, OrderNumber = d.order_number, Asin = d.asin, ProductName = d.product_name,
        ReviewDate = P(d.review_date), Stars = d.stars, Title = d.title, Body = d.body,
        Source = d.source, ExternalId = d.external_id,
    };

#pragma warning disable IDE1006 // column-named DTOs for Dapper
    private sealed class OrderDto
    {
        public string order_number { get; set; } = "";
        public string order_type { get; set; } = "";
        public string asin { get; set; } = "";
        public string product_name { get; set; } = "";
        public string order_date { get; set; } = "";
        public string? shipped_date { get; set; }
        public string? cancelled_date { get; set; }
        public string etv { get; set; } = "0";
    }

    private sealed class ItemDto
    {
        public string order_number { get; set; } = "";
        public string asin { get; set; } = "";
        public string product_name { get; set; } = "";
        public string order_date { get; set; } = "";
        public string? shipped_date { get; set; }
        public string etv { get; set; } = "0";
        public long reviewed { get; set; }
    }

    private sealed class ReviewDto
    {
        public long id { get; set; }
        public string? order_number { get; set; }
        public string asin { get; set; } = "";
        public string product_name { get; set; } = "";
        public string? review_date { get; set; }
        public int? stars { get; set; }
        public string title { get; set; } = "";
        public string body { get; set; } = "";
        public string source { get; set; } = "";
        public string? external_id { get; set; }
    }
#pragma warning restore IDE1006
}
