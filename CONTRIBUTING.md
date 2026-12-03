# Building, Testing & Releasing

Developer workflow for building, testing, and packaging Keys In Loot. For gameplay docs and math details, see [README.md](README.md) and [docs/how-it-works.md](docs/how-it-works.md).

## Prerequisites

- `.NET 10` SDK
- PowerShell 7 (`pwsh`) for `release.ps1`
- Optional: a local SPT `4.1.x` installation if you want to run live `SPT_Data` parity tests (strictly read-only)

No root `.sln` or `.slnx` exists, so `dotnet` commands target the `.csproj` files directly.

## Build and test

Build the server mod (`Release`):

```powershell
dotnet build .\KeysInLoot\KeysInLoot.csproj -c Release
```

Run unit, JSON Schema, and golden-fixture simulation tests (~3s, no SPT install required; live SPT tests report `Skipped`):

```powershell
dotnet test .\KeysInLoot.Tests\KeysInLoot.Tests.csproj -c Release
```

Run the optional read-only live `SPT_Data` and whole-raid `LocationLootGenerator` parity suite (verifies live catalog parity, per-family container rates, split rarities, loose spawn splits and cap hits, single-copy / `SafeBank` / Safe-Common guardrails, spawned-key ledger, and 1:1 parity with `RaidLootReceiptFeature` receipts):

```powershell
$env:SPT_DATA_PATH = "C:\Path\To\SPT\SPT_Runtime\SPT_Data"
dotnet test .\KeysInLoot.Tests\KeysInLoot.Tests.csproj -c Release
```

## Packaging and version bumps

Verify schemas, version parity, Release tests, compiled DLL PE metadata (`AssemblyVersion`, `FileVersion`, `ProductVersion`, and `ModMetadata.Version` IL), and the strict 6-file `SPT_Runtime/user/mods/KeysInLoot/` zip allowlist without publishing:

```powershell
.\release.ps1 -PackageOnly
```

To bump the version and publish a new GitHub Release:

1. Run `.\release.ps1 -BumpVersion <X.Y.Z>` (bare SemVer, for example `2.0.1`). This updates `KeysInLoot/KeysInLoot.csproj`, `KeysInLoot/Core/BalanceConstants.cs`, `README.md`, and `.github/ISSUE_TEMPLATE/bug_report.yml`, and prepends a new `## [<X.Y.Z>]` section at the top of `CHANGELOG.md` above previous releases.
2. Replace the scaffolded `<!-- TODO ... -->` marker under `## [<X.Y.Z>]` in `CHANGELOG.md` with release notes strictly for that version.
3. Run `.\release.ps1 -PackageOnly` to confirm schemas, version sync, tests, DLL metadata, and `KeysInLoot-<X.Y.Z>.zip` locally.
4. Commit and push to `main`, then publish via `.\release.ps1`, pushing tag `<X.Y.Z>` (`git tag <X.Y.Z> && git push origin <X.Y.Z>`), or triggering the **CI & Release** GitHub Actions workflow (`workflow_dispatch`). CI builds and verifies the archive once, publishes only the isolated `## [<X.Y.Z>]` notes, and appends the VirusTotal scan link automatically.
