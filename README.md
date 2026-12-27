# kPOS

[![Windows build and tests](https://github.com/JohnnKim/kPOS/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/JohnnKim/kPOS/actions/workflows/windows.yml)
[![Latest release](https://img.shields.io/github/v/release/JohnnKim/kPOS?label=Windows%20x64&color=267e80)](https://github.com/JohnnKim/kPOS/releases/latest)

kPOS is a Windows point-of-sale system for independent liquor stores. Ring up sales, track inventory by bottle or case, and receive supplier orders. Additional tills share the store register’s data, and managers can check stock and prepare orders from home.

**[Download Windows installer](https://github.com/JohnnKim/kPOS/releases/latest/download/kPOS-Setup.exe)** · [Release notes](https://github.com/JohnnKim/kPOS/releases/latest) · [Register guide](docs/Register.md) · [Report a bug](https://github.com/JohnnKim/kPOS/issues/new/choose)

![kPOS training register showing four sample items, the sale total, and keyboard shortcuts](docs/images/register.png)

## Set up a register

1. Run **kPOS-Setup.exe** on Windows 10 (1809 or later) or Windows 11 x64. Setup includes .NET and can create a new database.
2. Open **Catalog (F8)** to add products or [import inventory.txt and vendor.txt](docs/Register.md#import-a-liquorpos-catalog). Check prices and counts in **Item Lookup (F3)**.
3. Review taxes in **Settings**. Under **Printer / Drawer**, use capture mode to preview receipts, then [test your hardware](docs/Hardware-Testing.md).
4. Run a sale in [Training](docs/Register.md#practice-without-changing-store-records) and complete the [store checklist](docs/Store-Acceptance.md) before taking payments. Process cards on the separate payment terminal.

**Upgrading from 0.1.2?** Training shares live records in that version. Avoid Reset Test Day until you upgrade.

For updates, open **Settings > Updates > Check for Updates > Install and Restart**. Back up store data before upgrading.

## Pair another PC

Install the same kPOS version on both PCs. The **host** is the store computer with the live database. Use a private store network for checkout and a private VPN connection for off-site access. Keep pairing details private.

1. On the store PC, open **Reports > Host Terminal** (**Ctrl+Shift+H**). Select the store PC’s address reachable from the other PC. `127.0.0.1` works only on the same computer.
2. For extra tills, check **Allow Store Checkout** before selecting **Start Host**. For management only, leave checkout disabled. Keep the host window open.
3. Choose the matching row below. Transfer the copied pairing details privately to the other PC.

| Purpose | Store PC | Other PC |
| --- | --- | --- |
| Extra till | **Copy Store Pairing** | **Reports > LAN Connect** > name the lane (for example, Till 2) > **Paste Store Pairing** > **Connect to Host** |
| Home or office management | **Copy Remote Pairing** | **Reports > Remote Connection** (**Ctrl+Shift+J**) > **Paste Pairing Details** > **Connect / Refresh** |

4. Verify the store name and business date, then compare an item’s price and quantity with the main PC. Repeat for each additional lane using a distinct station name. Configure the printer and drawer separately at each lane.

If pairing fails, confirm the host is still running, the address is reachable and the pairing type matches the window. Copy fresh details from the running host. A manager connection cannot ring sales. Never open the store database directly over a shared drive.

Connected tills need the host online to finish a sale. See [store terminals](docs/Store-Terminals.md) or [remote access](docs/Home-Terminal.md) for connection details.

## Pair the website with kPOS on the store PC

1. Use kPOS 0.1.9 or later and the [Windows storefront server](https://github.com/JohnnKim/mountain-dew#start-the-windows-server) under the same Windows account. Open the live register once.
2. Stop the website with **Ctrl+C**, then run **Start Store with kPOS.cmd**. Keep the server running. You can close kPOS and Host Terminal.
3. Compare a product's price and stock with **F3**. If they disagree, check [catalog matching and connection status](https://github.com/JohnnKim/mountain-dew#automatic-kpos-connection-on-the-same-pc).

### Website pickup and delivery

Open **Reports > Pickup & Delivery (Ctrl+Shift+O)** on the host. Set aside confirmed orders because in-store sales can still use held stock. Ring up the sale once, then mark the order complete.

Online holds last **60 minutes for pickup** and **24 hours for delivery**. Cancellation or expiry releases the hold. Requests marked **Stock confirmation needed** reserve nothing. Check stock and call the customer first.

## Reference

- [Purchasing, reports and backups](docs/Register.md#order-and-receive-stock)
- [Website stock, promotions and holds](docs/Storefront.md)
- [Build and test kPOS](CONTRIBUTING.md)
