# Nexa Remote

Nexa Remote is a Windows-to-Windows prototype. One Windows app acts as both Host and Controller. Run a copy on each computer and sign both copies in to the same account.

## License

This project is licensed under the Apache License, Version 2.0. See [LICENSE](./LICENSE).

## What works today

- Open the Home dashboard, create an account, and sign in to the Windows app. Email/password sign-in is available; Google sign-in is enabled only after a Google Desktop OAuth Client ID is configured on the server.
- Open the hamburger menu for Settings, help, the contact website, app version, and update-check status. Settings has General, Security, Keyboard, and Network tabs. Start with Windows, keep-awake, download-folder selection, and minimize-to-tray are available; controls for unfinished features remain disabled.
- Update checks run at startup by default and can also be started from the hamburger menu. When a newer build is published, the app asks before downloading and opening the installer; it never installs silently.
- Open Remote Support from the Home page without signing in. The Host and Controller use a Device ID and temporary verification code; this guest flow does not add the devices to a user's account.
- View registered devices on the signed-in dashboard. This list reflects registered devices and last-seen data, not live online status.
- Register Host and Controller device identities using non-exportable ECDSA P-256 keys.
- Enable Remote Support on the Host to display its 9-digit Device ID and temporary verification code.
- Connect from the other copy using the Host's ID and current code. An enabled Host plus a valid code authorizes the session without a separate approval prompt.
- The Host displays a visible screen-sharing window with a Stop button. The code can refresh after each session or every 1, 12, or 24 hours; timed refresh can also be disabled.
- The service verifies one-time signed challenges for device enrollment, Host settings, and session actions. Verification codes are stored as salted PBKDF2 hashes and code-based session requests are rate limited.
- From the signed-in dashboard, request a screen-view session with another Host device in the same account. The Host must approve the request; the Controller can switch between **Fit** and **100%** view modes and end the session.
- The Host can optionally trust a Controller while approving a screen-view request. That exact device pair can auto-approve future screen-view sessions until revoked from **Settings > Security > Trusted Controllers**; revoking also ends its active screen-view sessions. This trust does not enable keyboard/mouse control, file transfer, or other tools.
- Share a primary-screen preview over an authenticated TLS WebSocket. The relay forwards frames but does not provide end-to-end media encryption.
- Each registered device has a **More Tools** menu. View Mode is available for Host devices; File Transfer, Terminal, Port Forwarding, Wake-on-LAN, Restart, and Shut Down remain unavailable until their secure control and authorization flows are implemented.

This is currently a screen-viewing prototype, not full remote desktop. Remote keyboard/mouse input, audio, file transfer, P2P, and E2EE media protection are not implemented. The server relays screen frames and can access their contents. Do not expose this prototype to the Internet or rely on it for sensitive remote access.

## Google sign-in

Google sign-in uses the system browser with PKCE and a loopback callback. Create an OAuth client of type **Desktop app** in Google Cloud, then configure its Client ID as `NEXA_REMOTE_GOOGLE_CLIENT_ID` and its client secret as `NEXA_REMOTE_GOOGLE_CLIENT_SECRET` in the server environment. The app fetches the public Client ID from `/auth/google/config`; the Google button stays unavailable until both settings are present. The authorization code is exchanged by the server so the client secret never enters the Windows app. Email/password remains available as an alternative.

For the Armbian service, add both variables to `/etc/nexa-remote.env` and restart `nexa-remote`. Do not put credentials or OAuth secrets in the repository or share the client secret in chat. The server validates Google ID tokens and links sign-in to the verified Google email; automatic token refresh is not implemented.

## Installer and update releases

The Windows app uses a monotonically increasing build number from `windows-app\build-number.txt`. Create a release with Inno Setup 6 and the .NET 10 SDK:

```powershell
winget install --id JRSoftware.InnoSetup --exact
.\remote-access-app\windows-app\build-installer.ps1 -ReleaseNotes "Describe this release"
```

The script increments the build number after a successful package and writes the installer plus a `webroot` upload directory under `windows-app\artifacts\release`. Upload the contents of `webroot` to the CSLink site under `/nexa-remote/`. The `latest.json` manifest and versioned installer must be publicly readable at the URLs in the manifest. Add `site\nexa-remote\homepage-section.html` to the existing CSLink homepage template to advertise the download; it is a separate snippet and does not replace the link-shortener content.

The update client only accepts HTTPS assets from `cslink.web.id`, compares numeric build numbers, and verifies the downloaded installer SHA-256 against the manifest before opening it. The installer is not Authenticode-signed because no signing certificate is available; Windows may warn that the publisher is unknown. A matching hash protects against download corruption, but does not protect against a compromised website serving both a replaced manifest and installer. Keep publishing access to the CSLink update directory restricted.

## Run locally on Windows

Requires the .NET 10 SDK. Open PowerShell in the repository root. Node.js is only needed for the optional API smoke test below.

1. Trust the ASP.NET Core development certificate. Windows will ask you to confirm:

   ```powershell
   dotnet dev-certs https --trust
   ```

2. Start the local account/session server in one terminal:

   ```powershell
   dotnet run --project .\remote-access-app\server\NexaRemote.Server.csproj
   ```

   The local server listens at `https://localhost:7443`. Keep this terminal open.

3. Start the single Windows app:

   ```powershell
   $env:NEXA_REMOTE_SERVER_URL = "https://localhost:7443/"
   dotnet run --project .\remote-access-app\windows-app\NexaRemote.App.csproj
   ```

4. On first launch, use the Home page to sign in or create an account. Run the same app on both computers and sign in to the same account. On the Controller, select a Host device and choose **Mode tampilan**; approve the request on the Host. You can also use **Start Session** without signing in: enter the Host's Device ID and temporary code. Stop sharing from the Host's visible sharing window or end the session from the Controller.

The app defaults to `https://remote.rainbowprinting.web.id/`. Set `NEXA_REMOTE_SERVER_URL` as shown above to use a local server. The Armbian deployment uses a Cloudflare Tunnel, so it does not require opening an inbound application port on the router.

The server stores its SQLite database under the current user's local application data directory (`NexaRemote\Server`). On startup it upgrades earlier session and device schemas in place, preserving account, device, and session records. Existing devices receive a Support ID, but Remote Support remains disabled until explicitly enabled.

## Armbian deployment

The server is published as a self-contained Linux ARM64 application and runs as the `nexa-remote` systemd service. Its database is stored at `/var/lib/nexa-remote`; the service listens only on `127.0.0.1:5001`, and the Cloudflare Tunnel forwards `remote.rainbowprinting.web.id` to it. The systemd unit is in [deploy/nexa-remote.service](./deploy/nexa-remote.service).

Production account registration is disabled by default. To create the first account on a fresh database, set `NEXA_REMOTE_ALLOW_REGISTRATION=true` in `/etc/nexa-remote.env` and restart the service. Only the first successful registration is accepted while the database is empty; set it back to `false` after account setup.

## Verify the local API flow

With the local server running, use this command from the repository root:

```powershell
node .\remote-access-app\server\smoke-test.mjs
```

The smoke test is restricted to `https://localhost` and accepts the local development certificate for test purposes. It creates a random test account and two test devices in the server database, then checks signed enrollment, rejection of an invalid code, code-authorized session creation, synthetic binary screen-frame relay, session ending, and code invalidation/refresh.

## Build

```powershell
dotnet build .\remote-access-app\NexaRemote.Windows.slnx
```

## Android (deferred)

The Android shell is kept in `android-controller` but is not part of the current Windows-to-Windows milestone.
