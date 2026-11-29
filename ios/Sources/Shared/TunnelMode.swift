import Foundation

enum TunnelMode: String {
    case kz
    case vk

    var title: String { self == .kz ? "KZ" : "VK" }
}
