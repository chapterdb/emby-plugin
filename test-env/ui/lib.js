const { chromium } = require('playwright');
const EXE = process.env.CHROME_PATH || undefined; // default: Playwright's bundled Chromium
async function login(base, opts = {}) {
  const browser = await chromium.launch(EXE ? { executablePath: EXE } : {});
  const page = await browser.newPage({ viewport: opts.viewport || { width: 1400, height: 900 }, colorScheme: 'dark' });
  await page.goto(base + '/web/index.html', { waitUntil: 'networkidle' });
  await page.waitForTimeout(1500);
  await page.locator('button.cardContent-button').first().click(); // the admin user's tile
  const pw = page.locator('input[type=password]:visible').first();
  await pw.waitFor({ timeout: 10000 });
  await pw.fill('synthetic-test-password');
  await page.keyboard.press('Enter');
  await page.waitForTimeout(3000);
  return { browser, page };
}
async function dump(page) {
  console.log('URL', page.url());
  console.log(JSON.stringify(await page.$$eval('button, a', els => els.filter(e=>e.offsetParent!==null).map(e => (e.innerText||e.title||'').trim()).filter(Boolean).slice(0, 60))));
}
module.exports = { login, dump };
