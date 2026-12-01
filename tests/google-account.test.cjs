const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
const core=require('../sync-core.js');
test('mobile sign-in uses redirect while normal Windows browsers use a popup',()=>{
  const context=vm.createContext({});vm.runInContext(fs.readFileSync(path.join(__dirname,'../firebase-client.js'),'utf8'),context);
  const choose=context.PuppyFirebase.prefersRedirect;
  assert.equal(choose({userAgent:'Mozilla iPhone'}),true);
  assert.equal(choose({userAgent:'Mozilla Android'}),true);
  assert.equal(choose({userAgent:'Mozilla Macintosh',platform:'MacIntel',maxTouchPoints:5}),true);
  assert.equal(choose({userAgent:'Mozilla Windows NT',platform:'Win32',maxTouchPoints:0}),false);
});
async function fixture({found='a'.repeat(32),code='a'.repeat(32),signInError=null,working=false}={}){
  const state={profile:{name:'Existing puppy',weightKg:24.6},records:{'2026-11-10':[{id:'keep',type:'pee'}]},bookmarks:{'2026-11-10':{bookmarked:true,note:'Keep this note'}},activeSessions:{walk:{id:'keep-timer'}},_pendingSync:'keep-unsynced',sync:{code,firebaseConfig:'fixture-config'}};
  const storage=new Map();
  const context=vm.createContext({PuppySync:core,localStorage:{getItem:key=>storage.get(key)??null,setItem:(key,value)=>storage.set(key,value),removeItem:key=>storage.delete(key)}});
  vm.runInContext(fs.readFileSync(path.join(__dirname,'../google-account-ui.js'),'utf8'),context);
  const node=()=>({hidden:false,disabled:false,textContent:'',listeners:{},addEventListener(name,fn){this.listeners[name]=fn;}});
  const button=node(),signOutButton=node(),label=node(),messages=[];
  let joins=0,signIns=0;
  const services={projectId:'fixture',auth:{currentUser:{uid:'anonymous',isAnonymous:true}},google(){return !!this.auth.currentUser&&!this.auth.currentUser.isAnonymous;},discoverBook:async()=>found,joinBook:async()=>joins++,onAccount(callback){queueMicrotask(callback);},async signInGoogle(){signIns++;if(signInError)throw signInError;this.auth.currentUser={uid:'google',isAnonymous:false,email:'fixture@example.test'};},async signOut(){this.auth.currentUser=null;}};
  const ui=context.PuppyGoogleUI.attach({button,signOutButton,label,load:async()=>services,sync:()=>state.sync,saveCode:value=>state.sync.code=value,serialize:core.serialQueue(),working:()=>working,pause(){},resume(){},report:text=>messages.push(text)});
  await ui.prepare();await new Promise(setImmediate);
  return {ui,state,services,button,signOutButton,label,messages,storage,signIns:()=>signIns,joins:()=>joins};
}
test('Google sign-in retains logs, bookmarks, weight, running timers and unsynced markers',async()=>{
  const f=await fixture(),before=structuredClone(f.state);
  await f.button.listeners.click();
  assert.deepEqual(f.state,before);assert.equal(f.joins(),1);assert.equal(f.ui.paused,false);assert.equal(f.label.textContent,'fixture@example.test');
});
test('a fresh Google device discovers its existing book without replacing local data',async()=>{
  const f=await fixture({code:''}),before=structuredClone(f.state.records);
  await f.button.listeners.click();
  assert.equal(f.state.sync.code,'a'.repeat(32));assert.deepEqual(f.state.records,before);assert.equal(f.state._pendingSync,'keep-unsynced');
});
test('Google account linked to another book cannot redirect or upload this device data',async()=>{
  const f=await fixture({found:'b'.repeat(32)}),before=structuredClone(f.state);
  await f.button.listeners.click();
  assert.deepEqual(f.state,before);assert.equal(f.joins(),0);assert.equal(f.ui.paused,true);assert.match(f.messages.at(-1),/another puppy book/);
});
test('cancelled Google popup leaves the invitation connection and pending data intact',async()=>{
  const error=Object.assign(Error('cancelled'),{code:'auth/popup-closed-by-user'});
  const f=await fixture({signInError:error}),before=structuredClone(f.state);
  await f.button.listeners.click();assert.deepEqual(f.state,before);assert.equal(f.ui.paused,false);assert.equal(f.ui.busy,false);
});
test('Google sign-out pauses sync but never clears the local puppy book',async()=>{
  const f=await fixture();await f.button.listeners.click();const before=structuredClone(f.state);
  await f.signOutButton.listeners.click();assert.deepEqual(f.state,before);assert.equal(f.ui.paused,true);assert.equal(f.services.auth.currentUser,null);
});
test('a pending in-flight sync is not interrupted to change accounts',async()=>{
  const f=await fixture({working:true});await f.button.listeners.click();assert.equal(f.signIns(),0);assert.equal(f.state._pendingSync,'keep-unsynced');assert.match(f.messages.at(-1),/Sync is finishing/);
});
test('a family invitation can be applied after signing in to a previously unlinked Google account',async()=>{
  const f=await fixture({code:'',found:''});await f.button.listeners.click();assert.equal(f.ui.paused,true);
  f.state.sync.code='a'.repeat(32);await f.ui.prepare();await new Promise(setImmediate);
  assert.equal(f.ui.paused,false);assert.equal(f.joins(),1);assert.equal(f.state.records['2026-11-10'][0].id,'keep');
});
