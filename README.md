# Nexa Remote

<p align="center"><img src="site/nexa-remote/logo-lockup.svg" alt="Nexa Remote" width="480"></p>

[![Windows build](https://github.com/csrainbow01/NexaRemote/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/csrainbow01/NexaRemote/actions/workflows/build.yml)

Nexa Remote is a Windows-to-Windows prototype. One Windows app acts as both Host and Controller. Run a copy on each computer and sign both copies in to the same account.

## Open source, privacy, and code signing

- Source code: [github.com/csrainbow01/NexaRemote](https://github.com/csrainbow01/NexaRemote)
- License: [Apache License 2.0](./LICENSE)
- Homepage: [nexa-remote.cslink.web.id](https://nexa-remote.cslink.web.id/) (Indonesian) · [English](https://nexa-remote.cslink.web.id/en/)
- Privacy policy: [PRIVACY.md](./PRIVACY.md) · [live policy, ID](https://nexa-remote.cslink.web.id/privacy.html) · [live policy, EN](https://nexa-remote.cslink.web.id/en/privacy.html)
- Release integrity and code signing policy: [CODE_SIGNING_POLICY.md](./CODE_SIGNING_POLICY.md) · [live policy, ID](https://nexa-remote.cslink.web.id/code-signing-policy.html) · [live policy, EN](https://nexa-remote.cslink.web.id/en/code-signing-policy.html)

The project does not currently have an Authenticode code-signing certificate. Build 10 and all current release installers are unsigned, so Windows may show an unknown publisher warning. Verify the installer SHA-256 against the official manifest before running it.

## Brand assets

- `site/nexa-remote/logo-mark.svg` — app mark used by the site header, footer, favicon, and social image.
- `site/nexa-remote/logo-lockup.svg` — horizontal lockup used in this README and for project branding.
- `windows-app/Assets/NexaRemote.ico` — multi-size Windows icon embedded in the app and installer.
- `windows-app/Assets/wizard-large.png` and `wizard-small.png` — Inno Setup wizard artwork.
- `windows-app/Languages/Indonesian.isl` — Indonesian installer translations from the Inno Setup project; the setup wizard offers both English and Indonesian and follows the Windows UI language.

The same mark drives the favicon, Open Graph image, application icon, tray icon, and installer icon. The published build 4 installer was packaged before this branding pass, so it still uses the previous icon; build 5 and later use the new logo.

## License

This project is licensed under the Apache License, Version 2.0. See [LICENSE](./LICENSE).

## What works today

- Open the Home dashboard, create an account, and sign in to the Windows app. Each person uses their own account and sees only the devices registered to that account. Email/password sign-in is available; Google sign-in is enabled only after a Google Desktop OAuth Client ID is configured on the server. A verified Google email that is not registered yet receives its own account automatically.
- Stay signed in after closing or updating the app. The app stores an encrypted refresh token with Windows DPAPI, rotates it automatically, and restores the account at startup. Passwords are never stored. Choosing **Keluar / ganti akun** removes the saved session.
- Open the hamburger menu for Settings, help, the contact website, app version, and update-check status. Settings has General, Security, Keyboard, and Network tabs. Start with Windows, keep-awake, download-folder selection, and minimize-to-tray are available; controls for unfinished features remain disabled.
- Update checks run at startup by default and can also be started from the hamburger menu. When a newer build is published, the app asks before downloading and opening the installer; it never installs silently.
- Open Remote Support from the Home page without signing in. The Host and Controller use a Device ID and temporary verification code; this guest flow does not add the devices to a user's account.
- View registered devices on the signed-in dashboard. This list reflects registered devices and last-seen data, not live online status.
- Register Host and Controller device identities using non-exportable ECDSA P-256 keys.
- Enable Remote Support on the Host to display its 9-digit Device ID and temporary verification code.
- Connect from the other copy using the Host's ID and current code. An enabled Host plus a valid code authorizes the session without a separate approval prompt.
- The Host displays a visible screen-sharing window with a Stop button and a control-permission button. When control becomes active, the sharing window and the main app minimize out of the shared screen, and a tray icon restores them or ends the session. The code can refresh after each session or every 1, 12, or 24 hours; timed refresh can also be disabled.
- The service verifies one-time signed challenges for device enrollment, Host settings, and session actions. Verification codes are stored as salted PBKDF2 hashes and code-based session requests are rate limited.
- From the signed-in dashboard, request a screen-view session with another Host device in the same account. The Host must approve the request; the Controller can switch between **Fit** and **100%** view modes and end the session.
- While a session is connected, the Host can press **Izinkan kendali** in its visible sharing window to allow remote keyboard and mouse input. Control is off by default, is shown in red while active, is never implied by trusting a Controller, and is revoked automatically when the session or connection ends or when the Host presses **Cabut kendali**. The Host's pointer is drawn into the stream so the Controller can see remote cursor movement.
- The Host can optionally trust a Controller while approving a screen-view request, or later from the **Percayai Controller** button in the sharing window during an active account session. That exact device pair can auto-approve future screen-view sessions until revoked from **Settings > Security > Trusted Controllers**; revoking also ends its active screen-view sessions. This trust does not enable keyboard/mouse control, file transfer, or other tools.
- The Controller can request **akses penuh** before starting a session. The Host sees the request in the connection-permission dialog and must approve it, including when the Controller is already trusted. Approval grants screen viewing and keyboard/mouse control for that session only; it does not change the saved trust setting, and the Host can revoke control at any time.
- Share a primary-screen preview over an authenticated TLS WebSocket. The relay forwards frames and input messages but does not provide end-to-end media encryption.
- Each registered device has a **More Tools** menu. View Mode is available for Host devices; File Transfer, Terminal, Port Forwarding, Wake-on-LAN, Restart, and Shut Down remain unavailable until their secure control and authorization flows are implemented.

This is a screen-viewing and basic input-control prototype, not full remote desktop. Audio, file transfer, P2P, and E2EE media protection are not implemented. The server relays screen frames and control input and can access their contents. Input injection cannot reach elevated windows or the UAC secure desktop, and keyboard characters may differ if the two computers use different keyboard layouts. Do not expose this prototype to the Internet or rely on it for sensitive remote access.

## Google sign-in

Google sign-in uses the system browser with PKCE and a loopback callback. Create an OAuth client of type **Desktop app** in Google Cloud, then configure its Client ID as `NEXA_REMOTE_GOOGLE_CLIENT_ID` and its client secret as `NEXA_REMOTE_GOOGLE_CLIENT_SECRET` in the server environment. The app fetches the public Client ID from `/auth/google/config`; the Google button stays unavailable until both settings are present. The authorization code is exchanged by the server so the client secret never enters the Windows app. Email/password remains available as an alternative.

For the Armbian service, add both variables to `/etc/nexa-remote.env` and restart `nexa-remote`. Do not put credentials or OAuth secrets in the repository or share the client secret in chat. The server validates Google ID tokens, links an existing email account to Google when the verified email matches, and creates a separate account for every new verified Google email. Set `NEXA_REMOTE_ALLOW_GOOGLE_REGISTRATION=false` to keep Google sign-in limited to already-linked accounts. After Google sign-in, the server issues the same renewable app session used by email sign-in, so the Windows app can restore the account without another browser prompt.

## Installer and update releases

The Windows app uses a monotonically increasing build number from `windows-app\build-number.txt`. Create a release with Inno Setup 7 (or 6.5+) and the .NET 10 SDK:

```powershell
winget install --id JRSoftware.InnoSetup --exact
.\remote-access-app\windows-app\build-installer.ps1 -ReleaseNotes "Describe this release"
```

The script increments the build number after a successful package and writes the installer plus a `webroot` upload directory under `windows-app\artifacts\release`. The homepage is served from the existing CSLink Node service at `public\nexa-remote`. To publish a release, upload the contents of `webroot` there; this also keeps the legacy update URLs under `https://cslink.web.id/nexa-remote/` working for already-installed builds. The `latest.json` manifest and versioned installer must be publicly readable at the URLs in the manifest.

The update client continues to check `https://cslink.web.id/nexa-remote/latest.json` and only accepts HTTPS installers from that host and release path, preserving compatibility with earlier builds. It compares numeric build numbers and verifies the downloaded installer SHA-256 against the manifest before opening it. Build 10 is not Authenticode-signed yet, so Windows may warn that the publisher is unknown. The project does not currently have a code-signing certificate; see the [release integrity policy](./CODE_SIGNING_POLICY.md). Until a signed release is available, a matching hash protects against download corruption, but does not protect against a compromised website serving both a replaced manifest and installer. Keep publishing access to the CSLink update directory restricted.

### Production deployment recap and continuation (2026-12-07, updated 2026-12-09)

- Live homepage: [https://nexa-remote.cslink.web.id/](https://nexa-remote.cslink.web.id/).
- The `nexa-remote.cslink.web.id` hostname is routed through Cloudflare to the existing CSLink Node service on port `4000`; the site and update files are served from `public\nexa-remote`.
- The current published Windows release is build **10**. Its installer is [NexaRemoteSetup-build-10.exe](https://cslink.web.id/nexa-remote/releases/NexaRemoteSetup-build-10.exe), referenced by the public [latest.json manifest](https://nexa-remote.cslink.web.id/latest.json). Build 10 adds a **Percayai Controller** button to the Host sharing window during an active account session, so the approved Controller can be saved directly under **Kontrol Terpercaya**. The server only creates the grant for an approved, unexpired account session with Host device proof; keyboard and mouse control still require explicit Host approval for every session, and guest Remote Support remains one-time. Build 10 retains the build 9 visibility and smoothness fixes: the Host sharing and main windows leave the captured desktop while control is active, a tray icon restores the sharing window, revokes control, or stops sharing, the Host cursor is drawn into the stream, capture runs at roughly 12 fps with JPEG quality 50, and Controller-side frame decoding is offloaded from the UI thread. The wire protocol is unchanged, so builds 8, 9, and 10 remain compatible. The installer is 37,683,290 bytes with SHA-256 `169d065769c8eaadfc34f41117d6a40b2611468da77626b623eb56ca58e94d0b`; both manifests carry build 10 with the same hash.
- GitHub release [v1.0.0-build.10](https://github.com/csrainbow01/NexaRemote/releases/tag/v1.0.0-build.10) marks the release tag. The installer is distributed from the official site above; GitHub release-asset uploads for this 35.9 MB installer repeatedly reset, so no installer asset is attached. The build 9 GitHub release likewise has no installer asset.
- The production relay was updated on 2026-12-08 and restarted. `/health` returns 200, and the trusted-controller routes now require authentication instead of returning 404. On 2026-12-09 the relay was updated again with session-scoped full-access support and 90-day renewable account sessions; the database migration completed and `/health` still returns 200. The window-trust endpoint was deployed later that day with a check that both the Host and Controller devices belong to the signed-in account.
- On 2026-12-09 Google sign-in was updated to create a separate account for each unregistered verified Google email. Existing Google links are unchanged, and `NEXA_REMOTE_ALLOW_GOOGLE_REGISTRATION=false` disables automatic Google account creation.
- Build 8 remains available at the same release path with its original SHA-256 `8d6f97f9b61c5d464e4b5898ca8c8ab36344f631cb6eb2c043a4e3d982c20653`. Build 7 remains available at the same release path with its original SHA-256 `df1b0248b142dfe7e0dfbe52e6f52e5e2431194fbd593ce4bb21052a0e10b21c`. Build 6 remains available with its original SHA-256 `5479d79b1b498337b1280f9c7d080e6aaec4cdd6a1681817707490ed121ba699`. Build 4 remains available with its original SHA-256 `9e623b6b0bb6da56408357cd5a5d939ae79b5e5db12c3fc26e8cd80b3dfbfa24`. Build 3 is also still available.
- The legacy update feed at `https://cslink.web.id/nexa-remote/latest.json` remains in use by installed clients. The manifest's HTTPS host/path restrictions and SHA-256 check are still enforced by the updater. The manifest appends the installer SHA-256 as a cache-busting query parameter so CDN edges cannot serve stale installer bytes for a new release.
- DNS was corrected so the subdomain record is in the `cslink.web.id` zone; an incorrectly named record in the `rainbowprinting.web.id` zone was removed.
- The CSLink host-routing change was deployed directly to the server; keep the server-side CSLink source synchronized separately.
- Build 5 was packaged with Inno Setup 7.1.1 and published to CSLink on 2026-12-08. The server upgrade path uses the existing installer AppId and the updater accepts the build because its numeric build number is newer than build 4.
- Build 6 was packaged with Inno Setup 7.1.1 and published to CSLink on 2026-12-09. It adds the session-scoped full-access request with explicit Host approval, trusted-controller prompting, and friendlier sign-in errors when registration is closed.
- Build 7 was packaged with Inno Setup 7.1.1 and published to CSLink on 2026-12-09. It fixes the in-app updater so the verified installer is closed before being moved and launched, and prevents late progress callbacks from hiding update errors. The full-access flow is unchanged.
- Build 8 was packaged with Inno Setup 7.1.1 and published to CSLink on 2026-12-09. It stores the account refresh token with Windows DPAPI, restores the signed-in account at startup, rotates the token before the access token expires, and keeps the session across app updates. The Google sign-in endpoint now issues the same renewable app session as email sign-in.
- Build 9 was packaged with Inno Setup 7.1.1 and published to CSLink on 2026-12-09. It fixes remote control visibility and smoothness: the Host sharing and main windows leave the captured desktop while control is active, the Host cursor is drawn into each frame, capture runs at roughly 12 fps with JPEG quality 50, and Controller-side decoding no longer blocks the UI. The sharing window returns from a tray icon, and control stays Host-granted and revocable for the session.
- Build 10 was packaged with Inno Setup 7.1.1 and published to CSLink on 2026-12-09. It adds the **Percayai Controller** action to the Host sharing window for active account sessions. The new server endpoint verifies Host device proof and creates a trusted-controller grant only for an approved, unexpired account session; the Controller then appears under **Kontrol Terpercaya**. Input control remains a separate Host grant, and guest Remote Support does not create trust grants.
- The download homepage was redesigned as an open-source project page with feature documentation, the release integrity policy, and a privacy policy. The site is bilingual: Indonesian is the default, and English pages live under `en/` with hreflang links and a language switch. The site source lives in `site\nexa-remote`; `build-installer.ps1` copies all site files and subdirectories into the generated webroot.
- A new logo and brand system were added for the website and installer: an SVG mark and lockup, favicon and Apple touch icon, Open Graph images, a multi-size Windows `.ico`, and Inno Setup wizard artwork. The app embeds the icon and the tray icon now uses the same mark. The build 5 installer offers English and Indonesian setup languages.

### Suggested next steps

1. Keep the CSLink server-side source synchronized separately; this repository covers the Nexa Remote app and relay server.
2. For each Nexa Remote release, increment the build through `build-installer.ps1`, publish the generated `webroot` to `public\nexa-remote`, then verify the public manifest, installer URL, and SHA-256.
3. Harden the input-control prototype before adding more remote-desktop capabilities: validate keyboard-layout coverage, add an audit trail for control grants, consider clipboard and multi-monitor selection, and keep every new tool behind an explicit Host authorization flow. Audio, file transfer, P2P, and end-to-end media encryption are still unimplemented.
4. Android support remains deferred and should be treated as a separate milestone.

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

4. On first launch, use the Home page to sign in or create an account. Run the same app on both computers and sign in to the same account. On the Controller, select a Host device and choose **Mode tampilan**; optionally tick **Minta akses penuh** before starting. Approve the request on the Host. While connected, press **Izinkan kendali** on the Host to allow keyboard and mouse input; press **Cabut kendali** to return to view-only mode. If the Controller requested full access and the Host confirms it, control is enabled for that session after the stream opens. You can also use **Start Session** without signing in: enter the Host's Device ID and temporary code. Stop sharing from the Host's sharing window or tray icon, or end the session from the Controller.

The app defaults to `https://remote.rainbowprinting.web.id/`. Set `NEXA_REMOTE_SERVER_URL` as shown above to use a local server. The Armbian deployment uses a Cloudflare Tunnel, so it does not require opening an inbound application port on the router.

The server stores its SQLite database under the current user's local application data directory (`NexaRemote\Server`). On startup it upgrades earlier session and device schemas in place, preserving account, device, and session records. Existing devices receive a Support ID, but Remote Support remains disabled until explicitly enabled.

## Armbian deployment

The server is published as a self-contained Linux ARM64 application and runs as the `nexa-remote` systemd service. Its database is stored at `/var/lib/nexa-remote`; the service listens only on `127.0.0.1:5001`, and the Cloudflare Tunnel forwards `remote.rainbowprinting.web.id` to it. The systemd unit is in [deploy/nexa-remote.service](./deploy/nexa-remote.service).

Email/password registration is disabled by default. To create the first email account on a fresh database, set `NEXA_REMOTE_ALLOW_REGISTRATION=true` in `/etc/nexa-remote.env` and restart the service. Only the first successful email registration is accepted while the database is empty; set it back to `false` after account setup. Google sign-in is separate: every verified Google email gets its own account by default, and `NEXA_REMOTE_ALLOW_GOOGLE_REGISTRATION=false` disables that automatic account creation.

## Verify the local API flow

With the local server running, use this command from the repository root:

```powershell
node .\remote-access-app\server\smoke-test.mjs
```

The smoke test is restricted to `https://localhost` and accepts the local development certificate for test purposes. It creates a random test account and two test devices in the server database, then checks signed enrollment, rejection of an invalid code, code-authorized session creation, synthetic binary screen-frame relay, view-only enforcement before a Host grant, Host-granted input control (including relay and revocation), trusted-controller approval/revocation, full-access Host approval, session ending, and code invalidation/refresh.

## Build

```powershell
dotnet build .\remote-access-app\NexaRemote.Windows.slnx
```

## Android (deferred)

The Android shell is kept in `android-controller` but is not part of the current Windows-to-Windows milestone.
