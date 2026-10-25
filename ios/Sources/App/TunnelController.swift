import Foundation
import NetworkExtension
import Network

final class TunnelController {
    static let shared = TunnelController()

    private(set) var manager: NETunnelProviderManager?
    private let monitor = NWPathMonitor()
    private var monitorStarted = false

    var onStatusChanged: ((NEVPNStatus) -> Void)?
    var onNetworkChanged: (() -> Void)?

    private init() {}

    var status: NEVPNStatus { manager?.connection.status ?? .invalid }

    var isActive: Bool {
        switch status {
        case .connected, .connecting, .reasserting, .disconnecting:
            return true
        default:
            return false
        }
    }

    func prepare(completion: @escaping (Bool) -> Void) {
        NETunnelProviderManager.loadAllFromPreferences { managers, _ in
            let manager = managers?.first
                ?? NETunnelProviderManager()
            manager.localizedDescription = "VK Tunnel"
            let proto = NETunnelProviderProtocol()
            proto.providerBundleIdentifier = "local.kzvk.ios.tunnel"
            proto.serverAddress = "VK Tunnel"
            manager.protocolConfiguration = proto
            manager.isEnabled = true
            manager.saveToPreferences { error in
                if error == nil {
                    manager.loadFromPreferences { _ in
                        self.manager = manager
                        self.observe(manager)
                        completion(true)
                    }
                } else {
                    completion(false)
                }
            }
        }
    }

    private func observe(_ manager: NETunnelProviderManager) {
        NotificationCenter.default.removeObserver(self, name: .NEVPNStatusDidChange, object: nil)
        NotificationCenter.default.addObserver(
            forName: .NEVPNStatusDidChange,
            object: manager.connection,
            queue: .main
        ) { [weak self] _ in
            self?.onStatusChanged?(manager.connection.status)
        }
    }

    func start(mode: TunnelMode, completion: ((Error?) -> Void)? = nil) {
        guard let manager = manager, let session = manager.connection as? NETunnelProviderSession else {
            completion?(NSError(domain: "VKTunnel", code: -1))
            return
        }
        manager.protocolConfiguration = protocolConfiguration(mode: mode)
        manager.saveToPreferences { error in
            guard error == nil else {
                completion?(error)
                return
            }
            ProfileStore.shared.currentMode = mode
            do {
                try session.startVPNTunnel()
                LogStore.shared.append("connect mode \(mode.rawValue)")
                completion?(nil)
            } catch {
                completion?(error)
            }
        }
    }

    func switchMode(to mode: TunnelMode) {
        guard let session = manager?.connection as? NETunnelProviderSession else { return }
        let message = try? JSONSerialization.data(withJSONObject: ["mode": mode.rawValue])
        session.sendProviderMessage(message ?? Data()) { _ in }
        ProfileStore.shared.currentMode = mode
        LogStore.shared.append("auto switch to \(mode.rawValue)")
    }

    func stop() {
        manager?.connection.stopVPNTunnel()
        LogStore.shared.append("stopped")
    }

    func requestStats(completion: @escaping (String, Int64, Int64) -> Void) {
        guard let session = manager?.connection as? NETunnelProviderSession, isActive else {
            completion("stopped", 0, 0)
            return
        }
        session.sendProviderMessage("status".data(using: .utf8)!) { response in
            guard let response = response,
                  let json = try? JSONSerialization.jsonObject(with: response) as? [String: Any] else {
                completion("unknown", 0, 0)
                return
            }
            completion(
                json["state"] as? String ?? "unknown",
                (json["rx"] as? NSNumber)?.int64Value ?? 0,
                (json["tx"] as? NSNumber)?.int64Value ?? 0
            )
        }
    }

    private func protocolConfiguration(mode: TunnelMode) -> NETunnelProviderProtocol {
        let proto = NETunnelProviderProtocol()
        proto.providerBundleIdentifier = "local.kzvk.ios.tunnel"
        proto.serverAddress = "VK Tunnel"
        proto.providerConfiguration = ["mode": mode.rawValue]
        return proto
    }

    func startNetworkMonitor() {
        guard !monitorStarted else { return }
        monitorStarted = true
        monitor.pathUpdateHandler = { [weak self] path in
            DispatchQueue.main.async {
                self?.onNetworkChanged?()
                guard ProfileStore.shared.autoMode, let self = self, !self.isActive else { return }
                let desired: TunnelMode = path.usesInterfaceType(.wifi) || path.usesInterfaceType(.wiredEthernet) ? .kz : .vk
                if desired != ProfileStore.shared.currentMode, ProfileStore.shared.hasProfile(for: desired) {
                    ProfileStore.shared.currentMode = desired
                    LogStore.shared.append("auto mode select \(desired.rawValue)")
                }
            }
        }
        monitor.start(queue: DispatchQueue(label: "vktunnel.path"))
    }

    var autoDesiredMode: TunnelMode {
        let path = monitor.currentPath
        return path.usesInterfaceType(.wifi) || path.usesInterfaceType(.wiredEthernet) ? .kz : .vk
    }

    var wifiConnected: Bool { autoDesiredMode == .kz }

    func autoTargetMode() -> TunnelMode {
        let desired = autoDesiredMode
        if ProfileStore.shared.hasProfile(for: desired) { return desired }
        let fallback: TunnelMode = desired == .kz ? .vk : .kz
        return ProfileStore.shared.hasProfile(for: fallback) ? fallback : desired
    }
}
