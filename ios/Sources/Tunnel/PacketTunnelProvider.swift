import NetworkExtension
import Network

private weak var activeTunnelProvider: PacketTunnelProvider?

private func applePacketWriterCallback(data: UnsafeRawPointer?, length: Int32, family: Int32) {
    guard let data = data, length > 0, let provider = activeTunnelProvider else { return }
    let packet = Data(bytes: data, count: Int(length))
    let proto = NSNumber(value: family)
    provider.writePacketFromGo(packet, protocolNumber: proto)
}

final class PacketTunnelProvider: NEPacketTunnelProvider {
    private let monitor = NWPathMonitor()
    private var monitorStarted = false
    private var packetPumpActive = false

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

            activeTunnelProvider = self
            VKCore.shared.setPacketWriter(applePacketWriterCallback)
            let tunFd = self.resolveTunnelFd()
            let code = VKCore.shared.start(fd: tunFd, profile: profile, mode: mode)
            guard code == 0 else {
                VKCore.shared.setPacketWriter(nil)
                activeTunnelProvider = nil
                self.fail(code: Int(code), message: "Ядро не запустилось", completion: completionHandler)
                return
            }
            if tunFd <= 0 {
                self.startPacketPump()
            }
            LogStore.shared.appendFromExtension("tunnel up \(mode.rawValue)")
            self.startAutoWatch()
            completionHandler(nil)
        }
    }

    override func stopTunnel(with reason: NEProviderStopReason, completionHandler: @escaping () -> Void) {
        stopAutoWatch()
        packetPumpActive = false
        VKCore.shared.stop()
        VKCore.shared.setPacketWriter(nil)
        activeTunnelProvider = nil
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
            "code": status?.code ?? "",
            "rx": status?.rx ?? 0,
            "tx": status?.tx ?? 0,
            "mode": currentMode().rawValue
        ]
        let data = try? JSONSerialization.data(withJSONObject: payload)
        completionHandler?(data)
    }

    fileprivate func writePacketFromGo(_ packet: Data, protocolNumber: NSNumber) {
        packetFlow.writePackets([packet], withProtocols: [protocolNumber])
    }

    private func startPacketPump() {
        guard !packetPumpActive else { return }
        packetPumpActive = true
        pumpNextPackets()
    }

    private func pumpNextPackets() {
        guard packetPumpActive else { return }
        packetFlow.readPackets { [weak self] packets, _ in
            guard let self = self, self.packetPumpActive else { return }
            for pkt in packets {
                VKCore.shared.pushPacket(pkt)
            }
            self.pumpNextPackets()
        }
    }

    private func resolveTunnelFd() -> Int32 {
        if packetFlow.responds(to: NSSelectorFromString("socket")),
           let fd = packetFlow.value(forKeyPath: "socket.fileDescriptor") as? Int32, fd > 0 {
            return fd
        }
        return VKCore.shared.findUtunFd()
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
        let cfg = ProfileStore.shared.extractTunnelNetworkConfig(for: mode)
        let settings = NEPacketTunnelNetworkSettings(tunnelRemoteAddress: "10.0.0.1")
        let ipv4 = NEIPv4Settings(addresses: [cfg.address], subnetMasks: [cfg.subnetMask])
        ipv4.includedRoutes = [NEIPv4Route.default()]
        settings.ipv4Settings = ipv4
        if !cfg.dnsServers.isEmpty {
            settings.dnsSettings = NEDNSSettings(servers: cfg.dnsServers)
        }
        settings.mtu = NSNumber(value: cfg.mtu)
        return settings
    }

    private func startAutoWatch() {
        guard !monitorStarted else { return }
        monitorStarted = true
        monitor.pathUpdateHandler = { [weak self] path in
            guard let self = self else { return }
            VKCore.shared.pathChanged()
            guard ProfileStore.shared.autoMode else { return }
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
        packetPumpActive = false
        VKCore.shared.stop()
        guard let profile = ProfileStore.shared.preparedProfile(for: mode) else {
            ProfileStore.shared.lastErrorCode = 11
            cancelTunnelWithError(NSError(domain: "VKTunnel", code: 11, userInfo: [NSLocalizedDescriptionKey: "Профиль не читается"]))
            return
        }
        ProfileStore.shared.currentMode = mode
        let settings = tunnelNetworkSettings(for: mode)
        setTunnelNetworkSettings(settings) { [weak self] error in
            guard let self = self else { return }
            if let error = error {
                ProfileStore.shared.lastErrorCode = 12
                LogStore.shared.appendFromExtension("switchMode settings error \(error.localizedDescription)")
                self.cancelTunnelWithError(error)
                return
            }
            let tunFd = self.resolveTunnelFd()
            let code = VKCore.shared.start(fd: tunFd, profile: profile, mode: mode)
            if code == 0 {
                if tunFd <= 0 {
                    self.startPacketPump()
                }
                LogStore.shared.appendFromExtension("tunnel up \(mode.rawValue)")
                self.startAutoWatch()
            } else {
                ProfileStore.shared.lastErrorCode = Int(code)
                LogStore.shared.appendFromExtension("error code \(code)")
                self.cancelTunnelWithError(NSError(domain: "VKTunnel", code: Int(code), userInfo: [NSLocalizedDescriptionKey: "Ядро не запустилось"]))
            }
        }
    }

    private func fail(code: Int, message: String, completion: @escaping (Error?) -> Void) {
        ProfileStore.shared.lastErrorCode = code
        LogStore.shared.appendFromExtension("error code \(code)")
        completion(NSError(domain: "VKTunnel", code: code, userInfo: [NSLocalizedDescriptionKey: message]))
    }
}
