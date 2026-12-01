const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const core = require('../sync-core.js');
const project = 'puppy-record-book-hjpy';
const home = process.env.USERPROFILE;
const dataDir = path.join(process.env.APPDATA, 'PuppyRecordBook');
const statePath = path.join(dataDir, 'native-widget-state.json');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
const save = (file, value) => fs.writeFileSync(file, JSON.stringify(value, null, 2), { flag: 'wx' });
const digest = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
function parseConfig(text) {
  const object = String(text).trim().replace(/^(?:(?:const|let|var)\s+)?firebaseConfig\s*=\s*/, '').replace(/;$/, '');
  try { return JSON.parse(object); }
  catch { return JSON.parse(object.replace(/([{,]\s*)([A-Za-z0-9_]+)\s*:/g, '$1"$2":').replace(/,\s*([}\]])/g, '$1')); }
}
const base = id => `https://firestore.googleapis.com/v1/projects/${id}/databases/(default)/documents`;
async function api(url, token, method = 'GET', body) {
  const response = await fetch(url, { method, headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body), signal: AbortSignal.timeout(30000) });
  const result = await response.json();
  if (!response.ok) throw Error(`Firebase ${method} failed (${response.status}): ${result.error?.message || 'Unknown error'}`);
  return result;
}
const adminToken = () => read(path.join(home, '.config/configstore/firebase-tools.json')).tokens.access_token;
async function anonymous(config) {
  const response = await fetch(`https://identitytoolkit.googleapis.com/v1/accounts:signUp?key=${encodeURIComponent(config.apiKey)}`,
    { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{"returnSecureToken":true}', signal: AbortSignal.timeout(20000) });
  const result = await response.json();
  if (!response.ok) throw Error(`Anonymous login failed (${response.status}): ${result.error?.message}`);
  return result;
}
function encode(value) {
  if (value === null || value === undefined) return { nullValue: null };
  if (typeof value === 'boolean') return { booleanValue: value };
  if (typeof value === 'number') return Number.isInteger(value) ? { integerValue: String(value) } : { doubleValue: value };
  if (typeof value === 'string') return { stringValue: value };
  if (Array.isArray(value)) return { arrayValue: { values: value.map(encode) } };
  return { mapValue: { fields: Object.fromEntries(Object.entries(value).map(([key, item]) => [key, encode(item)])) } };
}
function decode(value) {
  if (value.mapValue) return Object.fromEntries(Object.entries(value.mapValue.fields || {}).map(([key, item]) => [key, decode(item)]));
  if (value.arrayValue) return (value.arrayValue.values || []).map(decode);
  if ('integerValue' in value) return Number(value.integerValue);
  for (const key of ['stringValue', 'doubleValue', 'booleanValue', 'timestampValue', 'nullValue']) if (key in value) return value[key];
  throw Error('Unsupported Firebase value; copy stopped');
}
const fields = object => Object.fromEntries(Object.entries(object).map(([key, value]) => [key, encode(value)]));
async function main() {
  const [mode, folder] = process.argv.slice(2);
  if (mode === 'snapshot') {
    const directory = path.join(dataDir, `firebase-copy-${new Date().toISOString().replace(/[:.]/g, '-')}`);
    fs.mkdirSync(directory);
    const local = read(statePath);
    const config = parseConfig(local.sync.firebaseConfig);
    if (config.projectId === project) throw Error('Windows already uses the new project; refusing to snapshot it as the old source');
    fs.copyFileSync(statePath, path.join(directory, 'local-before.json'), fs.constants.COPYFILE_EXCL);
    const auth = await anonymous(config);
    const cloud = await api(`${base(config.projectId)}/puppy_books/${encodeURIComponent(local.sync.code)}`, auth.idToken);
    save(path.join(directory, 'cloud-before.json'), cloud);
    const remote = core.remoteData(decode(cloud.fields.bookData));
    save(path.join(directory, 'manifest.json'), { oldProject: config.projectId, localHash: digest(statePath), cloudRevision: cloud.updateTime });
    console.log(JSON.stringify({ privateBackupFolder: directory, cloudRecords: Object.values(remote.records).flat().length }));
    return;
  }
  if (!folder || !path.resolve(folder).startsWith(dataDir + path.sep)) throw Error('An explicit private backup directory is required');
  if (mode === 'upload') {
    const config = read(path.join(dataDir, 'firebase-copy-config-20261110.json'));
    if (config.projectId !== project) throw Error('Unexpected destination project');
    const payload = read(path.join(folder, 'merged-copy.json'));
    const code = crypto.randomUUID().replaceAll('-', '');
    payload.data.sync = { code, firebaseConfig: '', lastSync: '' };
    const token = adminToken();
    await api(`${base(project)}/book_invitations/${code}?currentDocument.exists=false`, token, 'PATCH', { fields: fields({ createdAt: new Date().toISOString() }) });
    await api(`${base(project)}/puppy_books/${code}?currentDocument.exists=false`, token, 'PATCH', { fields: fields({ bookData: payload, updatedAt: new Date().toISOString() }) });
    const stored = await api(`${base(project)}/puppy_books/${code}`, token);
    const actual = decode(stored.fields.bookData);
    core.assertRecordsPresent(payload, actual);
    if (core.fingerprint(payload.data) !== core.fingerprint(actual.data)) throw Error('Read-back comparison failed');
    save(path.join(folder, 'new-cloud-confirmed.json'), stored);
    const url = `https://${project}.web.app`;
    save(path.join(folder, 'connection.json'), { url, setupUrl: `${url}/#book-invitation=${code}`, code, firebaseConfig: config });
    console.log(JSON.stringify({ copiedAndVerifiedRecords: Object.values(actual.data.records).flat().length, privateConnectionFile: path.join(folder, 'connection.json') }));
    return;
  }
  if (mode === 'verify-access') {
    const connection = read(path.join(folder, 'connection.json'));
    const auth = await anonymous(connection.firebaseConfig);
    let denied = false;
    try { await api(`${base(project)}/puppy_books/${connection.code}`, auth.idToken); } catch (error) { denied = error.message.includes('(403)'); }
    if (!denied) throw Error('Uninvited identity unexpectedly read the book');
    await api(`${base(project)}/book_memberships/${auth.localId}`, auth.idToken, 'PATCH', { fields: fields({ bookCode: connection.code }) });
    const actual = await api(`${base(project)}/puppy_books/${connection.code}`, auth.idToken);
    core.assertRecordsPresent(decode(read(path.join(folder, 'new-cloud-confirmed.json')).fields.bookData), decode(actual.fields.bookData));
    console.log(JSON.stringify({ uninvitedReadDenied: true, invitedReadVerified: true }));
    return;
  }
  if (mode === 'catch-up') {
    const connection = read(path.join(folder, 'connection.json'));
    const old = read(path.join(folder, 'local-before.json'));
    const oldConfig = parseConfig(old.sync.firebaseConfig);
    const auth = await anonymous(oldConfig);
    const latestOld = await api(`${base(oldConfig.projectId)}/puppy_books/${encodeURIComponent(old.sync.code)}`, auth.idToken);
    const current = await api(`${base(project)}/puppy_books/${connection.code}`, adminToken());
    const checkpoint = Date.now();
    save(path.join(folder, `old-cloud-before-compare-${checkpoint}.json`), latestOld);
    save(path.join(folder, `new-cloud-before-compare-${checkpoint}.json`), current);
    const oldBook = core.remoteData(decode(latestOld.fields.bookData));
    const newPayload = decode(current.fields.bookData);
    const merged = core.mergeBook(newPayload.data, oldBook);
    merged.sync = newPayload.data.sync;
    merged.photos = [];
    merged.settings = core.sharedSettings(merged.settings);
    const payload = {version:1,storageFormat:'compact-v1',exportedAt:new Date().toISOString(),data:merged};
    core.assertRecordsPresent(decode(latestOld.fields.bookData), payload);
    core.assertRecordsPresent(newPayload, payload);
    const changed = core.fingerprint(merged) !== core.fingerprint(newPayload.data);
    if (changed) {
      save(path.join(folder, `old-cloud-catch-up-${Date.now()}.json`), latestOld);
      await api(`${base(project)}/puppy_books/${connection.code}?currentDocument.updateTime=${encodeURIComponent(current.updateTime)}`, adminToken(), 'PATCH',
        {fields:fields({bookData:payload,updatedAt:new Date().toISOString()})});
      const verified = await api(`${base(project)}/puppy_books/${connection.code}`, adminToken());
      core.assertRecordsPresent(payload,decode(verified.fields.bookData));
      save(path.join(folder, `new-cloud-after-catch-up-${checkpoint}.json`), verified);
    }
    console.log(JSON.stringify({oldCloudRecords:Object.values(oldBook.records).flat().length,newCloudRecords:Object.values(merged.records).flat().length,catchUpNeeded:changed}));
    return;
  }
  if (mode === 'switch-windows') {
    const manifest = read(path.join(folder, 'manifest.json'));
    if (digest(statePath) !== manifest.localHash) throw Error('Windows data changed after backup. Reconcile again before switching.');
    const connection = read(path.join(folder, 'connection.json'));
    const state = read(statePath);
    state.sync = { ...state.sync, code: connection.code, firebaseConfig: JSON.stringify(connection.firebaseConfig, null, 2), lastSync: '', pendingPush: false };
    const temporary = statePath + '.copy-switch.tmp';
    save(temporary, state);
    fs.renameSync(temporary, statePath);
    console.log('Windows connection switched. Existing local records and the old backup were retained.');
    return;
  }
  if (mode === 'guide') {
    const connection = read(path.join(folder, 'connection.json'));
    const setupUrl = `${connection.url}/#book-invitation=${connection.code}`;
    const escape = value => String(value).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
    fs.writeFileSync(path.join(folder, 'Connect Puppy Book.html'), `<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Connect Puppy Record Book</title><style>body{font:16px 'Noto Sans',Arial,sans-serif;max-width:680px;margin:32px auto;padding:0 20px;line-height:1.6;color:#25231f}a{color:#315d43}code{overflow-wrap:anywhere}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f5f5f5;padding:16px}</style><h1>Connect Puppy Record Book</h1><p>This is private. Share this connection only with people who should read and edit the puppy book.</p><p><a href="${escape(setupUrl)}">Open and connect the new Puppy Record Book</a></p><p>On iPhone/iPad, open the link in Safari, check the records, then Share &gt; Add to Home Screen. The private code is removed from the address after opening. The old home-screen app remains a separate copy.</p><h2>Before switching phones</h2><p>In the old app, save a book backup on every device, especially any device with unsynced records. Do not uninstall it or clear storage. The old and new databases do not sync with each other. If a backup contains extra logs, first connect and pull the new book, then restore that backup to merge its missing records. Check the result before logging only in the new app.</p><h2>Manual connection</h2><p>Website: <a href="${escape(connection.url)}">${escape(connection.url)}</a></p><p>Private invitation code: <code>${escape(connection.code)}</code></p><pre>${escape(JSON.stringify(connection.firebaseConfig,null,2))}</pre><p>Free Spark project, Frankfurt (Germany), no billing account. Free quotas can pause syncing; local saves and manual backups remain important.</p></html>`, {flag:'wx'});
    console.log('Private connection guide created. It is not included in the hosted website.');
    return;
  }
  throw Error('Unknown operation');
}
main().catch(error => { console.error(error.message); process.exitCode = 1; });
