# kPOS

[![Windows build and tests](https://github.com/JohnnKim/kPOS/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/JohnnKim/kPOS/actions/workflows/windows.yml)
[![Latest release](https://img.shields.io/github/v/release/JohnnKim/kPOS?label=Windows%20x64&color=267e80)](https://github.com/JohnnKim/kPOS/releases/latest)

kPOS is a Windows point-of-sale system for independent liquor stores. Ring up sales, track inventory by bottle or case, and receive supplier orders. Additional tills share the store register’s data, and managers can check stock and prepare orders from home.

**[Download Windows installer](https://github.com/JohnnKim/kPOS/releases/latest/download/kPOS-Setup.exe)** · [Release notes](https://github.com/JohnnKim/kPOS/releases/latest) · [Register guide](docs/Register.md) · [Report a bug](https://github.com/JohnnKim/kPOS/issues/new/choose)

![kPOS training register showing four sample items, the sale total, and keyboard shortcuts](docs/images/register.png)

**Before going live**, complete the [store acceptance checklist](docs/Store-Acceptance.md). The development build separates store and [training registers](docs/Register.md#practice-without-changing-store-records). The published v0.1.2 installer still shares records. Never use Reset Test Day on that version with real sales.

## Set up a register

1. Run **kPOS-Setup.exe** on a 64-bit Windows PC. Choose the installation folder and whether to add a desktop shortcut. Setup includes the .NET runtime. A new store can start without an existing database.
2. Open **Item Lookup** with **F3** to check stock, or **Catalog** with **F8** to manage products. For an existing LiquorPOS catalog, follow the [import steps](docs/Register.md#import-a-liquorpos-catalog).
3. Open **Settings → Printer / Drawer**. Start with capture mode to check receipt output before connecting devices.

To update, use **Settings → Updates → Check for Updates → Install and Restart**. Updates are manual. kPOS backs up the database before a schema upgrade.

## Choose a workstation

| Where you work | Open | What you can do |
| --- | --- | --- |
| Main store PC | [Register](docs/Register.md) | Sell, manage products and promotions, receive stock, run reports and close the day. |
| Another checkout lane | [Reports → LAN Connect](docs/Store-Terminals.md) | Use the same register interface with shared prices and stock, plus a local printer and drawer. |
| Home or office | [Reports → Remote Connection](docs/Home-Terminal.md) | Review sales, check availability, manage orders and download backups. |

For either connection, start **Reports → Host Terminal** on the main store PC first. Connected tills need the host online to complete checkout. Card payments are processed on a separate payment terminal.

## Reference

- [Website stock and order holds](docs/Storefront.md)
- [Keyboard shortcuts and hardware checks](docs/Hardware-Testing.md)
- [Purchasing, reports and backups](docs/Register.md#order-and-receive-stock)
- [Build, test and navigate the source](CONTRIBUTING.md)
- [Open issues](https://github.com/JohnnKim/kPOS/issues) · [Release history](https://github.com/JohnnKim/kPOS/releases)

The app targets Windows 10 version 1809 and later on x64. The automated Windows build runs on Windows Server. Test the intended Windows version, router, printer and drawer before using a live register.
