import UIKit
import NetworkExtension

final class MainViewController: UIViewController {
    private let gearButton = UIButton(type: .system)
    private let titleLabel = UILabel()
    private let powerButton = PowerButtonView()
    private let statusLabel = UILabel()
    private let statsLabel = UILabel()
    private let modeSwitch = ModeSwitchView()
    private let autoHintLabel = UILabel()

    private var statsTimer: Timer?
    private var state: TunnelState = .idle

    private enum TunnelState {
        case idle
        case connecting
        case active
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
        titleLabel.text = "VK TUNNEL"
        titleLabel.font = .systemFont(ofSize: 22, weight: .heavy)
        titleLabel.textColor = Theme.textPrimary
        titleLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(titleLabel)

        gearButton.setImage(UIImage(systemName: "gearshape.fill"), for: .normal)
        gearButton.tintColor = Theme.gearTint
        gearButton.backgroundColor = Theme.rowTop
        gearButton.layer.cornerRadius = 20
        gearButton.layer.borderWidth = 1
        gearButton.layer.borderColor = Theme.rowStroke.cgColor
        gearButton.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(gearButton)

        powerButton.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(powerButton)

        statusLabel.font = .systemFont(ofSize: 16, weight: .medium)
        statusLabel.textColor = Theme.textStatus
        statusLabel.textAlignment = .center
        statusLabel.numberOfLines = 2
        statusLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(statusLabel)

        statsLabel.font = .monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        statsLabel.textColor = Theme.textDim
        statsLabel.textAlignment = .center
        statsLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(statsLabel)

        modeSwitch.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(modeSwitch)

        autoHintLabel.font = .systemFont(ofSize: 13, weight: .medium)
        autoHintLabel.textColor = Theme.textSecondary
        autoHintLabel.textAlignment = .center
        autoHintLabel.text = "Авто по Wi-Fi · режим выбирается сам"
        autoHintLabel.isHidden = true
        autoHintLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(autoHintLabel)

        NSLayoutConstraint.activate([
            titleLabel.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor, constant: 18),
            titleLabel.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 24),
            gearButton.centerYAnchor.constraint(equalTo: titleLabel.centerYAnchor),
            gearButton.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -24),
            gearButton.widthAnchor.constraint(equalToConstant: 40),
            gearButton.heightAnchor.constraint(equalToConstant: 40),

            powerButton.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            powerButton.centerYAnchor.constraint(equalTo: view.centerYAnchor, constant: -60),
            powerButton.widthAnchor.constraint(equalToConstant: 264),
            powerButton.heightAnchor.constraint(equalToConstant: 264),

            statusLabel.topAnchor.constraint(equalTo: powerButton.bottomAnchor, constant: 26),
            statusLabel.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 28),
            statusLabel.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -28),

            statsLabel.topAnchor.constraint(equalTo: statusLabel.bottomAnchor, constant: 8),
            statsLabel.centerXAnchor.constraint(equalTo: view.centerXAnchor),

            modeSwitch.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            modeSwitch.bottomAnchor.constraint(equalTo: view.safeAreaLayoutGuide.bottomAnchor, constant: -36),

            autoHintLabel.centerXAnchor.constraint(equalTo: view.centerXAnchor),
            autoHintLabel.centerYAnchor.constraint(equalTo: modeSwitch.centerYAnchor)
        ])

        updateModeSwitch()
    }

    private func setupActions() {
        gearButton.addTarget(self, action: #selector(openSettings), for: .touchUpInside)
        powerButton.addTarget(self, action: #selector(toggleTunnel), for: .touchUpInside)
        modeSwitch.onModeSelected = { [weak self] mode in
            guard let self = self else { return }
            if ProfileStore.shared.autoMode {
                self.updateModeSwitch()
                return
            }
            ProfileStore.shared.currentMode = mode
            if TunnelController.shared.isActive {
                TunnelController.shared.switchMode(to: mode)
            }
            self.refresh()
        }
        TunnelController.shared.onStatusChanged = { [weak self] _ in
            self?.refresh()
        }
    }

    @objc private func toggleTunnel() {
        if state == .active || state == .connecting {
            TunnelController.shared.stop()
            return
        }
        let mode = ProfileStore.shared.autoMode
            ? TunnelController.shared.autoTargetMode()
            : ProfileStore.shared.currentMode
        guard ProfileStore.shared.hasProfile(for: mode) else {
            statusLabel.text = "Сначала загрузите конфиг в настройках"
            return
        }
        guard let profile = ProfileStore.shared.preparedProfile(for: mode) else {
            statusLabel.text = "Не удалось прочитать профиль"
            return
        }
        let code = VKCore.shared.validate(profile: profile, mode: mode)
        guard code == 0 else {
            ProfileStore.shared.lastErrorCode = Int(code)
            statusLabel.text = "Конфиг не прошёл проверку (код \(code))"
            LogStore.shared.append("error code \(code)")
            return
        }
        state = .connecting
        refresh()
        TunnelController.shared.start(mode: mode) { [weak self] error in
            if let error = error {
                self?.statusLabel.text = "Не удалось запустить: \(error.localizedDescription)"
                LogStore.shared.append("start failed \(error.localizedDescription)")
                self?.state = .idle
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
            sheet.detents = [.medium()]
            sheet.prefersGrabberVisible = true
        }
        present(controller, animated: true)
    }

    private func startStatsTimer() {
        statsTimer?.invalidate()
        statsTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            guard let self = self, TunnelController.shared.isActive else { return }
            TunnelController.shared.requestStats { stateText, rx, tx in
                self.statsLabel.text = String(
                    format: "%@ · ↓ %.1f МБ · ↑ %.1f МБ",
                    stateText,
                    Double(rx) / 1_048_576,
                    Double(tx) / 1_048_576
                )
            }
        }
    }

    private func refresh() {
        switch TunnelController.shared.status {
        case .connected:
            state = .active
        case .connecting, .reasserting:
            state = .connecting
        case .disconnecting, .invalid, .disconnected:
            if state != .connecting {
                state = .idle
            }
        @unknown default:
            state = .idle
        }

        let effectiveMode = TunnelController.shared.isActive
            ? ProfileStore.shared.currentMode
            : (ProfileStore.shared.autoMode ? TunnelController.shared.autoTargetMode() : ProfileStore.shared.currentMode)

        powerButton.mode = effectiveMode
        switch state {
        case .idle:
            powerButton.isOn = false
            powerButton.isLoading = false
            if ProfileStore.shared.autoMode {
                statusLabel.text = "Нажмите для подключения · авто: \(effectiveMode.title)"
            } else {
                statusLabel.text = ProfileStore.shared.hasProfile(for: effectiveMode)
                    ? "Нажмите для подключения · режим \(effectiveMode.title)"
                    : "Нет конфига · загрузите его в настройках"
            }
            statsLabel.text = ""
        case .connecting:
            powerButton.isOn = false
            powerButton.isLoading = true
            statusLabel.text = "Подключение…"
        case .active:
            powerButton.isOn = true
            powerButton.isLoading = false
            statusLabel.text = "Подключено · \(effectiveMode.title)"
        }
        updateModeSwitch()
    }

    private func updateModeSwitch() {
        if ProfileStore.shared.autoMode {
            modeSwitch.isHidden = true
            autoHintLabel.isHidden = false
        } else {
            modeSwitch.isHidden = false
            autoHintLabel.isHidden = true
            modeSwitch.setSelected(ProfileStore.shared.currentMode, animated: false)
        }
    }
}
