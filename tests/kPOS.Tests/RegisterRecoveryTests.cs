using System.IO.Compression;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class RegisterRecoveryTests
{
    [TestMethod]
    public void ExistingEmptyDatabaseIsNeverReplacedWithTrainingData()
    {
        string root = Directory.CreateTempSubdirectory("kpos-empty-").FullName;
        try
        {
            var folders = new RegisterFolders(root);
            folders.Create();
            File.WriteAllBytes(folders.Database, []);
            Assert.ThrowsExactly<InvalidDataException>(() => { using var data = new RegisterData(folders.Database); });
            Assert.AreEqual(0L, new FileInfo(folders.Database).Length);
        }
        finally { Directory.Delete(root, true); }
    }

    [STATestMethod]
    public void SetupHandlesANewerSchemaWithoutAdoptingIt()
    {
        string root = Directory.CreateTempSubdirectory("kpos-future-").FullName;
        try
        {
            var folders = new RegisterFolders(root);
            folders.Create();
            using (var db = new SqliteConnection($"Data Source={folders.Database};Pooling=False"))
            {
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = $"PRAGMA user_version={RegisterData.SchemaVersion + 1}";
                command.ExecuteNonQuery();
            }
            string settings = Path.Combine(root, "settings.txt");
            using var setup = new InstallationForm(settings, null, initialDirectory: root);
            var next = typeof(InstallationForm).GetMethod("NextAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            for (int i = 0; i < 2; i++)
            {
                var task = (Task)next.Invoke(setup, null)!;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted)
                {
                    Assert.IsTrue(timer.Elapsed < TimeSpan.FromSeconds(15), "Setup did not finish.");
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                task.GetAwaiter().GetResult();
            }
            Assert.IsNull(setup.InstalledFolders);
            Assert.IsFalse(File.Exists(settings));
            Assert.AreEqual(RegisterData.SchemaVersion + 1L, RegisterData.ReadSchemaVersion(folders.Database));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BadBackupMustNotReplacePreviousCopy(bool wrongHash)
    {
        string root = Directory.CreateTempSubdirectory("kpos-bad-backup-").FullName;
        try
        {
            var path = Path.Combine(root, "backup.zip");
            File.WriteAllText(path, "previous");
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                if (wrongHash)
                {
                    using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                        writer.Write("{\"sha256\":\"" + new string('0', 64) + "\"}");
                    using var entry = zip.CreateEntry("Database/register.db").Open();
                    entry.Write("damaged"u8);
                }
            }
            using var content = new ByteArrayContent(buffer.ToArray());
            await Assert.ThrowsAsync<InvalidDataException>(() => HomeTerminalClient.SaveDownloadedBackupAsync(content, path, default));
            Assert.AreEqual("previous", File.ReadAllText(path));
            Assert.HasCount(1, Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task VerifiedBackupReopensWithOriginalStoreSalesAndStock()
    {
        string root = Directory.CreateTempSubdirectory("kpos-roundtrip-").FullName;
        try
        {
            string source = Path.Combine(root, "original.db");
            string export = Path.Combine(root, "export.zip");
            string path = Path.Combine(root, "download.zip");
            string restored = Path.Combine(root, "restored.db");
            using var data = new RegisterData(source, Product.TrainingCatalog);
            var day = data.CurrentBusinessDate();
            var item = data.FindProduct("101")!;
            data.SaveInventoryEntry(item.Barcode, day, InventoryEntry.OpeningCount, 12);
            var sale = new Sale();
            sale.Add(item, false);
            data.RecordSale(Guid.NewGuid(), DateTimeOffset.Now, sale, sale.GetTotals(data.TaxRate), new(PaymentMethod.Cash, 20));
            RegisterData.ExportBackup(source, export);
            using var content = new ByteArrayContent(File.ReadAllBytes(export));
            await HomeTerminalClient.SaveDownloadedBackupAsync(content, path, default);
            using (var zip = ZipFile.OpenRead(path))
                zip.GetEntry("Database/register.db")!.ExtractToFile(restored);
            using var copy = new RegisterData(restored);
            Assert.AreEqual(data.StoreIdentity(), copy.StoreIdentity());
            Assert.AreEqual(1L, copy.GetDaySales(day).Count);
            Assert.AreEqual(data.GetDaySales(day), copy.GetDaySales(day));
            Assert.AreEqual(11L, copy.ReadPurchasing().Items.Single(i => i.Product.Barcode == item.Barcode).OnHand);
        }
        finally { Directory.Delete(root, true); }
    }
}
