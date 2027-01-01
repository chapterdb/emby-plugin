# Getting the plugin into the Emby catalog

This is the process as documented by Emby and seen in the Emby Community forum, checked on 2026-12-31. Check the
linked pages again before starting: Emby can change it. Nothing here has been done yet. **Until Emby lists the plugin,
don't describe it as official, endorsed or "in the catalog".**

## Emby's requirements

Sources: [Getting your plug-in in the catalog](https://dev.emby.media/doc/plugins/dev/Getting-your-plug-in-in-the-catalog.html)
and the [Development Policy](https://dev.emby.media/doc/plugins/dev/Development-Policy.html).

- Plugins must follow the Development Policy: nothing that makes Emby break US law or a service's terms, no scraping
  without consent, no distributing code against its licence. Plugins that break it are removed without notice.
  - ChapterDB is the plugin's only data source, accessed with the user's own API key under ChapterDB's API terms.
  - The plugin bundles no third-party code (see `THIRD-PARTY-NOTICES.md`); the Emby SDK is a compile-time reference and isn't shipped.
- Target **.NET Standard 2.0** (Emby staff in the developer forum); the plugin does.
- The catalog's **Version** must be the DLL's exact assembly version (`0.2.0.0`).
- Not stated by Emby (so not known): thumbnail pixel size (only "a 16x9 tile"), review time, licence or source
  requirements, code signing, naming rules.
- Not verified: an earlier draft said Emby announced app-store-style review for catalog plugins on 2026-12-23. No
  source for that was found, so it has been removed. Ask Emby staff about any review step when requesting the ID.

## Steps

1. **Publish the repository and a beta release** (owner approval needed). Push `dev` as `main` to
   `github.com/chapterdb/emby-plugin`, tag `v0.2.0`; CI builds the zip and creates a draft release. Check the zip's
   SHA-256, then publish the draft as a pre-release.
2. **Post the beta thread** in the Emby Community **Plugins** forum: [forum-beta-thread.md](forum-beta-thread.md), with
   the DLL attached or linked, as Emby's guide asks. Answer feedback there until the plugin is stable and there is
   some community interest (Emby's wording: "decent community interest").
   - For reference, a recent plugin with an external API key (TheIntroDB, forum topic 147944) was listed about two weeks
     after its beta thread. That's one example, not a promise.
3. **Ask for a developer ID**: send a private message to **ebr** on the Emby Community forum, or post in the developer
   forum that the plugin is ready to publish. Include the forum thread link, the repository link, the GUID and a line
   on the data source and the API key.
4. **Create the package** at `https://plugins.emby.tv/admin/packages.html` with the credentials Emby sends. Fill in every
   field from [listing.md](listing.md), with `thumb.png` as the Thumb Image and `preview.png` as the Preview Image.
5. **Create the version**: expand the package (`>`), **New Version**, fill in Version, Version Class (Beta),
   Description and Required Version from `listing.md`, select `ChapterDB.Emby.dll` from the release zip, save.
6. **Check it**: on a clean Emby server, install from **Dashboard → Plugins → Catalog**, confirm the version and that the
   settings page opens. Only then update the website and the README ("available in the Emby catalog"), and post the
   announcement.

## Who does what

Only the owner can do these, because they need the owner's accounts or are commitments on ChapterDB's behalf:

- sign in to (or create) the Emby Community forum account that will represent ChapterDB;
- post the beta thread, and send the developer-ID message below;
- receive the plugins.emby.tv credentials and keep them (never in this repository);
- read and accept any developer terms or agreements Emby asks for. An agent must never accept terms or make commercial commitments for the owner.

Everything else (the listing text, images, versions and the DLL) is prepared in this folder.

## Developer-ID message (draft, for ebr)

> **Subject:** Developer ID request: ChapterDB plugin
>
> Hi ebr,
>
> We'd like to publish our plugin, ChapterDB, in the Emby plugin catalog. It adds named chapters, intro markers and credits markers to movies and episodes from ChapterDB (chapterdb.net), a community chapter database.
>
> - Beta thread: **[forum link]**
> - Source (MIT) and releases: https://github.com/chapterdb/emby-plugin
> - Plugin GUID: `6f3c5a1e-2b7d-4c3e-9a51-c4d8e0b7f213`, DLL `ChapterDB.Emby.dll`, version 0.2.0.0, .NET Standard 2.0, built against the 4.8.10 SDK (Required Version 4.8.11)
> - Data source: ChapterDB's public API only, using each user's own API key from their ChapterDB account (free accounts work). No scraping, no bundled third-party code, no telemetry; only a file fingerprint and provider IDs are sent.
> - It never replaces existing chapters or Emby's intro markers without the user's approval, and every change can be undone.
>
> Is there a review step or anything else you need from us before listing?
>
> Thanks,
> **[name]**, ChapterDB

## Later releases

1. Update `CHANGELOG.md`, bump `<Version>` in `Directory.Build.props`, merge to `main`, tag `vX.Y.Z`.
2. CI builds and tests, packages the zip and creates a draft release; publish it after checking the SHA-256.
3. In plugins.emby.tv, add a **New Version** to the same package with the new assembly version (`X.Y.Z.0`), the changelog
   bullets and the DLL. Use Version Class **Beta** for pre-releases and **Release** once the plugin leaves beta.
4. Post the release in the forum thread.
5. Keep the GUID and the DLL name (`ChapterDB.Emby.dll`) unchanged: Emby uses them to update installed copies.
6. Raise **Required Version** when a release needs a newer Emby; re-run `test-env` on every supported Emby line first.
