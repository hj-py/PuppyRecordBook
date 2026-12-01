# Google Sign-In (Web v114 / Windows v35)

## November 11: Automatic Connection

The phone/iPad app, browser quick widget and Windows Settings no longer expose
an editable sync code or Firebase JSON. Hosting supplies the public Firebase
configuration automatically; a fresh Windows install fetches it from the app's
fixed HTTPS address. Google membership discovers the existing book identifier.
Current internal connections, Google sessions, local records and pending edits
are preserved, not cleared during this UI update.

The public SDK configuration is still required internally; Firebase documents
it as non-secret project identification. Hiding configuration is not an access
control. Existing private invitation memberships remain compatible so older
connected devices are not unexpectedly locked out. Removing their fields does
not revoke previous invitation access or erase copies stored on old devices.

A fresh Windows sign-in request can leave its book identifier empty. It grants
no book read/write access to the anonymous requester. Only a verified Google
account with an existing membership/grant can read it and approve; Windows
checks the encrypted proof, Firebase identity, returned book membership and
access before adopting that book. An already connected PC still pins the
expected book and rejects a different one. One-use, bounded payloads, ownership,
expiration and non-enumerable requests are enforced by the prototype rules.

New browser logs queue after 200ms and Windows quick logs after 250ms instead
of 900-1200ms. Windows revision checks run every six seconds while visible and
every two minutes when hidden, keeping the hidden polling quota unchanged.
Phone/browser reopening uses the first applied live server snapshot instead of
performing a full pull followed by a second live download; a timed fallback
retains direct server reads. An explicit pull-to-refresh still checks the server.
Write confirmation, conditional writes/transactions, pending markers, serial
merges and retry backoff have not been removed to achieve these timings.
Same-origin confirmation events acknowledge only the matching pending token
whose complete local content is present, never a newer edit. Cached-only
listener metadata clears health until a fresh server snapshot arrives. Firebase
authentication/configuration endpoints are excluded from offline service-worker
caching. An unconnected Windows book no longer gets a no-op disk save on each
retry tick, and a final exhausted write conflict has no unnecessary sleep.

The one-document storage model, clocks, network failures, iOS suspension and
Spark quotas remain limits. Faster polling still consumes reads, including
rule-dependent reads. Billing remains disabled; quota exhaustion can pause sync.

Sources: https://firebase.google.com/docs/projects/api-keys and
https://firebase.google.com/docs/firestore/pricing.

## Use The Existing Book

The Firebase project remains owned and managed by hyunjooyoon93@gmail.com.
The shared app sign-in account timmyandjoo@gmail.com has private access to the
same existing book. App sign-in and Firebase project ownership are separate;
changing the app account does not move or replace the record database.

Phone/iPad: open https://puppy-record-book-hjpy.web.app, go to Settings > App &
Sync, and choose Continue with Google. The shared Google account is privately mapped
to the existing book. Signing in does not create an empty replacement book or
require exporting records. A second device using that Google account discovers
the same UID membership automatically.

Windows: open Set > Continue with Google. Finish Google's sign-in in the normal
browser, compare the six-digit code with the widget's dialog, and approve
Connect Windows. Keep the widget open until it confirms the account. Cancelled,
expired or rejected sign-ins keep the current book and connection.
After approval the browser hides the sign-in commands and matching code. Its
success page can be closed; it is not a second app or a sign-in failure.

Other family Google accounts can join using the existing private invitation
once; subsequent devices using the same account remember that membership.
An account already connected to a different book is blocked instead of merging
the wrong books. There is no public list of books or account email addresses.

The previous invitation connection remains usable, including by older clients,
so enabling Google does not lock existing devices out. Google sign-out removes
the account session and pauses that client's cloud sync. Local records,
bookmarks, settings, timers and pending changes are not deleted. Signing back
in resumes the same merge and confirmation process.

## Free-Only Services

The existing Spark project and Frankfurt Standard database are unchanged.
Google Authentication, classic Hosting and Firestore stay within their free
quotas. No billing account, Cloud Functions, Cloud Run, SMS provider, paid TTL,
managed backup or storage service is added. Exceeding Spark quotas can pause
service; it does not provide unlimited usage. See
https://firebase.google.com/pricing for current limits.

## Account And Credential Safety

- Firebase's supported Google provider handles web sign-in. Passwords are never
  entered in the widget or read by this application. The production Hosting
  domain is used as `authDomain`, including its registered OAuth callback, for
  Safari-compatible redirect fallback.
- The application signs into the stable Google account and rechecks its book
  membership without clearing local data. It does not delete or merge Firebase
  Auth accounts. Mobile devices use Google's redirect flow rather than relying
  on an iPhone home-screen app's popup behavior.
- Account discovery reads an administrator-created grant for that verified
  Google email or the account's own UID membership. Grant documents cannot be
  written or enumerated by clients. Book data is not put in a public config.
- Windows uses the hosted Google sign-in page and a short-lived Firestore
  request. It does not need a paid backend or an embedded OAuth client secret.
  A random private browser-link proof must match the request, and approval is
  explicit. The proof and Firebase credentials travel inside an ECDH P-256 /
  SHA-256 / AES-256-GCM envelope bound to the request, UID, book and project.
  Firestore receives ciphertext, not plaintext refresh tokens.
- Windows verifies the returned Firebase token with the Auth service, checks
  its project, Google provider, UID, email and expiration, then verifies book
  membership before changing the active session. The refresh token is stored
  with Windows DPAPI CurrentUser protection in a separate private app-data
  file, never in the book, hosted assets or export files. Refresh-token rotation
  is persisted. Invalid Google sessions do not silently turn into anonymous
  logins.
- Windows deletes its temporary request after use/cancellation when online.
  Expired requests cannot be approved. A failed cleanup may leave expired
  encrypted metadata; no paid TTL service is used.
- Untouched phone settings are rebased onto incoming settings before saving,
  so fresh-device defaults cannot overwrite a book loaded during sign-in.
  Windows settings similarly save only fields edited in that dialog.

The access rules are a prototype. They preserve invitation-based family
sharing, which is bearer-code access rather than a complete owner/invitation
management system. Nested book validation is not exhaustive. A compromised
device/browser or someone holding the private invitation can access the book.
Review the design before broader distribution.

I've set up prototype Security Rules to keep the data in Firestore safe. They
are designed to be secure for verified-Google account discovery, UID-owned
memberships and expiring one-use encrypted desktop approvals. However, you
should review and verify them before broadly sharing your app. If you'd like,
I can help you harden these rules.

## Verification

- November 11, 2026: Windows v34 restored timmyandjoo@gmail.com from its protected
  session without another sign-in. Its settings contained no sync-code or JSON
  controls. Before/after private snapshots matched all 2,909 current records,
  profile, settings and bookmarks. Billing was disabled with no account attached.
- Current results: 81 web unit/regression tests, 62 native checks and 45 emulator
  rule checks passed. Full browser/native tests covered both an existing Windows
  connection and a fresh installation discovering its book through Google.
- The published v113 site passed live synthetic record, walk start/stop, browser
  widget cross-window confirmation and reload tests. Observed transfers were
  about 0.5 seconds. No synthetic records were added to the user's book.
- November 10, 2026: the user completed the real Windows Google approval for
  timmyandjoo@gmail.com; the installed v33 Settings window confirmed that email
  and the protected local session was present. The user also confirmed that
  the refreshed iPhone app loaded the book. No physical iPhone UI was automated.
- Read-only before/after snapshots contained 2,903 records on both Windows and
  Firebase. Native validation, merged-record digest and server-content receipt
  comparisons matched, including profile, settings and bookmarks. Independent
  private backups were retained; no test entries were added to the user's book.
- Live synthetic iPhone/iPad-sized browser tests transferred a record in about
  1.3 seconds, a walk start in 1.1 seconds and its stop in 0.9 seconds. Reload
  retained records. These timings are observations, not service guarantees.
- Web unit/regression tests: `node --test tests/sync.test.cjs tests/google-account.test.cjs`.
- Native regression tests: build v35, then run its DLL with `--self-test`.
- Firebase Auth/Firestore emulator: 45 access checks cover private lists,
  unauthorized reads, other-UID writes, extra membership fields, request UID
  hijacking, immutable request fields, oversized/plaintext reply fields,
  non-Google responses, duplicate approval, unauthorized deletion and expiry.
- The full demo-project browser test signs into a synthetic Google identity,
  retains the existing book, discovers it from a fresh device, checks that
  sign-out retains local data, and runs the compiled Windows pairing client
  against the emulator. The real browser encryption, token verification and
  protected-session restart are exercised together.
- Cryptographic fixtures include tampering, wrong responder, wrong project,
  expiry and a correctly encrypted reply with the wrong private-link proof.

Use only `demo-puppy-auth` for emulator tests. `GoogleEmulatorTest` rejects other
projects and routes requests only to loopback emulators. Physical iPhone/iPad
OAuth and a real user's Google consent remain user-performed steps; synthetic
tests are not a guarantee against all network, clock or platform problems.

On this Windows MSIX environment Java's Unix-domain socket loopback initially
failed. The emulator was run with a temporary JVM-only
`jdk.net.unixdomain.tmpdir` pointing to a deliberately nonexistent path so Java
uses its normal TCP fallback. No Windows security settings or persistent Java
environment settings were changed.
