(function (root) {
  "use strict";
  const prefix = "data:image/jpeg;base64,";
  const maxChars = 65536; // 48 KiB of JPEG data, independent of the book document.
  const validJpeg = value => typeof value === "string" && value.length <= maxChars && value.length % 4 === 0 &&
    /^\/9j\/[A-Za-z0-9+/]*={0,2}$/.test(value);
  const valid = photo => photo && (photo.jpeg === "" || validJpeg(photo.jpeg)) && /^[a-f0-9]{32}$/.test(photo.id) &&
    Number.isSafeInteger(photo.changedAt) && photo.changedAt > 0;
  const newer = (a, b) => !b || a.changedAt > b.changedAt || (a.changedAt === b.changedAt && a.id > b.id);

  async function fromFile(file) {
    const image = new Image(), url = URL.createObjectURL(file);
    try {
      await new Promise((resolve, reject) => {
        image.onload = resolve;
        image.onerror = () => reject(new Error("Couldn't open this photo. Choose a JPEG or PNG."));
        image.src = url;
      });
      const canvas = document.createElement("canvas");
      for (const edge of [360, 288, 216, 144]) {
        const scale = Math.min(1, edge / Math.max(image.naturalWidth, image.naturalHeight));
        canvas.width = Math.max(1, Math.round(image.naturalWidth * scale));
        canvas.height = Math.max(1, Math.round(image.naturalHeight * scale));
        const ctx = canvas.getContext("2d");
        ctx.fillStyle = "#fff"; ctx.fillRect(0, 0, canvas.width, canvas.height);
        ctx.drawImage(image, 0, 0, canvas.width, canvas.height);
        const url = canvas.toDataURL("image/jpeg", 0.76);
        if (url.startsWith(prefix) && validJpeg(url.slice(prefix.length))) return url.slice(prefix.length);
      }
      throw new Error("Couldn't make a small thumbnail. Your previous photo was kept.");
    } finally { URL.revokeObjectURL(url); }
  }

  function create({storage, display, status}) {
    let key = "", link = null;
    const read = slot => {
      const json = storage.getItem(key + slot);
      if (!json) return null;
      const photo = JSON.parse(json);
      if (!valid(photo)) throw new Error("The saved profile photo could not be read.");
      return photo;
    };
    const write = (slot, photo) => storage.setItem(key + slot, JSON.stringify(photo));
    // null falls back to an old device-only image; an explicit removal must not.
    const draw = () => { const photo = read("pending") || read("saved"); display(photo ? (photo.jpeg ? prefix + photo.jpeg : "") : null); };
    function stop() {
      if (link) { clearTimeout(link.timer); link.unsub?.(); link = null; }
    }
    function select(scope) {
      const next = "puppy-profile-photo-v1:" + scope + ":";
      if (key === next) return;
      stop(); key = next;
      try { draw(); status(read("pending") ? "Profile photo saved on this device." : ""); }
      catch { status("The profile photo could not be read on this device."); }
    }
    function receive(photo) {
      if (!valid(photo)) throw new Error("Invalid shared thumbnail.");
      const saved = read("saved");
      if (newer(photo, saved)) write("saved", photo);
    }
    function retry(conn, message) {
      if (conn !== link) return;
      status(message);
      if (conn.timer) return;
      conn.timer = setTimeout(() => { conn.timer = null; listen(conn); flush(); }, conn.delay);
      conn.delay = Math.min(60000, conn.delay * 2);
    }
    function listen(conn) {
      if (conn.unsub || conn !== link) return;
      conn.unsub = conn.services.onSnapshot(conn.ref, {includeMetadataChanges:true}, snapshot => {
        if (conn !== link || snapshot.metadata?.fromCache || snapshot.metadata?.hasPendingWrites) return;
        try {
          if (snapshot.exists()) receive(snapshot.data());
          draw();
          if (read("pending")) flush();
          else status(snapshot.exists() ? "Profile photo synced." : "");
        } catch { status("Could not save the shared thumbnail on this device. Your records are unaffected."); }
      }, () => { conn.unsub = null; retry(conn, "Photo sync unavailable. Retrying separately from your records."); });
    }
    async function flush() {
      const conn = link;
      if (!conn || conn.busy || conn.timer) return;
      conn.busy = true;
      try {
        const pending = read("pending");
        if (!pending) return;
        const confirmed = await conn.services.runTransaction(conn.services.db, async tx => {
          const snap = await tx.get(conn.ref);
          if (link !== conn || read("pending")?.id !== pending.id) return null;
          const previous = snap.exists() ? snap.data() : null;
          if (previous && !valid(previous)) throw new Error("Invalid shared thumbnail.");
          if (previous && !newer(pending, previous)) return previous;
          tx.set(conn.ref, pending);
          return pending;
        });
        if (link !== conn || !confirmed) return;
        receive(confirmed);
        if (read("pending")?.id === pending.id) storage.removeItem(key + "pending");
        conn.delay = 5000;
        draw(); status(confirmed.id === pending.id ? "Profile photo synced." : "A newer shared profile photo was kept.");
      } catch {
        retry(conn, "Profile photo pending. Retrying automatically; your records sync separately.");
      } finally {
        conn.busy = false;
        if (link === conn && !conn.timer) {
          try { if (read("pending")) queueMicrotask(flush); }
          catch { status("The pending thumbnail could not be read. Your records are unaffected."); }
        }
      }
    }
    function connect(services, code) {
      if (link?.services === services && link.code === code) return;
      stop();
      link = {services, code, ref: services.doc(services.db, "puppy_books", code, "profile_assets", "main"), delay:5000};
      listen(link); flush();
    }
    function save(jpeg) {
      const changedAt = Math.max(Date.now(), (read("saved")?.changedAt || 0) + 1, (read("pending")?.changedAt || 0) + 1);
      write("pending", {id: crypto.randomUUID().replaceAll("-", ""), changedAt, jpeg});
      draw(); status("Profile photo saved on this device."); flush();
    }
    function choose(jpeg) {
      if (!validJpeg(jpeg)) throw new Error("Please choose a smaller photo.");
      save(jpeg);
    }
    function stored(event) {
      if (!key || !event.key?.startsWith(key)) return;
      try { draw(); flush(); } catch { status("The profile photo could not be read."); }
    }
    return {select, connect, stop, choose, remove: () => save(""), stored, draw};
  }
  const api = {create, fromFile, validJpeg};
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.PuppyPhoto = api;
})(globalThis);
