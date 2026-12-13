using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[STATestClass]
public sealed class RemoteSafetyTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Get<T>(object form, string field) => (T)form.GetType().GetField(field, Flags)!.GetValue(form)!;
    private static void Set(object form, string field, object? value) => form.GetType().GetField(field, Flags)!.SetValue(form, value);

    [TestMethod]
    public void DiscountedRefundReversesFractionalDiscountAndTax()
    {
        var sale = new Sale();
        int index = sale.Add(Product.TrainingCatalog[0], false);
        sale.EditLine(index, 3, 10.99m, 10m);
        var charge = sale.GetTotals(8.275m);
        sale.RefundLine(index);
        var refund = sale.GetTotals(8.275m);
        Assert.AreEqual(-charge.Discount, refund.Discount);
        Assert.AreEqual(-charge.Tax, refund.Tax);
        Assert.AreEqual(-charge.Total, refund.Total);
    }

    [TestMethod]
    public void InvalidPairingCanBeClosedSafely()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var form = new HomeTerminalForm(Path.Combine(root,"pending.json")) { Opacity = 0, ShowInTaskbar = false };
            form.Show();
            Get<List<Button>>(form, "operationButtons").Single(b => b.Text == "Connect / Refresh").PerformClick();
            Assert.IsNull(Get<CancellationTokenSource?>(form,"connectionAttempt"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void RecoveryBlocksMultipleWritersAndPreservesMalformedOrder()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "pending.json");
            using (var first = new HomeTerminalForm(path))
            using (var second = new HomeTerminalForm(path))
            {
                Assert.IsTrue(Get<Button>(first, "submit").Enabled);
                Assert.IsFalse(Get<Button>(second, "submit").Enabled);
            }
            File.WriteAllText(path, "{}");
            using var damaged = new HomeTerminalForm(path);
            Assert.IsFalse(Get<Button>(damaged, "submit").Enabled);
            Assert.AreEqual("{}", File.ReadAllText(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void PurchasingCommandsHaveAVisibleBusyStateDuringRefresh()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var data = new RegisterData(":memory:");
            var load = new TaskCompletionSource<PurchasingSnapshot>();
            var source = PurchasingSource.Local(data) with { Load = () => load.Task };
            using var form = new PurchasingForm(source, recoveryFile: Path.Combine(root, "pending.json"));
            var commands = Get<List<Button>>(form, "commands");
            var run = typeof(PurchasingForm).GetMethod("RunAsync", Flags)!;
            Task active = (Task)run.Invoke(form, [(Func<Task>)(async () => await source.Load()), true])!;
            Assert.IsTrue(commands.All(button => !button.Enabled));
            StringAssert.Contains(Get<Label>(form,"status").Text, "Refreshing");
            load.SetResult(data.ReadPurchasing());
            for (int i = 0; i < 100 && !active.IsCompleted; i++) Application.DoEvents();
            Assert.IsTrue(active.IsCompletedSuccessfully);
            Assert.IsTrue(commands.All(button => button.Enabled));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ReportFailureRestoresLastDisplayedPageEvenAfterCacheInvalidation()
    {
        using var data = new RegisterData(":memory:");
        using var form = new RecordsForm(data, new RegisterFolders(Path.GetTempPath()));
        using var grid = new DataGridView { DataSource = new System.Data.DataTable() };
        var date = data.CurrentBusinessDate();
        Set(form,"displayed",(RecordReport.Sales,date,date,100L,true));
        Set(form,"offset",200L);
        var restore = typeof(RecordsForm).GetMethod("RestoreNavigation", Flags)!;
        restore.Invoke(form,[RecordReport.Sales,date,date,grid]);
        Assert.AreEqual(100L, Get<long>(form,"offset"));
        Assert.IsTrue(Get<Button>(form,"previous").Enabled);
        Assert.IsTrue(Get<Button>(form,"next").Enabled);
        restore.Invoke(form,[RecordReport.Sales,date.AddDays(-1),date,grid]);
        Assert.IsNull(grid.DataSource);
        Assert.IsFalse(Get<Button>(form,"previous").Enabled);
        Assert.IsFalse(Get<Button>(form,"next").Enabled);
    }
}
