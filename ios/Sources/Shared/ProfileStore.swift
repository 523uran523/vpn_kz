import Foundation
import CryptoKit

final class ProfileStore {
    static let shared = ProfileStore()

    private let suiteName = "group.local.kzvk.ios"
    private let defaults: UserDefaults
    private let fileManager = FileManager.default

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
        get { TunnelMode(rawValue: defaults.string(forKey: "currentMode") ?? "vk") ?? .vk }
        set { defaults.set(newValue.rawValue, forKey: "currentMode") }
    }

    var lastErrorCode: Int {
        get { defaults.integer(forKey: "lastErrorCode") }
        set { defaults.set(newValue, forKey: "lastErrorCode") }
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
        let mode = try detectMode(raw)
        try store(raw, for: mode)
        return mode
    }

    func importProfile(data: Data) throws -> TunnelMode {
        let mode = try detectMode(data)
        try store(data, for: mode)
        return mode
    }

    private func detectMode(_ raw: Data) throws -> TunnelMode {
        guard let json = try? JSONSerialization.jsonObject(with: raw) as? [String: Any] else {
            throw ProfileError.invalidJSON
        }
        if json["vk_call_url"] != nil || json["vk"] != nil {
            return .vk
        }
        if json["outbounds"] != nil || json["server"] != nil || json["type"] == "vless" {
            return .kz
        }
        throw ProfileError.unknownProfile
    }

    private func store(_ raw: Data, for mode: TunnelMode) throws {
        try fileManager.createDirectory(at: profilesURL, withIntermediateDirectories: true)
        let sealed = try encrypt(raw)
        try sealed.write(to: profileURL(for: mode), options: .completeFileProtection)
        try? fileManager.setAttributes([.protectionKey: FileProtectionType.complete], ofItemAtPath: profileURL(for: mode).path)
    }

    func identityExists() -> Bool {
        fileManager.fileExists(atPath: identityURL.path)
    }

    private var identityURL: URL { containerURL.appendingPathComponent("identity.encrypted") }

    func storeIdentity(_ raw: Data) throws {
        let sealed = try encrypt(raw)
        try sealed.write(to: identityURL, options: .completeFileProtection)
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

    func preparedProfile(for mode: TunnelMode) -> Data? {
        guard let profile = profileData(for: mode) else { return nil }
        guard mode == .vk else { return profile }
        guard let identityData = identityData(),
              let identity = try? JSONSerialization.jsonObject(with: identityData) as? [String: Any],
              let privateKey = identity["private_key"] as? String,
              var profileJSON = try? JSONSerialization.jsonObject(with: profile) as? [String: Any] else {
            return profile
        }
        if profileJSON["private_key"] == nil {
            profileJSON["private_key"] = privateKey
        }
        return (try? JSONSerialization.data(withJSONObject: profileJSON)) ?? profile
    }

    private var documentsURL: URL {
        fileManager.urls(for: .documentDirectory, in: .userDomainMask)[0]
    }

    private func encryptionKey() throws -> SymmetricKey {
        if let data = try? Data(contentsOf: keyURL), data.count == 32 {
            return SymmetricKey(data: data)
        }
        let key = SymmetricKey(size: .bits256)
        let data = key.withUnsafeBytes { Data($0) }
        try data.write(to: keyURL, options: .completeFileProtection)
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
