import AppKit
import Darwin
import WebKit

final class PortfolioApp: NSObject, NSApplicationDelegate, WKNavigationDelegate, WKUIDelegate, WKDownloadDelegate {
    private var window: NSWindow!
    private var web: WKWebView!
    private var backend: Process?
    private var output: Pipe?
    private var originalURL: URL?
    private var timeout: DispatchWorkItem?
    private var lockFD: Int32 = -1
    private var closing = false
    private var failureShown = false
    private var name: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleDisplayName") as? String ?? "Portfolio" }

    func applicationDidFinishLaunching(_ notification: Notification) {
        makeMenu()
        let config = WKWebViewConfiguration()
        // Local backends do not store state in cookies. Discard WebKit session data on quit.
        config.websiteDataStore = .nonPersistent()
        web = WKWebView(frame: .zero, configuration: config)
        web.navigationDelegate = self
        web.uiDelegate = self
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1260, height: 830),
                          styleMask: [.titled, .closable, .miniaturizable, .resizable],
                          backing: .buffered, defer: false)
        window.title = "\(name) wird gestartet …"
        window.minSize = NSSize(width: 720, height: 500)
        window.contentView = web
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        do {
            try claimInstance()
            try startBackend()
        } catch {
            fail(error.localizedDescription)
        }
    }

    private func claimInstance() throws {
        let support = try FileManager.default.url(for: .applicationSupportDirectory, in: .userDomainMask,
                                                  appropriateFor: nil, create: true)
        let dir = support.appendingPathComponent("PortfolioLauncher", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let path = dir.appendingPathComponent((Bundle.main.bundleIdentifier ?? "portfolio") + ".lock").path
        let fd = open(path, O_CREAT | O_RDWR | O_CLOEXEC, mode_t(S_IRUSR | S_IWUSR))
        guard fd >= 0 else { throw issue("Sitzung konnte nicht reserviert werden.") }
        guard flock(fd, LOCK_EX | LOCK_NB) == 0 else {
            close(fd)
            throw issue("Eine andere Kopie dieser App läuft bereits. Öffne das vorhandene Fenster.")
        }
        lockFD = fd
    }

    private func startBackend() throws {
        guard let executable = Bundle.main.object(forInfoDictionaryKey: "PortfolioBackendExecutable") as? String,
              let resources = Bundle.main.resourceURL else { throw issue("App-Bundle ist unvollständig.") }
        let directory = resources.appendingPathComponent("backend", isDirectory: true)
        let proc = Process()
        let stream = Pipe()
        output = stream
        backend = proc
        proc.currentDirectoryURL = directory
        proc.executableURL = directory.appendingPathComponent(executable)
        // Kestrel chooses a free, loopback-only port atomically; parse its startup line.
        proc.arguments = ["--urls", "http://127.0.0.1:0"]
        // Finder and terminal launches should behave the same. Don't import arbitrary ASP.NET/.NET overrides.
        var env = ProcessInfo.processInfo.environment.filter {
            $0.key == "HOME" || $0.key == "TMPDIR" || $0.key == "LANG" || $0.key.hasPrefix("LC_")
        }
        env["ASPNETCORE_ENVIRONMENT"] = "Production"
        env["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information"
        proc.environment = env
        proc.standardOutput = stream
        proc.standardError = stream
        stream.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let data = handle.availableData
            if data.isEmpty {
                handle.readabilityHandler = nil
            } else {
                DispatchQueue.main.async { self?.inspect(data) }
            }
        }
        proc.terminationHandler = { [weak self] process in
            let code = process.terminationStatus
            DispatchQueue.main.async {
                guard let self, !self.closing else { return }
                self.fail("Der lokale App-Prozess wurde beendet (Code \(code)).")
            }
        }
        try proc.run()
        let timer = DispatchWorkItem { [weak self] in self?.fail("Der lokale App-Prozess hat nicht rechtzeitig geantwortet.") }
        timeout = timer
        DispatchQueue.main.asyncAfter(deadline: .now() + 15, execute: timer)
    }

    private var startupBytes = Data()
    private func inspect(_ data: Data) {
        guard originalURL == nil, !failureShown else { return }
        startupBytes.append(data)
        let text = String(decoding: startupBytes, as: UTF8.self)
        let prefix = "Now listening on: "
        // Drop the unterminated tail, which may contain a partial port.
        for line in text.split(separator: "\n", omittingEmptySubsequences: false).dropLast() {
            let trimmed = String(line).trimmingCharacters(in: .whitespacesAndNewlines)
            guard trimmed.hasPrefix(prefix),
                  let url = URL(string: String(trimmed.dropFirst(prefix.count))),
                  url.scheme == "http", url.host == "127.0.0.1", let port = url.port, port > 0 else { continue }
            timeout?.cancel()
            startupBytes.removeAll()
            originalURL = url
            window.title = name
            web.load(URLRequest(url: url))
            return
        }
        if startupBytes.count > 16_384 { startupBytes = Data(startupBytes.suffix(4_096)) }
    }

    private func issue(_ text: String) -> NSError {
        NSError(domain: "PortfolioLauncher", code: 1, userInfo: [NSLocalizedDescriptionKey: text])
    }
    private func fail(_ message: String) {
        guard !failureShown else { return }
        failureShown = true
        timeout?.cancel()
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "\(name) konnte nicht geöffnet werden"
        alert.informativeText = message
        alert.addButton(withTitle: "Beenden")
        alert.beginSheetModal(for: window) { _ in NSApp.terminate(nil) }
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
    func applicationWillTerminate(_ notification: Notification) {
        closing = true
        timeout?.cancel()
        if let backend, backend.isRunning {
            backend.terminate()
            // Bound shutdown time even if a backend no longer responds.
            for _ in 0..<20 {
                if !backend.isRunning { break }
                Thread.sleep(forTimeInterval: 0.025)
            }
            if backend.isRunning { kill(backend.processIdentifier, SIGKILL) }
            backend.waitUntilExit()
        }
        output?.fileHandleForReading.readabilityHandler = nil
        if lockFD >= 0 { close(lockFD) }
    }

    private func makeMenu() {
        let bar = NSMenu()
        NSApp.mainMenu = bar
        let app = NSMenuItem()
        bar.addItem(app)
        app.submenu = NSMenu()
        app.submenu?.addItem(withTitle: "\(name) beenden", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        let edit = NSMenuItem()
        bar.addItem(edit)
        let menu = NSMenu(title: "Bearbeiten")
        edit.submenu = menu
        for (title, action, key) in [
            ("Rückgängig", NSSelectorFromString("undo:"), "z"), ("Ausschneiden", NSSelectorFromString("cut:"), "x"),
            ("Kopieren", NSSelectorFromString("copy:"), "c"), ("Einfügen", NSSelectorFromString("paste:"), "v"),
            ("Alles auswählen", NSSelectorFromString("selectAll:"), "a")
        ] { menu.addItem(withTitle: title, action: action, keyEquivalent: key) }
    }

    private func sameOrigin(_ url: URL) -> Bool {
        guard let originalURL else { return false }
        return url.scheme == originalURL.scheme && url.host == originalURL.host && url.port == originalURL.port
    }
    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard let url = navigationAction.request.url else { decisionHandler(.cancel); return }
        if sameOrigin(url) {
            // Same-origin target=_blank links stay within this window.
            if navigationAction.targetFrame == nil {
                decisionHandler(.cancel)
                webView.load(navigationAction.request)
            } else { decisionHandler(.allow) }
        } else {
            decisionHandler(.cancel)
            // User-clicked offer links can explicitly open in the user's default browser.
            if navigationAction.navigationType == .linkActivated, ["http", "https"].contains(url.scheme ?? "") {
                NSWorkspace.shared.open(url)
            }
        }
    }
    func webView(_ webView: WKWebView, decidePolicyFor navigationResponse: WKNavigationResponse,
                 decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        let headers = (navigationResponse.response as? HTTPURLResponse)?.value(forHTTPHeaderField: "Content-Disposition")
        guard let url = navigationResponse.response.url, sameOrigin(url) else { decisionHandler(.cancel); return }
        if headers?.lowercased().contains("attachment") == true { decisionHandler(.download) }
        else { decisionHandler(.allow) }
    }
    func webView(_ webView: WKWebView, navigationResponse: WKNavigationResponse, didBecome download: WKDownload) {
        download.delegate = self
    }
    func download(_ download: WKDownload, decideDestinationUsing response: URLResponse, suggestedFilename: String,
                  completionHandler: @escaping (URL?) -> Void) {
        let save = NSSavePanel()
        save.nameFieldStringValue = URL(fileURLWithPath: suggestedFilename).lastPathComponent
        save.beginSheetModal(for: window) { result in completionHandler(result == .OK ? save.url : nil) }
    }
    func webView(_ webView: WKWebView, runOpenPanelWith parameters: WKOpenPanelParameters,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping ([URL]?) -> Void) {
        let open = NSOpenPanel()
        open.canChooseFiles = true
        open.canChooseDirectories = parameters.allowsDirectories
        open.allowsMultipleSelection = parameters.allowsMultipleSelection
        open.beginSheetModal(for: window) { result in completionHandler(result == .OK ? open.urls : nil) }
    }
    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping () -> Void) {
        let alert = NSAlert()
        alert.messageText = name
        alert.informativeText = message
        alert.addButton(withTitle: "OK")
        alert.beginSheetModal(for: window) { _ in completionHandler() }
    }
    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping (Bool) -> Void) {
        let alert = NSAlert()
        alert.messageText = name
        alert.informativeText = message
        alert.addButton(withTitle: "OK")
        alert.addButton(withTitle: "Abbrechen")
        alert.beginSheetModal(for: window) { result in completionHandler(result == .alertFirstButtonReturn) }
    }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        let ns = error as NSError
        if ns.domain != NSURLErrorDomain || ns.code != NSURLErrorCancelled { fail(error.localizedDescription) }
    }
}

let app = NSApplication.shared
let delegate = PortfolioApp()
app.delegate = delegate
app.setActivationPolicy(.regular)
app.run()
