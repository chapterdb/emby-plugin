# Contributing

Thanks for helping. Bug reports, fixes and small improvements are welcome; for bigger changes please open an issue first so we can agree on the approach.

## Layout

| Path | What |
| --- | --- |
| `src/ChapterDB.Emby.Core` | Everything that doesn't need Emby: the ChapterDB API client, the fingerprint, the chapter planner (what may be written, what must wait), the sync engine and state storage. Plain netstandard2.0, no dependencies. |
| `src/ChapterDB.Emby` | The Emby plugin: library access, scheduled tasks and the settings/Review/Status pages. Compiles the Core sources in, so the release is a single DLL. |
| `tests/ChapterDB.Emby.Core.Tests` | xunit tests for Core, with a fake library and a fake API. |
| `test-env` | Docker-based end-to-end tests: Emby Server, a mock ChapterDB API and synthetic media. |
| `catalog` | Emby plugin catalog listing materials. |

## Build and test

Requires the .NET 8 SDK.

```
dotnet test tests/ChapterDB.Emby.Core.Tests -c Release
dotnet build src/ChapterDB.Emby -c Release
```

For changes to the Emby side, also run the end-to-end tests in [test-env](test-env/README.md) on at least the oldest (4.8) and the current stable Emby.

## Rules the code must keep

- Never replace or delete chapters an item already has without an explicit administrator action, and always keep the previous list for restore.
- Never overwrite Emby's own intro or credits markers.
- Send ChapterDB only the fields listed in [PRIVACY.md](PRIVACY.md). If a change needs more, update PRIVACY.md in the same pull request and explain why.
- Respect `Retry-After` and allowance limits; never retry in a tight loop.
- No new runtime dependencies. Build against the oldest supported Emby SDK.
- Don't commit API keys, real media or real library data. Tests use synthetic data.

## Pull requests

Keep them focused, add or update tests, and add a line to `CHANGELOG.md` under *Unreleased*. By contributing you agree your contribution is licensed under the MIT license.

## Releases

Release builds are reproducible. Built with .NET SDK 8.0.426 on Windows, the same commit gives the same `ChapterDB.Emby.dll`, byte for byte, in any folder, from a git clone or a source download (`Directory.Build.props` turns on deterministic builds and keeps local paths and git data out of the binaries). `global.json` selects the .NET 8 SDK even when a newer one is installed, and CI installs exactly 8.0.426.

Builds on Linux or macOS, including CI's, have identical code and metadata, but five build-identity fields differ: the PE timestamp, the module version ID, the debug directory timestamp, and the debug file's ID and checksum. They are derived from the debug file, which records the operating system's path separators. A different SDK version can also produce a different (equally valid) DLL.

Each release publishes the DLL that was tested, built on Windows, with `.sha256` files so anyone can compare their own build with it. When CI's draft release has a different DLL hash, replace its zip, DLL and `.sha256` files with the tested ones before publishing:

```
git checkout v0.2.0
dotnet build src/ChapterDB.Emby -c Release
sha256sum src/ChapterDB.Emby/bin/Release/netstandard2.0/ChapterDB.Emby.dll
```
