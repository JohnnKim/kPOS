using System.Globalization;
using System.Text.Json;

namespace Kpos;

internal sealed record PurchasingSource(Guid StoreId, Func<Task<PurchasingSnapshot>> Load, Func<OrderQuantity[],Task> Draft,
    Func<PlacePurchaseRequest,Task> Place, Func<ReceivePurchaseRequest,Task> Receive, Func<Guid,Task> Cancel,
    Func<string,Task<StockSnapshot>> Stock, Func<RemoteStockChange[],Task> SaveStock, Func<VendorChange,Task> SaveVendor,
    Func<string,long,Task> AssignVendor, Func<PurchaseVisibility, Task>? Hide = null)
{
    internal static PurchasingSource Local(RegisterData data) => new(data.StoreIdentity(), () => Task.FromResult(data.ReadPurchasing()),
        lines => { data.SaveDraftChecked(lines); return Task.CompletedTask; }, request => { data.PlacePurchase(request); return Task.CompletedTask; },
        request => { data.ReceivePurchase(request); return Task.CompletedTask; }, id => { data.CancelPurchase(id); return Task.CompletedTask; },
        barcode => Task.FromResult(data.StockSnapshot(barcode)), request => { data.SetStockBatchChecked(request); return Task.CompletedTask; },
        request => { data.SaveDistributor(request.Id, request.Details); return Task.CompletedTask; }, (barcode,id) => { data.AssignDistributor(barcode,id); return Task.CompletedTask; },
        change => { data.HidePurchase(change.Id, change.Hidden); return Task.CompletedTask; });
    internal static PurchasingSource Remote(HomeTerminalClient client, Guid id, CancellationToken token) => new(id,
        () => client.PurchasingAsync(token), async lines => { await client.DraftAsync(lines,token); }, async request => { await client.PlaceAsync(request,token); },
        async request => { await client.ReceiveAsync(request,token); }, async order => { await client.CancelPurchaseAsync(order,token); },
        barcode => client.StockEntryAsync(barcode,token), async request => { await client.StockBatchAsync(request,token); },
        async request => { await client.VendorAsync(request,token); }, async (barcode,vendor) => { await client.AssignVendorAsync(new(barcode,vendor),token); },
        async change => { await client.HidePurchaseAsync(change, token); });
}
internal sealed record PurchasingPending(PlacePurchaseRequest? Place = null, ReceivePurchaseRequest? Receive = null);

internal sealed class PurchasingForm : PosForm
{
    protected override bool ScrollWholeWindow => false;
    private readonly PurchasingSource source;
    private readonly bool receivingOnly;
    private PurchasingSnapshot? snapshot;
    private readonly DataGridView items = HomeTerminalView.Grid(), orders = HomeTerminalView.Grid(), lines = HomeTerminalView.Grid();
    private readonly TextBox search = new() { Width = 240, PlaceholderText = "Find an item" };
    private readonly ComboBox vendor = new() { Width = 210, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox vendorOnly=new(){Text="This vendor only",AutoSize=true,Checked=true};
    private bool rendering;
    private PurchasingRow[] visibleItems = [];
    private readonly ComboBox period = new() { Width = 125, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown quantity = new() { Minimum = 0, Maximum = RegisterData.MaximumOrderUnits, Width = 100, AccessibleName = "Order quantity" };
    private readonly CheckBox cases = new() { Text = "Cases", AutoSize = true };
    private readonly CheckBox showHidden = new() { Text = "Show hidden orders", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button? hideOrder;
    private readonly Label status = PosView.Label("Loading purchasing…", 11);
    private readonly List<Button> commands = [];
    private readonly CancellationTokenSource closing = new();
    private readonly string recoveryPath;
    private FileStream? lease;
    private PurchasingPending? pending;
    private readonly string? recoveryError;
    private bool busy, reloadPending, disposed, backgroundRefresh;
    private Guid? selectedOrder;
    private string selectedBarcode = "";
    private long draftExpected;
    private PurchasingRow? CurrentItem => items.CurrentRow is { Index: >= 0 } row && row.Index < visibleItems.Length ? visibleItems[row.Index] : null;
    private SavedPurchaseOrder? CurrentOrder => snapshot?.Orders.FirstOrDefault(order => order.Id == selectedOrder);

    internal PurchasingForm(PurchasingSource source, RegisterData? local = null, HomeTerminalClient? remote = null, string? recoveryFile = null,
        bool receivingOnly = false)
    {
        this.source = source; this.receivingOnly = receivingOnly; Text = receivingOnly ? "Receive Order" : "Purchasing / Receiving"; ClientSize = new Size(1400, 820); MinimumSize = new Size(800,500); ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        recoveryPath = recoveryFile ?? DefaultRecoveryPath(source.StoreId);
        string root = Path.GetDirectoryName(Path.GetFullPath(recoveryPath))!;
        try
        {
            Directory.CreateDirectory(root);
            lease = new FileStream(recoveryPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            pending = TerminalRecovery.Read<PurchasingPending>(recoveryPath);
            if (pending is not null && (pending.Place is null) == (pending.Receive is null))
                throw new InvalidDataException("The recovery record must contain exactly one purchasing operation.");
            if (pending?.Place is PlacePurchaseRequest place &&
                (place.Id == Guid.Empty || place.SupplierId <= 0 || string.IsNullOrWhiteSpace(place.Number) || place.Number.Length > 64 || place.Notes is null || place.Notes.Length > 2000 || place.Lines is null) ||
                pending?.Receive is ReceivePurchaseRequest receive &&
                (receive.Id == Guid.Empty || receive.OrderId == Guid.Empty || receive.Lines is null))
                throw new InvalidDataException("The purchasing recovery request is incomplete.");
            if (pending is not null)
                RegisterData.ValidateQuantities(pending.Place?.Lines ?? pending.Receive!.Lines, allowZero: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            recoveryError = "Purchasing is disabled. Close any other purchasing window. If recovery cannot be read, keep the file for recovery and reopen after it is repaired. " + error.Message;
            status.Text = recoveryError;
        }
        var tabs = new TabControl { Dock = DockStyle.Fill };
        period.Items.AddRange(["Last 7 days", "Last 30 days"]);
        period.SelectedIndex = 0;
        var worksheet = HomeTerminalView.Layout();
        if (!receivingOnly)
        {
            HomeTerminalView.Row(worksheet, PosView.FilterRow(vendor, vendorOnly, period, search));
            HomeTerminalView.Row(worksheet, HomeTerminalView.Actions(PosView.Label("Order qty",11), quantity, cases,
                Action("Save Draft", SaveDraftAsync), Action("Assign Vendor", AssignAsync), Action("Stock Count / Delivery", StockAsync)));
            HomeTerminalView.Row(worksheet, items, true);
            HomeTerminalView.Row(worksheet, HomeTerminalView.Actions(Action("Place Vendor Draft", PlaceAsync, true), Action("New Vendor", () => VendorAsync(false)), Action("Edit Vendor", () => VendorAsync(true)), Action("Retry Unconfirmed", RetryAsync)));
        }
        var history = HomeTerminalView.Layout();
        if (source.Hide is not null)
        {
            hideOrder = Action("Hide Order", ToggleHiddenAsync);
            HomeTerminalView.Row(history, HomeTerminalView.Actions(showHidden, hideOrder));
            showHidden.CheckedChanged += (_, _) => RenderOrders();
        }
        HomeTerminalView.Row(history, PosView.Label("Purchase orders", 12, FontStyle.Bold));
        HomeTerminalView.Row(history, orders, true);
        HomeTerminalView.Row(history, PosView.Label("Items in the selected order", 12, FontStyle.Bold));
        HomeTerminalView.Row(history, lines, true);
        HomeTerminalView.Row(history, HomeTerminalView.Actions(Action("Receive from image", ReceiveImageAsync, true), Action("Receive Selected Line", ReceiveLineAsync), Action("Receive Remaining", ReceiveAllAsync),
            Action("Cancel Remaining", CancelAsync), Action("Export HTML", () => ExportAsync(false)), Action("Export CSV", () => ExportAsync(true)), Action("Print Preview", PreviewAsync)));
        if (receivingOnly)
        {
            HomeTerminalView.Row(history, HomeTerminalView.Actions(Action("Retry Unconfirmed", RetryAsync)));
            worksheet.Dispose();
            tabs.Dispose();
        }
        else
            foreach(var pair in new[] { ("Order Worksheet",worksheet), ("Purchase Orders / Receiving",history) }) { var page = new TabPage(pair.Item1); page.Controls.Add(pair.Item2); tabs.TabPages.Add(page); }
        var close = PosView.Button("Close",size:11); close.DialogResult = DialogResult.Cancel; CancelButton=close;
        var layout = HomeTerminalView.Layout(); HomeTerminalView.Row(layout,PosView.Label(Text,24,FontStyle.Bold));
        HomeTerminalView.Row(layout,receivingOnly ? history : tabs,true); HomeTerminalView.Row(layout,HomeTerminalView.Actions(Action("Refresh",LoadAsync),close)); HomeTerminalView.Row(layout,status); Controls.Add(layout);
        foreach(var grid in new[] { items,orders,lines }) { PosView.Grid(grid,11,36); grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None; }
        foreach (var grid in new[] { orders, lines })
        {
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.MinimumSize = new Size(0, 135);
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders;
            grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            bool queued = false;
            void QueueFit()
            {
                if (queued || !grid.IsHandleCreated || grid.IsDisposed) return;
                queued = true;
                grid.BeginInvoke(() =>
                {
                    queued = false;
                    if (grid.IsDisposed) return;
                    foreach (DataGridViewColumn column in grid.Columns)
                    {
                        if (!column.Visible) continue;
                        int minimum = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, true);
                        if (column.Name is "Barcode" or "Created" or "Cost" or "Ordered" or "Received" or "Remaining")
                        {
                            foreach (DataGridViewRow row in grid.Rows)
                            {
                                var cell = row.Cells[column.Index];
                                int text = TextRenderer.MeasureText(Convert.ToString(cell.FormattedValue), cell.InheritedStyle.Font).Width;
                                minimum = Math.Max(minimum, text + cell.InheritedStyle.Padding.Horizontal + 8);
                            }
                        }
                        column.MinimumWidth = Math.Max(minimum, column.Name is "Description" or "Vendor" ? 100 : 45);
                    }
                });
            }
            grid.DataBindingComplete += (_, _) => QueueFit();
            grid.FontChanged += (_, _) => QueueFit();
            grid.SizeChanged += (_, _) => QueueFit();
        }
        items.VirtualMode = true;
        items.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        foreach (var (name, weight) in new[] { ("Description", 190), ("Vendor code", 82), ("Size", 65),
            ("Sold", 48), ("Prior stock", 68), ("On hand", 62), ("On order", 62), ("Draft", 45),
            ("Unit cost", 68), ("Case cost", 75), ("Units/case", 70) })
            items.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = name, FillWeight = weight, MinimumWidth = 35 });
        items.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= (uint)visibleItems.Length) return;
            var row = visibleItems[e.RowIndex];
            var cost = row.Details.UnitCost;
            e.Value = items.Columns[e.ColumnIndex].Name switch
            {
                "Description" => row.Product.Description, "Vendor code" => row.Details.VendorCode, "Size" => row.Product.Size,
                "Sold" => period.SelectedIndex == 0 ? row.Activity.Sold7 : row.Activity.Sold30,
                "Prior stock" => (period.SelectedIndex == 0 ? row.Stock7DaysAgo : row.Stock30DaysAgo)?.ToString() ?? "N/A",
                "On hand" => row.OnHand?.ToString() ?? "N/A", "On order" => row.Activity.OnOrder, "Draft" => row.Draft,
                "Unit cost" => cost.HasValue ? Sale.Money(cost.Value) : "",
                "Case cost" => cost.HasValue && row.Product.UnitsPerCase > 0 ? Sale.Money(cost.Value * row.Product.UnitsPerCase) : "",
                "Units/case" => row.Product.UnitsPerCase, _ => null
            };
        };
        period.SelectedIndexChanged += (_, _) => items.Invalidate();
        search.TextChanged+=(_,_)=>RenderItems(); vendor.SelectedIndexChanged+=(_,_)=>{if(!rendering)RenderItems();};vendorOnly.CheckedChanged+=(_,_)=>RenderItems();
        items.SelectionChanged += (_, _) => { if (!rendering) LoadSelectedDraft(); };
        orders.SelectionChanged+=(_,_)=> { if(!rendering && orders.CurrentRow?.DataBoundItem is OrderDisplay row) { selectedOrder=row.Id; RenderLines(); } };
        Shown+=async(_,_)=>await RunAsync(LoadAsync);
        if(local is not null) _ = new LocalDataWatch(this,local,RequestReload);
        if(remote is not null) this.WatchRemoteChanges(remote, _ => RequestReload(), closing.Token);
        FormClosing+=(_,e)=> { if(busy&&!backgroundRefresh) { e.Cancel=true; status.Text="Wait for the current request to finish."; } };
    }
    private Button Action(string text,Func<Task> action,bool primary=false)
    { var button=PosView.Button(text,primary,11); button.Click+=async(_,_)=>await RunAsync(action); button.Enabled = recoveryError is null && lease is not null; commands.Add(button); return button; }
    private async Task RunAsync(Func<Task> action, bool quiet=false)
    {
        if(busy||IsDisposed)return;
        if(recoveryError is not null) { status.Text=recoveryError; return; }
        busy=true; backgroundRefresh=quiet;
        foreach (var button in commands) button.Enabled = false;
        status.Text = quiet ? "Refreshing purchase orders…" : "Working…";
        try { await action(); }
        catch(Exception error) when(error is not OutOfMemoryException) { if(!IsDisposed)status.Text=error.Message+(pending is null?"":" Retry Unconfirmed uses the same request; do not enter it again."); }
        finally
        {
            busy = backgroundRefresh = false;
            if (!IsDisposed && reloadPending)
            {
                reloadPending = false;
                await RunAsync(LoadAsync, quiet: true);
            }
            else if (!IsDisposed)
            {
                foreach (var button in commands) button.Enabled = lease is not null && recoveryError is null;
                if (status.Text == "Working…") status.Text = "Ready.";
            }
        }
    }
    private void RequestReload() { if(busy)reloadPending=true; else _=RunAsync(LoadAsync,quiet:true); }
    private async Task LoadAsync()
    {
        var result=await source.Load(); if(IsDisposed)return;
        snapshot=result;
        if (!receivingOnly)
        {
            long id=(vendor.SelectedItem as VendorOption)?.Id??0;
            rendering=true; vendor.Items.Clear(); vendor.Items.Add(new VendorOption(0,"All vendors")); foreach(var item in result.Vendors)vendor.Items.Add(new VendorOption(item.Id,item.Details.Name));
            vendor.SelectedIndex=0; for(int i=0;i<vendor.Items.Count;i++)if(((VendorOption)vendor.Items[i]!).Id==id)vendor.SelectedIndex=i;
            rendering=false; RenderItems();
        }
        RenderOrders();
        status.Text=pending is null?"Quantities are in selling units.":"Unconfirmed purchasing operation restored. Choose Retry Unconfirmed.";
    }

    private void RenderOrders()
    {
        if (snapshot is null) return;
        var visibleOrders = snapshot.Orders.Where(order => showHidden.Checked || !order.Hidden).ToArray();
        rendering = true;
        orders.DataSource=visibleOrders.Select(order=>new OrderDisplay(order.Id,order.Number,order.Supplier.Name,order.Created.ToString("yyyy-MM-dd HH:mm"),order.Hidden ? order.Status + " · Hidden" : order.Status,order.Lines.Sum(line=>line.Ordered),order.Lines.Sum(line=>line.Received),order.Cost)).ToArray();
        if(orders.Columns["Id"] is DataGridViewColumn hidden)hidden.Visible=false;
        foreach(var (name,width) in new[]{("Number",140),("Vendor",180),("Created",180),("Status",130),("Ordered",90),("Received",90),("Cost",110)})if(orders.Columns[name] is DataGridViewColumn column)column.FillWeight=width;
        if(orders.Columns["Cost"] is DataGridViewColumn costColumn){costColumn.HeaderText="Total Cost";costColumn.DefaultCellStyle.Format="C2";costColumn.DefaultCellStyle.NullValue="Not set";}
        selectedOrder=visibleOrders.FirstOrDefault(order=>order.Id==selectedOrder)?.Id??visibleOrders.FirstOrDefault()?.Id;
        if(selectedOrder is Guid saved)foreach(DataGridViewRow row in orders.Rows)if(((OrderDisplay)row.DataBoundItem!).Id==saved)orders.CurrentCell=row.Cells["Number"];
        rendering = false;
        RenderLines();
    }

    private async Task ToggleHiddenAsync()
    {
        CheckPending();
        if (CurrentOrder is not SavedPurchaseOrder order || source.Hide is null) return;
        await source.Hide(new(order.Id, !order.Hidden));
        await LoadAsync();
    }
    private void RenderItems()
    {
        if (snapshot is null) return;
        string selected = CurrentItem?.Product.Barcode ?? selectedBarcode;
        string query = search.Text.Trim();
        long vendorId = (vendor.SelectedItem as VendorOption)?.Id ?? 0;
        rendering = true;
        visibleItems = snapshot.Items.Where(item =>
            (!vendorOnly.Checked || vendorId == 0 || item.Details.SupplierId == vendorId) &&
            (query.Length == 0 || new[] { item.Product.Barcode, item.Product.Description, item.Details.VendorCode,
                item.Details.Brand, item.Details.Supplier }.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase)))).ToArray();
        items.RowCount = visibleItems.Length;
        int index = Array.FindIndex(visibleItems, item => item.Product.Barcode == selected);
        if (index >= 0 && items.IsHandleCreated) items.CurrentCell = items.Rows[index].Cells["Description"];
        items.Invalidate();
        rendering = false;
        LoadSelectedDraft();
    }

    private void LoadSelectedDraft(bool force = false)
    {
        if (CurrentItem is not PurchasingRow item || (!force && item.Product.Barcode == selectedBarcode)) return;
        selectedBarcode = item.Product.Barcode;
        draftExpected = item.Draft;
        int perCase = Math.Max(1, item.Product.UnitsPerCase);
        // A partial case must round-trip through the editor without losing units.
        cases.Checked = item.Details.Setup?.OrderCases == true && item.Draft % perCase == 0;
        quantity.Value = Math.Min(quantity.Maximum, cases.Checked ? item.Draft / perCase : item.Draft);
    }
    private void RenderLines()
    {
        if (hideOrder is not null) hideOrder.Text = CurrentOrder?.Hidden == true ? "Show Order" : "Hide Order";
        string? selected=lines.CurrentRow?.Cells["Barcode"]?.Value as string;int offset=lines.HorizontalScrollingOffset;
        lines.DataSource=CurrentOrder?.Lines.Select(line=>new {line.Product.Barcode,line.Product.Description,line.Product.Size,line.Ordered,line.Received,line.Remaining,Cost=line.UnitCost is decimal cost?Sale.Money(cost):"Not set",line.VendorCode}).ToArray();
        foreach(var (name,width) in new[]{("Barcode",145),("Description",240),("Size",100),("Ordered",90),("Received",90),("Remaining",100),("Cost",110),("VendorCode",130)})if(lines.Columns[name] is DataGridViewColumn column)column.FillWeight=width;
        if(lines.Columns["Cost"] is DataGridViewColumn unitCost)unitCost.HeaderText="Unit Cost";
        if(lines.Columns["VendorCode"] is DataGridViewColumn code)code.HeaderText="Vendor Code";
        if(selected is not null)foreach(DataGridViewRow row in lines.Rows)if((string)row.Cells["Barcode"].Value! == selected)lines.CurrentCell=row.Cells["Description"];
        if(lines.IsHandleCreated)lines.HorizontalScrollingOffset=offset;
    }
    private async Task SaveDraftAsync()
    {
        CheckPending(); var item=CurrentItem??throw new InvalidOperationException("Select an item.");
        long units=(long)quantity.Value*(cases.Checked?Math.Max(1,item.Product.UnitsPerCase):1);
        try
        {
            await source.Draft([new(item.Product.Barcode, units, draftExpected)]);
            if (selectedBarcode == item.Product.Barcode) draftExpected = units;
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict })
        {
            await LoadAsync();
            if (selectedBarcode == item.Product.Barcode) LoadSelectedDraft(force: true);
            throw;
        }
        await LoadAsync();
    }
    private async Task AssignAsync()
    { CheckPending(); var item=CurrentItem??throw new InvalidOperationException("Select an item."); long id=(vendor.SelectedItem as VendorOption)?.Id??0; if(id==0)throw new ArgumentException("Select a vendor first, then assign the selected item."); await source.AssignVendor(item.Product.Barcode,id); await LoadAsync(); }
    private async Task PlaceAsync()
    {
        CheckPending(); long id=(vendor.SelectedItem as VendorOption)?.Id??0; if(id==0)throw new ArgumentException("Choose the vendor whose draft you want to place.");
        var draft=snapshot!.Items.Where(item=>item.Draft>0&&item.Details.SupplierId==id).Select(item=>new OrderQuantity(item.Product.Barcode,item.Draft,item.Draft)).ToArray();
        if(draft.Length==0)throw new ArgumentException("Save draft quantities for this vendor first.");
        using var dialog=new TextFieldsForm("Place Purchase Order",("Order number","PO-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")),("Requested delivery (yyyy-MM-dd, optional)",""),("Notes",""));
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        DateOnly? due=string.IsNullOrWhiteSpace(dialog.Values[1])?null:DateOnly.ParseExact(dialog.Values[1],"yyyy-MM-dd",CultureInfo.InvariantCulture);
        pending=new(new(Guid.NewGuid(),id,dialog.Values[0],due,dialog.Values[2],draft, RequireAssignedDistributor: true)); await RetryAsync();
    }
    private async Task RetryAsync()
    {
        CheckRecovery();
        if(pending is null){status.Text="No unconfirmed operation.";return;}
        TerminalRecovery.Write(recoveryPath,pending);
        try
        {
            if(pending.Place is PlacePurchaseRequest place)await source.Place(place);
            else if(pending.Receive is ReceivePurchaseRequest receive)await source.Receive(receive);
        }
        catch(Exception error) when(IsDefiniteRejection(error))
        {
            // A definite rejection did not apply the command. Let the operator correct it.
            File.Delete(recoveryPath);pending=null;await LoadAsync();throw;
        }
        File.Delete(recoveryPath); pending=null; await LoadAsync();
    }

    internal static string DefaultRecoveryPath(Guid storeId) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "kPOS", $"purchasing-{storeId:N}.json");

    internal static bool IsDefiniteRejection(Exception error) => error is ArgumentException or InvalidOperationException or
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 } or
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict };
    private async Task ReceiveImageAsync()
    {
        CheckPending();
        var order = CurrentOrder ?? throw new ArgumentException("Select a purchase order.");
        if (!order.Lines.Any(l => l.Remaining > 0) || order.Status == "Cancelled")
            throw new ArgumentException("Select an open purchase order with outstanding units.");
        using var image = new OpenFileDialog { Title = "Select scanned invoice", Filter = "Invoice images|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff" };
        if (image.ShowDialog(this) != DialogResult.OK) return;
        string text = await CatalogImage.Read(image.FileName, closing.Token);
        var rows = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (rows.Length == 0) throw new ArgumentException("The scanner found no text in this image.");
        using var review = new InvoiceReviewForm(order, rows);
        if (review.ShowDialog(this) != DialogResult.OK) return;
        pending = new(Receive: new(Guid.NewGuid(), order.Id, review.Confirmed));
        await RetryAsync();
    }

    private async Task ReceiveLineAsync()
    {
        CheckPending(); var order=CurrentOrder??throw new ArgumentException("Select a purchase order."); string barcode=lines.CurrentRow?.Cells["Barcode"].Value as string??throw new ArgumentException("Select an order line.");
        var item=order.Lines.Single(line=>line.Product.Barcode==barcode); if(item.Remaining<=0)throw new ArgumentException("This line has already been received.");
        using var entry=new NumberEntryForm("Receive Item","Selling units received",item.Remaining,1,item.Remaining,0,_=>"");
        if(entry.ShowDialog(this)!=DialogResult.OK)return;
        pending=new(Receive:new(Guid.NewGuid(),order.Id,[new(barcode, (long)entry.Value, Expected: item.Received)])); await RetryAsync();
    }
    private async Task ReceiveAllAsync()
    {
        CheckPending(); var order=CurrentOrder??throw new ArgumentException("Select a purchase order."); var remaining=order.Lines.Where(line=>line.Remaining>0).Select(line=>new OrderQuantity(line.Product.Barcode, line.Remaining, Expected: line.Received)).ToArray();
        if(remaining.Length==0)throw new ArgumentException("Nothing remains to receive.");
        if(MessageBox.Show(this,"Receive all remaining items and add them to store inventory?","Receive Order",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1)!=DialogResult.Yes)return;
        pending=new(Receive:new(Guid.NewGuid(),order.Id,remaining)); await RetryAsync();
    }
    private async Task CancelAsync()
    { CheckPending(); var order=CurrentOrder??throw new ArgumentException("Select an order."); if(MessageBox.Show(this,"Cancel the outstanding items? Previously received stock will be kept.","Cancel Remaining",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button1)==DialogResult.Yes){await source.Cancel(order.Id);await LoadAsync();} }
    private async Task StockAsync()
    {
        CheckPending(); var item=CurrentItem??throw new ArgumentException("Select an item."); var stock=await source.Stock(item.Product.Barcode);
        using var dialog=new TextFieldsForm("Stock Count / Delivery",("Opening count today",stock.Opening?.ToString()??""),("Total received today",stock.Received?.ToString()??""));
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        var changes = new List<RemoteStockChange>();
        for(int index=0;index<2;index++)
        {
            long? before=index==0?stock.Opening:stock.Received;
            if(dialog.Values[index].Trim()==(before?.ToString()??""))continue;
            if(!long.TryParse(dialog.Values[index],out long value)||value<0)throw new ArgumentException("Enter nonnegative whole units; leave unchanged fields as they are.");
            changes.Add(new(stock.Barcode, value, before, index == 0 ? InventoryEntry.OpeningCount : InventoryEntry.Received, stock.Day));
        }
        if (changes.Count > 0) await source.SaveStock(changes.ToArray());
        await LoadAsync();
    }
    private async Task VendorAsync(bool edit)
    {
        CheckPending(); var selected=edit?snapshot?.Vendors.FirstOrDefault(item=>item.Id==(vendor.SelectedItem as VendorOption)?.Id):null;
        if(edit&&selected is null)throw new ArgumentException("Choose a vendor to edit.");var contact=selected?.Details??new OrderContact("");
        using var dialog=new TextFieldsForm(edit?"Edit Vendor":"New Vendor",("Vendor name",contact.Name),("Contact",contact.Contact),("Phone",contact.Phone),("Email",contact.Email),("Address",contact.Address),("Account",contact.Account));
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        if(string.IsNullOrWhiteSpace(dialog.Values[0]))throw new ArgumentException("Enter a vendor name.");
        await source.SaveVendor(new(selected?.Id,new(dialog.Values[0],dialog.Values[1],dialog.Values[2],dialog.Values[3],dialog.Values[4],dialog.Values[5]))); await LoadAsync();
    }
    private PurchaseOrder ExportOrder()
    { var order=CurrentOrder??throw new ArgumentException("Select an order."); return new(order.Number,DateOnly.FromDateTime(order.Created.DateTime),order.Due,order.Business,order.Supplier,order.Supplier.Account,order.Notes,order.Lines.Select(line=>new OrderItem(line.Product,0,null,null,line.Ordered)).ToArray(),order.Lines.ToDictionary(line=>line.Product.Barcode)); }
    private Task ExportAsync(bool csv)
    { var order=ExportOrder(); using var picker=new SaveFileDialog { Filter=csv?"CSV (*.csv)|*.csv":"HTML (*.html)|*.html",FileName=order.Number+(csv?".csv":".html") }; if(picker.ShowDialog(this)==DialogResult.OK)PurchaseOrderOutput.Write(picker.FileName,order,csv?OrderFileType.Csv:OrderFileType.Printable);return Task.CompletedTask; }
    private Task PreviewAsync() { using var preview=PurchaseOrderPrinting.Preview(ExportOrder());preview.ShowDialog(this);return Task.CompletedTask; }
    private void CheckRecovery()
    {
        if (recoveryError is not null) throw new InvalidOperationException(recoveryError);
        if (lease is null) throw new InvalidOperationException("Close the other purchasing window first.");
    }
    private void CheckPending() { CheckRecovery();if(pending is not null)throw new InvalidOperationException("Retry the unconfirmed operation first."); }
    protected override void Dispose(bool disposing) { if(disposing&&!disposed){disposed=true;closing.Cancel();closing.Dispose();lease?.Dispose();}base.Dispose(disposing); }
    private sealed record VendorOption(long Id,string Name) { public override string ToString()=>Name; }
    private sealed record OrderDisplay(Guid Id,string Number,string Vendor,string Created,string Status,long Ordered,long Received,decimal? Cost);
}

internal sealed class TextFieldsForm : PosForm
{
    private readonly TextBox[] fields;
    internal string[] Values=>fields.Select(input=>input.Text.Trim()).ToArray();
    internal TextFieldsForm(string title,params (string Name,string Value)[] values)
    {
        Text=title;ClientSize=new Size(660,Math.Max(260,values.Length*45+85));ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
        fields=values.Select(value=>new TextBox { Text=value.Value,MaxLength=2000,Dock=DockStyle.Fill,AccessibleName=value.Name }).ToArray();
        var body=HomeTerminalView.Layout(); HomeTerminalView.Row(body,HomeTerminalView.Fields(values.Select((value,index)=>(value.Name,(Control)fields[index])).ToArray()));
        var save=PosView.Button("Save",true,11);save.DialogResult=DialogResult.OK;var cancel=PosView.Button("Cancel",size:11);cancel.DialogResult=DialogResult.Cancel;
        HomeTerminalView.Row(body,HomeTerminalView.Actions(save,cancel));Controls.Add(body);AcceptButton=save;CancelButton=cancel;
    }
}
