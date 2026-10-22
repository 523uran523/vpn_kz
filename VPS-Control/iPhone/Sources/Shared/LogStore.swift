import Foundation

final class LogStore {
    static let shared = LogStore()

    private let fileManager = FileManager.default
    private let maxFileBytes = 512 * 1024
    private let dateFormatter: DateFormatter

    private init() {
        dateFormatter = DateFormatter()
        dateFormatter.dateFormat = "yyyy-MM-dd"
        dateFormatter.locale = Locale(identifier: "en_US_POSIX")
    }

    var logsURL: URL {
        let documents = fileManager.urls(for: .documentDirectory, in: .userDomainMask)[0]
        let url = documents.appendingPathComponent("logs", isDirectory: true)
        try? fileManager.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    var extensionLogsURL: URL {
        let container = fileManager.containerURL(forSecurityApplicationGroupIdentifier: "group.local.kzvk.ios")
            ?? logsURL
        let url = container.appendingPathComponent("logs", isDirectory: true)
        try? fileManager.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    func append(_ line: String) {
        let timestamp = Self.timeFormatter.string(from: Date())
        write("[\(timestamp)] \(line)\n", to: currentFileURL(in: logsURL))
        cleanup()
    }

    func appendFromExtension(_ line: String) {
        let timestamp = Self.timeFormatter.string(from: Date())
        write("[\(timestamp)] \(line)\n", to: currentFileURL(in: extensionLogsURL))
    }

    func mergeExtensionLogs() {
        let source = extensionLogsURL
        guard let files = try? fileManager.contentsOfDirectory(at: source, includingPropertiesForKeys: nil) else { return }
        for file in files where file.pathExtension == "log" {
            guard let content = try? String(contentsOf: file, encoding: .utf8), !content.isEmpty else {
                try? fileManager.removeItem(at: file)
                continue
            }
            write(content, to: currentFileURL(in: logsURL))
            try? fileManager.removeItem(at: file)
        }
    }

    private var currentFileURL: URL { currentFileURL(in: logsURL) }

    private func currentFileURL(in directory: URL) -> URL {
        directory.appendingPathComponent("vktunnel-\(dateFormatter.string(from: Date())).log")
    }

    private func write(_ text: String, to url: URL) {
        guard let data = text.data(using: .utf8) else { return }
        if let handle = try? FileHandle(forWritingTo: url) {
            defer { try? handle.close() }
            let size = (try? handle.seekToEnd()) ?? 0
            if size < UInt64(maxFileBytes) {
                handle.write(data)
            }
        } else {
            try? data.write(to: url, options: .atomic)
        }
    }

    private func cleanup() {
        let today = dateFormatter.string(from: Date())
        guard let files = try? fileManager.contentsOfDirectory(at: logsURL, includingPropertiesForKeys: nil) else { return }
        for file in files where file.pathExtension == "log" {
            if !file.lastPathComponent.hasSuffix("\(today).log") {
                try? fileManager.removeItem(at: file)
            }
        }
    }

    private static let timeFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss"
        formatter.locale = Locale(identifier: "en_US_POSIX")
        return formatter
    }()
}
