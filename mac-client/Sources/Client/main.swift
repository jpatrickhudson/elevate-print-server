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
    private let jobTable = NSTableView()
    private let selectedJobDetails = NSTextField(wrappingLabelWithString: "Select a job to see its printer response.")
    private let paperSize = NSPopUpButton()
    private let colorMode = NSPopUpButton()
    private let duplexMode = NSPopUpButton()
    private let orientationMode = NSPopUpButton()
    private let defaultCopies = NSTextField(string: "1")
    private var jobs: [PrintJobRecord] = []
    private var token: String?
    private var ippGateway: IppGateway?
    private var statusItem: NSStatusItem?

    func applicationDidFinishLaunching(_ notification: Notification) {
        let content = NSView(frame: NSRect(x: 0, y: 0, width: 1040, height: 700))
        window = NSWindow(contentRect: content.frame, styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        window.title = "Elevate Print Server"
        window.center()
        window.contentView = content
        name.placeholderString = "Name (for account setup)"
        email.placeholderString = "Email"
        password.placeholderString = "Password"
        setupCode.placeholderString = "Account setup code"

        status.lineBreakMode = .byWordWrapping
        status.textColor = .secondaryLabelColor

        let loginButton = button("Sign in", action: #selector(signInTapped))
        let registerButton = button("Create account", action: #selector(registerTapped))
        let installButton = button("Add HP 5700 to this Mac", action: #selector(installTapped))
        installButton.isEnabled = false

        status.lineBreakMode = .byWordWrapping
        status.textColor = .secondaryLabelColor
        buildInterface(content: content, loginButton: loginButton, registerButton: registerButton, installButton: installButton)
        let startedInBackground = CommandLine.arguments.contains("--background")
        if !startedInBackground {
            window.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
        }
        installStatusItem()
        resumeSession()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    private func buildInterface(content: NSView, loginButton: NSButton, registerButton: NSButton, installButton: NSButton) {
        let tabs = NSTabView()
        tabs.translatesAutoresizingMaskIntoConstraints = false
        content.addSubview(tabs)
        NSLayoutConstraint.activate([
            tabs.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 20),
            tabs.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -20),
            tabs.topAnchor.constraint(equalTo: content.topAnchor, constant: 16),
            tabs.bottomAnchor.constraint(equalTo: content.bottomAnchor, constant: -16),
        ])

        let overview = verticalStack([
            label("Elevate Print", size: 26, bold: true),
            label("Print from any app using its normal system print dialog. Jobs route to the office HP Color LaserJet Enterprise 5700.", size: 14),
            status,
            row(installButton, button("Refresh jobs", action: #selector(refreshJobsTapped))),
            label("The printer stays available in the background and starts automatically when you sign in.", size: 12),
        ], spacing: 18)
        tabs.addTabViewItem(tab("Overview", overview))

        let tableScroll = NSScrollView()
        tableScroll.hasVerticalScroller = true
        tableScroll.hasHorizontalScroller = false
        tableScroll.documentView = makeJobTable()
        tableScroll.widthAnchor.constraint(equalToConstant: 960).isActive = true
        tableScroll.heightAnchor.constraint(equalToConstant: 440).isActive = true
        selectedJobDetails.lineBreakMode = .byWordWrapping
        selectedJobDetails.textColor = .secondaryLabelColor
        selectedJobDetails.widthAnchor.constraint(equalToConstant: 960).isActive = true
        let jobsPage = verticalStack([
            row(button("Refresh", action: #selector(refreshJobsTapped)), button("Reprint selected", action: #selector(reprintTapped))),
            tableScroll,
            selectedJobDetails,
        ], spacing: 12)
        jobsPage.alignment = .width
        jobsPage.widthAnchor.constraint(equalToConstant: 960).isActive = true
        tabs.addTabViewItem(tab("Print Jobs", jobsPage))

        paperSize.addItems(withTitles: ["Letter", "Legal", "A4"])
        colorMode.addItems(withTitles: ["Color", "Black & white"])
        duplexMode.addItems(withTitles: ["Single-sided", "Two-sided · long edge", "Two-sided · short edge"])
        orientationMode.addItems(withTitles: ["Portrait", "Landscape"])
        defaultCopies.widthAnchor.constraint(equalToConstant: 80).isActive = true
        let settings = verticalStack([
            label("Printer defaults", size: 22, bold: true),
            label("Choose the starting values shown in the Mac print dialog. You can still change these for each print.", size: 13),
            labeled("Paper", paperSize), labeled("Orientation", orientationMode), labeled("Color", colorMode), labeled("Sides", duplexMode), labeled("Copies", defaultCopies),
            button("Save printer defaults", action: #selector(savePrinterDefaultsTapped)),
        ], spacing: 14)
        tabs.addTabViewItem(tab("Printer Settings", settings))

        let account = verticalStack([
            label("Account and connection", size: 22, bold: true),
            label("Sign in once. Use the setup code only when creating a new staff account.", size: 13),
            labeled("Print Server address", apiURL), labeled("Name (account setup)", name), labeled("Email", email),
            labeled("Password", password), labeled("Setup code (account setup)", setupCode), row(loginButton, registerButton),
        ], spacing: 12)
        tabs.addTabViewItem(tab("Account", account))
        loadPrinterDefaults()
    }

    private func makeJobTable() -> NSView {
        jobTable.frame = NSRect(x: 0, y: 0, width: 960, height: 520)
        jobTable.rowHeight = 32
        jobTable.usesAlternatingRowBackgroundColors = true
        for (identifier, title, width) in [("filename", "Document", 250.0), ("status", "Status", 240.0), ("created", "Submitted", 170.0), ("options", "Print settings", 270.0)] {
            let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier(identifier))
            column.title = title; column.width = width; jobTable.addTableColumn(column)
        }
        jobTable.delegate = self; jobTable.dataSource = self
        return jobTable
    }

    private func verticalStack(_ views: [NSView], spacing: CGFloat) -> NSStackView {
        let stack = NSStackView(views: views); stack.orientation = .vertical; stack.alignment = .leading; stack.spacing = spacing
        return stack
    }

    private func labeled(_ title: String, _ control: NSView) -> NSView {
        let group = verticalStack([label(title, size: 12), control], spacing: 5)
        if let field = control as? NSTextField { field.widthAnchor.constraint(equalToConstant: 430).isActive = true; field.heightAnchor.constraint(equalToConstant: 28).isActive = true }
        if let popup = control as? NSPopUpButton { popup.widthAnchor.constraint(equalToConstant: 300).isActive = true }
        return group
    }

    private func tab(_ title: String, _ view: NSView) -> NSTabViewItem {
        let item = NSTabViewItem(identifier: title); item.label = title; item.view = view; return item
    }

    private func loadPrinterDefaults() {
        let defaults = UserDefaults.standard
        paperSize.selectItem(withTitle: defaults.string(forKey: "defaultPaper") ?? "Letter")
        colorMode.selectItem(withTitle: defaults.string(forKey: "defaultColor") ?? "Color")
        duplexMode.selectItem(withTitle: defaults.string(forKey: "defaultDuplex") ?? "Single-sided")
        orientationMode.selectItem(withTitle: defaults.string(forKey: "defaultOrientation") ?? "Portrait")
        let copies = defaults.integer(forKey: "defaultCopies")
        defaultCopies.stringValue = String(copies > 0 ? copies : 1)
    }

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
            await refreshJobs()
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

    private func refreshJobs() async {
        guard let token, let url = URL(string: apiURL.stringValue.trimmingCharacters(in: CharacterSet(charactersIn: "/")) + "/api/print/jobs") else { return }
        do {
            var request = URLRequest(url: url)
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            let (data, response) = try await URLSession.shared.data(for: request)
            guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else { throw ClientError("Could not load recent print jobs.") }
            jobs = try JSONDecoder().decode(JobList.self, from: data).jobs
            jobTable.reloadData()
            if jobs.isEmpty {
                selectedJobDetails.stringValue = "No print jobs have reached the server yet."
            } else if jobTable.selectedRow >= 0 && jobTable.selectedRow < jobs.count {
                showJobDetails(jobs[jobTable.selectedRow])
            } else {
                jobTable.selectRowIndexes(IndexSet(integer: 0), byExtendingSelection: false)
                showJobDetails(jobs[0])
            }
        } catch { status.stringValue = error.localizedDescription }
    }

    private func showJobDetails(_ job: PrintJobRecord) {
        let submitted = Date(timeIntervalSince1970: Double(job.createdAt) / 1000).formatted(date: .abbreviated, time: .shortened)
        var lines = ["\(job.status.capitalized) · Submitted \(submitted)"]
        if !job.optionsSummary.isEmpty { lines.append(job.optionsSummary) }
        if let error = job.errorMessage, !error.isEmpty { lines.append(error) }
        selectedJobDetails.stringValue = lines.joined(separator: "\n")
    }

    @objc private func refreshJobsTapped() { Task { await refreshJobs() } }

    @objc private func reprintTapped() {
        let selected = jobTable.selectedRow
        guard selected >= 0, selected < jobs.count, jobs[selected].canReprint else {
            status.stringValue = "Select a job with an available reprint file."; return
        }
        Task {
            do {
                guard let token, let url = URL(string: apiURL.stringValue.trimmingCharacters(in: CharacterSet(charactersIn: "/")) + "/api/print/jobs/\(jobs[selected].id)/reprint") else { throw ClientError("Sign in to reprint this job.") }
                var request = URLRequest(url: url); request.httpMethod = "POST"
                request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.httpBody = try JSONEncoder().encode(ReprintRequest(options: currentPrinterOptions()))
                let (data, response) = try await URLSession.shared.data(for: request)
                guard let http = response as? HTTPURLResponse, http.statusCode == 202 else {
                    let apiError = try? JSONDecoder().decode(APIError.self, from: data)
                    throw ClientError(apiError?.error ?? "Could not reprint this job.")
                }
                status.stringValue = "Reprint queued with your current printer defaults."
                await refreshJobs()
            } catch { status.stringValue = error.localizedDescription }
        }
    }

    private func currentPrinterOptions() -> JobOptions {
        JobOptions(copies: max(1, min(50, Int(defaultCopies.stringValue) ?? 1)),
                   color: colorMode.titleOfSelectedItem == "Black & white" ? "grayscale" : "color",
                   duplex: duplexMode.indexOfSelectedItem == 1 ? "long-edge" : (duplexMode.indexOfSelectedItem == 2 ? "short-edge" : "simplex"),
                   paperSize: (paperSize.titleOfSelectedItem ?? "Letter").lowercased(), inputTray: "auto",
                   orientation: orientationMode.titleOfSelectedItem?.lowercased() ?? "portrait", pageRange: "", collate: true)
    }

    @objc private func savePrinterDefaultsTapped() {
        let options = currentPrinterOptions()
        UserDefaults.standard.set(paperSize.titleOfSelectedItem, forKey: "defaultPaper")
        UserDefaults.standard.set(colorMode.titleOfSelectedItem, forKey: "defaultColor")
        UserDefaults.standard.set(duplexMode.titleOfSelectedItem, forKey: "defaultDuplex")
        UserDefaults.standard.set(orientationMode.titleOfSelectedItem, forKey: "defaultOrientation")
        UserDefaults.standard.set(options.copies, forKey: "defaultCopies")
        let media = options.paperSize == "a4" ? "A4" : (options.paperSize == "legal" ? "Legal" : "Letter")
        let sides = options.duplex == "long-edge" ? "two-sided-long-edge" : (options.duplex == "short-edge" ? "two-sided-short-edge" : "one-sided")
        let color = options.color == "grayscale" ? "Gray" : "RGB"
        let process = Process(); process.executableURL = URL(fileURLWithPath: "/usr/bin/lpoptions")
        let orientation = options.orientation == "landscape" ? "4" : "3"
        process.arguments = ["-p", "HP_Color_LaserJet_Enterprise_5700", "-o", "media=\(media)", "-o", "orientation-requested=\(orientation)", "-o", "sides=\(sides)", "-o", "ColorModel=\(color)", "-o", "copies=\(options.copies)"]
        do {
            try process.run(); process.waitUntilExit()
            guard process.terminationStatus == 0 else { throw ClientError("Add the printer before saving its defaults.") }
            status.stringValue = "Defaults saved. They will start each print dialog, and can still be changed per job."
        } catch { status.stringValue = error.localizedDescription }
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
            do { try startPrinterService(); status.stringValue = "Signed in. The HP queue is ready in your print dialogs."; Task { await refreshJobs() } }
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

extension AppDelegate: NSTableViewDataSource, NSTableViewDelegate {
    func numberOfRows(in tableView: NSTableView) -> Int { jobs.count }

    func tableViewSelectionDidChange(_ notification: Notification) {
        guard jobTable.selectedRow >= 0, jobTable.selectedRow < jobs.count else { return }
        showJobDetails(jobs[jobTable.selectedRow])
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard row < jobs.count, let identifier = tableColumn?.identifier.rawValue else { return nil }
        let job = jobs[row]
        let value: String
        switch identifier {
        case "filename": value = job.filename
        case "status": value = job.status.capitalized
        case "created": value = Date(timeIntervalSince1970: Double(job.createdAt) / 1000).formatted(date: .abbreviated, time: .shortened)
        default: value = job.optionsSummary
        }
        let cell = NSTextField(labelWithString: value)
        cell.lineBreakMode = .byTruncatingTail
        if identifier == "status" {
            cell.textColor = job.status == "failed" ? .systemRed : (job.status == "submitted" ? .systemGreen : .secondaryLabelColor)
            cell.toolTip = job.errorMessage
        }
        return cell
    }
}

struct LoginResponse: Decodable { let token: String; let user: PrintUser }
struct SavedSession: Decodable { let apiUrl: String; let token: String }
struct RegisterResponse: Decodable { let ok: Bool }
struct PrintUser: Decodable { let id: String; let email: String; let name: String }
struct APIError: Decodable { let error: String }
struct ClientError: LocalizedError { let message: String; init(_ message: String) { self.message = message }; var errorDescription: String? { message } }
struct JobList: Decodable { let jobs: [PrintJobRecord] }
struct PrintJobRecord: Decodable {
    let id: String
    let filename: String
    let status: String
    let errorMessage: String?
    let optionsJson: String
    let canReprint: Bool
    let createdAt: Int64

    var optionsSummary: String {
        guard let data = optionsJson.data(using: .utf8), let options = try? JSONDecoder().decode(JobOptions.self, from: data) else { return "" }
        return "\(options.paperSize.uppercased()) · \(options.color == "grayscale" ? "B&W" : "Color") · \(options.duplex) · \(options.copies) copies"
    }
}

struct ReprintRequest: Encodable { let options: JobOptions }
struct JobOptions: Codable {
    let copies: Int
    let color: String
    let duplex: String
    let paperSize: String
    let inputTray: String
    let orientation: String
    let pageRange: String
    let collate: Bool
}
