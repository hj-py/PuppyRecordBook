(function (root) {
  "use strict";
  const encode = value => btoa(String.fromCharCode(...new Uint8Array(value)));
  const decode = value => Uint8Array.from(atob(value), c => c.charCodeAt(0));
  const utf8 = value => new TextEncoder().encode(value);
  const protocol = "puppy-desktop-signin-v1";
  const aad = (id, request, responder) => utf8([protocol, id, request.challengeHash, request.requesterUid, responder, request.bookCode].join("\n"));
  async function encrypt(id, request, responderUid, payload) {
    const peer = await crypto.subtle.importKey("spki", decode(request.publicKey), { name: "ECDH", namedCurve: "P-256" }, false, []);
    const pair = await crypto.subtle.generateKey({ name: "ECDH", namedCurve: "P-256" }, true, ["deriveBits"]);
    const bits = await crypto.subtle.deriveBits({ name: "ECDH", public: peer }, pair.privateKey, 256);
    const hash = await crypto.subtle.digest("SHA-256", bits);
    const key = await crypto.subtle.importKey("raw", hash, "AES-GCM", false, ["encrypt"]);
    const iv = crypto.getRandomValues(new Uint8Array(12));
    const encrypted = await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: aad(id, request, responderUid), tagLength: 128 }, key, utf8(JSON.stringify(payload)));
    return { publicKey: encode(await crypto.subtle.exportKey("spki", pair.publicKey)), iv: encode(iv), ciphertext: encode(encrypted) };
  }
  async function secretHash(secret) { return encode(await crypto.subtle.digest("SHA-256", decode(secret))); }
  const api = { encode, decode, protocol, aad, encrypt, secretHash };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.PuppyPairing = api;
})(globalThis);
