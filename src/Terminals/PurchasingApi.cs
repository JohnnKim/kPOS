using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Kpos;

internal sealed record DraftChange(OrderQuantity[] Lines);
internal sealed record RemoteStockChange(string Barcode, long Units, long? Expected, InventoryEntry Kind, DateOnly? ExpectedDay = null);
internal sealed record VendorChange(long? Id, OrderContact Details);
internal sealed record AssignVendor(string Barcode,long? VendorId);
internal sealed record StockSnapshot(string Barcode,DateOnly Day,long? Opening,long? Received);
internal sealed record PurchaseVisibility(Guid Id, bool Hidden);
internal sealed record OrderReset(long? DistributorId);
internal sealed record OrderSalesPoint(DateOnly Date, long Units);
internal sealed partial class HomeTerminalClient
{
    internal Task<PurchasingSnapshot> PurchasingAsync(CancellationToken token = default) => ReadAsync<PurchasingSnapshot>("api/v1/purchasing", token);
    internal Task<PurchasingSnapshot> DraftAsync(OrderQuantity[] lines, CancellationToken token = default) => PostAsync<PurchasingSnapshot>("api/v1/purchasing/draft", new DraftChange(lines), token);
    internal Task<SavedPurchaseOrder> PlaceAsync(PlacePurchaseRequest request, CancellationToken token = default) => PostAsync<SavedPurchaseOrder>("api/v1/purchasing/place", request, token);
    internal Task<SavedPurchaseOrder> ReceiveAsync(ReceivePurchaseRequest request, CancellationToken token = default) => PostAsync<SavedPurchaseOrder>("api/v1/purchasing/receive", request, token);
    internal Task<PurchasingSnapshot> CancelPurchaseAsync(Guid id, CancellationToken token = default) => PostAsync<PurchasingSnapshot>("api/v1/purchasing/cancel", id, token);
    internal Task<PurchaseVisibility> HidePurchaseAsync(PurchaseVisibility change, CancellationToken token) =>
        PostAsync<PurchaseVisibility>("api/v1/purchasing/hide", change, token);
    internal Task<OrderWorksheet> OrderWorksheetAsync(DateOnly start, DateOnly end, CancellationToken token) =>
        ReadAsync<OrderWorksheet>($"api/v1/purchasing/worksheet?start={start:yyyy-MM-dd}&end={end:yyyy-MM-dd}", token);
    internal Task<long> SaveOrderUnitsAsync(OrderQuantity[] lines, CancellationToken token) =>
        PostAsync<long>("api/v1/purchasing/worksheet/quantities", new DraftChange(lines), token);
    internal Task<OrderSalesPoint[]> OrderSalesAsync(string barcode, DateOnly start, DateOnly end, CancellationToken token) =>
        ReadAsync<OrderSalesPoint[]>($"api/v1/purchasing/item-sales?barcode={Uri.EscapeDataString(barcode)}&start={start:yyyy-MM-dd}&end={end:yyyy-MM-dd}", token);
    internal Task<OrderReset> ResetOrderAsync(long? distributorId, CancellationToken token) =>
        PostAsync<OrderReset>("api/v1/purchasing/reset", new OrderReset(distributorId), token);
    internal Task<OrderContact> SaveOrderBusinessAsync(OrderContact contact, CancellationToken token) =>
        PostAsync<OrderContact>("api/v1/purchasing/business", contact, token);
    internal Task<Distributor> SaveOrderDistributorAsync(VendorChange change, CancellationToken token) =>
        PostAsync<Distributor>("api/v1/purchasing/distributor", change, token);
    internal Task<PurchasingSnapshot> StockBatchAsync(RemoteStockChange[] changes, CancellationToken token = default) =>
        changes.Length == 1 ? StockAsync(changes[0], token) : PostAsync<PurchasingSnapshot>("api/v1/purchasing/stock/batch", changes, token);
    internal Task<PurchasingSnapshot> StockAsync(RemoteStockChange request, CancellationToken token = default) => PostAsync<PurchasingSnapshot>("api/v1/purchasing/stock", request, token);
    internal Task<PurchasingSnapshot> VendorAsync(VendorChange request, CancellationToken token = default) => PostAsync<PurchasingSnapshot>("api/v1/purchasing/vendor", request, token);
    internal Task<PurchasingSnapshot> AssignVendorAsync(AssignVendor request,CancellationToken token=default)=>PostAsync<PurchasingSnapshot>("api/v1/purchasing/assign",request,token);
    internal Task<StockSnapshot> StockEntryAsync(string barcode,CancellationToken token=default)=>ReadAsync<StockSnapshot>("api/v1/purchasing/stock?barcode="+Uri.EscapeDataString(barcode),token);
    internal async Task DownloadBackupAsync(string destination, CancellationToken token = default)
    {
        using var response = await http.GetAsync("api/v1/backup", HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await SaveDownloadedBackupAsync(response.Content, destination, token).ConfigureAwait(false);
    }

    internal static async Task SaveDownloadedBackupAsync(HttpContent content, string destination, CancellationToken token)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using(var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await content.CopyToAsync(file, token).ConfigureAwait(false);
            using (var zip = ZipFile.OpenRead(temporary))
            {
                var databases = zip.Entries.Where(e => e.FullName == "Database/register.db").ToArray();
                var manifests = zip.Entries.Where(e => e.FullName == "manifest.json").ToArray();
                if (databases.Length != 1 || databases[0].Length == 0 || manifests.Length != 1)
                    throw new InvalidDataException("The downloaded backup is missing a unique database or manifest.");
                using var manifest = manifests[0].Open();
                using var json = await JsonDocument.ParseAsync(manifest, cancellationToken: token).ConfigureAwait(false);
                if (json.RootElement.ValueKind != JsonValueKind.Object ||
                    !json.RootElement.TryGetProperty("sha256", out var checksum) || checksum.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("The backup has no database checksum.");
                using var database = databases[0].Open();
                byte[] hash = await SHA256.HashDataAsync(database, token).ConfigureAwait(false);
                if (!string.Equals(Convert.ToHexString(hash), checksum.GetString(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The backup database failed verification. Download it again.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
        }
        finally { File.Delete(temporary); }
    }
}

internal static class PurchasingApi
{
    internal static void Map(WebApplication app, string database)
    {
        app.MapGet("/api/v1/purchasing", () => { using var data = RegisterData.OpenHomeConnection(database); return data.ReadPurchasing(); });
        app.MapPost("/api/v1/purchasing/draft", (DraftChange change, HttpContext context) => Write(context, data =>
        { RegisterData.ValidateQuantities(change.Lines, true); foreach(var line in change.Lines) if(data.FindProduct(line.Barcode) is null) throw new ArgumentException("Item no longer available."); data.SaveDraftChecked(change.Lines); return data.ReadPurchasing(); }));
        app.MapGet("/api/v1/purchasing/stock",(string barcode)=>{using var data=RegisterData.OpenHomeConnection(database);return data.FindProduct(barcode) is null?Results.NotFound():Results.Ok(data.StockSnapshot(barcode));});
        app.MapPost("/api/v1/purchasing/assign", (AssignVendor request, HttpContext context) => Write(context, data =>
        { if (data.FindProduct(request.Barcode) is null || (request.VendorId is long id && !data.ReadDistributors().Any(vendor => vendor.Id == id))) throw new ArgumentException("Choose an item and existing distributor."); data.AssignDistributor(request.Barcode, request.VendorId); return data.ReadPurchasing(); }));
        app.MapPost("/api/v1/purchasing/place", (PlacePurchaseRequest request, HttpContext context) => Write(context, data => data.PlacePurchase(request)));
        app.MapPost("/api/v1/purchasing/receive", (ReceivePurchaseRequest request, HttpContext context) => Write(context, data => data.ReceivePurchase(request)));
        app.MapPost("/api/v1/purchasing/cancel", (Guid id, HttpContext context) => Write(context, data => { data.CancelPurchase(id); return data.ReadPurchasing(); }));
        app.MapGet("/api/v1/purchasing/worksheet", (DateOnly start, DateOnly end, HttpContext context) =>
        {
            if (context.Items["TerminalRole"] as string != "Remote Connection") return Results.StatusCode(403);
            using var data = RegisterData.OpenHomeConnection(database);
            try { return Results.Ok(data.ReadOrderWorksheet(start, end)); }
            catch (ArgumentException error) { return Results.BadRequest(error.Message); }
        });
        app.MapGet("/api/v1/purchasing/item-sales", (string barcode, DateOnly start, DateOnly end, HttpContext context) =>
        {
            if (context.Items["TerminalRole"] as string != "Remote Connection") return Results.StatusCode(403);
            if (barcode.Length is < 1 or > 100 || start > end || end.DayNumber - start.DayNumber > 30) return Results.BadRequest();
            using var data = RegisterData.OpenHomeConnection(database);
            return Results.Ok(data.DailyItemSales(barcode, start, end).Select(row => new OrderSalesPoint(row.Key, row.Value)).ToArray());
        });
        app.MapPost("/api/v1/purchasing/worksheet/quantities", (DraftChange change, HttpContext context) =>
            Write(context, data => data.SaveDraftChecked(change.Lines)));
        app.MapPost("/api/v1/purchasing/hide", (PurchaseVisibility change, HttpContext context) => Write(context, data =>
        { data.HidePurchase(change.Id, change.Hidden); return change; }));
        app.MapPost("/api/v1/purchasing/reset", (OrderReset reset, HttpContext context) => Write(context, data =>
        { data.ResetOrderQuantities(reset.DistributorId); return reset; }));
        app.MapPost("/api/v1/purchasing/business", (OrderContact contact, HttpContext context) => Write(context, data =>
        { ValidateContact(contact); data.SaveOrderBusiness(contact); return contact; }));
        app.MapPost("/api/v1/purchasing/distributor", (VendorChange change, HttpContext context) => Write(context, data =>
        { ValidateContact(change.Details); return new Distributor(data.SaveDistributor(change.Id, change.Details), change.Details); }));
        app.MapPost("/api/v1/purchasing/vendor", (VendorChange request, HttpContext context) => Write(context, data =>
        { ValidateContact(request.Details); data.SaveDistributor(request.Id, request.Details); return data.ReadPurchasing(); }));
        app.MapPost("/api/v1/purchasing/stock", (RemoteStockChange request, HttpContext context) => Write(context, data =>
        {
            data.SetStockChecked(request); return data.ReadPurchasing();
        }));
        app.MapPost("/api/v1/purchasing/stock/batch", (RemoteStockChange[] changes, HttpContext context) => Write(context, data =>
        {
            data.SetStockBatchChecked(changes);
            return data.ReadPurchasing();
        }));
        app.MapGet("/api/v1/backup", async (HttpContext context) =>
        {
            if(context.Items["TerminalRole"] as string != "Remote Connection") { context.Response.StatusCode = 403; return; }
            string path = Path.Combine(Path.GetTempPath(), "kpos-remote-backup-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await Task.Run(() => RegisterData.ExportBackup(database, path), context.RequestAborted);
                context.Response.ContentType = "application/zip"; context.Response.Headers.ContentDisposition = "attachment; filename=kPOS-backup.zip";
                await context.Response.SendFileAsync(path, context.RequestAborted);
            }
            finally { File.Delete(path); }
        });
        IResult Write<T>(HttpContext context, Func<RegisterData,T> action)
        {
            if(context.Items["TerminalRole"] as string != "Remote Connection") return Results.StatusCode(403);
            try { using var data = RegisterData.OpenHomeConnection(database, false); return Results.Ok(action(data)); }
            catch(ArgumentException error) { return Results.BadRequest(error.Message); }
            catch(InvalidOperationException error) { return Results.Conflict(error.Message); }
            catch(Microsoft.Data.Sqlite.SqliteException error) when(error.SqliteErrorCode == 19) { return Results.Conflict("The order number or vendor already exists. Check the latest records."); }
        }
    }

    private static void ValidateContact(OrderContact? contact)
    {
        if (contact is null || string.IsNullOrWhiteSpace(contact.Name) || contact.Name.Length > 120 || contact.Address is null || contact.Address.Length > 500 ||
            new[] { contact.Contact, contact.Phone, contact.Email, contact.Account }.Any(field => field is null || field.Length > 120))
            throw new ArgumentException("Enter a name and check the contact field lengths.");
    }
}

internal sealed partial class RegisterData
{
    internal StockSnapshot StockSnapshot(string barcode)
    {
        string canonical = FindProduct(barcode)?.Barcode ?? throw new ArgumentException("Item not found.");
        DateOnly day = CurrentBusinessDate();
        return new(canonical, day, ReadInventoryEntry(canonical, day, InventoryEntry.OpeningCount),
            ReadInventoryEntry(canonical, day, InventoryEntry.Received));
    }
    internal void SetStockChecked(RemoteStockChange request) => SetStockBatchChecked([request]);

    internal void SetStockBatchChecked(RemoteStockChange[] changes)
    {
        if (changes is not { Length: 1 or 2 } ||
            changes.Any(x => x is null || !Enum.IsDefined(x.Kind) || x.Units is < 0 or > 999999999 ||
                string.IsNullOrWhiteSpace(x.Barcode) || x.Barcode != changes[0].Barcode) ||
            (changes.Length == 2 && changes[0].Kind == changes[1].Kind))
            throw new ArgumentException("Check the item and stock quantity.");

        using var transaction = connection.BeginTransaction(deferred: false);
        string barcode = FindProduct(changes[0].Barcode, transaction)?.Barcode ?? throw new ArgumentException("Item not found.");
        DateOnly day = OpenBusinessDate(DateOnly.FromDateTime(DateTime.Today), transaction);
        foreach (var change in changes)
            SaveStockEntry(change, barcode, day, transaction);
        transaction.Commit();
    }

    private void SaveStockEntry(RemoteStockChange request, string barcode, DateOnly day, Microsoft.Data.Sqlite.SqliteTransaction transaction)
    {
        if(request.ExpectedDay is DateOnly expectedDay && expectedDay != day)throw new InvalidOperationException("The business day changed. Reopen the stock entry before saving.");
        string table = InventoryTable(request.Kind);
        using var query = Command($"SELECT units FROM {table} WHERE barcode=$barcode AND business_date=$day", transaction);
        query.Parameters.AddWithValue("$barcode", barcode); query.Parameters.AddWithValue("$day", Day(day));
        long? current = query.ExecuteScalar() as long?;
        if(current != request.Expected) throw new InvalidOperationException("Stock changed at the store. Review the latest count before saving.");
        using var save = Command($"INSERT INTO {table}(barcode,business_date,units) VALUES($barcode,$day,$units) ON CONFLICT(barcode,business_date) DO UPDATE SET units=excluded.units", transaction);
        save.Parameters.AddWithValue("$barcode", barcode); save.Parameters.AddWithValue("$day", Day(day)); save.Parameters.AddWithValue("$units", request.Units);
        save.ExecuteNonQuery();
    }
}
