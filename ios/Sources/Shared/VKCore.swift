import Foundation

final class VKCore {
    static let shared = VKCore()

    private init() {}

    func generate() -> (identity: Data, publicKey: String)? {
        guard let raw = KZGenerate() else { return nil }
        defer { KZFree(raw) }
        let text = String(cString: raw)
        guard let data = text.data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: String],
              let publicKey = json["public_key"],
              let privateKey = json["private_key"],
              publicKey.count == 44,
              privateKey.count == 44 else {
            return nil
        }
        return (data, publicKey)
    }

    func validate(profile: Data, mode: TunnelMode) -> Int32 {
        switch mode {
        case .vk:
            return profile.withUnsafeBytes { buffer in
                guard let base = buffer.bindMemory(to: CChar.self).baseAddress else { return Int32(-1) }
                return KZValidate(base)
            }
        case .kz:
            return profile.withUnsafeBytes { buffer in
                guard let base = buffer.bindMemory(to: CChar.self).baseAddress else { return Int32(-1) }
                return KZValidateKZ(base)
            }
        }
    }

    func start(profile: Data, mode: TunnelMode) -> Int32 {
        let modeC = strdup(mode.rawValue)!
        defer { free(modeC) }
        return profile.withUnsafeBytes { buffer in
            guard let base = buffer.bindMemory(to: CChar.self).baseAddress else { return Int32(-1) }
            return KZStartIos(base, modeC)
        }
    }

    func stop() {
        KZStop()
    }

    func status() -> (state: String, rx: Int64, tx: Int64)? {
        guard let raw = KZStatus() else { return nil }
        defer { KZFree(raw) }
        guard let data = String(cString: raw).data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return nil
        }
        let state = json["state"] as? String ?? "unknown"
        let rx = (json["rx_bytes"] as? NSNumber)?.int64Value ?? 0
        let tx = (json["tx_bytes"] as? NSNumber)?.int64Value ?? 0
        return (state, rx, tx)
    }
}
