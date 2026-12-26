param(
    [ValidateSet("x64", "arm64")]
    [string]$Arch = "x64",
    [string]$OutDir = "",
    [string]$WdkRoot = "",
    [string]$Version = "1.1.0",
    [int]$BuildNumber = 0,
    [switch]$TestSign
)

$ErrorActionPreference = "Stop"

$DriverDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot  = Split-Path -Parent (Split-Path -Parent $DriverDir)
$RootDir   = Split-Path -Parent $RepoRoot

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $RepoRoot "drivers\dist\$Arch"
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

$StageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("NexaDeskIdd-stage-" + $Arch + "-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

function Find-VsDevCmd {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $path = & $vswhere -latest -products * -property installationPath
        if ($path) {
            $cmd = Join-Path $path "Common7\Tools\VsDevCmd.bat"
            if (Test-Path $cmd) { return $cmd }
        }
    }
    foreach ($year in @("2026", "2022", "2019")) {
        foreach ($ed in @("Enterprise", "Professional", "Community", "BuildTools")) {
            foreach ($pf in @("C:\Program Files", "C:\Program Files (x86)")) {
                $cmd = "$pf\Microsoft Visual Studio\$year\$ed\Common7\Tools\VsDevCmd.bat"
                if (Test-Path $cmd) { return $cmd }
            }
        }
    }
    throw "Visual Studio / Build Tools (VsDevCmd.bat) not found."
}

function Find-WindowsSdkRoot {
    $candidates = @()
    try {
        $root = (Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots" -Name "KitsRoot10" -ErrorAction Stop).KitsRoot10
        if ($root) { $candidates += $root.TrimEnd('\') }
    } catch {}
    $candidates += @(
        "C:\Program Files (x86)\Windows Kits\10",
        "C:\Program Files\Windows Kits\10"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path (Join-Path $candidate "Include")) { return $candidate }
    }
    throw "Windows SDK 10 root not found."
}

function Find-WdkIncludeRoot {
    param([string]$Root, [string]$Kind, [string]$Pattern)
    $searchRoots = @()
    if ($Root) {
        $searchRoots += (Join-Path $Root "Include")
    }
    try {
        $kits = (Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots" -Name "KitsRoot10" -ErrorAction Stop).KitsRoot10
        if ($kits) { $searchRoots += (Join-Path $kits.TrimEnd('\') "Include") }
    } catch {}
    foreach ($s in @("C:\Program Files (x86)\Windows Kits\10\Include", "C:\Program Files\Windows Kits\10\Include")) {
        if (Test-Path $s) { $searchRoots += $s }
    }
    foreach ($base in ($searchRoots | Select-Object -Unique)) {
        if (-not (Test-Path $base)) { continue }
        $hits = Get-ChildItem -Path $base -Recurse -Depth 4 -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match $Pattern }
        foreach ($hit in ($hits | Sort-Object FullName -Descending)) {
            if ($Kind -eq "iddcx" -and (Test-Path (Join-Path $hit.FullName "IddCx.h"))) { return $hit }
            if ($Kind -eq "umdf" -and (Test-Path (Join-Path $hit.FullName "wdf.h"))) { return $hit }
        }
    }
    return $null
}

function Find-WdkLib {
    param([string]$Root, [string]$FileName, [string]$Pattern)
    $searchRoots = @()
    if ($Root) {
        $searchRoots += (Join-Path $Root "Lib")
    }
    try {
        $kits = (Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots" -Name "KitsRoot10" -ErrorAction Stop).KitsRoot10
        if ($kits) { $searchRoots += (Join-Path $kits.TrimEnd('\') "Lib") }
    } catch {}
    foreach ($s in @("C:\Program Files (x86)\Windows Kits\10\Lib", "C:\Program Files\Windows Kits\10\Lib")) {
        if (Test-Path $s) { $searchRoots += $s }
    }
    foreach ($base in ($searchRoots | Select-Object -Unique)) {
        if (-not (Test-Path $base)) { continue }
        $hit = Get-ChildItem -Path $base -Recurse -Filter $FileName -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match $Pattern } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($hit) { return $hit.DirectoryName }
    }
    return $null
}

function Find-KitTool {
    param([string]$Root, [string]$Name)
    $searchRoots = @()
    if ($Root) { $searchRoots += (Join-Path $Root "bin") }
    try {
        $kits = (Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots" -Name "KitsRoot10" -ErrorAction Stop).KitsRoot10
        if ($kits) { $searchRoots += (Join-Path $kits.TrimEnd('\') "bin") }
    } catch {}
    foreach ($s in @("C:\Program Files (x86)\Windows Kits\10\bin", "C:\Program Files\Windows Kits\10\bin")) {
        if (Test-Path $s) { $searchRoots += $s }
    }
    foreach ($base in ($searchRoots | Select-Object -Unique)) {
        if (-not (Test-Path $base)) { continue }
        $hit = Get-ChildItem -Path $base -Recurse -Filter $Name -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}

try {
    $sdkRoot = Find-WindowsSdkRoot
    $sdkVerObj = Get-ChildItem (Join-Path $sdkRoot "Include") -Directory -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and
            (Test-Path (Join-Path $_.FullName "um\windows.h"))
        } |
        Sort-Object { [version]$_.Name } -Descending |
        Select-Object -First 1
    if (-not $sdkVerObj) {
        throw "Windows SDK headers not found under $sdkRoot\Include."
    }
    $sdkVer = $sdkVerObj.Name

    $iddcxDir = Find-WdkIncludeRoot -Root $WdkRoot -Kind "iddcx" -Pattern "\\iddcx\\1\.4$"
    if (-not $iddcxDir) {
        $iddcxDir = Find-WdkIncludeRoot -Root $WdkRoot -Kind "iddcx" -Pattern "\\iddcx\\"
    }
    if (-not $iddcxDir) {
        throw "WDK IddCx headers not found. Install the Windows Driver Kit (WDK) matching Windows SDK $sdkVer or pass -WdkRoot with an extracted Microsoft.Windows.WDK.x64 package (the folder containing Include/Lib/bin)."
    }
    $iddcxDir = $iddcxDir.FullName
    $iddcxVer = Split-Path -Leaf $iddcxDir
    $iddcxMajor = ($iddcxVer -split '\.')[0]
    $iddcxMinor = ($iddcxVer -split '\.')[1]

    $umdfDir = Find-WdkIncludeRoot -Root $WdkRoot -Kind "umdf" -Pattern "\\umdf\\2\.25$"
    if (-not $umdfDir) {
        $umdfDir = Find-WdkIncludeRoot -Root $WdkRoot -Kind "umdf" -Pattern "\\umdf\\"
    }
    if (-not $umdfDir) {
        throw "WDK UMDF headers not found. Install the Windows Driver Kit or pass -WdkRoot."
    }
    $umdfDir = $umdfDir.FullName
    $umdfVer = Split-Path -Leaf $umdfDir
    $umdfMajor = ($umdfVer -split '\.')[0]
    $umdfMinor = ($umdfVer -split '\.')[1]

    $archPattern = if ($Arch -eq "arm64") { "\\arm64\\" } else { "\\x64\\" }
    $libUmdf = Find-WdkLib -Root $WdkRoot -FileName "WdfDriverStubUm.lib" -Pattern ($archPattern + "2\.25\\")
    if (-not $libUmdf) {
        $libUmdf = Find-WdkLib -Root $WdkRoot -FileName "WdfDriverStubUm.lib" -Pattern ($archPattern + [regex]::Escape($umdfVer) + "\\")
    }
    $libIddcx = Find-WdkLib -Root $WdkRoot -FileName "IddCxStub.lib" -Pattern ($archPattern + "iddcx\\" + [regex]::Escape($iddcxVer) + "\\")
    if (-not $libUmdf -or -not $libIddcx) {
        throw "WDK stub libraries not found (WdfDriverStubUm.lib, IddCxStub.lib) for Arch=$Arch. Use the matching Microsoft.Windows.WDK.$Arch package or installed WDK."
    }

    $inf2cat = Find-KitTool -Root $WdkRoot -Name "Inf2Cat.exe"
    if (-not $inf2cat) {
        throw "Inf2Cat.exe not found. Install the WDK or pass an extracted Microsoft.Windows.WDK.x64 package containing bin."
    }

    $incUm     = Join-Path $sdkRoot "Include\$sdkVer\um"
    $incShared = Join-Path $sdkRoot "Include\$sdkVer\shared"
    $incUcrt   = Join-Path $sdkRoot "Include\$sdkVer\ucrt"
    $incWinrt  = Join-Path $sdkRoot "Include\$sdkVer\winrt"
    if (-not (Test-Path (Join-Path $incWinrt "wrl.h"))) {
        throw "WRL headers not found under $incWinrt."
    }

    $cleanVer = $Version -replace '^v', ''
    $parts = $cleanVer -split '\.'
    $vMaj = if ($parts.Count -ge 1 -and $parts[0] -match '^\d+$') { [int]$parts[0] } else { 1 }
    $vMin = if ($parts.Count -ge 2 -and $parts[1] -match '^\d+$') { [int]$parts[1] } else { 1 }
    $vPat = if ($parts.Count -ge 3 -and $parts[2] -match '^\d+$') { [int]$parts[2] } else { 0 }
    if ($BuildNumber -lt 0 -or $BuildNumber -gt 65535) {
        throw "BuildNumber must be in 0..65535 (got $BuildNumber)."
    }
    $verComma   = "$vMaj,$vMin,$vPat,$BuildNumber"
    $verStr     = "$vMaj.$vMin.$vPat.$BuildNumber"
    $driverDate = [DateTime]::Now.ToString("MM/dd/yyyy", [Globalization.CultureInfo]::InvariantCulture)

    Write-Host "Using SDK=$sdkVer UMDF=$umdfVer IddCx=$iddcxVer Arch=$Arch Version=$verStr"
    if ($WdkRoot) { Write-Host "WDK source: $WdkRoot" }

    $verHeaderDir = Join-Path $StageDir "gen"
    New-Item -ItemType Directory -Force -Path $verHeaderDir | Out-Null
    $verHeader = @"
#pragma once
#define NEXADESK_VER_COMMA $verComma
#define NEXADESK_VER_STR   "$verStr"
"@
    Set-Content -Path (Join-Path $verHeaderDir "version_gen.h") -Value $verHeader -Encoding ASCII

    $driverStage = Join-Path $StageDir "driver"
    New-Item -ItemType Directory -Force -Path $driverStage | Out-Null

    $vsDevCmd = Find-VsDevCmd
    $vsArch   = if ($Arch -eq "arm64") { "arm64" } else { "amd64" }
    $machine  = if ($Arch -eq "arm64") { "ARM64" } else { "X64" }

    $dllPath   = Join-Path $driverStage "NexaDeskIdd.dll"
    $drvObj    = Join-Path $StageDir "Driver.obj"
    $drvRes    = Join-Path $StageDir "NexaDeskIdd.res"
    $drvSrc    = Join-Path $DriverDir "Driver.cpp"
    $drvRc     = Join-Path $DriverDir "NexaDeskIdd.rc"

    $ctlExe    = Join-Path $OutDir "NexaDeskIddCtl.exe"
    $ctlObj    = Join-Path $StageDir "NexaDeskIddCtl.obj"
    $ctlRes    = Join-Path $StageDir "NexaDeskIddCtl.res"
    $ctlSrc    = Join-Path $DriverDir "NexaDeskIddCtl.cpp"
    $ctlRc     = Join-Path $DriverDir "NexaDeskIddCtl.rc"

    $cmdFile = Join-Path $StageDir "build_all.cmd"
    $cmdBody = @"
@echo off
call "$vsDevCmd" -arch=$vsArch -host_arch=amd64 || exit /b 1

rc.exe /nologo /I"$verHeaderDir" /I"$incUm" /I"$incShared" /fo"$drvRes" "$drvRc" || exit /b 1
cl.exe /nologo /c /EHsc /MT /O2 /W4 /std:c++17 ^
  /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /D_WIN32_WINNT=0x0A00 ^
  /DUMDF_VERSION_MAJOR=$umdfMajor /DUMDF_VERSION_MINOR=$umdfMinor ^
  /DIDDCX_VERSION_MAJOR=$iddcxMajor /DIDDCX_VERSION_MINOR=$iddcxMinor ^
  /I"$DriverDir" /I"$umdfDir" /I"$iddcxDir" /I"$incUm" /I"$incShared" /I"$incUcrt" /I"$incWinrt" ^
  /Fo"$drvObj" "$drvSrc" || exit /b 1
link.exe /nologo /DLL /MANIFEST:NO /SUBSYSTEM:WINDOWS,10.0 /MACHINE:$machine /OUT:"$dllPath" ^
  /LIBPATH:"$libUmdf" /LIBPATH:"$libIddcx" ^
  "$drvObj" "$drvRes" WdfDriverStubUm.lib IddCxStub.lib dxgi.lib d3d11.lib avrt.lib ole32.lib uuid.lib user32.lib advapi32.lib ntdll.lib mincore.lib || exit /b 1

rc.exe /nologo /I"$verHeaderDir" /I"$incUm" /I"$incShared" /fo"$ctlRes" "$ctlRc" || exit /b 1
cl.exe /nologo /c /EHsc /MT /O2 /W4 /std:c++17 ^
  /DUNICODE /D_UNICODE /D_CRT_SECURE_NO_WARNINGS /D_WIN32_WINNT=0x0A00 ^
  /I"$DriverDir" /I"$incUm" /I"$incShared" /I"$incUcrt" ^
  /Fo"$ctlObj" "$ctlSrc" || exit /b 1
link.exe /nologo /SUBSYSTEM:CONSOLE,10.0 /MACHINE:$machine /OUT:"$ctlExe" ^
  "$ctlObj" "$ctlRes" cfgmgr32.lib setupapi.lib newdev.lib user32.lib advapi32.lib crypt32.lib || exit /b 1
"@
    Set-Content -Path $cmdFile -Value $cmdBody -Encoding ASCII

    cmd.exe /c "`"$cmdFile`""
    if ($LASTEXITCODE -ne 0) {
        throw "Compilation failed with exit code $LASTEXITCODE"
    }

    $infArch = if ($Arch -eq "arm64") { "NTARM64" } else { "NTamd64" }
    $infDest = Join-Path $driverStage "NexaDeskIdd.inf"
    $infRaw  = Get-Content (Join-Path $DriverDir "NexaDeskIdd.inf") -Raw
    $infRaw  = $infRaw -replace '\$ARCH\$', $infArch
    $infRaw  = $infRaw -replace 'UmdfLibraryVersion=.*', "UmdfLibraryVersion=$umdfVer.0"
    $infRaw  = $infRaw -replace 'DriverVer=.*', "DriverVer=$driverDate,$verStr"
    Set-Content -Path $infDest -Value $infRaw -NoNewline -Encoding ASCII

    $signtool = $null
    if ($TestSign) {
        $signtool = Find-KitTool -Root "" -Name "signtool.exe"
        if (-not $signtool) {
            throw "signtool.exe not found under Windows Kits bin."
        }

        $certSubject = "CN=NexaDesk Virtual Display Test"
        $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $certSubject } | Select-Object -First 1
        if (-not $cert) {
            $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $certSubject -CertStoreLocation Cert:\CurrentUser\My -HashAlgorithm SHA256 -KeyLength 2048
        }
        $cerPath = Join-Path $OutDir "NexaDeskIddTest.cer"
        Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null

        # Sign the driver DLL and helper EXE before generating the catalog so the
        # catalog hashes include their final signed bytes.
        foreach ($target in @($dllPath, $ctlExe)) {
            & $signtool sign /v /s My /n "NexaDesk Virtual Display Test" /fd SHA256 $target
            if ($LASTEXITCODE -ne 0) {
                throw "signtool failed for $target"
            }
        }
    }

    $catOs = if ($Arch -eq "arm64") { "10_VB_ARM64" } else { "10_X64" }
    & $inf2cat "/driver:$driverStage" "/os:$catOs" "/uselocaltime"
    if ($LASTEXITCODE -ne 0) {
        throw "Inf2Cat.exe failed with exit code $LASTEXITCODE"
    }

    $catStage = Join-Path $driverStage "NexaDeskIdd.cat"
    if (-not (Test-Path $catStage)) {
        throw "Expected catalog file was not produced: $catStage"
    }

    if ($TestSign) {
        & $signtool sign /v /s My /n "NexaDesk Virtual Display Test" /fd SHA256 $catStage
        if ($LASTEXITCODE -ne 0) {
            throw "signtool failed for catalog"
        }
    }

    foreach ($item in @(
        @($dllPath, "NexaDeskIdd.dll"),
        @($infDest, "NexaDeskIdd.inf"),
        @($catStage, "NexaDeskIdd.cat"),
        @((Join-Path $DriverDir "LICENSE"), "LICENSE")
    )) {
        Copy-Item -Force $item[0] (Join-Path $OutDir $item[1])
    }

    if ($TestSign) {
        Write-Host "Test-signed package ready in $OutDir (certificate: $(Join-Path $OutDir 'NexaDeskIddTest.cer'))"
    } else {
        Write-Host "Built unsigned package in $OutDir"
    }
} finally {
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $StageDir
}
