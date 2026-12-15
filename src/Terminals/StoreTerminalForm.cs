using System.Globalization;
using System.Data;
using System.Text;
using System.Text.Json;

namespace Kpos;

internal sealed class StoreTerminalForm : PosForm
{
    protected override bool ScrollWholeWindow => false;
    private readonly TextBox url = new() { PlaceholderText = "HTTPS address from Host Terminal" };
    private readonly TextBox pin = new();
    private readonly TextBox key = new() { UseSystemPasswordChar = true };
    private readonly TextBox terminalName = new() { MaxLength = 64, Text = Environment.MachineName };
    private readonly RegisterForm register;
    private readonly Label connection = PosView.Label("● Off", 12, FontStyle.Bold, PosView.Muted);
    private readonly Label feedback = PosView.Label("Use Copy Store Pairing on Host Terminal.", 11);
    internal bool CaseSale { get; private set; }
    internal Sale Ticket => sale;
    internal TaxSettings Taxes => info?.Taxes ?? new(info?.TaxRate ?? 0);
    internal RegisterKeys Shortcuts => KeysProfile;
    internal bool Active { get; private set; }
    internal bool CanScan => Ready && pending is null && (!working || scanning || backgroundRefresh);
    internal string Indicator => connection.Text;
    internal Color IndicatorColor => connection.ForeColor;
    internal string Status => feedback.Text;
    private readonly Queue<(string Code, bool Case)> scans = new();
    private readonly CancellationTokenSource closing = new();
    private readonly System.Windows.Forms.Timer pulse = new() { Interval = 15000 };
    private readonly string profilePath;
    private HardwareSettings hardware = new();
    private string HardwareDirectory => profilePath + ".hardware";
    private RegisterKeys KeysProfile => info?.Keys ?? new("Q", "L", "M", "S", true);
    private string PendingPath => profilePath + ".pending.json";
    private FileStream? lease;
    private StoreTerminalProfile? profile;
    private PendingStoreCheckout? pending;
    private HomeTerminalClient? client;
    private StoreConnectionInfo? info;
    private StoreReceipt? lastReceipt;
    private SaleLine[] lastLines = [];
    private Sale sale = new();
    private Guid saleId = Guid.NewGuid();
    private Guid? ticketStoreId;
    private string connectedUrl = "";
    private CancellationTokenSource? live;
    private bool livePending;
    private Task hardwareCompletion = Task.CompletedTask;
    internal Task HardwareCompletion => hardwareCompletion;
    private bool working;
    private bool backgroundRefresh;
    private bool scanning;
    private bool heartbeatWorking;
    private bool disposed;
    private bool profileFailed;

    private bool Ready => client is not null && info?.Role == "Store Terminal" && !profileFailed;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<bool>? ConfirmClose { get; set; }

    public StoreTerminalForm(RegisterForm register, string? profilePath = null, bool station = false)
    {
        this.register = register;
        Active = station;
        this.profilePath = profilePath ?? StoreTerminalProfile.DefaultPath;
        Text = "LAN Connect"; ClientSize = new Size(680, 400); StartPosition = FormStartPosition.CenterScreen;
        BackColor = PosView.Canvas; feedback.MaximumSize = new Size(620, 0);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(this.profilePath))!);
            lease = new FileStream(this.profilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var restored = TerminalRecovery.Read<PendingStoreCheckout>(PendingPath);
            if (restored is not null &&
                (restored.StoreId == Guid.Empty || restored.Quote is not { Lines.Length: > 0 } quote ||
                 quote.Id == Guid.Empty || quote.SaleId == Guid.Empty || restored.Commit is null ||
                 quote.Lines.Any(line => line?.Product is null || line.Quantity is 0 or < -100 or > 100)))
                throw new InvalidDataException("The pending checkout is incomplete. Keep the file for recovery.");
            pending = restored;
            hardware = TerminalRecovery.Read<HardwareSettings>(this.profilePath + ".hardware.json") ?? new();
            profile = TerminalRecovery.Read<StoreTerminalProfile>(this.profilePath) ?? new(pending?.Quote.TerminalId ?? Guid.NewGuid(), Environment.MachineName);
            if(profile.Id == Guid.Empty || pending is not null && (pending.Quote.TerminalId != profile.Id || pending.Commit.TerminalId != profile.Id || pending.Quote.Id != pending.Commit.QuoteId))
                throw new InvalidDataException("Terminal recovery details do not match this station. Keep the files for recovery.");
            terminalName.Text = profile.Name;
            Active |= profile.UseLan;
            url.Text = profile.Address ?? "";
            TerminalRecovery.Write(this.profilePath, profile);
            if(pending is not null)
            { Active = true; sale = Sale.FromLines(pending.Quote.Lines, pending.Quote.TaxExempt); saleId = pending.Quote.SaleId; ticketStoreId = pending.StoreId; url.Text = pending.StoreUrl; feedback.Text = "Unconfirmed checkout restored. Connect to the original store, then Retry Confirmation. Do not take payment again."; }
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException)
        { pending = null; Active = true; profileFailed = true; feedback.Text = "This terminal is already open or its recovery files cannot be read. " + error.Message; }

        var paste = PosView.Button("Paste Store Pairing", size: 11);
        paste.Click += (_, _) => { try { TerminalPairing.Paste(Clipboard.GetText(), true, url, pin, key); } catch(ArgumentException error) { feedback.Text = error.Message; } };
        var connect = PosView.Button("Connect to Host", true, 11);
        connect.Click += async (_, _) =>
        {
            await RunAsync(ConnectAsync);
            if (Ready) { Hide(); register.PostIfOpen(register.ReturnToScanner); }
        };
        var disconnect = PosView.Button("Disconnect", size: 11);
        disconnect.Click += async (_, _) =>
        {
            if (working || sale.Lines.Count > 0 || pending is not null) { feedback.Text = "Finish the current sale before disconnecting."; return; }
            if (profile is null || profileFailed) return;
            try
            {
                var updated = profile with { UseLan = false };
                TerminalRecovery.Write(this.profilePath, updated);
                profile = updated;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { feedback.Text = error.Message; return; }
            await DisconnectAsync();
            Active = station;
            Render();
            Hide();
        };
        var layout = HomeTerminalView.Layout();
        HomeTerminalView.Row(layout, HomeTerminalView.Fields(("Terminal name", terminalName), ("Store address", url),
            ("Certificate SHA256", pin), ("Store checkout key", key)));
        HomeTerminalView.Row(layout, HomeTerminalView.Actions(connection, paste, connect, disconnect));
        var prices = PosView.Button("Refresh prices", size: 10);
        prices.Click += async (_, _) => await RunAsync(RefreshPricesAsync);
        var receipt = PosView.Button("Last receipt", size: 10);
        receipt.Click += (_, _) => ShowReceipt();
        HomeTerminalView.Row(layout, HomeTerminalView.Actions(prices, receipt));
        HomeTerminalView.Row(layout, feedback, fill: true);
        Controls.Add(layout);
        feedback.TextChanged += (_, _) => register.SyncLanStatus();
        connection.ForeColorChanged += (_, _) => register.SyncLanStatus();
        connection.TextChanged += (_, _) => register.SyncLanStatus();
        pulse.Tick += async (_, _) =>
        {
            if(!Ready || heartbeatWorking) return;
            heartbeatWorking = true;
            try { await HeartbeatAsync(); if(!IsDisposed && Ready && !working) { connection.Text = "● Connected"; connection.ForeColor = Color.DarkGreen; } }
            catch(Exception error) when(error is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException)
            { if(!IsDisposed && !working) { connection.Text = "● Check connection"; connection.ForeColor = PosView.Error; feedback.Text = error.Message; } }
            finally { heartbeatWorking = false; }
        };
        pulse.Start(); Render();

    }

    internal void Scan(string code)
    {
        if (!CanScan) return;
        if (scans.Count >= 100) { feedback.Text = "Wait for queued scans to finish."; return; }
        scans.Enqueue((code, CaseSale));
        CaseSale = false;
        if (!working) _ = RunAsync(DrainScansAsync);
    }

    internal bool CanCommand(string name) => Ready && !working && (pending is null || name == "Checkout") && TypedAction(name) is not null;

    internal void Command(string name)
    {
        if (!Ready) { feedback.Text = "Open LAN Connect to connect to the store."; return; }
        if (pending is not null && name != "Checkout") { feedback.Text = "Press Checkout to retry confirmation."; return; }
        if (TypedAction(name) is Func<Task> action) _ = RunAsync(action);
        else feedback.Text = "This action requires the host register.";
    }

    private async Task ConnectAsync()
    {
        if (Ready || register.HasLocalTicket) throw new InvalidOperationException("Finish the sale and disconnect before changing stores.");
        if(profile is null || profileFailed) throw new InvalidOperationException("This station's recovery files must be available before connecting.");
        if(string.IsNullOrWhiteSpace(terminalName.Text) || terminalName.Text.Any(char.IsControl)) throw new ArgumentException("Enter a terminal name.");
        string address = url.Text.Trim();
        var next = new HomeTerminalClient(address, key.Text, pin.Text);
        try
        {
            var connected = await next.ConnectionInfoAsync(closing.Token);
            if(connected.Role != "Store Terminal" || !connected.StoreCheckoutEnabled) throw new InvalidOperationException("Use Copy Store Pairing from Host Terminal with Allow Store Checkout enabled.");
            CheckTicketStore(connected.StoreId);
            connected = await next.HeartbeatAsync(new(profile.Id, terminalName.Text.Trim()), closing.Token);
            CheckTicketStore(connected.StoreId);
            var updated = profile with { Name = terminalName.Text.Trim(), UseLan = true, Address = new Uri(address).AbsoluteUri };
            TerminalRecovery.Write(profilePath, updated);
            profile = updated;
            client?.Dispose(); client = next;
            StartLive(next); next = null!; info = connected; connectedUrl = updated.Address;
            ticketStoreId = connected.StoreId;
            Active = true;
            feedback.Text = pending is null ? "Connected. Ready to scan." : "Connected. Retry Confirmation without taking payment again.";
        }
        finally { next?.Dispose(); }
    }

    private void CheckTicketStore(Guid storeId)
    {
        // A disconnected unpaid ticket has no payment recovery file, but still
        // belongs to the store whose catalog supplied its items.
        if ((pending is not null || sale.Lines.Count > 0) &&
            (pending?.StoreId ?? ticketStoreId) != storeId)
            throw new InvalidOperationException("This sale belongs to a different store. Reconnect to its original Host Terminal to finish or void it.");
    }

    private void StartLive(HomeTerminalClient source)
    {
        live?.Cancel();live?.Dispose();live=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        _=source.WatchChangesAsync(revision=> { register.PostIfOpen(()=>
        { if(IsDisposed||!ReferenceEquals(source,client))return;if(working||pending is not null)livePending=true;else _=RunAsync(RefreshLiveAsync, quiet: true); }); },live.Token);
    }
    private async Task RefreshLiveAsync()
    { await HeartbeatAsync(); if(pending is null&&sale.Lines.Count>0)await RefreshPricesAsync(); }

    private async Task HeartbeatAsync()
    {
        var source = client!;
        var current = await source.HeartbeatAsync(new(profile!.Id, profile.Name), closing.Token);
        if(IsDisposed || !ReferenceEquals(source, client)) return;
        CheckTicketStore(current.StoreId);
        info = current;
        ticketStoreId = current.StoreId;
    }

    private async Task DrainScansAsync()
    {
        scanning = true; RenderEnabled();
        try
        {
            var failures = new List<string>();
            while(scans.TryDequeue(out var scan))
            {
                try
                {
                    Product product;
                    try { product = await client!.StoreProductAsync(scan.Code, closing.Token); }
                    catch(HttpRequestException error) when(error.StatusCode == System.Net.HttpStatusCode.NotFound && scan.Code.Any(char.IsLetter))
                    { await LookupAsync(scan.Code); continue; }
                    if(scan.Case && !product.HasCasePrice) throw new InvalidOperationException("This item has no case price.");
                    int row = sale.Add(product, scan.Case); Render(row); feedback.Text = product.Description;
                }
                catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException)
                {
                    failures.Add($"{scan.Code}: {error.Message}");
                }
            }
            if (failures.Count > 0)
                feedback.Text = "Not added — review and rescan: " + string.Join("; ", failures);
        }
        finally { scanning = false; RenderEnabled(); }
    }

    private async Task RefreshPricesAsync()
    {
        RequireEditable();
        await HeartbeatAsync();
        var products = new Dictionary<string, Product>();
        foreach(string code in sale.Lines.Select(line => (line.Product.ScannedBarcode ?? line.Product.Barcode)).Distinct()) products[code] = await client!.StoreProductAsync(code, closing.Token);
        sale = Sale.FromLines(sale.Lines.Select(line => line with { Product = products[(line.Product.ScannedBarcode ?? line.Product.Barcode)], PriceOverride = null }), sale.TaxExempt);
        feedback.Text = "Current store prices loaded. Review the total.";
    }
    private Task LookupAsync() => LookupAsync("");
    private async Task LookupAsync(string search)
    {
        RequireEditable();
        using var window = new StoreLookupForm(client!, search);
        if(window.ShowDialog(register) == DialogResult.OK && window.SelectedProduct is Product product)
        { product = await client!.StoreProductAsync(product.Barcode, closing.Token); sale.Add(product, CaseSale && product.HasCasePrice); feedback.Text = product.Description; }
        await Task.CompletedTask;
    }
    private Task QuantityAsync()
    {
        RequireEditable(); int row = SelectedRow();
        using var window = new NumberEntryForm("Quantity", "Selling packs", sale.Lines[row].Quantity, -100, 100, 0, value => value.ToString("0"));
        if(window.ShowDialog(register) == DialogResult.OK) sale.SetQuantity(row, (int)window.Value);
        return Task.CompletedTask;
    }
    private Task RefundAsync() { RequireEditable(); sale.RefundLine(SelectedRow()); return Task.CompletedTask; }
    private Task DeleteAsync()
    {
        RequireEditable(); int row = SelectedRow();
        if(Ask("Delete the selected sale line?", "Delete Line")) sale.Delete(row);
        return Task.CompletedTask;
    }
    private Task VoidAsync()
    { RequireEditable(); if(sale.Lines.Count > 0 && Ask("Void this unpaid sale?", "Void Sale")) { sale.Clear(); saleId = Guid.NewGuid(); } return Task.CompletedTask; }

    private async Task CheckoutAsync()
    {
        if(!Ready) throw new InvalidOperationException("Connect to Host Terminal first.");
        if(scans.Count > 0) await DrainScansAsync();
        StoreQuote quote = pending?.Quote ?? await client!.QuoteAsync(new(profile!.Id, saleId,
            sale.Lines.Select(line => new StoreLine((line.Product.ScannedBarcode ?? line.Product.Barcode), line.IsCase, line.Quantity, line.DiscountRate, line.TaxExempt)).ToArray(), sale.GetTotals(info!.Taxes ?? new(info.TaxRate)), sale.TaxExempt), closing.Token);
        using var payment = new StorePaymentForm(quote, pending?.Commit, CommitAsync, CancelAsync);
        payment.ShowDialog(register);
        if(payment.Receipt is StoreReceipt receipt)
        {
            lastReceipt = receipt; lastLines = quote.Lines.Select(line => line with { TaxExempt = line.TaxExempt || quote.TaxExempt }).ToArray();
            hardwareCompletion = CompleteHardwareAsync(receipt, quote.Lines.Select(line => line with { TaxExempt = line.TaxExempt || quote.TaxExempt }).ToArray());
            sale.Clear(); saleId = Guid.NewGuid();
            register.LanChange(receipt.Change);
            feedback.Text = "Recorded at the store. Ready for the next sale.";
        }
        else if(pending is not null) feedback.Text = "Checkout unconfirmed. Use Retry Confirmation. Do not take payment again.";

        async Task<StoreReceipt> CommitAsync(StoreCommit request)
        {
            if(pending is not null && pending.Commit != request) throw new InvalidOperationException("Confirm the original payment first.");
            if(pending is null)
            {
                var recover = new PendingStoreCheckout(info!.StoreId, connectedUrl, quote, request);
                pending = recover;
            }
            try { TerminalRecovery.Write(PendingPath, pending); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            { throw new IOException("Recovery could not be saved; the payment record was not sent. Restore local storage access and retry.", error); }
            StoreReceipt receipt = await client!.CommitAsync(request, closing.Token);
            File.Delete(PendingPath); pending = null;
            return receipt;
        }
        async Task<StoreReceipt?> CancelAsync()
        {
            var result = await client!.CancelCheckoutAsync(new(profile!.Id, quote.Id), closing.Token);
            File.Delete(PendingPath); pending = null;
            return result.Receipt;
        }
    }

    private async Task RunAsync(Func<Task> action, bool quiet = false)
    {
        if(working || IsDisposed) return;
        working = true; backgroundRefresh=quiet; if(!quiet) { connection.Text = "● Checking…"; connection.ForeColor = Color.DarkGoldenrod; } RenderEnabled();
        string previousFeedback = feedback.Text;
        try { await action(); if(quiet && !IsDisposed) feedback.Text = previousFeedback; if(!IsDisposed && Ready) { connection.Text = "● Connected"; connection.ForeColor = Color.DarkGreen; } }
        catch(Exception error) when(error is HttpRequestException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or OperationCanceledException or JsonException)
        {
            if(!IsDisposed) { connection.Text = "● Check connection"; connection.ForeColor = PosView.Error; feedback.Text = error.Message; }
        }
        finally
        {
            working = false; backgroundRefresh=false;
            if(!IsDisposed&&livePending&&Ready&&pending is null) { livePending=false; await RunAsync(RefreshLiveAsync, quiet: true); }
            if(!IsDisposed) { Render(); if(scans.Count > 0 && Ready && pending is null) await RunAsync(DrainScansAsync); }
        }
    }
    private void Render(int selected = -1)
    {
        register.SyncLan(selected);
    }
    private void RenderEnabled() => register.SyncLanStatus();
    private int SelectedRow() => register.SelectedLanRow;
    private void RequireEditable() { if(!Ready || pending is not null) throw new InvalidOperationException("Connect and confirm any pending checkout before changing this sale."); }
    private static bool Ask(string text, string title) => MessageBox.Show(text, title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) == DialogResult.Yes;
    private void ShowReceipt()
    {
        if(lastReceipt is null) return;
        using var receipt = new SaleReceiptForm(StoreReceiptText(lastReceipt, lastLines), hardware, HardwareDirectory); receipt.ShowDialog(register);
    }
    private static string StoreReceiptText(StoreReceipt receipt, SaleLine[] lines)
    {
        var text = new StringBuilder().AppendLine("kPOS RECEIPT").AppendLine(receipt.Terminal).AppendLine(receipt.RecordedAt.ToString("yyyy-MM-dd HH:mm:ss"));
        foreach(var line in lines) text.AppendLine($"{line.Quantity} x {line.Product.Description} {line.Product.Size} {(line.IsCase ? "CASE" : "")}  {Sale.Money(line.Extended)}" +
            (line.Quantity < 0 ? " RETURN" : "") + (line.TaxExempt ? " TAX VOID" : ""));
        if(receipt.Totals.TaxDetails is TaxBreakdown detail) foreach(var row in detail.Rows()) text.AppendLine($"{row.Name} ({Sale.Rate(row.Rate)}) {Sale.Money(row.Amount)}");
        return text.AppendLine($"Sales tax {Sale.Money(receipt.Totals.Tax)}").AppendLine($"Total {Sale.Money(receipt.Totals.Total)}")
            .AppendLine($"{receipt.Payment.Method} {Sale.Money(receipt.Payment.Received)}").AppendLine($"Change {Sale.Money(receipt.Change)}")
            .AppendLine(receipt.SaleId.ToString("N")).ToString();
    }
    private async Task CompleteHardwareAsync(StoreReceipt receipt, SaleLine[] lines)
    {
        try { await ReceiptHardware.AfterSaleAsync(hardware, HardwareDirectory, receipt.SaleId, StoreReceiptText(receipt, lines), receipt.Payment.Method); }
        catch(Exception error) when(error is not OutOfMemoryException) { if(!IsDisposed) feedback.Text = "Payment saved. Hardware request failed: " + error.Message; }
    }
    private Task ToggleTaxAsync(bool selected)
    { RequireEditable(); if(selected) sale.ToggleLineTax(SelectedRow()); else sale.TaxExempt = !sale.TaxExempt; return Task.CompletedTask; }
    private Task DiscountAsync()
    {
        RequireEditable(); int row = SelectedRow();
        using var window = new NumberEntryForm("Discount", "Discount (%)", sale.Lines[row].DiscountRate, 0, 100, 2, _ => "");
        if(window.ShowDialog(register) == DialogResult.OK) sale.SetDiscount(row, window.Value); return Task.CompletedTask;
    }
    private Task CaseAsync() { RequireEditable(); CaseSale = !CaseSale; return Task.CompletedTask; }
    private Task ShowHardwareAsync() { ShowHardwareSettings(); return Task.CompletedTask; }
    private void ShowHardwareSettings()
    {
        using var window = new PosForm { Text = "This Terminal — Printer / Drawer", ClientSize = new Size(690, 610), ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent };
        var panel = new HardwareSettingsPanel(hardware, HardwareDirectory);
        var save = PosView.Button("Save", true, 11); var cancel = PosView.Button("Cancel", size: 11); cancel.DialogResult = DialogResult.Cancel;
        var footer = HomeTerminalView.Actions(save, cancel); footer.Dock = DockStyle.Bottom;
        window.Controls.Add(PosView.Scroll(panel)); window.Controls.Add(footer); window.CancelButton = cancel; window.AcceptButton = save;
        save.Click += (_, _) =>
        {
            try { panel.Value.Validate(); TerminalRecovery.Write(profilePath + ".hardware.json", panel.Value); hardware = panel.Value; window.DialogResult = DialogResult.OK; }
            catch(Exception error) when(error is ArgumentException or IOException or UnauthorizedAccessException) { MessageBox.Show(window, error.Message, "Printer Settings"); }
        };
        window.ShowDialog(register);
    }
    private async Task DrawerAsync()
    {
        try { string result = await ReceiptHardware.SendAsync(hardware, HardwareDirectory, null, true, "Manual drawer opening"); if(!IsDisposed) feedback.Text = result; }
        catch(Exception error) when(error is not OutOfMemoryException) { if(!IsDisposed) feedback.Text = "Drawer request failed: " + error.Message; }
    }
    private Task TransactionsAsync()
    {
        if(!Ready) throw new InvalidOperationException("Connect to the store first.");
        var source = client!;
        using var window = new TransactionsForm(info!.BusinessDate, day => source.FullReportAsync(RecordReport.Sales, day, token: closing.Token),
            async row => SaleReceiptForm.Format(row, await source.FullReportAsync(RecordReport.SaleLines,
                DateOnly.Parse((string)row["Business date"], CultureInfo.InvariantCulture), (string)row["Sale ID"], closing.Token)), hardware, HardwareDirectory);
        window.ShowDialog(register); return Task.CompletedTask;
    }
    private async Task CatalogAsync()
    {
        var catalog = await client!.CatalogAsync(closing.Token);
        using var window = new ProductListForm(client, catalog, info!.BusinessDate, closing.Token);
        window.ShowDialog(register);
    }

    private Task RecordsAsync()
    {
        using var window = new RecordsForm(client!, info!.BusinessDate, closing.Token);
        window.ShowDialog(register);
        return Task.CompletedTask;
    }

    private Func<Task>? TypedAction(string action) => action switch
    {
        "Reports" => RecordsAsync, "Catalog" => CatalogAsync, "Refund" => RefundAsync, "Quantity" => QuantityAsync, "Receipts" => TransactionsAsync, "Open drawer" => DrawerAsync,
        "Tax exempt sale" => () => ToggleTaxAsync(false), "Tax exempt line" => () => ToggleTaxAsync(true), "Item lookup" => LookupAsync,
        "Checkout" => CheckoutAsync, "Discount" => DiscountAsync, "Case sale" => CaseAsync, "Delete line" => DeleteAsync,
        "Void sale" => VoidAsync, "Settings" => ShowHardwareAsync, _ => null
    };
    private async Task DisconnectAsync()
    {
        live?.Cancel();
        var leaving = client; client = null; info = null; scans.Clear(); connection.Text = "● Off"; connection.ForeColor = PosView.Muted; feedback.Text = "Disconnected. The current sale stays here.";
        if(leaving is not null)
        { try { await leaving.LeaveAsync(new(profile!.Id, profile.Name)); } catch(Exception error) when(error is HttpRequestException or OperationCanceledException or IOException) { } finally { leaving.Dispose(); } }
    }
    internal bool CanExit()
    {
        if (working && !backgroundRefresh) { feedback.Text = "Wait for the store request to finish before closing."; return false; }
        if (pending is not null && !File.Exists(PendingPath))
        {
            try { TerminalRecovery.Write(PendingPath, pending); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { feedback.Text = error.Message; return false; }
        }
        return sale.Lines.Count == 0 || (ConfirmClose?.Invoke() ?? Ask(pending is null ? "Discard the unpaid sale?" :
            "Close and keep the unconfirmed payment for recovery?", "Close register"));
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing)
    { if(disposing && !disposed) { disposed = true; pulse.Dispose(); live?.Cancel();live?.Dispose(); closing.Cancel(); client?.Dispose(); closing.Dispose(); lease?.Dispose(); } base.Dispose(disposing); }
}

internal sealed class StoreLookupForm : PosForm
{
    private readonly DataGridView grid = HomeTerminalView.Grid();
    private readonly TextBox search = new() { Width = 310, MaxLength = 100, PlaceholderText = "Item, barcode or code" };
    private readonly Label status = PosView.Label("Search current store inventory.", 11);
    private int page;
    private bool loading;
    private bool reloadPending;
    private readonly CancellationTokenSource lookupClosing = new();
    private bool lookupDisposed;
    protected override void Dispose(bool disposing) { if(disposing&&!lookupDisposed){lookupDisposed=true;lookupClosing.Cancel();lookupClosing.Dispose();} base.Dispose(disposing); }
    internal Product? SelectedProduct { get; private set; }
    internal StoreLookupForm(HomeTerminalClient client, string initialSearch = "")
    {
        Text = "Store Terminal — Item Lookup"; ClientSize = new Size(1400, 760); ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.ScrollBars = ScrollBars.Vertical;
        string sort = "";
        string? expanded = null;
        search.Text = initialSearch;
        var layout = HomeTerminalView.Layout();
        var find = PosView.Button("Search", size: 11);
        var previous = PosView.Button("Previous", size: 11);
        var next = PosView.Button("Next", size: 11);
        grid.ColumnHeaderMouseClick += async (_, e) =>
        {
            if (e.ColumnIndex < 0) return;
            sort = grid.Columns[e.ColumnIndex].Name;
            expanded = expanded == sort ? null : sort;
            page = 0;
            await LoadAsync();
        };
        find.Click += async (_, _) => { page = 0; await LoadAsync(); };
        previous.Click += async (_, _) => { page = Math.Max(0, page-1); await LoadAsync(); };
        next.Click += async (_, _) => { page++; await LoadAsync(); };
        var select = PosView.Button("Add to Sale", true, 11); select.Click += (_, _) => SelectItem();
        var close = PosView.Button("Close", size: 11); close.DialogResult = DialogResult.Cancel;
        HomeTerminalView.Row(layout, PosView.FilterRow(search, find)); HomeTerminalView.Row(layout, grid, true);
        HomeTerminalView.Row(layout, HomeTerminalView.Actions(previous, next, select, close)); HomeTerminalView.Row(layout, status);
        Controls.Add(layout); CancelButton = close;
        Shown += async (_, _) => await LoadAsync();
        _=client.WatchChangesAsync(revision=>this.PostIfOpen(()=>{if(loading)reloadPending=true;else _=LoadAsync(true);}),lookupClosing.Token);
        search.TextChanged += async (_, _) => { page = 0; await LoadAsync(); };
        search.KeyDown += (_, e) => { if(e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; find.PerformClick(); } };
        grid.CellDoubleClick += (_, e) => { if(e.RowIndex >= 0) SelectItem(); };
        async Task LoadAsync(bool preserve = false)
        {
            string? selected=(grid.CurrentRow?.DataBoundItem as HomeStock)?.Barcode; int offset=preserve?grid.HorizontalScrollingOffset:0; int first=grid.FirstDisplayedScrollingRowIndex;
            if(loading) { reloadPending = true; return; } loading = true;
            try
            {
                HomeSnapshot result = await client.OverviewAsync(search.Text.Trim(), page, lookupClosing.Token, sort: sort);
                if(IsDisposed) return;
                grid.DataSource = result.Items;
                grid.Enabled = true;
                foreach(DataGridViewColumn column in grid.Columns) column.Visible = column.Name is "Barcode" or "Brand" or "Description" or "OnHand" or "Size" or "UnitPrice" or "Supplier";
                if(grid.Columns["OnHand"] is DataGridViewColumn stock) { stock.DisplayIndex = 5; stock.HeaderText = "Qty"; stock.DefaultCellStyle.NullValue = "N/A"; }
                foreach(var (columnName, index, width) in new[] { ("Barcode",0,130), ("Brand",1,110), ("Description",2,200), ("Size",3,100), ("UnitPrice",4,105), ("OnHand",5,105), ("Supplier",6,160) })
                    if(grid.Columns[columnName] is DataGridViewColumn column) { column.DisplayIndex = index; column.MinimumWidth = 24; column.SortMode = DataGridViewColumnSortMode.Programmatic; column.FillWeight = (columnName == "Brand" ? 160 : width) * (columnName == expanded ? 1.65f : 1); column.HeaderText = columnName == "Supplier" ? "Vendor" : columnName == "UnitPrice" ? "Price" : column.HeaderText; }
                if (grid.Columns["Barcode"] is DataGridViewColumn barcode) barcode.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
                if(grid.Columns["Description"] is DataGridViewColumn name) { name.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; name.MinimumWidth = 30; }
                if(grid.Columns["UnitPrice"] is DataGridViewColumn price) price.DefaultCellStyle.Format = "C2";
                next.Enabled = (page+1)*100 < result.ItemCount; previous.Enabled = page > 0;
                if(preserve&&selected is not null)foreach(DataGridViewRow row in grid.Rows)if(((HomeStock)row.DataBoundItem!).Barcode==selected)grid.CurrentCell=row.Cells["Description"];
                grid.HorizontalScrollingOffset=offset; if(preserve&&first>=0&&grid.RowCount>0)grid.FirstDisplayedScrollingRowIndex=Math.Min(first,grid.RowCount-1);
                status.Text = $"Page {page+1} · {result.ItemCount} matching items";
            }
            catch(Exception error) when(error is HttpRequestException or IOException or OperationCanceledException) { if(!IsDisposed) { status.Text = error.Message; grid.Enabled = false; } }
            finally { loading = false; if(reloadPending&&!IsDisposed){reloadPending=false;await LoadAsync(true);} }
        }
        void SelectItem()
        {
            if(!grid.Enabled || grid.CurrentRow?.DataBoundItem is not HomeStock stock) return;
            SelectedProduct = new(stock.Code, stock.Barcode, stock.Description, stock.Size, stock.UnitPrice, stock.UnitsPerCase, stock.CasePrice, stock.Taxable);
            DialogResult = DialogResult.OK;
        }
    }
}
