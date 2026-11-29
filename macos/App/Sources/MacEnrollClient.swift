import CryptoKit
import Foundation

/// Local X25519 device identity + kzvk-enroll activation client for macOS.
final class MacEnrollClient {
    static let base = "https://kzvk.212-19-134-251.sslip.io:8443"
    private static let joinPrefix = "https://vk.ru/call/join/"
    private static let joinHosts = [
        "https://vk.ru/call/join/",
        "https://vk.com/call/join/",
        "https://m.vk.com/call/join/",
        "https://vk.me/call/join/"
    ]

    struct DeviceIdentityPair: Codable {
        let private_key: String
        let public_key: String
    }

    struct Enrolled {
        let kzProfileData: Data
        let vkProfileData: Data
        let address: String
    }

    enum EnrollError: LocalizedError {
        case server(String)

        var code: String {
            switch self {
            case .server(let c): return c
            }
        }

        var errorDescription: String? {
            MacEnrollClient.message(for: code)
        }
    }

    private static let session: URLSession = {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 60
        cfg.timeoutIntervalForResource = 90
        return URLSession(configuration: cfg)
    }()

    static func ensureIdentity() -> DeviceIdentityPair? {
        let store = MacSettingsStore.shared
        let url = store.appSupportURL.appendingPathComponent("identity.json")
        if let data = try? Data(contentsOf: url),
           let existing = try? JSONDecoder().decode(DeviceIdentityPair.self, from: data),
           existing.public_key.count == 44,
           existing.private_key.count == 44 {
            return existing
        }
        let key = Curve25519.KeyAgreement.PrivateKey()
        let pair = DeviceIdentityPair(
            private_key: key.rawRepresentation.base64EncodedString(),
            public_key: key.publicKey.rawRepresentation.base64EncodedString()
        )
        guard let encoded = try? JSONEncoder().encode(pair) else { return nil }
        do {
            try encoded.write(to: url, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
            let pubUrl = store.appSupportURL.appendingPathComponent("public-key.txt")
            try? (pair.public_key + "\n").write(to: pubUrl, atomically: true, encoding: .ascii)
            return pair
        } catch {
            return nil
        }
    }

    static func validKey(_ raw: String) -> Bool {
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        guard text.count == 19, text.hasPrefix("KZVK-") else { return false }
        let scalars = Array(text.unicodeScalars)
        for (i, s) in scalars.enumerated() {
            if i == 4 || i == 9 || i == 14 {
                if s != "-" { return false }
                continue
            }
            let v = s.value
            let ok = (v >= 65 && v <= 90) || (v >= 50 && v <= 57)
            if !ok { return false }
        }
        return true
    }

    static func normalizeCallUrl(_ raw: String) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return "" }
        let lower = trimmed.lowercased()
        for host in joinHosts where lower.hasPrefix(host) {
            let suffix = String(trimmed.dropFirst(host.count))
            let cleaned = suffix.split(whereSeparator: { $0 == "?" || $0 == "#" || $0 == "/" }).first.map(String.init) ?? suffix
            return joinPrefix + cleaned
        }
        if !trimmed.contains("://") && !trimmed.contains("/") && validCallId(trimmed) {
            return joinPrefix + trimmed
        }
        return trimmed
    }

    private static func validCallId(_ value: String) -> Bool {
        guard value.count >= 10, value.count <= 256 else { return false }
        for scalar in value.unicodeScalars {
            let v = scalar.value
            let ok = (v >= 65 && v <= 90) || (v >= 97 && v <= 122) || (v >= 48 && v <= 57) || v == 95 || v == 45
            if !ok { return false }
        }
        return true
    }

    static func validCallUrl(_ raw: String) -> Bool {
        let normalized = normalizeCallUrl(raw)
        guard normalized.hasPrefix(joinPrefix) else { return false }
        return validCallId(String(normalized.dropFirst(joinPrefix.count)))
    }

    static func activate(
        key: String,
        callUrl: String,
        completion: @escaping (Result<Enrolled, EnrollError>) -> Void
    ) {
        let normalizedKey = key.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        let normalizedUrl = normalizeCallUrl(callUrl)
        guard validKey(normalizedKey), validCallUrl(normalizedUrl) else {
            DispatchQueue.main.async { completion(.failure(.server("invalid_request"))) }
            return
        }
        guard let identity = ensureIdentity() else {
            DispatchQueue.main.async { completion(.failure(.server("invalid_device_key"))) }
            return
        }
        let hostName = Host.current().localizedName?.trimmingCharacters(in: .whitespacesAndNewlines)
        let deviceName = (hostName?.isEmpty == false ? hostName! : "macos")
        let payload: [String: Any] = [
            "key": normalizedKey,
            "vk_call_url": normalizedUrl,
            "device_public_key": identity.public_key,
            "device_name": deviceName
        ]
        guard let bodyData = try? JSONSerialization.data(withJSONObject: payload) else {
            DispatchQueue.main.async { completion(.failure(.server("invalid_request"))) }
            return
        }

        activateOnce(bodyData: bodyData, privateKey: identity.private_key) { firstResult in
            switch firstResult {
            case .success(let enrolled):
                DispatchQueue.main.async { completion(.success(enrolled)) }
            case .failure(let err):
                if err.code == "network_error" {
                    activateOnce(bodyData: bodyData, privateKey: identity.private_key) { secondResult in
                        switch secondResult {
                        case .success(let enrolled):
                            DispatchQueue.main.async { completion(.success(enrolled)) }
                        case .failure(let secondErr):
                            let finalErr: EnrollError = secondErr.code == "key_already_used"
                                ? .server("answer_lost")
                                : secondErr
                            DispatchQueue.main.async { completion(.failure(finalErr)) }
                        }
                    }
                } else {
                    DispatchQueue.main.async { completion(.failure(err)) }
                }
            }
        }
    }

    private static func activateOnce(
        bodyData: Data,
        privateKey: String,
        completion: @escaping (Result<Enrolled, EnrollError>) -> Void
    ) {
        guard let url = URL(string: base + "/api/activate") else {
            completion(.failure(.server("invalid_request")))
            return
        }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.timeoutInterval = 90
        request.setValue("application/json; charset=utf-8", forHTTPHeaderField: "Content-Type")
        request.setValue("KZ-VPN-macOS", forHTTPHeaderField: "User-Agent")
        request.httpBody = bodyData

        session.dataTask(with: request) { data, response, error in
            if error != nil {
                completion(.failure(.server("network_error")))
                return
            }
            guard let http = response as? HTTPURLResponse else {
                completion(.failure(.server("network_error")))
                return
            }
            let payloadData = data ?? Data()
            let json = (try? JSONSerialization.jsonObject(with: payloadData)) as? [String: Any]
            if http.statusCode >= 400 {
                let code = (json?["error"] as? String).flatMap { $0.isEmpty ? nil : $0 }
                    ?? (http.statusCode == 403 ? "forbidden" : "server_error")
                completion(.failure(.server(code)))
                return
            }
            guard let root = json,
                  let kzObj = root["kz_profile"] as? [String: Any],
                  var vkObj = root["vk_profile"] as? [String: Any] else {
                completion(.failure(.server("invalid_answer")))
                return
            }
            // Inject local X25519 private key when the server omits private_key on device registration.
            let existingPriv = (vkObj["private_key"] as? String) ?? ""
            if existingPriv.isEmpty {
                vkObj["private_key"] = privateKey
            }
            guard let kzData = try? JSONSerialization.data(withJSONObject: kzObj, options: [.prettyPrinted]),
                  let vkData = try? JSONSerialization.data(withJSONObject: vkObj, options: [.prettyPrinted]) else {
                completion(.failure(.server("invalid_answer")))
                return
            }
            let address = root["address"] as? String ?? ""
            completion(.success(Enrolled(kzProfileData: kzData, vkProfileData: vkData, address: address)))
        }.resume()
    }

    static func message(for code: String) -> String {
        switch code {
        case "unknown_key":
            return "Ключ не найден. Проверьте ввод."
        case "key_already_used":
            return "Этот ключ уже использован. Получите новый на сайте."
        case "answer_lost":
            return "Сервер принял ключ, но ответ не дошёл. Получите новый ключ на сайте и повторите."
        case "key_expired":
            return "Срок действия ключа истёк. Получите новый на сайте."
        case "invalid_call_url":
            return "Ссылка на звонок VK выглядит неверно."
        case "invalid_device_key":
            return "Ключ устройства не принят. Перезапустите приложение."
        case "too_many_devices":
            return "Достигнут лимит устройств на сервере."
        case "too_many_attempts":
            return "Слишком много попыток. Подождите 5 минут."
        case "address_pool_exhausted":
            return "На сервере закончились свободные адреса."
        case "candidate_check_failed":
            return "Сервер отклонил новую конфигурацию."
        case "kz_restart_failed", "kz_not_active", "kz_users_lost":
            return "Не удалось обновить KZ-сервер."
        case "vk_backend_restart_failed", "vk_backend_not_active", "vk_peers_lost":
            return "Не удалось обновить VK-сервер."
        case "unexpected_kz_inbound", "unexpected_kz_users", "unexpected_vk_endpoint", "unexpected_vk_peers":
            return "Конфигурация сервера неожиданно изменилась."
        case "invalid_answer":
            return "Сервер вернул неполный ответ."
        case "network_error":
            return "Нет связи с сервером регистрации."
        case "invalid_request":
            return "Проверьте ключ KZVK-XXXX-XXXX-XXXX и ссылку на звонок VK."
        case "forbidden":
            return "Сервер отклонил запрос."
        case "server_error":
            return "Сервер регистрации не ответил."
        default:
            return "Регистрация не удалась: \(code)"
        }
    }
}
