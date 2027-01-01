# Configuration

Open **Dashboard → ChapterDB**. The page has three tabs: **ChapterDB** (settings), **Review** and **Status & restore**. Press **Save** at the bottom of the settings tab after changing anything.

## 1. Connect

| Setting | What it does |
| --- | --- |
| ChapterDB address | Leave as `https://chapterdb.net`. Only change it if you run your own ChapterDB server. It must be `https://`; plain `http://` is accepted only for a server on this machine or your local network (localhost, private IP ranges, `.local`/`.lan` names), because the API key is sent with every request. Redirects are never followed. |
| API key | Paste a key with the `read` scope from chapterdb.net → Account → API keys, then press **Save**. The key is stored in Emby's data folder (`data/chapterdb/credentials.json`, readable only by the Emby user where the system allows), never in the plugin settings, and is never shown again; the page shows only its last four characters. Leave the field empty to keep the saved key. |
| Test connection | Checks the key and shows your ChapterDB username, the key's scopes and your remaining allowance. Costs no allowance. |
| Remove saved key | Deletes the key from this server. Syncs stop until you add a key again. |

## 2. What the plugin adds

| Setting | Default | What it does |
| --- | --- | --- |
| When to change your library | Fill empty items with exact matches (recommended) | **Recommended:** items with no chapters, or no intro/credits markers, get *exact* matches automatically. Everything else waits in **Review**. **Preview only:** nothing is written until you approve it in Review. |
| Named chapters | On | Adds chapter names and positions. |
| Intro markers (Skip Intro) | On | Adds intro start/end markers, only where the item has no intro markers. Emby's own intro detection is never overwritten. |
| Credits markers | On | Adds a credits start marker, only where the item has none. |
| Movies / TV episodes | On / On | Which kinds of items to look up. |
| Libraries | all | Limit the plugin to some movie/TV libraries. Empty means all. |
| Sync after each library scan | On | Queues a sync after Emby finishes a library scan so new items get chapters soon. A daily sync runs at 03:30 regardless (change it in Dashboard → Scheduled Tasks → ChapterDB). |

"Exact" means ChapterDB has chapters for this exact file (same fingerprint) or has confirmed the release is compatible. Anything less certain is never applied without you. When ChapterDB corrects a set the plugin applied, the plugin updates its own entries (in the recommended mode), unless someone edited them. Edited items are left alone, or offered in Review when "Offer ChapterDB chapters for items that already have chapters" is on.

## 3. Matching

| Setting | Default | What it does |
| --- | --- | --- |
| Suggest matches from other releases of the same title | On | ChapterDB can suggest chapters recorded for another copy of the same movie or episode with the same runtime. These always go to Review. |
| Include chapter sets awaiting verification | On | Also use newer community submissions that aren't verified yet. Unverified exact matches are still only applied to empty items. |
| Chapter name language | `und` | A language code (`en`, `de`, `ja`, `pt-BR`…) to prefer translated chapter names; `und` uses the names as submitted. |

## Advanced

Click **Show advanced settings** at the bottom of Emby's page to see these.

| Setting | Default | What it does |
| --- | --- | --- |
| Offer ChapterDB chapters for items that already have chapters | Off | Also looks up items that already have chapters, costing one lookup each. Replacements always wait for your approval and the previous chapters are kept for restore. |
| Restore the previous chapters when ChapterDB withdraws a set | On | If ChapterDB reports that a set the plugin applied is gone, the previous list comes back, but only if nobody edited the item since. Other misses (for example after you turn off unverified sets) leave applied chapters alone. |
| Lookups per run | 500 | Caps lookups per sync so large libraries are spread over several days. `0` means no limit. |
| Minimum time between requests (ms) | 250 | Spacing between requests. ChapterDB's own limits are always respected on top of this. |
| Keep this many requests of your allowance unused | 0 | Stops a sync early so other tools on the same ChapterDB account keep some allowance. |

## Review tab

Lists matches that need your decision. **Preview** shows exactly what would change (added, replaced and kept entries); **Apply** in the preview writes it and keeps a copy of the previous list. **Dismiss** hides the suggestion until ChapterDB publishes a new revision.

## Status & restore tab

Shows the saved key, your allowance as last reported by ChapterDB, whether syncs are paused (for example until the allowance resets), the last sync's results and the items the plugin changed.

- **Restore** on an item puts back the list it had before the plugin changed it (or, after a replacement you approved, the list that was replaced). If someone edited the item since, it's skipped.
- **Restore all** does that for every item.
- **Restore all, including edited items** also restores items that were edited after the plugin wrote to them (asks first).
- A restored item isn't changed again automatically until ChapterDB publishes a new revision for it.

## Emby's "Replace all metadata"

Emby's *Refresh metadata → Replace all metadata* deletes all chapters and markers, including the plugin's. On the next sync the plugin re-applies what it had written, without a new lookup. Emby has no way for a plugin to lock chapters.

## Logs

The plugin logs under the name `ChapterDB` in Emby's server log (Dashboard → Logs). It never logs the API key.
