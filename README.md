# DotaFix Loader

Windows file updater for `dotafixdll/dotafix-updates`. Download **DotaFixLoader.exe**
from the latest release once and run it before starting Dota 2. It checks for
updates automatically. A GitHub account is not required for downloads.

The updater installs `melonityfix.dll` into the Windows Downloads folder and
shared resources into `C:\Melonity\native`. Use **Путь к DLL…** if your injector
expects the DLL elsewhere. This application updates files; it does not inject
DLLs or start or control the game.

Personal `configs`, custom top-level `scripts`, logs and crash reports are
preserved. Payloads contain only the DLL, native helper, API/bundle/data scripts,
fonts, images, game resources, and translations. Unchanged packages are not
downloaded again. Downloaded packages are cached and verified before reuse.

Updates are checked using a pinned RSA-3072 public key and SHA-256 file hashes.
Only explicitly listed shared paths may be installed. The updater downloads and
validates everything before replacing files. Dota must be closed during file
replacement. A rollback copy and transaction journal recover failed or
interrupted updates. An unrelated newer file is preserved during recovery.

Local application data lives in `%LOCALAPPDATA%\DotaFix`: settings, installed
version, verified package cache, and the previous transaction's rollback data.
One rollback set is retained and replaced by the next update.

## Build

Run `build.ps1` on Windows with .NET Framework 4.8 and its bundled C# compiler.
No NuGet dependencies or .NET SDK are needed. Output: `bin\DotaFixLoader.exe`.
The build also runs the update engine tests and a headless GUI construction check.

The first build creates the publisher's private signing key in
`%LOCALAPPDATA%\DotaFixPublisher\release-signing.private.xml`. The key file is
restricted to the current Windows user. Back up this key privately: future
updates must use the same key for previously distributed clients to accept them.
Only `public-key.xml` is committed or embedded in the client.

## Publish

For the publisher account only, sign in once with Git Credential Manager:

```powershell
git credential-manager github login --username dotafixdll --device --no-ui
```

Prepare and publish a new version from the current local installation:

```powershell
.\publish.ps1 -Version 2026.12.13.1
```

For an already prepared `release` directory, add `-UsePrepared`. Before preparing
a different version, move the previous `release` directory aside. The publisher
validates a full fresh installation, a no-op update, and single-file repair in
temporary fixtures. It uploads assets to a **draft** release and publishes only
after uploads pass size/digest checks. Published versions are not overwritten.
GitHub credentials are never included in the loader or update payload.

## Update format

`update.json` is one JSON envelope containing a Base64 UTF-8 manifest and its
RSA/SHA-256 signature. The signed manifest names an exact release tag, package
sizes and hashes, and each destination file's size/hash. A single envelope
avoids mixing a new manifest with an old signature during publication.
Clients resolve assets only under this repository's release URLs and reject
older release sequence numbers. Each ZIP must match its signed file list.
