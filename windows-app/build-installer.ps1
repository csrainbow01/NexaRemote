param(
    [string]$ReleaseNotes = "Bug fixes and improvements."
)

$ErrorActionPreference = "Stop"
$appDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectPath = Join-Path $appDirectory "NexaRemote.App.csproj"
$buildNumberPath = Join-Path $appDirectory "build-number.txt"
$scriptPath = Join-Path $appDirectory "NexaDesk.iss"
$siteDirectory = Join-Path (Split-Path -Parent $appDirectory) "site\nexa-remote"
$releaseDirectory = Join-Path $appDirectory "artifacts\release"
$publishDirectory = Join-Path $releaseDirectory "publish"
$installerDirectory = Join-Path $releaseDirectory "installers"
$webRootDirectory = Join-Path $releaseDirectory "webroot"
$version = "1.1.0"

$currentBuildText = (Get-Content -LiteralPath $buildNumberPath -Raw).Trim()
$currentBuildNumber = 0
if (-not [int]::TryParse($currentBuildText, [ref]$currentBuildNumber) -or $currentBuildNumber -lt 0) {
    throw "build-number.txt must contain a non-negative integer."
}
$nextBuildNumber = $currentBuildNumber + 1

# Rebuild the publish and webroot staging directories so files from an older
# executable name or a previous release can never leak into this package.
foreach ($stagingDirectory in @($publishDirectory, $webRootDirectory)) {
    if (Test-Path -LiteralPath $stagingDirectory) {
        Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
    }
}
New-Item -ItemType Directory -Force -Path $publishDirectory, $installerDirectory, $webRootDirectory | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $webRootDirectory "releases") | Out-Null

& dotnet publish $projectPath `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    "-p:BuildNumber=$nextBuildNumber" `
    --output $publishDirectory
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

# Stage the NexaDesk Virtual Display Adapter package built by
# ..\drivers\NexaDeskIdd\build.ps1 (optional; the app still installs without it).
$driverDirectory = Join-Path (Split-Path -Parent $appDirectory) "drivers\dist\x64"
$driverFiles = @("NexaDeskIdd.dll", "NexaDeskIdd.inf", "NexaDeskIdd.cat", "NexaDeskIddCtl.exe")
$missingDriverFiles = @($driverFiles | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $driverDirectory $_))
})
if ($missingDriverFiles.Count -eq 0) {
    $driverStaging = Join-Path $publishDirectory "drivers\NexaDeskIdd"
    New-Item -ItemType Directory -Force -Path $driverStaging | Out-Null
    foreach ($driverFile in $driverFiles) {
        Copy-Item -LiteralPath (Join-Path $driverDirectory $driverFile) -Destination $driverStaging -Force
    }
    $driverLicense = Join-Path $driverDirectory "LICENSE"
    if (Test-Path -LiteralPath $driverLicense) {
        Copy-Item -LiteralPath $driverLicense -Destination $driverStaging -Force
    }
    # Test-signed development packages ship the public test certificate so
    # NexaDeskIddCtl install can trust it on machines other than the build host.
    # Production Microsoft-signed packages do not include this file.
    $driverTestCertificate = Join-Path $driverDirectory "NexaDeskIddTest.cer"
    if (Test-Path -LiteralPath $driverTestCertificate) {
        Copy-Item -LiteralPath $driverTestCertificate -Destination $driverStaging -Force
    }
} else {
    Write-Warning ("NexaDesk Virtual Display Adapter package is incomplete in $driverDirectory " +
        "(missing: $($missingDriverFiles -join ', ')); packaging without the optional driver.")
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

$installerName = "NexaDeskSetup-build-$nextBuildNumber.exe"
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
    downloadUrl = "https://cslink.web.id/nexa-remote/releases/${installerName}?v=$hash"
    sha256 = $hash
    releaseNotes = $ReleaseNotes
    publishedAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
}
$manifestJson = $manifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText(
    (Join-Path $webRootDirectory "latest.json"),
    $manifestJson,
    [System.Text.UTF8Encoding]::new($false))
Copy-Item -Path (Join-Path $siteDirectory "*") `
    -Destination $webRootDirectory -Recurse -Force
[System.IO.File]::WriteAllText(
    $buildNumberPath,
    "$nextBuildNumber$([Environment]::NewLine)",
    [System.Text.UTF8Encoding]::new($false))

Write-Host "Installer: $installerPath"
Write-Host "CSLink upload directory: $webRootDirectory"
Write-Host "Build number: $nextBuildNumber"
Write-Host "SHA-256: $hash"
