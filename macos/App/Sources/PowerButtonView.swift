import AppKit

final class MacPowerButtonView: NSControl {
    var mode: MacTunnelMode = .kz { didSet { needsDisplay = true } }
    var state: MacTunnelState = .off { didSet { needsDisplay = true } }
    var onToggle: (() -> Void)?

    private var pressed = false

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not supported") }

    override var intrinsicContentSize: NSSize { NSSize(width: 174, height: 174) }

    override func mouseDown(with event: NSEvent) {
        guard isEnabled else { return }
        pressed = true
        needsDisplay = true
    }

    override func mouseUp(with event: NSEvent) {
        let wasPressed = pressed
        pressed = false
        needsDisplay = true
        if wasPressed && isEnabled {
            onToggle?()
        }
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let ctx = NSGraphicsContext.current?.cgContext else { return }
        let center = CGPoint(x: bounds.midX, y: bounds.midY)
        let scale: CGFloat = pressed ? 0.96 : 1.0
        let buttonDiameter = (min(bounds.width, bounds.height) - 28) * scale
        let buttonRadius = buttonDiameter / 2
        let active = (state == .on || state == .connecting)

        let top: NSColor
        let bottom: NSColor
        let stroke: NSColor
        let glow: NSColor?

        switch state {
        case .error:
            top = MacTheme.errorTop
            bottom = MacTheme.errorBottom
            stroke = MacTheme.errorTint
            glow = MacTheme.errorTint.withAlphaComponent(0.30)
        case .off:
            top = MacTheme.offTop
            bottom = MacTheme.offBottom
            stroke = MacTheme.stroke
            glow = nil
        case .connecting, .on:
            if mode == .kz {
                top = MacTheme.greenTop
                bottom = MacTheme.greenBottom
                stroke = MacTheme.greenTop
                glow = MacTheme.greenTop.withAlphaComponent(0.34)
            } else {
                top = MacTheme.blueTop
                bottom = MacTheme.blueBottom
                stroke = MacTheme.blueTop
                glow = MacTheme.blueTop.withAlphaComponent(0.34)
            }
        }

        if let glowColor = glow,
           let radial = CGGradient(
               colorsSpace: CGColorSpaceCreateDeviceRGB(),
               colors: [glowColor.cgColor, NSColor.clear.cgColor] as CFArray,
               locations: [0, 1]
           ) {
            ctx.drawRadialGradient(
                radial,
                startCenter: center,
                startRadius: buttonRadius * 0.65,
                endCenter: center,
                endRadius: min(bounds.width, bounds.height) * 0.5,
                options: [.drawsAfterEndLocation]
            )
        }

        let circle = CGRect(
            x: center.x - buttonRadius,
            y: center.y - buttonRadius,
            width: buttonDiameter,
            height: buttonDiameter
        )
        ctx.saveGState()
        ctx.addEllipse(in: circle)
        ctx.clip()
        if let grad = CGGradient(
            colorsSpace: CGColorSpaceCreateDeviceRGB(),
            colors: [top.cgColor, bottom.cgColor] as CFArray,
            locations: [0, 1]
        ) {
            ctx.drawLinearGradient(
                grad,
                start: CGPoint(x: circle.midX, y: circle.maxY),
                end: CGPoint(x: circle.midX, y: circle.minY),
                options: []
            )
        }
        ctx.restoreGState()

        ctx.saveGState()
        ctx.setStrokeColor(stroke.cgColor)
        ctx.setLineWidth(1.5)
        ctx.strokeEllipse(in: circle.insetBy(dx: 0.75, dy: 0.75))
        ctx.restoreGState()

        let glyphR = buttonRadius * 0.36
        ctx.saveGState()
        ctx.setStrokeColor(NSColor.white.withAlphaComponent(0.96).cgColor)
        ctx.setLineWidth(max(5.0, glyphR * 0.21))
        ctx.setLineCap(.round)
        let gap: CGFloat = 0.62
        ctx.addArc(
            center: center,
            radius: glyphR,
            startAngle: .pi / 2 - gap,
            endAngle: .pi / 2 + gap - .pi * 2,
            clockwise: true
        )
        ctx.strokePath()
        ctx.move(to: CGPoint(x: center.x, y: center.y + glyphR * 1.08))
        ctx.addLine(to: CGPoint(x: center.x, y: center.y + glyphR * 0.16))
        ctx.strokePath()
        ctx.restoreGState()
    }
}
