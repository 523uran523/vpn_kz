import AppKit

final class MacModeSwitchView: NSControl {
    var selectedMode: MacTunnelMode = .kz { didSet { needsDisplay = true } }
    var kzAvailable = false { didSet { needsDisplay = true } }
    var vkAvailable = false { didSet { needsDisplay = true } }
    var connected = false { didSet { needsDisplay = true } }
    var onModeSelected: ((MacTunnelMode) -> Void)?

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not supported") }

    override var intrinsicContentSize: NSSize { NSSize(width: NSView.noIntrinsicMetric, height: 44) }

    override func mouseUp(with event: NSEvent) {
        let pt = convert(event.locationInWindow, from: nil)
        let next: MacTunnelMode = pt.x < bounds.width * 0.5 ? .kz : .vk
        if next != selectedMode {
            selectedMode = next
            onModeSelected?(next)
        }
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let ctx = NSGraphicsContext.current?.cgContext else { return }
        let pillRect = bounds.insetBy(dx: 0.5, dy: 0.5)
        let radius = pillRect.height / 2

        let bgPath = CGPath(roundedRect: pillRect, cornerWidth: radius, cornerHeight: radius, transform: nil)
        ctx.saveGState()
        ctx.addPath(bgPath)
        ctx.clip()
        if let bgGrad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [MacTheme.offBottom.cgColor, MacTheme.offTop.cgColor] as CFArray,
            locations: [0, 1]
        ) {
            ctx.drawLinearGradient(
                bgGrad,
                start: CGPoint(x: bounds.midX, y: bounds.maxY),
                end: CGPoint(x: bounds.midX, y: bounds.minY),
                options: []
            )
        }
        ctx.restoreGState()

        ctx.saveGState()
        ctx.setStrokeColor(MacTheme.stroke.cgColor)
        ctx.setLineWidth(1)
        ctx.addPath(bgPath)
        ctx.strokePath()
        ctx.restoreGState()

        let halfW = bounds.width * 0.5
        let thumbX = selectedMode == .kz ? 4.0 : halfW
        let thumbRect = CGRect(x: thumbX, y: 4, width: max(0, halfW - 4), height: max(0, bounds.height - 8))
        let thumbRadius = thumbRect.height / 2
        let top = selectedMode == .kz ? MacTheme.greenTop : MacTheme.blueTop
        let bottom = selectedMode == .kz ? MacTheme.greenBottom : MacTheme.blueBottom

        let thumbPath = CGPath(roundedRect: thumbRect, cornerWidth: thumbRadius, cornerHeight: thumbRadius, transform: nil)
        ctx.saveGState()
        ctx.addPath(thumbPath)
        ctx.clip()
        if let thumbGrad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [top.cgColor, bottom.cgColor] as CFArray,
            locations: [0, 1]
        ) {
            ctx.drawLinearGradient(
                thumbGrad,
                start: CGPoint(x: thumbRect.midX, y: thumbRect.maxY),
                end: CGPoint(x: thumbRect.midX, y: thumbRect.minY),
                options: []
            )
        }
        ctx.restoreGState()

        drawSegment(title: "KZ", available: kzAvailable, selected: selectedMode == .kz, rect: CGRect(x: 0, y: 0, width: halfW, height: bounds.height), ctx: ctx)
        drawSegment(title: "VK", available: vkAvailable, selected: selectedMode == .vk, rect: CGRect(x: halfW, y: 0, width: halfW, height: bounds.height), ctx: ctx)
    }

    private func drawSegment(title: String, available: Bool, selected: Bool, rect: CGRect, ctx: CGContext) {
        let color = selected ? NSColor.white : MacTheme.textSecondary
        let attrs: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 13, weight: selected ? .semibold : .medium),
            .foregroundColor: color
        ]
        let str = NSAttributedString(string: title, attributes: attrs)
        let size = str.size()
        let totalW = size.width + 8 + 6
        let startX = rect.midX - totalW / 2
        str.draw(at: NSPoint(x: startX, y: rect.midY - size.height / 2))

        let live = connected && selected && available
        let dotColor = live ? MacTheme.greenTop : (available ? MacTheme.greenTop.withAlphaComponent(0.8) : MacTheme.textSecondary.withAlphaComponent(0.45))
        let dotRect = CGRect(x: startX + size.width + 8, y: rect.midY - 3, width: 6, height: 6)
        ctx.setFillColor(dotColor.cgColor)
        ctx.fillEllipse(in: dotRect)
    }
}
