namespace Kpos;

internal sealed class CatalogConfirmationForm : PosForm
{
    private readonly CheckBox replace = new() { AutoSize = true, Text = "Delete all current data before importing" };
    internal bool ReplaceAll => replace.Checked;

    public CatalogConfirmationForm(DateOnly day)
    {
        Text = "Import catalog";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        BackColor = PosView.Canvas;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18), AutoScroll = true };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var confirmation = new TextBox { Dock = DockStyle.Top, AccessibleName = "Confirm deletion", Enabled = false };
        var instruction = PosView.Label("Type DELETE ALL DATA to confirm.", 11, FontStyle.Bold);
        instruction.Enabled = false;
        var cancel = PosView.Button("Cancel");
        var import = PosView.Button("Import", primary:true);
        cancel.DialogResult = DialogResult.Cancel;
        import.DialogResult = DialogResult.OK;
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Top };
        buttons.Controls.AddRange([cancel, import]);
        void Add(Control control)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.Margin = new Padding(0, 4, 0, 6);
            layout.Controls.Add(control, 0, layout.RowStyles.Count - 1);
        }
        Add(PosView.Label($"Import products and vendors with opening stock on {day:d}?", 11));
        Add(replace);
        Add(PosView.Label("This removes products, sales, closeouts, vendors, orders and history.", 11, color:PosView.Error));
        Add(instruction);
        Add(confirmation);
        Add(buttons);
        Controls.Add(layout);
        AcceptButton = import;
        CancelButton = cancel;
        replace.CheckedChanged += (_, _) =>
        {
            confirmation.Enabled = instruction.Enabled = ReplaceAll;
            confirmation.Clear();
            import.Enabled = !ReplaceAll;
            if (ReplaceAll) confirmation.Focus();
        };
        confirmation.TextChanged += (_, _) => import.Enabled = !ReplaceAll || confirmation.Text == "DELETE ALL DATA";
    }
}
