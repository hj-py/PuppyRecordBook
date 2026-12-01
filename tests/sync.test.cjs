const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const { webcrypto } = require('node:crypto');
const core = require('../sync-core.js');
const editing = require('../record-editing.js');
const clone = core.clone;
const day = '2026-09-09';
const stamp = '2026-09-09T10:00:00Z';
const book = (records = []) => ({
  records: { [day]: records }, profile: { name: 'Test puppy', updatedAt: stamp },
  activeSessions: {}, stoppedSessionIds: [], deletedRecordIds: [], bookmarks: {}, photos: [],
  sync: { code: 'test-fixture-only', firebaseConfig: '{"projectId":"fixture","apiKey":"test"}', lastSync: stamp },
  foodSettings: { snacks: [], snackAmounts: {}, updatedAt: stamp }
});
const record = (id) => ({ id, type: 'pee', time: '10:00', updatedAt: stamp });
test('connection identifiers are not exposed as settings fields in either browser app', () => {
  for (const file of ['index.html', 'quick-widget.html']) {
    const html = fs.readFileSync(path.join(__dirname, '..', file), 'utf8');
    assert.doesNotMatch(html, /id=["'](?:syncCode|firebaseConfig)["']/);
    assert.doesNotMatch(html, /Firebase config JSON|Sync code/);
  }
});
test('the offline service worker never intercepts or caches Firebase authentication endpoints',async()=>{
  const listeners={},puts=[];
  const context=vm.createContext({URL,self:{location:{origin:'https://fixture.web.app'},addEventListener:(name,handler)=>listeners[name]=handler},
    fetch:async()=>({ok:true,clone:()=>({})}),caches:{open:async()=>({put:(request)=>puts.push(request.url)})}});
  vm.runInContext(fs.readFileSync(path.join(__dirname,'../sw.js'),'utf8'),context);
  for(const pathname of ['/__/auth/handler?code=fixture','/__/auth/iframe','/__/firebase/init.json']) {
    let intercepted=false;listeners.fetch({request:{method:'GET',url:'https://fixture.web.app'+pathname},respondWith:()=>intercepted=true});
    assert.equal(intercepted,false);
  }
  let response;listeners.fetch({request:{method:'GET',url:'https://fixture.web.app/app.js'},respondWith:promise=>response=promise});
  await response;await new Promise(setImmediate);assert.deepEqual(puts,['https://fixture.web.app/app.js']);
});
function app(file = 'app.js', stored = book(), storage = new Map()) {
  if (!storage.has('puppy-record-book-state')) storage.set('puppy-record-book-state', JSON.stringify(stored));
  const nodes = new Map();
  const node = id => {
    if (!nodes.has(id)) nodes.set(id, { value: '', textContent: '', hidden: false, childNodes: [{nodeValue: ''}], classList: { add(){}, remove(){}, toggle(){} }, addEventListener(){}, setAttribute(){}, focus(){}, closest(){ return null; } });
    return nodes.get(id);
  };
  const context = vm.createContext({ PuppySync: core, PuppyEditing: editing, console, Date, Intl, URL, crypto: webcrypto,
    navigator: { onLine: true }, document: { hidden: false, activeElement: null, querySelector: node, querySelectorAll: () => [] },
    window: { setTimeout: () => 1, clearTimeout(){}, confirm: () => true },
    localStorage: { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) }
  });
  const source = fs.readFileSync(path.join(__dirname, '..', file), 'utf8').replace('\ninit();', '\n');
  vm.runInContext(source, context);
  const main = file === 'app.js';
  vm.runInContext(main ? `
    createLocalBackup = () => {}; hydrateMainProfile = () => {}; hydrateProfileForm = () => {};
    refreshCurrentView = () => {}; renderReminderSections = () => {}; renderMain = () => {};
  ` : 'render = () => {}; updateWidgetTitle = () => {};', context);
  return { context, storage, run: code => vm.runInContext(code, context), state: () => JSON.parse(vm.runInContext('JSON.stringify(state)', context)) };
}
function server(client, remote = book(), hooks = {}) {
  let current = { data: clone(remote) }, active = 0, maximum = 0;
  const services = {
    db: {}, doc: () => ({}),
    getDoc: async () => {
      if (hooks.read) await hooks.read();
      return { exists: () => true, data: () => ({ bookData: clone(current) }) };
    },
    runTransaction: async (_db, fn) => {
      maximum = Math.max(maximum, ++active);
      try {
        let staged;
        await fn({ get: async () => {
          const snapshot = clone(current);
          if (hooks.transactionRead) await hooks.transactionRead();
          return { exists: () => true, data: () => ({ bookData: snapshot }) };
        }, set: (_ref, data) => { staged = data.bookData; } });
        if (staged) {
          if (hooks.commit) await hooks.commit();
          current = clone(staged);
        }
      } finally { active--; }
    }
  };
  client.context.fakeServices = services;
  client.run('getFirebaseServices = async () => fakeServices');
  return { data: () => clone(current.data), maximum: () => maximum };
}
test('validating the internal connection never rewrites saved records or pending markers', () => {
  const value=book([record('keep')]);value._pendingSync='keep-pending';
  const client=app('app.js',value),before=client.state(),saved=client.storage.get('puppy-record-book-state');
  assert.equal(client.run('validateFirebaseSettings().projectId'),'fixture');
  assert.deepEqual(client.state(),before);
  assert.equal(client.storage.get('puppy-record-book-state'),saved);
});
for(const file of ['app.js','quick-widget.js']) {
  test(`${file}: new changes queue within 200ms without delaying an in-flight operation`,()=>{
    const client=app(file);
    const delays=[];client.context.window.setTimeout=(_fn,delay)=>{delays.push(delay);return 1;};
    client.run(file==='app.js'?'scheduleAutoFirebaseSync()':'pushSoon()');
    assert.deepEqual(delays,[200]);
  });
}
test('record merge is convergent, preserves both books and honors deletions', () => {
  const a = { [day]: [record('a'), record('deleted')] }, b = { [day]: [record('b'), record('a')] };
  assert.deepEqual(core.mergeRecords(a, b, ['deleted']), core.mergeRecords(b, a, ['deleted']));
  assert.equal(core.mergeRecords(a, b, ['deleted'])[day].length, 2);
});
test('newer version of a record wins and moving dates cannot duplicate an ID', () => {
  const old = record('same'), latest = { ...old, time: '11:00', updatedAt: '2026-09-09T11:00:00Z' };
  const merged = core.mergeRecords({ [day]: [old] }, { '2026-09-10': [latest] });
  assert.deepEqual(merged, { '2026-09-10': [latest] });
});

test('web and Windows record keys follow the same shared Unicode fixtures', () => {
  for (const fixture of require('./record-keys.json')) assert.equal(core.recordKey(fixture.date, fixture.record), fixture.key);
});

test('a timed-out read releases the queue and its late result cannot be applied', async () => {
  let resolveRead;
  const delayed=new Promise(resolve=>{resolveRead=resolve;});
  const queue=core.serialQueue();
  let applied=0;
  const first=queue(async()=>{await core.readWithTimeout(delayed,5);applied++;});
  await assert.rejects(first,/read timed out/);
  const next=await queue(async()=>42);
  assert.equal(next,42);
  resolveRead('late data');
  await Promise.resolve();
  assert.equal(applied,0);
});

test('SDK initialization is shared by concurrent callers and replaced config cannot reuse the old key', async () => {
  let calls=0;
  const load=core.cachedServices(async config=>({number:++calls, key:config.apiKey}));
  const [a,b]=await Promise.all([load({projectId:'p',apiKey:'first'}),load({apiKey:'first',projectId:'p'})]);
  assert.equal(a,b);
  assert.equal(calls,1);
  assert.equal((await load({projectId:'p',apiKey:'second'})).key,'second');
  let failed=true;
  const retry=core.cachedServices(async()=>{if(failed)throw Error('offline');return 'ok';});
  await assert.rejects(retry({}),/offline/);
  failed=false;
  assert.equal(await retry({}),'ok');
});

test('live reader ignores cached and unconfirmed snapshots and coalesces incoming events behind a write', async () => {
  const queue=core.serialQueue();
  let release;
  const write=queue(()=>new Promise(resolve=>{release=resolve;}));
  await Promise.resolve();
  let receive,fail,unsubscribed=0;
  const seen=[],errors=[];
  const reader=core.liveReader({serialize:queue,subscribe:(next,error)=>{receive=next;fail=error;return ()=>unsubscribed++;},apply:s=>seen.push(s.id),onError:e=>errors.push(e.message)});
  receive({id:'cache',metadata:{fromCache:true}});
  receive({id:'pending',metadata:{hasPendingWrites:true}});
  assert.equal(reader.healthy(),false);
  receive({id:'old',metadata:{}});
  receive({id:'new',metadata:{}});
  release();
  await write; await queue(()=>{});
  assert.deepEqual(seen,['new']);
  fail(Error('permission denied'));
  assert.equal(reader.healthy(),false);
  assert.equal(unsubscribed,1);
  assert.deepEqual(errors,['permission denied']);
  receive({id:'late',metadata:{}});
  await queue(()=>{});
  assert.deepEqual(seen,['new']);
});
test('listener readiness waits for an applied server snapshot and releases fallback on timeout or close',async()=>{
  const queue=core.serialQueue();let receive,release;
  const reader=core.liveReader({serialize:queue,subscribe:next=>{receive=next;return()=>{};},apply:()=>new Promise(resolve=>{release=resolve;}),onError:()=>{}});
  receive({metadata:{fromCache:true}});
  assert.equal(await reader.whenReady(5),false);
  receive({metadata:{}});
  const waiting=reader.whenReady(1000);await new Promise(setImmediate);
  release();assert.equal(await waiting,true);assert.equal(await reader.whenReady(),true);
  reader.close();assert.equal(await reader.whenReady(),false);
  const closing=core.liveReader({serialize:queue,subscribe:()=>()=>{},apply:()=>{},onError:()=>{}});
  const cancelled=closing.whenReady(1000);closing.close();assert.equal(await cancelled,false);
});
test('a listener that switches to cache-only results becomes unhealthy until another server event',async()=>{
  const queue=core.serialQueue();let receive;
  const reader=core.liveReader({serialize:queue,subscribe:next=>{receive=next;return()=>{};},apply:()=>{},onError:()=>{}});
  receive({metadata:{}});await queue(()=>{});assert.equal(reader.healthy(),true);
  receive({metadata:{fromCache:true}});assert.equal(reader.healthy(),false);assert.equal(await reader.whenReady(5),false);
  receive({metadata:{}});assert.equal(await reader.whenReady(1000),true);reader.close();
});
test('widget consumes another window confirmation without another push or clearing a newer edit',()=>{
  const client=app('quick-widget.js',book([record('local')]));
  client.run('setSyncPending(true);persist()');
  const oldValue=client.storage.get('puppy-record-book-state');
  const confirmed=JSON.parse(oldValue);delete confirmed._pendingSync;
  const newValue=JSON.stringify(confirmed);client.storage.set('puppy-record-book-state',newValue);
  client.context.change={key:'puppy-record-book-state',oldValue,newValue};
  client.run('handleStoredBook(change)');assert.equal(client.state()._pendingSync,undefined);assert.equal(client.run('syncPending'),false);
  assert.equal(client.storage.get('puppy-record-book-state'),newValue);
  client.run(`state.records['${day}'].push({id:'newer',type:'pee'});setSyncPending(true);persist()`);
  const token=client.state()._pendingSync;
  client.run('handleStoredBook(change)');assert.equal(client.state()._pendingSync,token);assert.equal(client.run('syncPending'),true);
  assert.ok(client.state().records[day].some(r=>r.id==='newer'));
});
test('main app consumes a same-token widget confirmation but keeps a newer pending edit',()=>{
  const client=app('app.js',book([record('local')]));client.run('persist()');
  const oldValue=client.storage.get('puppy-record-book-state'),confirmed=JSON.parse(oldValue);delete confirmed._pendingSync;
  const newValue=JSON.stringify(confirmed);client.storage.set('puppy-record-book-state',newValue);
  client.context.change={key:'puppy-record-book-state',oldValue,newValue};client.run('handleStoredBook(change)');
  assert.equal(client.state()._pendingSync,undefined);assert.equal(client.run('hasPendingFirebasePush()'),false);
  client.run(`state.records['${day}'].push({id:'newer',type:'pee'});persist()`);const token=client.state()._pendingSync;
  client.run('handleStoredBook(change)');assert.equal(client.state()._pendingSync,token);assert.equal(client.run('hasPendingFirebasePush()'),true);
});
test('widget saving after an unseen pending change cannot discard its marker',()=>{
  const client=app('quick-widget.js',book([record('local')]));
  const incoming=book([record('other')]);incoming._pendingSync='unseen-pending';
  client.storage.set('puppy-record-book-state',JSON.stringify(incoming));
  client.run('persist()');const stored=JSON.parse(client.storage.get('puppy-record-book-state'));
  assert.equal(stored._pendingSync,'unseen-pending');assert.equal(stored.records[day].length,2);assert.equal(client.run('syncPending'),true);
});
test('another window acknowledgement during a widget push does not restart a confirmed write',async()=>{
  const client=app('quick-widget.js',book([record('local')]));client.run('setSyncPending(true);persist()');
  let cloud,acknowledged=false;
  cloud=server(client,book([record('remote')]),{read:async()=>{
    if(acknowledged)return;acknowledged=true;
    const incoming=cloud.data();incoming.sync=client.state().sync;delete incoming._pendingSync;
    const oldValue=client.storage.get('puppy-record-book-state'),newValue=JSON.stringify(incoming);
    client.storage.set('puppy-record-book-state',newValue);client.context.change={key:'puppy-record-book-state',oldValue,newValue};
    client.run('handleStoredBook(change)');
  }});
  await client.run('syncNow()');assert.equal(client.state()._pendingSync,undefined);assert.equal(client.run('syncPending'),false);
  assert.equal(cloud.data().records[day].length,2);
});

for (const file of ['app.js','quick-widget.js']) {
  test(`${file}: live updates merge without waiting for a poll, retain pending edits, and cannot apply after hiding`, async () => {
    const client=app(file,book([record('local')]));
    server(client);
    let receive;
    client.context.fakeServices.onSnapshot=(_ref,options,next)=>{assert.equal(options.includeMetadataChanges,true);receive=next;return ()=>{};};
    client.run(file==='app.js'?`state.records['${day}'].push({id:'pending-edit',type:'pee',time:'11:00'});persist();`:'setSyncPending(true);persist();');
    await client.run('startFirebaseLiveUpdates()');
    receive({metadata:{},exists:()=>true,data:()=>({bookData:{storageFormat:'compact-v1',data:book([record('remote')])}})});
    await client.run('serializeFirebase(()=>{})');
    assert.ok(client.state().records[day].some(r=>r.id==='local'));
    assert.ok(client.state().records[day].some(r=>r.id==='remote'));
    assert.ok(client.state()._pendingSync);
    const before=client.state();
    receive({metadata:{},exists:()=>true,data:()=>({bookData:{data:book([record('late')])}})});
    client.run('stopFirebaseLiveUpdates()');
    await client.run('serializeFirebase(()=>{})');
    assert.deepEqual(client.state(),before);
  });

  test(`${file}: closing during SDK startup does not leave a hidden listener connected`, async () => {
    const client=app(file);
    server(client);
    let release,subscriptions=0;
    client.context.fakeServices.onSnapshot=()=>{subscriptions++;return ()=>{};};
    client.context.loading=new Promise(resolve=>{release=resolve;});
    client.run('getFirebaseServices=async()=>{await loading;return fakeServices;}');
    const starting=client.run('startFirebaseLiveUpdates()');
    client.run('stopFirebaseLiveUpdates()');
    release(); await starting;
    assert.equal(subscriptions,0);
  });
}

test('equal-version conflicts choose time before amount in either merge order', () => {
  const early = {id:'same',type:'food',time:'10:00',amount:'20g',updatedAt:stamp};
  const later = {...early,time:'11:00',amount:'10g'};
  for (const [a,b] of [[early,later],[later,early]]) assert.equal(core.mergeRecords({[day]:[a]},{[day]:[b]})[day][0].time,'11:00');
});

test('native empty defaults and equivalent timestamps do not cause false receipt failures', () => {
  const expected = book([{...record('a'), updatedAt:'2026-09-09T10:00:00.000Z',amount:'',durationMinutes:0,reminderMinutes:60,accident:false,foodComponents:[]}]);
  assert.doesNotThrow(()=>core.assertRecordsPresent(expected,book([record('a')])));
  assert.equal(core.fingerprint(expected),core.fingerprint(book([record('a')])));
});

test('notification receipts are device-local and cannot trigger another shared save', () => {
  const a=book(), b=book();
  a.settings={foodAlarmEnabled:true,updatedAt:stamp,lastNotificationKey:'phone-a'};
  b.settings={foodAlarmEnabled:true,updatedAt:stamp,lastNotificationKey:'phone-b'};
  assert.equal(core.fingerprint(a),core.fingerprint(b));
  assert.doesNotThrow(()=>core.assertRecordsPresent(a,b));
  assert.equal(core.mergeBook(a,b).settings.lastNotificationKey,'phone-a');
});

test('quiet foreground checks pick up remote records without writing the cloud or redrawing an unchanged book', async () => {
  const client=app('app.js',book([record('local')]));
  let commits=0;
  server(client,book([record('local'),record('other-phone')]),{commit:async()=>commits++});
  client.run('var draws=0; refreshCurrentView=()=>draws++;');
  await client.run('quietFirebaseRefresh({force:true})');
  assert.equal(client.state().records[day].length,2);
  const stored=client.storage.get('puppy-record-book-state');
  const draws=client.run('draws');
  await client.run('quietFirebaseRefresh({force:true})');
  assert.equal(commits,0);
  assert.equal(client.storage.get('puppy-record-book-state'),stored);
  assert.equal(client.run('draws'),draws);
});

test('quiet read failures back off without converting a clean device into a push retry', async () => {
  const client=app();
  const before=client.state();
  server(client,book(),{read:async()=>{throw Error('Network unavailable');}});
  await client.run('quietFirebaseRefresh({force:true})');
  assert.deepEqual(client.state(),before);
  assert.equal(client.state()._pendingSync,undefined);
  assert.ok(client.run('nextQuietRefreshAt')>Date.now());
  assert.match(client.run('elements.homeSyncStatus.textContent'),/Could not check for updates/);
});

test('quiet checks skip hidden pages and preserve an active calendar draft', async () => {
  const client=app('app.js',book([record('local')]));
  let reads=0;
  server(client,book([record('local'),record('remote')]),{read:async()=>reads++});
  client.context.document.hidden=true;
  await client.run('quietFirebaseRefresh({force:true})');
  assert.equal(reads,0);
  client.context.document.hidden=false;
  client.run(`selectedDate='${day}'; currentView='calendar'; calendarEditingRecordId='local'; elements.calendarEditorNote.value='Still typing'; refreshCurrentView=()=>{throw Error('draft replaced')};`);
  await client.run('quietFirebaseRefresh({force:true})');
  assert.equal(client.run('elements.calendarEditorNote.value'),'Still typing');
  assert.ok(client.state().records[day].some(r=>r.id==='remote'));
});

test('browser widget does not persist or render a book that has not changed', async () => {
  const client=app('quick-widget.js');
  server(client);
  client.run('var draws=0; render=()=>draws++;');
  const stored=client.storage.get('puppy-record-book-state');
  await client.run('pullQuietly()');
  assert.equal(client.storage.get('puppy-record-book-state'),stored);
  assert.equal(client.run('draws'),0);
});
test('stops defeat old active timers, double stops create one completed record', () => {
  const a = book([{ ...record('session-sleep1'), type: 'sleep' }]), b = clone(a);
  a.activeSessions.sleep = { id: 'sleep1', start: stamp, updatedAt: stamp };
  b.stoppedSessionIds = ['sleep1'];
  const merged = core.mergeBook(a, b);
  assert.deepEqual(merged.activeSessions, {});
  assert.equal(merged.records[day].length, 1);
});
test('bookmarks and snack defaults retain the newest updates including empty lists', () => {
  const a = book(), b = book();
  a.bookmarks[day] = { bookmarked: true, note: 'old', updatedAt: stamp };
  b.bookmarks[day] = { bookmarked: true, note: '', updatedAt: '2026-09-09T11:00:00Z' };
  a.foodSettings = { snacks: ['Old'], snackAmounts: { Old: '5g' }, snacksUpdatedAt: stamp };
  b.foodSettings.snacksUpdatedAt = '2026-09-09T11:00:00Z';
  const merged = core.mergeBook(a, b);
  assert.equal(merged.bookmarks[day].note, '');
  assert.deepEqual(merged.foodSettings.snacks, []);
});
test('verification accepts a later stop/deletion but rejects missing data', () => {
  const a = book([record('a')]), b = book();
  assert.throws(() => core.assertRecordsPresent(a, b));
  b.deletedRecordIds = ['a'];
  assert.doesNotThrow(() => core.assertRecordsPresent(a, b));
  assert.throws(() => core.remoteData({ wrong: true }));
});
test('large book warning uses UTF-8 JSON size and is explicitly an estimate', () => {
  assert.equal(core.capacityWarning({value:'small'}), '');
  assert.match(core.capacityWarning({value:'x'.repeat(600 * 1024)}), /estimate.*1 MiB/i);
});
for (const file of ['app.js', 'quick-widget.js']) {
  test(`${file}: edit during push remains pending, then retry merges both books`, async () => {
    const client = app(file, book([record('local')]));
    client.run(file === 'app.js' ? 'persist(); state._pendingSync = "first"; persist({skipAutoSync:true})' : 'setSyncPending(true); persist()');
    let changed = false;
    const cloud = server(client, book([record('remote')]), { read: async () => {
      if (changed) return;
      changed = true;
      client.run(`state.records['${day}'].push({id:'during',type:'poop',time:'11:00'}); ${file === 'app.js' ? 'persist()' : 'setSyncPending(true); persist()'}`);
    } });
    await client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()');
    assert.ok(client.state()._pendingSync);
    assert.equal(client.state().records[day].length, 3);
    assert.equal(cloud.data().records[day].length, 2);
    await client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()');
    assert.equal(cloud.data().records[day].length, 3);
    assert.equal(client.state()._pendingSync, undefined);
  });
  test(`${file}: failed transaction does not replace local state; pending survives reload`, async () => {
    const client = app(file, book([record('local')]));
    client.run(file === 'app.js' ? `state.records['${day}'].push({id:'new',type:'pee'});persist()` : 'setSyncPending(true); persist()');
    const before = client.state();
    server(client, book([record('remote')]), { commit: async () => { throw Error('Connection dropped'); } });
    await client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()');
    assert.deepEqual(client.state().records, before.records);
    assert.ok(client.state()._pendingSync);
    assert.ok(app(file, undefined, client.storage).state()._pendingSync);
  });
  test(`${file}: overlapping push and pull requests run one at a time`, async () => {
    const client = app(file);
    const cloud = server(client);
    await Promise.all([client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()'), client.run(file === 'app.js' ? 'pullFirebaseSync({confirmPending:false})' : 'pullQuietly()')]);
    assert.equal(cloud.maximum(), 1);
  });
  test(`${file}: saves incorporate an unseen change from another same-origin window`, () => {
    const client = app(file, book([record('local')]));
    client.storage.set('puppy-record-book-state', JSON.stringify(book([record('other-window')])));
    client.run('persist()');
    assert.equal(JSON.parse(client.storage.get('puppy-record-book-state')).records[day].length, 2);
  });
}

for (const file of ['app.js', 'quick-widget.js']) {
  test(`${file}: changing sync target during a transaction cannot write or merge the wrong book`, async () => {
    const client = app(file, book([record('local')]));
    client.run(file === 'app.js' ? 'persist(); state._pendingSync="pending"; persist({skipAutoSync:true})' : 'setSyncPending(true); persist()');
    const cloud = server(client, book([record('remote')]), {transactionRead: async () => {
      client.run(`state.sync.code='another-book-code';`);
    }});
    await client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()');
    assert.deepEqual(cloud.data().records[day].map(r=>r.id), ['remote']);
    assert.deepEqual(client.state().records[day].map(r=>r.id), ['local']);
    assert.ok(client.state()._pendingSync);
  });
}

test('concurrent device transactions retry and retain both records', async () => {
  const a = app('app.js',book([record('phone-a')]));
  const b = app('quick-widget.js',book([record('phone-b')]));
  a.run('persist(); state._pendingSync="pending-a"; persist({skipAutoSync:true})');
  b.run('setSyncPending(true); persist()');
  let current = {data:book([record('cloud')])}, version = 0, initialReads = 0, release;
  const barrier = new Promise(resolve => { release = resolve; });
  const services = {
    db:{}, doc:()=>({}),
    getDoc:async()=>({exists:()=>true,data:()=>({bookData:clone(current)})}),
    runTransaction:async (_db, fn) => {
      for (let attempt=0; attempt<5; attempt++) {
        let revision, staged;
        await fn({get:async()=>{
          revision=version;
          const snapshot=clone(current);
          if (++initialReads <= 2) { if (initialReads === 2) release(); await barrier; }
          return {exists:()=>true,data:()=>({bookData:snapshot})};
        }, set:(_ref,value)=>{ staged=value.bookData; }});
        if (revision !== version) continue;
        current=clone(staged); version++; return;
      }
      throw Error('transaction retries exhausted');
    }
  };
  for (const client of [a,b]) { client.context.fakeServices=services; client.run('getFirebaseServices=async()=>fakeServices'); }
  await Promise.all([a.run('pushFirebaseSync()'), b.run('syncNow()')]);
  assert.deepEqual(current.data.records[day].map(r=>r.id).sort(), ['cloud','phone-a','phone-b']);
  assert.ok(version >= 2);
});
test('widget migration preserves profile fields, timestamps, and deliberately empty meals', () => {
  const fixture = book(); fixture.profile.breed = 'Golden retriever'; fixture.profile.notes = 'Keep';
  fixture.foodTimes = { morning: '', updatedAt: stamp }; fixture.foodSettings.amounts = { morning: '', evening: '' };
  const result = app('quick-widget.js', fixture).state();
  assert.equal(result.profile.breed, fixture.profile.breed);
  assert.equal(result.profile.updatedAt, stamp);
  assert.equal(result.foodTimes.updatedAt, stamp);
  assert.equal(result.foodSettings.amounts.morning, '');
});
test('main app migration keeps a puppy named Mochi and deliberately empty feeding times', () => {
  const fixture = book();
  fixture.profile.name = 'Mochi'; fixture.profile.birthday = '2025-02-01';
  fixture.foodTimes = {morning:'', afternoon:'', evening:'', updatedAt:stamp};
  const result = app('app.js', fixture).state();
  assert.equal(result.profile.name, 'Mochi');
  assert.equal(result.profile.birthday, '2025-02-01');
  assert.equal(result.foodTimes.morning, '');
  assert.equal(result.foodTimes.evening, '');
});
test('retiring GPS removes only location settings, preserving records and running walks', () => {
  const fixture = book([record('walk-history')]);
  fixture.activeSessions.walk = { id: 'running-walk', type: 'walk', start: stamp, updatedAt: stamp };
  const client = app('app.js', fixture);
  client.storage.set('puppy-record-book-gps-walk', JSON.stringify({ enabled: true, base: { latitude: 52, longitude: 13 } }));
  const before = client.storage.get('puppy-record-book-state');
  client.run('clearRetiredGpsSettings()');
  assert.equal(client.storage.has('puppy-record-book-gps-walk'), false);
  assert.equal(client.storage.get('puppy-record-book-state'), before);
  assert.equal(client.state().activeSessions.walk.id, 'running-walk');
});

for (const file of ['app.js', 'quick-widget.js']) {
  test(`${file}: first connection adopts remote defaults without discarding local records`, async () => {
    const fixture = book([record('local')]); fixture.sync.lastSync = ''; fixture.profile = { name: 'Default' };
    const client = app(file, fixture);
    const remote = book([record('remote')]); remote.profile = { name: 'Shared puppy', breed: 'Golden retriever' };
    const cloud = server(client, remote);
    await client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()');
    assert.equal(client.state().profile.name, 'Shared puppy');
    assert.equal(cloud.data().records[day].length, 2);
  });
  test(`${file}: offline push keeps the pending marker and reports failure`, async () => {
    const client = app(file, book([record('local')]));
    client.run(file === 'app.js' ? `state.records['${day}'].push({id:'offline',type:'pee'}); persist()` : 'setSyncPending(true); persist()');
    client.context.navigator.onLine = false;
    let calls = 0;
    server(client, book(), { commit: async () => calls++ });
    await client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()');
    assert.equal(calls, 0);
    assert.ok(client.state()._pendingSync);
    assert.match(client.run(file === 'app.js' ? 'elements.syncStatus.textContent' : 'elements.statusText.textContent'), /failed/i);
  });
  test(`${file}: repeated push taps are combined into one transaction`, async () => {
    const client = app(file);
    let calls = 0;
    server(client, book(), { commit: async () => calls++ });
    await Promise.all(Array.from({length: 5}, () => client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()')));
    assert.equal(calls, 1);
  });
}
test('PWA does not overwrite profile inputs while merging', () => {
  const client = app();
  client.run('currentView = "profile"; hydrateProfileForm = () => { throw Error("overwrote form") };');
  client.context.payload = { data: book([record('from-phone')]) };
  assert.doesNotThrow(() => client.run('mergeSyncedPayload(payload)'));
});
test('main app cannot acknowledge an unseen edit from the widget while saving a receipt',async()=>{
  const client=app('app.js',book([record('phone')]));
  client.run('state._pendingSync="captured";persist({skipAutoSync:true})');
  const cloud=server(client,book([record('server')]),{read:async()=>{
    const incoming=JSON.parse(client.storage.get('puppy-record-book-state'));
    if(incoming.records[day].some(r=>r.id==='widget'))return;
    incoming.records[day].push(record('widget'));incoming._pendingSync='widget-edit';
    client.storage.set('puppy-record-book-state',JSON.stringify(incoming));
  }});
  await client.run('pushFirebaseSync()');
  assert.ok(client.state().records[day].some(r=>r.id==='widget'));
  assert.ok(client.state()._pendingSync);
  assert.ok(!cloud.data().records[day].some(r=>r.id==='widget'));
  await client.run('pushFirebaseSync()');
  assert.ok(cloud.data().records[day].some(r=>r.id==='widget'));
  assert.equal(client.state()._pendingSync,undefined);
});
test('verification rejects an incomplete record even when its ID still exists', () => {
  const expected = book([{ ...record('a'), amount: '35g' }]);
  assert.throws(() => core.assertRecordsPresent(expected, book([record('a')])));
});

test('verification checks record dates, timer identity, profile, bookmarks and snack settings', () => {
  const expected = book([record('a')]);
  expected.activeSessions.walk = {id:'walk-a', start:stamp, updatedAt:stamp};
  expected.bookmarks[day] = {bookmarked:true, note:'Vet visit', updatedAt:stamp};
  expected.foodSettings = {snacks:['Treat'], snackAmounts:{Treat:'5g'}, snacksUpdatedAt:stamp, updatedAt:stamp};
  for (const mutate of [
    b => { b.records['2026-09-10'] = b.records[day]; delete b.records[day]; },
    b => { b.activeSessions.walk.id = 'walk-b'; },
    b => { b.profile.name = 'Wrong puppy'; },
    b => { b.bookmarks[day].note = ''; },
    b => { b.foodSettings.snackAmounts.Treat = '1g'; },
  ]) {
    const remote = clone(expected); mutate(remote);
    assert.throws(() => core.assertRecordsPresent(expected, remote));
  }
  const newer = clone(expected);
  newer.profile = {name:'Newer',updatedAt:'2026-09-09T11:00:00Z'};
  newer.bookmarks[day] = {bookmarked:false,note:'',updatedAt:'2026-09-09T11:00:00Z'};
  newer.stoppedSessionIds.push('walk-a'); delete newer.activeSessions.walk;
  assert.doesNotThrow(() => core.assertRecordsPresent(expected, newer));
  assert.throws(() => core.remoteData({records:{[day]:[[]]}}));
});

for (const file of ['app.js', 'quick-widget.js']) {
  test(`${file}: first sync preserves recently edited local settings and deletions`, async () => {
    const fixture = book([record('local')]);
    fixture.sync.lastSync = '';
    fixture.profile = {name:'Locally edited',updatedAt:'2026-09-09T12:00:00Z'};
    fixture.deletedRecordIds = ['removed'];
    const remote = book([record('removed'), record('remote')]);
    const client = app(file, fixture);
    const cloud = server(client, remote);
    await client.run(file === 'app.js' ? 'pushFirebaseSync()' : 'syncNow()');
    assert.equal(client.state().profile.name, 'Locally edited');
    assert.ok(cloud.data().deletedRecordIds.includes('removed'));
    assert.deepEqual(cloud.data().records[day].map(r=>r.id).sort(), ['local','remote']);
  });
}

test('quick widget refuses to replace or sync an unreadable local book', async () => {
  const storage = new Map([['puppy-record-book-state', '{broken']]);
  const client = app('quick-widget.js', undefined, storage);
  assert.equal(client.run('localStateUnreadable'), true);
  assert.equal(client.run('persist()'), false);
  await client.run('syncNow()');
  assert.equal(storage.get('puppy-record-book-state'), '{broken');
  assert.match(client.run('elements.statusText.textContent'), /not been overwritten/);
});

test('main app refuses to overwrite an unreadable save from another window', () => {
  const client = app('app.js', book([record('local')]));
  client.storage.set('puppy-record-book-state', '{broken');
  assert.equal(client.run('persist()'), false);
  assert.equal(client.storage.get('puppy-record-book-state'), '{broken');
  assert.equal(client.state().records[day][0].id, 'local');
});

test('recovered records survive old cloud deletions without reviving obsolete timers', () => {
  const fixture = book([record('kept')]); fixture.deletedRecordIds = ['removed'];
  const client = app('app.js', fixture);
  const backup = book([record('removed'), record('kept')]);
  backup.activeSessions.sleep = {id:'old-timer', type:'sleep', start:stamp, updatedAt:stamp};
  backup.deletedRecordIds = ['kept'];
  client.context.backupFixture = {state:backup,savedAt:stamp};
  client.run('recoverLocalBackup(backupFixture)');
  const restored = client.state();
  assert.equal(restored.records[day].length, 2);
  assert.equal(restored.records[day].filter(r=>r.id === 'kept').length, 1);
  const recovered = restored.records[day].find(r=>r.id !== 'kept');
  assert.ok(recovered.id !== 'removed');
  assert.deepEqual(restored.activeSessions, {});
  assert.ok(restored.deletedRecordIds.includes('removed'));
  assert.ok(!restored.deletedRecordIds.includes('kept'));
  const cloud = book([record('removed')]); cloud.deletedRecordIds = ['removed'];
  assert.ok(core.mergeBook(restored, cloud).records[day].some(r => r.id === recovered.id));
});

test('book backup keeps records, settings and bookmarks without exporting sync credentials or photos', () => {
  const fixture = book([record('saved')]);
  fixture.bookmarks[day] = {bookmarked:true,note:'Important',updatedAt:stamp};
  fixture.photos = [{src:'private photo'}]; fixture._pendingSync = 'pending';
  const client = app('app.js', fixture);
  const backup = JSON.parse(client.run('JSON.stringify(makeBookBackup())'));
  assert.equal(backup.format, 'puppy-record-book-backup');
  assert.equal(backup.state.records[day][0].id, 'saved');
  assert.equal(backup.state.bookmarks[day].note, 'Important');
  assert.equal(backup.state.sync.code, '');
  assert.equal(backup.state.sync.firebaseConfig, '');
  assert.equal(backup.state._pendingSync, undefined);
  assert.deepEqual(backup.state.photos, []);
});

test('book backup file merges missing records and keeps this device credentials', async () => {
  const source = app('app.js',book([record('backup-record')]));
  const json = source.run('JSON.stringify(makeBookBackup())');
  const target = app('app.js',book([record('existing-record')]));
  const credentials = clone(target.state().sync);
  target.context.backupFile = {text:async()=>json};
  await target.run('importBookBackup({target:{files:[backupFile]}})');
  assert.equal(target.state().records[day].length, 2);
  assert.equal(target.state().sync.code, credentials.code);
  assert.equal(target.state().sync.firebaseConfig, credentials.firebaseConfig);
  assert.ok(target.state()._pendingSync);
});

test('invalid backup files are rejected without changing local records', async () => {
  const target = app('app.js',book([record('existing')]));
  const before = target.state();
  target.context.badFile = {text:async()=>JSON.stringify({format:'wrong',state:{records:{}}})};
  await target.run('importBookBackup({target:{files:[badFile]}})');
  assert.deepEqual(target.state(),before);
});

test('quick widget does not claim sync success if the local confirmation could not be saved', async () => {
  const client = app('quick-widget.js', book([record('local')]));
  client.run('setSyncPending(true); persist()');
  server(client);
  const original = client.context.localStorage.setItem;
  client.context.localStorage.setItem = (key, value) => {
    if (key === 'puppy-record-book-state') throw Error('Storage full');
    original(key, value);
  };
  await client.run('syncNow()');
  assert.equal(client.run('syncPending'), true);
  assert.ok(client.state()._pendingSync);
  assert.match(client.run('elements.statusText.textContent'), /local save failed/i);
});

test('main app does not report sync success when local storage fails', async () => {
  const client = app('app.js', book([record('local')]));
  client.run('persist(); state._pendingSync="pending"; persist({skipAutoSync:true})');
  server(client);
  const original = client.context.localStorage.setItem;
  client.context.localStorage.setItem = (key, value) => {
    if (key === 'puppy-record-book-state') throw Error('Storage full');
    original(key, value);
  };
  assert.equal(await client.run('pushFirebaseSync()'), false);
  assert.ok(client.state()._pendingSync);
  assert.match(client.run('elements.homeSyncStatus.textContent'), /local save failed/i);
});

const mixedFood = () => ({ id: 'meal', type: 'food', foodKind: 'food', time: '10:00', amount: '100g',
  foodComponents: [{name: 'Food A', amount: '70g'}, {name: 'Food B', amount: '30g'}], note: '70g Food A + 30g Food B - Morning' });

test('mixed food editing keeps both products, calculates decimal totals and updates generated notes', () => {
  const original = mixedFood(), before = clone(original);
  const result = editing.foodEdit(original, {...original}, ['80,5', '25g']);
  assert.equal(result.amount, '105.5g');
  assert.equal(result.note, '80.5g Food A + 25g Food B - Morning');
  assert.deepEqual(result.foodComponents.map(c => c.name), ['Food A','Food B']);
  assert.deepEqual(original, before);
});
test('food amount changes preserve personal notes and single-food breakdowns', () => {
  const original = {...mixedFood(), foodComponents: [{name:'Food A',amount:'100g'}],note:'Ate slowly'};
  const result = editing.foodEdit(original, {...original, amount:'90,25'});
  assert.equal(result.amount, '90.25g');
  assert.equal(result.foodComponents[0].amount, '90.25g');
  assert.equal(result.note, 'Ate slowly');
});
test('snack quantities may remain blank or descriptive and invalid meal quantities are rejected', () => {
  const snack = {...mixedFood(),foodKind:'snack',snackName:'Treat',amount:''};
  assert.equal(editing.foodEdit(snack, snack).amount, '');
  assert.equal(editing.foodEdit(snack, {...snack,amount:'1 piece'}).amount, '1 piece');
  for (const amount of ['-10', 'NaN', 'twenty', '12kg', '1000001g']) {
    assert.throws(() => editing.foodEdit(undefined, {type:'food',amount}));
  }
  assert.equal(editing.foodEdit(undefined,{type:'food',amount:'0'}).amount, '0g');
});
test('Enter submits once but Shift+Enter, key repeats, and IME confirmation do not', () => {
  assert.ok(editing.saveKey({key:'Enter'}));
  for (const flag of ['shiftKey','ctrlKey','altKey','metaKey','isComposing','repeat']) assert.equal(editing.saveKey({key:'Enter',[flag]:true}), false);
  assert.equal(editing.saveKey({key:'Escape'}), false);
});
test('calendar food edits move dates without losing the food mixture and sync the replacement', async () => {
  const client = app('app.js', book([mixedFood()]));
  client.run(`
    selectedDate = '${day}';
    startCalendarEditRecord(state.records[selectedDate][0]);
    selectedDate = '2026-09-10';
    elements.calendarEditorTime.value = '12:15';
    elements.calendarFoodComponentAmounts[0].value = '85';
    elements.calendarFoodComponentAmounts[1].value = '20,5';
    renderCalendarView = () => {}; renderCategory = () => {};
    updateCalendarEditedRecord();
  `);
  const replacement = client.state().records['2026-09-10'][0];
  assert.equal(replacement.amount, '105.5g');
  assert.equal(replacement.time, '12:15');
  assert.ok(replacement.updatedAt);
  assert.equal(client.state().records[day], undefined);
  assert.ok(client.state().deletedRecordIds.includes('meal'));
  assert.ok(client.state()._pendingSync);
  const cloud = server(client, book([mixedFood(), record('other-phone')]));
  await client.run('pushFirebaseSync()');
  assert.equal(cloud.data().records['2026-09-10'][0].amount, '105.5g');
  assert.deepEqual(cloud.data().records[day].map(r=>r.id), ['other-phone']);
});
test('daily food edits retain food components and do not navigate away', () => {
  const client = app('app.js',book([mixedFood()]));
  client.run(`selectedDate='${day}'; currentView='day';
    startEditRecord(state.records[selectedDate][0]);
    elements.foodComponentAmounts[0].value='90'; elements.foodComponentAmounts[1].value='10';
    renderDayView=()=>{}; updateEditedRecord();`);
  assert.equal(client.state().records[day][0].foodComponents[0].amount,'90g');
  assert.equal(client.run('currentView'),'day');
});
test('invalid food edit leaves stored record and draft intact', () => {
  const client=app('app.js',book([mixedFood()]));
  const before=client.state().records;
  client.run(`selectedDate='${day}'; startCalendarEditRecord(state.records[selectedDate][0]);
    elements.calendarFoodComponentAmounts[0].value='-50'; updateCalendarEditedRecord();`);
  assert.deepEqual(client.state().records,before);
  assert.equal(client.run('calendarEditingRecordId'),'meal');
});
test('background merge cannot replace a calendar draft or resurrect a remotely deleted edited log', () => {
  const client=app('app.js',book([mixedFood()]));
  client.run(`selectedDate='${day}'; currentView='calendar'; startCalendarEditRecord(state.records[selectedDate][0]);
    elements.calendarFoodComponentAmounts[0].value='125';
    refreshCurrentView=()=>{throw Error('draft was rerendered')};`);
  client.context.payload={data:{...book([record('remote')]),deletedRecordIds:['meal']}};
  client.run('mergeSyncedPayload(payload); updateCalendarEditedRecord()');
  assert.equal(client.run('elements.calendarFoodComponentAmounts[0].value'),'125');
  assert.deepEqual(client.state().records[day].map(r=>r.id),['remote']);
});
