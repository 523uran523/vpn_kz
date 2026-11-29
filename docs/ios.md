# iOS-клиент KZ VPN

Клиент для iPhone (`ios/`) построен на связке **Swift (UIKit + NEPacketTunnelProvider)** и общего **Go-ядра (`android/native/*_apple.go`)**, собираемого в статическую библиотеку `ios/Bridge/libvkcore.a`.

## Реализованная функциональность

- **Единый UI (`Sources/App/`):** экран в тёмной палитре `KZ VPN`, кнопка питания со свечением (`KZ` — зелёный, `VK` — синий, ошибка — красный), переключатель режимов, две карточки скорости (`↓ ПРИЁМ`, `↑ ПЕРЕДАЧА`), лист настроек (`Подключение`, `Загрузка конфигов`, `Авто переключение режима`, `Проверка сети`, `Журнал событий`).
- **Общее ядро (`Sources/Shared/`, `android/native/`):**
  - `VKCore.swift` + `ios/Bridge/libvkcore.h` передают нуль-терминированные C-строки и события сети в Go-ядро (`KZValidate`, `KZValidateKZ`, `KZStartIosWithFd`, `KZStop`, `KZStatus`, `KZPathChanged`, `KZFindUtunFd`).
  - `PacketTunnelProvider.swift` безопасно определяет `utun` fd (сначала проверяя `responds(to: NSSelectorFromString("socket"))`, затем `KZFindUtunFd()`), поднимает туннель без конфликта двух читателей `utun` и корректно обрабатывает сбои при переключении режимов.
  - `EnrollClient.swift` + `SettingsViewController.swift`: встроенная активация ключа `KZVK-XXXX-XXXX-XXXX` и ссылки VK через `POST https://kzvk.212-19-134-251.sslip.io:8443/api/activate` с автоматическим импортом обоих профилей (`KZ` и `VK`).
  - `ProfileStore.swift` шифрует профили и ключ устройства через CryptoKit AES-GCM под `NSLock` и классом защиты `completeUntilFirstUserAuthentication`, а также нормализует ссылки звонков `vk.com`/`m.vk.com`/`vk.me` → `vk.ru`.
  - В `kz_apple.go` и `runtime_apple.go` перед запуском нового режима предварительно останавливается любая активная сессия, настроен лимит памяти Go (`24 MiB`) и `GODEBUG=asyncpreemptoff=1` под лимит Jetsam.

## Сборка и требования

- Сборка возможна только на **macOS** с установленными Xcode, `go` и `xcodegen`.
- `ios/project.yml` автоматически запускает `./ios/build-core.sh` (собирающий `sing-box` 1.14.3 и `vk-turn-proxy` в `ios/Bridge/libvkcore.a`) при отсутствии архива перед линковкой.
- Генерация проекта: `cd ios && xcodegen generate`.
- Для установки на физический iPhone требуется платный аккаунт Apple Developer (`NetworkExtension` + App Group `group.local.kzvk.ios`).
- Архивные файлы `ios/HANDOFF.md` и `ios/HANDOFF-IPHONE-FULL.md` сохранены как историческая справка; тестирование на реальном iPhone выполняет владелец.
