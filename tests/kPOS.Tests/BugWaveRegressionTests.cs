using System.IO.Compression;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[STATestClass]
public sealed class BugWaveRegressionTests
{
    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(false, 2)]
    [DataRow(true, 1)]
    [DataRow(true, 2)]
    public void EnterUsesCurrentQueryBeforeSearchDebounce(bool labels, int fieldIndex)
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var products = labels ? data.LabelProducts() : data.ListProducts();
        string Query(Product p) => fieldIndex == 1 ? p.Description : p.Code;
        var unique = products.Where(p => Query(p).Length > 0 && products.Count(other => Query(other).Contains(Query(p), StringComparison.OrdinalIgnoreCase)) == 1).Take(2).ToArray();
        Assert.HasCount(2, unique);
        using var form = new ItemSelectionForm(data, labels);
        var search = Descendants(form).OfType<TextBox>().Single(box => box.PlaceholderText == "Scan barcode");
        var field = Descendants(form).OfType<ComboBox>().Single(box => box.AccessibleName == "Search by");
        search.Text = Query(unique[0]);
        field.SelectedIndex = fieldIndex; // Synchronously populate the old single match.
        search.Text = Query(unique[1]); // Enter before the 150ms timer can run.
        var key = typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
        key.Invoke(search, [new KeyEventArgs(Keys.Enter)]);
        var selected = (HashSet<string>)typeof(ItemSelectionForm).GetField("selected", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        CollectionAssert.AreEquivalent(new[] { labels ? unique[1].ScannedBarcode ?? unique[1].Barcode : unique[1].Barcode }, selected.ToArray());
        search.Text = "NO SUCH ITEM 987654321";
        key.Invoke(search, [new KeyEventArgs(Keys.Enter)]);
        Assert.HasCount(1, selected);
    }

    [TestMethod]
    public void ExistingAndNewFixedRowsKeepSameHeightAtEveryScale()
    {
        using var root = new Panel();
        using var grid = new DataGridView { AllowUserToAddRows = false, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None };
        grid.RowTemplate.MinimumHeight = 30;
        grid.RowTemplate.Height = 64;
        grid.Columns.Add("item", "Item");
        grid.Rows.Add("Existing");
        root.Controls.Add(grid);
        using var layout = new ProportionalLayout(root);
        foreach (double factor in new[] { 0.5, 0.75, 1.0, 1.25, 0.5, 1.0 })
        {
            layout.Apply(factor);
            int expected = Math.Max(Math.Max(18, (int)Math.Round(30 * factor)), (int)Math.Round(64 * factor));
            foreach (DataGridViewRow row in grid.Rows)
            {
                Assert.AreEqual(expected, row.Height, $"Existing row at {factor}");
                Assert.AreEqual(grid.RowTemplate.MinimumHeight, row.MinimumHeight);
            }
            int added = grid.Rows.Add("New");
            Assert.AreEqual(expected, grid.Rows[added].Height, $"New row at {factor}");
        }
    }

    [TestMethod]
    public void SaveArchiveReplacesExistingFileAndFailedReplacementPreservesIt()
    {
        string folder = Path.Combine(Path.GetTempPath(), "kpos-archive-regression-" + Guid.NewGuid().ToString("N"));
        var folders = new RegisterFolders(folder);
        using var data = new RegisterData(":memory:");
        DateOnly day = data.CurrentBusinessDate();
        data.RecordExpense(Guid.NewGuid(), DateTimeOffset.Now, 1, "Test activity");
        Assert.IsNull(data.CloseDay(new(day, DateTimeOffset.Now, data.GetDaySales(day), 0, 0, 0, 0, "Current closeout marker")));
        string path = Path.Combine(folders.DailyArchives, day.ToString("yyyy"), day.ToString("MM"), day.ToString("yyyy-MM-dd") + "_closeout.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.WriteAllText(path, "Old incomplete archive");
            using var form = new CloseoutForm(data, folders);
            Descendants(form).OfType<DateTimePicker>().Single().Value = day.ToDateTime(TimeOnly.MinValue);
            typeof(CloseoutForm).GetMethod("SaveArchive", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
            using (var zip = ZipFile.OpenRead(path))
            using (var reader = new StreamReader(zip.GetEntry("closeout.csv")!.Open()))
                StringAssert.Contains(reader.ReadToEnd(), "Current closeout marker");
            byte[] original = File.ReadAllBytes(path);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { data.ArchiveDay(day, path, overwrite: true); Assert.Fail("Replaced a locked archive."); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.HasCount(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
            Assert.ThrowsExactly<IOException>(() => data.ArchiveDay(day, path));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [TestMethod]
    public void DeletedItemsCannotBeCloned()
    {
        using var data = new RegisterData(":memory:");
        using var form = new ProductListForm(data.ListProducts(), false, data: data);
        var deleted = Descendants(form).OfType<CheckBox>().Single(box => box.Text == "Show &Deleted");
        var clone = Descendants(form).OfType<Button>().Single(button => button.Text == "&Clone Item");
        deleted.Checked = true;
        Assert.IsFalse(clone.Enabled);
        deleted.Checked = false;
        Assert.IsTrue(clone.Enabled);
    }

    [TestMethod]
    public void RemoteOrderAndRefreshesSurviveAnOverlappingRequest()
    {
        using var store = new StoreCheckoutTests.Fixture();
        var host = Task.Run(() => HomeTerminalHost.StartAsync(store.Path, System.Net.IPAddress.Loopback, StoreCheckoutTests.Port())).GetAwaiter().GetResult();
        try
        {
            using var client = new HomeTerminalClient(host.Url, host.Token, host.Fingerprint);
            using var form = new HomeTerminalForm(store.Path + ".order.json") { Opacity = 0, ShowInTaskbar = false };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo Field(string name) => typeof(HomeTerminalForm).GetField(name, flags)!;
            T Get<T>(string name) => (T)Field(name).GetValue(form)!;
            Exception? failure = null;
            form.Shown += async (_, _) => await Scenario();
            async Task Scenario()
            {
                try
                {
                    Field("client").SetValue(form, client);
                    Field("hostInfo").SetValue(form, await client.ConnectionInfoAsync(default));
                    var items = Get<DataGridView>("items");
                    items.DataSource = (await client.OverviewAsync("", 0)).Items;
                    items.Enabled = true;
                    items.CurrentCell = items.Rows[1].Cells["Description"];
                    string expected = ((HomeStock)items.CurrentRow!.DataBoundItem!).Barcode;
                    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Task held = (Task)typeof(HomeTerminalForm).GetMethod("RunAsync", flags)!.Invoke(form, [(Func<Task>)(() => gate.Task), true])!;
                    Get<Button>("submit").PerformClick();
                    Get<Button>("submit").PerformClick();
                    var guard = typeof(HomeTerminalForm).GetMethod("CheckOrderStore", flags)!;
                    var blocked = Assert.ThrowsExactly<TargetInvocationException>(() => guard.Invoke(form, [Guid.NewGuid()]));
                    Assert.IsInstanceOfType<InvalidOperationException>(blocked.InnerException);
                    guard.Invoke(form, [Get<StoreConnectionInfo>("hostInfo").StoreId]);
                    items.CurrentCell = items.Rows[0].Cells["Description"];
                    Field("livePending").SetValue(form, true);
                    Get<TabControl>("tabs").SelectedIndex = 3;
                    Assert.HasCount(0, store.Data.ReadHomeOrders());
                    gate.SetResult();
                    await held;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    while (Get<bool>("working") || Get<bool>("livePending") || Get<bool>("refreshSelectedTab") ||
                           Get<Queue<Func<Task>>>("pendingCommands").Count > 0)
                        await Task.Delay(20, timeout.Token);
                    Assert.AreEqual(expected, store.Data.ReadHomeOrders().Single().Barcode);
                    Assert.AreEqual(1, Get<DataGridView>("history").Rows.Count);
                    StringAssert.StartsWith(Get<Label>("pages").Text, "Page ");
                }
                catch (Exception error) { failure = error; }
                finally { form.Close(); }
            }
            Application.Run(form);
            Assert.IsNull(failure, failure?.ToString());
        }
        finally
        {
            Task.Run(async () => await host.DisposeAsync()).GetAwaiter().GetResult();
            File.Delete(store.Path + ".order.json.lock");
        }
    }

    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));
}
