import AppKit
import Foundation

enum MacTunnelMode: String {
    case kz = "KZ"
    case vk = "VK"
}

enum MacTunnelState {
    case off
    case connecting
    case on
    case error
}

final class MacSettingsStore {
    static let shared = MacSettingsStore()

    private let defaults = UserDefaults.standard
    private let fm = FileManager.default

    private init() {}

    var claudeWatch: Bool {
        get { defaults.bool(forKey: "claudeWatch") }
        set { defaults.set(newValue, forKey: "claudeWatch") }
    }

    var currentMode: MacTunnelMode {
        get { MacTunnelMode(rawValue: defaults.string(forKey: "currentMode") ?? "KZ") ?? .kz }
        set { defaults.set(newValue.rawValue, forKey: "currentMode") }
    }

    var enrollmentKey: String {
        get { defaults.string(forKey: "enrollmentKey") ?? "" }
        set { defaults.set(newValue, forKey: "enrollmentKey") }
    }

    var vkCallUrl: String {
        get { defaults.string(forKey: "vkCallUrl") ?? "" }
        set { defaults.set(newValue, forKey: "vkCallUrl") }
    }

    var appSupportURL: URL {
        let base = fm.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let dir = base.appendingPathComponent("KZVPN", isDirectory: true)
        try? fm.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    var kzConfigPath: String {
        appSupportURL.appendingPathComponent("config.json").path
    }

    var vkConfigPath: String {
        appSupportURL.appendingPathComponent("vk-profile.json").path
    }

    var hasKzProfile: Bool { fm.fileExists(atPath: kzConfigPath) }
    var hasVkProfile: Bool { fm.fileExists(atPath: vkConfigPath) }

    func isClaudeRunning() -> Bool {
        // Optimization: never scan running apps or processes when ClaudeWatch is disabled.
        guard claudeWatch else { return false }
        return NSWorkspace.shared.runningApplications.contains { app in
            let name = app.localizedName?.lowercased() ?? ""
            let bundle = app.bundleIdentifier?.lowercased() ?? ""
            return name.contains("claude") || bundle.contains("claude")
        }
    }

    @discardableResult
    func saveProfileData(_ data: Data) throws -> MacTunnelMode {
        guard var json = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            throw NSError(domain: "KZVpnMac", code: 1, userInfo: [NSLocalizedDescriptionKey: "Файл не является JSON-объектом"])
        }
        let isVK = json["vk_call_url"] != nil || json["vk"] != nil
        if isVK {
            if let rawUrl = json["vk_call_url"] as? String {
                json["vk_call_url"] = normalizeVkUrl(rawUrl)
            }
            let overrideUrl = vkCallUrl.trimmingCharacters(in: .whitespacesAndNewlines)
            if !overrideUrl.isEmpty {
                json["vk_call_url"] = normalizeVkUrl(overrideUrl)
            }
            if ((json["private_key"] as? String) ?? "").isEmpty,
               let identity = MacEnrollClient.ensureIdentity() {
                json["private_key"] = identity.private_key
            }
            let sanitized = try JSONSerialization.data(withJSONObject: json, options: [.prettyPrinted])
            try sanitized.write(to: URL(fileURLWithPath: vkConfigPath), options: .atomic)
            currentMode = .vk
            return .vk
        }
        guard json["outbounds"] != nil else {
            throw NSError(domain: "KZVpnMac", code: 2, userInfo: [NSLocalizedDescriptionKey: "Это не похоже на конфиг KZ или VK"])
        }
        try data.write(to: URL(fileURLWithPath: kzConfigPath), options: .atomic)
        currentMode = .kz
        return .kz
    }

    func updateVkUrlOverride(_ raw: String) {
        let normalized = normalizeVkUrl(raw)
        vkCallUrl = normalized
        guard !normalized.isEmpty,
              hasVkProfile,
              let data = try? Data(contentsOf: URL(fileURLWithPath: vkConfigPath)),
              var json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return }
        json["vk_call_url"] = normalized
        if let updated = try? JSONSerialization.data(withJSONObject: json, options: [.prettyPrinted]) {
            try? updated.write(to: URL(fileURLWithPath: vkConfigPath), options: .atomic)
        }
    }

    func normalizeVkUrl(_ raw: String) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return "" }
        if !trimmed.contains("://") && !trimmed.contains("/") && trimmed.count >= 10 && trimmed.count <= 256 {
            return "https://vk.ru/call/join/" + trimmed
        }
        guard var components = URLComponents(string: trimmed),
              let host = components.host?.lowercased() else {
            return trimmed
        }
        if host == "vk.com" || host == "m.vk.com" || host == "vk.me" || host == "www.vk.com" {
            components.host = "vk.ru"
        }
        components.query = nil
        components.fragment = nil
        return components.string ?? trimmed
    }
}
