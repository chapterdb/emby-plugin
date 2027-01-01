# Installation

## Supported Emby versions

| Emby Server | Status |
| --- | --- |
| 4.8.11 | Tested |
| 4.9.1 | Tested |
| 4.10.3 (current stable) | Tested |
| 4.11.0.28 (beta) | Tested, experimental |
| 4.7 and older | Not supported |

The plugin is built against the Emby 4.8.10 SDK, the oldest supported version, as Emby recommends, so it loads on that version and newer.

## From the Emby plugin catalog

Not available yet. Once listed, install it from **Dashboard → Plugins → Catalog → ChapterDB**.

## Manual install

1. Download `chapterdb-emby-<version>.zip` from the project's Releases page.
2. Optional but recommended: check the download. On Linux/macOS `sha256sum -c chapterdb-emby-<version>.zip.sha256`; on Windows `Get-FileHash chapterdb-emby-<version>.zip` and compare with the `.sha256` file.
3. Unzip it. Copy **only** `ChapterDB.Emby.dll` into Emby's `plugins` folder:

   | Install type | Plugins folder |
   | --- | --- |
   | Windows | `%AppData%\Emby-Server\programdata\plugins` |
   | Linux package | `/var/lib/emby/plugins` |
   | Docker (`emby/embyserver`) | `/config/plugins` inside the container (the host folder you mapped to `/config`) |
   | NAS packages | the `plugins` folder inside Emby's program data folder (Dashboard → About shows it) |

   On Linux and Docker, make sure the file belongs to the user Emby runs as.
4. Restart Emby Server (Dashboard → Restart).
5. **Dashboard → Plugins** now lists **ChapterDB**. Its settings are in the menu under *Advanced → ChapterDB*.

## Update

Replace `ChapterDB.Emby.dll` with the new version and restart Emby. Settings, the saved key and restore data are kept.

## Uninstall

1. Optional: **ChapterDB → Status & restore → Restore all** to remove the chapters the plugin wrote.
2. **Dashboard → Plugins → ChapterDB → Uninstall**, then restart Emby.

Uninstalling deletes the saved API key. The settings file (`plugins/configurations/ChapterDB.json`) and restore data (`data/chapterdb/state.json`) stay so that a reinstall can still restore; delete them by hand to remove every trace.
