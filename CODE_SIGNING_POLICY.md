# Code signing policy

**Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).**

* Project: Keenetic Manager — cross-platform GUI and CLI for Keenetic/Netcraze routers.
* Repository: <https://github.com/ignatyevnik/keenetic-manager>
* License: [MIT](LICENSE)
* Signed artifacts: the Windows x64 executables published in the release assets:
  * `KeeneticWPF.exe` — WPF desktop application;
  * `keenetic-cli.exe` — command-line interface.
* Product name (PE metadata): `Keenetic Manager`; product version always equals the release version.

## Roles

| Role | Who | Notes |
|---|---|---|
| Authors (commit access) | Nikita Ignatyev ([@ignatyevnik](https://github.com/ignatyevnik)) | owner of the repository |
| Reviewers | Nikita Ignatyev | all changes proposed via pull requests are reviewed before merging |
| Approvers | Nikita Ignatyev | approves every signing request in SignPath.io (signing policy `release-signing` requires manual approval) |

Multi-factor authentication is enabled for both GitHub and SignPath.io.

## Build and release process

1. Source code, build scripts and CI configuration live in this repository
   (`tools/build-windows.py`, `tools/build-linux.py`, `.github/workflows/`).
2. A release starts from an annotated tag `v*`.
3. GitHub Actions (`.github/workflows/release.yml`) builds the Windows executables from that commit:
   `dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`,
   then packs `KeeneticWPF.exe` and `keenetic-cli.exe` into `windows-signing-input.zip` and uploads it
   as a workflow artifact.
4. The artifact is submitted to SignPath.io; the signing request is approved manually by the approver.
5. The signed executables are verified in CI (`Get-AuthenticodeSignature` → `Valid`), packed into
   `keenetic-wpf-<version>-win-x64.zip` and `keenetic-cli-<version>-win-x64.zip`, and attached to the
   GitHub Release together with the Linux packages and `SHA256SUMS`.

Only binaries built by this workflow from this repository are signed. Upstream libraries are used as
NuGet packages and are not re-signed by this project.

## Privacy

See [PRIVACY.md](PRIVACY.md).

This program will not transfer any information to other networked systems unless specifically
requested by the user or the person installing or operating it.
