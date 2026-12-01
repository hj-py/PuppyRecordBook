# Firebase Copy: November 10, 2026

## Google Sign-In Update

Web v114 and Windows v35 use Google sign-in for this same copied book. No new
database or replacement record set is created. See `GOOGLE-SIGNIN.md` for use,
free-only constraints, the desktop browser approval, account discovery and
security/testing limits. The private invitation remains a fallback for existing
devices and for initially joining another family Google account.

The separate app is hosted at https://puppy-record-book-hjpy.web.app in the
`puppy-record-book-hjpy` project, managed by the personal Google account.
The original GitHub Pages site and original `puprecordbook` Firebase project
are not redirected, deleted or rewritten. These are separate copies, not a
continuous bridge between databases.

## Free-Only Setup

The new project uses Spark, classic Firebase Hosting, anonymous Authentication
and one Standard Firestore database in `europe-west3` (Frankfurt). Billing is
disabled and no billing account is attached. No Cloud Functions, Cloud Run,
paid backup service or Cloud Storage bucket was provisioned. Free quotas can
pause hosting or sync; the app must still retain unsynced local changes.
See https://firebase.google.com/pricing and
https://firebase.google.com/docs/firestore/quotas for current limits.

## Connect Existing Devices Carefully

1. On every old phone/tablet with unique data, save a book backup first. Keep
   the old home-screen app and its local storage intact.
2. Open https://puppy-record-book-hjpy.web.app in Safari, choose Settings > App &
   Sync > Continue with Google and use the connected shared Google account.
   Google discovers the book; configuration and its internal identifier are
   automatic. The private legacy connection guide is no longer needed for
   normal setup and must never be published.
3. Verify the records before using Share > Add to Home Screen. The old site's
   app and local storage should remain intact until unique edits are accounted for.
4. If a home-screen install has separate storage, use its Google sign-in to
   discover the same book. No editable code/JSON fields remain in v113/v34.
5. If an old device has extra unsynced logs, first pull the new book, then
   restore that device's backup to merge the missing logs. Check for duplicates.
   Old active timers are not restored by the backup importer.
6. Use only the new copy for subsequent logging after verifying each device.
   Logs added later to the old project do not appear in the new one automatically.

The existing Windows launcher now prefers v35 and keeps the same app-data file
and protected Google session. Older builds and backups remain available; no
record database was reset. A fresh Windows install obtains the public project
configuration from Hosting and discovers the book after Google approval.

## Sync Changes

- Web v111 uses a foreground Firestore listener instead of waiting for the
  30-second poll. Cached events and unconfirmed write echoes cannot confirm a
  save. Incoming events are coalesced and serialized with existing transactions.
- Unchanged books are not redrawn. Hidden/closed pages detach their listener;
  reopening reconnects. Fallback reads and pending-write retries remain.
- Parallel SDK imports and shared initialization avoid duplicate logins; Auth
  restoration completes before anonymous sign-in. Configuration cache keys
  include the entire configuration, not only `projectId`.
- Windows negotiates gzip/deflate and checks revisions about every 10 seconds
  while visible, every 120 seconds while hidden. It is not a real-time Windows
  listener. A confirmed write's revision avoids an immediate redundant download.
- `bookData` is exempted from indexing in the new project: the app reads exact
  documents and never queries fields within the book.

The single-book document model, clock conflicts, iOS suspension, quota limits
and network failures remain constraints. This is not a promise of instantaneous
or failure-free sync. Keep independent book backups.

## Prototype Access Rules

An administrator creates a private, random invitation. Each authenticated
device joins its own UID-scoped membership using that invitation. Book access
requires that membership and a still-active invitation. Other devices cannot
read the book merely by signing in anonymously. Invitations and book lists
cannot be enumerated by clients, and clients cannot delete entire books or
change another UID's membership. Possession of the invitation grants read/write
family access; treat it as a password. Nested log validation is not exhaustive.

I've set up prototype Security Rules to keep the data in Firestore safe. They
are designed to be secure for invitation-scoped family sharing with UID-owned
memberships and no public book reads. However, you should review and verify
them before broadly sharing your app. If you'd like, I can help you harden these
rules.

## Deployment

`node tools/stage-firebase.cjs` copies only the 18 allowlisted web assets into
`firebase-public`. Do not deploy the workspace root: it contains native builds,
tests and other files that should not be public. Deploy only to the explicit
new project; never run the new rules against the original project.

```powershell
npx -y firebase-tools@latest deploy --only hosting,firestore:rules,firestore:indexes,auth --project puppy-record-book-hjpy
```

Private migration snapshots, connection files and the local thumbnail are not
part of the hosted assets. The connection guide also explains how to transfer
phone-only data. Diagnostic copy tools refuse to overwrite an existing
destination book on creation, verify read-back and leave the old project intact.

## Verification

`node --test tests/sync.test.cjs` and the Windows `--self-test` mode use synthetic
fixtures. `tests/firebase-smoke.cjs` additionally uses two isolated browser
contexts and a temporary synthetic book in the new project to test real SDK
push, incoming updates, cross-device walk start/stop and reload persistence.
It never inserts test logs into the copied puppy book. Run only with an explicit
`PUPPY_TEST_URL` and configured Playwright module path. This is not a physical
iPhone/iPad test.
