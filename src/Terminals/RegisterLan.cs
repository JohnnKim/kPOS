namespace Kpos;

internal sealed partial class RegisterForm
{
    private readonly Label lanLight = PosView.Label("● LAN off", 10, FontStyle.Bold, Color.LightGray);
    private readonly Dictionary<Action, Button> registerButtons = [];
    private StoreTerminalForm? lan;
    internal bool HasLocalTicket => sale.Lines.Count > 0;
    internal int SelectedLanRow => ticket.CurrentRow?.Index ?? throw new InvalidOperationException("Select a sale line.");
    internal void LanChange(decimal change) => ShowLastChange(change);
    private void EnterScan() => SubmitScan(true);
    private void ScannerInput() => SubmitScan();
    private void SubmitFromScanner() => RunRegisterAction(ScannerInput);
    private void ToggleLineTax() => ToggleTax(true);
    private void ToggleSaleTax() => ToggleTax(false);

    internal void RestoreLan()
    {
        string path = Environment.GetEnvironmentVariable("KPOS_TERMINAL_PROFILE") ?? StoreTerminalProfile.DefaultPath;
        try
        {
            if (File.Exists(path + ".pending.json") || TerminalRecovery.Read<StoreTerminalProfile>(path)?.UseLan == true)
                ConfigureLan(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        { ConfigureLan(path); }
    }

    internal StoreTerminalForm ConfigureLan(string? path = null, bool station = false)
    {
        lan ??= new StoreTerminalForm(this, path, station);
        SyncLan();
        return lan;
    }

    internal void ReturnToScanner() { Activate(); FocusScanner(); }

    private void OpenLan()
    {
        if (HasLocalTicket) { status.Text = "Finish or void the sale before connecting."; return; }
        var dialog = ConfigureLan(Environment.GetEnvironmentVariable("KPOS_TERMINAL_PROFILE"));
        if (dialog.Visible) dialog.Activate();
        else dialog.ShowDialog(this);
    }

    internal void SyncLanStatus()
    {
        if (lan is null || IsDisposed || Disposing) return;
        bool hosting = OwnedForms.OfType<HomeHostForm>().Any(host => host.IsHosting);
        lanLight.Text = lan.Active ? lan.Indicator.Replace("● ", "● LAN ") : hosting ? "● LAN host" : "● LAN off";
        lanLight.ForeColor = (!lan.Active && hosting) || (lan.Active && lan.IndicatorColor == Color.DarkGreen) ? Color.LightGreen :
            lan.Active && lan.IndicatorColor == PosView.Error ? Color.LightSalmon : Color.LightGray;
        foreach (var (command, button) in registerButtons)
            button.Enabled = !lan.Active || lan.CanCommand(LanCommand(command));
        scanCode.Enabled = !lan.Active || lan.CanScan;
        if (lan.Active) status.Text = lan.Status;
    }

    internal void SyncLan(int row = -1)
    {
        if (lan is null || IsDisposed || Disposing) return;
        SyncLanStatus();
        var profile = lan.Active ? lan.Shortcuts : data.ReadRegisterKeys();
        if (!Equals(keys, profile)) { keys = profile; ApplyDisplaySettings(); }
        scanCode.DetectKeyboardScanner = profile.AutoScan;
        SetCaseSale(lan.Active && lan.CaseSale);
        RefreshTicket(row >= 0 ? row : ticket.CurrentRow?.Index ?? 0);
        if (!lan.Active) status.Text = "Ready to scan";
    }

    private bool RouteLanAction(Action action)
    {
        if (action == OpenLan || action == EnterScan || action == ScannerInput || action == Close ||
            action == FocusScanner || action == ViewRegisterHelp) return false;
        lan!.Command(LanCommand(action));
        return true;
    }

    private string LanCommand(Action action)
    {
        return action == FinishSale ? "Checkout" : action == EditLine || action == EditQuantity ? "Quantity" :
            action == LookupItem ? "Item lookup" : action == ArmCaseSale ? "Case sale" : action == ViewTransactions ? "Receipts" :
            action == OpenDrawer ? "Open drawer" : action == ToggleSaleTax ? "Tax exempt sale" : action == ToggleLineTax ? "Tax exempt line" :
            action == DiscountLine ? "Discount" : action == RefundLine ? "Refund" : action == DeleteLine ? "Delete line" :
            action == ViewProducts ? "Catalog" : action == ViewRecords ? "Reports" : action == VoidSale ? "Void sale" : action == ViewSettings ? "Settings" : "";
    }
}
