import UIKit

final class SettingsRowView: UIControl {
    private let iconView = UIView()
    private let iconLabel = UILabel()
    private let titleLabel = UILabel()
    private let subtitleLabel = UILabel()
    private let chevron = UILabel()
    private let accessory = UIView()

    var onTap: (() -> Void)?

    init(title: String, subtitle: String, symbolName: String, tintTop: UIColor, tintBottom: UIColor) {
        super.init(frame: .zero)
        translatesAutoresizingMaskIntoConstraints = false
        layer.cornerRadius = 18
        layer.borderWidth = 1
        layer.borderColor = Theme.rowStroke.cgColor
        backgroundColor = Theme.rowBottom

        iconView.layer.cornerRadius = 15
        iconView.translatesAutoresizingMaskIntoConstraints = false
        iconView.isUserInteractionEnabled = false
        addSubview(iconView)
        iconView.layer.insertSublayer(makeGradientLayer(top: tintTop, bottom: tintBottom), at: 0)

        iconLabel.text = symbolName
        iconLabel.font = .systemFont(ofSize: 17, weight: .semibold)
        iconLabel.textColor = .white
        iconLabel.textAlignment = .center
        iconLabel.translatesAutoresizingMaskIntoConstraints = false
        iconView.addSubview(iconLabel)

        titleLabel.text = title
        titleLabel.font = .systemFont(ofSize: 15, weight: .semibold)
        titleLabel.textColor = Theme.textPrimary
        titleLabel.translatesAutoresizingMaskIntoConstraints = false
        addSubview(titleLabel)

        subtitleLabel.text = subtitle
        subtitleLabel.font = .systemFont(ofSize: 12, weight: .regular)
        subtitleLabel.textColor = Theme.textSecondary
        subtitleLabel.numberOfLines = 1
        subtitleLabel.translatesAutoresizingMaskIntoConstraints = false
        addSubview(subtitleLabel)

        chevron.text = "\u{203A}"
        chevron.font = .systemFont(ofSize: 22, weight: .semibold)
        chevron.textColor = Theme.textDim
        chevron.translatesAutoresizingMaskIntoConstraints = false
        addSubview(chevron)

        accessory.translatesAutoresizingMaskIntoConstraints = false
        accessory.isUserInteractionEnabled = false
        addSubview(accessory)

        NSLayoutConstraint.activate([
            heightAnchor.constraint(equalToConstant: 64),
            iconView.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 12),
            iconView.centerYAnchor.constraint(equalTo: centerYAnchor),
            iconView.widthAnchor.constraint(equalToConstant: 40),
            iconView.heightAnchor.constraint(equalToConstant: 40),
            iconLabel.centerXAnchor.constraint(equalTo: iconView.centerXAnchor),
            iconLabel.centerYAnchor.constraint(equalTo: iconView.centerYAnchor),
            titleLabel.leadingAnchor.constraint(equalTo: iconView.trailingAnchor, constant: 12),
            titleLabel.topAnchor.constraint(equalTo: topAnchor, constant: 12),
            subtitleLabel.leadingAnchor.constraint(equalTo: iconView.trailingAnchor, constant: 12),
            subtitleLabel.topAnchor.constraint(equalTo: titleLabel.bottomAnchor, constant: 2),
            accessory.trailingAnchor.constraint(equalTo: chevron.leadingAnchor, constant: -8),
            accessory.centerYAnchor.constraint(equalTo: centerYAnchor),
            accessory.widthAnchor.constraint(equalToConstant: 46),
            accessory.heightAnchor.constraint(equalToConstant: 26),
            chevron.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -14),
            chevron.centerYAnchor.constraint(equalTo: centerYAnchor)
        ])

        addTarget(self, action: #selector(tapped), for: .touchUpInside)
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not supported") }

    private func makeGradientLayer(top: UIColor, bottom: UIColor) -> CAGradientLayer {
        let gradient = CAGradientLayer()
        gradient.colors = [top.cgColor, bottom.cgColor]
        gradient.startPoint = CGPoint(x: 0.5, y: 0)
        gradient.endPoint = CGPoint(x: 0.5, y: 1)
        gradient.frame = CGRect(x: 0, y: 0, width: 40, height: 40)
        gradient.cornerRadius = 15
        return gradient
    }

    func attach(accessoryView: UIView) {
        accessoryView.translatesAutoresizingMaskIntoConstraints = false
        accessory.addSubview(accessoryView)
        NSLayoutConstraint.activate([
            accessoryView.leadingAnchor.constraint(equalTo: accessory.leadingAnchor),
            accessoryView.trailingAnchor.constraint(equalTo: accessory.trailingAnchor),
            accessoryView.topAnchor.constraint(equalTo: accessory.topAnchor),
            accessoryView.bottomAnchor.constraint(equalTo: accessory.bottomAnchor)
        ])
    }

    func hideChevron() {
        chevron.isHidden = true
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        iconView.layer.sublayers?.first?.frame = iconView.bounds
    }

    @objc private func tapped() {
        onTap?()
    }
}
