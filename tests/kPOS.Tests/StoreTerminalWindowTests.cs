using System.Net;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[STATestClass]
public sealed class StoreTerminalWindowTests
{
    [TestMethod]
    [DataRow("{}")]
    [DataRow("null")]
    [DataRow("{\"Quote\":null,\"Commit\":null}")]
    public void IncompletePendingCheckoutLocksTillWithoutChangingRecovery(string json)
    {
        string root = Directory.CreateTempSubdirectory("kpos-invalid-checkout-").FullName;
        try
        {
            string path = Path.Combine(root, "station.json");
            File.WriteAllText(path + ".pending.json", json);
            using var data = new RegisterData(":memory:");
            using var register = new RegisterForm(data, new RegisterFolders(root));
            using var till = new StoreTerminalForm(register, path);
            Assert.IsTrue(till.Active);
            Assert.IsFalse(till.CanScan);
            StringAssert.Contains(till.Status, "recovery");
            Assert.AreEqual(json, File.ReadAllText(path + ".pending.json"));
            Assert.IsFalse(File.Exists(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void StoreTillScansAndConfirmsPaymentOrRecoversALostConfirmation(bool recover, bool storageBlocked)
    {
        string root = Directory.CreateTempSubdirectory("kpos-till-ui-").FullName;
        using var fixture = new StoreCheckoutTests.Fixture();
        var host = Task.Run(() => HomeTerminalHost.StartAsync(fixture.Path, IPAddress.Loopback, StoreCheckoutTests.Port(), checkoutEnabled: true)).GetAwaiter().GetResult();
        try
        {
            string profilePath = Path.Combine(root, "station.json");
            Guid terminal = Guid.NewGuid();
            TerminalRecovery.Write(profilePath, new StoreTerminalProfile(terminal, "Till 2"));
            Product product = fixture.Data.FindProduct("101")!;
            if(recover)
            {
                using var client = new HomeTerminalClient(host.Url, host.StoreToken, host.Fingerprint);
                var info = Task.Run(() => client.HeartbeatAsync(new(terminal, "Till 2"))).GetAwaiter().GetResult();
                var quote = Task.Run(() => client.QuoteAsync(StoreCheckoutTests.Request(product, terminal, 1, fixture.Data.TaxRate))).GetAwaiter().GetResult();
                var commit = new StoreCommit(terminal, quote.Id, new(PaymentMethod.Card, quote.Totals.Total), 1);
                _ = Task.Run(() => client.CommitAsync(commit)).GetAwaiter().GetResult();
                TerminalRecovery.Write(profilePath + ".pending.json", new PendingStoreCheckout(info.StoreId, host.Url, quote, commit));
            }
            using var window = new RegisterForm(fixture.Data, new RegisterFolders(root)) { Opacity = 0, ShowInTaskbar = false };
            var pairing = window.ConfigureLan(profilePath, station: true);
            pairing.ConfirmClose = () => true;
            Exception? failure = null; bool clickedPayment = false; bool retriedStorage = false;
            using var paymentTimer = new System.Windows.Forms.Timer { Interval = 20 };
            paymentTimer.Tick += (_, _) =>
            {
                if(Application.OpenForms.OfType<StorePaymentForm>().FirstOrDefault() is not StorePaymentForm payment) return;
                try
                {
                    if(clickedPayment)
                    {
                        if(!storageBlocked || retriedStorage) return;
                        var retry = Descendants(payment).OfType<Button>().Single(button => button.Text == "Retry Confirmation");
                        if(!retry.Visible || !retry.Enabled) return;
                        if(fixture.Data.GetDaySales(fixture.Data.CurrentBusinessDate()).Count != 0) throw new InvalidOperationException("The payment record was sent before recovery storage succeeded.");
                        Directory.Delete(profilePath + ".pending.json"); retriedStorage = true; retry.PerformClick(); return;
                    }
                    clickedPayment = true;
                    if(storageBlocked) Directory.CreateDirectory(profilePath + ".pending.json");
                    if(!recover) Descendants(payment).OfType<TextBox>().Single(box => box.AccessibleName == "Confirm item count").Text = "1";
                    if(Environment.GetEnvironmentVariable("KPOS_WINDOW_SCREENSHOTS") is string screenshots)
                    {
                        Directory.CreateDirectory(screenshots); using var bitmap = new Bitmap(payment.Width, payment.Height);
                        payment.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size)); bitmap.Save(Path.Combine(screenshots, "Store Checkout.png"));
                    }
                    Descendants(payment).OfType<Button>().Single(button => button.Text == (recover ? "Retry Confirmation" : "Record Card")).PerformClick();
                }
                catch(Exception error) { failure = error; payment.Close(); }
            };
            paymentTimer.Start();
            window.Shown += async (_, _) => await Scenario();
            async Task Scenario()
            {
                try
                {
                    pairing.Show(window);
                    Assert.AreEqual("LAN Connect", pairing.Text);
                    foreach(var pair in new[] { ("Store address", host.Url), ("Certificate SHA256", host.Fingerprint), ("Store checkout key", host.StoreToken) })
                        Descendants(pairing).OfType<TextBox>().Single(box => box.AccessibleName == pair.Item1).Text = pair.Item2;
                    Descendants(pairing).OfType<Button>().Single(button => button.Text == "Connect to Host").PerformClick();
                    await Until(() => Descendants(window).OfType<Label>().Any(label => label.Text == "● LAN Connected"));
                    var grid = Descendants(window).OfType<DataGridView>().Single();
                    if(!recover)
                    {
                        var scan = Descendants(window).OfType<TextBox>().Single(box => box.AccessibleName != null && box.AccessibleName.StartsWith("Scan item"));
                        window.Activate(); scan.Focus();
                        scan.Text = "101";
                        typeof(RegisterForm).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [new Message(), Keys.Enter]);
                        await Until(() => grid.Rows.Count == 1 && Descendants(window).OfType<Button>().Single(button => button.Text == "&Checkout").Enabled);
                    }
                    Assert.AreEqual(1, grid.Rows.Count); Assert.AreEqual(1, grid.Rows[0].Cells["Line"].Value);
                    Click("&Checkout");
                    await Until(() => grid.Rows.Count == 0 && !File.Exists(profilePath + ".pending.json"));
                    Assert.AreEqual(1L, fixture.Data.GetDaySales(fixture.Data.CurrentBusinessDate()).Count);
                    await pairing.HardwareCompletion;
                    Assert.IsTrue(clickedPayment);
                    if(storageBlocked) Assert.IsTrue(retriedStorage);
                    Assert.IsNull(failure, failure?.ToString());
                    if(Environment.GetEnvironmentVariable("KPOS_WINDOW_SCREENSHOTS") is string screenshots)
                    {
                        Directory.CreateDirectory(screenshots); using var bitmap = new Bitmap(window.Width, window.Height);
                        window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size)); bitmap.Save(Path.Combine(screenshots, "Store Terminal.png"));
                    }
                }
                catch(Exception error) { failure = new Exception(pairing.Status, error); }
                finally { await pairing.HardwareCompletion; window.Close(); }
            }
            Application.Run(window);
            Assert.IsNull(failure, failure?.ToString());
            void Click(string text) => Descendants(window).OfType<Button>().Single(button => button.Text == text).PerformClick();
        }
        finally
        { Task.Run(async () => await host.DisposeAsync()).GetAwaiter().GetResult(); Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [DataRow(1024, 768)]
    [DataRow(1280, 720)]
    [DataRow(1366, 768)]
    public void StoreTillAndCheckoutRemainReachableOnSmallScreens(int width, int height)
    {
        string root = Directory.CreateTempSubdirectory("kpos-till-layout-").FullName;
        try
        {
            Product product = Product.TrainingCatalog[0]; var sale = new Sale(); sale.Add(product, false);
            var quote = new StoreQuote(Guid.NewGuid(), Guid.NewGuid(), "Till 1", Guid.NewGuid(), DateOnly.FromDateTime(DateTime.Today), sale.Lines.ToArray(), sale.GetTotals(2.9m), DateTimeOffset.UtcNow.AddMinutes(15), true, 8);
            var receipt = new StoreReceipt(quote.SaleId, quote.Id, quote.TerminalName, quote.Day, DateTimeOffset.Now, quote.Totals, new(PaymentMethod.Card, quote.Totals.Total));
            using var data = new RegisterData(":memory:");
            using var register = new RegisterForm(data, new RegisterFolders(root));
            Func<PosForm>[] windows = [() => new StoreTerminalForm(register, Path.Combine(root, "station.json")), () => new StorePaymentForm(quote, null, _ => Task.FromResult(receipt), () => Task.FromResult<StoreReceipt?>(null))];
            foreach(var create in windows)
            {
                using var window = create(); window.Opacity = 0; window.ShowInTaskbar = false;
                Assert.IsFalse(Descendants(window).Any(control => control.IsHandleCreated), window.Text + " created native controls during construction: " + string.Join(", ", Descendants(window).Where(control => control.IsHandleCreated).Select(control => control.GetType().Name + " " + control.AccessibleName)));
                window.Size = new(Math.Min(window.Width, width-24), Math.Min(window.Height, height-72));
                window.Show(); Application.DoEvents(); WindowLayoutTests.CheckControls(window); window.Close();
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void PairingNamesSeparateRolesAndRejectTheWrongWindow()
    {
        using var url = new TextBox(); using var pin = new TextBox(); using var key = new TextBox();
        const string remote = "Connection type: Remote Connection\r\nStore address: https://127.0.0.1:17443/\r\nCertificate SHA256: ABC\r\nAccess key: DEF";
        Assert.Throws<ArgumentException>(() => TerminalPairing.Paste(remote, true, url, pin, key));
        Assert.AreEqual("", key.Text);
        TerminalPairing.Paste(remote, false, url, pin, key);
        Assert.AreEqual("DEF", key.Text);
        using var data = new RegisterData(":memory:"); using var host = new HomeHostForm(data); using var connection = new HomeTerminalForm();
        Assert.AreEqual("kPOS — Host Terminal", host.Text); Assert.AreEqual("kPOS — Remote Connection", connection.Text);
    }
    [TestMethod]
    public void UnpaidTicketCanReconnectOnlyToItsOriginalStore()
    {
        string root = Directory.CreateTempSubdirectory("kpos-store-identity-").FullName;
        using var first = new StoreCheckoutTests.Fixture();
        using var second = new StoreCheckoutTests.Fixture();
        var hostA = Task.Run(() => HomeTerminalHost.StartAsync(first.Path, IPAddress.Loopback, StoreCheckoutTests.Port(), checkoutEnabled: true)).GetAwaiter().GetResult();
        var hostB = Task.Run(() => HomeTerminalHost.StartAsync(second.Path, IPAddress.Loopback, StoreCheckoutTests.Port(), checkoutEnabled: true)).GetAwaiter().GetResult();
        try
        {
            using var register = new RegisterForm(first.Data, new RegisterFolders(root)) { Opacity = 0, ShowInTaskbar = false };
            var terminal = register.ConfigureLan(Path.Combine(root, "station.json"), station: true);
            terminal.ConfirmClose = () => true;
            Exception? failure = null;
            Task Invoke(string name) => (Task)typeof(StoreTerminalForm).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(terminal, null)!;
            void Pair(HomeTerminalHost host)
            {
                foreach (var pair in new[] { ("Store address", host.Url), ("Certificate SHA256", host.Fingerprint), ("Store checkout key", host.StoreToken) })
                    Descendants(terminal).OfType<TextBox>().Single(box => box.AccessibleName == pair.Item1).Text = pair.Item2;
            }
            register.Shown += async (_, _) => await Scenario();
            async Task Scenario()
            {
                try
                {
                    Pair(hostA); await Invoke("ConnectAsync");
                    terminal.Scan("101");
                    await Until(() => terminal.Ticket.Lines.Count == 1 && terminal.CanCommand("Checkout"));
                    var original = terminal.Ticket.Lines[0];
                    await Invoke("DisconnectAsync");
                    Pair(hostB);
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Invoke("ConnectAsync"));
                    Assert.AreEqual(original, terminal.Ticket.Lines.Single());
                    Assert.IsFalse(terminal.CanScan);
                    Pair(hostA); await Invoke("ConnectAsync");
                    Assert.IsTrue(terminal.CanScan);
                    Assert.AreEqual(original, terminal.Ticket.Lines.Single());
                    // An empty ticket may intentionally switch stores.
                    terminal.Ticket.Clear();
                    await Invoke("DisconnectAsync");
                    Pair(hostB); await Invoke("ConnectAsync");
                    Assert.IsTrue(terminal.CanScan);
                    Assert.AreEqual(0L, first.Data.GetDaySales(first.Data.CurrentBusinessDate()).Count);
                    Assert.AreEqual(0L, second.Data.GetDaySales(second.Data.CurrentBusinessDate()).Count);
                }
                catch (Exception error) { failure = error; }
                finally { register.Close(); }
            }
            Application.Run(register);
            Assert.IsNull(failure, failure?.ToString());
        }
        finally
        {
            Task.Run(async () => { await hostA.DisposeAsync(); await hostB.DisposeAsync(); }).GetAwaiter().GetResult();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void QueuedScansSurviveBackgroundRefreshAndAnUnknownBarcode(bool refresh)
    {
        string root = Directory.CreateTempSubdirectory("kpos-scan-queue-").FullName;
        using var fixture = new StoreCheckoutTests.Fixture();
        var host = Task.Run(() => HomeTerminalHost.StartAsync(fixture.Path, IPAddress.Loopback, StoreCheckoutTests.Port(), checkoutEnabled: true)).GetAwaiter().GetResult();
        try
        {
            using var register = new RegisterForm(fixture.Data, new RegisterFolders(root)) { Opacity = 0, ShowInTaskbar = false };
            var terminal = register.ConfigureLan(Path.Combine(root, "station.json"), station: true);
            terminal.ConfirmClose = () => true;
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Exception? failure = null;
            register.Shown += async (_, _) => await Scenario();
            async Task Scenario()
            {
                try
                {
                    foreach (var pair in new[] { ("Store address", host.Url), ("Certificate SHA256", host.Fingerprint), ("Store checkout key", host.StoreToken) })
                        Descendants(terminal).OfType<TextBox>().Single(box => box.AccessibleName == pair.Item1).Text = pair.Item2;
                    await (Task)typeof(StoreTerminalForm).GetMethod("ConnectAsync", flags)!.Invoke(terminal, null)!;
                    if (refresh)
                    {
                        var gate = new TaskCompletionSource();
                        Func<Task> load = () => gate.Task;
                        var running = (Task)typeof(StoreTerminalForm).GetMethod("RunAsync", flags)!.Invoke(terminal, [load, true])!;
                        terminal.Scan("101"); terminal.Scan("201");
                        gate.SetResult(); await running;
                    }
                    else
                    {
                        terminal.Scan("9999999999999");
                        terminal.Scan("101"); terminal.Scan("201");
                        await Until(() => !(bool)typeof(StoreTerminalForm).GetField("working", flags)!.GetValue(terminal)!);
                    }
                    Assert.AreEqual(2L, terminal.Ticket.ItemCount);
                    Assert.AreEqual(2, terminal.Ticket.Lines.Count);
                    if (!refresh) StringAssert.Contains(terminal.Status, "9999999999999");
                }
                catch (Exception error) { failure = error; }
                finally { register.Close(); }
            }
            Application.Run(register);
            Assert.IsNull(failure, failure?.ToString());
        }
        finally { Task.Run(async () => await host.DisposeAsync()).GetAwaiter().GetResult(); Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ArchivedLookupSelectionCannotBeAddedToTheLocalSale()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var selected = data.FindProduct("101")!;
        using var register = new RegisterForm(data, new RegisterFolders(Path.GetTempPath()));
        Assert.IsTrue(data.SetProductArchived(selected.Barcode, true));
        typeof(RegisterForm).GetMethod("AddItem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(register, [selected]);
        Assert.IsFalse(register.HasLocalTicket);
        Assert.IsTrue(Descendants(register).Any(control => control.Text.Contains("no longer available", StringComparison.OrdinalIgnoreCase)));
    }

    private static async Task Until(Func<bool> condition)
    { var deadline = DateTime.UtcNow.AddSeconds(12); while(!condition() && DateTime.UtcNow < deadline) await Task.Delay(10); Assert.IsTrue(condition(), "The store terminal operation did not finish."); }
    private static IEnumerable<Control> Descendants(Control parent)
    { foreach(Control child in parent.Controls) { yield return child; foreach(var descendant in Descendants(child)) yield return descendant; } }
}
