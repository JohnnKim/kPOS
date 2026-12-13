using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[STATestClass]
public sealed class PurchasingRecoverySafetyTests
{
    [TestMethod]
    [DataRow("{broken")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"Place\":{}}")]
    [DataRow("{\"Receive\":{}}")]
    [DataRow("{\"Place\":{},\"Receive\":{}}")]
    [DataRow("""{"Receive":{"Id":"11111111-1111-1111-1111-111111111111","OrderId":"22222222-2222-2222-2222-222222222222","Lines":[]}}""")]
    [DataRow("""{"Place":{"Id":"11111111-1111-1111-1111-111111111111","SupplierId":1,"Number":"PO","Notes":"","Lines":[null]}}""")]
    [DataRow("""{"Receive":{"Id":"11111111-1111-1111-1111-111111111111","OrderId":"22222222-2222-2222-2222-222222222222","Lines":[{"Barcode":"101","Units":1,"InvoiceUnitCost":-1}]}}""")]
    public void UnreadableRecoveryBlocksCommandsAndPreservesTheFile(string contents)
    {
        string root = Directory.CreateTempSubdirectory("kpos-recovery-safety-").FullName;
        try
        {
            string file = Path.Combine(root, "pending.json");
            File.WriteAllText(file, contents);
            using var data = new RegisterData(":memory:");
            int writes = 0;
            Task Write() { writes++; return Task.CompletedTask; }
            var source = PurchasingSource.Local(data) with
            {
                Draft = _ => Write(), Place = _ => Write(), Receive = _ => Write(),
                Cancel = _ => Write(), SaveStock = _ => Write(), SaveVendor = _ => Write(),
                AssignVendor = (_, _) => Write(), Hide = _ => Write()
            };
            using (var window = new PurchasingForm(source, recoveryFile: file) { Opacity = 0, ShowInTaskbar = false })
            {
                window.Show();
                Application.DoEvents();
                var buttons = Descendants(window).OfType<Button>().Where(b => b.Text != "Close").ToArray();
                Assert.IsTrue(buttons.Length > 5);
                foreach (var button in buttons)
                    Assert.IsFalse(button.Enabled, $"{button.Text} must stay disabled when recovery is unreadable.");
                Assert.IsTrue(Descendants(window).Any(c => c.Text.Contains("recovery", StringComparison.OrdinalIgnoreCase)
                    && c.Text.Contains("disabled", StringComparison.OrdinalIgnoreCase)));
                var check = typeof(PurchasingForm).GetMethod("CheckPending", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var blocked = Assert.ThrowsExactly<System.Reflection.TargetInvocationException>(() => check.Invoke(window, null));
                Assert.IsInstanceOfType<InvalidOperationException>(blocked.InnerException);
                var retry = typeof(PurchasingForm).GetMethod("RetryAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                Assert.ThrowsExactly<InvalidOperationException>(() => ((Task)retry.Invoke(window, null)!).GetAwaiter().GetResult());
                Assert.AreEqual(0, writes);
                Assert.AreEqual(contents, File.ReadAllText(file));
                window.Close();
            }
            // Closing releases the lock, so a repaired record can be restored on reopening.
            using var lease = new FileStream(file + ".lock", FileMode.Open, FileAccess.Write, FileShare.None);
        }
        finally { Directory.Delete(root, true); }
    }

    private static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));
}
