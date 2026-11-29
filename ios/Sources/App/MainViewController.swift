import UIKit
import NetworkExtension

final class MainViewController: UIViewController {
    private let titleLabel = UILabel()
    private let gearButton = UIButton(type: .system)
    private let powerButton = PowerButtonView()
    private let powerLabel = UILabel()
    private let modeSwitch = ModeSwitchView()
    private let statusDot = UIView()
    private let statusLabel = UILabel()
    private let detailLabel = UILabel()
    private let rxValueLabel = UILabel()
    private let rxMetaLabel = UILabel()
    private let txValueLabel = UILabel()
    private let txMetaLabel = UILabel()

    private var statsTimer: Timer?
    private var state: TunnelState = .idle
    private var lastErrorMessage: String?
    private var lastRxTotal: Int64 = 0
    private var lastTxTotal: Int64 = 0
    private var lastRxBps: Int64 = 0
    private var lastTxBps: Int64 = 0

    private enum TunnelState {
        case idle
        case connecting
        case active
        case error
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = Theme.background
        buildLayout()
        setupActions()
    }

    override func viewDidAppear(_ animated: Bool) {
        super.viewDidAppear(animated)
        TunnelController.shared.prepare { [weak self] _ in
            self?.refresh()
        }
        TunnelController.shared.startNetworkMonitor()
        startStatsTimer()
    }

    override func viewDidDisappear(_ animated: Bool) {
        super.viewDidDisappear(animated)
        statsTimer?.invalidate()
        statsTimer = nil
    }

    private func buildLayout() {
        titleLabel.text = "KZ VPN"
        titleLabel.font = .systemFont(ofSize: 18, weight: .bold)
        titleLabel.textColor = Theme.textPrimary
        titleLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(titleLabel)

        gearButton.setImage(UIImage(systemName: "gearshape.fill"), for: .normal)
        gearButton.tintColor = Theme.gearTint
        gearButton.backgroundColor = Theme.rowBottom
        gearButton.layer.cornerRadius = 14
        gearButton.layer.borderWidth = 1
        gearButton.layer.borderColor = Theme.stroke.cgColor
        gearButton.accessibilityLabel = "Настройки"
        gearButton.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(gearButton)

        let powerWrapper = UIView()
        powerWrapper.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(powerWrapper)

        powerButton.translatesAutoresizingMaskIntoConstraints = false
        powerWrapper.addSubview(powerButton)

        powerLabel.text = "ВКЛЮЧИТЬ"
        powerLabel.font = .systemFont(ofSize: 11, weight: .semibold)
        powerLabel.textColor = Theme.textSecondary
        powerLabel.textAlignment = .center
        powerLabel.translatesAutoresizingMaskIntoConstraints = false
        powerWrapper.addSubview(powerLabel)

        modeSwitch.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(modeSwitch)

        let statusRow = UIStackView()
        statusRow.axis = .horizontal
        statusRow.alignment = .center
        statusRow.spacing = 8
        statusRow.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(statusRow)

        statusDot.layer.cornerRadius = 3.5
        statusDot.backgroundColor = Theme.textSecondary
        statusDot.translatesAutoresizingMaskIntoConstraints = false
        statusRow.addArrangedSubview(statusDot)

        statusLabel.font = .systemFont(ofSize: 17, weight: .bold)
        statusLabel.textColor = Theme.textPrimary
        statusLabel.text = "VPN выключен"
        statusRow.addArrangedSubview(statusLabel)

        detailLabel.font = .systemFont(ofSize: 12, weight: .regular)
        detailLabel.textColor = Theme.textSecondary
        detailLabel.textAlignment = .center
        detailLabel.numberOfLines = 2
        detailLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(detailLabel)

        let statsRow = UIStackView()
        statsRow.axis = .horizontal
        statsRow.distribution = .fillEqually
        statsRow.spacing = 14
        statsRow.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(statsRow)

        let rxCard = makeStatCard(heading: "↓  ПРИЁМ", valueLabel: rxValueLabel, metaLabel: rxMetaLabel)
        let txCard = makeStatCard(heading: "↑  ПЕРЕДАЧА", valueLabel: txValueLabel, metaLabel: txMetaLabel)
        statsRow.addArrangedSubview(rxCard)
        statsRow.addArrangedSubview(txCard)

        NSLayoutConstraint.activate([
            titleLabel.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor, constant: 16),
            titleLabel.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),

            gearButton.centerYAnchor.constraint(equalTo: titleLabel.centerYAnchor),
            gearButton.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            gearButton.widthAnchor.constraint(equalToConstant: 44),
            gearButton.heightAnchor.constraint(equalToConstant: 44),

            powerWrapper.topAnchor.constraint(equalTo: gearButton.bottomAnchor, constant: 8),
            powerWrapper.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            powerWrapper.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            powerWrapper.bottomAnchor.constraint(equalTo: modeSwitch.topAnchor, constant: -14),

            powerButton.centerXAnchor.constraint(equalTo: powerWrapper.centerXAnchor),
            powerButton.centerYAnchor.constraint(equalTo: powerWrapper.centerYAnchor, constant: -10),
            powerButton.widthAnchor.constraint(equalToConstant: 204),
            powerButton.heightAnchor.constraint(equalToConstant: 204),

            powerLabel.topAnchor.constraint(equalTo: powerButton.bottomAnchor, constant: 2),
            powerLabel.centerXAnchor.constraint(equalTo: powerWrapper.centerXAnchor),

            modeSwitch.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            modeSwitch.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            modeSwitch.bottomAnchor.constraint(equalTo: statusRow.topAnchor, constant: -20),

            statusDot.widthAnchor.constraint(equalToConstant: 7),
            statusDot.heightAnchor.constraint(equalToConstant: 7),
            statusRow.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            statusRow.bottomAnchor.constraint(equalTo: detailLabel.topAnchor, constant: -7),

            detailLabel.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            detailLabel.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            detailLabel.bottomAnchor.constraint(equalTo: statsRow.topAnchor, constant: -18),

            statsRow.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            statsRow.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            statsRow.bottomAnchor.constraint(equalTo: view.safeAreaLayoutGuide.bottomAnchor, constant: -20)
        ])

        updateModeSwitch()
    }

    private func makeStatCard(heading: String, valueLabel: UILabel, metaLabel: UILabel) -> UIView {
        let card = UIControl()
        card.backgroundColor = Theme.rowBottom
        card.layer.cornerRadius = 14
        card.layer.borderWidth = 1
        card.layer.borderColor = Theme.rowStroke.cgColor
        card.addTarget(self, action: #selector(showStatsDialog), for: .touchUpInside)

        let title = UILabel()
        title.text = heading
        title.font = .systemFont(ofSize: 10.5, weight: .semibold)
        title.textColor = Theme.textSecondary
        title.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(title)

        valueLabel.text = "—"
        valueLabel.font = .monospacedDigitSystemFont(ofSize: 20, weight: .bold)
        valueLabel.textColor = Theme.textPrimary
        valueLabel.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(valueLabel)

        metaLabel.text = "Мбит/с · текущий"
        metaLabel.font = .systemFont(ofSize: 10.5, weight: .regular)
        metaLabel.textColor = Theme.textSecondary
        metaLabel.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(metaLabel)

        NSLayoutConstraint.activate([
            title.topAnchor.constraint(equalTo: card.topAnchor, constant: 13),
            title.leadingAnchor.constraint(equalTo: card.leadingAnchor, constant: 13),
            title.trailingAnchor.constraint(equalTo: card.trailingAnchor, constant: -13),

            valueLabel.topAnchor.constraint(equalTo: title.bottomAnchor, constant: 5),
            valueLabel.leadingAnchor.constraint(equalTo: card.leadingAnchor, constant: 13),
            valueLabel.trailingAnchor.constraint(equalTo: card.trailingAnchor, constant: -13),

            metaLabel.topAnchor.constraint(equalTo: valueLabel.bottomAnchor, constant: 2),
            metaLabel.leadingAnchor.constraint(equalTo: card.leadingAnchor, constant: 13),
            metaLabel.trailingAnchor.constraint(equalTo: card.trailingAnchor, constant: -13),
            metaLabel.bottomAnchor.constraint(equalTo: card.bottomAnchor, constant: -13)
        ])
        return card
    }

    private func setupActions() {
        gearButton.addTarget(self, action: #selector(openSettings), for: .touchUpInside)
        powerButton.addTarget(self, action: #selector(toggleTunnel), for: .touchUpInside)
        modeSwitch.onModeSelected = { [weak self] mode in
            guard let self = self else { return }
            self.lastErrorMessage = nil
            ProfileStore.shared.currentMode = mode
            if TunnelController.shared.isActive {
                TunnelController.shared.switchMode(to: mode)
            }
            self.refresh()
        }
        TunnelController.shared.onStatusChanged = { [weak self] _ in
            self?.refresh()
        }
        TunnelController.shared.onNetworkChanged = { [weak self] in
            self?.refresh()
        }
    }

    @objc private func toggleTunnel() {
        if state == .active || state == .connecting {
            lastErrorMessage = nil
            ProfileStore.shared.lastErrorCode = 0
            TunnelController.shared.stop()
            return
        }
        lastErrorMessage = nil
        let mode = ProfileStore.shared.autoMode
            ? TunnelController.shared.autoTargetMode()
            : ProfileStore.shared.currentMode
        guard ProfileStore.shared.hasProfile(for: mode) else {
            lastErrorMessage = "Нет профиля для режима \(mode.title) · загрузите в Настройках"
            state = .error
            refresh()
            return
        }
        guard let profile = ProfileStore.shared.preparedProfile(for: mode) else {
            lastErrorMessage = "Не удалось прочитать профиль"
            state = .error
            refresh()
            return
        }
        let code = VKCore.shared.validate(profile: profile, mode: mode)
        guard code == 0 else {
            ProfileStore.shared.lastErrorCode = Int(code)
            lastErrorMessage = "Конфиг \(mode.title) отклонён (код \(code))"
            state = .error
            LogStore.shared.append("error code \(code)")
            refresh()
            return
        }
        state = .connecting
        refresh()
        TunnelController.shared.start(mode: mode) { [weak self] error in
            if let error = error {
                self?.lastErrorMessage = "Не удалось запустить: \(error.localizedDescription)"
                LogStore.shared.append("start failed \(error.localizedDescription)")
                self?.state = .error
                self?.refresh()
            }
        }
    }

    @objc private func openSettings() {
        let controller = SettingsViewController()
        controller.onProfilesChanged = { [weak self] in
            self?.refresh()
        }
        controller.modalPresentationStyle = .pageSheet
        if let sheet = controller.sheetPresentationController {
            sheet.detents = [.medium(), .large()]
            sheet.prefersGrabberVisible = true
        }
        present(controller, animated: true)
    }

    @objc private func showStatsDialog() {
        let message = """
        Режим: \(ProfileStore.shared.currentMode.title)
        Приём: \(formatBytes(lastRxTotal)) (\(formatMbps(lastRxBps)) Мбит/с)
        Передача: \(formatBytes(lastTxTotal)) (\(formatMbps(lastTxBps)) Мбит/с)
        """
        let alert = UIAlertController(title: "Статистика трафика", message: message, preferredStyle: .alert)
        alert.addAction(UIAlertAction(title: "ОК", style: .default))
        present(alert, animated: true)
    }

    private func startStatsTimer() {
        statsTimer?.invalidate()
        statsTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            guard let self = self else { return }
            guard TunnelController.shared.isActive else { return }
            TunnelController.shared.requestStats { stateText, errCode, rx, tx, rxBps, txBps in
                self.lastRxTotal = rx
                self.lastTxTotal = tx
                self.lastRxBps = rxBps
                self.lastTxBps = txBps
                if stateText == "error" && !errCode.isEmpty {
                    self.lastErrorMessage = "Ошибка ядра: \(errCode)"
                }
                self.refresh()
            }
        }
    }

    private func refresh() {
        switch TunnelController.shared.status {
        case .connected:
            state = .active
            lastErrorMessage = nil
            ProfileStore.shared.lastErrorCode = 0
        case .connecting, .reasserting:
            state = .connecting
        case .disconnecting, .invalid, .disconnected:
            if ProfileStore.shared.lastErrorCode != 0 {
                state = .error
                if lastErrorMessage == nil {
                    lastErrorMessage = "Ошибка ядра (код \(ProfileStore.shared.lastErrorCode))"
                }
            } else if lastErrorMessage != nil && state == .error {
                state = .error
            } else {
                state = .idle
            }
        @unknown default:
            state = .idle
        }

        let effectiveMode = TunnelController.shared.isActive
            ? ProfileStore.shared.currentMode
            : (ProfileStore.shared.autoMode ? TunnelController.shared.autoTargetMode() : ProfileStore.shared.currentMode)

        let hasKz = ProfileStore.shared.hasProfile(for: .kz)
        let hasVk = ProfileStore.shared.hasProfile(for: .vk)
        let configured = ProfileStore.shared.hasProfile(for: effectiveMode)

        powerButton.mode = effectiveMode
        powerButton.isEnabled = TunnelController.shared.isActive || configured
        powerButton.alpha = powerButton.isEnabled ? 1.0 : 0.45

        modeSwitch.setAvailability(kz: hasKz, vk: hasVk)
        modeSwitch.setConnected(state == .active)

        switch state {
        case .idle:
            powerButton.isOn = false
            powerButton.isLoading = false
            powerButton.isError = false
            powerLabel.text = "ВКЛЮЧИТЬ"
            statusDot.backgroundColor = Theme.textSecondary
            statusLabel.text = "VPN выключен"
            detailLabel.textColor = Theme.textSecondary
            if !hasKz && !hasVk {
                detailLabel.text = "Ключ устройства создан · откройте Настройки → Подключение"
            } else if !configured {
                detailLabel.text = "Нет профиля для режима \(effectiveMode.title)"
            } else if ProfileStore.shared.autoMode {
                detailLabel.text = "Автопереключение по Wi-Fi · режим выбирается сам"
            } else {
                detailLabel.text = "Выберите режим и нажмите для запуска"
            }
            rxValueLabel.text = "—"
            txValueLabel.text = "—"
            rxMetaLabel.text = "Мбит/с · текущий"
            txMetaLabel.text = "Мбит/с · текущий"

        case .connecting:
            powerButton.isOn = false
            powerButton.isLoading = true
            powerButton.isError = false
            powerLabel.text = "ОТКЛЮЧИТЬ"
            statusDot.backgroundColor = Theme.warnTint
            statusLabel.text = "Подключение \(effectiveMode.title)…"
            detailLabel.textColor = Theme.textSecondary
            detailLabel.text = effectiveMode == .kz
                ? "Поднимается защищённый KZ-канал"
                : "Поднимается VK-туннель"

        case .active:
            powerButton.isOn = true
            powerButton.isLoading = false
            powerButton.isError = false
            powerLabel.text = "ОТКЛЮЧИТЬ"
            statusDot.backgroundColor = Theme.greenTop
            statusLabel.text = "\(effectiveMode.title) · туннель запущен"
            detailLabel.textColor = Theme.textSecondary
            detailLabel.text = effectiveMode == .kz
                ? "Трафик направлен через защищённый KZ-канал"
                : "Трафик направлен через VK-туннель"
            rxValueLabel.text = formatMbps(lastRxBps)
            txValueLabel.text = formatMbps(lastTxBps)
            rxMetaLabel.text = "Мбит/с · \(formatBytes(lastRxTotal))"
            txMetaLabel.text = "Мбит/с · \(formatBytes(lastTxTotal))"

        case .error:
            powerButton.isOn = false
            powerButton.isLoading = false
            powerButton.isError = true
            powerLabel.text = "ВКЛЮЧИТЬ"
            statusDot.backgroundColor = Theme.errorTint
            statusLabel.text = "Ошибка подключения \(effectiveMode.title)"
            detailLabel.textColor = Theme.errorTint
            detailLabel.text = lastErrorMessage ?? "Проверьте профиль и повторите запуск"
            rxValueLabel.text = "—"
            txValueLabel.text = "—"
            rxMetaLabel.text = "Мбит/с · текущий"
            txMetaLabel.text = "Мбит/с · текущий"
        }

        updateModeSwitch()
    }

    private func updateModeSwitch() {
        let hasAny = ProfileStore.shared.hasProfile(for: .kz) || ProfileStore.shared.hasProfile(for: .vk)
        modeSwitch.isHidden = !hasAny
        modeSwitch.setSelected(ProfileStore.shared.currentMode, animated: false)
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
}
