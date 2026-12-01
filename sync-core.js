(function (root) {
  "use strict";
  const clone = (value) => JSON.parse(JSON.stringify(value));
  const time = (value) => Date.parse(value || "") || 0;
  function stable(value) {
    if (Array.isArray(value)) return `[${value.map(stable).join(",")}]`;
    if (value && typeof value === "object") return `{${Object.keys(value).sort().map(key => `${JSON.stringify(key)}:${stable(value[key])}`).join(",")}}`;
    return JSON.stringify(value);
  }
  function latest(a, b) {
    if (!a) return b;
    if (!b) return a;
    const difference = time(a.updatedAt) - time(b.updatedAt);
    return difference ? (difference > 0 ? a : b) : (stable(a) >= stable(b) ? a : b);
  }
  const pack = values => values.map(value => { const text = String(value ?? ""); return `${text.length}:${text}`; }).join("");
  const recordFields = new Set(["id", "updatedAt", "type", "time", "amount", "note", "startTime", "endTime", "durationMinutes", "reminderMinutes", "foodKind", "snackName", "foodComponents", "snackCountsAsFood", "accident", "abnormalPoop", "_date"]);
  // UTF-16 lengths and the field order are shared with the Windows client.
  function recordKey(date, record) {
    const parts = Array.isArray(record.foodComponents) ? record.foodComponents : [];
    return pack([date, record.type, record.time, record.amount, record.note, record.startTime, record.endTime,
      Number(record.durationMinutes) || 0, Number(record.reminderMinutes ?? 60), record.foodKind, record.snackName,
      parts.length, ...parts.flatMap(part => [part.name, part.amount]), record.snackCountsAsFood ? "1" : "0",
      record.accident ? "1" : "0", record.abnormalPoop ? "1" : "0"]);
  }
  const extraRecordFields = record => Object.fromEntries(Object.entries(record).filter(([key]) => !recordFields.has(key)));
  function recordWinner(a, b) {
    if (!a) return b;
    const difference = time(a.updatedAt) - time(b.updatedAt);
    if (difference) return difference > 0 ? a : b;
    const keyA = recordKey(a._date, a), keyB = recordKey(b._date, b);
    return keyA === keyB ? (stable(extraRecordFields(a)) >= stable(extraRecordFields(b)) ? a : b) : (keyA >= keyB ? a : b);
  }
  function mergeRecords(local = {}, remote = {}, deletedIds = []) {
    const deleted = new Set(deletedIds);
    const byId = new Map();
    for (const records of [remote, local]) {
      for (const [date, entries] of Object.entries(records)) {
        for (const record of entries) {
          // Legacy imports without IDs receive the same identity on every merge.
          const id = record.id || `legacy-${date}-${stable(record)}`;
          if (deleted.has(id)) continue;
          const candidate = { ...record, id, _date: date };
          byId.set(id, recordWinner(byId.get(id), candidate));
        }
      }
    }
    const result = {};
    for (const { _date, ...record } of byId.values()) (result[_date] ||= []).push(record);
    for (const entries of Object.values(result)) entries.sort((a, b) => (a.time || "").localeCompare(b.time || "") || a.id.localeCompare(b.id));
    return result;
  }
  function compactRecords(records) {
    return Object.fromEntries(Object.entries(records).filter(([, entries]) => entries.length).map(([day, entries]) =>
      [day, entries.map(record => Object.fromEntries(Object.entries(record).filter(([key, value]) =>
        value !== "" && value != null && value !== false && !(Array.isArray(value) && !value.length) &&
        !(key === "reminderMinutes" && record.type !== "vaccine" && Number(value) === 60))))]));
  }
  function remoteData(payload) {
    if (typeof payload === "string") payload = JSON.parse(payload);
    const data = payload?.data || payload;
    if (!data || typeof data !== "object" || Array.isArray(data) || !data.records || typeof data.records !== "object" || Array.isArray(data.records) ||
      Object.values(data.records).some(entries => !Array.isArray(entries) || entries.some(record => !record || typeof record !== "object" || Array.isArray(record)))) {
      throw new Error("Firebase returned an invalid puppy book. Nothing was replaced; keep a backup and check the connected book.");
    }
    return data;
  }
  function parseFirebaseConfig(value) {
    const text = value.trim();
    try { return JSON.parse(text); } catch { /* Older installs also stored Firebase's configuration snippet. */ }
    const object = text.slice(text.indexOf("{"), text.lastIndexOf("}") + 1)
      .replace(/"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\/\/[^\n\r]*|\/\*[\s\S]*?\*\//g,
        token => token.startsWith("/") ? "" : token.startsWith("'") ? JSON.stringify(token.slice(1, -1)) : token)
      .replace(/([{,]\s*)([A-Za-z0-9_]+)\s*:/g, '$1"$2":').replace(/,\s*([}\]])/g, "$1");
    return JSON.parse(object);
  }
  function getFirebaseErrorMessage(error) {
    if (error?.code === "permission-denied" || error?.code === "unauthenticated")
      return "Access was not confirmed. Check the Google account in Settings.";
    if (error?.code === "resource-exhausted") return "The Firebase usage limit was reached.";
    if (error?.code === "unavailable" || error?.message?.includes("Failed to fetch")) return "Firebase is temporarily unreachable.";
    return error?.message || "Firebase could not be reached.";
  }
  function serialQueue() {
    let tail = Promise.resolve();
    return (work) => {
      const next = tail.then(work);
      tail = next.catch(() => {});
      return next;
    };
  }
  function readWithTimeout(operation, milliseconds = 15000) {
    let timer;
    return new Promise((resolve, reject) => {
      timer = setTimeout(() => reject(new Error("Firebase read timed out. Local data is kept; try again when the connection is available.")), milliseconds);
      Promise.resolve(operation).then(resolve, reject);
    }).finally(() => clearTimeout(timer));
  }
  function cachedServices(load) {
    const pending = new Map();
    return config => {
      const key = stable(config);
      if (!pending.has(key)) {
        const promise = Promise.resolve().then(() => load(config));
        pending.set(key, promise);
        promise.catch(() => { if (pending.get(key) === promise) pending.delete(key); });
      }
      return pending.get(key);
    };
  }
  function liveReader({ subscribe, serialize, apply, onError }) {
    let closed = false, ready = false, latestSnapshot = null, draining = false;
    let firstApplied = false;
    const waiters = new Set();
    const settle = value => { for (const done of [...waiters]) done(value); };
    let unsubscribe = () => {};
    const close = () => { closed = true; ready = false; latestSnapshot = null; settle(false); unsubscribe(); };
    const fail = error => { if (!closed) { close(); onError(error); } };
    const drain = () => {
      if (closed || draining || !latestSnapshot) return;
      draining = true;
      serialize(async () => {
        while (!closed && latestSnapshot) {
          const snapshot = latestSnapshot;
          latestSnapshot = null;
          await apply(snapshot);
          if (!closed && ready) { firstApplied = true; settle(true); }
        }
      }).catch(fail).finally(() => { draining = false; drain(); });
    };
    try {
      unsubscribe = subscribe(snapshot => {
        // Cached events and local write echoes are not Firebase confirmation.
        if (closed) return;
        if (snapshot.metadata?.fromCache) { ready = false; firstApplied = false; return; }
        if (snapshot.metadata?.hasPendingWrites) return;
        ready = true;
        latestSnapshot = snapshot;
        drain();
      }, fail);
      if (closed) unsubscribe();
    } catch (error) { fail(error); }
    function whenReady(milliseconds = 1800) {
      if (closed || firstApplied) return Promise.resolve(!closed && firstApplied);
      return new Promise(resolve => {
        const done = value => { clearTimeout(timer); waiters.delete(done); resolve(value); };
        const timer = setTimeout(() => done(false), milliseconds);
        waiters.add(done);
      });
    }
    return { close, healthy: () => ready && !closed, closed: () => closed, whenReady };
  }
  function guardTarget(current, expected) {
    if (current?.code !== expected.code || current?.firebaseConfig !== expected.firebaseConfig)
      throw new Error("Sync settings changed during the request. Nothing from the previous book was applied; retry with the current settings.");
  }
  function isStorageAcknowledgement(local, incoming, previous) {
    if (!local._pendingSync || incoming._pendingSync || previous?._pendingSync !== local._pendingSync) return false;
    for (const book of [incoming, previous]) {
      if (book?.sync?.code !== local.sync?.code || book?.sync?.firebaseConfig !== local.sync?.firebaseConfig) return false;
    }
    return fingerprint(mergeBook(local, incoming)) === fingerprint(incoming);
  }
  function capacityWarning(payload) {
    const bytes = new TextEncoder().encode(JSON.stringify(payload)).length;
    return bytes >= 600 * 1024
      ? `Shared book is large (about ${Math.round(bytes / 1024)} KiB as a JSON estimate, not an exact Firestore measurement). The limit is 1 MiB per document. Keep a backup; larger books will need to be split.`
      : "";
  }
  function sharedSettings(settings = {}) {
    const { lastNotificationKey, ...shared } = settings;
    return shared;
  }
  function fingerprint(book) {
    const result = {};
    for (const key of ["profile", "owner", "school", "schoolSchedule", "foodTimes", "foodSettings", "vaccination", "bookmarks"]) result[key] = book[key] || {};
    result.settings = sharedSettings(book.settings);
    result.records = Object.entries(book.records || {}).flatMap(([date, entries]) => entries.map(record =>
      pack([record.id, time(record.updatedAt), recordKey(date, record), stable(extraRecordFields(record))]))).sort();
    result.activeSessions = Object.entries(book.activeSessions || {}).map(([type, session]) =>
      pack([type, session.id, time(session.start), time(session.updatedAt)])).sort();
    result.deletedRecordIds = [...new Set(book.deletedRecordIds || [])].sort();
    result.stoppedSessionIds = [...new Set(book.stoppedSessionIds || [])].sort();
    return stable(result);
  }
  function mergeBook(local, remote, firstPull = false) {
    const merged = { ...remote, ...local, _pendingSync: local._pendingSync };
    for (const key of ["profile", "owner", "school", "schoolSchedule", "foodTimes", "foodSettings", "vaccination", "settings"]) {
      const a = local[key] || {}, b = remote[key];
      merged[key] = b && ((firstPull && !time(a.updatedAt)) || time(b.updatedAt) > time(a.updatedAt)) ? clone(b) : clone(a);
    }
    merged.settings.lastNotificationKey = local.settings?.lastNotificationKey || "";
    const a = local.foodSettings || {}, b = remote.foodSettings || {};
    const snacks = (firstPull && !time(a.snacksUpdatedAt)) || time(b.snacksUpdatedAt) > time(a.snacksUpdatedAt) ? b : a;
    for (const key of ["snacks", "snackAmounts", "snacksUpdatedAt"]) if (snacks[key] !== undefined) merged.foodSettings[key] = clone(snacks[key]);
    merged.deletedRecordIds = [...new Set([...(local.deletedRecordIds || []), ...(remote.deletedRecordIds || [])])];
    merged.stoppedSessionIds = [...new Set([...(local.stoppedSessionIds || []), ...(remote.stoppedSessionIds || [])])];
    merged.records = mergeRecords(local.records, remote.records, merged.deletedRecordIds);
    merged.activeSessions = {};
    for (const sessions of [remote.activeSessions || {}, local.activeSessions || {}]) {
      for (const [type, session] of Object.entries(sessions)) {
        if (!merged.stoppedSessionIds.includes(session.id)) merged.activeSessions[type] = latest(merged.activeSessions[type], session);
      }
    }
    merged.bookmarks = {};
    for (const bookmarks of [remote.bookmarks || {}, local.bookmarks || {}]) {
      for (const [date, value] of Object.entries(bookmarks)) {
        const bookmark = typeof value === "boolean" ? { bookmarked: value, note: "", updatedAt: "" } : value;
        merged.bookmarks[date] = latest(merged.bookmarks[date], bookmark);
      }
    }
    return merged;
  }
  function assertRecordsPresent(expectedPayload, remotePayload) {
    const expected = remoteData(expectedPayload), remote = remoteData(remotePayload);
    const deleted = new Set(remote.deletedRecordIds || []);
    const records = new Map(Object.entries(remote.records).flatMap(([date, entries]) => entries.map(record => [record.id, { date, record }])));
    for (const [date, entries] of Object.entries(expected.records)) for (const record of entries) {
      const match = records.get(record.id), actual = match?.record;
      if (!deleted.has(record.id) && (!actual || time(actual.updatedAt) < time(record.updatedAt) ||
          (time(actual.updatedAt) === time(record.updatedAt) && (recordKey(match.date, actual) !== recordKey(date, record) ||
            stable(extraRecordFields(actual)) !== stable(extraRecordFields(record)))))) {
        const reason = !actual ? "a record is missing" : time(actual.updatedAt) < time(record.updatedAt) ? "a record is older" : "a record differs";
        throw new Error(`Firebase has not confirmed all records (${reason}).`);
      }
    }
    for (const id of expected.deletedRecordIds || []) if (!deleted.has(id)) throw new Error("Firebase has not confirmed a deletion.");
    const stopped = new Set(remote.stoppedSessionIds || []);
    for (const id of expected.stoppedSessionIds || []) if (!stopped.has(id)) throw new Error("Firebase has not confirmed a timer stop.");
    for (const [type, session] of Object.entries(expected.activeSessions || {})) {
      const actual = remote.activeSessions?.[type];
      if (!stopped.has(session.id) && (!actual || actual.id !== session.id || time(actual.updatedAt) < time(session.updatedAt))) throw new Error("Firebase has not confirmed a timer start.");
    }
    const contains = (value, wanted) => {
      if (Array.isArray(wanted)) return Array.isArray(value) && stable(value) === stable(wanted);
      if (wanted && typeof wanted === "object") return value && typeof value === "object" && !Array.isArray(value) &&
        Object.keys(wanted).every(key => Object.prototype.hasOwnProperty.call(value, key) && contains(value[key], wanted[key]));
      return value === wanted;
    };
    const confirmVersioned = (wanted, actual, label, version = "updatedAt") => {
      if (!wanted) return;
      if (!actual || time(actual[version]) < time(wanted[version]) ||
        (time(actual[version]) === time(wanted[version]) && !contains(actual, wanted)))
        throw new Error(`Firebase has not confirmed ${label}. Changes remain pending.`);
    };
    for (const key of ["profile", "owner", "school", "schoolSchedule", "foodTimes", "vaccination", "settings"]) {
      confirmVersioned(key === "settings" ? sharedSettings(expected[key]) : expected[key], key === "settings" ? sharedSettings(remote[key]) : remote[key], key);
    }
    if (expected.foodSettings) {
      const { snacks, snackAmounts, snacksUpdatedAt, ...wanted } = expected.foodSettings;
      const { snacks: actualSnacks, snackAmounts: actualAmounts, snacksUpdatedAt: actualSnackTime, ...actual } = remote.foodSettings || {};
      confirmVersioned(wanted, actual, "food settings");
      const wantedSnacks = Object.fromEntries(Object.entries({ snacks, snackAmounts, snacksUpdatedAt }).filter(([, value]) => value !== undefined));
      const actualSnackSettings = Object.fromEntries(Object.entries({ snacks: actualSnacks, snackAmounts: actualAmounts, snacksUpdatedAt: actualSnackTime }).filter(([, value]) => value !== undefined));
      if (Object.keys(wantedSnacks).length) confirmVersioned(wantedSnacks, actualSnackSettings, "snack settings", "snacksUpdatedAt");
    }
    const bookmark = value => typeof value === "boolean" ? { bookmarked: value, note: "", updatedAt: "" } : value;
    for (const [date, value] of Object.entries(expected.bookmarks || {})) {
      confirmVersioned(bookmark(value), bookmark(remote.bookmarks?.[date]), `bookmark ${date}`);
    }
  }
  async function commitBook(services, ref, prepare, guard) {
    let attempt;
    await services.runTransaction(services.db, async transaction => {
      const snapshot = await transaction.get(ref);
      guard();
      const exists = snapshot.exists(), previous = exists ? snapshot.data().bookData : null;
      attempt = prepare(previous, exists ? remoteData(previous) : null);
      if (!attempt) return;
      if (previous?.storageFormat === "compact-v1") {
        // A retry after a lost receipt must not write the same large book again.
        try { assertRecordsPresent(attempt.payload, previous); attempt.confirmed = previous; return; }
        catch { /* The merged book contains changes the server hasn't confirmed. */ }
      }
      transaction.set(ref, { bookData: attempt.payload, updatedAt: new Date().toISOString() });
    });
    guard();
    if (!attempt || attempt.confirmed) return attempt;
    const verify = snapshot => {
      if (!snapshot.exists() || snapshot.metadata?.fromCache || snapshot.metadata?.hasPendingWrites)
        throw new Error("No committed puppy book was returned.");
      const received = snapshot.data().bookData;
      assertRecordsPresent(attempt.payload, received);
      return received;
    };
    const snapshot = await readWithTimeout(services.getDoc(ref));
    guard();
    try { attempt.confirmed = verify(snapshot); }
    catch (error) {
      if (!services.getCommittedDoc) throw error;
      // getDocFromServer uses the watch stream; it can lag a completed transaction.
      const fresh = await readWithTimeout(services.getCommittedDoc(ref));
      guard();
      attempt.confirmed = verify(fresh);
    }
    return attempt;
  }
  const api = { clone, stable, latest, pack, recordKey, sharedSettings, fingerprint, compactRecords, commitBook, mergeRecords, mergeBook, remoteData, parseFirebaseConfig, getFirebaseErrorMessage, serialQueue, readWithTimeout, cachedServices, liveReader, guardTarget, isStorageAcknowledgement, capacityWarning, assertRecordsPresent };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.PuppySync = api;
})(globalThis);
