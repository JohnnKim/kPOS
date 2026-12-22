namespace Kpos;

internal class PosForm : Form
{
    private Panel? viewport;
    private Panel? canvas;
    private Size minimumCanvas;
    private bool updatingLayout;
    private bool prepared;
    private ProportionalLayout? proportional;

    protected virtual bool ScrollWholeWindow => true;

    public PosForm()
    {
        Icon = AppIcon.Value;
        HorizontalWheelRouter.Install();
        DoubleBuffered = true;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = PosView.Text(11);
    }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && this is not RegisterForm)
        {
            if (Modal)
                DialogResult = DialogResult.Cancel;
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static readonly Lazy<Icon> AppIcon = new(() =>
    {
        using Stream stream = typeof(PosForm).Assembly.GetManifestResourceStream("Kpos.AppIcon")!;
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    });

    protected override void SetVisibleCore(bool value)
    {
        if (value && !prepared)
            PrepareLayout();
        base.SetVisibleCore(value);
    }

    private void PrepareLayout()
    {
        if (prepared)
            return;
        prepared = true;

        foreach (var row in Descendants(this).OfType<FlowLayoutPanel>()
            .Where(row => row.FlowDirection is FlowDirection.LeftToRight or FlowDirection.RightToLeft))
        {
            foreach (Control child in row.Controls)
            {
                if (child.Dock != DockStyle.None) continue;
                child.Anchor = AnchorStyles.Left;
                int inset = Math.Max(child.Margin.Top, child.Margin.Bottom);
                child.Margin = new Padding(child.Margin.Left, inset, child.Margin.Right, inset);
            }
        }
        if (this is CloseoutForm or BackupOptionsForm or CatalogConfirmationForm)
        {
            // These dialogs use native DPI-aware auto-sized tables.
            var dialogLayout = Controls.OfType<TableLayoutPanel>().Single();
            Rectangle work = Screen.FromControl(Owner ?? this).WorkingArea;
            Size frame = Size - ClientSize;
            int width = Math.Min(LogicalToDeviceUnits(this is CatalogConfirmationForm ? 600 : this is BackupOptionsForm ? 810 : 950), work.Width - frame.Width);
            ClientSize = new Size(width, Math.Min(work.Height - frame.Height,
                dialogLayout.GetPreferredSize(new Size(width, 0)).Height + Padding.Vertical + 4));
            return;
        }

        FormWindowState state = WindowState;
        WindowState = FormWindowState.Normal;
        Size natural = ClientSize;
        if (AutoSize)
            foreach (Control control in Controls)
            {
                Size preferred = control.GetPreferredSize(new Size(ClientSize.Width, 0));
                natural.Width = Math.Max(natural.Width, preferred.Width);
                natural.Height = Math.Max(natural.Height, preferred.Height);
            }
        foreach(var tabs in Descendants(this).OfType<TabControl>())
        { tabs.Font=PosView.Text(13,FontStyle.Bold);tabs.Padding=new Point(16,7); }
        AutoSize = false;
        ClientSize = natural;
        AutoScroll = false;

        MinimumSize = Size.Empty;
        PosView.SuspendLayoutTree(this);
        Scale(new SizeF(PosView.CompactScale, PosView.CompactScale));
        var body = Controls.Cast<Control>().Where(control => control is not MenuStrip).ToArray();
        int menuHeight = Controls.OfType<MenuStrip>().Sum(menu => menu.Height);
        minimumCanvas = new Size(ClientSize.Width, Math.Max(1, ClientSize.Height - menuHeight));
        canvas = new Panel { Size = minimumCanvas, TabStop = false, Margin=Padding.Empty };
        viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = ScrollWholeWindow, TabStop = false };
        foreach (Control control in body)
        {
            canvas.Controls.Add(control);
        }
        viewport.Controls.Add(canvas);
        Controls.Add(viewport);
        viewport.BringToFront();
        viewport.ClientSizeChanged += (_, _) => UpdateCanvas();
        PosView.ResumeLayoutTree(this);
        // The old parent was suspended before its controls moved to the canvas.
        canvas.ResumeLayout(false);
        PerformLayout();
        // Measure intrinsic content once. Re-measuring nested AutoSize tables on every
        // Layout event caused repeated full-tree layout while windows were opening.
        foreach (Control control in body.Where(control => control is not (TextBoxBase or DataGridView or ListControl)))
        {
            Size preferred = control.GetPreferredSize(new Size(minimumCanvas.Width, 0));
            minimumCanvas = new Size(Math.Max(minimumCanvas.Width, preferred.Width),
                Math.Max(minimumCanvas.Height, preferred.Height + 4));
        }
        if (this is RegisterForm) minimumCanvas = LogicalToDeviceUnits(new Size(1440, 810));

        canvas.Size=minimumCanvas;canvas.PerformLayout();
        proportional=new ProportionalLayout(canvas);
        if (this is not RegisterForm)
        {
            Rectangle work = Screen.FromControl(Owner ?? this).WorkingArea;
            Size frame = Size - ClientSize;
            ClientSize = new Size(Math.Min((int)Math.Ceiling(minimumCanvas.Width * 1.5), work.Width - frame.Width),
                Math.Min((int)Math.Ceiling(minimumCanvas.Height * 1.5) + menuHeight, work.Height - frame.Height));
                Location = new Point(
                work.Left + Math.Max(0, (work.Width - Width) / 2),
                work.Top + Math.Max(0, (work.Height - Height) / 2));

        }
        FitContent();
        WindowState = state;
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (canvas is null || e.Control is null || e.Control == viewport || e.Control is MenuStrip)
            return;

        // The canvas handles scaling controls added after the initial layout.
        if (proportional is null)
            e.Control.Scale(new SizeF(PosView.CompactScale, PosView.CompactScale));
        canvas.Controls.Add(e.Control);
        UpdateCanvas();
    }

    protected override void OnShown(EventArgs e)
    {
        if (canvas is not null)
        {
            // Child bounds already include the applied scale. Keep minimumCanvas in reference pixels.
            double scale = proportional?.AppliedScale ?? 1;
            int bottom = canvas.Controls.Cast<Control>().Where(control => control.AutoSize)
                .Select(control => control.Bottom + control.Margin.Bottom).DefaultIfEmpty(0).Max();
            int height = (int)Math.Ceiling(bottom / scale) + 4;
            if (height > minimumCanvas.Height)
            {
                minimumCanvas.Height = height;
                FitContent();
            }
        }
        base.OnShown(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        minimumCanvas = new Size(
            (int)Math.Ceiling(minimumCanvas.Width * (double)e.DeviceDpiNew / e.DeviceDpiOld),
            (int)Math.Ceiling(minimumCanvas.Height * (double)e.DeviceDpiNew / e.DeviceDpiOld));
        proportional?.DpiChanged((double)e.DeviceDpiNew/e.DeviceDpiOld);
        base.OnDpiChanged(e);
        UpdateCanvas();
        FitWorkingArea();
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        FitWorkingArea();
    }

    private void FitWorkingArea()
    {
        if (WindowState != FormWindowState.Normal)
            return;

        Rectangle work = Screen.FromRectangle(Bounds).WorkingArea;
        Size = new Size(Math.Min(Width, work.Width), Math.Min(Height, work.Height));
        Location = new Point(Math.Clamp(Left, work.Left, work.Right - Width),
            Math.Clamp(Top, work.Top, work.Bottom - Height));
    }

    private void FitContent()
    {
        UpdateCanvas();
        if (WindowState != FormWindowState.Normal)
            return;
        if (canvas is null)
        {
            FitWorkingArea();
            return;
        }

        Rectangle work = Screen.FromRectangle(Bounds).WorkingArea;
        int width = ClientSize.Width;
        if (canvas.Width <= width + SystemInformation.VerticalScrollBarWidth * 2)
            width = canvas.Width;
        int menuHeight = Controls.OfType<MenuStrip>().Sum(menu => menu.Height);
        int horizontalBar = canvas.Width > width ? SystemInformation.HorizontalScrollBarHeight : 0;
        int height = Math.Max(ClientSize.Height, canvas.Height + menuHeight + horizontalBar);
        ClientSize = new Size(width, Math.Min(height, work.Height - (Height - ClientSize.Height)));
        FitWorkingArea();
    }

    private static IEnumerable<Control> Descendants(Control root)
    {foreach(Control child in root.Controls){yield return child;foreach(var nested in Descendants(child))yield return nested;}}

    protected override void Dispose(bool disposing)
    {base.Dispose(disposing);if(disposing)proportional?.Dispose();}

    private void UpdateCanvas()
    {
        if (canvas is null || viewport is null || updatingLayout || Disposing || IsDisposed)
            return;

        updatingLayout = true;
        try
        {
            // Scale one reference layout; use scrolling only below its readable minimum.
            if(proportional is null)
            {
                canvas.Size=minimumCanvas;
                return;
            }
            double fit=Math.Min((double)Math.Max(1,viewport.Width)/minimumCanvas.Width,(double)Math.Max(1,viewport.Height)/minimumCanvas.Height);
            double smallest = .25;
            viewport.AutoScroll=ScrollWholeWindow&&fit<smallest;
            // The register always scales to fit. Dialogs can scroll below their readable minimum.
            double factor = Math.Max(smallest, fit);

            proportional.Apply(factor);
            canvas.Size = new Size(this is RegisterForm ? viewport.ClientSize.Width : (int)Math.Round(minimumCanvas.Width * factor),
                (int)Math.Round(minimumCanvas.Height * factor));
            if (this is RegisterForm register) register.FitSaleRows();
            var offset = viewport.AutoScrollPosition;
            canvas.Location = new Point(canvas.Width <= viewport.ClientSize.Width ? (viewport.ClientSize.Width - canvas.Width) / 2 : offset.X,
                canvas.Height <= viewport.ClientSize.Height ? (viewport.ClientSize.Height - canvas.Height) / 2 : offset.Y);
        }
        finally
        {
            updatingLayout = false;
        }
    }
}
