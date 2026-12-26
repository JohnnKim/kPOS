# Website inventory

## Automatic link on the store PC

Open the installed register once after updating. The website pairs exact matches automatically unless you have supplied a verified mapping.csv. Stop the server and run **Start Store with kPOS.cmd** once. The website starts a separate local stock worker and retries after worker failures. Closing the register or Host Terminal leaves this worker running. Stop the website server before moving the database or restoring a backup.

**Automatic Start.cmd** optionally launches the server at Windows sign-in. It does not install a system service. LAN checkout and remote connections still require Host Terminal.

When stock goes offline, the website can accept callback requests for up to 15 minutes from its last successful check. These have no hold. Staff must verify prices and stock before calling the customer. After 15 minutes browsing remains available while the website server is online.

## Manual link

The optional manual website connection runs with **Reports → Host Terminal**. It is off unless the kPOS process receives a 64-digit hexadecimal `KPOS_WEB_KEY`. Set it privately, choose a different port for the regular terminal host, then restart kPOS and start hosting.

Only the website server should use this key. It can read active barcode, unit price in cents and available quantity, request or release temporary online holds, and write named promotions. Protect it like an administrator credential. Its HTTP listener binds only to 127.0.0.1 port 48171. Use a private encrypted tunnel if the site runs elsewhere. Do not forward this port on the router.

## Named sales

Stop the website, back up the store, update both programs and open kPOS once to migrate the database to version 20. Restart the paired website. Administrators can use **Account > Set promotions** to send a named percentage discount or fixed price for up to 100 matched items. The register checks the shelf prices and discount permissions before saving the group. An offer replaces an existing one with the same product and dates. The lowest active price wins.

Review scheduled offers in **Set Promotions > Current promotions** in kPOS. Cancel there if needed. Check this list before retrying a website request that timed out. Promotions follow the open register business date, including after midnight.

## Order holds

Online availability uses the same counts, receipts, sales and returns as ordering. An unknown count is unavailable. A successful request holds units against other online orders for 60 minutes for pickups and 24 hours for deliveries in the register database. The hold does not change physical inventory or prevent a cashier from selling the item. Set the goods aside when the email arrives and ring them up once at fulfillment.

See the [website setup and barcode mapping instructions](https://github.com/JohnnKim/mountain-dew#automatic-kpos-connection-on-the-same-pc). Stopping a manual host interrupts live stock updates.


### Website pickup and delivery

Use **Reports > Pickup & Delivery** (Ctrl+Shift+O) on the host register. Current orders show the reference, customer, hold deadline, items, notes and delivery information. History shows completed, cancelled and expired orders. Ring up a sale once, then mark it completed. Cancelling or expiring a hold releases online availability without changing physical counts. Offline stock checks arrive by email and do not reserve merchandise.
