const fs = require('node:fs');
const path = require('node:path');
const pairing = require('../pairing-crypto.js');
(async () => {
  const pair = await crypto.subtle.generateKey({name:'ECDH',namedCurve:'P-256'},true,['deriveBits']);
  const secret = crypto.getRandomValues(new Uint8Array(32));
  const request = {requesterUid:'fixture-windows-user',bookCode:'fixture-family-book-code',publicKey:pairing.encode(await crypto.subtle.exportKey('spki',pair.publicKey)),challengeHash:await pairing.secretHash(pairing.encode(secret)),expiresAt:'2099-01-01T00:00:00.000Z'};
  const id='0123456789abcdef0123456789abcdef', responder='fixture-google-user';
  const payload={projectId:'fixture-project',requestId:id,requesterUid:request.requesterUid,bookCode:request.bookCode,googleUid:responder,googleEmail:'fixture@example.test',idToken:'not-a-real-token',refreshToken:'not-a-real-refresh-token',proof:pairing.encode(secret),expiresAt:request.expiresAt};
  const reply=await pairing.encrypt(id,request,responder,payload);
  const wrongProofReply=await pairing.encrypt(id,request,responder,{...payload,proof:pairing.encode(crypto.getRandomValues(new Uint8Array(32)))});
  const unboundReply=await pairing.encrypt(id,{...request,bookCode:''},responder,payload);
  fs.writeFileSync(path.join(__dirname,'pairing-fixture.json'),JSON.stringify({syntheticOnly:true,id,responder,request,privateKey:pairing.encode(await crypto.subtle.exportKey('pkcs8',pair.privateKey)),reply,wrongProofReply,unboundReply,payload},null,2));
  console.log('Generated synthetic WebCrypto/native encryption fixture. No user credentials.');
})().catch(error=>{console.error(error.message);process.exitCode=1;});
