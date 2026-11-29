import AppKit

@main
final class MacAppDelegate: NSObject, NSApplicationDelegate {
    private var window: NSWindow?
    private weak var mainController: MacMainViewController?

    func applicationDidFinishLaunching(_ notification: Notification) {
        let vc = MacMainViewController()
        self.mainController = vc
        let win = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 422, height: 624),
            styleMask: [.titled, .closable, .miniaturizable],
            backing: .buffered,
            defer: false
        )
        win.title = "KZ VPN"
        win.appearance = NSAppearance(named: .darkAqua)
        win.titlebarAppearsTransparent = true
        win.backgroundColor = MacTheme.backgroundTop
        win.contentViewController = vc
        win.center()
        win.makeKeyAndVisible()
        self.window = win
    }

    func applicationWillTerminate(_ notification: Notification) {
        mainController?.shutdownSynchronously()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        true
    }
}
