import UIKit

final class PowerButtonView: UIControl {
    var isOn = false { didSet { setNeedsDisplay() } }
    var isLoading = false { didSet { setNeedsDisplay() } }
    var mode: TunnelMode = .vk { didSet { setNeedsDisplay() } }

    private var pressProgress: CGFloat = 0
    private var pressAnimator: Animator!
    private let ringWidth: CGFloat = 9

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

    override var intrinsicContentSize: CGSize { CGSize(width: 260, height: 260) }

    @objc private func touchDown() {
        pressAnimator.animate(from: pressProgress, to: 1, duration: 0.12)
    }

    @objc private func touchUp() {
        pressAnimator.animate(from: pressProgress, to: 0, duration: 0.12)
    }

    override func draw(_ rect: CGRect) {
        guard let context = UIGraphicsGetCurrentContext() else { return }
        let center = CGPoint(x: bounds.midX, y: bounds.midY)
        let diameter = min(bounds.width, bounds.height) - 6
        let radius = diameter / 2

        let outerAlpha: CGFloat = 0.25 + pressProgress * 0.15
        let tint = isOn ? Theme.greenTop : Theme.blueTop
        tint.withAlphaComponent(outerAlpha * 0.25).setFill()
        context.fillEllipse(in: CGRect(x: center.x - radius, y: center.y - radius, width: diameter, height: diameter))

        let ringRadius = radius - ringWidth / 2 - 4
        context.saveGState()
        context.setShadow(offset: .zero, blur: isOn ? 26 : 20, color: tint.withAlphaComponent(isOn ? 0.85 : 0.55).cgColor)
        context.setStrokeColor(tint.withAlphaComponent(0.55 + pressProgress * 0.25).cgColor)
        context.setLineWidth(ringWidth)
        context.addArc(center: center, radius: ringRadius, startAngle: -.pi / 2, endAngle: .pi * 1.5, clockwise: false)
        context.strokePath()
        context.restoreGState()

        if isLoading {
            context.setStrokeColor(UIColor.white.withAlphaComponent(0.9).cgColor)
            context.setLineWidth(ringWidth - 2)
            let start = CGFloat(CACurrentMediaTime().truncatingRemainder(dividingBy: 1.2) / 1.2) * .pi * 2
            context.addArc(center: center, radius: ringRadius, startAngle: start, endAngle: start + .pi * 0.45, clockwise: false)
            context.strokePath()
            return
        }

        let buttonDiameter = diameter - (ringWidth + 12) * 2
        let buttonRadius = buttonDiameter / 2
        let top = isOn ? Theme.greenTop : Theme.blueTop
        let bottom = isOn ? Theme.greenBottom : Theme.blueBottom
        GradientPainter.drawCircle(
            in: CGRect(x: center.x - buttonRadius, y: center.y - buttonRadius, width: buttonDiameter, height: buttonDiameter),
            context: context,
            top: top,
            bottom: bottom,
            shadow: (isOn ? Theme.greenBottom : Theme.blueBottom).withAlphaComponent(0.8),
            shadowRadius: 24
        )

        drawGlyph(in: context, center: center, tint: tint, ringRadius: ringRadius)
    }

    private func drawGlyph(in context: CGContext, center: CGPoint, tint: UIColor, ringRadius: CGFloat) {
        context.saveGState()
        context.setStrokeColor(UIColor.white.withAlphaComponent(0.96).cgColor)
        context.setLineWidth(13)
        context.setLineCap(.round)
        if isLoading {
            context.addArc(center: center, radius: ringRadius * 0.52, startAngle: 0, endAngle: .pi * 2, clockwise: false)
        } else if isOn && mode == .kz {
            context.move(to: CGPoint(x: center.x, y: center.y - 52))
            context.addLine(to: CGPoint(x: center.x, y: center.y + 52))
        } else {
            context.addArc(center: center, radius: ringRadius * 0.52, startAngle: -.pi * 0.62, endAngle: .pi * 0.62, clockwise: false)
            context.addLine(to: CGPoint(x: center.x + ringRadius * 0.52, y: center.y - 38))
        }
        context.strokePath()
        context.restoreGState()
    }
}
