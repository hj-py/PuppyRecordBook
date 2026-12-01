# Puppy Quick Log for macOS

This local preview adds a paw to the macOS menu bar. Click it to show the
floating, resizable Quick Log panel. Right-click it to open the full local
Record Book, reload the panel, or quit. Both screens use the same local
storage inside the app. Preview entries are for testing and stay on this Mac.

Requires macOS 13 or later, Node.js 22 or later, and the Xcode Command Line
Tools. From the PuppyRecordBook source folder, start the local server:

```sh
HOST=127.0.0.1 npm start
```

Leave it running on port 3000. In a second terminal, build and open the app:

```sh
bash MacBook/QuickLog/build.sh
open "MacBook/QuickLog/build/Puppy Quick Log Preview.app"
```

Try a dummy entry and a walk timer, close and reopen the panel, and check
the entry from **Open Record Book** in the paw menu. The server serves the
existing isolated web preview. The app has no production sign-in or sync.
