# Store acceptance checklist

Record the build, Windows version, display scaling, device models, date and outcome for each run. Use a disposable copy of the store data and a test payment terminal. Keep records, pairing details and backups private.

## Before a live-store candidate

- [ ] Start a new store with no sample products. Open training separately, ring a sale, reset the practice day, then reopen the store. Verify that its receipts, stock and closeout are unchanged and test-day reset is unavailable there. See [#61](https://github.com/JohnnKim/kPOS/issues/61).
- [ ] Upgrade a copy of the previous store installation. Compare product counts, outstanding orders, sales by date, tax settings and the last closeout before and after the upgrade.
- [ ] Export a database backup, restore it into a separate empty test folder and reopen it. Compare the latest receipt, stock, outstanding orders and closeout totals. Verify that a failed download leaves the last good backup intact.

## On the target equipment

- [ ] Test setup and restart on each supported store PC. For Windows 10, run [the acceptance script](../scripts/Test-Windows10.ps1) on Windows 10 itself with the extracted executable.
- [ ] Follow the [hardware checks](Hardware-Testing.md) on each lane. Include cash, an externally approved card payment, a refund, a reprint and a printer disconnect.
- [ ] Use [three tills on the store router](Store-Terminals.md). Start with a known count, sell and return units on different tills, then compare every receipt and the final on-hand count with the expected values.
- [ ] Interrupt a checkout confirmation on a test till. Reconnect to the original host and retry the same payment. Verify one recorded sale, one stock movement and one automatic drawer request.
- [ ] Use [Remote Connection](Home-Terminal.md) to review a partial delivery while another station receives it. Verify that the stale edit fails and the new count appears before retry.
- [ ] Close the day on the host. Reconcile all receipts, discounts, taxes, refunds, lottery entries and drawer expenses against a separately calculated total. Reopen the archive and verify the same totals.

Record any failed checks as issues with reproduction steps and anonymized evidence. Keep untested checks open.
