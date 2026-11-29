import UIKit
import UniformTypeIdentifiers

final class SettingsViewController: UIViewController {
    var onProfilesChanged: (() -> Void)?

    private let cardView = UIView()
    private let titleLabel = UILabel()
    private let closeButton = UIButton(type: .system)
    private let stack = UIStackView()
    private let autoToggle = MiniToggleView()

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = UIColor.black.withAlphaComponent(0.55)
        buildCard()
        buildRows()
    }

    private func buildCard() {
        cardView.backgroundColor = Theme.cardBottom
        cardView.layer.cornerRadius = 22
        cardView.layer.borderWidth = 1
        cardView.layer.borderColor = Theme.stroke.cgColor
        cardView.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(cardView)

        titleLabel.text = "НАСТРОЙКИ"
        titleLabel.font = .systemFont(ofSize: 16, weight: .bold)
        titleLabel.textColor = Theme.textPrimary
        titleLabel.translatesAutoresizingMaskIntoConstraints = false
        cardView.addSubview(titleLabel)

        closeButton.setImage(UIImage(systemName: "xmark"), for: .normal)
        closeButton.tintColor = Theme.gearTint
        closeButton.translatesAutoresizingMaskIntoConstraints = false
        closeButton.addTarget(self, action: #selector(close), for: .touchUpInside)
        cardView.addSubview(closeButton)

        stack.axis = .vertical
        stack.spacing = 11
        stack.translatesAutoresizingMaskIntoConstraints = false
        cardView.addSubview(stack)

        NSLayoutConstraint.activate([
            cardView.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 16),
            cardView.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -16),
            cardView.centerYAnchor.constraint(equalTo: view.centerYAnchor),
            titleLabel.topAnchor.constraint(equalTo: cardView.topAnchor, constant: 20),
            titleLabel.leadingAnchor.constraint(equalTo: cardView.leadingAnchor, constant: 20),
            closeButton.centerYAnchor.constraint(equalTo: titleLabel.centerYAnchor),
            closeButton.trailingAnchor.constraint(equalTo: cardView.trailingAnchor, constant: -16),
            closeButton.widthAnchor.constraint(equalToConstant: 32),
            closeButton.heightAnchor.constraint(equalToConstant: 32),
            stack.topAnchor.constraint(equalTo: titleLabel.bottomAnchor, constant: 16),
            stack.leadingAnchor.constraint(equalTo: cardView.leadingAnchor, constant: 14),
            stack.trailingAnchor.constraint(equalTo: cardView.trailingAnchor, constant: -14),
            stack.bottomAnchor.constraint(equalTo: cardView.bottomAnchor, constant: -18)
        ])
    }

    private func buildRows() {
        let connectRow = SettingsRowView(
            title: "Подключение",
            subtitle: "Ключ KZVK и ссылка звонка VK",
            symbolName: "\u{21C4}",
            tintTop: Theme.blueTop,
            tintBottom: Theme.blueBottom
        )
        connectRow.onTap = { [weak self] in self?.openConnectDialog() }
        stack.addArrangedSubview(connectRow)

        let importRow = SettingsRowView(
            title: "Загрузка конфигов",
            subtitle: "Файл JSON · режим определяется сам",
            symbolName: "\u{2193}",
            tintTop: Theme.blueTop,
            tintBottom: Theme.blueBottom
        )
        importRow.hideChevron()
        importRow.onTap = { [weak self] in self?.pickProfile() }
        stack.addArrangedSubview(importRow)

        let autoRow = SettingsRowView(
            title: "Авто переключение режима",
            subtitle: "Wi-Fi \u{2192} KZ · мобильная сеть \u{2192} VK",
            symbolName: "\u{21C5}",
            tintTop: Theme.greenTop,
            tintBottom: Theme.greenBottom
        )
        autoRow.hideChevron()
        autoToggle.isOn = ProfileStore.shared.autoMode
        autoToggle.onToggle = { [weak self] value in
            ProfileStore.shared.autoMode = value
            LogStore.shared.append("auto mode \(value ? "on" : "off")")
            self?.onProfilesChanged?()
        }
        autoRow.attach(accessoryView: autoToggle)
        stack.addArrangedSubview(autoRow)

        let benchRow = SettingsRowView(
            title: "Проверка сети",
            subtitle: "DNS, TCP/TLS 443, каналы и логи",
            symbolName: "\u{26A1}",
            tintTop: Theme.greenTop,
            tintBottom: Theme.greenBottom
        )
        benchRow.onTap = { [weak self] in self?.openBenchDialog() }
        stack.addArrangedSubview(benchRow)

        let logsRow = SettingsRowView(
            title: "Журнал событий",
            subtitle: "Файлы \u{2192} KZ VPN \u{2192} logs",
            symbolName: "\u{2261}",
            tintTop: Theme.purpleTop,
            tintBottom: Theme.purpleBottom
        )
        logsRow.hideChevron()
        logsRow.onTap = { [weak self] in self?.shareLogs() }
        stack.addArrangedSubview(logsRow)
    }

    private func openConnectDialog() {
        let alert = UIAlertController(
            title: "Подключение",
            message: "Введите ключ KZVK и ссылку звонка VK для автоматической загрузки конфигов (или только ссылку VK для обновления)",
            preferredStyle: .alert
        )
        alert.addTextField { field in
            field.placeholder = "KZVK-XXXX-XXXX-XXXX"
            field.text = ProfileStore.shared.enrollmentKey
            field.autocapitalizationType = .allCharacters
        }
        alert.addTextField { field in
            field.placeholder = "https://vk.com/call/join/…"
            field.text = ProfileStore.shared.vkCallUrlOverride
            field.keyboardType = .URL
        }
        alert.addAction(UIAlertAction(title: "Отмена", style: .cancel))
        alert.addAction(UIAlertAction(title: "Активировать", style: .default) { [weak self] _ in
            guard let self = self else { return }
            let rawKey = alert.textFields?[0].text?.trimmingCharacters(in: .whitespacesAndNewlines).uppercased() ?? ""
            let rawUrl = alert.textFields?[1].text?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            let normalizedUrl = EnrollClient.normalizeCallUrl(rawUrl)

            if rawKey.isEmpty {
                ProfileStore.shared.enrollmentKey = ""
                ProfileStore.shared.vkCallUrlOverride = normalizedUrl
                self.onProfilesChanged?()
                return
            }

            guard EnrollClient.validKey(rawKey) else {
                self.showAlert(title: "Неверный ключ", message: "Формат ключа: KZVK-XXXX-XXXX-XXXX")
                return
            }
            guard EnrollClient.validCallUrl(normalizedUrl) else {
                self.showAlert(title: "Неверная ссылка VK", message: "Укажите ссылку вида https://vk.com/call/join/...")
                return
            }
            guard let devicePublicKey = ProfileStore.shared.devicePublicKey(log: LogStore.shared) else {
                self.showAlert(title: "Ошибка ключа устройства", message: "Не удалось создать локальный ключ устройства.")
                return
            }

            let progress = UIAlertController(title: "Регистрация устройства", message: "Получаем профили KZ и VK…", preferredStyle: .alert)
            self.present(progress, animated: true)

            EnrollClient.activate(key: rawKey, callUrl: normalizedUrl, devicePublicKey: devicePublicKey) { [weak self] result in
                progress.dismiss(animated: true) {
                    guard let self = self else { return }
                    switch result {
                    case .success(let enrolled):
                        do {
                            _ = try ProfileStore.shared.importProfile(data: enrolled.kzProfileData)
                            _ = try ProfileStore.shared.importProfile(data: enrolled.vkProfileData)
                            ProfileStore.shared.enrollmentKey = rawKey
                            ProfileStore.shared.vkCallUrlOverride = normalizedUrl
                            LogStore.shared.append("enrolled device address=\(enrolled.address)")
                            self.onProfilesChanged?()
                            let info = enrolled.address.isEmpty
                                ? "Профили KZ и VK загружены и готовы к работе."
                                : "Профили KZ и VK загружены (адрес: \(enrolled.address))."
                            self.showAlert(title: "Устройство активировано", message: info)
                        } catch {
                            LogStore.shared.append("enroll save failed: \(error.localizedDescription)")
                            self.showAlert(title: "Ошибка сохранения", message: "Сервер вернул некорректный профиль.")
                        }
                    case .failure(let err):
                        LogStore.shared.append("enroll failed: \(err.code)")
                        self.showAlert(title: "Регистрация не удалась", message: err.errorDescription ?? err.code)
                    }
                }
            }
        })
        present(alert, animated: true)
    }

    private func showAlert(title: String, message: String) {
        let box = UIAlertController(title: title, message: message, preferredStyle: .alert)
        box.addAction(UIAlertAction(title: "ОК", style: .default))
        present(box, animated: true)
    }

    private func openBenchDialog() {
        let kzReady = ProfileStore.shared.hasProfile(for: .kz) ? "Готов" : "Не загружен"
        let vkReady = ProfileStore.shared.hasProfile(for: .vk) ? "Готов" : "Не загружен"
        let netMode = TunnelController.shared.wifiConnected ? "Wi-Fi (рекомендуется KZ)" : "Сотовая сеть (рекомендуется VK)"
        let message = """
        Сеть: \(netMode)
        Профиль KZ: \(kzReady)
        Профиль VK: \(vkReady)
        """
        let alert = UIAlertController(title: "Проверка сети", message: message, preferredStyle: .alert)
        alert.addAction(UIAlertAction(title: "Журнал", style: .default) { [weak self] _ in
            self?.shareLogs()
        })
        alert.addAction(UIAlertAction(title: "Закрыть", style: .cancel))
        present(alert, animated: true)
    }

    private func pickProfile() {
        let picker = UIDocumentPickerViewController(forOpeningContentTypes: [.json, .data, .item], asCopy: true)
        picker.delegate = self
        picker.allowsMultipleSelection = false
        present(picker, animated: true)
    }

    private func shareLogs() {
        LogStore.shared.mergeExtensionLogs()
        let logURL = LogStore.shared.logsURL
        let controller = UIActivityViewController(activityItems: [logURL], applicationActivities: nil)
        controller.popoverPresentationController?.sourceView = cardView
        present(controller, animated: true)
    }

    @objc private func close() {
        dismiss(animated: true)
    }
}

extension SettingsViewController: UIDocumentPickerDelegate {
    func documentPicker(_ controller: UIDocumentPickerViewController, didPickDocumentsAt urls: [URL]) {
        guard let url = urls.first else { return }
        do {
            let mode = try ProfileStore.shared.importProfile(from: url)
            LogStore.shared.append("imported profile \(mode.rawValue) \(url.lastPathComponent)")
            onProfilesChanged?()
            dismiss(animated: true)
        } catch {
            LogStore.shared.append("import failed \(error.localizedDescription)")
            let alert = UIAlertController(
                title: "Не удалось загрузить",
                message: "Это не похоже на конфиг VK или KZ",
                preferredStyle: .alert
            )
            alert.addAction(UIAlertAction(title: "ОК", style: .default))
            present(alert, animated: true)
        }
    }
}
