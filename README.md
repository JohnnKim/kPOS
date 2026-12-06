# kPOS

Native Windows point-of-sale and back-office software for independent liquor stores.

## Install and update

Download **kPOS-Setup.exe** from [GitHub Releases](https://github.com/JohnnKim/kPOS/releases). Setup lets you choose the installation folder and an optional desktop shortcut. The Windows x64 package includes the .NET runtime; a fresh installation does not require an existing database.

Launch kPOS from Start or its shortcut. For updates, use **Settings → Updates → Check for Updates → Install and Restart**. Updates remain manual, and kPOS backs up the database before a schema upgrade.

The application targets Windows 10 version 1809 or newer. Hardware and Windows 10 acceptance testing are separate from the automated Windows build checks.

## Register and catalog

Scan items or use **Item Lookup** to check availability and current inventory. The register supports quantity changes, case sales, selected-line refunds, discounts, tax exemptions, lottery entries, receipts, and end-of-day closeout. Right-click a sale line for editing actions; keyboard shortcuts are configurable in Settings.

**Item Catalog** contains product, pricing, supplier, stock, storage, and history details. **Set Promotions** manages dated fixed prices and percentage discounts. **Current promotions** lists active and scheduled offers.

To import LiquorPOS data, open **Products → Import Data…**, select `inventory.txt` and `vendor.txt`, and confirm the opening stock date. Review any barcode warnings in the import results.

## Orders and records

Open **Activity → Order and Receive** and choose a distributor. Review seven-day or thirty-day sales, then adjust **Order Units** with the arrow keys or on-screen controls. Quantities save as you edit.

**Purchase Order** provides order details, export, and print preview. **Receive Order** records partial or complete deliveries. **Receive from image** uses Tesseract OCR to read invoices for review before posting. **Show hidden orders** restores access to hidden entries in the receiving list.

**Sales Records** provides transaction, closeout, product, price-history, and department reports. Use **Department Gross Profit → Detailed report** for the printable department matrix.

## Connected terminals

**Host Terminal** runs at the store. Additional tills use **LAN Connect** and the main register window. **Remote Connection** provides home/office access to store inventory, catalog, sales records, ordering, and backups. Keep the host and clients on the same version.

- [Store terminal setup and checkout recovery](docs/Store-Terminals.md)
- [Remote connection setup and network options](docs/Home-Terminal.md)
- [Receipt printer and cash-drawer testing](docs/Hardware-Testing.md)

## Backups and data location

**Export Backup** can include the database, CSV reports, and saved end-of-day archives. Use **Settings → Data → Change Directory** to move the installation to a new or empty folder after finishing the current sale, exports, and hosting session. The move verifies the copied data before switching locations and retains the original folder as a recovery copy.

## Development and known issues

Use the .NET SDK specified in `global.json` on Windows:

```powershell
dotnet restore tests/kPOS.Tests --locked-mode
dotnet build tests/kPOS.Tests -c Release --no-restore -warnaserror
dotnet test --project tests/kPOS.Tests -c Release --no-build
```

GitHub Actions builds, tests, and checks the packaged executable before publishing tagged releases. Track outstanding defects in [GitHub Issues](https://github.com/JohnnKim/kPOS/issues); release history is kept in GitHub Releases.
