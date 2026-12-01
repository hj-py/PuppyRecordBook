import AppKit
import WebKit

final class QuickLog: NSObject, NSApplicationDelegate, WKNavigationDelegate {
    private let origin = URL(string: "http://127.0.0.1:3000")!
    private let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
    private let webView = WKWebView(frame: .zero)
    private let panel = NSPanel(
        contentRect: NSRect(x: 0, y: 0, width: 360, height: 490),
        styleMask: [.titled, .closable, .resizable, .utilityWindow],
        backing: .buffered,
        defer: false
    )

    func applicationDidFinishLaunching(_ notification: Notification) {
        panel.title = "Puppy Quick Log · Local Preview"
        panel.isFloatingPanel = true
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.contentMinSize = NSSize(width: 320, height: 300)
        panel.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
        panel.contentView = webView
        panel.center()
        panel.setFrameAutosaveName("PuppyQuickLogPreview")
        webView.navigationDelegate = self

        statusItem.button?.image = NSImage(systemSymbolName: "pawprint.fill", accessibilityDescription: "Puppy Quick Log")
        statusItem.button?.toolTip = "Puppy Quick Log"
        let menu = NSMenu()
        for (title, action, key) in [
            ("Show Quick Log", #selector(showQuickLog), ""),
            ("Open Record Book", #selector(showBook), ""),
            ("Reload Quick Log", #selector(reloadQuickLog), "r"),
            ("Quit Puppy Quick Log", #selector(quit), "q")
        ] {
            let item = menu.addItem(withTitle: title, action: action, keyEquivalent: key)
            item.target = self
        }
        // Left-click opens the panel directly. Right-click opens the app menu.
        statusItem.button?.target = self
        statusItem.button?.action = #selector(statusClicked)
        statusItem.button?.sendAction(on: [.leftMouseUp, .rightMouseUp])
        statusMenu = menu
        showQuickLog()
    }

    private var statusMenu: NSMenu?

    @objc private func statusClicked() {
        if let event = NSApp.currentEvent, event.type == .rightMouseUp,
           let menu = statusMenu, let button = statusItem.button {
            NSMenu.popUpContextMenu(menu, with: event, for: button)
        } else if panel.isVisible && panel.isKeyWindow {
            panel.orderOut(nil)
        } else {
            showQuickLog()
        }
    }

    @objc private func showQuickLog() {
        if webView.url?.path != "/quick-widget.html" { loadQuickLog() }
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
    }

    @objc private func reloadQuickLog() {
        loadQuickLog()
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
    }

    private func loadQuickLog() {
        webView.load(URLRequest(url: origin.appendingPathComponent("quick-widget.html")))
    }

    @objc private func showBook() {
        webView.load(URLRequest(url: origin))
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
    }

    @objc private func quit() { NSApp.terminate(nil) }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        let url = action.request.url
        let isLocal = url?.scheme == origin.scheme && url?.host == origin.host && url?.port == origin.port
        decisionHandler(isLocal || url?.absoluteString == "about:blank" ? .allow : .cancel)
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!,
                 withError error: Error) {
        guard (error as NSError).code != NSURLErrorCancelled else { return }
        webView.loadHTMLString("""
            <!doctype html><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <body style="font: 16px -apple-system; margin: 24px; color-scheme: light dark">
            <h2>Quick Log preview is offline</h2>
            <p>Start the local server from the source folder with
            <code>HOST=127.0.0.1 npm start</code>, then right-click the paw
            and choose Reload Quick Log.</p>
            </body>
            """, baseURL: nil)
    }
}

let app = NSApplication.shared
let quickLog = QuickLog()
app.delegate = quickLog
app.setActivationPolicy(.accessory)
app.run()
