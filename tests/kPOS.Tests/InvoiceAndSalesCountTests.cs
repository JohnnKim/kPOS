using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class InvoiceAndSalesCountTests
{
    [TestMethod]
    [DataRow("qty: 1,000 unit cost: $1,234.56", 1000L, "1234.56")]
    [DataRow("1,000 $1,234.56 $1,234,560.00", 1000L, "1234.56")]
    [DataRow("080686009269 3 2.50", 3L, "2.50")]
    [DataRow("080686009269 3 2.50 7.50", 3L, "2.50")]
    [DataRow("units=12 each $0.01", 12L, "0.01")]
    [DataRow("qty 3 ea 2", 3L, "2")]
    [DataRow("Eagle qty3 ea2.50", 3L, "2.50")]
    public void InvoiceReadsWholeGroupedNumbers(string text, long units, string cost)
    {
        var parsed = InvoiceReviewForm.ParseLine(text, []);
        Assert.AreEqual(units, parsed.Units);
        Assert.AreEqual(decimal.Parse(cost, System.Globalization.CultureInfo.InvariantCulture), parsed.Cost);
    }

    [TestMethod]
    [DataRow("qty 1.5 each $12.345")]
    [DataRow("qty 1,00 each $1,23.45")]
    [DataRow("qty -2 each $-1.00")]
    [DataRow("qty 999999999999999999999 each $999999999999999999999999999999999")]
    [DataRow("qty 2x each $12.50x")]
    [DataRow("1.5 $12.345")]
    public void InvoiceRejectsWholeInvalidNumbersInsteadOfKeepingTheirPrefixes(string text)
    {
        var parsed = InvoiceReviewForm.ParseLine(text, []);
        Assert.IsNull(parsed.Units);
        Assert.IsNull(parsed.Cost);
        Assert.IsTrue(parsed.CostNeedsReview);
    }

    [STATestMethod]
    public void InvalidInvoiceCostStaysBlankAndCannotBeConfirmedWithTheSavedCost()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var product = data.ListProducts()[0];
        long vendor = data.SaveDistributor(null, new("Test vendor"));
        var order = data.PlacePurchase(new(Guid.NewGuid(), vendor, "INV-REVIEW", null, "", [new(product.Barcode, 8)]));
        order = order with { Lines = [order.Lines[0] with { UnitCost = 4.50m }] };
        using var form = new InvoiceReviewForm(order, [$"{product.Barcode} qty 2 each $12.345"])
            { Opacity = 0, ShowInTaskbar = false };
        IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
            .SelectMany(control => new[] { control }.Concat(Descendants(control)));
        form.Show();
        var controls = Descendants(form).ToArray();
        Assert.AreEqual(1, controls.OfType<TextBox>().Count(box => !box.ReadOnly && box.Text == "2"));
        Assert.AreEqual(1, controls.OfType<TextBox>().Count(box => !box.ReadOnly && box.Text == ""));
        controls.OfType<Button>().Single(button => button.Text == "Confirm line").PerformClick();
        Assert.IsEmpty(form.Confirmed);
        Assert.AreEqual(DialogResult.None, form.DialogResult);
        Assert.IsTrue(controls.Any(control => control.Text == "Enter the invoice unit cost manually, or skip this line."));
        form.Close();
    }

    [TestMethod]
    public void PrintedSalesCountMatchesCloseoutForSalesRefundsAndMixedTickets()
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        var time = new DateTimeOffset(2026, 11, 12, 18, 0, 0, TimeSpan.FromHours(-7));
        var day = DateOnly.FromDateTime(time.DateTime);
        void Check(long expected)
        {
            Assert.AreEqual(expected, data.GetDaySales(day).Count);
            foreach (int kind in new[] { 0, 2 })
                StringAssert.Contains(data.BuildPeriodReport(day, day, kind),
                    $"<span>Nbr. of Sales</span><span>{expected}</span>");
        }
        void Save(Sale sale)
        {
            var totals = sale.GetTotals(data.TaxRate);
            data.RecordSale(Guid.NewGuid(), time, sale, totals, new Payment(PaymentMethod.Cash, totals.Total));
        }
        Check(0);
        var sale = new Sale();
        sale.Add(data.FindProduct("101")!, false);
        Save(sale);
        Check(1);
        sale.RefundLine(0);
        Save(sale);
        Check(1);
        sale.Add(data.FindProduct("201")!, false);
        Save(sale);
        Check(2);
        Assert.AreEqual(2L, data.GetDaySales(day).Refunds);
        StringAssert.Contains(data.BuildPeriodReport(day.AddDays(1), day.AddDays(1), 0),
            "<span>Nbr. of Sales</span><span>0</span>");
    }
}
