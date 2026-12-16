using System.Net;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class OrderAndPriceRegressionTests
{
    [TestMethod]
    public void OlderOpenOrdersAndTheirReceivedCountsRemainAvailable()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var product = data.ListProducts()[0];
        long vendor = data.SaveDistributor(null, new("Vendor"));
        var oldest = data.PlacePurchase(new(Guid.NewGuid(), vendor, "Old open order", null, "", [new(product.Barcode, 10)]));
        data.ReceivePurchase(new(Guid.NewGuid(), oldest.Id, [new(product.Barcode, 3)]));
        for (int i = 0; i < 501; i++)
        {
            var order = data.PlacePurchase(new(Guid.NewGuid(), vendor, $"New-{i}", null, "", [new(product.Barcode, 1)]));
            data.CancelPurchase(order.Id);
        }
        var orders = data.ReadPurchaseOrders();
        var found = orders.SingleOrDefault(order => order.Id == oldest.Id);
        Assert.IsNotNull(found);
        Assert.AreEqual(3L, found.Lines[0].Received);
        Assert.AreEqual(7L, found.Lines[0].Remaining);
        Assert.IsTrue(orders.Count(order => order.Status == "Cancelled") <= 500);
        data.ReceivePurchase(new(Guid.NewGuid(), found.Id, [new(product.Barcode, 7)]));
    }

    [TestMethod]
    public void PrimaryMultipackScanUsesEditedPriceWithoutChangingOtherPackPrices()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var product = data.ListProducts()[0];
        var sql = (SqliteConnection)typeof(RegisterData).GetField("connection", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(data)!;
        using var command = sql.CreateCommand();
        command.CommandText = "INSERT INTO scan_aliases VALUES($barcode,$barcode,6,$price); INSERT INTO scan_aliases VALUES('OTHER-PACK',$barcode,12,2400)";
        command.Parameters.AddWithValue("$barcode", product.Barcode);
        command.Parameters.AddWithValue("$price", (long)(product.UnitPrice * 100));
        command.ExecuteNonQuery();
        Assert.IsNull(data.SaveCatalogProduct(product with { UnitPrice = 15.99m }, product, new()));
        var primary = data.FindScanProduct(product.Barcode)!;
        Assert.AreEqual(15.99m, primary.UnitPrice);
        Assert.AreEqual(6, primary.SellingUnits);
        Assert.AreEqual(24m, data.FindScanProduct("OTHER-PACK")!.UnitPrice);
        Assert.AreEqual(12, data.FindScanProduct("OTHER-PACK")!.SellingUnits);
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PendingRemoteOrderUsesStoreIdentityInsteadOfOldAddress(bool sameStore)
    {
        using var fixture = new StoreCheckoutTests.Fixture();
        var host = Task.Run(() => HomeTerminalHost.StartAsync(fixture.Path, IPAddress.Loopback, StoreCheckoutTests.Port())).GetAwaiter().GetResult();
        try
        {
            using var client = new HomeTerminalClient(host.Url, host.Token, host.Fingerprint);
            var info = Task.Run(() => client.ConnectionInfoAsync(default)).GetAwaiter().GetResult();
            HomeOrderRequest[] batch = [new(Guid.NewGuid(), fixture.Data.ListProducts()[0].Barcode, 2)];
            Task.Run(() => client.SendBatchAsync(batch, default)).GetAwaiter().GetResult();
            string journal = fixture.Path + ".order.json";
            // Lose the response after the host commits. Exercise the actual pre-send write
            // on a cancelled transport, then reopen from disk with the same request IDs.
            using (var first = new HomeTerminalForm(journal))
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                void Put(string field, object value) => typeof(HomeTerminalForm).GetField(field, flags)!.SetValue(first, value);
                using var offline = new HomeTerminalClient(host.Url, host.Token, host.Fingerprint);
                Put("client", offline);
                Put("hostInfo", info);
                Put("pending", batch);
                Put("pendingStore", info.StoreId);
                ((CancellationTokenSource)typeof(HomeTerminalForm).GetField("closing", flags)!.GetValue(first)!).Cancel();
                var method = typeof(HomeTerminalForm).GetMethod("SubmitAsync", flags)!;
                Assert.Throws<OperationCanceledException>(() => Task.Run(() => (Task)method.Invoke(first, null)!).GetAwaiter().GetResult());
                Assert.IsTrue(File.Exists(journal));
            }
            using var window = new HomeTerminalForm(journal) { Opacity = 0, ShowInTaskbar = false };
            void Set(string name, object? value) => typeof(HomeTerminalForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
            Set("client", client); Set("hostInfo", sameStore ? info : info with { StoreId = Guid.NewGuid() });
            Assert.AreEqual("Retry Request", ((Button)typeof(HomeTerminalForm).GetField("submit", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Text);
            Set("connectedEndpoint", host.Url);
            Task Submit() => (Task)typeof(HomeTerminalForm).GetMethod("SubmitAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
            Exception? failure = null;
            window.Shown += async (_, _) => await Scenario();
            async Task Scenario()
            {
                try
                {
                    if (sameStore) await Submit();
                    else await Assert.ThrowsExactlyAsync<InvalidOperationException>(Submit);
                    Assert.AreEqual(!sameStore, File.Exists(journal));
                    Assert.AreEqual(1, fixture.Data.ReadHomeOrders().Count);
                    Assert.AreEqual(batch[0].Id, fixture.Data.ReadHomeOrders().Single().Id);
                }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }
            Application.Run(window);
            Assert.IsNull(failure, failure?.ToString());
        }
        finally
        {
            Task.Run(async () => await host.DisposeAsync()).GetAwaiter().GetResult();
            File.Delete(fixture.Path + ".order.json");
            File.Delete(fixture.Path + ".order.json.lock");
        }
    }
}
