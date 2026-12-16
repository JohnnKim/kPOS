# Register guide

[Back to kPOS](../README.md) · [Keyboard and hardware guide](Hardware-Testing.md) · [Additional tills](Store-Terminals.md)

## Practice without changing store records

In the development build, a new store starts with an empty catalog. Upgrades preserve all existing items and receipts, including sample items and any previous practice sales. Review those records before going live.

Finish the current sale and stop hosting, then choose **Settings → Training → Open Training**. Look for **TRAINING** in the header. You can also launch `kPOS.exe --training` directly. Both open the same practice register under `%LOCALAPPDATA%\kPOS\Training` on a standard installation.

The practice register starts with six sample products. Scan `000000000101` to try a sale. Receipt and drawer requests go to capture files. LAN connections, updates and directory changes are unavailable here. Close the practice window to return to the store.

Practice records persist between sessions. **Settings → Training → Reset Test Day** saves a recovery backup and clears that practice day’s transactions and closeout. It leaves the catalog in place.

## Ring up a sale

Scan a barcode or press **F3** to look up an item. **Not counted** means there is no opening count for that item. A recorded zero means the store has no units on hand.

| Task | Action |
| --- | --- |
| Sell a case | Press **F10** before entering the next item. |
| Correct a line | Right-click the line or press **F6**. Use **F5** to remove it. |
| Refund units | Select the line, type `RF` and press **Enter**. Check the negative quantity before checkout. |
| Apply a discount | Press **F7**. |
| Finish the sale | Press **F9**. If paying by card, record the result from the external payment terminal. |
| Find a receipt | Type `R` and press **Enter**. Choose the business date and select the transactions. **Enter** previews and **Ctrl+P** prints. |

Press **F1** for the command list. Change typed commands in **Settings → Shortcuts**. If printing fails after payment, check the saved transaction before taking any further payment.

## Import a LiquorPOS catalog

1. If the store already has data, export a backup first.
2. Open **Products → Import Data…** and select `inventory.txt` and `vendor.txt`.
3. Confirm the opening stock date. Review barcode warnings and check a few known products in **Item Lookup** against the original counts.

Use **Catalog** for prices, supplier details, packaging, storage and item history. **Set Promotions** schedules fixed prices and percentage discounts. **Current promotions** shows active and scheduled offers.

## Order and receive stock

1. Open **Activity → Order and Receive** and choose a distributor. Compare seven-day and thirty-day sales with stock on hand.
2. Select a row and use the left and right arrows to adjust **Order Units**. The worksheet saves changes as you go. Check the units per case before ordering.
3. Open **Purchase Order**, review the vendor and quantities, and choose **Place Order**. Send the supplier an exported or printed copy separately. Placing an order records it in kPOS.
4. Open **Receive Order** when the delivery arrives. Select the order in the upper table and check its individual lines below. Receive a selected line for a partial shipment or use **Receive Remaining** for the balance.
5. For an invoice image, use **Receive from image** with Tesseract OCR. Review the matched items, units and costs before posting. **Show hidden orders** brings hidden orders back into view.

If confirmation is interrupted, use **Retry Unconfirmed** to reuse the original request. If another till changed the vendor, review the assignment before placing the draft again.

## Reports and closeout

Use **Reports** for transaction history, sales by terminal, closeouts, prices and product performance. **Department Gross Profit → Detailed report** opens the printable department matrix. Run **End of Day** on the main register to reconcile the combined store totals.

## Back up or move store data

**Backup** opens the export options. Include the database for recovery, then choose any CSV reports and saved closeout archives you want to keep. Store a copy away from the register PC.

To relocate the data, finish the current sale and exports and stop hosting. Open **Settings → Data → Change Directory** and select a new or empty folder. kPOS verifies the copy before switching and keeps the original as a recovery copy. Check the latest records at the new location before resuming sales.
