import UIKit

final class PowerButtonView: UIControl {
    var isOn = false { didSet { setNeedsDisplay() } }
    var isLoading = false { didSet { setNeedsDisplay() } }
    var isError = false { didSet { setNeedsDisplay() } }
    var mode: TunnelMode = .kz { didSet { setNeedsDisplay() } }

    private var pressProgress: CGFloat = 0
    private var pressAnimator: Animator!

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .clear
        pressAnimator = Animator { [weak self] value in
            self?.pressProgress = value
            self?.setNeedsDisplay()
        }
        addTarget(self, action: #selector(touchDown), for: [.touchDown, .touchDragEnter])
        addTarget(self, action: #selector(touchUp), for: [.touchUpInside, .touchUpOutside, .touchCancel, .touchDragExit])
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not supported") }

    override var intrinsicContentSize: CGSize { CGSize(width: 210, height: 210) }

    @objc private func touchDown() {
        pressAnimator.animate(from: pressProgress, to: 1, duration: 0.12)
    }

    @objc private func touchUp() {
        pressAnimator.animate(from: pressProgress, to: 0, duration: 0.12)
    }

    override func draw(_ rect: CGRect) {
        guard let context = UIGraphicsGetCurrentContext() else { return }
        let center = CGPoint(x: bounds.midX, y: bounds.midY)
        let scale = 1.0 - pressProgress * 0.04
        let size = min(bounds.width, bounds.height)
        let buttonDiameter = (size - 34) * scale
        let buttonRadius = buttonDiameter / 2
        let active = isOn || isLoading

        let glowColor: UIColor?
        let top: UIColor
        let bottom: UIColor
        let strokeColor: UIColor

        if isError {
            top = Theme.errorTop
            bottom = Theme.errorBottom
            strokeColor = Theme.errorTint
            glowColor = Theme.errorTint.withAlphaComponent(0.30)
        } else if !active {
            top = Theme.cardTop
            bottom = Theme.cardBottom
            strokeColor = Theme.stroke
            glowColor = nil
        } else if mode == .kz {
            top = Theme.greenTop
            bottom = Theme.greenBottom
            strokeColor = Theme.greenTop
            glowColor = Theme.greenTop.withAlphaComponent(0.36)
        } else {
            top = Theme.blueTop
            bottom = Theme.blueBottom
            strokeColor = Theme.blueTop
            glowColor = Theme.blueTop.withAlphaComponent(0.36)
        }

        if let glow = glowColor,
           let gradient = CGGradient(
               colorsSpace: CGColorSpaceCreateDeviceRGB(),
               colors: [glow.cgColor, UIColor.clear.cgColor] as CFArray,
               locations: [0, 1]
           ) {
            context.drawRadialGradient(
                gradient,
                startCenter: center,
                startRadius: buttonRadius * 0.65,
                endCenter: center,
                endRadius: size * 0.5,
                options: [.drawsAfterEndLocation]
            )
        }

        let circleRect = CGRect(
            x: center.x - buttonRadius,
            y: center.y - buttonRadius,
            width: buttonDiameter,
            height: buttonDiameter
        )
        GradientPainter.drawCircle(
            in: circleRect,
            context: context,
            top: top,
            bottom: bottom,
            shadow: nil,
            shadowRadius: 0
        )

        context.saveGState()
        context.setStrokeColor(strokeColor.cgColor)
        context.setLineWidth(1.5)
        context.strokeEllipse(in: circleRect.insetBy(dx: 0.75, dy: 0.75))
        context.restoreGState()

        drawPowerGlyph(in: context, center: center, radius: buttonRadius * 0.36)
    }

    private func drawPowerGlyph(in context: CGContext, center: CGPoint, radius: CGFloat) {
        context.saveGState()
        context.setStrokeColor(UIColor.white.withAlphaComponent(0.96).cgColor)
        context.setLineWidth(max(5.5, radius * 0.21))
        context.setLineCap(.round)

        let gap: CGFloat = 0.62
        context.addArc(
            center: center,
            radius: radius,
            startAngle: -.pi / 2 + gap,
            endAngle: .pi * 1.5 - gap,
            clockwise: false
        )
        context.strokePath()

        context.move(to: CGPoint(x: center.x, y: center.y - radius * 1.08))
        context.addLine(to: CGPoint(x: center.x, y: center.y - radius * 0.16))
        context.strokePath()
        context.restoreGState()
    }
}
