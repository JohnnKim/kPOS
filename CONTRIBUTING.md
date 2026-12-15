# Working on kPOS

Use Windows x64 and the .NET SDK selected by [global.json](global.json). The application uses Windows Forms and SQLite. Run these commands from the repository root in PowerShell.

## Build and test

```powershell
dotnet restore tests/kPOS.Tests --locked-mode
dotnet build tests/kPOS.Tests -c Release --no-restore -warnaserror
dotnet test --project tests/kPOS.Tests -c Release --no-build
```

For a focused run, append `--filter "FullyQualifiedName~PurchasingTests"` to the test command. Use in-memory databases or temporary folders with training data. Keep store databases, exports, pairing details and customer information out of tests and screenshots.

## Find the code

[Program.cs](Program.cs) selects the startup mode. [kPOS.csproj](kPOS.csproj) builds the desktop application.

| Directory | Responsibilities |
| --- | --- |
| [Register](src/Register) | Ticket, keyboard commands, taxes, checkout and receipts |
| [Catalog](src/Catalog) | Products, barcode labels, imports and promotions |
| [Orders](src/Orders) | Order worksheet, purchase orders, invoices and receiving |
| [Data](src/Data) | SQLite storage, stock movements, sales ledger and archives |
| [Terminals](src/Terminals) | Host, LAN checkout, remote management, live updates and recovery |
| [Reports](src/Reports) | Transactions, expenses, reports and closeout |
| [UI](src/UI) | Shared Windows Forms controls and scaling |
| [Windows](src/Windows) | Installation, settings, updates, printing and data folders |
| [Tests](tests/kPOS.Tests) | Regression, database, terminal and Windows UI tests |

## Submit a change

- For a bug, describe the steps and add a test that reproduces the failure.
- For layout changes, check small and large windows. For network changes, check disconnect and retry behavior.
- Include the commands you ran and identify any hardware checks still outstanding. Use anonymized examples in public issues and pull requests.

## Verify a Windows package

Use the [store acceptance checklist](docs/Store-Acceptance.md) to track checks that require a store installation or physical equipment.

Run with PowerShell 7 in a disposable test environment. Choose a fresh output folder for each run.

```powershell
$out = Join-Path $env:TEMP ("kpos-check-" + [guid]::NewGuid())
pwsh -NoProfile -File scripts/Publish-Windows.ps1 -Version 0.0.1 -OutputDirectory $out
```

The [Windows workflow](.github/workflows/windows.yml) builds, tests and exercises the packaged executable. Pushing a version tag such as `v1.2.3` also triggers publication after verification. Use the local command for a dry run.

For Windows 10 acceptance, run [Test-Windows10.ps1](scripts/Test-Windows10.ps1) on the target PC with `-Executable` pointing to the extracted application. Check [printer and drawer behavior](docs/Hardware-Testing.md) on the actual devices.
