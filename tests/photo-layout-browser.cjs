const assert = require('node:assert/strict');

async function checkPhotoAndLayout(phone, tablet) {
  for (const page of [phone, tablet]) {
    await page.evaluate(() => navigateToView('main'));
    await page.waitForFunction(() => firebaseLiveReader?.healthy() && !state._pendingSync);
    await page.evaluate(() => document.fonts.ready.then(() => true));
  }
  const measure = () => phone.evaluate(() => ['.top-bar', '[data-action="poop"]', '#categoryTitle'].map(selector => {
    const rect = document.querySelector(selector).getBoundingClientRect(); return [rect.x, rect.y, rect.height];
  }));
  await phone.locator('.quick-log-button[data-action="poop"]').scrollIntoViewIfNeeded();
  const before = await measure();
  const context = phone.context();
  await context.setOffline(true);
  try {
    await phone.locator('.quick-log-button[data-action="poop"]').click();
    await phone.waitForFunction(() => state._pendingSync && lastPushIssue);
    assert.deepEqual(await measure(), before, 'an actual offline retry must not move tap targets');
    assert.match(await phone.locator('#homeSyncStatus').innerText(), /pending/i);
    assert.match(await phone.locator('#syncStatus').textContent(), /retrying/i);
    await phone.evaluate(() => showToast('This test message must not move anything or intercept a tap.'));
    assert.deepEqual(await measure(), before);
    assert.equal(await phone.locator('#appToast').evaluate(el => getComputedStyle(el).pointerEvents), 'none');
    const png = await phone.evaluate(() => {
      const c = document.createElement('canvas'); c.width = 900; c.height = 700;
      const ctx = c.getContext('2d');ctx.fillStyle = '#426d57';ctx.fillRect(0,0,900,700);
      return c.toDataURL().split(',')[1];
    });
    await phone.locator('#photoInput').setInputFiles({name:'fixture.png',mimeType:'image/png',buffer:Buffer.from(png,'base64')});
    await phone.waitForFunction(() => document.querySelector('#heroPhoto').src.startsWith('data:image/jpeg;base64,'));
    const portrait = await phone.locator('#heroPhoto').getAttribute('src');
    assert.ok(Buffer.from(portrait.split(',')[1],'base64').length <= 48*1024);
    assert.deepEqual(await phone.evaluate(() => buildSyncPayload(state).data.photos), []);
    assert.ok(await phone.evaluate(() => Object.keys(localStorage).some(k=>k.startsWith('puppy-profile-photo-v1:') && k.endsWith(':pending'))));
    await context.setOffline(false);
    await tablet.waitForFunction(src => document.querySelector('#heroPhoto').getAttribute('src') === src, portrait, {timeout:45000});
    await phone.waitForFunction(() => !state._pendingSync && !Object.keys(localStorage).some(k=>k.startsWith('puppy-profile-photo-v1:') && k.endsWith(':pending')), null, {timeout:45000});
    assert.deepEqual(await measure(), before, 'confirmation must not move tap targets');
    await tablet.reload({waitUntil:'domcontentloaded'});
    await tablet.waitForFunction(src => document.querySelector('#heroPhoto').getAttribute('src') === src, portrait);
    const logs = await phone.evaluate(() => PuppySync.fingerprint(state));
    await tablet.evaluate(() => navigateToView('profile'));
    tablet.once('dialog',dialog=>dialog.accept());
    await tablet.locator('#removeProfilePhoto').click();
    await phone.waitForFunction(() => document.querySelector('#heroPhoto').getAttribute('src') === defaultPhoto);
    assert.equal(await phone.evaluate(() => PuppySync.fingerprint(state)),logs,'removing a photo cannot change any shared logs');
    await tablet.evaluate(() => navigateToView('main'));
    console.log('Offline log and photo reached the second device; thumbnail survived reload; no movement of header, log button or records.');
  } finally { await context.setOffline(false); }
}
module.exports = {checkPhotoAndLayout};
