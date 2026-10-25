# macOS KZ VPN console client

Простой консольный wrapper для sing-box с конфигом KZ. Не включает GUI,
туннель запускается через локальный sing-box и останавливается по Ctrl+C.

## Запуск

```sh
sudo ./macos-kz -config ./kz-config.json
```

Если `sing-box` не в PATH, укажите путь:

```sh
sudo ./macos-kz -config ./kz-config.json -sing-box /opt/homebrew/bin/sing-box
```

Проверка конфига без запуска:

```sh
./macos-kz -config ./kz-config.json -check
```

Конфиг ищется в `./kz-config.json`, `./config/kz-config.json`,
`~/Library/Application Support/KZVPN/config.json` и
`~/.config/kzvpn/config.json`.

## Сборка

На macOS с установленным Go:

```sh
cd macos
make
```

На данной Windows-машине кросс-сборку можно выполнить инструментом
`transport/toolchain/go/bin/go.exe`:

```powershell
$env:GOOS='darwin'; $env:GOARCH='arm64'; $env:CGO_ENABLED='0'
& 'transport\toolchain\go\bin\go.exe' build -o macos\bin\macos-kz-darwin-arm64 .\macos
```

## Важно

- Для TUN-режима обычно требуется `sudo`.
- sing-box для macOS нужно установить или скачать отдельно.
- Не хранить в репозитории готовый `kz-config.json` с UUID, private/public
  keys и ссылками VK. Положите свой конфиг локально.

## Скорость KZ

Все клиенты подключаются к одному серверу и одному порту `443` (VLESS Reality).
Это не обязательно резка скорости на самом порту, но общая нагрузка идёт через
один вход, одну sing-box-инстанцию и одну исходящую сеть VPS. Для массовой
нагрузки лучше:
- разделять маршруты (только нужные домены/IP через VPN);
- проверить CPU/RAM/network VPS, TCP backlog, лимиты дескрипторов;
- включить BBR и оптимизировать TCP на сервере;
- снизить MTU до 1280 при нестабильности;
- при необходимости добавить отдельные inbound/узлы и распределять клиентов по DNS.
