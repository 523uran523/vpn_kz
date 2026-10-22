import UIKit

final class MiniToggleView: UIControl {
    var isOn: Bool = false { didSet { updateAppearance() } }
    var onToggle: ((Bool) -> Void)?

    private let track = UIView()
    private let knob = UIView()
    private var knobLeading: NSLayoutConstraint!

    override init(frame: CGRect) {
        super.init(frame: frame)
        track.layer.cornerRadius = 13
        track.translatesAutoresizingMaskIntoConstraints = false
        track.isUserInteractionEnabled = false
        addSubview(track)

        knob.layer.cornerRadius = 10
        knob.backgroundColor = .white
        knob.translatesAutoresizingMaskIntoConstraints = false
        track.addSubview(knob)

        knobLeading = knob.leadingAnchor.constraint(equalTo: track.leadingAnchor, constant: 3)
        NSLayoutConstraint.activate([
            widthAnchor.constraint(equalToConstant: 46),
            heightAnchor.constraint(equalToConstant: 26),
            track.leadingAnchor.constraint(equalTo: leadingAnchor),
            track.trailingAnchor.constraint(equalTo: trailingAnchor),
            track.topAnchor.constraint(equalTo: topAnchor),
            track.bottomAnchor.constraint(equalTo: bottomAnchor),
            knobLeading,
            knob.centerYAnchor.constraint(equalTo: track.centerYAnchor),
            knob.widthAnchor.constraint(equalToConstant: 20),
            knob.heightAnchor.constraint(equalToConstant: 20)
        ])

        updateAppearance(animated: false)
        addTarget(self, action: #selector(tap), for: .touchUpInside)
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not supported") }

    private func updateAppearance(animated: Bool = true) {
        UIView.animate(withDuration: animated ? 0.18 : 0) {
            self.track.backgroundColor = self.isOn ? Theme.greenBottom : Theme.rowStroke
        }
        knobLeading.constant = isOn ? 23 : 3
        if animated {
            UIView.animate(withDuration: 0.18, delay: 0, options: [.curveEaseOut]) {
                self.layoutIfNeeded()
            }
        }
    }

    @objc private func tap() {
        isOn.toggle()
        onToggle?(isOn)
    }
}
