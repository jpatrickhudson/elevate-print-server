import AppKit
import Foundation

@main
@MainActor
struct ElevatePrintClient {
    static func main() {
        let application = NSApplication.shared
        application.setActivationPolicy(.accessory)
        let delegate = AppDelegate()
        application.delegate = delegate
        application.run()
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var window: NSWindow!
    private let apiURL = NSTextField(string: "https://elevate-print-server-test.elevatesocial.workers.dev")
    private let name = NSTextField()
    private let email = NSTextField()
    private let password = NSSecureTextField()
    private let setupCode = NSSecureTextField()
    private let status = NSTextField(wrappingLabelWithString: "Sign in to add the office printer.")
    private var token: String?
    private var ippGateway: IppGateway?
    private var statusItem: NSStatusItem?

    func applicationDidFinishLaunching(_ notification: Notification) {
        let content = NSView(frame: NSRect(x: 0, y: 0, width: 470, height: 350))
        window = NSWindow(contentRect: content.frame, styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = "Elevate Print Server"
        window.center()
        window.contentView = content
        name.placeholderString = "Name (for account setup)"
        email.placeholderString = "Email"
        password.placeholderString = "Password"
        setupCode.placeholderString = "Account setup code"

        let title = label("Elevate Print Server", size: 22, bold: true)
        let instructions = label("Sign in once, then choose the HP 5700 from any app’s normal print dialog.", size: 13)
        instructions.lineBreakMode = .byWordWrapping
        instructions.maximumNumberOfLines = 2
        status.maximumNumberOfLines = 3
        status.lineBreakMode = .byWordWrapping
        status.textColor = .secondaryLabelColor

        let loginButton = button("Sign in", action: #selector(signInTapped))
        let registerButton = button("Create account", action: #selector(registerTapped))
        let installButton = button("Add HP 5700 to this Mac", action: #selector(installTapped))
        installButton.isEnabled = false

        let stack = NSStackView(views: [title, instructions, apiURL, name, email, password, setupCode, row(loginButton, registerButton), installButton, status])
        stack.orientation = NSUserInterfaceLayoutOrientation.vertical
        stack.alignment = NSLayoutConstraint.Attribute.leading
        stack.spacing = 10
        stack.translatesAutoresizingMaskIntoConstraints = false
        for field in [apiURL, name, email, password, setupCode] {
            field.widthAnchor.constraint(equalToConstant: 430).isActive = true
            field.heightAnchor.constraint(equalToConstant: 28).isActive = true
        }
        installButton.widthAnchor.constraint(equalToConstant: 430).isActive = true
        status.widthAnchor.constraint(equalToConstant: 430).isActive = true
        content.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 20),
            stack.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -20),
            stack.topAnchor.constraint(equalTo: content.topAnchor, constant: 18),
        ])
        let startedInBackground = CommandLine.arguments.contains("--background")
        if !startedInBackground {
            window.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
        }
        installStatusItem()
        resumeSession()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    @objc private func signInTapped() {
        Task { await signIn() }
    }

    @objc private func registerTapped() {
        Task { await register() }
    }

    @objc private func installTapped() {
        installQueue()
    }

    private func signIn() async {
        do {
            let result: LoginResponse = try await request("/api/auth/login", body: ["email": email.stringValue, "password": password.stringValue])
            token = result.token
            saveSession()
            status.stringValue = "Signed in as \(result.user.name). Choose Add HP 5700 to finish setup."
            setInstallEnabled(true)
        } catch { status.stringValue = error.localizedDescription }
    }

    private func register() async {
        do {
            _ = try await request("/api/auth/register", body: ["email": email.stringValue, "name": name.stringValue, "password": password.stringValue, "setupCode": setupCode.stringValue]) as RegisterResponse
            setupCode.stringValue = ""
            status.stringValue = "Account created. Sign in to add the printer."
        } catch { status.stringValue = error.localizedDescription }
    }

    private func request<T: Decodable>(_ path: String, body: [String: String]) async throws -> T {
        guard let url = URL(string: apiURL.stringValue.trimmingCharacters(in: CharacterSet(charactersIn: "/")) + path) else { throw ClientError("Enter a valid Print Server address.") }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            let apiError = try? JSONDecoder().decode(APIError.self, from: data)
            throw ClientError(apiError?.error ?? "Could not sign in. Check the address and account details.")
        }
        return try JSONDecoder().decode(T.self, from: data)
    }

    private func installQueue() {
        guard token != nil, let resources = Bundle.main.resourceURL else { return }
        let script = resources.appendingPathComponent("install-printer.sh")
        let ppd = resources.appendingPathComponent("elevate-pdf.ppd").path
        guard FileManager.default.fileExists(atPath: script.path), FileManager.default.fileExists(atPath: ppd) else {
            status.stringValue = "The installer files are missing from this build."; return
        }
        saveSession()
        do { try startPrinterService() }
        catch { status.stringValue = "Could not start the local print queue: \(error.localizedDescription)"; return }
        let args = [script.path, ppd].map(shellQuote).joined(separator: " ")
        let applescript = "do shell script \(appleScriptQuote(args)) with administrator privileges"
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
        process.arguments = ["-e", applescript]
        do {
            try process.run(); process.waitUntilExit()
            if process.terminationStatus == 0 {
                installLoginItem()
                status.stringValue = "Printer added. Select HP Color LaserJet Enterprise 5700 in any app’s print dialog. Print Server will start automatically when you sign in."
            } else {
                status.stringValue = "Printer setup did not finish. Try again or ask your administrator."
            }
        } catch { status.stringValue = error.localizedDescription }
    }

    private func installLoginItem() {
        guard let executable = Bundle.main.executableURL?.path else { return }
        let folder = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/LaunchAgents", isDirectory: true)
        let destination = folder.appendingPathComponent("com.elevatesocial.printclient.plist")
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            let plist: [String: Any] = [
                "Label": "com.elevatesocial.printclient",
                "ProgramArguments": [executable, "--background"],
                "RunAtLoad": true,
                "LimitLoadToSessionType": "Aqua",
            ]
            let data = try PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0)
            try data.write(to: destination, options: .atomic)
        } catch {
            status.stringValue = "Printer added. Add Elevate Print Server to Login Items so printing stays available after restart."
        }
    }

    private func label(_ text: String, size: CGFloat, bold: Bool = false) -> NSTextField {
        let result = NSTextField(labelWithString: text)
        result.font = bold ? .boldSystemFont(ofSize: size) : .systemFont(ofSize: size)
        return result
    }

    private func button(_ title: String, action: Selector) -> NSButton {
        let result = NSButton(title: title, target: self, action: action)
        result.bezelStyle = .rounded
        return result
    }

    private func row(_ first: NSView, _ second: NSView) -> NSStackView {
        let result = NSStackView(views: [first, second])
        result.orientation = .horizontal
        result.spacing = 8
        return result
    }

    private func startPrinterService() throws {
        guard ippGateway == nil, let token else { return }
        let server = try IppGateway(apiURL: apiURL.stringValue, token: token) { [weak self] message in
            DispatchQueue.main.async { self?.status.stringValue = message }
        }
        server.start()
        ippGateway = server
    }

    private func saveSession() {
        guard let token else { return }
        let support = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Elevate Print Server", isDirectory: true)
        do {
            try FileManager.default.createDirectory(at: support, withIntermediateDirectories: true)
            let data = try JSONSerialization.data(withJSONObject: ["apiUrl": apiURL.stringValue.trimmingCharacters(in: CharacterSet(charactersIn: "/")), "token": token])
            let path = support.appendingPathComponent("client.json")
            try data.write(to: path, options: .atomic)
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: path.path)
        } catch { status.stringValue = "Could not save your sign-in on this Mac: \(error.localizedDescription)" }
    }

    private func resumeSession() {
        let path = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Elevate Print Server/client.json")
        guard let data = try? Data(contentsOf: path), let saved = try? JSONDecoder().decode(SavedSession.self, from: data) else { return }
        token = saved.token
        apiURL.stringValue = saved.apiUrl
        if Bundle.main.resourceURL != nil {
            do { try startPrinterService(); status.stringValue = "Signed in. The HP queue is ready in your print dialogs." }
            catch { status.stringValue = "Sign in is saved, but the local print service could not start." }
        }
        setInstallEnabled(true)
    }

    private func setInstallEnabled(_ enabled: Bool) {
        func visit(_ view: NSView) {
            if let button = view as? NSButton, button.title == "Add HP 5700 to this Mac" { button.isEnabled = enabled }
            for child in view.subviews { visit(child) }
        }
        if let content = window.contentView { visit(content) }
    }

    private func installStatusItem() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.button?.title = "Elevate Print"
        let menu = NSMenu()
        menu.addItem(NSMenuItem(title: "Open Print Client", action: #selector(showWindow), keyEquivalent: ""))
        menu.addItem(NSMenuItem.separator())
        menu.addItem(NSMenuItem(title: "Quit", action: #selector(quit), keyEquivalent: "q"))
        item.menu = menu
        statusItem = item
    }

    @objc private func showWindow() { window.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true) }
    @objc private func quit() { ippGateway?.cancel(); NSApp.terminate(nil) }

    private func shellQuote(_ value: String) -> String { "'" + value.replacingOccurrences(of: "'", with: "'\\''") + "'" }
    private func appleScriptQuote(_ value: String) -> String { "\"" + value.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"") + "\"" }
}

struct LoginResponse: Decodable { let token: String; let user: PrintUser }
struct SavedSession: Decodable { let apiUrl: String; let token: String }
struct RegisterResponse: Decodable { let ok: Bool }
struct PrintUser: Decodable { let id: String; let email: String; let name: String }
struct APIError: Decodable { let error: String }
struct ClientError: LocalizedError { let message: String; init(_ message: String) { self.message = message }; var errorDescription: String? { message } }
