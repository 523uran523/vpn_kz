import AppKit
import Foundation

@MainActor
final class AppModel: ObservableObject {
    static let shared = AppModel()

    enum ServiceState: Equatable {
        case checking
        case notInstalled
        case outdated(String)
        case ready
    }

    @Published private(set) var service: ServiceState = .checking
    @Published private(set) var status: ServiceStatus?
    @Published private(set) var busy = false
    @Published private(set) var logs = ""
    @Published var notice: String?

    let appVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
    private var timer: Timer?

    init() {
        refresh()
        timer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.refresh() }
        }
    }

    var state: String { status?.state ?? "disconnected" }
    var isConnected: Bool { state == "connected" }
    var isTransitioning: Bool { busy || state == "connecting" || state == "disconnecting" }

    var menuIcon: String {
        switch state {
        case "connected": return "lock.shield.fill"
        case "connecting", "disconnecting": return "shield.lefthalf.filled"
        default: return service == .ready ? "shield" : "shield.slash"
        }
    }

    var stateText: String {
        switch service {
        case .checking: return "Проверка службы…"
        case .notInstalled: return "Служба не установлена"
        case .outdated: return "Служба устарела"
        case .ready:
            switch state {
            case "connected": return "Подключено"
            case "connecting": return "Подключение…"
            case "disconnecting": return "Отключение…"
            default: return "Отключено"
            }
        }
    }

    // MARK: Service status

    func refresh() {
        Task.detached {
            let result = Result { try ServiceClient.send("status", timeout: 3) }
            await self.apply(result)
        }
    }

    private func apply(_ result: Result<ServiceResponse, Error>) {
        switch result {
        case .success(let response):
            status = response.status
            if let version = response.status?.version, version != appVersion {
                service = .outdated(version)
            } else {
                service = .ready
            }
        case .failure:
            status = nil
            service = .notInstalled
        }
    }

    // MARK: Connect / disconnect

    func toggle() {
        guard !busy else { return }
        let command = isConnected ? "disconnect" : "connect"
        busy = true
        notice = nil
        Task.detached {
            let result = Result { try ServiceClient.send(command) }
            await self.finish(result)
        }
    }

    private func finish(_ result: Result<ServiceResponse, Error>) {
        busy = false
        switch result {
        case .success(let response):
            if let status = response.status { self.status = status }
            if !response.ok { notice = response.error ?? "Не получилось" }
        case .failure(let error):
            notice = error.localizedDescription
        }
        refresh()
    }

    // MARK: Service install (one administrator password)

    func installService() {
        runPrivileged(["-install-service", "-owner-uid", String(getuid())])
    }

    func uninstallService() {
        runPrivileged(["-uninstall-service"])
    }

    private var tool: URL? { Bundle.main.url(forAuxiliaryExecutable: "macos-kz") }

    private func runPrivileged(_ arguments: [String]) {
        guard let tool else {
            notice = "В приложении нет macos-kz"
            return
        }
        let command = ([tool.path] + arguments).map(Self.shellQuote).joined(separator: " ")
        let source = "do shell script \"\(Self.appleScriptEscape(command))\" with administrator privileges"
        busy = true
        notice = nil
        // The system password dialog; NSAppleScript belongs on the main thread.
        var error: NSDictionary?
        NSAppleScript(source: source)?.executeAndReturnError(&error)
        busy = false
        if let error, (error[NSAppleScript.errorNumber] as? Int) != -128 { // -128: cancelled
            notice = (error[NSAppleScript.errorMessage] as? String) ?? "Не получилось"
        }
        refresh()
    }

    private static func shellQuote(_ value: String) -> String {
        "'" + value.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    private static func appleScriptEscape(_ value: String) -> String {
        value.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
    }

    // MARK: Activation (runs as the user, no password)

    func activate(key: String, link: String) async -> (ok: Bool, output: String) {
        guard let tool else { return (false, "В приложении нет macos-kz") }
        let result = await Task.detached { () -> (Bool, String) in
            let process = Process()
            process.executableURL = tool
            process.arguments = ["-activate-stdin"] // the key never shows up in ps
            let input = Pipe()
            let output = Pipe()
            process.standardInput = input
            process.standardOutput = output
            process.standardError = output
            do {
                try process.run()
            } catch {
                return (false, error.localizedDescription)
            }
            input.fileHandleForWriting.write(Data("\(key)\n\(link)\n".utf8))
            try? input.fileHandleForWriting.close()
            let data = output.fileHandleForReading.readDataToEndOfFile()
            process.waitUntilExit()
            return (process.terminationStatus == 0, String(decoding: data, as: UTF8.self))
        }.value
        refresh()
        return result
    }

    // MARK: Journal

    func loadLogs() {
        Task.detached {
            let result = Result { try ServiceClient.send("logs", timeout: 5) }
            await self.setLogs(result)
        }
    }

    private func setLogs(_ result: Result<ServiceResponse, Error>) {
        switch result {
        case .success(let response): logs = response.logs ?? ""
        case .failure(let error): logs = error.localizedDescription
        }
    }
}
