using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class TrainingResetTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TerminalConnectionsRejectTrainingDatabases(bool readOnly)
    {
        string root = Directory.CreateTempSubdirectory("kpos-training-host-").FullName;
        try
        {
            var folders = new RegisterFolders(root);
            folders.Create();
            using var practice = RegisterData.OpenTraining(folders);
            Assert.ThrowsExactly<InvalidOperationException>(() =>
            {
                using var terminal = RegisterData.OpenHomeConnection(folders.Database, readOnly);
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void PracticeResetCannotAffectExistingStoreWithIdenticalSampleItems()
    {
        string root = Directory.CreateTempSubdirectory("kpos-isolation-").FullName;
        try
        {
            var store = new RegisterFolders(Path.Combine(root, "store"));
            var training = new RegisterFolders(Path.Combine(root, "practice"));
            store.Create();
            training.Create();
            var day = new DateOnly(2026, 8, 15);
            var timestamp = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var item = Product.TrainingCatalog[0];
            var sale = new Sale();
            sale.Add(item, false);
            DaySales expected;
            DayCloseout closeout;
            using (var live = new RegisterData(store.Database, Product.TrainingCatalog))
            {
                live.SaveInventoryEntry(item.Barcode, day, InventoryEntry.OpeningCount, 12);
                var totals = sale.GetTotals(live.TaxRate);
                live.RecordSale(Guid.NewGuid(), timestamp, sale, totals, new(PaymentMethod.Cash, 20));
                expected = live.GetDaySales(day);
                closeout = new(day, timestamp, expected, 0, totals.Total, 0, 0, "Store");
                Assert.IsNull(live.CloseDay(closeout));
                Assert.ThrowsExactly<InvalidOperationException>(() =>
                    live.ResetTrainingDay(day, store, Path.Combine(store.Backups, "wrong.zip"), expected, closeout));
                Assert.IsEmpty(Directory.GetFiles(store.Backups));
            }
            Assert.ThrowsExactly<InvalidDataException>(() => { using var wrong = RegisterData.OpenTraining(store); });
            using (var practice = RegisterData.OpenTraining(training))
            {
                Assert.IsTrue(practice.IsTraining);
                Assert.AreEqual(ReceiptOutput.Capture, practice.ReadHardware().Output);
                Assert.HasCount(6, practice.ListProducts());
                practice.RecordSale(Guid.NewGuid(), timestamp, sale, sale.GetTotals(practice.TaxRate), new(PaymentMethod.Cash, 20));
                Assert.ThrowsExactly<InvalidOperationException>(() => practice.ResetTrainingDay(day, store,
                    Path.Combine(store.Backups, "wrong.zip"), practice.GetDaySales(day), null));
            }
            Assert.ThrowsExactly<InvalidDataException>(() => { using var wrong = new RegisterData(training.Database); });
            using var reopened = RegisterData.OpenTraining(training);
            Assert.AreEqual(1, reopened.ResetTrainingDay(day, training, Path.Combine(training.Backups, "test.zip"),
                reopened.GetDaySales(day), null));
            using var check = new RegisterData(store.Database);
            Assert.IsFalse(check.IsTraining);
            Assert.AreEqual(expected, check.GetDaySales(day));
            Assert.AreEqual(closeout, check.ReadCloseout(day));
            Assert.AreEqual(11L, check.ReadOrderItems(day, day, day).Single(i => i.Product.Barcode == item.Barcode).OnHand);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ResetClearsOnlyTheSelectedDayAndSavesARecoveryCopy()
    {
        string root = Directory.CreateTempSubdirectory("kpos-reset-test-").FullName;
        var folders = new RegisterFolders(root);
        folders.Create();
        using var data = RegisterData.OpenTraining(folders);
        var day = new DateOnly(2026, 8, 15);
        var sale = new Sale();
        sale.Add(data.FindProduct("101")!, false);
        SaleTotals totals = sale.GetTotals(data.TaxRate);
        foreach (DateOnly date in new[] { day.AddDays(-1), day, day.AddDays(1) })
        {
            var timestamp = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            data.RecordSale(Guid.NewGuid(), timestamp, sale, totals, new Payment(PaymentMethod.Cash, 20));
            data.RecordExpense(Guid.NewGuid(), timestamp, 2m, "Training expense");
        }

        DaySales sales = data.GetDaySales(day);
        var saved = new DayCloseout(day, DateTimeOffset.Now, sales, 0, totals.Total, 0, 0, "Training");
        Assert.IsNull(data.CloseDay(saved));
        string archiveFolder = Path.Combine(folders.DailyArchives, "2026", "08");
        Directory.CreateDirectory(archiveFolder);
        string dailyZip = Path.Combine(archiveFolder, "2026-08-15_closeout.zip");
        using (var reports = RegisterData.OpenReportConnection(folders.Database))
            reports.ArchiveDay(day, dailyZip);
        string recoveryZip = Path.Combine(folders.Backups, "recovery.zip");
        string restored = Path.Combine(root, "restored.db");

        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => data.ResetTrainingDay(day, folders, recoveryZip,
                sales with { Count = 5 }, saved));
            Assert.IsFalse(File.Exists(recoveryZip));
            Assert.IsTrue(File.Exists(dailyZip));

            Assert.AreEqual(1, data.ResetTrainingDay(day, folders, recoveryZip, sales, saved));
            Assert.AreEqual(0L, data.GetDaySales(day).Count);
            Assert.AreEqual(0m, data.GetDaySales(day).Expenses);
            Assert.IsNull(data.ReadCloseout(day));
            Assert.HasCount(0, data.ReadReport(RecordReport.SaleLines, day, day).Rows);
            Assert.AreEqual(1L, data.GetDaySales(day.AddDays(-1)).Count);
            Assert.AreEqual(1L, data.GetDaySales(day.AddDays(1)).Count);
            Assert.AreEqual(2m, data.GetDaySales(day.AddDays(1)).Expenses);
            Assert.IsNotNull(data.FindProduct("101"));
            Assert.IsFalse(File.Exists(dailyZip));
            Assert.IsTrue(File.Exists(Path.Combine(folders.Backups, "recovery", Path.GetFileName(dailyZip))));
            using (var backup = ZipFile.OpenRead(recoveryZip))
                backup.GetEntry("Database/register.db")!.ExtractToFile(restored);
            using var recovered = RegisterData.OpenReportConnection(restored);
            Assert.IsTrue(recovered.IsTraining);
            Assert.AreEqual(1L, recovered.GetDaySales(day).Count);
            Assert.AreEqual(2m, recovered.GetDaySales(day).Expenses);
            Assert.AreEqual("Training", recovered.ReadCloseout(day)?.Notes);
        }
        finally
        {
            data.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }
}
