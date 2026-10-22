import UIKit

final class ModeSwitchView: UIControl {
    var selectedMode: TunnelMode = .vk {
        didSet {
            updateLabels()
            if selectedMode != oldValue {
                sendActions(for: .valueChanged)
            }
        }
    }    var isEnabled: Bool = true { didSet { alpha = isEnabled ? 1 : 0.45 } }

    private let vkLabel = UILabel()
    private let kzLabel = UILabel()
    private let thumbView = UIView()
    private var thumbLeading: NSLayoutConstraint!
    private var thumbAnimator: Animator!
    private var thumbProgress: CGFloat = 0

    override init(frame: CGRect) {
        super.init(frame: frame)
        layer.cornerRadius = 26
        backgroundColor = Theme.rowTop
        layer.borderWidth = 1
        layer.borderColor = Theme.rowStroke.cgColor

        thumbView.layer.cornerRadius = 20
        thumbView.translatesAutoresizingMaskIntoConstraints = false
        addSubview(thumbView)

        configure(label: vkLabel, text: "VK")
        configure(label: kzLabel, text: "Казахстан")

        thumbLeading = thumbView.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 6)
        NSLayoutConstraint.activate([
            heightAnchor.constraint(equalToConstant: 52),
            widthAnchor.constraint(equalToConstant: 240),
            thumbLeading,
            thumbView.topAnchor.constraint(equalTo: topAnchor, constant: 6),
            thumbView.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -6),
            thumbView.widthAnchor.constraint(equalTo: widthAnchor, multiplier: 0.5, constant: -6),
            vkLabel.leadingAnchor.constraint(equalTo: leadingAnchor),
            vkLabel.topAnchor.constraint(equalTo: topAnchor),
            vkLabel.bottomAnchor.constraint(equalTo: bottomAnchor),
            vkLabel.widthAnchor.constraint(equalTo: widthAnchor, multiplier: 0.5),
            kzLabel.leadingAnchor.constraint(equalTo: vkLabel.trailingAnchor),
            kzLabel.topAnchor.constraint(equalTo: topAnchor),
            kzLabel.bottomAnchor.constraint(equalTo: bottomAnchor),
            kzLabel.trailingAnchor.constraint(equalTo: trailingAnchor)
        ])

        thumbAnimator = Animator { [weak self] value in
            self?.thumbProgress = value
            self?.applyThumb(progress: value)
        }
        updateLabels()
        applyThumb(progress: 0)
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not supported") }

    private func configure(label: UILabel, text: String) {
        label.text = text
        label.font = .systemFont(ofSize: 14, weight: .semibold)
        label.textAlignment = .center
        label.translatesAutoresizingMaskIntoConstraints = false
        addSubview(label)
    }

    private func updateLabels() {
        vkLabel.textColor = selectedMode == .vk ? Theme.textPrimary : Theme.textSecondary
        kzLabel.textColor = selectedMode == .kz ? Theme.textPrimary : Theme.textSecondary
        applyThumb(progress: selectedMode == .vk ? 0 : 1)
    }

    private func applyThumb(progress: CGFloat) {
        let travel = bounds.width / 2
        if thumbLeading != nil {
            thumbLeading.constant = 6 + travel * progress
        }
        let active = progress < 0.5 ? Theme.blueTop : Theme.greenTop
        let activeBottom = progress < 0.5 ? Theme.blueBottom : Theme.greenBottom
        thumbView.backgroundColor = blend(from: Theme.rowTop, to: activeBottom, amount: 0.55)
        thumbView.layer.borderWidth = 1
        thumbView.layer.borderColor = active.withAlphaComponent(0.5).cgColor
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
        if animated {
            thumbAnimator.animate(from: thumbProgress, to: mode == .vk ? 0 : 1, duration: 0.22, easing: Animator.decelerate)
        } else {
            thumbProgress = mode == .vk ? 0 : 1
            applyThumb(progress: thumbProgress)
        }
        selectedMode = mode
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        if isEnabled, let touch = touches.first {
            let mode: TunnelMode = touch.location(in: self).x < bounds.width / 2 ? .vk : .kz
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
