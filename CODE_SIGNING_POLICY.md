# Release integrity and code signing policy

NexaDesk is an open-source Windows remote desktop project licensed under the Apache License 2.0. This policy describes how official release artifacts are built, reviewed, approved, and verified. Live versions are available in [Indonesian](https://nexa-remote.cslink.web.id/code-signing-policy.html) and [English](https://nexa-remote.cslink.web.id/en/code-signing-policy.html).

## Current status

The latest public release is **NexaDesk 1.1.0 (build 4)**. It is not Authenticode-signed, so Windows may show an unknown publisher warning. The project does not currently have a code-signing certificate. Future releases may be signed if a suitable code-signing provider is adopted, and this policy will be updated before any signed build is published.

Build 4 includes an optional test-signed virtual display driver. That driver loads only on machines that trust its test certificate and does not replace the Microsoft attestation/WHQL signing required for normal public driver distribution; the installer remains unsigned.

## Scope

Only artifacts built from this repository are eligible for release:

- the official Windows installer `NexaDeskSetup-build-N.exe`;
- `NexaDesk.exe` and the .NET application files built from the same source revision.

Third-party binaries, modified builds from other parties, and artifacts not built from a recorded commit are not published as official releases. Upstream open-source libraries included in the installer may remain unsigned.

## Roles and members

| Role | Responsibility | Member |
| --- | --- | --- |
| Authors / Committers | Write and merge source changes after review. | [csrainbow01](https://github.com/csrainbow01) |
| Reviewers | Review pull requests and release changes, with special attention to build scripts and CI configuration. | [csrainbow01](https://github.com/csrainbow01) |
| Release approvers | Check the source revision, build output, release notes, hashes, and manifest before publishing. | [csrainbow01](https://github.com/csrainbow01) |

The project currently has one maintainer, who also owns the repository. Separation of duties is enforced through change review, build verification, and manual approval for every release. If additional maintainers join, this table and the live policy page will be updated.

Public contributor information: [GitHub Contributors](https://github.com/csrainbow01/NexaRemote/graphs/contributors).

## Build and release process

1. Changes are merged to `main` after review. Build scripts, installer configuration, and release configuration receive separate scrutiny.
2. The build number in `windows-app/build-number.txt` is incremented monotonically for every release.
3. The installer is built from the recorded commit with `windows-app/build-installer.ps1` and the .NET 10 SDK.
4. The release approver checks the source changes, build output, release notes, and `latest.json` manifest.
5. The installer SHA-256 is computed and published in `latest.json`. The in-app updater rejects an installer whose hash does not match.
6. Because current builds are unsigned, every release note must disclose that Windows may show an unknown publisher warning.

## Verification

For every release:

```powershell
Get-AuthenticodeSignature .\NexaDeskSetup-build-N.exe
Get-FileHash .\NexaDeskSetup-build-N.exe -Algorithm SHA256
```

The SHA-256 hash must match the value in the official manifest at `https://cslink.web.id/nexa-remote/latest.json`. Do not run an installer whose hash differs.

NexaDesk 1.1.0 (build 4) is unsigned, so `Get-AuthenticodeSignature` reports `NotSigned`. A matching SHA-256 hash detects corrupted or substituted downloads, but it does not provide a cryptographic publisher guarantee.

## Access and MFA

- Access to the GitHub repository requires multi-factor authentication (MFA).
- Access is granted on the principle of least privilege. Only release approvers may publish official artifacts.
- No code-signing credentials are stored in the repository, on developer machines, or in build artifacts.
- Every release requires manual approval; there is no automatic publishing on every commit.

## Contact

Questions about this policy, release process, or signature verification: [ratu@cslink.web.id](mailto:ratu@cslink.web.id) or [GitHub Issues](https://github.com/csrainbow01/NexaRemote/issues). For sensitive security reports, use email and do not open a public issue with vulnerability details.
