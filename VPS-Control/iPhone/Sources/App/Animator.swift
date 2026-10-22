import UIKit

final class Animator {
    private var displayLink: CADisplayLink?
    private var startTime: CFTimeInterval = 0
    private var from: CGFloat = 0
    private var to: CGFloat = 0
    private var duration: CFTimeInterval = 0.25
    private var easing: (CGFloat) -> CGFloat = { $0 }
    private let update: (CGFloat) -> Void

    init(update: @escaping (CGFloat) -> Void) {
        self.update = update
    }

    func animate(from: CGFloat, to: CGFloat, duration: CFTimeInterval, easing: @escaping (CGFloat) -> CGFloat = { $0 }) {
        displayLink?.invalidate()
        displayLink = nil
        self.from = from
        self.to = to
        self.duration = max(duration, 0.001)
        self.easing = easing
        startTime = CACurrentMediaTime()
        let link = CADisplayLink(target: self, selector: #selector(tick))
        link.add(to: .main, forMode: .common)
        displayLink = link
    }

    @objc private func tick() {
        let elapsed = CACurrentMediaTime() - startTime
        let raw = min(max(CGFloat(elapsed / duration), 0), 1)
        let value = from + (to - from) * easing(raw)
        update(value)
        if raw >= 1 {
            displayLink?.invalidate()
            displayLink = nil
        }
    }

    static let decelerate: (CGFloat) -> CGFloat = { 1 - pow(1 - $0, 3) }
}

enum GradientPainter {
    static func draw(in rect: CGRect, cornerRadius: CGFloat, top: UIColor, bottom: UIColor, shadow: UIColor? = nil, shadowRadius: CGFloat = 0) {
        guard let context = UIGraphicsGetCurrentContext() else { return }
        let path = UIBezierPath(roundedRect: rect, cornerRadius: cornerRadius)
        context.saveGState()
        if let shadow = shadow, shadowRadius > 0 {
            context.setShadow(offset: CGSize(width: 0, height: 2), blur: shadowRadius, color: shadow.cgColor)
        }
        context.addPath(path.cgPath)
        context.clip()
        let colors = [top.cgColor, bottom.cgColor] as CFArray
        if let gradient = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(), colors: colors, locations: [0, 1]) {
            context.drawLinearGradient(gradient, start: CGPoint(x: rect.midX, y: rect.minY), end: CGPoint(x: rect.midX, y: rect.maxY), options: [])
        }
        context.restoreGState()
    }

    static func drawCircle(in rect: CGRect, context: CGContext, top: UIColor, bottom: UIColor, shadow: UIColor? = nil, shadowRadius: CGFloat = 0) {
        context.saveGState()
        if let shadow = shadow, shadowRadius > 0 {
            context.setShadow(offset: CGSize(width: 0, height: 2), blur: shadowRadius, color: shadow.cgColor)
        }
        context.addEllipse(in: rect)
        context.clip()
        let colors = [top.cgColor, bottom.cgColor] as CFArray
        if let gradient = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(), colors: colors, locations: [0, 1]) {
            context.drawLinearGradient(gradient, start: CGPoint(x: rect.midX, y: rect.minY), end: CGPoint(x: rect.midX, y: rect.maxY), options: [])
        }
        context.restoreGState()
    }
}
