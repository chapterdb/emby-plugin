# Security

## Reporting a problem

Please don't open a public issue for security problems. Use GitHub's private reporting (the repository's **Security** tab → **Report a vulnerability**) or email **contact@chapterdb.net** with "Security" in the subject and the details and, if you can, steps to reproduce. You'll get a reply within a few days. Once a fix is released we'll credit you in the changelog if you like.

## Supported versions

Only the latest release gets fixes.

## How the plugin protects you

- **API key:** stored in its own file in Emby's data folder, owner-only where the system allows, never in the plugin settings, never returned to the browser, never logged. Emby shows the plugin page only to server administrators.
- **Network:** talks only to the configured ChapterDB address, over HTTPS (plain HTTP only to servers on the local network). Redirects are not followed (so the key can't be forwarded elsewhere), cookies are not used, addresses with user names or query strings are rejected, and responses are parsed with size and depth limits.
- **Your library:** media files are opened read-only and only to compute the fingerprint. The plugin never deletes or renames files. Chapters are written only through Emby's own API, chapters the plugin didn't write are never replaced without an administrator's approval (its own earlier entries are updated to newer ChapterDB revisions unless someone edited them), and the previous list is kept for restore.
- **Dependencies:** none at runtime besides Emby itself. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Allowance:** limits are enforced by ChapterDB's servers for the account behind the API key. The plugin's pacing only decides how it spends them, so a modified plugin can't get more than the account's allowance or anything another account can't.
