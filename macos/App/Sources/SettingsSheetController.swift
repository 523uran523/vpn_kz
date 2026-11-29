import AppKit
import Foundation
import Network
import UniformTypeIdentifiers

final class SettingsSheetController: NSViewController {
    var onChanged: (() -> Void)?

    private let keyField = NSTextField()
    private let vkUrlField = NSTextField()
    private let claudeToggle = NSSwitch()
    private let profilesBadge = NSTextField(labelWithString: "")
    private let benchLabel = NSTextField(labelWithString: "Готово к проверке")
    private let checkButton = NSButton(title: "Проверить сеть", target: nil, action: nil)

    override func loadView() {
        let root = NSView(frame: NSRect(x: 0, y: 0, width: 392, height: 472))
        root.wantsLayer = true
        root.layer?.backgroundColor = MacTheme.cardBottom.cgColor
        self.view = root
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        buildUI()
        loadInitialValues()
    }

    private func buildUI() {
        let titleLabel = NSTextField(labelWithString: "НАСТРОЙКИ")
        titleLabel.font = .systemFont(ofSize: 15, weight: .bold)
        titleLabel.textColor = MacTheme.textPrimary
        titleLabel.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(titleLabel)

        let closeBtn = NSButton(title: "Закрыть", target: self, action: #selector(closeSheet))
        closeBtn.bezelStyle = .rounded
        closeBtn.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(closeBtn)

        let stack = NSStackView()
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 12
        stack.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(stack)

        let connectCard = makeCard()
        let connectTitle = makeSectionTitle("Подключение")
        keyField.placeholderString = "Ключ KZVK-XXXX-XXXX-XXXX"
        keyField.font = .monospacedSystemFont(ofSize: 12, weight: .regular)
        vkUrlField.placeholderString = "https://vk.com/call/join/..."
        vkUrlField.font = .systemFont(ofSize: 12)

        let saveBtn = NSButton(title: "Сохранить ключ и ссылку", target: self, action: #selector(saveConnectionFields))
        saveBtn.bezelStyle = .rounded

        let importBtn = NSButton(title: "Импорт JSON…", target: self, action: #selector(importProfile))
        importBtn.bezelStyle = .rounded

        let btnRow = NSStackView(views: [saveBtn, importBtn])
        btnRow.orientation = .horizontal
        btnRow.spacing = 8

        profilesBadge.font = .systemFont(ofSize: 11)
        profilesBadge.textColor = MacTheme.textSecondary

        let connectStack = NSStackView(views: [connectTitle, keyField, vkUrlField, btnRow, profilesBadge])
        connectStack.orientation = .vertical
        connectStack.alignment = .leading
        connectStack.spacing = 8
        embed(connectStack, in: connectCard)
        stack.addArrangedSubview(connectCard)

        let claudeCard = makeCard()
        let claudeTitle = makeSectionTitle("Следить за Claude")
        let claudeSub = NSTextField(labelWithString: "Если выключено, кнопка Claude скрыта с главного экрана")
        claudeSub.font = .systemFont(ofSize: 11)
        claudeSub.textColor = MacTheme.textSecondary
        claudeSub.maximumNumberOfLines = 2
        let claudeText = NSStackView(views: [claudeTitle, claudeSub])
        claudeText.orientation = .vertical
        claudeText.alignment = .leading
        claudeText.spacing = 2

        claudeToggle.target = self
        claudeToggle.action = #selector(claudeToggled)
        let claudeRow = NSStackView(views: [claudeText, claudeToggle])
        claudeRow.orientation = .horizontal
        claudeRow.alignment = .centerY
        claudeRow.distribution = .fill
        embed(claudeRow, in: claudeCard)
        stack.addArrangedSubview(claudeCard)

        let benchCard = makeCard()
        let benchTitle = makeSectionTitle("Проверка сети")
        benchLabel.font = .monospacedSystemFont(ofSize: 11, weight: .regular)
        benchLabel.textColor = MacTheme.textSecondary
        benchLabel.maximumNumberOfLines = 4
        checkButton.target = self
        checkButton.action = #selector(runNetworkBench)
        checkButton.bezelStyle = .rounded

        let benchStack = NSStackView(views: [benchTitle, benchLabel, checkButton])
        benchStack.orientation = .vertical
        benchStack.alignment = .leading
        benchStack.spacing = 8
        embed(benchStack, in: benchCard)
        stack.addArrangedSubview(benchCard)

        NSLayoutConstraint.activate([
            titleLabel.topAnchor.constraint(equalTo: view.topAnchor, constant: 18),
            titleLabel.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 18),
            closeBtn.centerYAnchor.constraint(equalTo: titleLabel.centerYAnchor),
            closeBtn.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -18),
            stack.topAnchor.constraint(equalTo: titleLabel.bottomAnchor, constant: 14),
            stack.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 18),
            stack.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -18),
            stack.bottomAnchor.constraint(lessThanOrEqualTo: view.bottomAnchor, constant: -18),

            connectCard.widthAnchor.constraint(equalTo: stack.widthAnchor),
            claudeCard.widthAnchor.constraint(equalTo: stack.widthAnchor),
            benchCard.widthAnchor.constraint(equalTo: stack.widthAnchor),
            keyField.widthAnchor.constraint(equalTo: connectStack.widthAnchor),
            vkUrlField.widthAnchor.constraint(equalTo: connectStack.widthAnchor)
        ])
    }

    private func makeCard() -> NSView {
        let card = NSView()
        card.wantsLayer = true
        card.layer?.cornerRadius = 12
        card.layer?.borderWidth = 1
        card.layer?.borderColor = MacTheme.rowStroke.cgColor
        card.layer?.backgroundColor = MacTheme.offBottom.cgColor
        return card
    }

    private func makeSectionTitle(_ text: String) -> NSTextField {
        let label = NSTextField(labelWithString: text)
        label.font = .systemFont(ofSize: 13, weight: .semibold)
        label.textColor = MacTheme.textPrimary
        return label
    }

    private func embed(_ inner: NSView, in container: NSView) {
        inner.translatesAutoresizingMaskIntoConstraints = false
        container.addSubview(inner)
        NSLayoutConstraint.activate([
            inner.topAnchor.constraint(equalTo: container.topAnchor, constant: 12),
            inner.leadingAnchor.constraint(equalTo: container.leadingAnchor, constant: 12),
            inner.trailingAnchor.constraint(equalTo: container.trailingAnchor, constant: -12),
            inner.bottomAnchor.constraint(equalTo: container.bottomAnchor, constant: -12)
        ])
    }

    private func loadInitialValues() {
        let store = MacSettingsStore.shared
        keyField.stringValue = store.enrollmentKey
        vkUrlField.stringValue = store.vkCallUrl
        claudeToggle.state = store.claudeWatch ? .on : .off
        updateBadges()
    }

    private func updateBadges() {
        let store = MacSettingsStore.shared
        let kz = store.hasKzProfile ? "KZ ✓" : "KZ —"
        let vk = store.hasVkProfile ? "VK ✓" : "VK —"
        profilesBadge.stringValue = "Профили: \(kz)  ·  \(vk)"
    }

    @objc private func saveConnectionFields() {
        let store = MacSettingsStore.shared
        let rawKey = keyField.stringValue.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        let normalizedUrl = MacEnrollClient.normalizeCallUrl(vkUrlField.stringValue)
        vkUrlField.stringValue = normalizedUrl

        if rawKey.isEmpty {
            store.enrollmentKey = ""
            store.updateVkUrlOverride(normalizedUrl)
            onChanged?()
            benchLabel.stringValue = "Ссылка VK обновлена"
            return
        }

        guard MacEnrollClient.validKey(rawKey) else {
            benchLabel.stringValue = "Неверный формат ключа (KZVK-XXXX-XXXX-XXXX)"
            return
        }
        guard MacEnrollClient.validCallUrl(normalizedUrl) else {
            benchLabel.stringValue = "Укажите ссылку на звонок VK (https://vk.com/call/join/...)"
            return
        }

        benchLabel.stringValue = "Активация устройства и загрузка профилей KZ и VK…"
        MacEnrollClient.activate(key: rawKey, callUrl: normalizedUrl) { [weak self] result in
            guard let self = self else { return }
            switch result {
            case .success(let enrolled):
                do {
                    _ = try store.saveProfileData(enrolled.kzProfileData)
                    _ = try store.saveProfileData(enrolled.vkProfileData)
                    store.enrollmentKey = rawKey
                    store.vkCallUrl = normalizedUrl
                    self.updateBadges()
                    self.onChanged?()
                    self.benchLabel.stringValue = enrolled.address.isEmpty
                        ? "Профили KZ и VK загружены"
                        : "Устройство активировано (\(enrolled.address)) · профили KZ и VK загружены"
                } catch {
                    self.benchLabel.stringValue = "Ошибка сохранения профилей: \(error.localizedDescription)"
                }
            case .failure(let err):
                self.benchLabel.stringValue = err.errorDescription ?? err.code
            }
        }
    }

    @objc private func claudeToggled() {
        MacSettingsStore.shared.claudeWatch = (claudeToggle.state == .on)
        onChanged?()
    }

    @objc private func importProfile() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let data = try Data(contentsOf: url)
            let mode = try MacSettingsStore.shared.saveProfileData(data)
            updateBadges()
            benchLabel.stringValue = "Загружен профиль \(mode.rawValue)"
            onChanged?()
        } catch {
            benchLabel.stringValue = "Ошибка: \(error.localizedDescription)"
        }
    }

    @objc private func runNetworkBench() {
        checkButton.isEnabled = false
        benchLabel.stringValue = "Проверка TCP 443 и сервиса регистрации…"
        let startTcp = DispatchTime.now()
        let conn = NWConnection(host: "212.19.134.251", port: .https, using: .tcp)
        conn.stateUpdateHandler = { [weak self] st in
            switch st {
            case .ready:
                let ms = Int((DispatchTime.now().uptimeNanoseconds - startTcp.uptimeNanoseconds) / 1_000_000)
                conn.cancel()
                self?.checkHealthEndpoint(tcpText: "TCP 443: \(ms) мс")
            case .failed(let err):
                conn.cancel()
                self?.checkHealthEndpoint(tcpText: "TCP 443: ошибка (\(err.localizedDescription))")
            default:
                break
            }
        }
        conn.start(queue: DispatchQueue.global(qos: .userInitiated))
    }

    private func checkHealthEndpoint(tcpText: String) {
        guard let url = URL(string: "https://kzvk.212-19-134-251.sslip.io:8443/healthz") else { return }
        let start = Date()
        URLSession.shared.dataTask(with: url) { [weak self] _, resp, err in
            let ms = Int(Date().timeIntervalSince(start) * 1000)
            let httpCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            let enrollText = err == nil && httpCode == 200 ? "HTTPS 8443: OK (\(ms) мс)" : "HTTPS 8443: недоступен"
            DispatchQueue.main.async {
                self?.checkButton.isEnabled = true
                self?.benchLabel.stringValue = "\(tcpText)\n\(enrollText)"
            }
        }.resume()
    }

    @objc private func closeSheet() {
        dismiss(nil)
    }
}
