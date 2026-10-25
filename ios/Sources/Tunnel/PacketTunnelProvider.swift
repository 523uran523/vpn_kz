import NetworkExtension
import Network

final class PacketTunnelProvider: NEPacketTunnelProvider {
    private let tunnel = TunnelRuntime()
    private let monitor = NWPathMonitor()
    private var monitorStarted = false

    override func startTunnel(options: [String: NSObject]?, completionHandler: @escaping (Error?) -> Void) {
        let mode = currentMode()
        LogStore.shared.appendFromExtension("tunnel start request \(mode.rawValue)")

        guard ProfileStore.shared.hasProfile(for: mode) else {
            fail(code: 10, message: "Профиль не найден", completion: completionHandler)
            return
        }
        guard let profile = ProfileStore.shared.preparedProfile(for: mode) else {
            fail(code: 11, message: "Профиль не читается", completion: completionHandler)
            return
        }
        let check = VKCore.shared.validate(profile: profile, mode: mode)
        guard check == 0 else {
            fail(code: Int(check), message: "Профиль не прошёл проверку", completion: completionHandler)
            return
        }

        let settings = tunnelNetworkSettings(for: mode)
        setTunnelNetworkSettings(settings) { [weak self] error in
            guard let self = self else { return }
            if let error = error {
                self.fail(code: 12, message: error.localizedDescription, completion: completionHandler)
                return
            }
            // TODO(darwin-on-mac): мост packetFlow -> Go-ядро (userspace TUN как в WireGuardKit).
            // Ядро получает читалку/писалку пакетов вместо fd: на iOS sandbox
            // utun создаёт только система и отдаёт через NEPacketTunnelProvider.
            let code = VKCore.shared.start(profile: profile, mode: mode)
            guard code == 0 else {
                self.fail(code: Int(code), message: "Ядро не запустилось", completion: completionHandler)
                return
            }
            LogStore.shared.appendFromExtension("tunnel up \(mode.rawValue)")
            self.startAutoWatch()
            completionHandler(nil)
        }
    }

    override func stopTunnel(with reason: NEProviderStopReason, completionHandler: @escaping () -> Void) {
        stopAutoWatch()
        VKCore.shared.stop()
        ProfileStore.shared.lastErrorCode = 0
        LogStore.shared.appendFromExtension("tunnel stop reason=\(reason.rawValue)")
        completionHandler()
    }

    override func handleAppMessage(_ messageData: Data, completionHandler: ((Data?) -> Void)?) {
        if let json = try? JSONSerialization.jsonObject(with: messageData) as? [String: String],
           let newModeRaw = json["mode"],
           let newMode = TunnelMode(rawValue: newModeRaw) {
            switchMode(to: newMode)
            completionHandler?(nil)
            return
        }
        let status = VKCore.shared.status()
        let payload: [String: Any] = [
            "state": status?.state ?? "unknown",
            "rx": status?.rx ?? 0,
            "tx": status?.tx ?? 0,
            "mode": currentMode().rawValue
        ]
        let data = try? JSONSerialization.data(withJSONObject: payload)
        completionHandler?(data)
    }

    private func currentMode() -> TunnelMode {
        guard let proto = protocolConfiguration as? NETunnelProviderProtocol,
              let raw = proto.providerConfiguration?["mode"] as? String,
              let mode = TunnelMode(rawValue: raw) else {
            return ProfileStore.shared.currentMode
        }
        return mode
    }

    private func tunnelNetworkSettings(for mode: TunnelMode) -> NEPacketTunnelNetworkSettings {
        let settings = NEPacketTunnelNetworkSettings(tunnelRemoteAddress: "10.0.0.1")
        let ipv4 = NEIPv4Settings(addresses: [mode == .kz ? "172.19.0.1" : "10.77.77.2"], subnetMasks: [mode == .kz ? "255.255.255.252" : "255.255.255.0"])
        ipv4.includedRoutes = [NEIPv4Route.default()]
        settings.ipv4Settings = ipv4
        if mode == .kz {
            settings.dnsSettings = NEDNSSettings(servers: ["172.19.0.2"])
        }
        settings.mtu = 1500
        return settings
    }

    private func startAutoWatch() {
        guard !monitorStarted else { return }
        monitorStarted = true
        monitor.pathUpdateHandler = { [weak self] path in
            guard let self = self, ProfileStore.shared.autoMode else { return }
            let desired: TunnelMode = path.usesInterfaceType(.wifi) || path.usesInterfaceType(.wiredEthernet) ? .kz : .vk
            guard desired != self.currentMode(), ProfileStore.shared.hasProfile(for: desired) else { return }
            self.switchMode(to: desired)
        }
        monitor.start(queue: DispatchQueue(label: "vktunnel.extension.path"))
    }

    private func stopAutoWatch() {
        guard monitorStarted else { return }
        monitorStarted = false
        monitor.cancel()
    }

    private func switchMode(to mode: TunnelMode) {
        guard mode != currentMode(), ProfileStore.shared.hasProfile(for: mode) else { return }
        LogStore.shared.appendFromExtension("auto switch to \(mode.rawValue)")
        stopAutoWatch()
        VKCore.shared.stop()
        guard let profile = ProfileStore.shared.preparedProfile(for: mode) else { return }
        ProfileStore.shared.currentMode = mode
        let code = VKCore.shared.start(profile: profile, mode: mode)
        if code == 0 {
            LogStore.shared.appendFromExtension("tunnel up \(mode.rawValue)")
            startAutoWatch()
        } else {
            ProfileStore.shared.lastErrorCode = Int(code)
            LogStore.shared.appendFromExtension("error code \(code)")
        }
    }

    private func fail(code: Int, message: String, completion: @escaping (Error?) -> Void) {
        ProfileStore.shared.lastErrorCode = code
        LogStore.shared.appendFromExtension("error code \(code)")
        completion(NSError(domain: "VKTunnel", code: code, userInfo: [NSLocalizedDescriptionKey: message]))
    }
}
