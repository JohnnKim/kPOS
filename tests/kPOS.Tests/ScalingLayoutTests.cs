using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Reflection;
namespace Kpos.Tests;
[STATestClass]
public sealed class ScalingLayoutTests
{
    [TestMethod]
    public void CurrentSaleScrollsOnlyAfterFifteenDistinctItems()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        using var window = new RegisterForm(data,new RegisterFolders(Path.GetTempPath()))
            {Opacity=0,ShowInTaskbar=false,WindowState=FormWindowState.Normal};
        window.Show();
        var grid = Children(window).OfType<DataGridView>().Single();
        var scroll = grid.Controls.OfType<VScrollBar>().Single();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var sale = (Sale)typeof(RegisterForm).GetField("sale",flags)!.GetValue(window)!;
        var refresh = typeof(RegisterForm).GetMethod("RefreshTicket",flags)!;
        for (int i=1;i<=16;i++)
        {
            sale.Add(Product.TrainingCatalog[0] with {Code=$"P{i}", Barcode=$"SKU{i}",
                Description=$"Product {i} with a long name that would otherwise wrap onto multiple lines"},false);
            refresh.Invoke(window,[i-1]);
            if (i<15) continue;
            foreach(var size in new[]{new Size(1280,720),new Size(1920,1080),new Size(1366,768),new Size(1024,768)})
            {
                window.Size=size;
                Application.DoEvents();
                string detail=$"{size} items={i}, rows={grid.DisplayedRowCount(false)}, grid={grid.ClientSize}, height={grid.Rows[0].Height}, font={grid.DefaultCellStyle.Font!.Height}";
                Assert.AreEqual(i==16,scroll.Visible,detail);
                Assert.AreEqual(15,grid.DisplayedRowCount(false),detail);
                Assert.IsTrue(grid.Rows[0].Height>=grid.DefaultCellStyle.Font.Height,detail);
                Assert.IsTrue(grid.Rows[i-1].Displayed,detail);
            }
        }
    }

    [TestMethod]
    public void CheckoutKeepsLongReceiptsCompactWithoutClippingWrappedItems()
    {
        var sale = new Sale();
        for (int i=0; i<60; i++)
            sale.Add(Product.TrainingCatalog[0] with {
                Code = i.ToString(), Barcode = $"SKU{i}",
                Description = i==1 ? "A much longer product description that should wrap to additional lines" : $"Item {i}"
            }, false);
        using var window = new CheckoutForm(sale,sale.GetTotals(0m),8,_=>{},maximize:false)
            {Opacity=0,ShowInTaskbar=false};
        window.Show();
        var grid = Children(window).OfType<DataGridView>().Single();
        foreach (var size in new[]{new Size(1150,690),new Size(960,600),new Size(1366,768)})
        {
            window.ClientSize = size;
            grid.FirstDisplayedScrollingRowIndex = 0;
            Application.DoEvents();
            Assert.AreEqual(60,grid.Rows.Count);
            Assert.IsTrue(grid.Rows[0].Height>=grid.DefaultCellStyle.Font!.Height);
            Assert.IsTrue(grid.Rows[1].Height>grid.Rows[0].Height);
            Assert.IsTrue(grid.Rows[1].Height>=grid.Rows[1].GetPreferredHeight(1,DataGridViewAutoSizeRowMode.AllCellsExceptHeader,true));
            grid.FirstDisplayedScrollingRowIndex = 2;
            Application.DoEvents();
            Assert.IsTrue(grid.DisplayedRowCount(false)>=12, $"Too few standard lines at {size}");
            grid.FirstDisplayedScrollingRowIndex = 59;
            Assert.IsTrue(grid.Rows[59].Displayed);
        }
    }

    [TestMethod]
    [DataRow(500)]
    [DataRow(600)]
    public void ReplacementConfirmationFitsBeforeAndAfterSelection(int width)
    {
        using var form = new CatalogConfirmationForm(new DateOnly(2026,12,22)){Opacity=0,ShowInTaskbar=false};
        form.Show();
        form.ClientSize = new Size(width,form.ClientSize.Height);
        var controls = Children(form).ToArray();
        var check = controls.OfType<CheckBox>().Single();
        var entry = controls.OfType<TextBox>().Single();
        var import = controls.OfType<Button>().Single(b=>b.Text=="Import");
        foreach (bool replace in new[]{false,true,false})
        {
            check.Checked = replace;
            Application.DoEvents();
            Assert.AreEqual(replace,entry.Enabled);
            Assert.AreEqual(!replace,import.Enabled);
            Assert.AreEqual("",entry.Text);
            Assert.IsTrue(check.Width >= check.PreferredSize.Width);
            Assert.IsTrue(entry.Height >= entry.PreferredHeight);
            foreach(var control in new Control[]{check,entry,import})
                Assert.IsTrue(form.RectangleToScreen(form.ClientRectangle).Contains(control.Parent!.RectangleToScreen(control.Bounds)),control.GetType().Name);
            if (replace)
            {
                entry.Text = "DELETE ALL DATA";
                Assert.IsTrue(import.Enabled);
            }
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PromotionRowsUseCurrentTemplateAfterResizing(bool labels)
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        using var form = new ItemSelectionForm(data, labels) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        var grid = Children(form).OfType<DataGridView>().Single();
        foreach (int width in new[] { 750, 1200, 900 })
        {
            form.Size = new Size(width, width * 9 / 16);
            Application.DoEvents();
            Assert.AreEqual(grid.RowTemplate.Height, grid.Rows[0].Height);
        }
    }

    [TestMethod]
    [DataRow(0.6)]
    [DataRow(1.4)]
    public void ShownMeasuresOverflowInReferencePixels(double factor)
    {
        using var form = new PosForm { Opacity = 0, ShowInTaskbar = false, ClientSize = new Size(400, 250) };
        var label = new Label { AutoSize = true, Text = "Footer" };
        form.Controls.Add(label);
        form.Show();
        Application.DoEvents();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var minimum = typeof(PosForm).GetField("minimumCanvas", flags)!;
        var layout = (ProportionalLayout)typeof(PosForm).GetField("proportional", flags)!.GetValue(form)!;
        var original = (Size)minimum.GetValue(form)!;
        form.ClientSize = new Size((int)(original.Width * factor), (int)(original.Height * factor));
        Application.DoEvents();
        double applied = layout.AppliedScale;
        Assert.AreEqual(factor, applied, 0.03);
        label.Top = (int)Math.Round((original.Height + 30) * applied) - label.Height;
        int expected = (int)Math.Ceiling((label.Bottom + label.Margin.Bottom) / applied) + 4;
        typeof(PosForm).GetMethod("OnShown", flags)!.Invoke(form, [EventArgs.Empty]);
        Assert.AreEqual(expected, ((Size)minimum.GetValue(form)!).Height);
    }

    [TestMethod]
    public void RegisterPreservesProportionsAndTextSizeThroughRepeatedResizes()
    {
        using var data=new RegisterData(":memory:", Product.TrainingCatalog);using var window=new RegisterForm(data,new RegisterFolders(Path.GetTempPath())){Opacity=0,ShowInTaskbar=false,WindowState=FormWindowState.Normal};
        window.Show();window.Size=new(1280,720);Application.DoEvents();
        var sale = (Sale)typeof(RegisterForm).GetField("sale", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var product = data.FindProduct("101")!;
        sale.Add(product with { Description = "A long product description that wraps across more than one ticket line" }, false);
        sale.Add(data.FindProduct("201")!, false);
        typeof(RegisterForm).GetMethod("RefreshTicket", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [0]);
        Application.DoEvents();
        var ticket = Children(window).OfType<DataGridView>().Single();
        var originalWidths = ticket.Columns.Cast<DataGridViewColumn>().Select(column => column.Width).ToArray();
        int originalRowHeight = ticket.Rows[0].Height;
        string originalGrid = DescribeGrid();
        var first=Measure();
        for(int cycle=0;cycle<6;cycle++)foreach(var size in new[]{new Size(1920,1080),new Size(1366,768),new Size(1024,768),new Size(1280,720)})
        {
            window.Size=size;Application.DoEvents();var current=Measure();
            Assert.AreEqual(first.TicketWidth,current.TicketWidth,.015);Assert.AreEqual(first.TicketTop,current.TicketTop,.015);Assert.AreEqual(first.Font,current.Font,.002);
            var toolbar=Children(window).OfType<Button>().Where(button=>button.Text is "&Checkout" or "Item &Lookup" or "Catalo&g" or "End of &Day" or "Se&ttings").ToArray();
            foreach(var label in Children(window).OfType<Label>().Where(label=>label.Text is "Ready to scan" or "F3"))
                Assert.IsTrue(label.ClientSize.Height>=label.Font.Height,$"{label.Text} must fit vertically at {size}: {label.ClientSize.Height}/{label.Font.Height}");
            Assert.IsTrue(toolbar.Select(button=>button.PointToScreen(Point.Empty).Y).Distinct().Count()<=1,"Register buttons must stay on one row.");
            if(Environment.GetEnvironmentVariable("KPOS_WINDOW_SCREENSHOTS") is string directory&&cycle==0){using var bitmap=new Bitmap(window.Width,window.Height);window.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));bitmap.Save(Path.Combine(directory,$"Scaled-register-{size.Width}.png"));}
        }
        CollectionAssert.AreEqual(originalWidths, ticket.Columns.Cast<DataGridViewColumn>().Select(column => column.Width).ToArray(),
            $"Before: {originalGrid}. After: {DescribeGrid()}.");
        Assert.AreEqual(originalRowHeight, ticket.Rows[0].Height);
        var last=Measure();Assert.AreEqual(first.TicketWidth,last.TicketWidth,.004);Assert.AreEqual(first.TicketTop,last.TicketTop,.004);
        (double TicketWidth,double TicketTop,double Font) Measure()
        {
            var viewport=window.Controls.OfType<Panel>().Single();var canvas=viewport.Controls.OfType<Panel>().Single();
            Assert.AreEqual(viewport.ClientSize.Width, canvas.Width, "The register must use the available width.");
            Assert.IsLessThanOrEqualTo(1, Math.Abs(2*canvas.Left + canvas.Width - viewport.ClientSize.Width));
            var keys=(Panel)typeof(RegisterForm).GetField("registerKeyPanel",BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var totals=((TableLayoutPanel)keys.Parent!).GetControlFromPosition(0,0)!;
            var keysFrame=keys.Controls[0];
            var layout = (TableLayoutPanel)canvas.Controls[0];
            Rectangle BoundsOf(Control c) => new(c.Parent!.PointToScreen(c.Location), c.Size);
            var header = BoundsOf(layout.GetControlFromPosition(0,0)!);
            var toolbar = BoundsOf(layout.GetControlFromPosition(0,1)!);
            var left = BoundsOf(layout.GetControlFromPosition(0,2)!);
            var scan = BoundsOf(layout.GetControlFromPosition(0,3)!);
            var right = BoundsOf(totals);
            var keysBox = BoundsOf(keysFrame);
            Assert.AreEqual(header.Left, left.Left);
            Assert.AreEqual(header.Right, right.Right);
            Assert.AreEqual(left.Top, right.Top);
            Assert.AreEqual(left.Left, scan.Left);
            Assert.AreEqual(left.Right, scan.Right);
            Assert.AreEqual(right.Right, keysBox.Right);
            Assert.AreEqual(right.Left, keysBox.Left);
            int gap = right.Left - left.Right;
            foreach (int distance in new[] { toolbar.Top-header.Bottom, left.Top-toolbar.Bottom, scan.Top-left.Bottom, keysBox.Top-right.Bottom })
                Assert.IsTrue(Math.Abs(distance-gap) <= 1, $"Expected gap {gap}px, measured {distance}px.");
            var clock = Children(window).OfType<RegisterClock>().Single();
            var legal = Children(window).OfType<Label>().Single(label => label.Text.StartsWith("Legal Date", StringComparison.Ordinal));
            Assert.AreEqual(BoundsOf(clock).Right, BoundsOf(legal).Right);
            var title=Children(window).OfType<Label>().Single(label=>label.Text=="kPOS");
            return((double)ticket.Width/canvas.Width,(double)(ticket.PointToScreen(Point.Empty).Y-canvas.PointToScreen(Point.Empty).Y)/canvas.Height,(double)title.Font.Size/canvas.Width);
        }
        string DescribeGrid() => $"{ticket.ClientSize}; {ticket.ColumnHeadersHeight}; {ticket.RowTemplate.Height}; {ticket.VerticalScrollingOffset}; " +
            string.Join(", ", ticket.Columns.Cast<DataGridViewColumn>().Select(column =>
                $"{column.Name}={column.Width}/{column.MinimumWidth}/{column.InheritedStyle?.Font?.Size:F2}/{column.HeaderCell.InheritedStyle.Font?.Size:F2}"));
    }
    [TestMethod]
    public void SettingsTabsUseReadableTypeAndLargerTabTargets()
    {
        using var data=new RegisterData(":memory:");using var window=new SettingsForm(data,new RegisterFolders(Path.GetTempPath())){Opacity=0,ShowInTaskbar=false};window.Show();Application.DoEvents();
        var button=Children(window).OfType<Button>().Single(b => b.Text == "Checkout");
        Assert.IsTrue(button.Height >= button.Font.Height + button.Padding.Vertical);
    }
    [TestMethod]
    public void LookupColumnsReturnToTheirReferenceWidthsAfterShrinking()
    {
        using var data=new RegisterData(":memory:", Product.TrainingCatalog);
        using var window=new ProductListForm(data.ListProducts(),true,data:data){Opacity=0,ShowInTaskbar=false,Size=new Size(1000,650)};
        window.Show();Application.DoEvents();
        var grid=Children(window).OfType<DataGridView>().Single();
        for(int cycle=0;cycle<4;cycle++)foreach(var size in new[]{new Size(600,450),new Size(1280,650),new Size(1000,650)})
        {
            window.Size=size;Application.DoEvents();
            if(size.Width>=1000)
            {
                foreach(var (name,value) in new[]{("Barcode",data.ListProducts()[0].Barcode),("OnHand","N/A")})
                {
                    var column=grid.Columns[name]!;var style=column.InheritedStyle!;
                    Assert.IsTrue(TextRenderer.MeasureText(value,style.Font).Width+style.Padding.Horizontal<=column.Width,$"{name} must show its full value at {size}.");
                    if (name == "Barcode")
                        Assert.IsLessThanOrEqualTo(15, column.Width - TextRenderer.MeasureText(value, style.Font).Width - style.Padding.Horizontal,
                            "The barcode should use its content width and normal cell padding.");
                }
            }
            if(size.Width>=1000)Assert.IsFalse(grid.Controls.OfType<HScrollBar>().Any(bar=>bar.Visible),
                $"Lookup columns must fit after resizing to {size}: grid={grid.ClientSize}, columns={string.Join(",",grid.Columns.Cast<DataGridViewColumn>().Select(column=>$"{column.Name}:{column.Width}/{column.MinimumWidth}"))}");
        }
    }

    [TestMethod]
    public void SalesRecordColumnsFillTheGridAfterResizing()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var sale = new Sale();
        sale.Add(data.FindProduct("101")!, false);
        var totals = sale.GetTotals(data.ReadTaxes());
        data.RecordSale(Guid.NewGuid(), DateTimeOffset.Now, sale, totals, new(PaymentMethod.Card, totals.Total));
        using var window = new RecordsForm(data, new RegisterFolders(Path.GetTempPath())) { Opacity = 0 };
        window.Show();
        var tabs = Children(window).OfType<TabControl>().Single();
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "Sales History");
        var grid = Children(tabs.SelectedTab!).OfType<DataGridView>().Single();
        foreach (int width in new[] { 1280, 1000, 1366, 1280 })
        {
            window.Size = new Size(width, 695);
            Application.DoEvents();
            var occupied = grid.Columns.Cast<DataGridViewColumn>().Where(column => column.Visible).Sum(column => column.Width);
            Assert.IsLessThanOrEqualTo(4, Math.Abs(occupied - grid.ClientSize.Width), "Sales columns must use the table width.");
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SalesRecordDatePickersStayAlignedWhenFiltersWrap(bool remote)
    {
        using var data = new RegisterData(":memory:");
        using Form window = remote ? new HomeTerminalForm() : new RecordsForm(data, new RegisterFolders(Path.GetTempPath()));
        window.Opacity = 0;
        window.Show();
        if (remote)
        {
            var tabs = Children(window).OfType<TabControl>().Single();
            tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "Records");
        }
        var dates = Children(window).OfType<DateTimePicker>().ToArray();
        var from = dates.Single(picker => picker.AccessibleName == "From");
        var to = dates.Single(picker => picker.AccessibleName == "To");
        foreach (int width in new[] { 1280, 860, 1024, 1280 })
        {
            window.Size = new Size(width, 680);
            Application.DoEvents();
            var fromBounds = from.RectangleToScreen(from.ClientRectangle);
            var toBounds = to.RectangleToScreen(to.ClientRectangle);
            Assert.IsTrue(from.Visible && to.Visible);
            Assert.AreEqual(fromBounds.Top, toBounds.Top, $"Both dates must be on the same row at width {width}.");
            Assert.AreEqual(fromBounds.Size, toBounds.Size, $"Both date inputs must be the same size at width {width}.");
            Assert.IsTrue(fromBounds.Right < toBounds.Left);
            if (!remote) Assert.IsTrue(toBounds.Left - fromBounds.Right < 35, "Keep date fields together.");
        }
    }

    private static IEnumerable<Control> Children(Control root){foreach(Control child in root.Controls){yield return child;foreach(var nested in Children(child))yield return nested;}}
}
