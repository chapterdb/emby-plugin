# Troubleshooting

Check **Dashboard → ChapterDB → Status & restore** first: it shows the key, the allowance, the last sync and every item the plugin changed. The plugin logs under the name `ChapterDB` in Emby's server log (Dashboard → Logs). It never logs the API key.

| Problem | What to do |
| --- | --- |
| ChapterDB doesn't appear in the Dashboard menu | Check that `ChapterDB.Emby.dll` is directly in the `plugins` folder, not in a subfolder, and that Emby was restarted. Emby must be 4.8.11 or newer. Dashboard → Plugins should list ChapterDB. |
| Test connection says the key was refused | Copy the whole key again. Make sure it has the `read` scope and wasn't revoked (chapterdb.net → Account → API keys). |
| "Use an https:// address" | The ChapterDB address must be `https://chapterdb.net`. Plain `http://` is only accepted for a ChapterDB server on the same machine or local network. |
| A movie or episode didn't get chapters | The plugin only fills items that have no chapters of that kind, and only applies exact matches automatically. Look for the item in the **Review** tab, or check the last sync on the Status tab. ChapterDB may not have that release yet; the plugin checks again after 1, 3, 7, 14 and 30 days. |
| The sync stops with "today's share" | That's pacing: the rest is looked up over the next days, newest files first. **Sync now without daily pacing** spends more of the same allowance today. It doesn't add lookups, and the month's total stays the same. See [How long the first pass takes](../README.md#how-long-the-first-pass-takes). |
| "Monthly API allowance is used up" | The plugin pauses and resumes by itself when ChapterDB reports allowance again (at the reset, or after a plan change). |
| Chapters disappeared after a metadata refresh | Emby's **Replace all metadata** removes chapters. The plugin puts its own back on the next sync without a lookup. Chapters from your files come back from the files. |
| No Skip Intro button | The plugin writes Emby's intro markers. Whether an app shows the button depends on the Emby app and, for some apps, Emby Premiere. |
| A chapter change was wrong | Open the item's **History** on the Status tab and press **Undo latest change**, or **Restore original**. Report the file on chapterdb.net so the chapters get fixed for everyone. |
| You want the plugin's chapters gone | Status tab → **Restore all originals**, before uninstalling. |

## Reporting a problem

- **Bugs and feature requests:** [GitHub issues](https://github.com/chapterdb/emby-plugin/issues/new/choose). Include the Emby version, the OS, the plugin version and the `ChapterDB` lines from the server log. Remove file paths you don't want to share. Never post your API key.
- **Security problems:** report them privately as described in [SECURITY.md](../SECURITY.md), not in a public issue.
- **Wrong or missing chapters for a title:** that's ChapterDB data, not the plugin. Report it on chapterdb.net.
