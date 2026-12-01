const assert = require('node:assert/strict');
const path = require('node:path');
const {pathToFileURL} = require('node:url');
const {chromium} = require('playwright');

async function positions(page) {
  return page.evaluate(() => {
    const rect = selector => document.querySelector(selector).getBoundingClientRect();
    const buttons = rect('.quick-log-grid'), records = rect('#mainView .category-panel');
    const heading = rect('.quick-log-heading'), link = rect('#homeSyncDetails');
    return {
      gap: records.top - buttons.bottom, firstButton: buttons.top + scrollY, records: records.top + scrollY,
      headerHeight: heading.height, linkInside: link.left >= rect('.quick-log-heading h2').right &&
        link.right <= rect('#activeSessionCount').left && link.top >= heading.top && link.bottom <= heading.bottom,
      overflow: document.documentElement.scrollWidth > innerWidth
    };
  });
}

async function run() {
  const address = process.env.PUPPY_LAYOUT_LIVE === '1' ? 'https://puppy-record-book-hjpy.web.app/' :
    pathToFileURL(path.resolve(__dirname, '../index.html')).href;
  const origin = new URL(address).origin;
  const browser = await chromium.launch({headless:true,channel:'msedge'});
  try {
    for (const [width,height] of [[320,686],[390,844],[820,1180]]) {
      const context = await browser.newContext({viewport:{width,height},isMobile:true,hasTouch:true,serviceWorkers:'block'});
      // Isolated UI check: no credentials, real book, Firebase SDK or outgoing sync.
      await context.route(/^https?:/, route => {
        const u = new URL(route.request().url());
        if (u.origin === origin && !u.pathname.startsWith('/__/')) return route.continue();
        if (u.pathname === '/__/firebase/init.json') return route.fulfill({status:404,body:''});
        return route.abort();
      });
      const page = await context.newPage(), errors = [];
      page.on('pageerror', error => errors.push(error.message));
      await page.goto(address);
      await page.locator('.quick-log-heading').waitFor();
      const before = await positions(page);
      assert.ok(before.gap >= 0 && before.gap <= 16, JSON.stringify(before));
      assert.ok(before.linkInside && !before.overflow);
      await page.locator('.quick-log-button[data-action="pee"]').click();
      assert.match(await page.locator('#quickLogStatus').innerText(), /saved/i);
      await page.evaluate(() => {
        lastPushIssue = 'Offline. Changes are saved on this device and will retry when you reopen it.';
        renderSyncStatus(lastPushIssue);
      });
      assert.match(await page.locator('#homeSyncStatus').innerText(), /pending/i);
      assert.deepEqual(await positions(page), before, 'Reaching the retry state must not move controls.');
      await page.locator('#homeSyncDetails').click();
      assert.equal(await page.locator('#profileView').isVisible(),true);
      assert.match(await page.locator('#syncStatus').textContent(),/Offline/);
      await page.evaluate(() => {lastPushIssue='';navigateToView('main');renderSyncStatus('Confirmed','Synced');});
      assert.deepEqual(await positions(page),before,'Confirmation must not move controls.');
      await page.locator('.quick-log-button[data-action="walk"]').click();
      await page.locator('#activeSessionTimers button').click();
      assert.deepEqual(await positions(page),before,'Stopping a timer must remove the timer row.');
      assert.deepEqual(errors,[]);
      console.log(`${width}px viewport: ${before.gap}px from buttons to Records; retry, confirmation and stop passed.`);
      await context.close();
    }
  } finally { await browser.close(); }
}
run().catch(error => {console.error(error.message);process.exitCode=1;});
