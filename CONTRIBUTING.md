# Building, Testing & Releasing

Contributions, bug fixes, and pull requests are welcome. This guide covers the branch workflow, build and test commands, and release process for Keys In Loot. For gameplay docs and math details, see [README.md](README.md) and [docs/how-it-works.md](docs/how-it-works.md).

## Pull requests

Direct pushes to `main` are blocked. Open a pull request from a branch off up-to-date `main`:

1. Create a short-lived branch using `feat/*`, `fix/*`, `refactor/*`, `docs/*`, `chore/*`, or `release/*`.
2. Run the build and test commands below locally before pushing.
3. Open a pull request against `main` using the PR template (`Summary`, `Why`, and `Testing`).
4. Wait for the required `Build, Test & Verify Package (.NET 10)` check to pass, then squash-merge to keep `main` history linear.

For larger balance or architecture changes, open an issue first so we can align on the approach before you write code.

## Prerequisites

- `.NET 10` SDK
- PowerShell 7 (`pwsh`) for `release.ps1`
- Optional: a local SPT `5.0.x` installation (or `SPT_Data` assets directory) if you want to run live `SPT_Data` parity tests (strictly read-only)

The root solution (`KeysInLoot.slnx`) includes both `KeysInLoot` and `KeysInLoot.Tests`, so `dotnet` commands can target it directly from the repository root.

## Project structure

- `KeysInLoot/KeysInLootPlugin.cs`: Mod metadata (`IModMetadata` + `IModBlazorMetadata`) plus early (`499900`) and post-load (`1000000`) SPT startup plugins.
- `KeysInLoot/Core/`: Centralized constants (`BalanceConstants.cs`), key catalog hydration (`KeyCatalog.cs`), config loading/resolution/validation (`ConfigLoader.cs`, `ConfigLoader.Resolution.cs`, `ConfigLoader.Validation.cs`, `ConfigModels.cs`), raid snapshots and solo/FIKA route tracking (`RaidSnapshot.cs`, `RaidSnapshotProvider.cs`, `SessionRouteTracker.cs`, `SessionRoutePayloadParser.cs`), Bad-Luck Protection state and raid-end evaluation (`BadLuckStateStore.cs`, `BadLuckRaidOutcomeEvaluator.cs`), and the 3-stage `WeightPipeline.cs`.
- `KeysInLoot/Features/`: Container calibration (`ContainerLootFeature.cs`, `ContainerGridFeature.cs`), loose world spawns (`LooseLootFeature.cs`), economy blacklists (`EconomyFeature.cs`), and smart weight rules (`LevelProgressionFeature.cs`, `HomeMapAffinityFeature.cs`, `OwnedKeyDampeningFeature.cs`, `ActiveQuestBoostFeature.cs`, `WishlistKeyBoostFeature.cs`, `QuestBadLuckFeature.cs`).
- `KeysInLoot/Diagnostics/`: Opt-in `debugLogs` pre-raid loot receipt lifecycle and isolated Harmony bridge (`RaidLootReceiptFeature.cs`), receipt summary/rule/resolution partials (`RaidLootReceiptFeature.Summary.cs`, `RaidLootReceiptFeature.RulesAndKeys.cs`, `RaidLootReceiptFeature.Resolution.cs`), and thread-scoped telemetry (`RaidReceiptContext.cs`).
- `KeysInLoot/Web/`: SPT Server Information Center (SIC) integration compiled into `KeysInLoot.dll` via `Microsoft.NET.Sdk.Razor` (`SPTushonka.Server.Web` compile-time only with `PrivateAssets="all"` and `ExcludeAssets="runtime"`): decoupled reusable SIC shell (`Web/Shell/`), 3-tab Blazor config page (`Web/Pages/`), comment-preserving `config.user.jsonc` persistence and atomic runtime reload (`KeysInLootConfigService.cs`), and built-in `/configs` registration (`KeysInLootConfigEditorProvider.cs`).

## Build and test

Build the solution (`Release`):

```powershell
dotnet build KeysInLoot.slnx -c Release
```

Run unit, JSON Schema, and synthetic-fixture simulation tests (~3s, no SPT install required; live SPT tests report `Skipped`):

```powershell
dotnet test KeysInLoot.slnx -c Release
```

Run the optional read-only live `SPT_Data` and whole-raid `LocationLootGenerator` parity suite (verifies live catalog parity, per-family container rates, split rarities, loose spawn splits and cap hits, single-copy / `SafeBank` / Safe-Common guardrails, spawned-key ledger, and 1:1 parity with `RaidLootReceiptFeature` receipts):

```powershell
$env:SPT_DATA_PATH = "C:\Path\To\SPT\SPT_Runtime\SPT_Data"
dotnet test KeysInLoot.slnx -c Release
```

## Packaging and version bumps

Verify schemas, version parity, Release tests, compiled DLL PE metadata (`AssemblyVersion`, `FileVersion`, `ProductVersion`, and `ModMetadata.Version` IL), and the strict 6-file `SPT_Runtime/user/mods/KeysInLoot/` zip allowlist without publishing:

```powershell
.\release.ps1 -PackageOnly
```

To bump the version and publish a new GitHub Release:

1. From a `release/<X.Y.Z>` branch off `main`, run `.\release.ps1 -BumpVersion <X.Y.Z>` (bare SemVer, for example `2.0.1`). This updates `KeysInLoot/KeysInLoot.csproj`, `KeysInLoot/Core/BalanceConstants.cs`, `README.md`, and `.github/ISSUE_TEMPLATE/bug_report.yml`, and prepends a new `## [<X.Y.Z>]` section at the top of `CHANGELOG.md` above previous releases.
2. Replace the scaffolded `<!-- TODO ... -->` marker under `## [<X.Y.Z>]` in `CHANGELOG.md` with release notes strictly for that version.
3. Run `.\release.ps1 -PackageOnly` to confirm schemas, version sync, tests, DLL metadata, and `KeysInLoot-<X.Y.Z>.zip` locally.
4. Commit on a release branch, squash-merge via PR to `main`, and fast-forward local `main` (`git checkout main && git pull --ff-only`), then publish by triggering the **CI & Release** GitHub Actions workflow (`workflow_dispatch` on `main`), running `.\release.ps1`, or pushing tag `<X.Y.Z>` from `main` (`git tag <X.Y.Z> && git push origin <X.Y.Z>`). CI builds and verifies the archive once, publishes only the isolated `## [<X.Y.Z>]` notes, and appends the VirusTotal scan link automatically.
