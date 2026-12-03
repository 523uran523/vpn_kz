import Darwin
import Foundation

// Talks to the root service (macos-kz -service) over /var/run/kzvpn.sock:
// one JSON line out, one JSON line back. The service lets only the user who
// installed it (and root) in.

struct ServiceStatus: Decodable, Equatable, Sendable {
    let state: String
    let since: Int64?
    let endpoint: String?
    let dns: [String]?
    let message: String?
    let profile: Bool
    let version: String
}

struct ServiceResponse: Decodable, Sendable {
    let ok: Bool
    let error: String?
    let status: ServiceStatus?
    let logs: String?
}

enum ServiceClientError: LocalizedError {
    case notRunning
    case io(String)
    case badAnswer

    var errorDescription: String? {
        switch self {
        case .notRunning: return "Служба не запущена"
        case .io(let text): return "Нет связи со службой: \(text)"
        case .badAnswer: return "Служба ответила непонятно"
        }
    }
}

enum ServiceClient {
    static let socketPath = "/var/run/kzvpn.sock"

    static func send(_ command: String, timeout: Int = 150) throws -> ServiceResponse {
        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else { throw ServiceClientError.io(lastError()) }
        defer { close(fd) }

        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
        var limit = timeval(tv_sec: timeout, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &limit, socklen_t(MemoryLayout<timeval>.size))
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &limit, socklen_t(MemoryLayout<timeval>.size))

        var address = sockaddr_un()
        address.sun_family = sa_family_t(AF_UNIX)
        let path = Array(socketPath.utf8)
        guard path.count < MemoryLayout.size(ofValue: address.sun_path) else {
            throw ServiceClientError.io("socket path too long")
        }
        withUnsafeMutableBytes(of: &address.sun_path) { buffer in
            buffer.copyBytes(from: path)
            buffer[path.count] = 0
        }
        address.sun_len = UInt8(MemoryLayout<sockaddr_un>.size)
        let connected = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                connect(fd, $0, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        }
        guard connected == 0 else { throw ServiceClientError.notRunning }

        var request = try JSONEncoder().encode(["cmd": command])
        request.append(0x0A)
        try request.withUnsafeBytes { raw in
            var offset = 0
            while offset < raw.count {
                let written = write(fd, raw.baseAddress!.advanced(by: offset), raw.count - offset)
                if written <= 0 { throw ServiceClientError.io(lastError()) }
                offset += written
            }
        }

        var answer = Data()
        var buffer = [UInt8](repeating: 0, count: 65536)
        while answer.count < 4 << 20 {
            let count = read(fd, &buffer, buffer.count)
            if count < 0 { throw ServiceClientError.io(lastError()) }
            if count == 0 { break }
            answer.append(contentsOf: buffer[0..<count])
            if buffer[0..<count].contains(0x0A) { break }
        }
        guard let response = try? JSONDecoder().decode(ServiceResponse.self, from: answer) else {
            throw ServiceClientError.badAnswer
        }
        return response
    }

    private static func lastError() -> String { String(cString: strerror(errno)) }
}
