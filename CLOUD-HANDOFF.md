# Puppy Record Book: Cloud Handoff

Source snapshot: December 1, 2026. This is the current development copy,
including the compact Quick Log layout, shared profile thumbnail, Windows
widget source, and Mac setup guide. The web service worker is v115.

## Continue on another computer

1. Sign in to Codex on the Mac with the same ChatGPT account and workspace.
2. For a one-time transfer, start a Codex task with **Work in > Cloud >
   Default environment**. Attach the source ZIP or give Codex its private
   Drive link if Drive is connected. Ask Codex to unpack it in that task's
   workspace and follow this file. Keep using that same task to retain its edits.
3. For a reusable environment, put the unpacked source into a **private**
   GitHub repository. In **Settings > Codex Cloud > Environments > Create
   environment**, select that repository. Use Node 22 or later, include HTTP
   preview port **3000**, and review and publish the environment. The deploy
   target and database are not needed to configure a development environment.

Do not use the historical public GitHub Pages repository as the current
checkout unless you have explicitly reconciled it with this snapshot.

## Preview and verify

From the source folder:

```sh
node --version
npm test
npm start
```

No npm dependencies are needed for these commands. On a Mac, open
http://localhost:3000/ in a browser. In Codex Cloud, open the HTTP preview for
port 3000. Use the same preview for `/quick-widget.html`. Set `PORT` to an
available port if 3000 is taken; for a loopback-only Mac preview use
`HOST=127.0.0.1 npm start`. Stop with Ctrl+C.

Preview logs go to the preview browser's own storage, not Leo's live book.
Use dummy records. The preview server does not serve Firebase configuration
or permit connections to the live database. For multi-device sync changes,
use the Firebase emulators with a `demo-` project per the existing tests.

`npm run stage` creates the allowlisted Firebase Hosting output when needed.
It does not publish. Production is **puppy-record-book-hjpy.web.app** and was
not changed during this handoff. Deploys require separate approval and Firebase
administrator access; never put tokens, passwords or book invitations in Git.
See `FIREBASE-HOSTING.md` and `GOOGLE-SIGNIN.md` for context.

## What stays on the old machine

The ZIP contains source, artwork and synthetic tests, not the database,
backups, production photos, credentials, or Windows binaries. To *use* the
live book on the Mac, open the live site and sign in with the same Google
account as before. Wait for a recent record to appear before logging.
Unsynced entries still need to sync from the device where they were logged.

Windows Quick Log remains a Windows build, tested on Windows. The browser
Quick Log works on Mac. The iOS/watchOS folder is Swift source; it requires
Xcode on a Mac to build and is not the deployed web app.
