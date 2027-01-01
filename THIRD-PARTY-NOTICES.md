# Third-party software

The released plugin (`ChapterDB.Emby.dll`) contains only this project's code. It has no runtime dependencies beyond the assemblies Emby Server already provides.

## Build-time only (not redistributed)

| Package | Version | Used for | License |
| --- | --- | --- | --- |
| [MediaBrowser.Server.Core](https://www.nuget.org/packages/MediaBrowser.Server.Core) (Emby SDK) | 4.8.10 | Compiling against Emby's plugin interfaces. Referenced with `ExcludeAssets=runtime`; the DLLs are never copied into the release. | Emby's SDK is published for plugin development; Emby Server itself is proprietary. |
| [System.Memory](https://www.nuget.org/packages/System.Memory) | 4.5.5 | Compile-time reference required by the Emby SDK on netstandard2.0. Not redistributed. | MIT (Microsoft) |

## Tests only

| Package | Version | License |
| --- | --- | --- |
| xunit | 2.9.2 | Apache-2.0 |
| xunit.runner.visualstudio | 2.8.2 | Apache-2.0 |
| Microsoft.NET.Test.Sdk | 17.11.1 | MIT |
| playwright (npm, `test-env/ui` only, installed by the tester) | 1.57.0 | Apache-2.0 |

The end-to-end environment in `test-env/` also uses Docker images of Emby Server (proprietary, pulled by the tester, never redistributed), Python and ffmpeg (installed by the tester, not included).

## Algorithms and data

- The file fingerprint is the public [OpenSubtitles hash](https://trac.opensubtitles.org/projects/opensubtitles/wiki/HashSourceCodes) algorithm, implemented from scratch.
- The JSON reader and writer are this project's own code, because Emby loads its own JSON libraries and bundling another copy can conflict with them.
- Emby and the Emby logo are trademarks of Emby LLC. The plugin's thumbnail uses only ChapterDB's own artwork.
