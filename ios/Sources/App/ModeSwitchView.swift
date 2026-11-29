import UIKit

final class ModeSwitchView: UIControl {
    var selectedMode: TunnelMode = .kz {
        didSet {
            updateLabels()
            if selectedMode != oldValue {
                sendActions(for: .valueChanged)
            }
        }
    }
    var isEnabled: Bool = true { didSet { alpha = isEnabled ? 1 : 0.45 } }

    private var kzAvailable = false
    private var vkAvailable = false
    private var connected = false

    private let kzStack = UIStackView()
    private let kzLabel = UILabel()
    private let kzDot = UIView()
    private let vkStack = UIStackView()
    private let vkLabel = UILabel()
    private let vkDot = UIView()
    private let thumbView = UIView()
    private var thumbLeading: NSLayoutConstraint!
    private var thumbAnimator: Animator!
    private var thumbProgress: CGFloat = 0

    override init(frame: CGRect) {
        super.init(frame: frame)
        layer.cornerRadius = 23
        backgroundColor = Theme.cardBottom
        layer.borderWidth = 1
        layer.borderColor = Theme.stroke.cgColor

        thumbView.layer.cornerRadius = 19
        thumbView.translatesAutoresizingMaskIntoConstraints = false
        addSubview(thumbView)

        configureSegment(stack: kzStack, label: kzLabel, dot: kzDot, title: "KZ")
        configureSegment(stack: vkStack, label: vkLabel, dot: vkDot, title: "VK")

        thumbLeading = thumbView.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 4)
        NSLayoutConstraint.activate([
            heightAnchor.constraint(equalToConstant: 46),
            thumbLeading,
            thumbView.topAnchor.constraint(equalTo: topAnchor, constant: 4),
            thumbView.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -4),
            thumbView.widthAnchor.constraint(equalTo: widthAnchor, multiplier: 0.5, constant: -4),

            kzStack.centerXAnchor.constraint(equalTo: leadingAnchor, constant: 0),
            kzStack.centerYAnchor.constraint(equalTo: centerYAnchor),
            vkStack.centerYAnchor.constraint(equalTo: centerYAnchor)
        ])

        // Replace placeholder centerX with exact half-width containers
        for constraint in constraints where constraint.firstItem === kzStack && constraint.firstAttribute == .centerX {
            constraint.isActive = false
        }
        let kzGuide = UILayoutGuide()
        let vkGuide = UILayoutGuide()
        addLayoutGuide(kzGuide)
        addLayoutGuide(vkGuide)
        NSLayoutConstraint.activate([
            kzGuide.leadingAnchor.constraint(equalTo: leadingAnchor),
            kzGuide.topAnchor.constraint(equalTo: topAnchor),
            kzGuide.bottomAnchor.constraint(equalTo: bottomAnchor),
            kzGuide.widthAnchor.constraint(equalTo: widthAnchor, multiplier: 0.5),
            vkGuide.leadingAnchor.constraint(equalTo: kzGuide.trailingAnchor),
            vkGuide.trailingAnchor.constraint(equalTo: trailingAnchor),
            vkGuide.topAnchor.constraint(equalTo: topAnchor),
            vkGuide.bottomAnchor.constraint(equalTo: bottomAnchor),

            kzStack.centerXAnchor.constraint(equalTo: kzGuide.centerXAnchor),
            vkStack.centerXAnchor.constraint(equalTo: vkGuide.centerXAnchor)
        ])

        thumbAnimator = Animator { [weak self] value in
            self?.thumbProgress = value
            self?.applyThumb(progress: value)
        }
        updateLabels()
        applyThumb(progress: 0)
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not supported") }

    private func configureSegment(stack: UIStackView, label: UILabel, dot: UIView, title: String) {
        stack.axis = .horizontal
        stack.alignment = .center
        stack.spacing = 7
        stack.isUserInteractionEnabled = false
        stack.translatesAutoresizingMaskIntoConstraints = false

        label.text = title
        label.font = .systemFont(ofSize: 13, weight: .semibold)
        label.textAlignment = .center

        dot.layer.cornerRadius = 3
        dot.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            dot.widthAnchor.constraint(equalToConstant: 6),
            dot.heightAnchor.constraint(equalToConstant: 6)
        ])

        stack.addArrangedSubview(label)
        stack.addArrangedSubview(dot)
        addSubview(stack)
    }

    func setAvailability(kz: Bool, vk: Bool) {
        kzAvailable = kz
        vkAvailable = vk
        updateDots()
    }

    func setConnected(_ value: Bool) {
        connected = value
        updateDots()
    }

    private func updateDots() {
        let kzLive = connected && selectedMode == .kz && kzAvailable
        let vkLive = connected && selectedMode == .vk && vkAvailable
        kzDot.backgroundColor = kzLive ? Theme.greenTop : (kzAvailable ? Theme.greenTop.withAlphaComponent(0.75) : Theme.textDim.withAlphaComponent(0.45))
        vkDot.backgroundColor = vkLive ? Theme.greenTop : (vkAvailable ? Theme.greenTop.withAlphaComponent(0.75) : Theme.textDim.withAlphaComponent(0.45))
    }

    private func updateLabels() {
        kzLabel.textColor = selectedMode == .kz ? Theme.textPrimary : Theme.textSecondary
        vkLabel.textColor = selectedMode == .vk ? Theme.textPrimary : Theme.textSecondary
        updateDots()
        applyThumb(progress: selectedMode == .kz ? 0 : 1)
    }

    private func applyThumb(progress: CGFloat) {
        let travel = max(0, bounds.width * 0.5 - 4)
        if thumbLeading != nil {
            thumbLeading.constant = 4 + travel * progress
        }
        let top = progress < 0.5 ? Theme.greenTop : Theme.blueTop
        let bottom = progress < 0.5 ? Theme.greenBottom : Theme.blueBottom
        thumbView.backgroundColor = blend(from: top, to: bottom, amount: 0.5)
        thumbView.layer.borderWidth = 0
    }

    private func blend(from: UIColor, to: UIColor, amount: CGFloat) -> UIColor {
        var fr: CGFloat = 0, fg: CGFloat = 0, fb: CGFloat = 0, fa: CGFloat = 0
        var tr: CGFloat = 0, tg: CGFloat = 0, tb: CGFloat = 0, ta: CGFloat = 0
        from.getRed(&fr, green: &fg, blue: &fb, alpha: &fa)
        to.getRed(&tr, green: &tg, blue: &tb, alpha: &ta)
        return UIColor(
            red: fr + (tr - fr) * amount,
            green: fg + (tg - fg) * amount,
            blue: fb + (tb - fb) * amount,
            alpha: fa + (ta - fa) * amount
        )
    }

    func setSelected(_ mode: TunnelMode, animated: Bool) {
        let target: CGFloat = mode == .kz ? 0 : 1
        if animated {
            thumbAnimator.animate(from: thumbProgress, to: target, duration: 0.20, easing: Animator.decelerate)
        } else {
            thumbProgress = target
            applyThumb(progress: target)
        }
        selectedMode = mode
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        if isEnabled, let touch = touches.first {
            let mode: TunnelMode = touch.location(in: self).x < bounds.width / 2 ? .kz : .vk
            setSelected(mode, animated: true)
        }
        super.touchesEnded(touches, with: event)
    }

    var onModeSelected: ((TunnelMode) -> Void)? {
        didSet {
            removeTarget(nil, action: nil, for: .valueChanged)
            addTarget(self, action: #selector(handleValueChanged), for: .valueChanged)
        }
    }

    @objc private func handleValueChanged() {
        onModeSelected?(selectedMode)
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        if thumbProgress == 0 || thumbProgress == 1 {
            applyThumb(progress: thumbProgress)
        }
    }
}
