# kPOS

[![Windows build and tests](https://github.com/JohnnKim/kPOS/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/JohnnKim/kPOS/actions/workflows/windows.yml)
[![Latest release](https://img.shields.io/github/v/release/JohnnKim/kPOS?label=Windows%20x64&color=267e80)](https://github.com/JohnnKim/kPOS/releases/latest)

kPOS is a Windows point-of-sale system for independent liquor stores. Ring up sales, track inventory by bottle or case, and receive supplier orders. Additional tills share the store register’s data, and managers can check stock and prepare orders from home.

**[Download Windows installer](https://github.com/JohnnKim/kPOS/releases/latest/download/kPOS-Setup.exe)** · [Release notes](https://github.com/JohnnKim/kPOS/releases/latest) · [Register guide](docs/Register.md) · [Report a bug](https://github.com/JohnnKim/kPOS/issues/new/choose)

![kPOS training register showing four sample items, the sale total, and keyboard shortcuts](docs/images/register.png)

**Before going live**, complete the [store acceptance checklist](docs/Store-Acceptance.md). Version 0.1.3 and later separate store and [training registers](docs/Register.md#practice-without-changing-store-records). Version 0.1.2 shares records. Never use Reset Test Day on that version with real sales.

[Register setup](#set-up-a-register) · [Pair checkout and remote PCs](#pair-another-pc) · [Pair the website](#pair-the-website-with-kpos-on-the-store-pc)

## Set up a register

1. Run **kPOS-Setup.exe** on a 64-bit Windows PC. Choose the installation folder and whether to add a desktop shortcut. Setup includes the .NET runtime. A new store can start without an existing database.
2. Open **Item Lookup** with **F3** to check stock, or **Catalog** with **F8** to manage products. For an existing LiquorPOS catalog, follow the [import steps](docs/Register.md#import-a-liquorpos-catalog).
3. Open **Settings → Printer / Drawer**. Start with capture mode to check receipt output before connecting devices.
4. Check taxes in **Settings**, verify prices and counts, and run a practice sale in [Training](docs/Register.md#practice-without-changing-store-records) before using the store register.

To update, use **Settings → Updates → Check for Updates → Install and Restart**. Updates are manual. kPOS backs up the database before a schema upgrade.

## Choose a workstation

| Where you work | Open | What you can do |
| --- | --- | --- |
| Main store PC | [Register](docs/Register.md) | Sell, manage products and promotions, receive stock, run reports and close the day. |
| Another checkout lane | [Reports → LAN Connect](docs/Store-Terminals.md) | Use the same register interface with shared prices and stock, plus a local printer and drawer. |
| Home or office | [Reports → Remote Connection](docs/Home-Terminal.md) | Review sales, check availability, manage orders and download backups. |

For either connection, start **Reports → Host Terminal** on the main store PC first. Connected tills need the host online to complete checkout. Card payments are processed on a separate payment terminal.

## Pair another PC

Install the same kPOS version on both PCs. The **host** is the store computer with the live database. Use a private store network for checkout and a private VPN connection for off-site access. Keep pairing details private.

1. On the store PC, open **Reports → Host Terminal** (**Ctrl+Shift+H**). Select the store PC’s address reachable from the other PC. `127.0.0.1` works only on the same computer.
2. For extra tills, check **Allow Store Checkout** before selecting **Start Host**. For management only, leave checkout disabled. Keep the host window open.
3. Choose the matching row below. Transfer the copied pairing details privately to the other PC.

| Purpose | Store PC | Other PC |
| --- | --- | --- |
| Extra till | **Copy Store Pairing** | **Reports → LAN Connect** → name the lane (for example, Till 2) → **Paste Store Pairing** → **Connect to Host** |
| Home or office management | **Copy Remote Pairing** | **Reports → Remote Connection** (**Ctrl+Shift+J**) → **Paste Pairing Details** → **Connect / Refresh** |

4. Verify the store name and business date, then compare an item’s price and quantity with the main PC. Repeat for each additional lane using a distinct station name. Configure the printer and drawer separately at each lane.

If pairing fails, confirm the host is still running, the address is reachable and the pairing type matches the window. Copy fresh details from the running host. A manager connection cannot ring sales. Never open the store database directly over a shared drive.

## Pair the website with kPOS on the store PC

Use **kPOS 0.1.9 or later** and **Mountain Dew Liquor Server v1.0.17 or later** under the same Windows account. The website starts its own stock connection. You can close the register and Host Terminal after setup. Leave the website server running.

With automatic pairing, open **Account → Register catalog → Review register catalog**. Check the totals before choosing **Use register catalog**. This lists all active register items except hidden products. Existing matches keep their website IDs. Unmatched older listings stay in the original file. Review again to add new barcodes or choose **Restore original list** to go back. Restoring the list leaves register edits in place.

Open **Edit** on a product to update the description, brand, type, size, shelf price and physical count. **On hand** includes reserved units. Category, pack label and picture are website details. Choose a JPEG, PNG or WebP up to 5 MB, or select **Use illustration**. Back up the server data folder including **product-uploads** and **website-recovery**. Save shelf changes before publishing a promotion. Active and scheduled offers can be canceled in the editor. If your session expires, sign back in there and retry.

For the original list, use **Show all → Unmatched only** in a department. In automatic pairing mode, review an unused barcode in the editor and check the product and pack before linking.

1. Install [kPOS](https://github.com/JohnnKim/kPOS/releases/latest/download/kPOS-Setup.exe) and open the store register once. Check the store catalog, prices and counts in **Item Lookup**. If upgrading, stop the website first and back up both the register and the website data folder.
2. Download the Windows x64 ZIP from [Mountain Dew Liquor Server releases](https://github.com/JohnnKim/mountain-dew/releases/latest). Extract **all** files into a permanent folder. Run **Start Store.cmd** once to create the private data folder. Stop it with **Ctrl+C** before editing files.
3. Run **Link Email.cmd** in the website package to verify the order and admin inbox.
4. Import inventory.txt and vendor.txt in kPOS if you have not already imported the catalog. Automatic pairing uses unique item identifiers or exact product names and sizes. An existing mapping.csv takes precedence.
5. Run **Start Store with kPOS.cmd** from the extracted folder. It remembers the map and creates a private website key if needed. Keep the console open. Future starts can use **Start Store.cmd**. Use **Automatic Start.cmd** to enable or disable launch at Windows sign-in.
6. Open [the local storefront](http://127.0.0.1:4000). Compare a mapped product’s price and stock with **F3** in kPOS. Check a promotion if available. In [the catalog status response](http://127.0.0.1:4000/api/catalog), look for `"linked":true` and `"mode":"ready"`. Check again after closing the register. Allow a few seconds for refresh.

**Named sales** require updated builds of both programs. Open kPOS once before restarting the paired server. Website administrators can then use **Account > Set promotions**. Review or cancel the offers under **Current promotions** in kPOS. See [named sales](docs/Storefront.md#named-sales).

**Before taking orders**, finish [admin sign-in and order email setup](https://github.com/JohnnKim/mountain-dew#start-the-windows-server). A confirmed online request holds stock against other website orders for 60 minutes for pickups and 24 hours for deliveries. In-store sales can still use those units. Set goods aside and ring the sale once at pickup or delivery.

**Troubleshooting**

- **Optional manual map** — Check the filename is `mapping.csv`, not `mapping.csv.txt`. Use the private Server folder, outside the extracted program folder. If you previously configured a custom `kposMapFile`, check that path too.
- **Link unavailable** — Open the installed kPOS once under the same Windows account. Stop any manual website listener using port 48171, then restart **Start Store with kPOS.cmd**. Keep this port private. Never paste LAN or remote pairing credentials into website settings.
- **Stock confirmation needed** — During a connection outage, a recent snapshot can support callback requests for up to 15 minutes. These requests reserve nothing. Check stock and contact the customer before fulfillment. After that window the site allows browsing only until reconnection.
- **Upgrading or restoring** — Stop the server first. Back up the private Server folder and kPOS data separately. Extract the new server into a fresh folder, launch it as the same user and repeat step 6. If you moved the launcher, recreate the sign-in shortcut with **Automatic Start.cmd**.

## Reference

- [Website stock and order holds](docs/Storefront.md)
- [Keyboard shortcuts and hardware checks](docs/Hardware-Testing.md)
- [Purchasing, reports and backups](docs/Register.md#order-and-receive-stock)
- [Build, test and navigate the source](CONTRIBUTING.md)
- [Open issues](https://github.com/JohnnKim/kPOS/issues) · [Release history](https://github.com/JohnnKim/kPOS/releases)

The app targets Windows 10 version 1809 and later on x64. The automated Windows build runs on Windows Server. Test the intended Windows version, router, printer and drawer before using a live register.


### Website pickup and delivery

Use **Reports > Pickup & Delivery** (Ctrl+Shift+O) on the host register. Current orders show the reference, customer, hold deadline, items, notes and delivery information. History shows completed, cancelled and expired orders. Ring up a sale once, then mark it completed. Cancelling or expiring a hold releases online availability without changing physical counts. Offline stock checks arrive by email and do not reserve merchandise.
