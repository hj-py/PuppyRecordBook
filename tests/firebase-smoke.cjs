const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const core = require('../sync-core.js');
const project = 'puppy-record-book-hjpy';
const dir = path.join(process.env.APPDATA, 'PuppyRecordBook');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
const config = read(path.join(dir, 'firebase-copy-config-20261110.json'));
const token = read(path.join(process.env.USERPROFILE, '.config/configstore/firebase-tools.json')).tokens.access_token;
const base = `https://firestore.googleapis.com/v1/projects/${project}/databases/(default)/documents`;
const code = crypto.randomUUID().replaceAll('-', '');
const stamp = new Date().toISOString();
const book = { records: {}, profile: { name: 'Synthetic sync test', birthday: '2026-03-14', weightKg: 6, updatedAt: stamp },
  activeSessions: {}, stoppedSessionIds: [], deletedRecordIds: [], bookmarks: {}, photos: [],
  foodSettings: { targetMode: 'manual', autoTarget: false, snacks: [], snackAmounts: {}, updatedAt: stamp },
  settings: { foodAlarmEnabled: false, updatedAt: stamp },
  sync: { code, firebaseConfig: JSON.stringify(config), lastSync: '' } };
for (let i=0; i<3000; i++) {
  const day = new Date(Date.UTC(2025, 0, 1 + Math.floor(i/16))).toISOString().slice(0,10);
  (book.records[day] ||= []).push({id:'history-'+i, type:'note', time:String(6+i%16).padStart(2,'0')+':15',
    note:'Synthetic historical entry', updatedAt:day+'T16:00:00.000Z'});
}
function encode(value) {
  if (value === null) return {nullValue:null};
  if (typeof value === 'boolean') return {booleanValue:value};
  if (typeof value === 'number') return {doubleValue:value};
  if (typeof value === 'string') return {stringValue:value};
  if (Array.isArray(value)) return {arrayValue:{values:value.map(encode)}};
  return {mapValue:{fields:Object.fromEntries(Object.entries(value).map(([k,v])=>[k,encode(v)]))}};
}
async function api(relative, method='GET', data) {
  const r=await fetch(`${base}/${relative}`, {method, headers:{Authorization:`Bearer ${token}`,'Content-Type':'application/json'},
    body:data===undefined?undefined:JSON.stringify({fields:Object.fromEntries(Object.entries(data).map(([k,v])=>[k,encode(v)]))})});
  if (!r.ok) throw Error(`Synthetic test setup/cleanup failed: ${r.status}`);
  return r.json();
}
async function run() {
  let browser;
  const errors=[];
  const screenshots=process.env.PUPPY_TEST_OUTPUT || path.join(dir,'sync-test-20261110');
  fs.mkdirSync(screenshots,{recursive:true});
  try {
    await api(`book_invitations/${code}?currentDocument.exists=false`,'PATCH',{createdAt:stamp});
    await api(`puppy_books/${code}?currentDocument.exists=false`,'PATCH',{updatedAt:stamp,bookData:{version:1,storageFormat:'compact-v1',data:book}});
    browser=await chromium.launch({headless:true,channel:'msedge'});
    const contexts=await Promise.all([browser.newContext({viewport:{width:390,height:844},isMobile:true,hasTouch:true}),browser.newContext({viewport:{width:820,height:1180},isMobile:true,hasTouch:true})]);
    const pages=[];
    for (const context of contexts) {
      await context.addInitScript(data=>{if(!localStorage.getItem('puppy-record-book-state'))localStorage.setItem('puppy-record-book-state',JSON.stringify(data));},book);
      const page=await context.newPage();
      page.on('pageerror',error=>errors.push(error.message));
      pages.push(page);
    }
    const url=process.env.PUPPY_TEST_URL;
    if (!url?.startsWith(`https://${project}`)) throw Error('Explicit test Hosting URL is required');
    await Promise.all(pages.map(p=>p.goto(url,{waitUntil:'domcontentloaded',timeout:45000})));
    await Promise.all(pages.map(p=>p.waitForFunction(()=>firebaseLiveReader?.healthy(),null,{timeout:30000})));
    const [a,b]=pages;
    const start=Date.now();
    await a.locator('.quick-log-button[data-action="pee"]').click();
    await b.waitForFunction(()=>Object.values(state.records).flat().some(r=>r.type==='pee'),null,{timeout:12000});
    const recordMilliseconds=Date.now()-start;
    const timerStart=Date.now();
    await a.locator('.quick-log-button[data-action="walk"]').click();
    await b.waitForFunction(()=>Boolean(state.activeSessions.walk),null,{timeout:12000});
    assert.equal(await b.evaluate(()=>{
      const button=document.querySelector('[data-active-session="walk"]');
      renderQuickLogButtons();
      return Boolean(button && button===document.querySelector('[data-active-session="walk"]'));
    }),true);
    const startMilliseconds=Date.now()-timerStart;
    const timerStop=Date.now();
    await b.locator('.quick-log-button[data-action="walk"]').click();
    await a.waitForFunction(()=>!state.activeSessions.walk && Object.values(state.records).flat().some(r=>r.type==='walk'),null,{timeout:12000});
    const stopMilliseconds=Date.now()-timerStop;
    await Promise.all(pages.map(p=>p.waitForFunction(()=>!state._pendingSync,null,{timeout:20000})));
    const mini=await contexts[0].newPage();mini.on('pageerror',error=>errors.push(error.message));
    await mini.goto(url+'/quick-widget.html',{waitUntil:'domcontentloaded'});
    await mini.waitForFunction(()=>firebaseLiveReader?.healthy());
    assert.equal(await mini.locator('#syncCode, #firebaseConfig').count(),0);
    await mini.locator('[data-action="tooth"]').click();
    await b.waitForFunction(()=>Object.values(state.records).flat().some(r=>r.type==='tooth'),null,{timeout:12000});
    await Promise.all([a,mini].map(p=>p.waitForFunction(()=>!state._pendingSync,null,{timeout:20000})));
    assert.equal(await mini.evaluate(()=>syncPending),false);
    await require('./photo-layout-browser.cjs').checkPhotoAndLayout(a,b);
    for (const [index,page] of pages.entries()) {
      assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth <= window.innerWidth),true);
      await page.screenshot({path:path.join(screenshots,`synthetic-${index===0?'iphone':'ipad'}.png`),fullPage:true});
    }
    const before=await a.evaluate(()=>state.records);
    await a.reload({waitUntil:'domcontentloaded'});
    await a.waitForFunction(()=>firebaseLiveReader?.healthy());
    assert.deepEqual(await a.evaluate(()=>state.records),before);
    assert.equal(await a.evaluate(()=>Object.values(state.records).flat().filter(r=>r.id.startsWith('history-')).length),3000);
    const freshContext = await browser.newContext({viewport:{width:390,height:844},isMobile:true,hasTouch:true});
    const fresh = await freshContext.newPage();
    fresh.on('pageerror',error=>errors.push(error.message));
    await fresh.goto(`${url}/#book-invitation=${code}`,{waitUntil:'domcontentloaded'});
    await fresh.waitForFunction(()=>firebaseLiveReader?.healthy() && Object.values(state.records).flat().some(r=>r.type==='pee'),null,{timeout:30000});
    assert.equal(new URL(fresh.url()).hash,'');
    assert.equal(await fresh.evaluate(()=>JSON.parse(state.sync.firebaseConfig).projectId),project);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({syntheticOnly:true,recordMilliseconds,startMilliseconds,stopMilliseconds,browserWidgetSynced:true,crossWindowConfirmationCleared:true,reloadPreservedRecords:true,freshInvitationConnected:true,viewports:['390x844','820x1180'],screenshots}));
  } finally {
    if(browser)await browser.close();
    await api(`puppy_books/${code}/profile_assets/main`,'DELETE');
    await api(`puppy_books/${code}`,'DELETE');
    await api(`book_invitations/${code}`,'DELETE');
  }
}
run().catch(error=>{console.error(error.message);process.exitCode=1;});
