# NexaDesk Virtual Display Adapter

A local, open-source Windows Indirect Display Driver (`UMDF2` + `IddCx 1.4`) and
standalone controller for NexaDesk. It provides the optional **Virtual display**
feature in **Settings > General**: during signed-in account sessions it plugs
in a virtual monitor and temporarily makes it the Windows primary display so
screen capture and remote input target the virtual monitor.

- Device name: **NexaDesk Virtual Display Adapter**
- Hardware IDs: `Root\NexaDeskIdd` / `NexaDeskIdd`
- Driver binary: `NexaDeskIdd.dll` (installed to `%SystemRoot%\System32\drivers\UMDF\`)
- Device interface: `{d78d11da-2901-4014-acc2-71e67824235b}`
- Controller/installer CLI: `NexaDeskIddCtl.exe`
- Provider: `NexaDesk`

The driver is a rebranded and adapted derivative of
[`yahaa/vdisplay-idd`](https://github.com/yahaa/vdisplay-idd), used under the MIT
License (see [`LICENSE`](./LICENSE)). It does not collect telemetry, store
personal data, or open network connections.

## How NexaDesk uses it

1. At startup (after installation), the adapter is present in Device Manager
   under **Display adapters**, with **0 monitors plugged in** so no ghost display
   exists.
2. When **Settings > General > Virtual display** is enabled and a signed-in
   Host account session starts, `NexaDeskVirtualDisplay.cs` opens the device
   interface and sends `IOCTL_NEXADESK_IDD_SET_MODE` with `flags = 0`.
3. The adapter creates a virtual monitor using the current primary-screen size
   (320–3840 px per dimension, 30–120 Hz). `DisplayConfigPrimarySwitch.cs` then
   makes the virtual monitor the Windows **primary** display for the session:
   it first tries `SetDisplayConfig` with the physical and virtual displays kept
   active; on adapters that reject supplied configurations containing the GPU
   path, it falls back to the staged `ChangeDisplaySettingsEx` path (virtual
   monitor primary at (0,0), physical displays extended to its right), and
   finally to a supplied DisplayConfig that isolates the virtual monitor. Screen
   capture and normalized remote input follow `Screen.PrimaryScreen`, so the
   stream and injected input target the virtual monitor's desktop.
4. When the session ends, the switch restores the physical monitor as primary at
   (0,0) with the virtual monitor extended to the right, then the owning handle
   is closed and the driver unplugs the virtual monitor. If the app exits or
   crashes, `EvtFileCleanup` unplugs it automatically and Windows falls back to
   the remaining physical display. The legacy fallback keeps the temporary
   layout in the DisplayConfig database, so the next completed session restores
   the physical-primary layout even after a crash.
5. Self-sessions and guest Remote Support (Device ID + verification code) do not
   create the virtual display.

The driver must be signed to load on Windows. A normal public installer needs a
Microsoft-attested (or WHQL) signed driver; an unsigned or test-signed package
only loads on PCs that trust its certificate. The current build ships a
test-signed development package, not a Microsoft-signed driver. Starting with
build 7, NexaDesk setup offers a default-checked **Virtual display** task
(`Install NexaDesk Virtual Display Adapter (test-signed; trusts the bundled test
certificate)`) when the driver package is staged. When selected, setup runs
`NexaDeskIddCtl.exe install`, which imports `NexaDeskIddTest.cer` into
`LocalMachine\Root` and `LocalMachine\TrustedPublisher`, stages the driver, and
creates or updates the root display adapter. Driver failures are shown in an
error dialog (and written to the setup log for silent installs) and recorded in
`%ProgramData%\NexaDesk\virtual-display-install.log`.

If the driver package is not staged, setup still installs the app without the
optional driver, and the **Virtual display** toggle stays disabled. If Secure
Boot is enabled, Windows may still reject the test-signed driver even when the
certificate is trusted; build 7 reports that condition in the setup dialog and
log. Public distribution still requires Microsoft attestation or WHQL signing.
Development builds can be self-signed with `build.ps1 -TestSign` for local
testing.

## Files

| File | Purpose |
| --- | --- |
| `Driver.cpp`, `Driver.h` | UMDF2 / IddCx indirect display driver implementation with handle-scoped auto-unplug |
| `NexaDeskIddIoctl.h` | Shared IOCTL, GUID, and structure definitions |
| `NexaDeskIdd.inf` | Driver manifest (`$ARCH$` is replaced with `NTamd64` or `NTARM64` at build time) |
| `NexaDeskIdd.rc` | Driver version resource |
| `NexaDeskIddCtl.cpp`, `NexaDeskIddCtl.rc` | CLI controller and installer/uninstaller |
| `build.ps1` | Reproducible driver build, catalog generation, and optional test signing |
| `LICENSE` | MIT license for the adapted driver sources |

## IOCTL protocol

| Control code | Value | Request | Response |
| --- | --- | --- | --- |
| `IOCTL_NEXADESK_IDD_PING` | `0x00232000` | none | `NEXADESK_IDD_STATUS` |
| `IOCTL_NEXADESK_IDD_SET_MODE` | `0x00232004` | `NEXADESK_IDD_MODE_REQ` | `NEXADESK_IDD_STATUS` |
| `IOCTL_NEXADESK_IDD_UNPLUG` | `0x00232008` | none | `NEXADESK_IDD_STATUS` |

`NEXADESK_IDD_MODE_REQ::flags`:

- `0x00000001` (`NEXADESK_IDD_FLAG_FORCE_REPLUG`): force monitor departure and
  arrival instead of an in-place mode update.
- `0x00000002` (`NEXADESK_IDD_FLAG_PERSIST`): keep the monitor plugged after the
  caller closes its handle.
- `0`: bind the monitor to the calling handle so closing it unplugs the monitor.

## Build

Requirements:

- Visual Studio 2022/2026 Build Tools with the Desktop C++ workload (MSVC
  `cl.exe`, `link.exe`, and `rc.exe`).
- Windows SDK 10.0.26100 (or compatible installed Windows SDK with headers,
  `signtool.exe`, and `makecat.exe`).
- WDK headers and tools: either an installed Windows Driver Kit or an extracted
  `Microsoft.Windows.WDK.x64` NuGet package (the folder containing `Include/`,
  `Lib/`, and `bin/`) passed with `-WdkRoot`.

```powershell
# Installed WDK
powershell -ExecutionPolicy Bypass -File .\drivers\NexaDeskIdd\build.ps1

# Extracted WDK NuGet package
powershell -ExecutionPolicy Bypass -File .\drivers\NexaDeskIdd\build.ps1 `
  -WdkRoot "C:\path\to\wdk\pkg\c"
```

Output goes to `drivers\dist\x64\`:

- `NexaDeskIdd.dll`
- `NexaDeskIdd.inf` (stamped with `NTamd64`, `UmdfLibraryVersion=2.25.0`, and `DriverVer`)
- `NexaDeskIdd.cat` (generated by `Inf2Cat /os:10_X64` with signability checks)
- `NexaDeskIddCtl.exe`
- `NexaDeskIddTest.cer` (test-signed builds only; public certificate imported during install)
- `LICENSE`

### Development test signing

For local development on a test machine with Secure Boot disabled (or test
signing allowed), `-TestSign` creates a `CN=NexaDesk Virtual Display Test`
code-signing certificate in `Cert:\CurrentUser\My`, signs the DLL and CLI,
generates the catalog, signs the catalog, and exports `NexaDeskIddTest.cer`:

```powershell
powershell -ExecutionPolicy Bypass -File .\drivers\NexaDeskIdd\build.ps1 `
  -WdkRoot "C:\path\to\wdk\pkg\c" -TestSign
```

These steps require an elevated PowerShell and user approval because they change
system certificate configuration (and, if needed, boot configuration):

```powershell
# 1. Install the adapter (also done automatically by NexaDesk setup).
#    When NexaDeskIddTest.cer is next to the INF, install imports it into
#    LocalMachine\Root and LocalMachine\TrustedPublisher first.
.\drivers\dist\x64\NexaDeskIddCtl.exe install `
  (Resolve-Path .\drivers\dist\x64\NexaDeskIdd.inf).Path
.\drivers\dist\x64\NexaDeskIddCtl.exe status

# 2. Optional manual smoke test: hold a monitor for a few seconds, then close it
#    (in another terminal run `NexaDeskIddCtl.exe status` while the process runs)
.\drivers\dist\x64\NexaDeskIddCtl.exe hold 1920 1080 60
.\drivers\dist\x64\NexaDeskIddCtl.exe status
```

On the Windows 10 test machine, trusting the certificate in the two
`LocalMachine` stores was sufficient to load and restart the UMDF2 driver with
`testsigning` left off (`ROOT\DISPLAY\0001`, status OK). On other PCs, build 7
setup performs that trust through the bundled certificate and the **Virtual
display** task; the CLI records diagnostics in
`%ProgramData%\NexaDesk\virtual-display-install.log`. If driver signature
enforcement still blocks the package on another machine with Secure Boot
disabled, enable test signing, then reboot:

```powershell
bcdedit /set testsigning on
Restart-Computer
```

To remove the test setup:

```powershell
.\drivers\dist\x64\NexaDeskIddCtl.exe uninstall
# Only if test signing was enabled:
bcdedit /set testsigning off
Restart-Computer
```

`NexaDeskIddCtl.exe uninstall` unplugs any active monitor, removes the adapter
device node, and removes the bundled test certificate from both LocalMachine
stores on a best-effort basis. Uninstalling NexaDesk runs it automatically.

For a public release, the driver DLL and catalog must be signed through the
Microsoft Hardware Dev Center (attestation or WHQL). Self-signed builds are for
local testing only and must not be distributed as a normal release.

## CLI reference

Run install/uninstall from an elevated prompt. `status`, `set`, `hold`, and
`unplug` can be used by a normal interactive user once the driver is installed.

```text
NexaDeskIddCtl.exe install [path\to\NexaDeskIdd.inf]
NexaDeskIddCtl.exe uninstall
NexaDeskIddCtl.exe status
NexaDeskIddCtl.exe set <width> <height> [refresh_hz] [--replug]
NexaDeskIddCtl.exe hold <width> <height> [refresh_hz] [--replug]
NexaDeskIddCtl.exe unplug
```

- `install` trusts the bundled `NexaDeskIddTest.cer` (when next to the INF) in
  `LocalMachine\Root` and `LocalMachine\TrustedPublisher`, stages the INF with
  `pnputil /add-driver ... /install`, and creates or updates the
  root-enumerated `Root\NexaDeskIdd` display device. It logs Secure Boot and
  test-signing state plus every step to
  `%ProgramData%\NexaDesk\virtual-display-install.log`, and reports failures
  with a non-zero exit code.
- `uninstall` unplugs any active monitor, removes NexaDesk adapter device nodes,
  and removes the bundled test certificate from both LocalMachine stores on a
  best-effort basis. The staged driver package remains in the driver store until
  removed by Windows or `pnputil /delete-driver`.
- `set` sets a persistent monitor that stays plugged after the CLI exits.
- `hold` owns the monitor from the CLI process and unplugs it on Ctrl+C or exit.
- `unplug` removes the active virtual monitor.

## Installer integration

`windows-app\NexaDesk.iss` adds a default-checked `virtualdisplay` task when the
driver files are staged. After files are copied, setup (`CurStepChanged`) runs
`NexaDeskIddCtl.exe install` when that task is selected, shows an error dialog
on failure (or logs it in silent mode), and mentions Secure Boot when relevant.
A `[UninstallRun]` entry runs `NexaDeskIddCtl.exe uninstall`. The app setup
script `windows-app\build-installer.ps1` copies `drivers\dist\x64\*` into
`drivers\NexaDeskIdd\` in the publish directory when that folder has been built,
including `NexaDeskIddTest.cer` for test-signed packages. Building the app alone
does not require the driver.
