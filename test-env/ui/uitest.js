// UI test + screenshots for the ChapterDB Emby plugin. Usage: node uitest.js <base> <outdir>
const { login } = require('./lib');
const fs = require('fs');
const base = process.argv[2] || 'http://127.0.0.1:18096';
const out = process.argv[3] || 'shots';
fs.mkdirSync(out, { recursive: true });
const KEY = 'cdb_test_emby_key_0001_synthetic';
const results = [];
const check = (name, ok, detail = '') => { results.push({ name, ok: !!ok, detail }); console.log((ok ? 'PASS ' : 'FAIL ') + name + (detail ? ' - ' + detail : '')); };

async function openPlugin(page) {
  // Like a user: settings gear -> Dashboard menu -> ChapterDB (works on Emby 4.8 to 4.11).
  await page.goto(base + '/web/index.html#!/home', { waitUntil: 'load' });
  await page.waitForTimeout(2000);
  await page.locator('button.headerSettingsButton, button[title="Settings"], .headerUserButton').last().click();
  await page.waitForTimeout(2500);
  await page.locator('a, button').filter({ hasText: /^\s*(bookmarks\s*)?ChapterDB\s*$/ }).first().click();
  await page.waitForTimeout(3500);
}

async function tab(page, name) {
  const ok = await page.evaluate(n => {
    const all = [...document.querySelectorAll('.emby-tab-button, [role=tab]')];
    const b = all.find(x => x.getClientRects().length > 0 && x.textContent.trim() === n && !x.classList.contains('listItem'));
    if (b) b.click();
    return !!b;
  }, name);
  if (!ok) {
    const seen = await page.evaluate(n => [...document.querySelectorAll('*')].filter(x => x.children.length < 3 && x.textContent.trim() === n).map(x => x.tagName + '.' + x.className + ' rects=' + x.getClientRects().length).slice(0, 8), name);
    throw new Error('tab not found: ' + name + ' ' + JSON.stringify(seen));
  }
  await page.waitForTimeout(2500);
}

async function confirmDialog(page) {
  // Emby shows its own confirm dialog for ConfirmationPrompt buttons.
  const ok = page.locator('.dialog button:visible').filter({ hasText: /^(OK|Yes|Confirm)$/i }).first();
  await ok.waitFor({ timeout: 5000 });
  await ok.click();
  await page.waitForTimeout(2500);
}

const bodyText = page => page.evaluate(() => document.body.innerText);

(async () => {
  const { browser, page } = await login(base, { viewport: { width: 1280, height: 2600 } });
  let leaked = '';
  page.on('response', async r => { try { const b = await r.text(); if (b.includes(KEY)) leaked = r.url(); } catch {} });
  try {
    await openPlugin(page);

    // 1. Remove the saved key, then add it through the form.
    await page.getByRole('button', { name: /Remove saved key/ }).click();
    await confirmDialog(page);
    check('remove key shows "No key saved"', (await bodyText(page)).includes('No key saved yet'));
    await page.locator('input[type=password]:visible').first().fill(KEY);
    await page.getByRole('button', { name: /^Save$/ }).last().click();
    await page.waitForTimeout(2500);
    let text = await bodyText(page);
    check('saving a key shows its last characters only', text.includes('Key ending') && !text.includes(KEY), (text.match(/Key ending[^\n]*/)?.[0]) || text.match(/(Saved key|API key)[\s\S]{0,300}/)?.[0]);
    check('server never sends the key back to the browser', !leaked, leaked || 'checked all responses');

    // 2. Test connection.
    await page.getByRole('button', { name: /Test connection/ }).click();
    await page.waitForTimeout(4000);
    text = await bodyText(page);
    const conn = text.match(/Connected as[^\n]*/)?.[0];
    check('test connection shows account, scopes and allowance', conn && conn.includes('synthetic-tester') && conn.includes('Allowance'), conn);
    await page.screenshot({ path: `${out}/01-settings.png`, fullPage: true });

    // 3. Review tab: preview then apply the approximate match.
    await tab(page, 'Review');
    text = await bodyText(page);
    check('review tab lists the approximate match', text.includes('Synthetic Gamma') && text.includes('likely match'), text.match(/Waiting for review:[^\n]*/)?.[0]);
    await page.screenshot({ path: `${out}/02-review.png`, fullPage: true });
    await page.getByRole('button', { name: /Preview/ }).first().click();
    await page.waitForTimeout(2500);
    text = await bodyText(page);
    check('preview dialog shows proposed chapters', text.includes('Proposed:') && text.includes('Beginning'), text.match(/Proposed:[^\n]*/)?.[0]);
    await page.screenshot({ path: `${out}/03-preview-dialog.png`, fullPage: true });
    await page.locator('.dialog button:visible').filter({ hasText: /^Apply$/ }).first().click();
    await page.waitForTimeout(3000);
    text = await bodyText(page);
    check('after apply the review list is empty', text.includes('Nothing is waiting for review'));

    // 4. Status tab: restore one item.
    await tab(page, 'Status & restore');
    text = await bodyText(page);
    check('status shows last sync and allowance', text.includes('Last sync') && /requests left this month/.test(text), text.match(/Allowance[^\n]*\n?[^\n]*/)?.[0]);
    await page.screenshot({ path: `${out}/04-status.png`, fullPage: true });
    const row = page.locator('.listItem', { hasText: 'Synthetic Alpha' }).first();
    await row.getByRole('button', { name: /Restore/ }).click();
    await page.waitForTimeout(3000);
    text = await bodyText(page);
    check('restore reports success', text.includes('Restored the previous chapters'), text.match(/Restored[^\n]*/)?.[0]);
    await page.screenshot({ path: `${out}/05-after-restore.png`, fullPage: true });
  } catch (e) {
    check('ui script error', false, e.message.split('\n')[0]);
    await page.screenshot({ path: `${out}/error.png`, fullPage: true });
  } finally {
    await browser.close();
    fs.writeFileSync(`${out}/ui-results.json`, JSON.stringify(results, null, 1));
    console.log(`${results.filter(r => r.ok).length}/${results.length} passed`);
  }
})();
