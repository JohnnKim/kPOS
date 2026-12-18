# Website inventory

The optional website connection runs with **Reports → Host Terminal**. It is off unless the kPOS process receives a 64-digit hexadecimal `KPOS_WEB_KEY`. Set it privately, choose a different port for the regular terminal host, then restart kPOS and start hosting.

Only the website server should use this key. It can read active barcode, unit price in cents and available quantity, request temporary online holds, or release them. Its HTTP listener binds only to 127.0.0.1 port 48171. Use a private encrypted tunnel if the site runs elsewhere. Do not forward this port on the router.

Online availability uses the same counts, receipts, sales and returns as ordering. An unknown count is unavailable. A successful request holds units against other online orders for 30 minutes in the register database. The hold does not change physical inventory or prevent a cashier from selling the item. Set the goods aside when the email arrives and ring them up once at fulfillment.

See the [website setup and barcode mapping instructions](https://github.com/JohnnKim/mountain-dew#connect-to-kpos). Stopping the host disconnects the storefront.
