#Requires -Version 7.0
param(
    [switch]$Overwrite,
    [switch]$PackageOnly,
    [string]$TagName,
    [string]$BumpVersion,
    [string]$ZipPath
)
$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($repoRoot)) {
    $repoRoot = (Get-Location).ProviderPath
}

$csprojPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot", "KeysInLoot.csproj")
$testCsprojPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot.Tests", "KeysInLoot.Tests.csproj")
$pluginPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot", "KeysInLootPlugin.cs")
$constantsPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot", "Core", "BalanceConstants.cs")
$changelogPath = [System.IO.Path]::Combine($repoRoot, "CHANGELOG.md")
$readmePath = [System.IO.Path]::Combine($repoRoot, "README.md")
$bugReportTemplatePath = [System.IO.Path]::Combine($repoRoot, ".github", "ISSUE_TEMPLATE", "bug_report.yml")
$distRootPath = [System.IO.Path]::Combine($repoRoot, "dist")
$distModPath = [System.IO.Path]::Combine($distRootPath, "SPT_Runtime", "user", "mods", "KeysInLoot")
$configJsoncPath = [System.IO.Path]::Combine($repoRoot, "config.jsonc")
$catalogJsoncPath = [System.IO.Path]::Combine($repoRoot, "data", "key_catalog.jsonc")
$configSchemaPath = [System.IO.Path]::Combine($repoRoot, "schemas", "config.schema.json")
$catalogSchemaPath = [System.IO.Path]::Combine($repoRoot, "schemas", "key_catalog.schema.json")

$semverPattern = '^(\d+\.\d+\.\d+)(?:-[0-9A-Za-z.-]+)?$'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

function Update-VersionedFile {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string]$Pattern,
        [Parameter(Mandatory = $true)][string]$Replacement,
        [Parameter(Mandatory = $true)][string]$Description,
        [int]$MinMatches = 1
    )

    if (-not (Test-Path -LiteralPath $FilePath)) {
        throw "Required versioned file not found: '$FilePath'"
    }

    $content = [System.IO.File]::ReadAllText($FilePath, [System.Text.Encoding]::UTF8)
    $matchCount = [regex]::Matches($content, $Pattern).Count
    if ($matchCount -lt $MinMatches) {
        throw "Failed to update $Description in '$FilePath': expected at least $MinMatches match(es), found $matchCount."
    }

    $updated = [regex]::Replace($content, $Pattern, $Replacement)
    [System.IO.File]::WriteAllText($FilePath, $updated, $utf8NoBom)
}

if (-not [string]::IsNullOrWhiteSpace($BumpVersion)) {
    if ($Overwrite -or $PackageOnly -or -not [string]::IsNullOrWhiteSpace($TagName) -or -not [string]::IsNullOrWhiteSpace($ZipPath)) {
        throw "-BumpVersion cannot be combined with -Overwrite, -PackageOnly, -TagName, or -ZipPath."
    }

    $newVersion = $BumpVersion.Trim()
    if ($newVersion.StartsWith("v", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Pass bare SemVer to -BumpVersion without a leading 'v' (e.g. '2.0.1', not '$newVersion')."
    }
    if ($newVersion -notmatch $semverPattern) {
        throw "Invalid SemVer '$newVersion' for -BumpVersion (expected X.Y.Z or X.Y.Z-prerelease, e.g. '2.0.1')."
    }

    if (-not (Test-Path -LiteralPath $changelogPath)) {
        throw "Required CHANGELOG.md not found at '$changelogPath'."
    }
    $existingChangelog = [System.IO.File]::ReadAllText($changelogPath, [System.Text.Encoding]::UTF8)
    $escapedNewVer = [regex]::Escape($newVersion)
    if ($existingChangelog -match "(?m)^## \[$escapedNewVer\](?:\s|$)") {
        throw "CHANGELOG.md already contains a section for '## [$newVersion]'. Refusing to duplicate release notes."
    }

    Write-Host "Bumping KeysInLoot version to $newVersion across all version-bearing files..."

    # 1. KeysInLoot.csproj (<Version> -> AssemblyVersion, FileVersion, InformationalVersion, zip name, CI tag match)
    Update-VersionedFile `
        -FilePath $csprojPath `
        -Pattern '(<Version>)[^<]+(</Version>)' `
        -Replacement "`${1}$newVersion`${2}" `
        -Description "<Version>"

    # 2. BalanceConstants.cs (ModVersion -> ModMetadata.Version IL for SPT Server, Forge DllMetadataReader, updaters & console log)
    Update-VersionedFile `
        -FilePath $constantsPath `
        -Pattern '(public const string ModVersion\s*=\s*")[^"]+(";)' `
        -Replacement "`${1}$newVersion`${2}" `
        -Description "BalanceConstants.ModVersion"

    # 3. README.md (download archive name and startup console log examples)
    Update-VersionedFile `
        -FilePath $readmePath `
        -Pattern 'KeysInLoot-\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?\.zip' `
        -Replacement "KeysInLoot-$newVersion.zip" `
        -Description "README download archive filename"
    Update-VersionedFile `
        -FilePath $readmePath `
        -Pattern '\[KeysInLoot\] Ready v\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?' `
        -Replacement "[KeysInLoot] Ready v$newVersion" `
        -Description "README console banner version" `
        -MinMatches 1

    # 4. Bug report issue template (mod-version placeholder only)
    Update-VersionedFile `
        -FilePath $bugReportTemplatePath `
        -Pattern '(?s)(id:\s*mod-version\b.*?placeholder:\s*")[^"]+(")' `
        -Replacement "`${1}$newVersion`${2}" `
        -Description "bug_report.yml mod-version placeholder"

    # 5. CHANGELOG.md (prepend a new, isolated section above previous releases)
    $eol = if ($existingChangelog.Contains("`r`n")) { "`r`n" } else { "`n" }
    $sectionHeaderRegex = [regex]::new('(?m)^## \[')
    $firstHeadingMatch = $sectionHeaderRegex.Match($existingChangelog)
    if (-not $firstHeadingMatch.Success) {
        throw "Could not find an existing '## [...]' release heading in '$changelogPath'."
    }
    $newSection = @(
        "## [$newVersion]"
        ""
        "> **SPT ``4.1.x`` (``.NET 10``) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**"
        "> Extract ``KeysInLoot-$newVersion.zip`` directly into your SPT root folder (the folder containing ``EscapeFromTarkov.exe`` and ``SPT_Runtime/``, creating ``SPT_Runtime/user/mods/KeysInLoot/``)."
        ""
        "### Changes"
        "<!-- TODO: Replace this line with accurate release notes for $newVersion before releasing -->"
        ""
        ""
    ) -join $eol
    $updatedChangelog = $existingChangelog.Substring(0, $firstHeadingMatch.Index) + $newSection + $existingChangelog.Substring($firstHeadingMatch.Index)
    [System.IO.File]::WriteAllText($changelogPath, $updatedChangelog, $utf8NoBom)

    Write-Host "Updated version to $newVersion in:"
    Write-Host "  - KeysInLoot/KeysInLoot.csproj (<Version>)"
    Write-Host "  - KeysInLoot/Core/BalanceConstants.cs (ModVersion / ModMetadata.Version)"
    Write-Host "  - README.md (download zip & Ready v$newVersion banner)"
    Write-Host "  - .github/ISSUE_TEMPLATE/bug_report.yml (mod-version placeholder)"
    Write-Host "  - CHANGELOG.md (prepended separate ## [$newVersion] section)"
    Write-Host ""
    Write-Host "Next steps:"
    Write-Host "  1. Fill in accurate release notes under '## [$newVersion]' in CHANGELOG.md (remove the TODO marker)."
    Write-Host "  2. Run '.\release.ps1 -PackageOnly' to validate schemas, version sync, tests, DLL metadata, and zip."
    Write-Host "  3. Commit on a release branch, squash-merge via PR to main, run 'git checkout main && git pull --ff-only', then publish via CI workflow_dispatch (on main), '.\release.ps1', or 'git tag $newVersion && git push origin $newVersion'."
    exit 0
}

if (-not [string]::IsNullOrWhiteSpace($ZipPath) -and $PackageOnly) {
    throw "-ZipPath cannot be combined with -PackageOnly."
}

function ConvertFrom-JsoncToPureJson {
    param([Parameter(Mandatory = $true)][string]$FilePath)

    $opts = [System.Text.Json.JsonDocumentOptions]::new()
    $opts.CommentHandling = [System.Text.Json.JsonCommentHandling]::Skip
    $opts.AllowTrailingCommas = $true

    $raw = [System.IO.File]::ReadAllText($FilePath, [System.Text.Encoding]::UTF8)
    $doc = [System.Text.Json.JsonDocument]::Parse($raw, $opts)
    try {
        $ms = [System.IO.MemoryStream]::new()
        $writer = [System.Text.Json.Utf8JsonWriter]::new($ms)
        try {
            $doc.WriteTo($writer)
            $writer.Flush()
            return [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
        } finally {
            $writer.Dispose()
            $ms.Dispose()
        }
    } finally {
        $doc.Dispose()
    }
}

Write-Host "Validating config.jsonc and data/key_catalog.jsonc against Draft 2020-12 JSON Schemas..."
foreach ($pair in @(
    @{ Jsonc = $configJsoncPath; Schema = $configSchemaPath; Label = "config.jsonc" },
    @{ Jsonc = $catalogJsoncPath; Schema = $catalogSchemaPath; Label = "data/key_catalog.jsonc" }
)) {
    if (-not (Test-Path -LiteralPath $pair.Jsonc)) {
        throw "Required data file not found: $($pair.Jsonc)"
    }
    if (-not (Test-Path -LiteralPath $pair.Schema)) {
        throw "Required schema file not found: $($pair.Schema)"
    }
    $schemaRaw = [System.IO.File]::ReadAllText($pair.Schema, [System.Text.Encoding]::UTF8)
    if ($schemaRaw -match '\(\?[imsx-]+\)') {
        throw "Non-ECMA-262 inline regex flag found in '$($pair.Schema)'; use standard ECMA-262 character classes."
    }
    $pureJson = ConvertFrom-JsoncToPureJson -FilePath $pair.Jsonc
    if (-not (Test-Json -Json $pureJson -SchemaFile $pair.Schema)) {
        throw "JSON Schema validation failed for '$($pair.Label)' against '$($pair.Schema)'."
    }
}

Write-Host "Parsing version from $csprojPath..."
[xml]$project = Get-Content -LiteralPath $csprojPath -Raw -Encoding UTF8
$versionNode = $project.SelectSingleNode("/Project/PropertyGroup/Version")
$version = if ($null -ne $versionNode) { $versionNode.InnerText.Trim() } else { "" }
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Could not find <Version> in $csprojPath"
}
if ($version -notmatch $semverPattern) {
    throw "KeysInLoot.csproj <Version> '$version' is not valid SemVer (expected X.Y.Z or X.Y.Z-prerelease)."
}
$coreVersion = $matches[1]

Write-Host "Verifying ModMetadata.Version in $pluginPath..."
$pluginSource = Get-Content -LiteralPath $pluginPath -Raw -Encoding UTF8
if ($pluginSource -notmatch 'SemanticVersioning\.Version\s+Version\s*\{[^}]*\}\s*=\s*(?:new\s+SemanticVersioning\.Version|new)\(\s*([^)]+)\)') {
    throw "Could not parse ModMetadata.Version in $pluginPath"
}
$rawVersionExpr = $matches[1].Trim()
if ($rawVersionExpr -match '^"([^"]+)"$') {
    $metadataVersion = $matches[1].Trim()
} elseif ($rawVersionExpr -eq 'BalanceConstants.ModVersion') {
    $constantsSource = Get-Content -LiteralPath $constantsPath -Raw -Encoding UTF8
    if ($constantsSource -notmatch 'ModVersion\s*=\s*"([^"]+)"') {
        throw "Could not resolve BalanceConstants.ModVersion in $constantsPath"
    }
    $metadataVersion = $matches[1].Trim()
} else {
    throw "Unrecognized ModMetadata.Version initializer '$rawVersionExpr' in $pluginPath"
}

if ($metadataVersion -ne $version) {
    throw "Version mismatch: KeysInLoot.csproj <Version> is '$version', whereas ModMetadata.Version is '$metadataVersion'. Run '.\release.ps1 -BumpVersion $version' to synchronize all version-bearing files."
}

$releaseTag = if ([string]::IsNullOrWhiteSpace($TagName)) { $version } else { $TagName.Trim() }
$normalizedTag = if ($releaseTag.StartsWith("v")) { $releaseTag.Substring(1) } else { $releaseTag }
if ($normalizedTag -ne $version) {
    throw "Release tag '$releaseTag' does not match project <Version> '$version'."
}

Write-Host "Verifying README.md and bug report template version references match $version..."
if (-not (Test-Path -LiteralPath $readmePath)) {
    throw "Required README.md not found at '$readmePath'."
}
$readmeText = [System.IO.File]::ReadAllText($readmePath, [System.Text.Encoding]::UTF8)
$readmeZipMatches = [regex]::Matches($readmeText, 'KeysInLoot-(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\.zip')
if ($readmeZipMatches.Count -eq 0) {
    throw "README.md does not reference 'KeysInLoot-$version.zip'."
}
foreach ($m in $readmeZipMatches) {
    if ($m.Groups[1].Value -ne $version) {
        throw "README.md references stale archive '$($m.Value)' (expected 'KeysInLoot-$version.zip')."
    }
}
$readmeBannerMatches = [regex]::Matches($readmeText, '\[KeysInLoot\] Ready v(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)')
if ($readmeBannerMatches.Count -eq 0) {
    throw "README.md does not reference '[KeysInLoot] Ready v$version'."
}
foreach ($m in $readmeBannerMatches) {
    if ($m.Groups[1].Value -ne $version) {
        throw "README.md references stale console banner '$($m.Value)' (expected '[KeysInLoot] Ready v$version')."
    }
}

if (Test-Path -LiteralPath $bugReportTemplatePath) {
    $bugReportText = [System.IO.File]::ReadAllText($bugReportTemplatePath, [System.Text.Encoding]::UTF8)
    $bugVerMatch = [regex]::Match($bugReportText, '(?s)id:\s*mod-version\b.*?placeholder:\s*"([^"]+)"')
    if (-not $bugVerMatch.Success) {
        throw "Could not parse mod-version placeholder in '$bugReportTemplatePath'."
    }
    if ($bugVerMatch.Groups[1].Value -ne $version) {
        throw "Bug report template mod-version placeholder is '$($bugVerMatch.Groups[1].Value)' (expected '$version')."
    }
}

Write-Host "Verifying CHANGELOG.md contains isolated release notes for [$version]..."
if (-not (Test-Path -LiteralPath $changelogPath)) {
    throw "Required CHANGELOG.md not found at '$changelogPath'."
}
$changelogLines = Get-Content -LiteralPath $changelogPath -Encoding UTF8
$inVersion = $false
$matchedHeadingCount = 0
$changelogNotes = @()
foreach ($line in $changelogLines) {
    if ($line -match "^## \[([^\]]+)\]") {
        $matchedVersion = $matches[1].Trim()
        if ($matchedVersion -eq $version) {
            $matchedHeadingCount++
            if ($matchedHeadingCount -gt 1) {
                throw "CHANGELOG.md contains duplicate headings for '## [$version]'."
            }
            $inVersion = $true
            continue
        } elseif ($inVersion) {
            $inVersion = $false
        }
    }
    if ($inVersion) {
        $changelogNotes += $line
    }
}
$firstNoteIdx = 0
while ($firstNoteIdx -lt $changelogNotes.Count -and [string]::IsNullOrWhiteSpace($changelogNotes[$firstNoteIdx])) { $firstNoteIdx++ }
$lastNoteIdx = $changelogNotes.Count - 1
while ($lastNoteIdx -ge $firstNoteIdx -and [string]::IsNullOrWhiteSpace($changelogNotes[$lastNoteIdx])) { $lastNoteIdx-- }
$changelogNotes = if ($firstNoteIdx -le $lastNoteIdx) { $changelogNotes[$firstNoteIdx..$lastNoteIdx] } else { @() }
if ($matchedHeadingCount -eq 0 -or $changelogNotes.Count -eq 0) {
    throw "CHANGELOG.md does not contain non-empty release notes under heading '## [$version]'."
}
$changelogNotesText = $changelogNotes -join "`n"
if ($changelogNotesText -match '<!--\s*TODO\b') {
    throw "CHANGELOG.md section '## [$version]' still contains a TODO placeholder. Write accurate release notes for $version before packaging or releasing."
}
foreach ($m in [regex]::Matches($changelogNotesText, 'KeysInLoot-(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\.zip')) {
    if ($m.Groups[1].Value -ne $version) {
        throw "CHANGELOG.md section '## [$version]' references stale archive '$($m.Value)' (expected 'KeysInLoot-$version.zip')."
    }
}

if (-not $PackageOnly) {
    Write-Host "Verifying clean git working tree and pushed HEAD against origin/main or tag '$releaseTag'..."
    $dirtyStatus = @(& git @("-C", $repoRoot, "status", "--porcelain"))
    if ($LASTEXITCODE -ne 0) {
        throw "git status failed with exit code $LASTEXITCODE"
    }
    if ($dirtyStatus.Count -gt 0) {
        $preview = ($dirtyStatus | Select-Object -First 10) -join "; "
        throw "Refusing to publish GitHub Release from a dirty working tree: $preview"
    }

    $localHead = (& git @("-C", $repoRoot, "rev-parse", "HEAD")).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($localHead)) {
        throw "Failed to resolve local HEAD commit SHA."
    }

    & git @("-C", $repoRoot, "fetch", "origin", "main", "--quiet")
    if ($LASTEXITCODE -ne 0) {
        throw "git fetch origin main failed with exit code $LASTEXITCODE"
    }
    $originMain = (& git @("-C", $repoRoot, "rev-parse", "FETCH_HEAD")).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($originMain)) {
        throw "Failed to resolve fetched origin/main commit SHA."
    }

    $headMatchesRemote = ($localHead -eq $originMain)
    if (-not $headMatchesRemote) {
        $prevFetchEap = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        try {
            & git @("-C", $repoRoot, "fetch", "origin", "refs/tags/$releaseTag", "--quiet") *> $null
            $tagFetchExit = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $prevFetchEap
        }

        if ($tagFetchExit -eq 0) {
            $originTagCommit = (& git @("-C", $repoRoot, "rev-parse", "FETCH_HEAD^{commit}")).Trim()
            if ($LASTEXITCODE -eq 0 -and $originTagCommit -eq $localHead) {
                $prevAncEap = $ErrorActionPreference
                $ErrorActionPreference = "Continue"
                try {
                    & git @("-C", $repoRoot, "merge-base", "--is-ancestor", $localHead, $originMain) *> $null
                    $isOnMainExit = $LASTEXITCODE
                } finally {
                    $ErrorActionPreference = $prevAncEap
                }

                if ($isOnMainExit -ne 0) {
                    throw "Refusing to publish GitHub Release: pushed tag 'refs/tags/$releaseTag' ($localHead) is not an ancestor of origin/main ($originMain). Merge your PR to main first, then tag a commit on main."
                }

                Write-Host "Verified local HEAD ($localHead) matches pushed remote tag 'refs/tags/$releaseTag' on origin/main."
                $headMatchesRemote = $true
            }
        }
    }

    if (-not $headMatchesRemote) {
        throw "Refusing to publish GitHub Release: local HEAD ($localHead) does not match origin/main ($originMain) or a pushed tag 'refs/tags/$releaseTag' on origin/main. Merge your PR to main and run 'git checkout main && git pull --ff-only' first."
    }
}

$expectedEntries = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
@(
    "SPT_Runtime/user/mods/KeysInLoot/KeysInLoot.dll",
    "SPT_Runtime/user/mods/KeysInLoot/LICENSE",
    "SPT_Runtime/user/mods/KeysInLoot/config.jsonc",
    "SPT_Runtime/user/mods/KeysInLoot/data/key_catalog.jsonc",
    "SPT_Runtime/user/mods/KeysInLoot/schemas/config.schema.json",
    "SPT_Runtime/user/mods/KeysInLoot/schemas/key_catalog.schema.json"
) | ForEach-Object { [void]$expectedEntries.Add($_) }

$zipName = "KeysInLoot-$version.zip"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

if ([string]::IsNullOrWhiteSpace($ZipPath)) {
    Write-Host "Running test suite in Release mode..."
    & dotnet @("test", $testCsprojPath, "-c", "Release")
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE"
    }

    Write-Host "Building mod in Release mode for version $version..."
    if (Test-Path -LiteralPath $distRootPath) {
        Remove-Item -LiteralPath $distRootPath -Recurse -Force
    }
    & dotnet @("build", $csprojPath, "-c", "Release", "--no-incremental", "--no-restore")
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }

    if (-not (Test-Path -LiteralPath $distModPath)) {
        throw "Expected build output directory '$distModPath' was not created."
    }

    $distRootFull = [System.IO.Path]::GetFullPath($distRootPath)
    $stagePrefix = $distRootFull.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $stagedFiles = @(Get-ChildItem -LiteralPath $distRootFull -File -Recurse | Sort-Object FullName)

    $forbiddenFiles = @($stagedFiles | Where-Object {
        $_.Name -like "*.pdb" -or
        $_.Name -like "*.deps.json" -or
        $_.Name -like "*.cs"
    })
    if ($forbiddenFiles.Count -gt 0) {
        $badList = ($forbiddenFiles | ForEach-Object { $_.FullName }) -join ", "
        throw "Forbidden debug/dependency/source files staged in dist: $badList"
    }

    $seenEntries = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $entryPairs = @()

    foreach ($file in $stagedFiles) {
        if (-not $file.FullName.StartsWith($stagePrefix, [System.StringComparison]::Ordinal)) {
            throw "Staged file '$($file.FullName)' is outside '$stagePrefix'."
        }
        $relPosix = $file.FullName.Substring($stagePrefix.Length).Replace('\', '/')
        if (-not $expectedEntries.Contains($relPosix)) {
            throw "Unexpected file staged in dist: '$relPosix'"
        }
        [void]$seenEntries.Add($relPosix)
        $entryPairs += [PSCustomObject]@{
            FullName  = $file.FullName
            EntryName = $relPosix
        }
    }

    if ($seenEntries.Count -ne $expectedEntries.Count) {
        $missing = @($expectedEntries | Where-Object { -not $seenEntries.Contains($_) }) -join ", "
        throw "Incomplete staging tree in dist; missing required files: $missing"
    }

    $builtDllPath = [System.IO.Path]::Combine($distModPath, "KeysInLoot.dll")
    Write-Host "Verifying compiled DLL PE version metadata in $builtDllPath..."
    $builtAsmVersion = [System.Reflection.AssemblyName]::GetAssemblyName($builtDllPath).Version
    if ($null -eq $builtAsmVersion -or "$($builtAsmVersion.Major).$($builtAsmVersion.Minor).$($builtAsmVersion.Build)" -ne $coreVersion) {
        throw "Built DLL AssemblyVersion '$builtAsmVersion' does not match project version '$version' (core '$coreVersion')."
    }
    $builtFileVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($builtDllPath)
    $builtFileCore = "$($builtFileVer.FileMajorPart).$($builtFileVer.FileMinorPart).$($builtFileVer.FileBuildPart)"
    if ($builtFileCore -ne $coreVersion) {
        throw "Built DLL FileVersion '$($builtFileVer.FileVersion)' does not match project version '$version' (core '$coreVersion')."
    }
    $builtProductVer = if ($null -ne $builtFileVer.ProductVersion) { $builtFileVer.ProductVersion.Trim() } else { "" }
    if ($builtProductVer -ne $version -and -not $builtProductVer.StartsWith("$version+", [System.StringComparison]::Ordinal)) {
        throw "Built DLL ProductVersion/InformationalVersion '$builtProductVer' does not match project version '$version'."
    }

    $resolvedZipPath = [System.IO.Path]::Combine($repoRoot, $zipName)
    if (Test-Path -LiteralPath $resolvedZipPath) {
        Remove-Item -LiteralPath $resolvedZipPath -Force
    }

    Write-Host "Creating deterministic POSIX zip archive at $resolvedZipPath..."
    $deterministicZipEpoch = [System.DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [System.TimeSpan]::Zero)
    $zipStream = [System.IO.File]::Open($resolvedZipPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try {
        $archive = [System.IO.Compression.ZipArchive]::new($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            foreach ($pair in $entryPairs) {
                $entry = $archive.CreateEntry($pair.EntryName, [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $deterministicZipEpoch
                $srcStream = [System.IO.File]::OpenRead($pair.FullName)
                try {
                    $dstStream = $entry.Open()
                    try {
                        $srcStream.CopyTo($dstStream)
                    } finally {
                        $dstStream.Dispose()
                    }
                } finally {
                    $srcStream.Dispose()
                }
            }
        } finally {
            $archive.Dispose()
        }
    } finally {
        $zipStream.Dispose()
    }
} else {
    $resolvedZipPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ZipPath)
    if (-not (Test-Path -LiteralPath $resolvedZipPath -PathType Leaf)) {
        throw "Specified -ZipPath archive not found: '$resolvedZipPath'"
    }
    $providedName = [System.IO.Path]::GetFileName($resolvedZipPath)
    if ($providedName -cne $zipName) {
        throw "Specified -ZipPath filename '$providedName' does not match expected archive name '$zipName'."
    }
    Write-Host "Using pre-built release archive at $resolvedZipPath (skipping dotnet test/build)..."
}

$verifyArchive = [System.IO.Compression.ZipFile]::OpenRead($resolvedZipPath)
try {
    if ($verifyArchive.Entries.Count -ne $expectedEntries.Count) {
        throw "Zip verification failed: expected $($expectedEntries.Count) entries, got $($verifyArchive.Entries.Count)."
    }
    $verifiedEntries = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($entry in $verifyArchive.Entries) {
        if ($entry.FullName.Contains('\')) {
            throw "Zip verification failed: backslash found in archive entry '$($entry.FullName)'."
        }
        if (-not $entry.FullName.StartsWith("SPT_Runtime/user/mods/KeysInLoot/", [System.StringComparison]::Ordinal)) {
            throw "Zip verification failed: entry '$($entry.FullName)' does not reside under 'SPT_Runtime/user/mods/KeysInLoot/'."
        }
        if (-not $expectedEntries.Contains($entry.FullName)) {
            throw "Zip verification failed: unexpected archive entry '$($entry.FullName)'."
        }
        [void]$verifiedEntries.Add($entry.FullName)
    }
    if ($verifiedEntries.Count -ne $expectedEntries.Count) {
        $missingZip = @($expectedEntries | Where-Object { -not $verifiedEntries.Contains($_) }) -join ", "
        throw "Zip verification failed: missing expected archive entries: $missingZip"
    }
} finally {
    $verifyArchive.Dispose()
}

Write-Host "Release packaged and verified at $resolvedZipPath ($($expectedEntries.Count) POSIX entries)."

if ($PackageOnly) {
    Write-Host "PackageOnly switch set; skipping GitHub Release upload."
    exit 0
}

function Test-GitHubReleaseExists {
    param(
        [Parameter(Mandatory = $true)][string]$Repository,
        [Parameter(Mandatory = $true)][string]$Tag
    )

    $encodedTag = [System.Uri]::EscapeDataString($Tag)
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $output = (& gh @("api", "repos/$Repository/releases/tags/$encodedTag", "-i") 2>&1 | Out-String)
        $exitCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prevEap
    }

    if ($exitCode -eq 0) {
        return $true
    }
    if ($output -match '(?m)^HTTP/\S+\s+404\b|\(HTTP 404\)') {
        return $false
    }
    throw "gh api repos/$Repository/releases/tags/$encodedTag failed (exit $exitCode): $($output.Trim())"
}

if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_REPOSITORY)) {
    $repoSlug = $env:GITHUB_REPOSITORY.Trim()
} else {
    $repoSlug = (& gh @("repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner")).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($repoSlug)) {
        throw "Failed to resolve GitHub repository slug (owner/repo)."
    }
}

$tempDir = if (-not [string]::IsNullOrWhiteSpace($env:TEMP)) { $env:TEMP } else { [System.IO.Path]::GetTempPath() }
$notesFile = [System.IO.Path]::Combine($tempDir, "KeysInLoot_release_notes_${version}_$([Guid]::NewGuid().ToString('N')).md")

try {
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllLines($notesFile, [string[]]$changelogNotes, $utf8NoBom)

    Write-Host "Checking GitHub Releases in $repoSlug for tag '$releaseTag'..."
    $alternateTag = if ($releaseTag.StartsWith("v")) { $releaseTag.Substring(1) } else { "v$releaseTag" }
    if (Test-GitHubReleaseExists -Repository $repoSlug -Tag $alternateTag) {
        throw "Refusing to publish '$releaseTag': a GitHub Release already exists under alternate tag '$alternateTag'. Keep one consistent tag per version."
    }

    $releaseExists = Test-GitHubReleaseExists -Repository $repoSlug -Tag $releaseTag

    if ($releaseExists) {
        if (-not $Overwrite) {
            throw "Release '$releaseTag' already exists. Pass -Overwrite to clobber existing release assets."
        }
        $existingAssets = @(& gh @("release", "view", $releaseTag, "--repo", $repoSlug, "--json", "assets", "--jq", ".assets[].name"))
        if ($LASTEXITCODE -eq 0) {
            $staleAssets = @($existingAssets | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_ -ne $zipName })
            if ($staleAssets.Count -gt 0) {
                Write-Warning "Release '$releaseTag' contains differently-named existing asset(s) that --clobber will NOT remove: $($staleAssets -join ', '). Delete them manually (gh release delete-asset) or recreate the release if they are obsolete."
            }
        }
        Write-Host "Release '$releaseTag' already exists and -Overwrite is set. Uploading asset..."
        & gh @("release", "upload", $releaseTag, $resolvedZipPath, "--repo", $repoSlug, "--clobber")
        if ($LASTEXITCODE -ne 0) {
            throw "gh release upload failed with exit code $LASTEXITCODE"
        }
        Write-Host "Updating release notes for '$releaseTag'..."
        & gh @("release", "edit", $releaseTag, "--repo", $repoSlug, "--notes-file", $notesFile)
        if ($LASTEXITCODE -ne 0) {
            throw "gh release edit failed with exit code $LASTEXITCODE"
        }
        if ($env:GITHUB_ACTIONS -ne "true") {
            Write-Host "Triggering VirusTotal Release Scan workflow for overwritten release '$releaseTag'..."
            $prevVtEap = $ErrorActionPreference
            $ErrorActionPreference = "Continue"
            try {
                & gh @("workflow", "run", "virustotal-scan.yml", "--repo", $repoSlug, "-f", "tag=$releaseTag")
                $vtDispatchExit = $LASTEXITCODE
            } finally {
                $ErrorActionPreference = $prevVtEap
            }
            if ($vtDispatchExit -ne 0) {
                Write-Warning "Could not automatically dispatch virustotal-scan.yml for '$releaseTag' (exit $vtDispatchExit). Trigger 'VirusTotal Release Scan' manually in GitHub Actions so the release body receives a fresh VirusTotal link."
            }
        }
    } else {
        Write-Host "Creating new GitHub Release '$releaseTag' (target commit $localHead)..."
        & gh @("release", "create", $releaseTag, $resolvedZipPath, "--repo", $repoSlug, "--title", $releaseTag, "--target", $localHead, "--notes-file", $notesFile)
        if ($LASTEXITCODE -ne 0) {
            throw "gh release create failed with exit code $LASTEXITCODE"
        }
    }

    Write-Host "Successfully published $zipName to GitHub Release '$releaseTag'."
} finally {
    if (Test-Path -LiteralPath $notesFile) {
        Remove-Item -LiteralPath $notesFile -Force -ErrorAction SilentlyContinue
    }
}
