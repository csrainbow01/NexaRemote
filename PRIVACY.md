# Privacy policy

**Effective date:** 7 December 2026

This document summarizes the privacy practices of the Nexa Remote Windows application, its relay server, and the download site. The full policy is published in Indonesian at [https://nexa-remote.cslink.web.id/privacy.html](https://nexa-remote.cslink.web.id/privacy.html) and in English at [https://nexa-remote.cslink.web.id/en/privacy.html](https://nexa-remote.cslink.web.id/en/privacy.html).

Nexa Remote is an open-source project maintained by **csrainbow01** and the CSLINK team. The public relay server is operated by CSLINK. Contact: [ratu@cslink.web.id](mailto:ratu@cslink.web.id) or [GitHub Issues](https://github.com/csrainbow01/NexaRemote/issues).

## Summary

Nexa Remote does not use analytics, advertising, tracking, or sell personal data. The relay server processes account, device, and session metadata to provide the service. Screen frames and keyboard/mouse input are relayed in real time and are accessible to the server; end-to-end encryption is not implemented.

## Data processed

- **Account:** email address, password hash, and authentication data. If Google sign-in is used, the verified Google email and ID token.
- **Devices:** device name, fingerprint, ECDSA P-256 public key, Support ID, last-seen time, and Remote Support status. Private keys are created in Windows CNG as non-exportable and are not sent to the server.
- **Sessions:** Host/Controller device IDs, session status, timestamps, and trusted-controller grants.
- **Screen and input:** screen frames and keyboard/mouse messages are relayed through the server during a session. The relay code does not store them in the database, but the server can access them while relaying.
- **Login-free Remote Support:** Device ID, hashed temporary verification code, and session records needed for authorization.
- **Updates:** requests to `https://cslink.web.id/nexa-remote/latest.json` and downloads from the official release path. The request does not include an account token.
- **Website and logs:** CSLINK and Cloudflare may process technical metadata such as IP address, time, URL, and user agent for security and operations.
- **Local data:** preferences in `%LOCALAPPDATA%\NexaRemote\settings.json`, downloaded installers in `%LOCALAPPDATA%\NexaRemote\Updates`, and in-memory login tokens.

## Purposes and retention

Data is processed to provide accounts, device registration, session authorization, screen/input relay, security, and update delivery. Account, device, session, and grant data is retained while the account is active or as needed for the service and security. Server and CDN logs are retained according to the providers' configuration and operational needs.

## Sharing

Data may be processed by CSLINK (relay, hosting, and download infrastructure), Cloudflare (CDN/DNS/security), Google (only when Google sign-in is chosen), GitHub (source hosting and issue tracker), and other infrastructure providers as necessary. Data is not sold or rented. Data may be disclosed when required by law or to protect the service and its users.

## Security and limitations

Nexa Remote uses TLS, password hashing, hashed verification codes, non-exportable ECDSA P-256 device keys, signed challenges, and rate limiting. Input control is off by default and requires a Host grant for each session. The relay server can access screen and input content; there is no end-to-end encryption. Do not use this prototype for sensitive data or high-risk systems.

## Your rights

You may request access, correction, or deletion of personal data and object to certain processing. Account deletion is not yet available in the app; send a request to [ratu@cslink.web.id](mailto:ratu@cslink.web.id). Do not send passwords or sensitive data through public channels. Requests may require account ownership verification and will be handled within a reasonable period.

## Changes

This policy may be updated when the project, infrastructure, or legal requirements change. The effective date on the canonical page will be updated. Material changes will be announced through the repository or release notes.
