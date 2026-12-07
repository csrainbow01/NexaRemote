# Code signing policy

**Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).**

Nexa Remote is an open-source Windows remote desktop project licensed under the Apache License 2.0. This policy describes how official release artifacts are built, reviewed, approved, and signed. Live versions are available in [Indonesian](https://nexa-remote.cslink.web.id/code-signing-policy.html) and [English](https://nexa-remote.cslink.web.id/en/code-signing-policy.html).

## Current status

The latest public release is **build 4**. It is not Authenticode-signed, so Windows may show an unknown publisher warning. The project is preparing an application to SignPath Foundation. After approval and signing integration, future releases will be signed with a certificate issued to SignPath Foundation.

## Scope

Only artifacts built from this repository may be submitted for signing:

- the official Windows installer `NexaRemoteSetup-build-N.exe`;
- `NexaRemote.exe` and the .NET application files built from the same source revision.

Third-party binaries, modified builds from other parties, and artifacts not built from a recorded commit must not be signed. Upstream open-source libraries included in the installer may remain unsigned.

## Roles and members

| Role | Responsibility | Member |
| --- | --- | --- |
| Authors / Committers | Write and merge source changes after review. | [csrainbow01](https://github.com/csrainbow01) |
| Reviewers | Review pull requests and release changes, with special attention to build scripts and CI configuration. | [csrainbow01](https://github.com/csrainbow01) |
| Approvers | Decide whether a release may be signed and approve each signing request manually. | [csrainbow01](https://github.com/csrainbow01) |

The project currently has one maintainer, who also owns the repository. Separation of duties is enforced through change review, build verification, and manual approval for every release. No signing request is approved automatically. If additional maintainers join, this table and the live policy page will be updated.

Public contributor information: [GitHub Contributors](https://github.com/csrainbow01/NexaRemote/graphs/contributors).

## Build and signing process

1. Changes are merged to `main` after review. Build scripts, installer configuration, and release configuration receive separate scrutiny.
2. The build number in `windows-app/build-number.txt` is incremented monotonically for every release.
3. The installer is built from the recorded commit with `windows-app/build-installer.ps1` and the .NET 10 SDK.
4. The Approver checks the source changes, build output, release notes, and `latest.json` manifest.
5. The final artifact is submitted to SignPath. Only approved artifacts that are successfully signed are published.
6. The SHA-256 hash is computed from the final signed installer and published in `latest.json`. The in-app updater rejects an installer whose hash does not match.

## Verification

After a signed release is available:

```powershell
Get-AuthenticodeSignature .\NexaRemoteSetup-build-N.exe
Get-FileHash .\NexaRemoteSetup-build-N.exe -Algorithm SHA256
```

The signature must be valid and identify **SignPath Foundation** as the signer. The SHA-256 hash must match the value in the official manifest at `https://cslink.web.id/nexa-remote/latest.json`. Do not run an installer whose hash differs.

Build 4 remains unsigned. Its SHA-256 value still detects corrupted or substituted downloads, but it does not provide a cryptographic publisher guarantee.

## Access and MFA

- Access to GitHub and SignPath requires multi-factor authentication (MFA).
- Access is granted on the principle of least privilege. Only Approvers may approve signing requests.
- Signing credentials are never stored in the repository, on developer machines, or in build artifacts.
- Every release requires manual approval; there is no automatic signing on every commit.

## Contact

Questions about this policy, release process, or signature verification: [ratu@cslink.web.id](mailto:ratu@cslink.web.id) or [GitHub Issues](https://github.com/csrainbow01/NexaRemote/issues). For sensitive security reports, use email and do not open a public issue with vulnerability details.
