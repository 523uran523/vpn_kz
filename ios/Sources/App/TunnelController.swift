import Foundation
import NetworkExtension
import Network

final class TunnelController {
    static let shared = TunnelController()

    private(set) var manager: NETunnelProviderManager?
    private let monitor = NWPathMonitor()
    private var monitorStarted = false

    private var lastRxBytes: Int64 = 0
    private var lastTxBytes: Int64 = 0
    private var lastSampleAt: Date?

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
            let manager = managers?.first ?? NETunnelProviderManager()
            manager.localizedDescription = "KZ VPN"
            let existingProto = manager.protocolConfiguration as? NETunnelProviderProtocol
            let needsConfig = existingProto?.providerBundleIdentifier != "local.kzvk.ios.tunnel"
            if needsConfig {
                let proto = NETunnelProviderProtocol()
                proto.providerBundleIdentifier = "local.kzvk.ios.tunnel"
                proto.serverAddress = "KZ VPN"
                proto.providerConfiguration = ["mode": ProfileStore.shared.currentMode.rawValue]
                manager.protocolConfiguration = proto
            }
            if !needsConfig && manager.isEnabled && self.manager != nil {
                self.observe(manager)
                completion(true)
                return
            }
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
            guard let self = self else { return }
            if manager.connection.status == .disconnected || manager.connection.status == .invalid {
                self.lastRxBytes = 0
                self.lastTxBytes = 0
                self.lastSampleAt = nil
            }
            self.onStatusChanged?(manager.connection.status)
        }
    }

    func start(mode: TunnelMode, completion: ((Error?) -> Void)? = nil) {
        guard let manager = manager, let session = manager.connection as? NETunnelProviderSession else {
            completion?(NSError(domain: "KZVpn", code: -1))
            return
        }
        lastRxBytes = 0
        lastTxBytes = 0
        lastSampleAt = nil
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
        lastRxBytes = 0
        lastTxBytes = 0
        lastSampleAt = nil
        LogStore.shared.append("stopped")
    }

    func requestStats(completion: @escaping (_ state: String, _ code: String, _ rxTotal: Int64, _ txTotal: Int64, _ rxBps: Int64, _ txBps: Int64) -> Void) {
        guard let session = manager?.connection as? NETunnelProviderSession, isActive else {
            completion("stopped", "", 0, 0, 0, 0)
            return
        }
        session.sendProviderMessage("status".data(using: .utf8)!) { [weak self] response in
            guard let self = self,
                  let response = response,
                  let json = try? JSONSerialization.jsonObject(with: response) as? [String: Any] else {
                completion("unknown", "", 0, 0, 0, 0)
                return
            }
            let stateText = json["state"] as? String ?? "unknown"
            let errCode = json["code"] as? String ?? ""
            let rx = (json["rx"] as? NSNumber)?.int64Value ?? 0
            let tx = (json["tx"] as? NSNumber)?.int64Value ?? 0

            let now = Date()
            var rxBps: Int64 = 0
            var txBps: Int64 = 0
            if let prevAt = self.lastSampleAt {
                let dt = now.timeIntervalSince(prevAt)
                if dt >= 0.25 {
                    let drx = max(0, rx - self.lastRxBytes)
                    let dtx = max(0, tx - self.lastTxBytes)
                    rxBps = Int64(Double(drx) / dt)
                    txBps = Int64(Double(dtx) / dt)
                }
            }
            self.lastRxBytes = rx
            self.lastTxBytes = tx
            self.lastSampleAt = now
            completion(stateText, errCode, rx, tx, rxBps, txBps)
        }
    }

    private func protocolConfiguration(mode: TunnelMode) -> NETunnelProviderProtocol {
        let proto = NETunnelProviderProtocol()
        proto.providerBundleIdentifier = "local.kzvk.ios.tunnel"
        proto.serverAddress = "KZ VPN"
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
