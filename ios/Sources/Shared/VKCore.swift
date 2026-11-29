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
        guard let text = String(data: profile, encoding: .utf8) else {
            return -1
        }
        return text.withCString { cStr in
            switch mode {
            case .vk:
                return KZValidate(cStr)
            case .kz:
                return KZValidateKZ(cStr)
            }
        }
    }

    func findUtunFd() -> Int32 {
        KZFindUtunFd()
    }

    func start(fd: Int32, profile: Data, mode: TunnelMode) -> Int32 {
        guard let text = String(data: profile, encoding: .utf8) else {
            return -1
        }
        return text.withCString { profileC in
            mode.rawValue.withCString { modeC in
                if fd > 0 {
                    return KZStartIosWithFd(fd, profileC, modeC)
                }
                return KZStartIos(profileC, modeC)
            }
        }
    }

    func setPacketWriter(_ writer: (@convention(c) (UnsafeRawPointer?, Int32, Int32) -> Void)?) {
        KZSetPacketWriter(writer)
    }

    func pushPacket(_ data: Data) {
        data.withUnsafeBytes { buffer in
            guard let base = buffer.baseAddress, buffer.count > 0 else { return }
            KZPushPacket(base, Int32(buffer.count))
        }
    }

    func pathChanged() {
        KZPathChanged()
    }

    func stop() {
        KZStop()
    }

    func status() -> (state: String, code: String, mode: String, rx: Int64, tx: Int64)? {
        guard let raw = KZStatus() else { return nil }
        defer { KZFree(raw) }
        guard let data = String(cString: raw).data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return nil
        }
        let state = json["state"] as? String ?? "unknown"
        let code = json["code"] as? String ?? ""
        let mode = json["mode"] as? String ?? ""
        let rx = (json["rx_bytes"] as? NSNumber)?.int64Value ?? 0
        let tx = (json["tx_bytes"] as? NSNumber)?.int64Value ?? 0
        return (state, code, mode, rx, tx)
    }
}
