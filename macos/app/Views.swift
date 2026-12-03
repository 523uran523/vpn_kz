import AppKit
import SwiftUI

// MARK: Menu bar panel

struct MenuPanel: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            Divider()
            content
            if let notice = model.notice {
                Text(notice)
                    .font(.caption)
                    .foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
                    .textSelection(.enabled)
            }
            Divider()
            footer
        }
        .padding(14)
        .frame(width: 310)
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(systemName: model.menuIcon)
                .font(.title2)
                .foregroundStyle(stateColor)
            VStack(alignment: .leading, spacing: 2) {
                Text("KZ VPN").font(.headline)
                Text(model.stateText).font(.subheadline).foregroundStyle(.secondary)
            }
            Spacer()
        }
    }

    private var stateColor: Color {
        if model.isConnected { return .green }
        if model.isTransitioning { return .orange }
        return .secondary
    }

    @ViewBuilder private var content: some View {
        switch model.service {
        case .checking:
            ProgressView().controlSize(.small)
        case .notInstalled:
            explanation("Для подключения кнопкой нужна фоновая служба. Пароль администратора спросят один раз, при установке.")
            wideButton("Установить службу") { model.installService() }
        case .outdated(let version):
            explanation("Служба версии \(version), приложение — \(model.appVersion). Обновите службу.")
            wideButton("Обновить службу") { model.installService() }
        case .ready:
            if model.status?.profile == false {
                explanation("На этом Mac ещё нет профиля. Зарегистрируйте его одноразовым ключом KZVK.")
                wideButton("Регистрация…") { Windows.showActivation(model) }
            } else {
                connectButton
                details
            }
        }
    }

    private var connectButton: some View {
        Button(action: model.toggle) {
            HStack(spacing: 8) {
                if model.isTransitioning { ProgressView().controlSize(.small) }
                Text(model.isConnected ? "Отключить" : "Подключить")
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 4)
        }
        .buttonStyle(.borderedProminent)
        .tint(model.isConnected ? .red : .accentColor)
        .controlSize(.large)
        .disabled(model.isTransitioning)
    }

    @ViewBuilder private var details: some View {
        if let status = model.status, model.isConnected {
            VStack(alignment: .leading, spacing: 4) {
                if let endpoint = status.endpoint {
                    Label(endpoint, systemImage: "server.rack")
                }
                if let since = status.since {
                    TimelineView(.periodic(from: .now, by: 1)) { context in
                        Label(Self.duration(since: since, now: context.date), systemImage: "clock")
                    }
                }
                if let dns = status.dns, !dns.isEmpty {
                    Label("DNS через туннель: " + dns.joined(separator: ", "), systemImage: "network")
                }
            }
            .font(.caption)
            .foregroundStyle(.secondary)
        }
        if let message = model.status?.message, !message.isEmpty {
            Text(message)
                .font(.caption)
                .foregroundStyle(.orange)
                .fixedSize(horizontal: false, vertical: true)
                .textSelection(.enabled)
        }
    }

    private var footer: some View {
        HStack(spacing: 12) {
            Button("Регистрация…") { Windows.showActivation(model) }
            Button("Журнал…") { Windows.showLog(model) }
                .disabled(model.service == .notInstalled || model.service == .checking)
            Spacer()
            Menu {
                Button("Переустановить службу") { model.installService() }
                Button("Удалить службу") { model.uninstallService() }
                    .disabled(model.service == .notInstalled)
                Divider()
                Text("Версия \(model.appVersion)")
            } label: {
                Image(systemName: "gearshape")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
            Button("Выход") { NSApp.terminate(nil) }
        }
        .buttonStyle(.borderless)
        .font(.callout)
    }

    private func explanation(_ text: String) -> some View {
        Text(text).font(.callout).fixedSize(horizontal: false, vertical: true)
    }

    private func wideButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title).frame(maxWidth: .infinity).padding(.vertical, 4)
        }
        .buttonStyle(.borderedProminent)
        .controlSize(.large)
        .disabled(model.busy)
    }

    static func duration(since: Int64, now: Date) -> String {
        let seconds = max(0, Int(now.timeIntervalSince1970) - Int(since))
        return String(format: "%02d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
    }
}

// MARK: Activation window

struct ActivationView: View {
    @EnvironmentObject private var model: AppModel
    @State private var key = ""
    @State private var link = ""
    @State private var running = false
    @State private var result: String?
    @State private var succeeded = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Ключ KZVK одноразовый: он регистрирует этот Mac и выдаёт его профиль. Сервер также требует ссылку на звонок VK. Регистрация может занять до двух минут.")
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            VStack(alignment: .leading, spacing: 6) {
                Text("Ключ регистрации").font(.caption).foregroundStyle(.secondary)
                TextField("KZVK-XXXX-XXXX-XXXX", text: $key)
                    .textFieldStyle(.roundedBorder)
                    .font(.system(.body, design: .monospaced))
                Text("Ссылка на звонок VK").font(.caption).foregroundStyle(.secondary)
                TextField("https://vk.ru/call/join/…", text: $link)
                    .textFieldStyle(.roundedBorder)
            }
            HStack {
                if running { ProgressView().controlSize(.small) }
                Spacer()
                Button("Активировать") { Task { await run() } }
                    .keyboardShortcut(.defaultAction)
                    .disabled(running || trimmed(key).isEmpty || trimmed(link).isEmpty)
            }
            if let result {
                Text(result)
                    .font(.callout)
                    .foregroundStyle(succeeded ? .green : .red)
                    .fixedSize(horizontal: false, vertical: true)
                    .textSelection(.enabled)
            }
        }
        .padding(20)
        .frame(width: 460)
    }

    private func trimmed(_ value: String) -> String { value.trimmingCharacters(in: .whitespacesAndNewlines) }

    private func run() async {
        running = true
        result = nil
        let answer = await model.activate(key: trimmed(key), link: trimmed(link))
        running = false
        succeeded = answer.ok
        if answer.ok {
            key = ""
            result = "Готово: профиль сохранён. Можно подключаться кнопкой в строке меню."
        } else {
            let text = trimmed(answer.output).replacingOccurrences(of: "error: ", with: "")
            result = text.isEmpty ? "Регистрация не удалась" : text
        }
    }
}

// MARK: Journal window

struct LogView: View {
    @EnvironmentObject private var model: AppModel
    private let timer = Timer.publish(every: 2, on: .main, in: .common).autoconnect()

    var body: some View {
        VStack(spacing: 0) {
            ScrollViewReader { proxy in
                ScrollView {
                    Text(model.logs.isEmpty ? "Журнал пуст" : model.logs)
                        .font(.system(.caption, design: .monospaced))
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(10)
                    Color.clear.frame(height: 1).id("end")
                }
                .onChange(of: model.logs) { _ in proxy.scrollTo("end", anchor: .bottom) }
            }
            Divider()
            HStack {
                Button("Обновить") { model.loadLogs() }
                Spacer()
                Button("Скопировать всё") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(model.logs, forType: .string)
                }
            }
            .padding(10)
        }
        .frame(minWidth: 560, minHeight: 360)
        .onAppear { model.loadLogs() }
        .onReceive(timer) { _ in model.loadLogs() }
    }
}

// MARK: Windows for an app without a Dock icon

@MainActor
enum Windows {
    private static var open: [String: NSWindow] = [:]
    private static let closer = Closer()

    static func showMain(_ model: AppModel) {
        show(id: "main", title: "KZ VPN", size: NSSize(width: 310, height: 300), resizable: false) {
            VStack(spacing: 0) {
                MenuPanel().environmentObject(model)
                Divider()
                Label("Значок KZ VPN всегда в строке меню вверху. Это окно можно закрыть.", systemImage: "menubar.arrow.up.rectangle")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(12)
                    .frame(width: 310, alignment: .leading)
            }
        }
    }

    static func showActivation(_ model: AppModel) {
        show(id: "activation", title: "Регистрация KZ VPN", size: NSSize(width: 460, height: 320), resizable: false) {
            ActivationView().environmentObject(model)
        }
    }

    static func showLog(_ model: AppModel) {
        show(id: "log", title: "Журнал KZ VPN", size: NSSize(width: 640, height: 420), resizable: true) {
            LogView().environmentObject(model)
        }
    }

    private static func show<Content: View>(id: String, title: String, size: NSSize, resizable: Bool, content: () -> Content) {
        if let window = open[id] {
            bringToFront(window)
            return
        }
        var style: NSWindow.StyleMask = [.titled, .closable, .miniaturizable]
        if resizable { style.insert(.resizable) }
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: style, backing: .buffered, defer: false)
        window.title = title
        window.identifier = NSUserInterfaceItemIdentifier(id)
        window.isReleasedWhenClosed = false
        let host = NSHostingView(rootView: content())
        window.contentView = host
        if !resizable { window.setContentSize(host.fittingSize) } // grows with its content
        window.delegate = closer
        window.center()
        open[id] = window
        bringToFront(window)
    }

    private static func bringToFront(_ window: NSWindow) {
        window.makeKeyAndOrderFront(nil)
        if #available(macOS 14, *) {
            NSApp.activate()
        } else {
            NSApp.activate(ignoringOtherApps: true)
        }
    }

    // Dropping a closed window stops its timers (the journal polls the service).
    fileprivate static func closed(_ window: NSWindow) {
        if let id = window.identifier?.rawValue { open[id] = nil }
    }

    private final class Closer: NSObject, NSWindowDelegate {
        func windowWillClose(_ notification: Notification) {
            guard let window = notification.object as? NSWindow else { return }
            MainActor.assumeIsolated { Windows.closed(window) }
        }
    }
}
