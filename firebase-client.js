(function (root) {
  "use strict";
  const sdkVersion = "10.12.5";
  let modules;
  function prefersRedirect(device = navigator) {
    return /Android|iPhone|iPad|iPod/.test(device.userAgent || "") ||
      (device.platform === "MacIntel" && device.maxTouchPoints > 1) || device.standalone === true;
  }
  async function create(config, prefix = "puppy-record-book", { guest = true, emulators = null } = {}) {
    modules ||= Promise.all(["app", "auth", "firestore"].map(name => import(`https://www.gstatic.com/firebasejs/${sdkVersion}/firebase-${name}.js`)));
    const [apps, accounts, store] = await modules;
    const options = { ...config };
    const ownHosts = [`${config.projectId}.web.app`, `${config.projectId}.firebaseapp.com`];
    if (ownHosts.includes(location.hostname)) options.authDomain = location.hostname;
    const name = `${prefix}-${config.projectId}`;
    const previous = apps.getApps().find(app => app.name.startsWith(name) && PuppySync.stable(app.options) === PuppySync.stable(options));
    const app = previous || apps.initializeApp(options, `${name}-${apps.getApps().length}`);
    const auth = accounts.getAuth(app), db = store.getFirestore(app);
    if (emulators) {
      if (!config.projectId.startsWith("demo-") || !["127.0.0.1", "localhost"].includes(location.hostname)) throw new Error("Emulator connections require a local demo project.");
      accounts.connectAuthEmulator(auth, emulators.auth, {disableWarnings:true});
      store.connectFirestoreEmulator(db, "127.0.0.1", emulators.firestore);
    }
    const pausedKey = `puppy-google-signed-out-${config.projectId}`;
    await auth.authStateReady();
    let redirectError = null;
    try { await accounts.getRedirectResult(auth); } catch (error) { redirectError = error; }
    if (guest && !auth.currentUser && localStorage.getItem(pausedKey) !== "1") await accounts.signInAnonymously(auth);
    const joins = PuppySync.cachedServices(async ({ code, uid }) => {
      if (!code || !/^[a-zA-Z0-9_-]{20,100}$/.test(code)) throw new Error("Enter the private invitation code for this book.");
      const ref = store.doc(db, "book_memberships", uid);
      const previous = await PuppySync.readWithTimeout(store.getDocFromServer(ref));
      if (previous.exists() && previous.data().bookCode !== code) throw new Error("This Google account is linked to another book. Your local records were kept; use the account for this book.");
      if (!previous.exists()) await store.setDoc(ref, { bookCode: code });
    });
    const google = () => auth.currentUser && !auth.currentUser.isAnonymous && auth.currentUser.providerData.some(item => item.providerId === "google.com");
    async function joinBook(code) {
      if (!auth.currentUser) throw new Error("Signed out. Records remain on this device; sign in to sync.");
      return joins({ code, uid: auth.currentUser.uid });
    }
    async function discoverBook() {
      if (!auth.currentUser) return "";
      const membership = await PuppySync.readWithTimeout(store.getDocFromServer(store.doc(db, "book_memberships", auth.currentUser.uid)));
      if (membership.exists()) return membership.data().bookCode || "";
      if (!google() || !auth.currentUser.emailVerified || !auth.currentUser.email) return "";
      const grant = await PuppySync.readWithTimeout(store.getDocFromServer(store.doc(db, "google_book_access", auth.currentUser.email.toLowerCase())));
      return grant.exists() ? grant.data().bookCode || "" : "";
    }
    function signInGoogle() {
      const provider = new accounts.GoogleAuthProvider();
      provider.setCustomParameters({ prompt: "select_account" });
      localStorage.removeItem(pausedKey);
      if (prefersRedirect()) return accounts.signInWithRedirect(auth, provider);
      return accounts.signInWithPopup(auth, provider).catch(async error => {
        if (error.code === "auth/popup-blocked" || error.code === "auth/operation-not-supported-in-this-environment") {
          return accounts.signInWithRedirect(auth, provider);
        }
        throw error;
      });
    }
    async function signOut() {
      localStorage.setItem(pausedKey, "1");
      await accounts.signOut(auth);
    }
    return { projectId: config.projectId, db, auth, store, google, joinBook, discoverBook, signInGoogle, signOut, redirectError,
      onAccount: callback => accounts.onAuthStateChanged(auth, callback),
      doc: store.doc, getDoc: store.getDocFromServer, getCommittedDoc: ref => store.runTransaction(db, tx => tx.get(ref)),
      runTransaction: store.runTransaction, onSnapshot: store.onSnapshot };
  }
  root.PuppyFirebase = { create, prefersRedirect };
})(globalThis);
