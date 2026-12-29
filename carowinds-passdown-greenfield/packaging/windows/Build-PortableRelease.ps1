#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the versioned portable Windows release ZIP for Carowinds Operations.

.DESCRIPTION
    Phase 7B release packaging (AGENT_BUILD_SPEC.md Phase 7, docs/release-strategy.md). This is
    the "extract and run" deliverable — no installer, no admin rights, no separate .NET install.

    Reuses Publish-Windows.ps1 for the actual `dotnet publish` step rather than duplicating its
    publish rules (it already handles the win-x64 self-contained publish and the .pdb cleanup).
    This script only adds packaging on top: a clean versioned staging folder, the user-facing
    README and scheduled-refresh helper scripts, and the final ZIP.

    Version comes from Directory.Build.props' single authoritative <Version> element — this
    script does not define its own version number (CLAUDE.md/spec: avoid duplicating version
    numbers across scripts).

.PARAMETER SkipPublish
    Skips re-running Publish-Windows.ps1 and packages whatever is already in
    artifacts/publish/win-x64. Useful for iterating on packaging alone. Default: publish is
    always run first, so the ZIP never silently ships stale/prior-build output.
    Not allowed together with -LocalTestLabel (a test build always publishes fresh).

.PARAMETER LocalTestLabel
    Builds a disposable LOCAL-ONLY test package instead of a release (Phase 29/30 kit; finding F2
    in docs/phase29a-windows-teams-validation.md). Everything — publish output, staging folder and
    ZIP — goes under artifacts/local-test/<label>/ and is named LOCAL-ONLY-<label>-win-x64, so
    artifacts/releases, artifacts/release-staging and artifacts/publish/win-x64 are never read,
    written or deleted, whatever <Version> currently is. A LOCAL-ONLY-TEST-BUILD.txt marker is
    added at the package root. Letters, digits, '.', '_' and '-' only.

.PARAMETER LocalTestVersion
    Phase 32: only with -LocalTestLabel. Stamps the test build's displayed application version
    (InformationalVersion, shown in Settings -> About this build) with a distinct semantic version
    such as 0.1.0-rc.12-LOCALTEST.phase32, so a test candidate never shows a published release's
    identity. It must contain "LOCALTEST" and differ from <Version>. Choose one that sorts above
    every published release (e.g. "rc.12-LOCALTEST" sorts above both rc.11 and rc.12), so the in-app
    updater never offers to install a release over the test build. Directory.Build.props, the file
    version and the release path are not changed.

.NOTES
    Frozen-release guard: without -LocalTestLabel the script refuses to run when
    artifacts/releases/Carowinds-Operations-<Version>-win-x64.zip already exists, before
    publishing or deleting anything. A shipped RC is never rebuilt in place — bump <Version>
    first, or use -LocalTestLabel for a test build.

.EXAMPLE
    .\Build-PortableRelease.ps1

.EXAMPLE
    .\Build-PortableRelease.ps1 -SkipPublish

.EXAMPLE
    .\Build-PortableRelease.ps1 -LocalTestLabel phase29-30-morning-message

.EXAMPLE
    .\Build-PortableRelease.ps1 -LocalTestLabel RC12-Phase32-LOCALTEST -LocalTestVersion 0.1.0-rc.12-LOCALTEST.phase32
#>
[CmdletBinding()]
param(
    [switch]$SkipPublish,
    [string]$LocalTestLabel,
    [string]$LocalTestVersion
)

$ErrorActionPreference = 'Stop'

# Repo root is two levels up from this script (packaging/windows/Build-PortableRelease.ps1) —
# never a developer-specific path, and correct regardless of the caller's current directory.
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..' '..')
$publishScript = Join-Path $repoRoot 'packaging' 'windows' 'Publish-Windows.ps1'
$buildPropsPath = Join-Path $repoRoot 'Directory.Build.props'
$publishDirectory = Join-Path $repoRoot 'artifacts' 'publish' 'win-x64'
$releasesDirectory = Join-Path $repoRoot 'artifacts' 'releases'

if (-not (Test-Path -LiteralPath $publishScript -PathType Leaf)) {
    Write-Error "Publish-Windows.ps1 not found at expected path: '$publishScript'."
    exit 1
}

if (-not (Test-Path -LiteralPath $buildPropsPath -PathType Leaf)) {
    Write-Error "Directory.Build.props not found at expected path: '$buildPropsPath'."
    exit 1
}

# Single authoritative version source (Directory.Build.props' <Version>) — never a second,
# independently-maintained version string in this script.
[xml]$buildProps = Get-Content -LiteralPath $buildPropsPath
$version = $buildProps.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($version)) {
    Write-Error "Could not read <Version> from '$buildPropsPath'."
    exit 1
}
$version = $version.Trim()

$isLocalTest = -not [string]::IsNullOrWhiteSpace($LocalTestLabel)
$hasLocalTestVersion = -not [string]::IsNullOrWhiteSpace($LocalTestVersion)
if ($hasLocalTestVersion) {
    # Phase 32: a distinct displayed version is only ever for a disposable local test build.
    if (-not $isLocalTest) {
        Write-Error "-LocalTestVersion can only be used together with -LocalTestLabel."
        exit 1
    }
    if ($LocalTestVersion -cnotmatch '^\d+\.\d+\.\d+-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*$' -or $LocalTestVersion -notmatch 'LOCALTEST') {
        Write-Error "-LocalTestVersion must be a semantic version containing 'LOCALTEST', e.g. 0.1.0-rc.12-LOCALTEST.phase32 (got '$LocalTestVersion')."
        exit 1
    }
    if ($LocalTestVersion -eq $version) {
        Write-Error "-LocalTestVersion must differ from the source version '$version'."
        exit 1
    }
}
if ($isLocalTest) {
    if ($LocalTestLabel -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
        Write-Error "-LocalTestLabel may contain only letters, digits, '.', '_' and '-' (got '$LocalTestLabel')."
        exit 1
    }
    if ($SkipPublish) {
        Write-Error "-SkipPublish cannot be combined with -LocalTestLabel; a test build always publishes fresh."
        exit 1
    }

    # Test builds live entirely under artifacts/local-test/<label>/ — never the release folders.
    $localTestRoot = Join-Path $repoRoot 'artifacts' 'local-test' $LocalTestLabel
    $releaseName = "LOCAL-ONLY-$LocalTestLabel-win-x64"
    $publishDirectory = Join-Path $localTestRoot 'publish'
    $stagingRoot = Join-Path $localTestRoot 'staging'
    $releasesDirectory = $localTestRoot
    Write-Host "Building LOCAL-ONLY test package (not a release): $releaseName (version $version)"
}
else {
    $releaseName = "Carowinds-Operations-$version-win-x64"
    $stagingRoot = Join-Path $repoRoot 'artifacts' 'release-staging'

    # Frozen-release guard: a ZIP for this version already exists, so this version has been built
    # (and possibly shipped). Refuse before publishing or deleting anything — Remove-Item -Force
    # would otherwise wipe the frozen staging folder and ZIP, read-only or not.
    $frozenZipPath = Join-Path $releasesDirectory "$releaseName.zip"
    if (Test-Path -LiteralPath $frozenZipPath) {
        Write-Error ("'$frozenZipPath' already exists. Refusing to overwrite a built release. " +
            "Bump <Version> in Directory.Build.props for a new release, or pass -LocalTestLabel <label> for a disposable test build.")
        exit 1
    }
    Write-Host "Building portable release: $releaseName"
}

if (-not $SkipPublish) {
    Write-Host ""
    Write-Host "Running Publish-Windows.ps1..."
    if ($isLocalTest -and $hasLocalTestVersion) {
        & $publishScript -OutputDirectory $publishDirectory -InformationalVersion $LocalTestVersion
    }
    elseif ($isLocalTest) {
        & $publishScript -OutputDirectory $publishDirectory
    }
    else {
        & $publishScript
    }
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Publish-Windows.ps1 failed with exit code $LASTEXITCODE."
        exit $LASTEXITCODE
    }
}

if (-not (Test-Path -LiteralPath $publishDirectory)) {
    Write-Error "Publish output not found at '$publishDirectory'. Run without -SkipPublish first."
    exit 1
}

$executablePath = Join-Path $publishDirectory 'Carowinds.Passdown.Desktop.exe'
if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
    Write-Error "Expected executable not found at '$executablePath'."
    exit 1
}

# Clean staging: only this script's own version-specific (or test-label-specific) staging path
# under artifacts/, never user data and never any other artifacts/ content (CLAUDE.md "Do not
# overwrite unrelated user work").
$stagingReleaseDirectory = Join-Path $stagingRoot $releaseName
if (Test-Path -LiteralPath $stagingReleaseDirectory) {
    Remove-Item -LiteralPath $stagingReleaseDirectory -Recurse -Force
}
New-Item -ItemType Directory -Path $stagingReleaseDirectory -Force | Out-Null

Write-Host ""
Write-Host "Staging publish output into: $stagingReleaseDirectory"
Copy-Item -Path (Join-Path $publishDirectory '*') -Destination $stagingReleaseDirectory -Recurse -Force

# Defensive: Publish-Windows.ps1 already removes .pdb files, but this guards the ZIP itself
# against ever shipping one even if that step is skipped or changes in the future.
$strayPdbs = Get-ChildItem -LiteralPath $stagingReleaseDirectory -Filter '*.pdb' -Recurse -File
if ($strayPdbs.Count -gt 0) {
    $strayPdbs | Remove-Item -Force
    Write-Host "Removed $($strayPdbs.Count) stray .pdb file(s) from staging."
}

# Developer-oriented scheduled-refresh scripts (Part E/F/L). These already accept an absolute
# -ExecutablePath and never hard-code a developer path, so they work unmodified against the
# extracted location. Placed under tools\ (not the release root) so a nontechnical user isn't
# asked to run anything just to launch the app normally, and isn't tempted to open a raw .ps1
# directly (see the double-click helpers below for the actual user-facing entry point).
$toolsDirectory = Join-Path $stagingReleaseDirectory 'tools'
New-Item -ItemType Directory -Path $toolsDirectory -Force | Out-Null
Copy-Item -Path (Join-Path $repoRoot 'packaging' 'windows' 'Install-ScheduledRefresh.ps1') -Destination $toolsDirectory -Force
Copy-Item -Path (Join-Path $repoRoot 'packaging' 'windows' 'Uninstall-ScheduledRefresh.ps1') -Destination $toolsDirectory -Force

# User-facing double-click setup helpers (Phase 7C Part E/F/L). These live at the release root,
# next to the .exe, so a nontechnical user finds them immediately without opening tools\ or
# PowerShell. Each resolves its own directory and the app's tools\*.ps1 scripts relative to
# itself (Part C) — nothing here is copied from a developer-specific path, and the build fails
# loudly below if either file is missing rather than silently shipping a ZIP without them.
$enableHelperSource = Join-Path $repoRoot 'packaging' 'windows' 'Enable Automatic Refresh.cmd'
$disableHelperSource = Join-Path $repoRoot 'packaging' 'windows' 'Disable Automatic Refresh.cmd'
if (-not (Test-Path -LiteralPath $enableHelperSource -PathType Leaf)) {
    Write-Error "Enable Automatic Refresh.cmd not found at '$enableHelperSource'."
    exit 1
}
if (-not (Test-Path -LiteralPath $disableHelperSource -PathType Leaf)) {
    Write-Error "Disable Automatic Refresh.cmd not found at '$disableHelperSource'."
    exit 1
}
Copy-Item -Path $enableHelperSource -Destination $stagingReleaseDirectory -Force
Copy-Item -Path $disableHelperSource -Destination $stagingReleaseDirectory -Force

# The backup and restore helpers for the operational data: two double-click files beside the .exe and their one script in tools\.
Copy-Item -LiteralPath (Join-Path $repoRoot 'packaging' 'windows' 'OperationalDataBackup.ps1') -Destination $toolsDirectory -Force
foreach ($helper in 'Back Up Operational Data.cmd', 'Restore Operational Data.cmd') {
    Copy-Item -LiteralPath (Join-Path $repoRoot 'packaging' 'windows' $helper) -Destination $stagingReleaseDirectory -Force
}

# User-facing README (Part F). Not the developer/architecture docs under docs/.
$readmeSource = Join-Path $repoRoot 'packaging' 'windows' 'README-portable-release.md'
if (-not (Test-Path -LiteralPath $readmeSource -PathType Leaf)) {
    Write-Error "Portable release README not found at '$readmeSource'."
    exit 1
}
Copy-Item -Path $readmeSource -Destination (Join-Path $stagingReleaseDirectory 'README.txt') -Force

# Phase 7F Part L/V: the nontechnical tester walkthrough, shipped alongside README.txt at the
# release root (not under docs/, which stays developer-only per Part V).
$testerGuideSource = Join-Path $repoRoot 'packaging' 'windows' 'TESTER-GUIDE.txt'
if (-not (Test-Path -LiteralPath $testerGuideSource -PathType Leaf)) {
    Write-Error "Tester guide not found at '$testerGuideSource'."
    exit 1
}
Copy-Item -Path $testerGuideSource -Destination $stagingReleaseDirectory -Force

# Phase 18C PKG-003: third-party notices index at the release root, plus the full license/notice
# texts it points to (copied unchanged from the shipped NuGet packages) under licenses\.
# LatoFont\OFL.txt is already part of the publish output.
$noticesSource = Join-Path $repoRoot 'packaging' 'windows' 'THIRD-PARTY-NOTICES.txt'
$licensesSource = Join-Path $repoRoot 'packaging' 'windows' 'licenses'
if (-not (Test-Path -LiteralPath $noticesSource -PathType Leaf)) {
    Write-Error "Third-party notices not found at '$noticesSource'."
    exit 1
}
if (-not (Test-Path -LiteralPath $licensesSource -PathType Container)) {
    Write-Error "Third-party license folder not found at '$licensesSource'."
    exit 1
}
Copy-Item -Path $noticesSource -Destination $stagingReleaseDirectory -Force
Copy-Item -LiteralPath $licensesSource -Destination $stagingReleaseDirectory -Recurse -Force

if ($isLocalTest) {
    $commit = (& git -C $repoRoot rev-parse HEAD 2>$null)
    $dirty = (& git -C $repoRoot status --porcelain --untracked-files=no -- src packaging Directory.Build.props 2>$null)
    $source = if ($dirty) { "uncommitted source changes on top of $commit" } else { $commit }
    $frozenSameVersion = Test-Path -LiteralPath (Join-Path $repoRoot 'artifacts' 'releases' "Carowinds-Operations-$version-win-x64.zip")
    $versionNote = if ($frozenSameVersion) { 'same version string as a frozen release; this is NOT that release' } else { 'development version; not a published release' }
    $markerLines = @(
        'LOCAL-ONLY TEST BUILD - NOT A RELEASE',
        '',
        "Label:   $LocalTestLabel",
        "Version: $version ($versionNote)",
        $(if ($hasLocalTestVersion) { "Shown in the app as: $LocalTestVersion (local test identity; Settings > About this build)" } else { "Shown in the app as: $version" }),
        "Source:  $source",
        '',
        'Use only in a disposable Windows test account. Do not install updates from this build.',
        'Delete the extracted folder when testing is finished.'
    )
    Set-Content -LiteralPath (Join-Path $stagingReleaseDirectory 'LOCAL-ONLY-TEST-BUILD.txt') -Value $markerLines -Encoding ascii
}

# Phase 18B PKG-002: full release-content validation (required runtime/native files, scheduler
# helpers, license notices; forbidden PDBs, source, tests, fixtures, databases, logs, diagnostics,
# sync data, PDFs, Ghostscript artifacts, .DS_Store, non-win-x64 natives, secrets, developer paths).
# Rules: packaging/windows/release-content-rules.json, shared with the repository's automated tests.
$validateScript = Join-Path $repoRoot 'packaging' 'windows' 'Test-ReleasePackage.ps1'
& $validateScript -Path $stagingReleaseDirectory -RepositoryRoot $repoRoot
if ($LASTEXITCODE -ne 0) {
    Write-Error "Release staging folder failed validation; no ZIP was created."
    exit 1
}

if (-not (Test-Path -LiteralPath $releasesDirectory)) {
    New-Item -ItemType Directory -Path $releasesDirectory -Force | Out-Null
}

$zipPath = Join-Path $releasesDirectory "$releaseName.zip"
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

Write-Host ""
Write-Host "Creating ZIP: $zipPath"
Compress-Archive -Path $stagingReleaseDirectory -DestinationPath $zipPath -CompressionLevel Optimal

# Validate the ZIP itself too (what is actually distributed), not only the staging folder.
& $validateScript -Path $zipPath -RepositoryRoot $repoRoot
if ($LASTEXITCODE -ne 0) {
    Remove-Item -LiteralPath $zipPath -Force
    Write-Error "Release ZIP failed validation and was deleted."
    exit 1
}

$stagedFiles = Get-ChildItem -LiteralPath $stagingReleaseDirectory -Recurse -File
$fileCount = $stagedFiles.Count
$uncompressedBytes = ($stagedFiles | Measure-Object -Property Length -Sum).Sum
$uncompressedMegabytes = [Math]::Round($uncompressedBytes / 1MB, 1)
$zipBytes = (Get-Item -LiteralPath $zipPath).Length
$zipMegabytes = [Math]::Round($zipBytes / 1MB, 1)

$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()

Write-Host ""
if ($isLocalTest) {
    Write-Host "LOCAL-ONLY test package complete (not a release; nothing under artifacts/releases was touched)."
}
else {
    Write-Host "Portable release build complete."
}
Write-Host "  ZIP path:            $zipPath"
Write-Host "  SHA-256:             $zipHash"
Write-Host "  Uncompressed size:   $uncompressedMegabytes MB"
Write-Host "  ZIP size:            $zipMegabytes MB"
Write-Host "  File count:          $fileCount"
Write-Host ""
Write-Host "Extract the ZIP anywhere writable and launch Carowinds.Passdown.Desktop.exe directly."
Write-Host "Double-click 'Enable Automatic Refresh.cmd' / 'Disable Automatic Refresh.cmd' at the"
Write-Host "release root for optional background refresh setup (no PowerShell typing required)."
Write-Host "Windows-host runtime validation is deferred to Phase 7E (docs/release-strategy.md)."
