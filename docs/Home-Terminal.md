# Remote Connection

Use **Remote Connection** to manage a store from a home or office PC. A remote key allows inventory changes, purchasing and database downloads. Give it only to trusted managers. For an extra checkout lane, use [LAN Connect](Store-Terminals.md).

## Pair the two PCs

1. On the store PC, open **Reports → Host Terminal** (**Ctrl+Shift+H**). Select the private network address. Use `127.0.0.1` only for a test on the same PC.
2. Choose **Start Host**, then **Copy Remote Pairing**. Keep the host window open and transfer the pairing details privately.
3. On the management PC, open **Reports → Remote Connection** (**Ctrl+Shift+J**) or run `kPOS.exe --remote`. The standalone window needs no local store database.
4. Choose **Paste Pairing Details → Connect / Refresh**. Confirm the store name and business date before changing stock.

For a launcher, place `Start-Remote-Connection.cmd` beside the extracted `kPOS.exe`. The older `Start-Home-Terminal.cmd` and `--home` still open the same window.

## Check stock and records

| View | What to check |
| --- | --- |
| Availability | Filter by low stock, out of stock or items without a count. Results are paged in groups of 100. |
| Item Catalog | Review packs, costs, pricing, suppliers, counts, deliveries and item history. |
| Sales Records | Review transactions, closeouts and sales by terminal. |
| Suppliers | Check vendor contacts and account details. |
| Store Status | Check response time and named connections. A connection goes idle after 45 seconds without a heartbeat or request. |

**Live Data** updates store information automatically. Application updates remain manual in **Settings → Updates**.

## Place an order or ask for approval

**Order directly.** Open **Orders**, select the distributor and adjust **Order Units**. Changes save to the store worksheet. Review **Purchase Order → Place Order**, then export or print the order for the supplier. Use **Receive Order** for partial or complete deliveries. **Retry Unconfirmed** resumes an interrupted placement or receipt.

**Ask the store to review.** Choose **Request Order** for one item, or use **Add to Order** and review up to 100 different items in **Order Requests**. Enter selling units. The host can choose **Add to Order Draft** or **Decline Request**. Approval adds the units once to the existing draft. If the combined quantity would exceed 999,999, reduce the draft and retry approval.

If a request loses confirmation, reconnect to the original store and choose **Retry Request**. kPOS keeps the unconfirmed request across restarts and reuses its IDs. Avoid creating a second request for those items. Enable **Order sound** for audible confirmation.

## Backup and connection checks

**Download Backup** saves a database ZIP on the management PC. Keep it private. A checkout key cannot download this backup.

- **Green** means connected, **amber** means checking, **red** means disconnected and **gray** means off. If disconnected, check that the store PC is awake and hosting.
- On a separate network, establish a private VPN first. Select the host’s private IPv4 or Tailscale address. Allow only the intended devices on the selected TCP port (default 17443). Keep the host off the public internet.
- Pairing checks the host certificate. Restarting the host generates new keys and a new certificate. Copy fresh pairing details after a restart. The certificate lasts 30 days.
- Closing the host or register prompts before stopping hosting. The host runs while the application is open.
