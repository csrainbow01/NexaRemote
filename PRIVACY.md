# Privacy policy

**Effective date:** 20 December 2026

This document summarizes the privacy practices of the NexaDesk Windows application, its relay server, and the download site. The full policy is published in Indonesian at [https://nexa-remote.cslink.web.id/privacy.html](https://nexa-remote.cslink.web.id/privacy.html) and in English at [https://nexa-remote.cslink.web.id/en/privacy.html](https://nexa-remote.cslink.web.id/en/privacy.html).

NexaDesk is an open-source project maintained by **csrainbow01** and the CSLINK team. The public relay server is operated by CSLINK. Contact: [ratu@cslink.web.id](mailto:ratu@cslink.web.id) or [GitHub Issues](https://github.com/csrainbow01/NexaRemote/issues).

## Summary

NexaDesk does not use analytics, advertising, tracking, or sell personal data. The relay server processes account, device, and session metadata to provide the service. Screen frames, keyboard/mouse input, and file-transfer chunks are relayed in real time and are accessible to the server; end-to-end encryption is not implemented.

## Data processed

- **Account:** email address, password hash, and authentication data. If Google sign-in is used, the verified Google email and ID token.
- **Devices:** device name, fingerprint, ECDSA P-256 public key, Support ID, last-seen time, and Remote Support status. Private keys are created in Windows CNG as non-exportable and are not sent to the server.
- **Sessions:** Host/Controller device IDs, session status, timestamps, and trusted-controller grants.
- **Screen and input:** screen frames and keyboard/mouse messages are relayed through the server during a session. The relay code does not store them in the database, but the server can access them while relaying.
- **File transfer:** file name, size, SHA-256 digest, and file chunks are relayed through the server while a transfer is active. The relay does not store file content in the database, but the server can access it while relaying. Received files are saved locally to the download folder configured in Settings.
- **Login-free Remote Support:** Device ID, hashed temporary verification code, and session records needed for authorization.
- **Updates:** requests to `https://cslink.web.id/nexa-remote/latest.json` and downloads from the official release path. The request does not include an account token.
- **Website and logs:** CSLINK and Cloudflare may process technical metadata such as IP address, time, URL, and user agent for security and operations.
- **Local data:** preferences in `%LOCALAPPDATA%\NexaRemote\settings.json` (retained for upgrade compatibility), downloaded installers in `%LOCALAPPDATA%\NexaDesk\Updates`, received files in the configured download folder, and in-memory login tokens. The optional virtual display driver and display-layout switching run locally; they do not collect or transmit data.

## Purposes and retention

Data is processed to provide accounts, device registration, session authorization, screen/input relay, file-transfer relay, security, and update delivery. Account, device, session, and grant data is retained while the account is active or as needed for the service and security. Server and CDN logs are retained according to the providers' configuration and operational needs.

## Sharing

Data may be processed by CSLINK (relay, hosting, and download infrastructure), Cloudflare (CDN/DNS/security), Google (only when Google sign-in is chosen), GitHub (source hosting and issue tracker), and other infrastructure providers as necessary. Data is not sold or rented. Data may be disclosed when required by law or to protect the service and its users.

## Security and limitations

NexaDesk uses TLS, password hashing, hashed verification codes, non-exportable ECDSA P-256 device keys, signed challenges, and rate limiting. Sessions between devices signed in to the same account are auto-approved with full screen viewing and keyboard/mouse control; same-account access can be disabled in Settings > Security, and an explicit view-only session remains view-only. Guest Remote Support sessions started with a Device ID and verification code keep manual control: input is off until the Host presses Allow control for that session. If the optional NexaDesk Virtual Display Adapter is installed and enabled, a signed-in account session creates a local virtual monitor, makes it the Windows primary display and capture target for that session, restores the previous display layout when the session ends, and removes the virtual monitor. Guest Remote Support and self-sessions do not create the virtual display. The relay server can access screen, input, and transferred file content; there is no end-to-end encryption. Do not use this prototype for sensitive data or high-risk systems.

## Your rights

You may request access, correction, or deletion of personal data and object to certain processing. Account deletion is not yet available in the app; send a request to [ratu@cslink.web.id](mailto:ratu@cslink.web.id). Do not send passwords or sensitive data through public channels. Requests may require account ownership verification and will be handled within a reasonable period.

## Changes

This policy may be updated when the project, infrastructure, or legal requirements change. The effective date on the canonical page will be updated. Material changes will be announced through the repository or release notes.
