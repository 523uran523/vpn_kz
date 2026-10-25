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
        cardView.layer.cornerRadius = 26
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
        stack.spacing = 12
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

        let logsRow = SettingsRowView(
            title: "Логи",
            subtitle: "Файлы \u{2192} VK Tunnel \u{2192} logs · автоочистка раз в сутки",
            symbolName: "\u{2261}",
            tintTop: Theme.blueTop,
            tintBottom: Theme.blueBottom
        )
        logsRow.hideChevron()
        logsRow.onTap = { [weak self] in self?.shareLogs() }
        stack.addArrangedSubview(logsRow)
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
                message: "Это не похоже на конфиг VK или Казахстана",
                preferredStyle: .alert
            )
            alert.addAction(UIAlertAction(title: "ОК", style: .default))
            present(alert, animated: true)
        }
    }
}
