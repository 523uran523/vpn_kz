import Foundation

enum TunnelMode: String {
    case vk
    case kz

    var title: String { self == .vk ? "VK" : "Казахстан" }
}
