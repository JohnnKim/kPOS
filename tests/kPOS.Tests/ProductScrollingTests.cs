using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[STATestClass]
public sealed class ProductScrollingTests
{
    [TestMethod]
    public void CatalogRequiresVerticalScrollingUnlessEveryRowFits()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        using var window = new ProductListForm(data.ListProducts(), false, data: data) { Opacity = 0, ShowInTaskbar = false };
        window.Show();
        var grid = Descendants(window).OfType<ProductGrid>().Single();
        foreach (var size in new[] { new Size(620, 360), new Size(620, 220), new Size(1100, 700) })
        {
            window.Size = size;
            Application.DoEvents();
            Assert.AreEqual(6, grid.RowCount);
            var vertical = grid.Controls.OfType<VScrollBar>().Single();
            if (!vertical.Visible)
                Assert.AreEqual(grid.RowCount, grid.DisplayedRowCount(false), $"Clipped products at {size}");
            if (size.Height == 220)
            {
                Assert.IsTrue(vertical.Visible);
                Assert.IsTrue(grid.DisplayedRowCount(false) > 0);
                grid.Focus();
                for (int i = 1; i < grid.RowCount; i++) Press(grid, Keys.Down);
                Assert.AreEqual(grid.RowCount - 1, grid.CurrentRow!.Index);
                Assert.IsTrue(grid.FirstDisplayedScrollingRowIndex > 0);
            }
        }
    }

    [TestMethod]
    public void ItemLookupScrollsAndSearchesTheFullCatalogWithVirtualRows()
    {
        Product[] products = Enumerable.Range(0, 25_000).Select(index => new Product(
            $"ITEM-{index:D5}", $"000000{index:D6}", $"Product {index:D5}", "750 mL", 12m, 12, 120m)).ToArray();
        products[^1] = products[^1] with { Barcode = "0000000000024999000000" };
        using var window = new ProductListForm(products, selectItem: true) { Opacity = 0, ShowInTaskbar = false };
        var grid = Descendants(window).OfType<ProductGrid>().Single();
        var search = Descendants(window).OfType<TextBox>().Single();
        int cellRequests = 0;
        grid.CellValueNeeded += (_, _) => cellRequests++;
        window.Show();
        Application.DoEvents();

        Assert.IsTrue(grid.VirtualMode);
        Assert.AreEqual(products.Length, grid.RowCount);
        Assert.IsFalse(Descendants(window).OfType<Button>().Any(button => button.Visible && button.Text is "Previous" or "Next"));

        int lastRow = products.Length - 1;
        var barcode = grid.Columns["Barcode"]!;
        var description = grid.Columns["Description"]!;
        grid.FirstDisplayedScrollingRowIndex = lastRow;
        Application.DoEvents();
        Assert.AreEqual(products[^1].Barcode, grid[barcode.Index, lastRow].Value);
        var style = barcode.InheritedStyle!;
        Assert.IsTrue(TextRenderer.MeasureText(products[^1].Barcode, style.Font).Width + style.Padding.Horizontal <= barcode.Width,
            "Scrolling must show the full barcode of the newly visible item.");

        int[] widths = grid.Columns.Cast<DataGridViewColumn>().Select(c => c.Width).ToArray();
        search.Text = "No matching product";
        Application.DoEvents();
        Assert.AreEqual(0, grid.RowCount);
        CollectionAssert.AreEqual(widths, grid.Columns.Cast<DataGridViewColumn>().Select(c => c.Width).ToArray());
        int rowHeight = grid.RowTemplate.Height;
        search.Text = "Product 249";
        Assert.AreEqual(rowHeight, grid.Rows[0].Height);
        Assert.AreEqual(100, grid.RowCount);
        Assert.AreEqual(0, grid.FirstDisplayedScrollingRowIndex);
        Assert.AreEqual(products[^1].Description, grid[description.Index, 99].Value);
        search.Text = products[^1].Barcode;
        Assert.AreEqual(1, grid.RowCount);
        Assert.AreEqual(products[^1].Description, grid[description.Index, 0].Value);
        Application.DoEvents();
        CollectionAssert.AreEqual(widths, grid.Columns.Cast<DataGridViewColumn>().Select(c => c.Width).ToArray());
        search.Clear();
        Assert.AreEqual(products.Length, grid.RowCount);
        Assert.IsTrue(cellRequests < products.Length / 2, $"Only visible rows should be measured or rendered. Requested {cellRequests} cells.");
    }

    [TestMethod]
    public void TouchpadMessagesScrollTheTableWhileSearchAndButtonsStayFixed()
    {
        using var data = new RegisterData(":memory:");
        using var window = CreateWindow(data);
        ProductGrid grid = Descendants(window).OfType<ProductGrid>().Single();
        TextBox search = Descendants(window).OfType<TextBox>().Single();
        Button close = Descendants(window).OfType<Button>().Single(button => button.Text == "Close");
        Point searchPosition = search.PointToScreen(Point.Empty);
        Point buttonPosition = close.PointToScreen(Point.Empty);
        search.Focus();
        Assert.IsTrue(search.Focused);

        for (int index = 0; index < 4; index++)
            Assert.IsTrue(WheelOverGrid(grid, search, 0x020E, 30));
        Assert.IsTrue(grid.HorizontalScrollingOffset > 0, "Fine horizontal touchpad deltas must move the table.");
        for (int index = 0; index < 4; index++)
            Assert.IsTrue(WheelOverGrid(grid, search, 0x020A, -30));
        if (SystemInformation.MouseWheelScrollLines != 0)
            Assert.IsTrue(grid.FirstDisplayedScrollingRowIndex > 0, "Fine vertical touchpad deltas must accumulate.");
        Assert.IsTrue(search.Focused, "Hover scrolling must preserve search focus.");
        Assert.AreEqual(searchPosition, search.PointToScreen(Point.Empty));
        Assert.AreEqual(buttonPosition, close.PointToScreen(Point.Empty));
        Assert.IsFalse(window.AutoScroll);
        for (Control? parent = grid.Parent; parent is not null; parent = parent.Parent)
            if (parent is ScrollableControl scroll)
                Assert.IsFalse(scroll.AutoScroll, "Scrolling must stay inside the product table.");

        int offset = grid.HorizontalScrollingOffset;
        Assert.IsFalse(WheelOverGrid(grid, search, 0x020A, 120, modifiers: 0x0008),
            "A pinch gesture must keep its Control modifier behavior.");
        Assert.AreEqual(offset, grid.HorizontalScrollingOffset);
    }

    [TestMethod]
    public void ArrowKeysMoveThroughRowsAndColumnsWithoutMovingTheWindow()
    {
        using var data = new RegisterData(":memory:");
        using var window = CreateWindow(data);
        ProductGrid grid = Descendants(window).OfType<ProductGrid>().Single();
        TextBox search = Descendants(window).OfType<TextBox>().Single();
        grid.Focus();
        Press(grid, Keys.Right);
        int right = grid.HorizontalScrollingOffset;
        Assert.IsTrue(right > 0);
        Press(grid, Keys.Down);
        Assert.AreEqual(1, grid.CurrentRow!.Index);
        Assert.AreEqual(right, grid.HorizontalScrollingOffset);
        Press(grid, Keys.Up);
        Assert.AreEqual(0, grid.CurrentRow!.Index);
        Assert.AreEqual(right, grid.HorizontalScrollingOffset);
        Press(grid, Keys.Left);
        Assert.AreEqual(0, grid.HorizontalScrollingOffset);

        search.Focus();
        Press(window, Keys.Down);
        Assert.AreEqual(1, grid.CurrentRow!.Index);
        Assert.IsTrue(search.Focused);
        Press(window, Keys.Up);
        Assert.AreEqual(0, grid.CurrentRow!.Index);
    }

    [TestMethod]
    public void OpeningAndFilteringStartAtTheLeftmostColumn()
    {
        using var data = new RegisterData(":memory:");
        using (var first = CreateWindow(data))
        {
            ProductGrid grid = Descendants(first).OfType<ProductGrid>().Single();
            TextBox search = Descendants(first).OfType<TextBox>().Single();
            grid.Focus();
            Press(grid, Keys.Right);
            Assert.IsTrue(grid.HorizontalScrollingOffset > 0);
            search.Text = "Product";
            Assert.AreEqual(0, grid.HorizontalScrollingOffset);
            Assert.AreEqual(grid.Columns["Barcode"]!.Index, grid.FirstDisplayedScrollingColumnIndex);
            Assert.AreEqual(0, grid.FirstDisplayedScrollingRowIndex);
            grid.Focus();
            Press(grid, Keys.Right);
            first.Hide();
            first.Show();
            Application.DoEvents();
            Assert.AreEqual(0, grid.HorizontalScrollingOffset, "Showing the same window again must reset its scroll position.");
        }
        using var reopened = CreateWindow(data);
        ProductGrid reopenedGrid = Descendants(reopened).OfType<ProductGrid>().Single();
        Assert.AreEqual(0, reopenedGrid.HorizontalScrollingOffset);
        Assert.AreEqual(reopenedGrid.Columns["Barcode"]!.Index, reopenedGrid.FirstDisplayedScrollingColumnIndex);
        Assert.AreEqual(0, reopenedGrid.FirstDisplayedScrollingRowIndex);
    }

    private static ProductListForm CreateWindow(RegisterData data)
    {
        Product[] products = Enumerable.Range(0, 240).Select(index => new Product(
            $"ITEM-{index}", $"000000{index:D6}", $"Product {index}", "12 x 750 mL", 12m, 12, 120m)).ToArray();
        var window = new ProductListForm(products, false, data: data) { Opacity = 0, ShowInTaskbar = false };
        window.Show();
        Application.DoEvents();
        Descendants(window).OfType<ProductGrid>().Single().Columns["Description"]!.MinimumWidth = 600;
        window.Size = new Size(800, 480);
        Application.DoEvents();
        return window;
    }

    private static bool WheelOverGrid(ProductGrid grid, Control focused, int kind, int delta, int modifiers = 0)
    {
        Point point = grid.PointToScreen(new Point(grid.ClientSize.Width / 2, grid.ClientSize.Height / 2));
        var parameters = (IntPtr)((delta << 16) | modifiers);
        var position = (IntPtr)(((point.Y & 0xffff) << 16) | (point.X & 0xffff));
        Message message = Message.Create(focused.Handle, kind, parameters, position);
        return grid.PreFilterMessage(ref message);
    }

    private static void Press(Control control, Keys keys)
    {
        Message message = Message.Create(control.Handle, 0x0100, (IntPtr)keys, IntPtr.Zero);
        object[] arguments = [message, keys];
        MethodInfo method = control.GetType().GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsTrue((bool)method.Invoke(control, arguments)!);
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            yield return control;
            foreach (Control child in Descendants(control))
                yield return child;
        }
    }
}
