#Requires -Version 7.0
param(
    [switch]$Overwrite,
    [switch]$PackageOnly,
    [string]$TagName
)
$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($repoRoot)) {
    $repoRoot = (Get-Location).ProviderPath
}

$csprojPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot", "KeysInLoot.csproj")
$testCsprojPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot.Tests", "KeysInLoot.Tests.csproj")
$pluginPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot", "KeysInLootPlugin.cs")
$changelogPath = [System.IO.Path]::Combine($repoRoot, "CHANGELOG.md")
$distRootPath = [System.IO.Path]::Combine($repoRoot, "dist")
$distModPath = [System.IO.Path]::Combine($distRootPath, "SPT_Runtime", "user", "mods", "KeysInLoot")
$configJsoncPath = [System.IO.Path]::Combine($repoRoot, "config.jsonc")
$catalogJsoncPath = [System.IO.Path]::Combine($repoRoot, "data", "key_catalog.jsonc")
$configSchemaPath = [System.IO.Path]::Combine($repoRoot, "schemas", "config.schema.json")
$catalogSchemaPath = [System.IO.Path]::Combine($repoRoot, "schemas", "key_catalog.schema.json")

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

Write-Host "Verifying ModMetadata.Version in $pluginPath..."
$pluginSource = Get-Content -LiteralPath $pluginPath -Raw -Encoding UTF8
if ($pluginSource -notmatch 'SemanticVersioning\.Version\s+Version\s*\{[^}]*\}\s*=\s*(?:new\s+SemanticVersioning\.Version|new)\(\s*([^)]+)\)') {
    throw "Could not parse ModMetadata.Version in $pluginPath"
}
$rawVersionExpr = $matches[1].Trim()
if ($rawVersionExpr -match '^"([^"]+)"$') {
    $metadataVersion = $matches[1].Trim()
} elseif ($rawVersionExpr -eq 'BalanceConstants.ModVersion') {
    $constantsPath = [System.IO.Path]::Combine($repoRoot, "KeysInLoot", "Core", "BalanceConstants.cs")
    $constantsSource = Get-Content -LiteralPath $constantsPath -Raw -Encoding UTF8
    if ($constantsSource -notmatch 'ModVersion\s*=\s*"([^"]+)"') {
        throw "Could not resolve BalanceConstants.ModVersion in $constantsPath"
    }
    $metadataVersion = $matches[1].Trim()
} else {
    throw "Unrecognized ModMetadata.Version initializer '$rawVersionExpr' in $pluginPath"
}

if ($metadataVersion -ne $version) {
    throw "Version mismatch: KeysInLoot.csproj <Version> is '$version', whereas ModMetadata.Version is '$metadataVersion'."
}

$releaseTag = if ([string]::IsNullOrWhiteSpace($TagName)) { $version } else { $TagName.Trim() }
$normalizedTag = if ($releaseTag.StartsWith("v")) { $releaseTag.Substring(1) } else { $releaseTag }
if ($normalizedTag -ne $version) {
    throw "Release tag '$releaseTag' does not match project <Version> '$version'."
}

Write-Host "Verifying CHANGELOG.md contains release notes for [$version]..."
if (-not (Test-Path -LiteralPath $changelogPath)) {
    throw "Required CHANGELOG.md not found at '$changelogPath'."
}
$changelogLines = Get-Content -LiteralPath $changelogPath -Encoding UTF8
$inVersion = $false
$changelogNotes = @()
foreach ($line in $changelogLines) {
    if ($line -match "^## \[([^\]]+)\]") {
        $matchedVersion = $matches[1].Trim()
        if ($matchedVersion -eq $version) {
            $inVersion = $true
            continue
        } elseif ($inVersion) {
            break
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
if ($changelogNotes.Count -eq 0) {
    throw "CHANGELOG.md does not contain non-empty release notes under heading '## [$version]'."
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
                Write-Host "Verified local HEAD ($localHead) matches pushed remote tag 'refs/tags/$releaseTag'."
                $headMatchesRemote = $true
            }
        }
    }

    if (-not $headMatchesRemote) {
        throw "Refusing to publish GitHub Release: local HEAD ($localHead) does not match origin/main ($originMain) or pushed remote tag 'refs/tags/$releaseTag'. Push main or the release tag first."
    }
}

Write-Host "Running test suite in Release mode..."
& dotnet @("test", $testCsprojPath, "-c", "Release")
if ($LASTEXITCODE -ne 0) {
    throw "dotnet test failed with exit code $LASTEXITCODE"
}

Write-Host "Building mod in Release mode for version $version..."
if (Test-Path -LiteralPath $distRootPath) {
    Remove-Item -LiteralPath $distRootPath -Recurse -Force
}
& dotnet @("build", $csprojPath, "-c", "Release", "--no-incremental")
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

$expectedEntries = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
@(
    "SPT_Runtime/user/mods/KeysInLoot/KeysInLoot.dll",
    "SPT_Runtime/user/mods/KeysInLoot/LICENSE",
    "SPT_Runtime/user/mods/KeysInLoot/config.jsonc",
    "SPT_Runtime/user/mods/KeysInLoot/data/key_catalog.jsonc",
    "SPT_Runtime/user/mods/KeysInLoot/schemas/config.schema.json",
    "SPT_Runtime/user/mods/KeysInLoot/schemas/key_catalog.schema.json"
) | ForEach-Object { [void]$expectedEntries.Add($_) }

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

$zipName = "KeysInLoot-$version.zip"
$zipPath = [System.IO.Path]::Combine($repoRoot, $zipName)
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

Write-Host "Creating deterministic POSIX zip archive at $zipPath..."
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$deterministicZipEpoch = [System.DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [System.TimeSpan]::Zero)
$zipStream = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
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

$verifyArchive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    if ($verifyArchive.Entries.Count -ne $entryPairs.Count) {
        throw "Zip verification failed: expected $($entryPairs.Count) entries, got $($verifyArchive.Entries.Count)."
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

Write-Host "Release packaged and verified at $zipPath ($($entryPairs.Count) POSIX entries)."

if ($PackageOnly) {
    Write-Host "PackageOnly switch set; skipping GitHub Release upload."
    exit 0
}

$tempDir = if (-not [string]::IsNullOrWhiteSpace($env:TEMP)) { $env:TEMP } else { [System.IO.Path]::GetTempPath() }
$notesFile = [System.IO.Path]::Combine($tempDir, "KeysInLoot_release_notes_${version}_$([Guid]::NewGuid().ToString('N')).md")

try {
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllLines($notesFile, [string[]]$changelogNotes, $utf8NoBom)

    Write-Host "Checking GitHub Releases for tag '$releaseTag'..."
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $ghViewOutput = (& gh @("release", "view", $releaseTag) 2>&1 | Out-String)
        $ghViewExit = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prevEap
    }

    if ($ghViewExit -eq 0) {
        $releaseExists = $true
    } elseif ($ghViewOutput -match "(?i)release not found") {
        $releaseExists = $false
    } else {
        throw "gh release view '$releaseTag' failed (exit $ghViewExit): $($ghViewOutput.Trim())"
    }

    if ($releaseExists) {
        if (-not $Overwrite) {
            throw "Release '$releaseTag' already exists. Pass -Overwrite to clobber existing release assets."
        }
        $existingAssets = @(& gh @("release", "view", $releaseTag, "--json", "assets", "--jq", ".assets[].name"))
        if ($LASTEXITCODE -eq 0) {
            $staleAssets = @($existingAssets | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_ -ne $zipName })
            if ($staleAssets.Count -gt 0) {
                Write-Warning "Release '$releaseTag' contains differently-named existing asset(s) that --clobber will NOT remove: $($staleAssets -join ', '). Delete them manually (gh release delete-asset) or recreate the release if they are obsolete."
            }
        }
        Write-Host "Release '$releaseTag' already exists and -Overwrite is set. Uploading asset..."
        & gh @("release", "upload", $releaseTag, $zipPath, "--clobber")
        if ($LASTEXITCODE -ne 0) {
            throw "gh release upload failed with exit code $LASTEXITCODE"
        }
        Write-Host "Updating release notes for '$releaseTag'..."
        & gh @("release", "edit", $releaseTag, "--notes-file", $notesFile)
        if ($LASTEXITCODE -ne 0) {
            throw "gh release edit failed with exit code $LASTEXITCODE"
        }
        if ($env:GITHUB_ACTIONS -ne "true") {
            Write-Host "Triggering VirusTotal Release Scan workflow for overwritten release '$releaseTag'..."
            $prevVtEap = $ErrorActionPreference
            $ErrorActionPreference = "Continue"
            try {
                & gh @("workflow", "run", "virustotal-scan.yml", "-f", "tag=$releaseTag")
                $vtDispatchExit = $LASTEXITCODE
            } finally {
                $ErrorActionPreference = $prevVtEap
            }
            if ($vtDispatchExit -ne 0) {
                Write-Warning "Could not automatically dispatch virustotal-scan.yml for '$releaseTag' (exit $vtDispatchExit). Trigger 'VirusTotal Release Scan' manually in GitHub Actions so the release body receives a fresh VirusTotal link."
            }
        }
    } else {
        Write-Host "Creating new GitHub Release '$releaseTag'..."
        & gh @("release", "create", $releaseTag, $zipPath, "--title", $releaseTag, "--notes-file", $notesFile)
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
