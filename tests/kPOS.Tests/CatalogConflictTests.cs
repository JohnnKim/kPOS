using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[STATestClass]
public sealed class CatalogConflictTests
{
    [TestMethod]
    [DataRow("brand")]
    [DataRow("setup")]
    [DataRow("cost")]
    [DataRow("supplier")]
    public void StaleEditorCannotOverwriteOtherTerminalsMetadata(string field)
    {
        string root = Directory.CreateTempSubdirectory("kpos-catalog-conflict-").FullName;
        try
        {
            using var first = new RegisterData(Path.Combine(root, "register.db"), Product.TrainingCatalog);
            using var second = new RegisterData(Path.Combine(root, "register.db"));
            var product = first.FindProduct("101")!;
            using var editor = new ProductEditorForm(product.Barcode, _ => null, product, first) { Opacity = 0, ShowInTaskbar = false };
            editor.Show();
            var original = second.ReadCatalogDetails()[product.Barcode];
            var changed = field switch
            {
                "brand" => original with { Brand = "New brand" },
                "setup" => original with { Setup = new(DiscountAllowed: false, CigTaxable: true, Bin: "B2") },
                "cost" => original with { UnitCost = 8.75m },
                _ => original with { SupplierId = second.SaveDistributor(null, new("New supplier")) }
            };
            Assert.IsNull(second.SaveCatalogProduct(product, product, changed));
            var saved = second.ReadCatalogDetails()[product.Barcode];
            Descendants(editor).OfType<TextBox>().Single(box => box.AccessibleName == "Unit price").Text = "99.99";
            ((Button)editor.AcceptButton!).PerformClick();
            Assert.AreEqual(DialogResult.None, editor.DialogResult);
            Assert.IsNull(editor.SavedProduct);
            Assert.AreEqual(saved, second.ReadCatalogDetails()[product.Barcode]);
            Assert.AreEqual(product, second.FindProduct(product.Barcode));
            Assert.IsTrue(Descendants(editor).Any(c => c.Text.Contains("changed in another", StringComparison.OrdinalIgnoreCase)));
            editor.Close();
            // Reopening captures the newer snapshot and allows an intentional edit.
            using var reopened = new ProductEditorForm(product.Barcode, _ => null, product, first) { Opacity = 0, ShowInTaskbar = false };
            reopened.Show();
            Descendants(reopened).OfType<TextBox>().Single(box => box.AccessibleName == "Unit price").Text = "99.99";
            ((Button)reopened.AcceptButton!).PerformClick();
            Assert.AreEqual(DialogResult.OK, reopened.DialogResult);
            Assert.AreEqual(99.99m, second.FindProduct(product.Barcode)!.UnitPrice);
            Assert.AreEqual(saved, second.ReadCatalogDetails()[product.Barcode]);
        }
        finally { Directory.Delete(root, true); }
    }

    private static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));
}
