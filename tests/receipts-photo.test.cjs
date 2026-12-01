const {test} = require('node:test');
const assert = require('node:assert/strict');
const core = require('../sync-core.js');
const portraits = require('../profile-photo.js');
const snap = content => ({exists:()=>Boolean(content),data:()=>content});
const book = (...ids) => ({storageFormat:'compact-v1',data:{records:{'2026-11-12':ids.map(id=>({id,type:'pee'}))}}});
function database(initial) {
  let saved=initial, watched=initial, sets=0, freshReads=0;
  return {db:{}, doc:()=>({}), data:()=>saved, counts:()=>[sets,freshReads],
    onSnapshot:()=>()=>{}, setWatch:value=>watched=value, getDoc:async()=>snap(watched),
    getCommittedDoc:async()=>{freshReads++;return snap(saved);},
    runTransaction:async(_db,fn)=>fn({get:async()=>snap(saved),set:(_ref,v)=>{sets++;saved=v;}})};
}
test('a stale post-commit watch is rechecked against the current server version; the next retry writes nothing',async()=>{
  const db=database({bookData:book('existing')});
  const prepare=()=>({payload:book('existing','new')});
  const result=await core.commitBook(db,{},prepare,()=>{});
  assert.deepEqual(result.confirmed,prepare().payload);
  assert.deepEqual(db.counts(),[1,1]);
  const again=await core.commitBook(db,{},prepare,()=>{});
  assert.deepEqual(again.confirmed,result.confirmed);
  assert.deepEqual(db.counts(),[1,1]);
});
test('an independently verified missing record is not acknowledged',async()=>{
  const db=database({bookData:book('old')});
  db.getCommittedDoc=async()=>snap({bookData:book('old')});
  await assert.rejects(core.commitBook(db,{},()=>({payload:book('old','missing')}),()=>{}),/record is missing/);
});
test('an existing unreadable document is never treated as a new book',async()=>{
  for(const data of [{},{bookData:null},{bookData:false},{bookData:{data:{profile:{}}}}]) {
    const db=database(data);
    await assert.rejects(core.commitBook(db,{},()=>({payload:book('local')}),()=>{}),/invalid puppy book/);
    assert.deepEqual(db.counts(),[0,0]);
  }
});
test('a later server edit or extra record is returned, not the stale outbound copy',async()=>{
  const db=database({bookData:book('existing')});
  db.setWatch({bookData:book('existing','new','concurrent')});
  const result=await core.commitBook(db,{},()=>({payload:book('existing','new')}),()=>{});
  assert.deepEqual(result.confirmed,book('existing','new','concurrent'));
});
test('saved config with an HTTPS URL and legacy snippets keep their URL intact',()=>{
  const conf={projectId:'demo',databaseURL:'https://demo.invalid/path'};
  assert.deepEqual(core.parseFirebaseConfig(JSON.stringify(conf)),conf);
  assert.deepEqual(core.parseFirebaseConfig("const firebaseConfig = {projectId:'demo', databaseURL: 'https://demo.invalid/path',};"),conf);
});
const jpeg='/9j/AA==',other='/9j/AQ==';
const tick=()=>new Promise(resolve=>setImmediate(resolve));
function photoDevice(data=new Map()){
  const storage={getItem:k=>data.get(k)||null,setItem:(k,v)=>data.set(k,v),removeItem:k=>data.delete(k)};
  let picture,notice;
  const ui=portraits.create({storage,display:x=>picture=x,status:x=>notice=x});
  ui.select('project:book');
  return {ui,data,picture:()=>picture,notice:()=>notice};
}
test('an offline thumbnail survives reopening; it is uploaded to its book, not to another signed-in book',async()=>{
  const a=photoDevice();a.ui.choose(jpeg);a.ui.stop();
  const b=photoDevice(a.data),db=database(null);
  assert.match(b.picture(),/\/9j\/AA==$/);
  b.ui.select('project:other');b.ui.connect(db,'other');await tick();
  assert.equal(db.data(),null);assert.equal(b.picture(),null);
  b.ui.select('project:book');b.ui.connect(db,'book');await tick();
  assert.equal(db.data().jpeg,jpeg);assert.match(b.notice(),/synced/);
  assert.ok(![...b.data.keys()].some(k=>k.endsWith(':pending')));b.ui.stop();
});
test('a disconnected write cannot clear a later photo choice',async()=>{
  const device=photoDevice(),db=database(null);
  let release,started;const busy=new Promise(r=>started=r),gate=new Promise(r=>release=r);
  const run=db.runTransaction;let delay=true;
  db.runTransaction=async(...args)=>{const confirmed=await run(...args);if(delay){delay=false;started();await gate;}return confirmed;};
  device.ui.connect(db,'book');device.ui.choose(jpeg);await busy;
  device.ui.choose(other);release();await tick();await tick();
  assert.equal(db.data().jpeg,other);assert.ok(device.picture().endsWith(other));device.ui.stop();
});
test('reject invalid/oversize photos without disturbing the current thumbnail',()=>{
  const a=photoDevice();a.ui.choose(jpeg);
  for(const bad of ['data:image/svg+xml,<svg>', '/9j/'+'A'.repeat(65536)])assert.throws(()=>a.ui.choose(bad));
  assert.ok(a.picture().endsWith(jpeg));a.ui.stop();
});
