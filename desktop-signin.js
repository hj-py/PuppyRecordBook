(async function () {
  "use strict";
  const message = document.querySelector("#authMessage"), account = document.querySelector("#accountEmail");
  const signIn = document.querySelector("#googleContinue"), approve = document.querySelector("#approveDesktop"), cancel = document.querySelector("#cancelDesktop");
  let parameters = new URLSearchParams(location.hash.slice(1));
  if (parameters.has("session")) sessionStorage.setItem("puppy-desktop-request", JSON.stringify(Object.fromEntries(parameters)));
  else parameters = new URLSearchParams(JSON.parse(sessionStorage.getItem("puppy-desktop-request") || "{}"));
  history.replaceState(null, "", location.pathname);
  const id = parameters.get("session"), secret = parameters.get("secret");
  let services, request, ref, connectedBook = "", cancelled = false;
  const fail = error => { message.textContent = error.message || "Sign-in could not be completed. Your records have not been changed."; approve.hidden = true; signIn.disabled = false; };
  async function loadRequest() {
    if (!services.google()) return;
    account.textContent = services.auth.currentUser.email;
    signIn.hidden = false;
    const snapshot = await PuppySync.readWithTimeout(services.getDoc(ref));
    if (!snapshot.exists()) throw new Error("This Windows request is no longer available. Start sign-in again from the widget.");
    request = snapshot.data();
    if (request.expiresAt.toMillis() <= Date.now() || request.reply) throw new Error("This Windows request expired or was already used. Start again from the widget.");
    if (await PuppyPairing.secretHash(secret) !== request.challengeHash) throw new Error("The request could not be verified. Nothing was sent to Windows.");
    const found = await services.discoverBook();
    if (found && request.bookCode && found !== request.bookCode) throw new Error("This Google account belongs to a different puppy book. Nothing was sent to Windows.");
    connectedBook = request.bookCode || found;
    if (!connectedBook) throw new Error("This Google account is not connected to a puppy book. Use your family's connected Google account.");
    await services.joinBook(connectedBook);
    document.querySelector("#verificationCode").textContent = (parseInt(id.slice(0, 8), 16) % 1000000).toString().padStart(6, "0");
    message.textContent = "Approve only if this code matches the sign-in window you opened in Puppy Quick Log.";
    approve.hidden = false;
  }
  cancel.addEventListener("click", () => { cancelled = true; sessionStorage.removeItem("puppy-desktop-request"); approve.hidden = true; signIn.hidden = true; message.textContent = "Cancelled. The Windows app keeps its current data and connection."; });
  signIn.addEventListener("click", async () => {
    signIn.disabled = true;
    try { await services.signInGoogle(); if (!cancelled) await loadRequest(); }
    catch (error) { fail(error); }
    finally { signIn.disabled = false; }
  });
  approve.addEventListener("click", async () => {
    if (cancelled) return;
    approve.disabled = true;
    try {
      if (!request || request.expiresAt.toMillis() <= Date.now()) throw new Error("This request expired. Start sign-in again from the widget.");
      const user = services.auth.currentUser;
      const idToken = await user.getIdToken(true);
      const payload = { projectId: services.projectId, requestId: id, requesterUid: request.requesterUid, bookCode: connectedBook,
        googleUid: user.uid, googleEmail: user.email, idToken, refreshToken: user.refreshToken, proof: secret, expiresAt: request.expiresAt.toDate().toISOString() };
      const reply = await PuppyPairing.encrypt(id, request, user.uid, payload);
      if (cancelled) return;
      await services.store.updateDoc(ref, { responderUid: user.uid, reply });
      sessionStorage.removeItem("puppy-desktop-request");
      approve.hidden = true; cancel.hidden = true; signIn.hidden = true;
      document.querySelector("#verificationCode").hidden = true;
      message.textContent = "Sign-in sent securely to Puppy Quick Log. You can close this tab.";
    } catch (error) { fail(error); }
    finally { approve.disabled = false; }
  });
  try {
    if (!/^[a-f0-9]{32}$/.test(id || "") || !/^[A-Za-z0-9+/]{43}=$/.test(secret || "")) throw new Error("Open Google sign-in from the Puppy Quick Log Windows app.");
    const response = await fetch("/__/firebase/init.json", { cache: "no-store" });
    if (!response.ok) throw new Error("Firebase configuration could not be loaded.");
    const config = await response.json(); config.bookAccess = "invitation-v1";
    services = await PuppyFirebase.create(config, "puppy-record-book", { guest: false });
    ref = services.doc(services.db, "desktop_signins", id);
    signIn.disabled = false;
    message.textContent = "Sign in to approve the Windows connection. Your puppy records stay in the existing book.";
    if (services.google()) await loadRequest();
  } catch (error) { fail(error); }
})();
