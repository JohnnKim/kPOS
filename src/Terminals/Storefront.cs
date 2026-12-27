using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text;

namespace Kpos;

internal sealed record WebLine(string Barcode, int Qty, long Cents);
internal sealed record WebOrder(Guid Id, WebLine[] Lines, string? Customer = null, bool Delivery = false,
    string? Phone = null, string? Address = null, string? Notes = null, long TotalCents = 0);
internal sealed record WebStock(string Barcode, long Qty, long Cents, long RegularCents, string? SaleName = null, string? Code = null, string? Name = null, string? Size = null,
    long? OnHand = null, long Held = 0, WebListing? Listing = null, string? Brand = null, string? ProductType = null);
internal sealed record WebListing(string Sku, string Category, string Pack, string Image);
internal sealed record WebEdit(WebStock Expected, WebListing Listing, string Name, string Size, long Cents, long? Inventory,
    string? Brand = null, string? ProductType = null);
internal sealed record WebPromotionItem(string Barcode, long RegularCents);
internal sealed record WebPromotion(string Name, DateOnly Start, DateOnly End, bool FixedPrice, int Value, WebPromotionItem[] Items);
internal sealed class Storefront
{
    internal const int Port = 48171;
    private readonly string database;
    private readonly byte[] authorization;
    internal bool Enabled => authorization.Length != 0;

    internal Storefront(string path, string? key, int hostPort)
    {
        database = path;
        if (!string.IsNullOrEmpty(key) && (key.Length != 64 || !key.All(Uri.IsHexDigit) || hostPort == Port))
            throw new ArgumentException("Use 64 hex digits for KPOS_WEB_KEY and leave port 48171 free.");
        authorization = string.IsNullOrEmpty(key) ? [] : Encoding.ASCII.GetBytes("Bearer " + key);
    }

    internal async Task HandleAsync(HttpContext context, byte[] supplied)
    {
        var response = context.Response;
        if (!Enabled || !CryptographicOperations.FixedTimeEquals(authorization, supplied))
        {
            response.StatusCode = 401;
            return;
        }
        var request = context.Request;
        switch (request.Method, request.Path.Value)
        {
            case ("GET", "/revision"):
                using (var data = RegisterData.OpenHomeConnection(database))
                    await response.WriteAsJsonAsync(data.WebRevision());
                break;
            case ("POST", "/product"):
                try
                {
                    var edit = await request.ReadFromJsonAsync<WebEdit>();
                    using var data = RegisterData.OpenHomeConnection(database, false);
                    response.StatusCode = edit != null && data.TryWebEdit(edit) ? 204 : 409;
                }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
                {
                    response.StatusCode = 400;
                }
                break;
            case ("GET", "/stock"):
                using (var data = RegisterData.OpenHomeConnection(database))
                    await response.WriteAsJsonAsync(data.WebAvailability());
                break;
            case ("GET", "/promotions"):
                using (var data = RegisterData.OpenHomeConnection(database))
                    await response.WriteAsJsonAsync(data.CurrentPromotions());
                break;
            case ("DELETE", "/promotions"):
                try
                {
                    var offer = await request.ReadFromJsonAsync<RegisterData.Promotion>();
                    using var data = RegisterData.OpenHomeConnection(database, false);
                    response.StatusCode = offer?.Barcode != null && offer.SaleName != null &&
                        offer.From != null && offer.Through != null && data.CancelPromotion(offer) ? 204 : 409;
                }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
                {
                    response.StatusCode = 400;
                }
                break;
            case ("POST", "/promotions"):
                try
                {
                    var promotion = await request.ReadFromJsonAsync<WebPromotion>();
                    using var data = RegisterData.OpenHomeConnection(database, false);
                    response.StatusCode = promotion != null && data.TryWebPromotion(promotion) ? 204 : 409;
                }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
                {
                    response.StatusCode = 400;
                }
                break;
            case ("POST", "/hold"):
                WebOrder? order;
                try { order = await request.ReadFromJsonAsync<WebOrder>(); }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
                {
                    response.StatusCode = 400;
                    return;
                }
                using (var data = RegisterData.OpenHomeConnection(database, false))
                    response.StatusCode = order != null && data.TryWebHold(order) ? 204 : 409;
                break;
            case ("DELETE", "/hold") when Guid.TryParse(request.Query["id"], out var id):
                using (var data = RegisterData.OpenHomeConnection(database, false))
                    data.ReleaseWebHold(id);
                response.StatusCode = 204;
                break;
            default:
                response.StatusCode = 404;
                break;
        }
    }
}

internal sealed partial class RegisterData
{
    internal string WebRevision()
    {
        using var exists = Command("SELECT 1 FROM sqlite_master WHERE name='web_holds'");
        using var holds = Command("SELECT count(*) FROM web_holds WHERE expires > unixepoch()");
        return $"{Revision()}-{CurrentBusinessDate():yyyyMMdd}-{(exists.ExecuteScalar() == null ? 0 : holds.ExecuteScalar())}";
    }

    internal bool TryWebEdit(WebEdit edit)
    {
        var listing = edit.Listing;
        if (edit.Expected == null || listing == null || string.IsNullOrWhiteSpace(listing.Sku) ||
            string.IsNullOrWhiteSpace(edit.Name) || edit.Name.Length > 200 || edit.Size is null or {Length: > 80} ||
            edit.Cents is < 1 or > 99999999 || listing.Category == null || listing.Pack == null || listing.Image == null)
            return false;
        using var tx = connection.BeginTransaction(deferred: false);
        var expected = edit.Expected;
        var original = FindProduct(expected.Barcode, tx);
        if (original == null || WebAvailability(tx).SingleOrDefault(x => x.Barcode == expected.Barcode) != expected ||
            expected.Listing != null && expected.Listing.Sku != listing.Sku) return false;

        using var setup = Command("""
            CREATE TABLE IF NOT EXISTS web_listing (
                barcode TEXT PRIMARY KEY COLLATE ITEM_CODE, sku TEXT UNIQUE NOT NULL,
                category TEXT NOT NULL, pack TEXT NOT NULL, image TEXT NOT NULL
            )
            """, tx);
        setup.ExecuteNonQuery();
        using var bind = Command("""
            INSERT INTO web_listing VALUES ($barcode,$sku,$category,$pack,$image)
            ON CONFLICT(barcode) DO UPDATE SET category=$category,pack=$pack,image=$image WHERE sku=$sku
            ON CONFLICT(sku) DO NOTHING
            """, tx);
        bind.Parameters.AddWithValue("$barcode", expected.Barcode);
        bind.Parameters.AddWithValue("$sku", listing.Sku);
        bind.Parameters.AddWithValue("$category", listing.Category);
        bind.Parameters.AddWithValue("$pack", listing.Pack);
        bind.Parameters.AddWithValue("$image", listing.Image);
        if (bind.ExecuteNonQuery() != 1) return false;

        var updated = original with { Description = edit.Name.Trim(), Size = edit.Size.Trim(), UnitPrice = edit.Cents / 100m };
        if (updated != original && SaveProductInTransaction(updated, original, tx) != null) return false;
        if (edit.Brand is {Length: > 100} || edit.ProductType is {Length: > 100}) return false;
        if (edit.Brand != null || edit.ProductType != null)
        {
            using var details = Command("""
                INSERT INTO product_details(barcode,brand,product_type) VALUES($barcode,$brand,$type)
                ON CONFLICT(barcode) DO UPDATE SET brand=excluded.brand, product_type=excluded.product_type
                """, tx);
            details.Parameters.AddWithValue("$barcode", expected.Barcode);
            details.Parameters.AddWithValue("$brand", (edit.Brand ?? expected.Brand ?? "").Trim());
            details.Parameters.AddWithValue("$type", (edit.ProductType ?? expected.ProductType ?? "").Trim());
            details.ExecuteNonQuery();
        }
        if (edit.Inventory != expected.OnHand)
        {
            if (edit.Inventory is not long target || target < expected.Held || target > 99999999) return false;
            // Inventory counts are opening balances. Preserve the day's receipts and sales.
            using var count = Command("""
                INSERT INTO inventory_counts(barcode,business_date,units)
                VALUES ($barcode,$day,$target +
                    coalesce((SELECT sum(l.quantity*l.units_per_pack) FROM sale_lines l JOIN sales s ON s.id=l.sale_id
                        WHERE l.barcode=$barcode AND s.business_date=$day AND l.kind='Product'),0)
                    - coalesce((SELECT units FROM inventory_receipts WHERE barcode=$barcode AND business_date=$day),0))
                ON CONFLICT(barcode,business_date) DO UPDATE SET units=excluded.units
                """, tx);
            count.Parameters.AddWithValue("$barcode", expected.Barcode);
            count.Parameters.AddWithValue("$day", Day(OpenBusinessDate(DateOnly.FromDateTime(DateTime.Today), tx)));
            count.Parameters.AddWithValue("$target", target);
            try { count.ExecuteNonQuery(); }
            catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { return false; }
        }
        using var bump = Command("UPDATE data_revision SET revision=revision+1 WHERE id=1", tx);
        bump.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    internal bool TryWebPromotion(WebPromotion offer)
    {
        if (string.IsNullOrWhiteSpace(offer.Name) || offer.Start == default || offer.End < CurrentBusinessDate() ||
            offer.Items is not { Length: > 0 and <= 100 } ||
            offer.Items.Any(i => i == null || string.IsNullOrWhiteSpace(i.Barcode) || i.RegularCents <= 0)) return false;
        try
        {
            var prices = offer.Items.ToDictionary(i => i.Barcode, i => i.RegularCents, StringComparer.OrdinalIgnoreCase);
            SetPromotion(prices.Keys, offer.Start, offer.End, offer.FixedPrice, offer.Value / 100m, offer.Name, prices);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    // Holds only reduce online availability. The register owns all physical movements.
    internal WebStock[] WebAvailability(Microsoft.Data.Sqlite.SqliteTransaction? transaction = null)
    {
        // The separate website worker can overlap a sale, receipt or price change.
        // Read the business day, holds, counts and offers from one SQLite snapshot.
        if (transaction is null)
        {
            using var snapshot = connection.BeginTransaction(deferred: true);
            var stock = WebAvailability(snapshot);
            snapshot.Commit();
            return stock;
        }
        var day = OpenBusinessDate(DateOnly.FromDateTime(DateTime.Today), transaction);
        var held = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var exists = Command("SELECT 1 FROM sqlite_master WHERE type='table' AND name='web_holds'", transaction);
        if (exists.ExecuteScalar() != null)
        {
            using var query = Command("SELECT barcode, sum(qty) FROM web_holds WHERE expires > unixepoch() GROUP BY barcode", transaction);
            using var rows = query.ExecuteReader();
            while (rows.Read()) held[rows.GetString(0)] = rows.GetInt64(1);
        }
        var details = new Dictionary<string, (string Brand, string Type)>(StringComparer.OrdinalIgnoreCase);
        using (var query = Command("SELECT barcode,brand,product_type FROM product_details", transaction))
        using (var rows = query.ExecuteReader())
            while (rows.Read()) details[rows.GetString(0)] = (rows.GetString(1), rows.GetString(2));
        var listings = new Dictionary<string, WebListing>(StringComparer.OrdinalIgnoreCase);
        using var linked = Command("SELECT 1 FROM sqlite_master WHERE name='web_listing'", transaction);
        if (linked.ExecuteScalar() != null)
        {
            using var query = Command("SELECT barcode,sku,category,pack,image FROM web_listing", transaction);
            using var rows = query.ExecuteReader();
            while (rows.Read()) listings[rows.GetString(0)] = new(rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4));
        }
        // Read active offers once per stock snapshot, including overlaps.
        var items = ReadOrderItems(day, day, day, transaction);
        var products = items.ToDictionary(x => x.Product.Barcode, x => x.Product, StringComparer.OrdinalIgnoreCase);
        var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var offers = Command("""
            SELECT p.barcode, p.fixed_price, p.value, p.sale_name FROM promotions p
            LEFT JOIN product_details d ON d.barcode=p.barcode
            WHERE $day BETWEEN p.starts AND p.ends
              AND coalesce(json_extract(d.settings_json, '$.DiscountAllowed'), 1) != 0
            ORDER BY p.starts DESC, p.ends ASC
            """, transaction);
        offers.Parameters.AddWithValue("$day", Day(day));
        using var active = offers.ExecuteReader();
        while (active.Read())
        {
            if (!products.TryGetValue(active.GetString(0), out var product)) continue;
            decimal price = PromotionPrice(product, active.GetBoolean(1), active.GetInt64(2));
            if (price >= prices.GetValueOrDefault(product.Barcode, product.UnitPrice)) continue;
            prices[product.Barcode] = price;
            names[product.Barcode] = active.GetString(3);
        }
        return items.Select(x => new WebStock(x.Product.Barcode,
            Math.Max(0, (x.OnHand ?? 0) - held.GetValueOrDefault(x.Product.Barcode)),
            (long)(prices.GetValueOrDefault(x.Product.Barcode, x.Product.UnitPrice) * 100),
            (long)(x.Product.UnitPrice * 100), names.GetValueOrDefault(x.Product.Barcode), x.Product.Code, x.Product.Description, x.Product.Size,
            x.OnHand, held.GetValueOrDefault(x.Product.Barcode), listings.GetValueOrDefault(x.Product.Barcode),
            details.GetValueOrDefault(x.Product.Barcode).Brand, details.GetValueOrDefault(x.Product.Barcode).Type)).ToArray();
    }

    internal bool TryWebHold(WebOrder order)
    {
        if (order.Id == Guid.Empty || order.Lines is not { Length: > 0 and <= 100 } ||
            order.Lines.Any(x => x == null || string.IsNullOrWhiteSpace(x.Barcode) || x.Qty is < 1 or > 100 || x.Cents <= 0) ||
            order.Lines.DistinctBy(x => x.Barcode, StringComparer.OrdinalIgnoreCase).Count() != order.Lines.Length)
            return false;

        using var tx = connection.BeginTransaction(deferred: false);
        using var setup = Command("""
            CREATE TABLE IF NOT EXISTS web_holds (
                id TEXT NOT NULL, barcode TEXT NOT NULL COLLATE ITEM_CODE, qty INTEGER NOT NULL,
                expires INTEGER NOT NULL, PRIMARY KEY(id, barcode)
            );
            DELETE FROM web_holds WHERE expires <= unixepoch();
            """, tx);
        setup.ExecuteNonQuery();
        EnsureOnlineOrders(tx);
        using var duplicate = Command("SELECT 1 FROM web_holds WHERE id=$id UNION ALL SELECT 1 FROM online_orders WHERE id=$id", tx);
        duplicate.Parameters.AddWithValue("$id", order.Id.ToString());
        if (duplicate.ExecuteScalar() != null) return false;
        var stock = WebAvailability(tx).ToDictionary(x => x.Barcode, StringComparer.OrdinalIgnoreCase);
        var details = new List<string>();
        long expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (order.Delivery ? 86400 : 3600);
        foreach (var line in order.Lines)
        {
            if (!stock.TryGetValue(line.Barcode, out var item) || item.Qty < line.Qty || item.Cents != line.Cents)
                return false;
            details.Add($"{line.Qty} x {item.Name} {item.Size}  [{item.Barcode}]  {line.Cents * line.Qty / 100m:C2}");
            using var insert = Command("INSERT INTO web_holds VALUES ($id,$barcode,$qty,$expires)", tx);
            insert.Parameters.AddWithValue("$expires", expires);
            insert.Parameters.AddWithValue("$id", order.Id.ToString());
            insert.Parameters.AddWithValue("$barcode", item.Barcode);
            insert.Parameters.AddWithValue("$qty", line.Qty);
            insert.ExecuteNonQuery();
        }
        using var add = Command("""
            INSERT INTO online_orders(id,created,expires,kind,customer,details,total,state)
            VALUES($id,unixepoch(),$expires,$kind,$customer,$details,$total,'Open')
            """,tx);
        add.Parameters.AddWithValue("$id",order.Id.ToString());
        add.Parameters.AddWithValue("$expires",expires);
        add.Parameters.AddWithValue("$kind",order.Delivery ? "Delivery" : "Pickup");
        add.Parameters.AddWithValue("$customer",order.Customer ?? "");
        add.Parameters.AddWithValue("$details",string.Join(Environment.NewLine,
            new[]{order.Phone,order.Address,order.Notes}.Where(x=>!string.IsNullOrWhiteSpace(x)).Concat(details)));
        add.Parameters.AddWithValue("$total",order.TotalCents);
        add.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    private void EnsureOnlineOrders(Microsoft.Data.Sqlite.SqliteTransaction tx)
    {
        using var setup = Command("""
            CREATE TABLE IF NOT EXISTS online_orders (
                id TEXT PRIMARY KEY, created INTEGER, expires INTEGER, kind TEXT,
                customer TEXT, details TEXT, total INTEGER, state TEXT);
            CREATE INDEX IF NOT EXISTS online_created ON online_orders(created DESC);
            UPDATE online_orders SET state='Expired' WHERE state='Open' AND expires<=unixepoch();
            """,tx);
        setup.ExecuteNonQuery();
    }

    internal List<OnlineRow> OnlineOrders(bool history,int offset=0)
    {
        using var tx = connection.BeginTransaction(deferred:false);
        EnsureOnlineOrders(tx);
        using var query = Command("""
            SELECT id,created,expires,kind,customer,details,total,state FROM online_orders
            WHERE (state='Open')=$current ORDER BY created DESC,rowid DESC LIMIT 100 OFFSET $offset
            """,tx);
        query.Parameters.AddWithValue("$current",!history);
        query.Parameters.AddWithValue("$offset",offset);
        var list = new List<OnlineRow>();
        using (var rows = query.ExecuteReader())
            while(rows.Read()) list.Add(new(Guid.Parse(rows.GetString(0)),
                DateTimeOffset.FromUnixTimeSeconds(rows.GetInt64(1)).LocalDateTime,
                DateTimeOffset.FromUnixTimeSeconds(rows.GetInt64(2)).LocalDateTime,
                rows.GetString(3),rows.GetString(4),rows.GetString(5),rows.GetInt64(6)/100m,rows.GetString(7)));
        tx.Commit();
        return list;
    }

    internal void ReleaseWebHold(Guid id) => CloseOnlineOrder(id,null);

    internal bool CloseOnlineOrder(Guid id,bool? fulfilled)
    {
        using var tx = connection.BeginTransaction(deferred:false);
        EnsureOnlineOrders(tx);
        // Failed email releases the request ID for a retry. Staff actions retain history.
        using var update = Command(fulfilled is null
            ? "DELETE FROM online_orders WHERE id=$id AND state='Open'"
            : "UPDATE online_orders SET state=$state WHERE id=$id AND state='Open'",tx);
        update.Parameters.AddWithValue("$id",id.ToString());
        if (fulfilled.HasValue) update.Parameters.AddWithValue("$state",fulfilled.Value?"Completed":"Cancelled");
        if (update.ExecuteNonQuery()==0 && fulfilled.HasValue) return false;
        using var release = Command("DELETE FROM web_holds WHERE id=$id",tx);
        release.Parameters.AddWithValue("$id",id.ToString());
        release.ExecuteNonQuery();
        tx.Commit();
        return true;
    }
}

internal sealed record OnlineRow(Guid Id,DateTime Received,DateTime HoldUntil,string Type,string Customer,string Details,decimal Total,string Status)
{
    public string Reference => Id.ToString()[..8].ToUpperInvariant();
}
