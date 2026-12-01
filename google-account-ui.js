(function (root) {
  "use strict";
  function attach({ button, signOutButton, label, load, sync, saveCode, serialize, working, pause, resume, report }) {
    let services = null, preparing = null, busy = false, paused = false, observed = null, loadFailed = false;
    const display = () => {
      const user = services?.auth.currentUser;
      const signedIn = Boolean(services?.google());
      label.textContent = signedIn ? user.email : paused ? "Signed out" : "Not signed in";
      button.disabled = busy || Boolean(preparing) || (!services && !loadFailed);
      button.hidden = signedIn;
      signOutButton.hidden = !signedIn;
      signOutButton.disabled = busy || Boolean(preparing);
    };
    const connect = () => serialize(async () => {
      const target = { ...sync() };
      const found = await services.discoverBook();
      PuppySync.guardTarget(sync(), target);
      if (found && target.code && found !== target.code) throw new Error("This Google account is linked to another puppy book. Your current book and local records were not changed.");
      const code = target.code || found;
      if (!code) throw new Error("This Google account is not connected to a puppy book. Use your family's connected Google account; your local records are kept.");
      await services.joinBook(code);
      PuppySync.guardTarget(sync(), target);
      if (!target.code) saveCode(code);
    });
    async function prepare() {
      if (preparing) return preparing;
      preparing = (async () => {
        const next = await load();
        if (!next) return;
        loadFailed = false;
        services = next;
        paused = localStorage.getItem(`puppy-google-signed-out-${services.projectId}`) === "1" && !services.auth.currentUser;
        if (observed !== services) {
          observed = services;
          services.onAccount(() => {
            display();
            if (!busy && services.google()) {
              busy = true; pause(); display();
              connect().then(() => { paused = false; }).catch(error => { paused = true; report(error.message); }).finally(() => { busy = false; display(); resume(); });
            }
          });
        } else if (!busy && services.google()) {
          busy = true; pause(); display();
          connect().then(() => {paused=false;}).catch(error => {paused=true;report(error.message);}).finally(() => {busy=false;display();resume();});
        }
        display();
        if (services.redirectError) report(services.redirectError.message);
      })().catch(error => { loadFailed = true; report(error.message); }).finally(() => { preparing = null; display(); });
      return preparing;
    }
    button.addEventListener("click", async () => {
      if (busy) return;
      if (working()) { report("Sync is finishing. Please try Google sign-in again in a moment."); return; }
      if (!services) { await prepare(); report(services ? "Google sign-in is ready. Press Continue with Google." : "The app service is unavailable. Your records are kept; reconnect when online."); return; }
      busy = true; pause(); display();
      try {
        await services.signInGoogle();
        if (services.google()) { await connect(); paused = false; report(`Signed in as ${services.auth.currentUser.email}. Your existing book is kept.`); }
      } catch (error) {
        paused = Boolean(services.google()) || !services.auth.currentUser;
        if (!services.auth.currentUser) localStorage.setItem(`puppy-google-signed-out-${services.projectId}`, "1");
        report(error.code === "auth/popup-closed-by-user" ? "Google sign-in cancelled. Your data and existing connection were kept." : error.message);
      } finally { busy = false; display(); resume(); }
    });
    signOutButton.addEventListener("click", async () => {
      if (busy || working()) { report("Sync is finishing. Please try signing out again in a moment."); return; }
      busy = true; pause(); display();
      try { await services.signOut(); paused = true; report("Signed out. Your local records are kept; cloud sync is paused."); }
      catch (error) { report(error.message); }
      finally { busy = false; display(); resume(); }
    });
    button.disabled = true;
    prepare();
    return { prepare, get busy() { return busy; }, get paused() { return paused; } };
  }
  root.PuppyGoogleUI = { attach };
})(globalThis);
