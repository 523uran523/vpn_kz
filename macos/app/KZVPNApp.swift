import AppKit
import SwiftUI

// A menu bar app without a Dock icon (LSUIElement). So that starting it from
// Finder or Launchpad visibly does something, it also opens a regular window
// with the same panel on launch and whenever it is opened again.
@main
struct KZVPNApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @StateObject private var model = AppModel.shared

    var body: some Scene {
        MenuBarExtra {
            MenuPanel().environmentObject(model)
        } label: {
            Image(systemName: model.menuIcon)
        }
        .menuBarExtraStyle(.window)
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        Windows.showMain(AppModel.shared)
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        Windows.showMain(AppModel.shared)
        return false
    }
}
