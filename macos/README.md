# macOS KZ VPN — клиент и консольный helper

Для macOS реализованы два согласованных компонента, повторяющие логику и визуальный стиль Windows, Android и iOS:

1. **`macos-kz`** (`macos/*.go`) — консольный CLI/daemon на Go для обоих режимов:
   - **KZ:** запускает `sing-box` с предварительной проверкой (`sing-box check`), автоматической очисткой несовместимых полей (`dns_mode`, `dns_address`), добавлением резервного DoH DNS и правил `sniff`/`hijack-dns`, а также опросом Clash `/traffic` для живой статистики.
   - **VK:** принимает как сырой `vk-profile.json`, так и готовый `transport.json`, нормализует URL звонка (`vk.com`/`vk.me`/`m.vk.com` → `vk.ru`) и порт сервера `:56001`, формирует валидный JSON для `kz-vk-full-transport` (`check -config <abs>` / `run -config <abs>`) и читает JSON-события состояния/трафика в локальный `/status`.
2. **`macos/App`** — полностью автономное нативное приложение `KZ VPN.app` на AppKit (`422×624`):
   - **Всё внутри `.app` из коробки:** скрипт сборки `macos/Makefile` компилирует из исходников репозитория сразу все три бинарника (`macos-kz`, `sing-box` v1.14.3 и `kz-vk-full-transport`) в `macos/App/Vendor/bin/`, а `project.yml` копирует их в `KZ VPN.app/Contents/MacOS/`. Ставить `brew install sing-box` вручную не нужно.
   - **Права для TUN:** при нажатии «ВКЛЮЧИТЬ» от обычного пользователя приложение запрашивает системное окно администратора / Touch ID для поднятия `utun`, а при выключении или `Cmd+Q` корректно останавливает helper через локальный HTTP `POST /stop`.
   - Главное окно (`MainViewController`): кнопка питания со свечением, переключатель `KZ / VK` с индикаторами доступности профилей, две карточки скорости (`ru_RU` форматирование), скрываемая кнопка «Следить за Claude».
   - Лист настроек (`SettingsSheetController`): активация ключа `KZVK-...` + ссылки звонка VK с автоматическим созданием локальной пары ключей Curve25519 и загрузкой обоих профилей (`KZ` и `VK`), импорт `.json`-профиля, тумблер «Следить за Claude» и проверка `TCP 443` / `HTTPS 8443`.

## Запуск helper в консоли

```sh
# Обычный KZ (требует root для создания utun)
sudo ./macos-kz -mode kz -config ./kz-config.json

# VK-туннель (через kz-vk-full-transport)
sudo ./macos-kz -mode vk -config ./vk-profile.json

# Офлайн-проверка и санитизация без запуска туннеля
./macos-kz -mode kz -config ./kz-config.json -check
./macos-kz -mode vk -config ./vk-profile.json -check
```

По умолчанию конфиги также ищутся в `./`, `./config/`, `~/Library/Application Support/KZVPN/` и `~/.config/kzvpn/`.

## Сборка и тесты («из коробки»)

```sh
# Сразу собрать KZ VPN.app + установщики KZ-VPN-macOS.dmg и KZ-VPN-macOS.pkg (на Mac)
cd macos
make check
make installer   # или ./build-installer.sh --host-only для быстрой сборки под свой Mac

# Либо ручная сборка проекта в Xcode:
make
cd App && xcodegen generate && open KZVpnMac.xcodeproj
```

Для локальной быстрой сборки только под архитектуру текущего Mac используйте `make -C macos vendor-host` или `./build-installer.sh --host-only`.
