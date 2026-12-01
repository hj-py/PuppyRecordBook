const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const project='demo-puppy-auth';
const base=`http://127.0.0.1:8089/v1/projects/${project}/databases/(default)/documents`;
const authBase='http://127.0.0.1:9099/identitytoolkit.googleapis.com/v1';
let checks=0;
const encode = value => value instanceof Date ? {timestampValue:value.toISOString()} : value===null ? {nullValue:null} :
  typeof value==='string'?{stringValue:value}:typeof value==='boolean'?{booleanValue:value}:Number.isSafeInteger(value)?{integerValue:String(value)}:typeof value==='number'?{doubleValue:value}:
  Array.isArray(value)?{arrayValue:{values:value.map(encode)}}:{mapValue:{fields:Object.fromEntries(Object.entries(value).map(([k,v])=>[k,encode(v)]))}};
async function request(relative,token,method='GET',value) {
  const response=await fetch(`${base}/${relative}`,{method,headers:{Authorization:`Bearer ${token}`,'Content-Type':'application/json'},body:value===undefined?undefined:JSON.stringify({fields:Object.fromEntries(Object.entries(value).map(([k,v])=>[k,encode(v)]))})});
  const data=await response.json();return {status:response.status,data};
}
async function expect(relative,token,method,value,status=200) {
  const result=await request(relative,token,method,value);assert.equal(result.status,status,`${method||'GET'} ${relative}: ${JSON.stringify(result.data.error||{})}`);checks++;return result.data;
}
async function account(email) {
  const payload=email?{requestUri:'http://127.0.0.1:5009',returnSecureToken:true,postBody:new URLSearchParams({providerId:'google.com',id_token:[Buffer.from('{"alg":"none"}').toString('base64url'),Buffer.from(JSON.stringify({iss:'https://accounts.google.com',aud:'fixture.apps.googleusercontent.com',sub:email,email,email_verified:true})).toString('base64url'),''].join('.')}).toString()}:{returnSecureToken:true};
  const response=await fetch(`${authBase}/accounts:${email?'signInWithIdp':'signUp'}?key=fixture-key`,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(payload)});
  const result=await response.json();assert.ok(response.ok,JSON.stringify(result.error));return result;
}
async function run() {
  assert.equal(process.env.GCLOUD_PROJECT || project,project,'This test must never use a production project');
  const code='a'.repeat(32), otherCode='b'.repeat(32);
  const guest=await account(), stranger=await account(), google=await account('family@example.test'), other=await account('stranger@example.test');
  await expect(`book_invitations/${code}`,'owner','PATCH',{createdAt:new Date().toISOString()});
  await expect(`google_book_access/family@example.test`,'owner','PATCH',{bookCode:code});
  await expect(`puppy_books/${code}`,'owner','PATCH',{bookData:{version:1,storageFormat:'compact-v1',data:{records:{},profile:{name:'Fixture puppy'}}},updatedAt:new Date().toISOString()});
  await expect(`puppy_books/${code}`,stranger.idToken,'GET',undefined,403);
  await expect('puppy_books',google.idToken,'GET',undefined,403);
  await expect('google_book_access/family@example.test',guest.idToken,'GET',undefined,403);
  await expect('google_book_access/family@example.test',other.idToken,'GET',undefined,403);
  await expect('google_book_access/family@example.test',google.idToken,'GET');
  await expect('google_book_access/family@example.test',google.idToken,'PATCH',{bookCode:otherCode},403);
  await expect(`book_memberships/${guest.localId}`,guest.idToken,'PATCH',{bookCode:code});
  await expect(`book_memberships/${stranger.localId}`,guest.idToken,'PATCH',{bookCode:code},403);
  await expect(`book_memberships/${stranger.localId}`,stranger.idToken,'PATCH',{bookCode:otherCode},403);
  await expect(`book_memberships/${guest.localId}`,guest.idToken,'PATCH',{bookCode:code,admin:true},403);
  await expect(`puppy_books/${code}`,guest.idToken,'GET');
  const id=crypto.randomBytes(16).toString('hex');
  const pairing={requesterUid:guest.localId,bookCode:code,publicKey:'A'.repeat(124),challengeHash:'B'.repeat(44),expiresAt:new Date(Date.now()+180000)};
  await expect(`desktop_signins/${id}`,guest.idToken,'PATCH',{...pairing,requesterUid:stranger.localId},403);
  await expect(`desktop_signins/${id}`,guest.idToken,'PATCH',pairing);
  await expect(`desktop_signins/${id}`,other.idToken,'GET',undefined,403);
  await expect(`desktop_signins/${id}`,google.idToken,'GET');
  await expect(`book_memberships/${google.localId}`,google.idToken,'PATCH',{bookCode:code});
  const portrait = `puppy_books/${code}/profile_assets`;
  const photo = {id:'1'.repeat(32),changedAt:Date.now(),jpeg:'/9j/AA=='};
  await expect(portrait+'/main',google.idToken,'PATCH',{...photo,jpeg:'not a JPEG'},403);
  await expect(portrait+'/main',google.idToken,'PATCH',photo);
  await expect(portrait+'/main',guest.idToken,'GET');
  await expect(portrait+'/main',google.idToken,'PATCH',{...photo,id:'2'.repeat(32)});
  await expect(portrait+'/main',stranger.idToken,'GET',undefined,403);
  await expect(portrait+'/main',other.idToken,'PATCH',photo,403);
  await expect(portrait+'/main',google.idToken,'PATCH',{...photo,jpeg:'/9j/'+'A'.repeat(65536)},403);
  await expect(portrait+'/main',google.idToken,'PATCH',{...photo,extra:true},403);
  await expect(portrait+'/other',google.idToken,'PATCH',photo,403);
  await expect(portrait,google.idToken,'GET',undefined,403);
  await expect(portrait+'/main',google.idToken,'DELETE',undefined,403);
  await expect(portrait+'/main',google.idToken,'PATCH',{...photo,jpeg:''});
  await expect(portrait+'/main','owner','DELETE');
  const response={...pairing,responderUid:google.localId,reply:{publicKey:'C'.repeat(124),iv:'D'.repeat(16),ciphertext:'E'.repeat(100)}};
  await expect(`desktop_signins/${id}`,google.idToken,'PATCH',{...response,bookCode:otherCode},403);
  await expect(`desktop_signins/${id}`,google.idToken,'PATCH',{...response,reply:{...response.reply,refreshToken:'never plaintext'}},403);
  await expect(`desktop_signins/${id}`,google.idToken,'PATCH',{...response,reply:{...response.reply,ciphertext:'E'.repeat(24001)}},403);
  await expect(`desktop_signins/${id}`,guest.idToken,'PATCH',{...response,responderUid:guest.localId},403);
  await expect(`desktop_signins/${id}`,google.idToken,'PATCH',response);
  await expect(`desktop_signins/${id}`,google.idToken,'PATCH',response,403);
  await expect(`desktop_signins/${id}`,guest.idToken,'GET');
  await expect(`desktop_signins/${id}`,google.idToken,'DELETE',undefined,403);
  await expect(`desktop_signins/${id}`,guest.idToken,'DELETE');
  await expect(`desktop_signins/${id}`,'owner','PATCH',{...pairing,expiresAt:new Date(Date.now()-1000)});
  await expect(`desktop_signins/${id}`,google.idToken,'GET',undefined,403);
  await expect(`desktop_signins/${id}`,google.idToken,'PATCH',{...response,expiresAt:new Date(Date.now()-1000)},403);
  const freshId=crypto.randomBytes(16).toString('hex');
  const freshPairing={...pairing,requesterUid:stranger.localId,bookCode:''};
  await expect(`desktop_signins/${freshId}`,stranger.idToken,'PATCH',freshPairing);
  await expect(`desktop_signins/${freshId}`,guest.idToken,'GET',undefined,403);
  await expect(`desktop_signins/${freshId}`,other.idToken,'GET',undefined,403);
  await expect(`puppy_books/${code}`,stranger.idToken,'GET',undefined,403);
  const grantOnly=await account('new-family@example.test');
  await expect('google_book_access/new-family@example.test','owner','PATCH',{bookCode:code});
  await expect(`desktop_signins/${freshId}`,grantOnly.idToken,'GET');
  await expect(`desktop_signins/${freshId}`,grantOnly.idToken,'PATCH',{...freshPairing,responderUid:grantOnly.localId,reply:response.reply},403);
  await expect('desktop_signins',stranger.idToken,'GET',undefined,403);
  await expect(`desktop_signins/${freshId}`,google.idToken,'GET');
  await expect(`desktop_signins/${freshId}`,google.idToken,'PATCH',{...freshPairing,responderUid:google.localId,reply:response.reply,bookCode:code},403);
  await expect(`desktop_signins/${freshId}`,stranger.idToken,'PATCH',{...freshPairing,responderUid:stranger.localId,reply:response.reply},403);
  await expect(`desktop_signins/${freshId}`,google.idToken,'PATCH',{...freshPairing,responderUid:google.localId,reply:response.reply});
  await expect(`desktop_signins/${freshId}`,google.idToken,'DELETE',undefined,403);
  await expect(`desktop_signins/${freshId}`,stranger.idToken,'DELETE');
  console.log(`Firebase Auth/Firestore emulator checks passed (${checks}). Synthetic project only.`);
}
run().then(()=>process.env.PUPPY_FULL_AUTH_TEST==='1'?require('./google-signin-browser.cjs').run():null).catch(error=>{console.error(error.message);process.exitCode=1;});
