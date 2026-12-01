const fs = require('node:fs');
const path = require('node:path');
const root = path.resolve(__dirname, '..');
const files = ['index.html', 'app.js', 'styles.css', 'sync-core.js', 'record-editing.js', 'profile-photo.js', 'sw.js',
  'quick-widget.html', 'quick-widget.js', 'quick-widget.css', 'manifest.json', 'icon.svg', 'apple-touch-icon-v34.png',
  'firebase-client.js','google-account-ui.js','pairing-crypto.js','desktop-signin.html','desktop-signin.js','google-g.png'];
if (require.main === module) {
  const out = path.join(root, 'firebase-public');
  fs.mkdirSync(out, { recursive: true });
  for (const file of fs.readdirSync(out)) if (!files.includes(file)) throw Error(`Unexpected public file: ${file}`);
  for (const file of files) fs.copyFileSync(path.join(root, file), path.join(out, file));
  console.log(`Staged ${files.length} public app assets. No local books, backups or credentials included.`);
}

module.exports = files;
