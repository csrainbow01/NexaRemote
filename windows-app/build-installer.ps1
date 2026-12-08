param(
    [string]$ReleaseNotes = "Bug fixes and improvements."
)

$ErrorActionPreference = "Stop"
$appDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectPath = Join-Path $appDirectory "NexaRemote.App.csproj"
$buildNumberPath = Join-Path $appDirectory "build-number.txt"
$scriptPath = Join-Path $appDirectory "NexaRemote.iss"
$siteDirectory = Join-Path (Split-Path -Parent $appDirectory) "site\nexa-remote"
$releaseDirectory = Join-Path $appDirectory "artifacts\release"
$publishDirectory = Join-Path $releaseDirectory "publish"
$installerDirectory = Join-Path $releaseDirectory "installers"
$webRootDirectory = Join-Path $releaseDirectory "webroot"
$version = "1.0.0"

$currentBuildText = (Get-Content -LiteralPath $buildNumberPath -Raw).Trim()
$currentBuildNumber = 0
if (-not [int]::TryParse($currentBuildText, [ref]$currentBuildNumber) -or $currentBuildNumber -lt 0) {
    throw "build-number.txt must contain a non-negative integer."
}
$nextBuildNumber = $currentBuildNumber + 1

New-Item -ItemType Directory -Force -Path $publishDirectory, $installerDirectory, $webRootDirectory | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $webRootDirectory "releases") | Out-Null
$obsoleteHomepageSection = Join-Path $webRootDirectory "homepage-section.html"
if (Test-Path -LiteralPath $obsoleteHomepageSection) {
    Remove-Item -LiteralPath $obsoleteHomepageSection -Force
}

& dotnet publish $projectPath `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    "-p:BuildNumber=$nextBuildNumber" `
    --output $publishDirectory
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$compiler = (Get-Command "ISCC.exe" -ErrorAction SilentlyContinue).Source
if ([string]::IsNullOrWhiteSpace($compiler)) {
    $candidates = @(
        "C:\Program Files\Inno Setup 7\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
        "C:\Program Files\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
    )
    $compiler = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if ([string]::IsNullOrWhiteSpace($compiler)) {
    throw "Inno Setup 6 or newer is required. Install it with: winget install --id JRSoftware.InnoSetup --exact"
}

$compilerArguments = @(
    "/DMyAppVersion=$version",
    "/DMyBuildNumber=$nextBuildNumber",
    "/DPublishDir=`"$publishDirectory`"",
    "/DOutputDir=`"$installerDirectory`"",
    $scriptPath
)
$previousErrorAction = $ErrorActionPreference
$ErrorActionPreference = "Continue"
try {
    & $compiler @compilerArguments
    $compilerExitCode = $LASTEXITCODE
}
finally {
    $ErrorActionPreference = $previousErrorAction
}
if ($compilerExitCode -ne 0) {
    throw "Inno Setup failed with exit code $compilerExitCode."
}

$installerName = "NexaRemoteSetup-build-$nextBuildNumber.exe"
$installerPath = Join-Path $installerDirectory $installerName
if (-not (Test-Path -LiteralPath $installerPath)) {
    throw "Inno Setup completed without producing $installerName."
}

$webReleasesDirectory = Join-Path $webRootDirectory "releases"
$webInstallerPath = Join-Path $webReleasesDirectory $installerName
Copy-Item -LiteralPath $installerPath -Destination $webInstallerPath -Force
$hash = (Get-FileHash -LiteralPath $webInstallerPath -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [ordered]@{
    version = $version
    buildNumber = $nextBuildNumber
    downloadUrl = "https://cslink.web.id/nexa-remote/releases/$installerName"
    sha256 = $hash
    releaseNotes = $ReleaseNotes
    publishedAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
}
$manifestJson = $manifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText(
    (Join-Path $webRootDirectory "latest.json"),
    $manifestJson,
    [System.Text.UTF8Encoding]::new($false))
Get-ChildItem -LiteralPath $siteDirectory -Force |
    Where-Object { $_.Name -ne "latest.json" } |
    ForEach-Object {
        Copy-Item -LiteralPath $_.FullName `
            -Destination (Join-Path $webRootDirectory $_.Name) -Recurse -Force
    }
[System.IO.File]::WriteAllText(
    $buildNumberPath,
    "$nextBuildNumber$([Environment]::NewLine)",
    [System.Text.UTF8Encoding]::new($false))

Write-Host "Installer: $installerPath"
Write-Host "CSLink upload directory: $webRootDirectory"
Write-Host "Build number: $nextBuildNumber"
Write-Host "SHA-256: $hash"
