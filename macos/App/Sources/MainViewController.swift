import AppKit

final class MacMainViewController: NSViewController {
    private let brandLabel = NSTextField(labelWithString: "KZ VPN")
    private let gearButton = NSButton()
    private let powerButton = MacPowerButtonView()
    private let powerLabel = NSTextField(labelWithString: "ВКЛЮЧИТЬ")
    private let modeSwitch = MacModeSwitchView()
    private let claudeButton = NSButton()
    private let claudeDot = NSView()
    private var claudeWidthConstraint: NSLayoutConstraint!
    private var claudeSpacingConstraint: NSLayoutConstraint!

    private let statusDot = NSView()
    private let statusLabel = NSTextField(labelWithString: "VPN выключен")
    private let detailLabel = NSTextField(labelWithString: "Выберите режим и нажмите для запуска")
    private let rxValueLabel = NSTextField(labelWithString: "—")
    private let rxMetaLabel = NSTextField(labelWithString: "Мбит/с · текущий")
    private let txValueLabel = NSTextField(labelWithString: "—")
    private let txMetaLabel = NSTextField(labelWithString: "Мбит/с · текущий")

    private var daemonProcess: Process?
    private var pollTimer: Timer?
    private var tunnelState: MacTunnelState = .off
    private var lastErrorText = ""

    override func loadView() {
        let root = NSView(frame: NSRect(x: 0, y: 0, width: 422, height: 624))
        root.wantsLayer = true
        let grad = CAGradientLayer()
        grad.colors = [MacTheme.backgroundTop.cgColor, MacTheme.backgroundBottom.cgColor]
        grad.frame = root.bounds
        grad.autoresizingMask = [.layerWidthSizable, .layerHeightSizable]
        root.layer = grad
        self.view = root
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        buildUI()
        refresh()
        pollTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            self?.pollDaemonStatus()
        }
    }

    deinit {
        pollTimer?.invalidate()
        stopDaemon()
    }

    private func buildUI() {
        brandLabel.font = .systemFont(ofSize: 18, weight: .bold)
        brandLabel.textColor = MacTheme.textPrimary
        brandLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(brandLabel)

        configureSquareButton(gearButton, symbolName: "gearshape.fill", tooltip: "Настройки")
        gearButton.target = self
        gearButton.action = #selector(openSettingsSheet)
        view.addSubview(gearButton)

        powerButton.translatesAutoresizingMaskIntoConstraints = false
        powerButton.onToggle = { [weak self] in self?.toggleConnection() }
        view.addSubview(powerButton)

        powerLabel.font = .systemFont(ofSize: 11, weight: .semibold)
        powerLabel.textColor = MacTheme.textSecondary
        powerLabel.alignment = .center
        powerLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(powerLabel)

        modeSwitch.translatesAutoresizingMaskIntoConstraints = false
        modeSwitch.onModeSelected = { [weak self] mode in
            MacSettingsStore.shared.currentMode = mode
            self?.lastErrorText = ""
            if self?.tunnelState == .error { self?.tunnelState = .off }
            self?.refresh()
        }
        view.addSubview(modeSwitch)

        configureSquareButton(claudeButton, symbolName: "cpu", tooltip: "Claude")
        claudeButton.target = self
        claudeButton.action = #selector(toggleClaudeWatchInfo)
        claudeDot.wantsLayer = true
        claudeDot.layer?.cornerRadius = 3.5
        claudeDot.translatesAutoresizingMaskIntoConstraints = false
        claudeButton.addSubview(claudeDot)
        view.addSubview(claudeButton)

        let statusRow = NSStackView()
        statusRow.orientation = .horizontal
        statusRow.alignment = .centerY
        statusRow.spacing = 8
        statusRow.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(statusRow)

        statusDot.wantsLayer = true
        statusDot.layer?.cornerRadius = 3.5
        statusDot.translatesAutoresizingMaskIntoConstraints = false
        statusRow.addArrangedSubview(statusDot)

        statusLabel.font = .systemFont(ofSize: 17, weight: .bold)
        statusLabel.textColor = MacTheme.textPrimary
        statusRow.addArrangedSubview(statusLabel)

        detailLabel.font = .systemFont(ofSize: 12, weight: .regular)
        detailLabel.textColor = MacTheme.textSecondary
        detailLabel.alignment = .center
        detailLabel.lineBreakMode = .byWordWrapping
        detailLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(detailLabel)

        let statsRow = NSStackView()
        statsRow.orientation = .horizontal
        statsRow.distribution = .fillEqually
        statsRow.spacing = 14
        statsRow.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(statsRow)

        statsRow.addArrangedSubview(makeStatCard(title: "↓  ПРИЁМ", valueLabel: rxValueLabel, metaLabel: rxMetaLabel))
        statsRow.addArrangedSubview(makeStatCard(title: "↑  ПЕРЕДАЧА", valueLabel: txValueLabel, metaLabel: txMetaLabel))

        claudeWidthConstraint = claudeButton.widthAnchor.constraint(equalToConstant: 44)
        claudeSpacingConstraint = claudeButton.leadingAnchor.constraint(equalTo: modeSwitch.trailingAnchor, constant: 10)

        NSLayoutConstraint.activate([
            brandLabel.topAnchor.constraint(equalTo: view.topAnchor, constant: 24),
            brandLabel.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),

            gearButton.centerYAnchor.constraint(equalTo: brandLabel.centerYAnchor),
            gearButton.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            gearButton.widthAnchor.constraint(equalToConstant: 44),
            gearButton.heightAnchor.constraint(equalToConstant: 44),

            powerButton.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            powerButton.topAnchor.constraint(equalTo: gearButton.bottomAnchor, constant: 28),
            powerButton.widthAnchor.constraint(equalToConstant: 174),
            powerButton.heightAnchor.constraint(equalToConstant: 174),

            powerLabel.topAnchor.constraint(equalTo: powerButton.bottomAnchor, constant: 4),
            powerLabel.centerXAnchor.constraint(equalTo: view.centerXAnchor),

            modeSwitch.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            modeSwitch.topAnchor.constraint(equalTo: powerLabel.bottomAnchor, constant: 28),
            modeSwitch.heightAnchor.constraint(equalToConstant: 44),

            claudeSpacingConstraint,
            claudeButton.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            claudeButton.centerYAnchor.constraint(equalTo: modeSwitch.centerYAnchor),
            claudeButton.heightAnchor.constraint(equalToConstant: 44),
            claudeWidthConstraint,

            claudeDot.topAnchor.constraint(equalTo: claudeButton.topAnchor, constant: 7),
            claudeDot.trailingAnchor.constraint(equalTo: claudeButton.trailingAnchor, constant: -7),
            claudeDot.widthAnchor.constraint(equalToConstant: 7),
            claudeDot.heightAnchor.constraint(equalToConstant: 7),

            statusDot.widthAnchor.constraint(equalToConstant: 7),
            statusDot.heightAnchor.constraint(equalToConstant: 7),
            statusRow.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            statusRow.topAnchor.constraint(equalTo: modeSwitch.bottomAnchor, constant: 24),

            detailLabel.topAnchor.constraint(equalTo: statusRow.bottomAnchor, constant: 7),
            detailLabel.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            detailLabel.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),

            statsRow.topAnchor.constraint(equalTo: detailLabel.bottomAnchor, constant: 20),
            statsRow.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            statsRow.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            statsRow.bottomAnchor.constraint(lessThanOrEqualTo: view.bottomAnchor, constant: -24)
        ])
    }

    private func configureSquareButton(_ button: NSButton, symbolName: String, tooltip: String) {
        button.isBordered = false
        button.title = ""
        button.toolTip = tooltip
        button.image = NSImage(systemSymbolName: symbolName, accessibilityDescription: tooltip)
        button.contentTintColor = MacTheme.gearTint
        button.wantsLayer = true
        button.layer?.cornerRadius = 13
        button.layer?.borderWidth = 1
        button.layer?.borderColor = MacTheme.stroke.cgColor
        button.layer?.backgroundColor = MacTheme.cardBottom.cgColor
        button.translatesAutoresizingMaskIntoConstraints = false
    }

    private func makeStatCard(title: String, valueLabel: NSTextField, metaLabel: NSTextField) -> NSView {
        let card = NSView()
        card.wantsLayer = true
        card.layer?.cornerRadius = 14
        card.layer?.borderWidth = 1
        card.layer?.borderColor = MacTheme.rowStroke.cgColor
        card.layer?.backgroundColor = MacTheme.cardBottom.cgColor

        let head = NSTextField(labelWithString: title)
        head.font = .systemFont(ofSize: 10.5, weight: .semibold)
        head.textColor = MacTheme.textSecondary
        head.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(head)

        valueLabel.font = .monospacedDigitSystemFont(ofSize: 20, weight: .bold)
        valueLabel.textColor = MacTheme.textPrimary
        valueLabel.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(valueLabel)

        metaLabel.font = .systemFont(ofSize: 10.5, weight: .regular)
        metaLabel.textColor = MacTheme.textSecondary
        metaLabel.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(metaLabel)

        NSLayoutConstraint.activate([
            head.topAnchor.constraint(equalTo: card.topAnchor, constant: 13),
            head.leadingAnchor.constraint(equalTo: card.leadingAnchor, constant: 13),
            head.trailingAnchor.constraint(equalTo: card.trailingAnchor, constant: -13),
            valueLabel.topAnchor.constraint(equalTo: head.bottomAnchor, constant: 5),
            valueLabel.leadingAnchor.constraint(equalTo: card.leadingAnchor, constant: 13),
            valueLabel.trailingAnchor.constraint(equalTo: card.trailingAnchor, constant: -13),
            metaLabel.topAnchor.constraint(equalTo: valueLabel.bottomAnchor, constant: 2),
            metaLabel.leadingAnchor.constraint(equalTo: card.leadingAnchor, constant: 13),
            metaLabel.trailingAnchor.constraint(equalTo: card.trailingAnchor, constant: -13),
            metaLabel.bottomAnchor.constraint(equalTo: card.bottomAnchor, constant: -13)
        ])
        return card
    }

    private func refresh() {
        let store = MacSettingsStore.shared
        let watch = store.claudeWatch
        let mode = store.currentMode

        // Hide the Claude button and reclaim full ModeSwitch width whenever ClaudeWatch is disabled.
        claudeButton.isHidden = !watch
        claudeWidthConstraint.constant = watch ? 44 : 0
        claudeSpacingConstraint.constant = watch ? 10 : 0
        if watch {
            let claudeUp = store.isClaudeRunning()
            claudeDot.layer?.backgroundColor = (claudeUp ? MacTheme.greenTop : MacTheme.textSecondary).cgColor
        }

        powerButton.mode = mode
        powerButton.state = tunnelState
        modeSwitch.selectedMode = mode
        modeSwitch.kzAvailable = store.hasKzProfile
        modeSwitch.vkAvailable = store.hasVkProfile
        modeSwitch.connected = tunnelState == .on

        switch tunnelState {
        case .off:
            powerLabel.stringValue = "ВКЛЮЧИТЬ"
            statusDot.layer?.backgroundColor = MacTheme.textSecondary.cgColor
            statusLabel.stringValue = "VPN выключен"
            detailLabel.textColor = MacTheme.textSecondary
            detailLabel.stringValue = watch
                ? "Ожидание запуска Claude или ручного включения"
                : "Выберите режим и нажмите для запуска"
            rxValueLabel.stringValue = "—"
            txValueLabel.stringValue = "—"
            rxMetaLabel.stringValue = "Мбит/с · текущий"
            txMetaLabel.stringValue = "Мбит/с · текущий"

        case .connecting:
            powerLabel.stringValue = "ОТКЛЮЧИТЬ"
            statusDot.layer?.backgroundColor = NSColor.systemOrange.cgColor
            statusLabel.stringValue = "Подключение \(mode.rawValue)…"
            detailLabel.textColor = MacTheme.textSecondary
            detailLabel.stringValue = mode == .kz ? "Запуск sing-box (KZ)…" : "Запуск VK-туннеля…"

        case .on:
            powerLabel.stringValue = "ОТКЛЮЧИТЬ"
            statusDot.layer?.backgroundColor = MacTheme.greenTop.cgColor
            statusLabel.stringValue = "\(mode.rawValue) · туннель запущен"
            detailLabel.textColor = MacTheme.textSecondary
            if mode == .kz {
                detailLabel.stringValue = watch && store.isClaudeRunning()
                    ? "Трафик через KZ · Claude защищён"
                    : "Трафик направлен через защищённый KZ-канал"
            } else {
                detailLabel.stringValue = "Режим VK · туннель активен"
            }

        case .error:
            powerLabel.stringValue = "ВКЛЮЧИТЬ"
            statusDot.layer?.backgroundColor = MacTheme.errorTint.cgColor
            statusLabel.stringValue = "Ошибка подключения \(mode.rawValue)"
            detailLabel.textColor = MacTheme.errorTint
            detailLabel.stringValue = lastErrorText.isEmpty ? "Проверьте профиль и helper macos-kz" : lastErrorText
            rxValueLabel.stringValue = "—"
            txValueLabel.stringValue = "—"
            rxMetaLabel.stringValue = "Мбит/с · текущий"
            txMetaLabel.stringValue = "Мбит/с · текущий"
        }
    }

    private func toggleConnection() {
        if tunnelState == .on || tunnelState == .connecting {
            stopDaemon()
            tunnelState = .off
            refresh()
            return
        }
        startDaemon(mode: MacSettingsStore.shared.currentMode)
    }

    private func startDaemon(mode: MacTunnelMode) {
        let store = MacSettingsStore.shared
        let cfgPath = mode == .kz ? store.kzConfigPath : store.vkConfigPath
        guard FileManager.default.fileExists(atPath: cfgPath) else {
            tunnelState = .error
            lastErrorText = "Нет профиля \(mode.rawValue) · активируйте ключ или загрузите JSON в Настройках"
            refresh()
            return
        }
        guard let helper = findHelperBinary() else {
            tunnelState = .error
            lastErrorText = "Не найден helper macos-kz в Contents/MacOS/ или /usr/local/bin"
            refresh()
            return
        }
        let engineName = mode == .kz ? "sing-box" : "kz-vk-full-transport"
        if findCoreBinary(named: engineName, helperPath: helper) == nil {
            tunnelState = .error
            lastErrorText = "Не найден бинарник \(engineName) рядом с macos-kz"
            refresh()
            return
        }

        let helperArgs = [
            "-mode", mode.rawValue.lowercased(),
            "-config", cfgPath,
            "-status-addr", "127.0.0.1:18443"
        ]

        if geteuid() == 0 {
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: helper)
            proc.arguments = helperArgs
            proc.terminationHandler = { [weak self] finished in
                DispatchQueue.main.async {
                    guard let self = self else { return }
                    self.daemonProcess = nil
                    if finished.terminationStatus != 0 && self.tunnelState != .off {
                        self.tunnelState = .error
                        self.lastErrorText = "Ядро завершилось с кодом \(finished.terminationStatus)"
                    } else if self.tunnelState != .error {
                        self.tunnelState = .off
                    }
                    self.refresh()
                }
            }
            do {
                try proc.run()
                daemonProcess = proc
                tunnelState = .connecting
                lastErrorText = ""
                refresh()
            } catch {
                tunnelState = .error
                lastErrorText = error.localizedDescription
                refresh()
            }
            return
        }

        // Standard GUI launch: request macOS administrator privilege once so sing-box/utun can bind routes.
        let quotedCmd = ([helper] + helperArgs).map(shellQuote).joined(separator: " ")
        let escapedShell = appleScriptEscape("\(quotedCmd) >/tmp/kzvpn-helper.log 2>&1 &")
        let source = "do shell script \"\(escapedShell)\" with administrator privileges"
        guard let script = NSAppleScript(source: source) else {
            tunnelState = .error
            lastErrorText = "Не удалось подготовить запрос прав администратора"
            refresh()
            return
        }

        tunnelState = .connecting
        lastErrorText = ""
        refresh()

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            var errorInfo: NSDictionary?
            script.executeAndReturnError(&errorInfo)
            DispatchQueue.main.async {
                guard let self = self else { return }
                if let err = errorInfo {
                    let msg = (err[NSAppleScript.errorMessage] as? String) ?? "Отказ в правах администратора"
                    self.tunnelState = .error
                    self.lastErrorText = msg
                    self.refresh()
                } else {
                    self.pollDaemonStatus()
                }
            }
        }
    }

    private func stopDaemon() {
        if let url = URL(string: "http://127.0.0.1:18443/stop") {
            var req = URLRequest(url: url)
            req.httpMethod = "POST"
            req.timeoutInterval = 2
            URLSession.shared.dataTask(with: req).resume()
        }
        if let proc = daemonProcess, proc.isRunning {
            proc.interrupt()
        }
        daemonProcess = nil
    }

    func shutdownSynchronously() {
        guard tunnelState == .on || tunnelState == .connecting || daemonProcess?.isRunning == true else { return }
        if let url = URL(string: "http://127.0.0.1:18443/stop") {
            var req = URLRequest(url: url)
            req.httpMethod = "POST"
            req.timeoutInterval = 0.5
            let sem = DispatchSemaphore(value: 0)
            URLSession.shared.dataTask(with: req) { _, _, _ in sem.signal() }.resume()
            _ = sem.wait(timeout: .now() + .milliseconds(450))
        }
        if let proc = daemonProcess, proc.isRunning {
            proc.interrupt()
        }
        daemonProcess = nil
    }

    private func shellQuote(_ value: String) -> String {
        "'" + value.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    private func appleScriptEscape(_ value: String) -> String {
        value
            .replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "\"", with: "\\\"")
    }

    private func findHelperBinary() -> String? {
        let candidates = [
            Bundle.main.bundleURL.appendingPathComponent("Contents/MacOS/macos-kz").path,
            "/opt/homebrew/bin/macos-kz",
            "/usr/local/bin/macos-kz"
        ]
        return candidates.first { FileManager.default.isExecutableFile(atPath: $0) }
    }

    private func findCoreBinary(named name: String, helperPath: String) -> String? {
        let helperDir = URL(fileURLWithPath: helperPath).deletingLastPathComponent().path
        let candidates = [
            helperDir + "/" + name,
            Bundle.main.bundleURL.appendingPathComponent("Contents/MacOS/\(name)").path,
            "/opt/homebrew/bin/\(name)",
            "/usr/local/bin/\(name)"
        ]
        return candidates.first { FileManager.default.isExecutableFile(atPath: $0) }
    }

    private func pollDaemonStatus() {
        let shouldPoll = daemonProcess?.isRunning == true || tunnelState == .connecting || tunnelState == .on
        guard shouldPoll,
              let url = URL(string: "http://127.0.0.1:18443/status") else { return }
        URLSession.shared.dataTask(with: url) { [weak self] data, _, err in
            guard let data = data,
                  let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                if err != nil {
                    DispatchQueue.main.async {
                        guard let self = self else { return }
                        if self.tunnelState == .on {
                            self.tunnelState = .off
                            self.refresh()
                        }
                    }
                }
                return
            }
            DispatchQueue.main.async {
                guard let self = self else { return }
                let stateStr = json["state"] as? String ?? "idle"
                let rxBps = (json["rx_bps"] as? NSNumber)?.int64Value ?? 0
                let txBps = (json["tx_bps"] as? NSNumber)?.int64Value ?? 0
                let rxBytes = (json["rx_bytes"] as? NSNumber)?.int64Value ?? 0
                let txBytes = (json["tx_bytes"] as? NSNumber)?.int64Value ?? 0
                if stateStr == "connected" {
                    self.tunnelState = .on
                    self.rxValueLabel.stringValue = self.formatMbps(rxBps)
                    self.txValueLabel.stringValue = self.formatMbps(txBps)
                    self.rxMetaLabel.stringValue = "Мбит/с · \(self.formatBytes(rxBytes))"
                    self.txMetaLabel.stringValue = "Мбит/с · \(self.formatBytes(txBytes))"
                } else if stateStr == "error" {
                    self.tunnelState = .error
                    self.lastErrorText = json["code"] as? String ?? "Ошибка туннеля"
                } else if stateStr == "idle" && self.tunnelState == .on {
                    self.tunnelState = .off
                }
                self.refresh()
            }
        }.resume()
    }

    private func formatMbps(_ bps: Int64) -> String {
        let mbps = Double(bps) * 8.0 / 1_000_000.0
        return String(format: "%.2f", locale: Locale(identifier: "ru_RU"), mbps)
    }

    private func formatBytes(_ total: Int64) -> String {
        if total < 1024 { return "\(total) Б" }
        if total < 1_048_576 { return String(format: "%.1f КБ", Double(total) / 1024.0) }
        return String(format: "%.1f МБ", Double(total) / 1_048_576.0)
    }

    @objc private func toggleClaudeWatchInfo() {
        let alert = NSAlert()
        alert.messageText = "Слежение за Claude"
        alert.informativeText = MacSettingsStore.shared.isClaudeRunning()
            ? "Процесс Claude активен — при включённом слежении VPN поднимается автоматически."
            : "Процесс Claude не обнаружен. Отключить кнопку с главного экрана можно в Настройках."
        alert.runModal()
    }

    @objc private func openSettingsSheet() {
        let sheet = SettingsSheetController()
        sheet.onChanged = { [weak self] in
            self?.refresh()
        }
        presentAsSheet(sheet)
    }
}
