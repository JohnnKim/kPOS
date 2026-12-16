using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]

namespace Kpos.Tests;

[TestClass]
public sealed class SaleTests
{
    private static readonly Product Beer = Product.TrainingCatalog[0];
    private static readonly Product Wine = Product.TrainingCatalog[2];

    [TestMethod]
    [DataRow("101", true)]
    [DataRow("000000000101", true)]
    [DataRow("00000000010", false)]
    [DataRow("000000000999", false)]
    public void BarcodeAndItemCodeMustMatchExactly(string code, bool matches)
    {
        using var data = new RegisterData(":memory:", Product.TrainingCatalog);
        Assert.AreEqual(matches, data.FindProduct(code)?.Code == Beer.Code);
    }

    [TestMethod]
    public void RepeatedUnitScansIncreaseQuantityOnTheSameLine()
    {
        var sale = new Sale();

        int first = sale.Add(Beer, isCase: false);
        int second = sale.Add(Beer, isCase: false);

        Assert.AreEqual(first, second);
        Assert.HasCount(1, sale.Lines);
        Assert.AreEqual(2, sale.Lines[0].Quantity);
        Assert.AreEqual(23.98m, sale.GetTotals(0).Total);
    }

    [TestMethod]
    public void CaseScansUseTheCasePriceAndKeepUnitsSeparate()
    {
        var sale = new Sale();

        sale.Add(Wine, isCase: false);
        sale.Add(Wine, isCase: true);
        sale.Add(Wine, isCase: true);

        Assert.HasCount(2, sale.Lines);
        Assert.IsFalse(sale.Lines[0].IsCase);
        Assert.IsTrue(sale.Lines[1].IsCase);
        Assert.AreEqual(2, sale.Lines[1].Quantity);
        Assert.AreEqual(417.97m, sale.GetTotals(0).Total);
    }

    [TestMethod]
    public void DiscountRoundsHalfACentUpAndDoesNotApplyToLaterScans()
    {
        var sale = new Sale();

        int discounted = sale.Add(Beer, isCase: false);
        sale.SetDiscount(discounted, 50m);
        int regular = sale.Add(Beer, isCase: false);

        Assert.AreNotEqual(discounted, regular);
        Assert.AreEqual(6.00m, sale.Discount);
        Assert.AreEqual(0m, sale.Lines[regular].DiscountRate);
        Assert.AreEqual(17.98m, sale.GetTotals(0).Total);
    }

    [TestMethod]
    public void InvalidDiscountRatesThrowAndLeaveTheLineIntact()
    {
        var sale = new Sale();
        int beer = sale.Add(Beer, isCase: false);
        sale.SetDiscount(beer, 10m);
        SaleLine before = sale.Lines[beer];
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => sale.SetDiscount(beer, -1m));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => sale.SetDiscount(beer, 100.01m));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => sale.SetDiscount(beer, 12.345m));
        Assert.AreEqual(before, sale.Lines[beer]);
    }
    [TestMethod]
    public void ScanStartsAnotherLineWhenTheQuantityLimitIsReached()
    {
        var sale = new Sale();
        int full = sale.Add(Beer, isCase: false);
        sale.SetQuantity(full, SaleLine.MaximumQuantity);

        int next = sale.Add(Beer, isCase: false);

        Assert.AreNotEqual(full, next);
        Assert.AreEqual(SaleLine.MaximumQuantity, sale.Lines[full].Quantity);
        Assert.AreEqual(1, sale.Lines[next].Quantity);
    }

    [TestMethod]
    public void SalesTaxUsesDiscountedTaxableLinesAndRoundsToCents()
    {
        var sale = new Sale();
        int beer = sale.Add(Beer, isCase: false);
        sale.SetDiscount(beer, 50m);
        sale.Add(Wine with { IsTaxable = false }, isCase: false);

        SaleTotals totals = sale.GetTotals(2.9m);

        Assert.AreEqual(29.98m, totals.Subtotal);
        Assert.AreEqual(6.00m, totals.Discount);
        Assert.AreEqual(0.18m, totals.Tax);
        Assert.AreEqual(24.16m, totals.Total);
    }

    [TestMethod]
    public void DeletingAndClearingLinesRecalculateTheTicket()
    {
        var sale = new Sale();
        int beer = sale.Add(Beer, isCase: false);
        int wine = sale.Add(Wine, isCase: false);
        sale.SetQuantity(wine, 3);
        sale.SetDiscount(beer, 10m);

        sale.Delete(beer);

        Assert.HasCount(1, sale.Lines);
        Assert.AreEqual(53.97m, sale.Subtotal);
        Assert.AreEqual(0m, sale.Discount);
        Assert.AreEqual(53.97m, sale.GetTotals(0).Total);

        sale.Clear();

        Assert.IsEmpty(sale.Lines);
        Assert.AreEqual(0m, sale.GetTotals(0).Total);
    }
}
