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
| Apply verified corrections automatically | On | When ChapterDB publishes a verified correction of a set the plugin applied, the plugin updates its own entries, if nobody edited them. The item's last 10 changes are in its history and can be undone one at a time, newest first. Off: corrections wait in **Review**. Unverified or approximate corrections, a different chapter set, and ChapterDB revisions of entries you edited always wait in **Review**. |
| Movies / TV episodes | On / On | Which kinds of items to look up. |
| Libraries | all | Limit the plugin to some movie/TV libraries. Empty means all. |
| Sync after each library scan | On | Queues a sync after Emby finishes a library scan so new items get chapters soon. A daily sync runs at 03:30 regardless. To change how often the plugin syncs, edit the triggers in Dashboard → Scheduled Tasks → ChapterDB. More frequent syncs don't use more allowance than the settings in section 4 allow. |

"Exact" means ChapterDB has chapters for this exact file (same fingerprint) or has confirmed the release is compatible. Anything less certain is never applied without you. When ChapterDB publishes a verified correction of a set the plugin applied, the plugin updates its own entries (in the recommended mode, with automatic corrections on), unless someone edited them. If someone edited them, the correction is offered in Review as a conflict and nothing changes until you approve it.

## 3. Matching

| Setting | Default | What it does |
| --- | --- | --- |
| Suggest matches from other releases of the same title | On | ChapterDB can suggest chapters recorded for another copy of the same movie or episode with the same runtime. These always go to Review. |
| Include chapter sets awaiting verification | On | Also use newer community submissions that aren't verified yet. Unverified exact matches are still only applied to empty items. |
| Chapter name language | `und` | A language code (`en`, `de`, `ja`, `pt-BR`…) to prefer translated chapter names; `und` uses the names as submitted. |

## 4. ChapterDB allowance

| Setting | Default | What it does |
| --- | --- | --- |
| Spread lookups over the billing period | On | Before each sync the plugin reads your remaining allowance (this check is free) and uses an even daily share of what's left until the reset. If everything waiting fits in a fifth of what's left that day, it is done at once, so small libraries and a few new files don't wait. Off: each sync may use everything that's left (up to **Lookups per run**). |
| Monthly budget for this server | 0 | The most lookups this server may use per billing period, for example when several servers share one account. `0` means the account's full allowance. |

New and changed files are looked up first (newest first), then unmatched files that are due, then items waiting in Review, then re-checks of items that already have ChapterDB data.

## Advanced

Click **Show advanced settings** at the bottom of Emby's page to see these.

| Setting | Default | What it does |
| --- | --- | --- |
| Offer ChapterDB chapters for items that already have chapters | Off | Also looks up items that already have chapters, costing one lookup each. Replacements always wait for your approval and the previous chapters are kept for restore. |
| Restore the previous chapters when ChapterDB withdraws a set | On | If ChapterDB reports that a set the plugin applied is gone, the previous list comes back, but only if nobody edited the item since. Other misses (for example after you turn off unverified sets) leave applied chapters alone. |
| Lookups per run | 500 | A cap for each scheduled sync, on top of the allowance settings. `0` means no cap. |
| Minimum time between requests (ms) | 250 | Spacing between requests. ChapterDB's own limits are always respected on top of this. |
| Keep this many requests of your allowance unused | 0 | Keeps this much of the account's allowance unused, so other tools on the same ChapterDB account have some. Applies to every sync, including syncs without daily pacing. |

## Review tab

Lists matches that need your decision: lower-confidence matches, corrections that aren't applied automatically, ChapterDB revisions of entries you edited, and (if enabled) replacements. **Preview** shows exactly what would change (added, replaced and kept entries; replacing your own edits is marked); **Apply** in the preview writes it and records the previous list in the item's history. **Dismiss** hides the suggestion until ChapterDB publishes a new revision.

## Status & restore tab

Shows the saved key, your allowance as last reported by ChapterDB, this server's use in the billing period and today's share, whether syncs are paused (for example until the allowance resets), the last sync's results and the items the plugin changed.

- **Sync now** runs a normal, paced sync. **Sync now without daily pacing** ignores today's share and the per-run cap once; it asks first and says how much of your allowance it can use. The reserve and the monthly budget still apply.
- **History** on an item lists the plugin's changes to it (the last 10) and offers **Undo latest change**, which puts the changed entries back exactly as they were before that change, including edits an approved replacement overwrote. Entries edited since are left alone unless you tick the option to undo anyway.
- **Restore original** puts back what the item had before the plugin first changed it. If someone edited the item since, it's skipped.
- **Restore all originals** does that for every item. **Restore all, including edited items** also restores items that were edited after the plugin wrote to them (asks first).
- A restored or undone item isn't changed again automatically until ChapterDB publishes a new revision for it.

## Emby's "Replace all metadata"

Emby's *Refresh metadata → Replace all metadata* deletes all chapters and markers, including the plugin's. On the next sync the plugin re-applies what it had written, without a new lookup. Emby has no way for a plugin to lock chapters.

## Logs

The plugin logs under the name `ChapterDB` in Emby's server log (Dashboard → Logs). It never logs the API key.
