import Foundation
import CryptoKit

struct TunnelNetworkConfig {
    let address: String
    let subnetMask: String
    let dnsServers: [String]
    let mtu: Int
}

final class ProfileStore {
    static let shared = ProfileStore()

    private let suiteName = "group.local.kzvk.ios"
    private let defaults: UserDefaults
    private let fileManager = FileManager.default
    private let keyLock = NSLock()
    private var cachedKey: SymmetricKey?

    private init() {
        defaults = UserDefaults(suiteName: suiteName) ?? .standard
    }

    var containerURL: URL {
        fileManager.containerURL(forSecurityApplicationGroupIdentifier: suiteName)
            ?? fileManager.urls(for: .documentDirectory, in: .userDomainMask)[0]
    }

    private var profilesURL: URL { containerURL.appendingPathComponent("profiles", isDirectory: true) }
    private var keyURL: URL { containerURL.appendingPathComponent("storage.key") }

    var autoMode: Bool {
        get { defaults.bool(forKey: "autoMode") }
        set { defaults.set(newValue, forKey: "autoMode") }
    }

    var currentMode: TunnelMode {
        get {
            if let raw = defaults.string(forKey: "currentMode"),
               let parsed = TunnelMode(rawValue: raw) {
                return parsed
            }
            return hasProfile(for: .kz) || !hasProfile(for: .vk) ? .kz : .vk
        }
        set { defaults.set(newValue.rawValue, forKey: "currentMode") }
    }

    var lastErrorCode: Int {
        get { defaults.integer(forKey: "lastErrorCode") }
        set { defaults.set(newValue, forKey: "lastErrorCode") }
    }

    var enrollmentKey: String {
        get { defaults.string(forKey: "enrollmentKey") ?? "" }
        set { defaults.set(newValue, forKey: "enrollmentKey") }
    }

    var vkCallUrlOverride: String {
        get { defaults.string(forKey: "vkCallUrlOverride") ?? "" }
        set { defaults.set(newValue, forKey: "vkCallUrlOverride") }
    }

    func hasProfile(for mode: TunnelMode) -> Bool {
        fileManager.fileExists(atPath: profileURL(for: mode).path)
    }

    private func profileURL(for mode: TunnelMode) -> URL {
        profilesURL.appendingPathComponent(mode == .vk ? "vk.encrypted" : "kz.encrypted")
    }

    func profileData(for mode: TunnelMode) -> Data? {
        guard let sealed = try? Data(contentsOf: profileURL(for: mode)) else { return nil }
        return try? decrypt(sealed)
    }

    func importProfile(from url: URL) throws -> TunnelMode {
        let raw = try Data(contentsOf: url)
        return try importProfile(data: raw)
    }

    func importProfile(data: Data) throws -> TunnelMode {
        let mode = try detectMode(data)
        var sanitized = data
        if mode == .vk,
           var json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            // Never persist foreign private keys from imported files; local device identity is injected at runtime.
            json.removeValue(forKey: "private_key")
            if let reencoded = try? JSONSerialization.data(withJSONObject: json) {
                sanitized = reencoded
            }
        }
        try store(sanitized, for: mode)
        return mode
    }

    private func detectMode(_ raw: Data) throws -> TunnelMode {
        guard let json = try? JSONSerialization.jsonObject(with: raw) as? [String: Any] else {
            throw ProfileError.invalidJSON
        }
        if json["vk_call_url"] != nil || json["vk"] != nil {
            return .vk
        }
        if json["outbounds"] != nil || json["server"] != nil || (json["type"] as? String) == "vless" {
            return .kz
        }
        throw ProfileError.unknownProfile
    }

    private func store(_ raw: Data, for mode: TunnelMode) throws {
        try fileManager.createDirectory(at: profilesURL, withIntermediateDirectories: true)
        let sealed = try encrypt(raw)
        try sealed.write(to: profileURL(for: mode), options: .completeFileProtectionUntilFirstUserAuthentication)
        try? fileManager.setAttributes([.protectionKey: FileProtectionType.completeUntilFirstUserAuthentication], ofItemAtPath: profileURL(for: mode).path)
    }

    func identityExists() -> Bool {
        fileManager.fileExists(atPath: identityURL.path)
    }

    private var identityURL: URL { containerURL.appendingPathComponent("identity.encrypted") }

    func storeIdentity(_ raw: Data) throws {
        let sealed = try encrypt(raw)
        try sealed.write(to: identityURL, options: .completeFileProtectionUntilFirstUserAuthentication)
    }

    func identityData() -> Data? {
        guard let sealed = try? Data(contentsOf: identityURL) else { return nil }
        return try? decrypt(sealed)
    }

    func ensureIdentity(log: LogStore) -> Bool {
        if identityExists() { return true }
        guard let generated = VKCore.shared.generate() else {
            log.append("identity: генерация ключа не удалась")
            return false
        }
        do {
            try storeIdentity(generated.identity)
            let publicKeyLine = generated.publicKey + "\n"
            try? publicKeyLine.write(
                to: documentsURL.appendingPathComponent("public-key.txt"),
                atomically: true,
                encoding: .ascii
            )
            log.append("identity: создан новый ключ")
            return true
        } catch {
            log.append("identity: ошибка сохранения ключа")
            return false
        }
    }

    func devicePublicKey(log: LogStore) -> String? {
        guard ensureIdentity(log: log),
              let data = identityData(),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let key = json["public_key"] as? String,
              key.count == 44 else {
            return nil
        }
        return key
    }

    func preparedProfile(for mode: TunnelMode) -> Data? {
        guard let profile = profileData(for: mode) else { return nil }
        guard mode == .vk else { return profile }
        guard let identityData = identityData(),
              let identity = try? JSONSerialization.jsonObject(with: identityData) as? [String: Any],
              let privateKey = identity["private_key"] as? String,
              var profileJSON = try? JSONSerialization.jsonObject(with: profile) as? [String: Any] else {
            return profile
        }
        profileJSON["private_key"] = privateKey
        let overrideUrl = vkCallUrlOverride.trimmingCharacters(in: .whitespacesAndNewlines)
        if !overrideUrl.isEmpty {
            profileJSON["vk_call_url"] = normalizeVkCallUrl(overrideUrl)
        } else if let existingUrl = profileJSON["vk_call_url"] as? String {
            profileJSON["vk_call_url"] = normalizeVkCallUrl(existingUrl)
        }
        return (try? JSONSerialization.data(withJSONObject: profileJSON)) ?? profile
    }

    private func normalizeVkCallUrl(_ raw: String) -> String {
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

    func extractTunnelNetworkConfig(for mode: TunnelMode) -> TunnelNetworkConfig {
        if mode == .vk {
            var addr = "10.77.77.4"
            var dns = ["1.1.1.1", "1.0.0.1"]
            var mtu = 1280
            if let data = profileData(for: .vk),
               let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
                if let rawAddr = json["address"] as? String {
                    let ip = rawAddr.split(separator: "/").first.map(String.init) ?? addr
                    if !ip.isEmpty { addr = ip }
                }
                if let rawDns = json["dns"] as? [String], !rawDns.isEmpty {
                    dns = rawDns
                }
                if let rawMtu = json["mtu"] as? Int, rawMtu >= 576 {
                    mtu = rawMtu
                }
            }
            return TunnelNetworkConfig(address: addr, subnetMask: "255.255.255.255", dnsServers: dns, mtu: mtu)
        }

        var addr = "172.19.0.1"
        var mask = "255.255.255.252"
        var dns = ["172.19.0.2"]
        var mtu = 1400
        if let data = profileData(for: .kz),
           let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           let inbounds = json["inbounds"] as? [[String: Any]] {
            for inbound in inbounds where (inbound["type"] as? String) == "tun" {
                if let addrs = inbound["address"] as? [String],
                   let first = addrs.first(where: { !$0.contains(":") }) {
                    let parts = first.split(separator: "/")
                    if let ip = parts.first { addr = String(ip) }
                    if parts.count == 2, let prefix = Int(parts[1]), prefix >= 0 && prefix <= 32 {
                        mask = ipv4Mask(prefix: prefix)
                    }
                }
                if let rawDns = inbound["dns_address"] as? [String] {
                    let v4 = rawDns.filter { !$0.contains(":") }
                    if !v4.isEmpty { dns = v4 }
                }
                if let rawMtu = inbound["mtu"] as? Int, rawMtu >= 576 {
                    mtu = rawMtu
                }
                break
            }
        }
        return TunnelNetworkConfig(address: addr, subnetMask: mask, dnsServers: dns, mtu: mtu)
    }

    private func ipv4Mask(prefix: Int) -> String {
        let mask: UInt32 = prefix == 0 ? 0 : (~UInt32(0) << (32 - prefix))
        return "\((mask >> 24) & 0xff).\((mask >> 16) & 0xff).\((mask >> 8) & 0xff).\(mask & 0xff)"
    }

    private var documentsURL: URL {
        fileManager.urls(for: .documentDirectory, in: .userDomainMask)[0]
    }

    private func encryptionKey() throws -> SymmetricKey {
        keyLock.lock()
        defer { keyLock.unlock() }
        if let cachedKey = cachedKey {
            return cachedKey
        }
        if fileManager.fileExists(atPath: keyURL.path) {
            let data = try Data(contentsOf: keyURL)
            guard data.count == 32 else {
                throw ProfileError.crypto
            }
            let existing = SymmetricKey(data: data)
            cachedKey = existing
            return existing
        }
        let key = SymmetricKey(size: .bits256)
        let data = key.withUnsafeBytes { Data($0) }
        try data.write(to: keyURL, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        cachedKey = key
        return key
    }

    private func encrypt(_ plain: Data) throws -> Data {
        let key = try encryptionKey()
        let sealed = try AES.GCM.seal(plain, using: key)
        guard let combined = sealed.combined else { throw ProfileError.crypto }
        return combined
    }

    private func decrypt(_ sealedData: Data) throws -> Data {
        let key = try encryptionKey()
        let box = try AES.GCM.SealedBox(combined: sealedData)
        return try AES.GCM.open(box, using: key)
    }

    enum ProfileError: Error {
        case invalidJSON
        case unknownProfile
        case crypto
    }
}
