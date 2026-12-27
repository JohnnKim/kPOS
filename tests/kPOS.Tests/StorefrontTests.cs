using System.Net;
using System.Net.Http.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class StorefrontTests
{
    [TestMethod]
    public void EditRespectsReservationsAndRejectsStalePriceOrCount()
    {
        using var db=new RegisterData(":memory:",Product.TrainingCatalog);
        var p=db.FindProduct("101")!;
        db.SaveInventoryEntry(p.Barcode,db.CurrentBusinessDate(),InventoryEntry.OpeningCount,4);
        WebStock Stock()=>db.WebAvailability().Single(x=>x.Barcode==p.Barcode);
        var edit=new WebEdit(Stock(),new("A","Beer","6",""),"Updated",p.Size,1250,8);
        var revision=db.WebRevision();
        Assert.IsTrue(db.TryWebHold(new WebOrder(Guid.NewGuid(),[new(p.Barcode,2,1199)])));
        Assert.AreNotEqual(revision,db.WebRevision());
        Assert.IsFalse(db.TryWebEdit(edit));
        Assert.IsFalse(db.TryWebEdit(edit with {Expected=Stock(), Inventory=1}));
        Assert.AreEqual(p,db.FindProduct(p.Barcode));
        Assert.IsTrue(db.TryWebEdit(edit with {Expected=Stock()}));
        Assert.AreEqual(6L,Stock().Qty);
        Assert.AreEqual(1250L,Stock().RegularCents);
        Assert.AreEqual("A",Stock().Listing!.Sku);
    }

    [TestMethod]
    public void MissedPickupExpiresWithoutCreatingPhysicalStock()
    {
        var root=Directory.CreateTempSubdirectory("kpos-expiry-");
        try
        {
            var file=Path.Combine(root.FullName,"pickup.db");
            using var db=new RegisterData(file,Product.TrainingCatalog);
            var p=db.FindProduct("101")!;
            db.SaveInventoryEntry(p.Barcode,db.CurrentBusinessDate(),InventoryEntry.OpeningCount,4);
            var order=new WebOrder(Guid.NewGuid(),[new(p.Barcode,2,1199)],"Pickup");
            Assert.IsTrue(db.TryWebHold(order));
            Assert.AreEqual(2L,db.WebAvailability().Single(x=>x.Barcode==p.Barcode).Qty);
            using(var sql=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+file+";Pooling=False"))
            {
                sql.Open();
                sql.CreateCollation("ITEM_CODE",StringComparer.OrdinalIgnoreCase.Compare);
                using var age=sql.CreateCommand();
                age.CommandText="UPDATE online_orders SET expires=unixepoch()-1;UPDATE web_holds SET expires=unixepoch()-1;";
                age.ExecuteNonQuery();
            }
            Assert.AreEqual(4L,db.WebAvailability().Single(x=>x.Barcode==p.Barcode).Qty);
            Assert.AreEqual(0,db.OnlineOrders(false).Count);
            Assert.AreEqual("Expired",db.OnlineOrders(true).Single().Status);
            Assert.IsFalse(db.CloseOnlineOrder(order.Id,true));
            Assert.AreEqual(4L,db.WebAvailability().Single(x=>x.Barcode==p.Barcode).Qty);
        }
        finally {root.Delete(true);}
    }

    [TestMethod]
    public void OnlinePickupAndDeliveryReleaseOnlyTheirOwnHolds()
    {
        using var db=new RegisterData(":memory:",Product.TrainingCatalog);
        var p=db.FindProduct("101")!;
        db.SaveInventoryEntry(p.Barcode,db.CurrentBusinessDate(),InventoryEntry.OpeningCount,4);
        var pickup=new WebOrder(Guid.NewGuid(),[new(p.Barcode,1,1199)],"John");
        var delivery=pickup with {Id=Guid.NewGuid(),Delivery=true};
        Assert.IsTrue(db.TryWebHold(pickup));
        Assert.IsTrue(db.TryWebHold(delivery));
        var row=db.OnlineOrders(false).Single(x=>x.Id==pickup.Id);
        Assert.AreEqual(60d,(row.HoldUntil-row.Received).TotalMinutes,0.1);
        Assert.IsTrue(db.CloseOnlineOrder(pickup.Id,false));
        Assert.IsFalse(db.CloseOnlineOrder(pickup.Id,true));
        Assert.IsFalse(db.TryWebHold(pickup));
        Assert.AreEqual(3L,db.WebAvailability().Single(x=>x.Barcode==p.Barcode).Qty);
        Assert.IsTrue(db.CloseOnlineOrder(delivery.Id,true));
        Assert.AreEqual(2,db.OnlineOrders(true).Count);
        Assert.AreEqual(0,db.OnlineOrders(false).Count);
    }

    [TestMethod]
    public void NamedWebsiteSaleIsAtomicAndUsesCheckoutPrices()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var day = data.CurrentBusinessDate();
        var p = data.ListProducts().First(x => x.UnitPrice > 1m);
        var item = new WebPromotionItem(p.Barcode, (long)(p.UnitPrice * 100));
        var promo = new WebPromotion("Sunday Sale",day,day,false,1500,[item]);
        Assert.IsFalse(data.TryWebPromotion(promo with { Items = [item,new("missing",100)] }));
        Assert.IsFalse(data.TryWebPromotion(promo with { Value = 10000 }));
        Assert.AreEqual(0,data.CurrentPromotions().Count);
        Assert.IsTrue(data.TryWebPromotion(promo));
        var stock = data.WebAvailability().Single(s => s.Barcode == p.Barcode);
        Assert.AreEqual("Sunday Sale",stock.SaleName);
        Assert.AreEqual(data.CheckoutProduct(p).UnitPrice,stock.Cents / 100m);
        var original = data.CurrentPromotions().Single();
        Assert.IsTrue(data.TryWebPromotion(promo with { Name = "Father's Day Sale" }));
        Assert.IsFalse(data.CancelPromotion(original));
        Assert.AreEqual("Father's Day Sale",data.CurrentPromotions().Single().SaleName);
    }

    [TestMethod]
    public void ReplacingCatalogDoesNotCarryWebsiteHoldsIntoReusedBarcodes()
    {
        using var db = new RegisterData(":memory:", Product.TrainingCatalog);
        var day = db.CurrentBusinessDate();
        var item = db.FindProduct("101")!;
        db.SaveInventoryEntry(item.Barcode,day,InventoryEntry.OpeningCount,4);
        Assert.IsTrue(db.TryWebHold(new(Guid.NewGuid(),[new(item.Barcode,2,1199)])));
        var folder = Directory.CreateTempSubdirectory("kpos-replace-");
        try
        {
            string products = Path.Combine(folder.FullName,"products.txt");
            string vendors = Path.Combine(folder.FullName,"vendors.txt");
            var row = new string[72];
            row[0]=item.Barcode; row[1]="New catalog"; row[4]="12oz";
            row[8]="6"; row[9]="1"; row[10]="3.50"; row[11]="2"; row[15]="8"; row[69]="SKU1";
            File.WriteAllText(products,string.Join(",",row));
            var vendor = new string[18];
            vendor[1]="Test Vendor";
            File.WriteAllText(vendors,string.Join(",",vendor));
            db.ImportLegacyCatalog(products,vendors,day,replaceAllData:true);
            Assert.AreEqual(8L,db.WebAvailability().Single().Qty);
        }
        finally { folder.Delete(true); }
    }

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
    public async Task BackgroundProcessStopsWhenWebsiteServerClosesItsPipe()
    {
        var root = Directory.CreateTempSubdirectory("kpos-web-worker-");
        var folders = new RegisterFolders(root.FullName);
        folders.Create();
        var settings = Path.Combine(root.FullName,"folder.txt");
        File.WriteAllText(settings,root.FullName);
        using (var db = new RegisterData(folders.Database, Product.TrainingCatalog)) { }
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"kPOS.exe"),"--website-host")
        {
            UseShellExecute=false, RedirectStandardInput=true, CreateNoWindow=true
        };
        string key = new string('b',64);
        start.Environment["KPOS_WEB_KEY"]=key;
        start.Environment["KPOS_TEST_WORKER_SETTINGS"]=settings;
        using var worker = System.Diagnostics.Process.Start(start)!;
        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Authorization = new("Bearer",key);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!WebsiteWorker.Active && !worker.HasExited) await Task.Delay(100,timeout.Token);
            Assert.IsFalse(worker.HasExited,worker.HasExited ? worker.ExitCode.ToString() : "");
            Assert.AreEqual(HttpStatusCode.OK,(await http.GetAsync($"http://127.0.0.1:{Storefront.Port}/stock",timeout.Token)).StatusCode);
            worker.StandardInput.Close();
            await worker.WaitForExitAsync(timeout.Token);
            Assert.AreEqual(0,worker.ExitCode);
        }
        finally
        {
            if (!worker.HasExited) { worker.Kill(); await worker.WaitForExitAsync(); }
            root.Delete(true);
        }
    }

    [TestMethod]
    public async Task IndependentWorkerServesOnlyAuthenticatedWebsiteRequests()
    {
        var path = Path.Combine(Path.GetTempPath(), $"worker-{Guid.NewGuid():N}.db");
        var key = new string('b',64);
        try
        {
            using (var data = new RegisterData(path,Product.TrainingCatalog)) { }
            await using var app = await WebsiteWorker.StartAsync(path,key);
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Storefront.Port}") };
            Assert.AreEqual(HttpStatusCode.Unauthorized,(await http.GetAsync("stock")).StatusCode);
            http.DefaultRequestHeaders.Authorization = new("Bearer",key);
            Assert.AreEqual(HttpStatusCode.OK,(await http.GetAsync("stock")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound,(await http.GetAsync("api/status")).StatusCode);
            await app.StopAsync();
        }
        finally { File.Delete(path); }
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
