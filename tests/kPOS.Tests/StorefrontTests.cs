using System.Net;
using System.Net.Http.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class StorefrontTests
{
    [TestMethod]
    public void StoreMatchesCheckoutAcrossOverlappingAndExpiredOffers()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var p = data.ListProducts().First(x => x.UnitPrice > 1m);
        var day = data.CurrentBusinessDate();
        data.SaveInventoryEntry(p.Barcode, day, InventoryEntry.OpeningCount, 3);
        WebStock Stock() => data.WebAvailability().Single(x => x.Barcode == p.Barcode);
        var original = Stock().Cents;
        data.SetPromotion([p.Barcode], day.AddDays(-2), day.AddDays(-1), true, .01m);
        data.SetPromotion([p.Barcode], day.AddDays(1), day.AddDays(2), true, .01m);
        Assert.AreEqual(original, Stock().Cents);
        data.SetPromotion([p.Barcode], day, day, false, 12.75m);
        Assert.AreEqual((long)(data.CheckoutProduct(p).UnitPrice * 100), Stock().Cents);
        Assert.IsTrue(Stock().Cents < original);
        data.SetPromotion([p.Barcode], day.AddDays(-1), day, true, .25m);
        Assert.AreEqual(25L, Stock().Cents);
        Assert.AreEqual(original, Stock().RegularCents);
        data.SetPromotion([p.Barcode], day.AddDays(-1), day, true, .50m);
        Assert.IsFalse(data.TryWebHold(new(Guid.NewGuid(), [new(p.Barcode, 1, 25)])));
        Assert.IsTrue(data.TryWebHold(new(Guid.NewGuid(), [new(p.Barcode, 1, 50)])));
    }

    [TestMethod]
    public void HoldsAreAtomicAndOnlyReduceOnlineStock()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var product = data.ListProducts()[0];
        WebStock Stock() => data.WebAvailability().Single(x => x.Barcode == product.Barcode);
        Assert.AreEqual(0L, Stock().Qty);
        data.SaveInventoryEntry(product.Barcode, data.CurrentBusinessDate(), InventoryEntry.OpeningCount, 4);
        var line = new WebLine(product.Barcode, 2, Stock().Cents);
        var order = new WebOrder(Guid.NewGuid(), [line]);
        Assert.IsFalse(data.TryWebHold(order with { Lines = [line, line] }));
        Assert.IsFalse(data.TryWebHold(order with { Lines = [line, line with { Barcode = "unknown" }] }));
        Assert.IsFalse(data.TryWebHold(order with { Lines = [line with { Cents = 1 }] }));
        Assert.AreEqual(4L, Stock().Qty);
        Assert.IsTrue(data.TryWebHold(order));
        Assert.IsFalse(data.TryWebHold(order));
        Assert.IsFalse(data.TryWebHold(new(Guid.NewGuid(), [line with { Qty = 3 }])));
        Assert.AreEqual(2L, Stock().Qty);
        data.ReleaseWebHold(order.Id);
        Assert.AreEqual(4L, Stock().Qty);
    }

    [TestMethod]
    public async Task WebsiteCanHoldButCannotUseTerminalOperations()
    {
        var path = Path.Combine(Path.GetTempPath(), $"shop-{Guid.NewGuid():N}.db");
        var key = new string('a', 64);
        try
        {
            using var data = new RegisterData(path, Product.TrainingCatalog);
            var p = data.ListProducts()[0];
            data.SaveInventoryEntry(p.Barcode, data.CurrentBusinessDate(), InventoryEntry.OpeningCount, 2);
            using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            await using var host = await HomeTerminalHost.StartAsync(path, IPAddress.Loopback, port, webKey: key);
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Storefront.Port}") };
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.GetAsync("stock")).StatusCode);
            http.DefaultRequestHeaders.Authorization = new("Bearer", key);
            Assert.AreEqual(HttpStatusCode.NotFound, (await http.GetAsync("api/status")).StatusCode);
            var item = (await http.GetFromJsonAsync<WebStock[]>("stock"))!.Single(x => x.Barcode == p.Barcode);
            var order = new WebOrder(Guid.NewGuid(), [new(p.Barcode, 2, item.Cents)]);
            var results = await Task.WhenAll(http.PostAsJsonAsync("hold", order),
                http.PostAsJsonAsync("hold", order with { Id = Guid.NewGuid() }));
            Assert.AreEqual(1, results.Count(x => x.StatusCode == HttpStatusCode.NoContent));
            Assert.AreEqual(1, results.Count(x => x.StatusCode == HttpStatusCode.Conflict));
            Assert.AreEqual(0L, data.WebAvailability().Single(x => x.Barcode == p.Barcode).Qty);
        }
        finally { File.Delete(path); }
    }
}
