# Задание: реструктурировать проект VPN

Промт для внешнего исполнителя (KODA-BASE). Самодостаточный: всё нужное —
ниже. Читать целиком перед первой правкой.

## Контекст

Личный проект владельца: VPN-сервер в Казахстане (`212.19.134.251`) и три
клиента — Windows, Android, iOS. Сейчас всё лежит в одной папке
`VPS-Control`, которая исторически называлась иначе и уже не отражает
содержимое: внутри неё и Windows-клиент (папка `Apple` — это **не** macOS),
и Android, и iPhone, и серверные скрипты, и общий Go-транспорт.

Задача — привести дерево в порядок: чтобы новый человек открыл корень,
прочитал `README.md`, и сразу понял, где что.

Корень проекта: `C:\Users\523ur\Documents\MyProjects\VPN`. Репозиторий Git,
ветка `main`, remote `origin`.

## Целевая структура

```
VPN/
├── README.md              ← описание всего проекта и всех приложений
├── docs/                  ← детальная документация
│   ├── server.md
│   ├── windows.md
│   ├── android.md
│   ├── ios.md
│   ├── architecture.md
│   ├── decisions.md
│   └── history.md
├── windows/               ← Windows-клиент (C#/WPF)
├── android/               ← Android-клиент (Java + Go/JNI)
├── ios/                   ← iOS-клиент (Swift)
├── server/                ← серверные скрипты и конфигурация
└── transport/             ← общий Go-транспорт VK (используется Windows и Android)
```

Точные имена папок — на ваше усмотрение, но требование владельца
однозначное: **README сверху, отдельная папка документации, отдельные папки
Android / iPhone / Windows, отдельная папка серверных скриптов с описанием
генерации ключей и архитектуры VPN**.

## Что где лежит сейчас

| Сейчас | Что это | Куда |
|---|---|---|
| `VPS-Control/Apple/` | Windows-клиент C#/WPF (33 файла) | `windows/` |
| `VPS-Control/Design/` | иконка приложения + PNG-превью окон | иконку в `windows/`, превью в `docs/images/` |
| `VPS-Control/Releases/2026.10.19.1/` | готовый Windows-релиз | `windows/releases/2026.10.19.1/` |
| `VPS-Control/WINDOWS-README.txt` | README Windows-релиза | `windows/README.txt` |
| `VPS-Control/Android/` | Android-клиент | `android/` |
| `VPS-Control/iPhone/` | iOS-клиент | `ios/` |
| `VPS-Control/Server-KZVK/` | сервис регистрации устройств (Python) | `server/enrollment/` |
| `VPS-Control/Server-VK/` | staging-скрипты VK-backend (Python) | `server/vk-backend/` |
| `VPS-Control/Transport/` | общий Go-транспорт VK | `transport/` |
| `VPS-Control/Builds/` | старый билд EXE | **удалить** |
| `Context/*.md` | документация | `docs/` |
| `AGENTS.md` | правила работы в чатах | оставить в корне |
| `PROJECT-CONTEXT.md` | краткий контекст | влить в `README.md` |

## КРИТИЧНО: что удалять нельзя

Эти вещи выглядят как мусор, но их удаление ломает проект или необратимо:

- `**/Releases/**` — APK, EXE, манифесты. Это immutable-артефакты, они уже
  в Git. Не перезаписывать и не удалять.
- `**/.private/` — ключ development-подписи Android. В Git его нет, но он
  нужен для сборки APK.
- `**/Transport/bin/*.exe`, `Transport/bin/*.json` — собранные runtime-бинарники
  транспорта, нужны для запуска Windows-клиента. В Git не входят.
- `Transport/toolchain/`, `Transport/cache/` — Go-тулчейн и кэш модулей
  (несколько ГБ). Нужны для offline-сборки. В Git не входят.
- `Android/.tools/` — JDK, SDK, NDK, adb. Несколько ГБ, нужны для сборки.
- `Transport/Diagnostic/private-location.json` — locator с путём к приватному
  корню профилей. В Git не входит, но нужен приложению.
- `Transport/upstream/` — 318 из 481 отслеживаемых файлов, модифицированный
  форк на GPL-3.0. Не трогать содержимое.
- `.claude/` — junction на внешний каталог навыка. В Git не входит.

Правило: если сомневаетесь — не удаляйте, а перенесите.

## Что можно и нужно удалить

Проверьте каждое перед удалением; если файл не подходит под описание —
оставьте:

- `VPS-Control/Builds/` — единственный старый `KZ-VPN.exe` от 19.10.2026,
  заменён релизом в `Releases/`. Уже в `.gitignore`.
- `VPS-Control/Design/` — устаревшие варианты дизайна: `kz-vpn-variant-1..5.png`,
  `window-narrow.png`, `window-preview.png`, `kz-vpn-small.png`,
  `preview-check.html`, `Check-Preview.cjs`. Оставьте `kz-app-icon.ico`,
  `kz-app-icon.png`, `Render-KzIcon.ps1` и актуальные PNG окон.
- `**/__pycache__/`, `*.pyc` — кэш Python.
- `**/.build/` — regenerable кэш сборки Android.
- `VPS-Control/Android/server-enrollment-receipt.json`,
  `VPS-Control/Android/phone-peer-request.json` — разовые артефакты
  регистрации телефона; перенесите в `server/` как пример или удалите.

## КРИТИЧНО: сломанные пути

Скрипты сборки ходят в соседние папки через `Split-Path $PSScriptRoot -Parent`.
После переноса эти связи рвутся. Полный список, что надо поправить:

1. `windows/Build.ps1` (сейчас `Apple/Build.ps1`):
   `$appRoot = Split-Path -Parent $PSScriptRoot`, затем
   `$appRoot\Design\kz-app-icon.ico` и
   `$appRoot\Transport\Diagnostic\ProcessHost.cs`.
   → после переноса иконка и `ProcessHost.cs` должны лежать по новым путям.
2. `windows/Build-Release.ps1`: `$appRoot\Releases\2026.10.19.1`,
   `$appRoot\Transport\bin\*`, `$appRoot\Transport\upstream\LICENSE`,
   `$appRoot\WINDOWS-README.txt`. Пути внутри манифеста
   (`../../Transport/upstream`) тоже надо поправить.
3. `windows/Create-Shortcut.ps1`: `$vpnFolder\Releases\2026.10.19.1\KZ-VPN.exe`.
4. `android/Build.ps1`: `$transportRoot = Split-Path $androidRoot -Parent` +
   `'Transport'`; также `$transportRoot\upstream\LICENSE`.
5. `android/Configure-Phone.ps1`:
   `Split-Path $androidRoot -Parent` + `'Transport\Diagnostic\private-location.json'`.
6. `transport/Build-Transport.ps1`, `Build-FullV4.ps1`, `Prepare-LocalTest.ps1`
   используют `$PSScriptRoot` — самодостаточны, но проверьте.

**Обязательно проверьте, что в коде не осталось жёстких строк `VPS-Control`**
(кроме исторических упоминаний в `docs/history.md`).

## КРИТИЧНО: .gitignore

Сейчас `.gitignore` содержит пути с префиксом `VPS-Control/`:

```
VPS-Control/Android/.tools/
VPS-Control/Transport/toolchain/
VPS-Control/Transport/cache/
VPS-Control/Android/.build/
VPS-Control/Builds/
VPS-Control/Transport/bin/*.exe
VPS-Control/Transport/upstream/.git-upstream-history/
```

После переноса эти правила перестанут совпадать, и в индекс попадут
несколько гигабайт тулчейнов. **Сразу после переноса обновите `.gitignore`
под новые пути** и проверьте командой `git status --short`: там не должно
появиться `.tools`, `toolchain`, `cache`, `bin/*.exe`.

## Как переносить

Используйте `git mv`, чтобы сохранить историю файлов. Порядок:

1. Создать новые папки.
2. `git mv` по таблице выше.
3. Обновить пути в скриптах (список выше) и `.gitignore`.
4. Обновить `AGENTS.md`: корень проекта, пути к скиллу, ссылки на
   `Context/*.md` → `docs/*.md`. Junction `.claude/skills/dual-chat-dev`
   не пересоздавать, только поправить текст команды, если путь изменился.
5. Собрать и проверить (ниже).
6. Удалить пустой `VPS-Control/`.

## README.md в корне

Написать заново. Требования владельца — «описание всего проекта и всех
приложений». Обязательные разделы:

- Что это: личный VPN (KZ) + экспериментальный VK-туннель. Не продукт.
- Архитектура в двух абзацах: клиент → сервер `.251`; два режима —
  обычный KZ (sing-box / VLESS Reality, TCP 443) и VK (userspace WireGuard +
  TURN-relay, UDP 56001/51888). Ссылка на `docs/architecture.md`.
- Таблица приложений: Windows, Android, iOS — что это, где лежит, текущая
  версия, как собрать.
- Сервер: где скрипты, где регистрация устройств, как выдаются ключи.
- Быстрый старт для каждого приложения (одна-две команды).
- Ссылки на `docs/` и на `AGENTS.md`.
- Раздел «Безопасность»: что нельзя публиковать (UUID, приватные ключи,
  `vk_call_url`, пароли, профили), что агент не делает (не включает VPN на
  телефоне, не трогает серверные службы без задания).

## docs/

Перенести `Context/ANDROID.md`, `SERVER.md`, `WINDOWS.md`, `DECISIONS.md`,
`HISTORY.md` в `docs/` под понятными именами. Дополнительно написать:

- `docs/architecture.md` — как устроен VPN и сервер целиком: схема потоков,
  порты, службы, где какой конфиг, **как генерируются ключи** (Reality
  X25519, WireGuard X25519, ключи активации устройств, где они хранятся,
  что одноразовое, что постоянное). Это прямо просил владелец.
- `docs/server.md` — дополнить разделом про выдачу ключей: сервис
  регистрации, одноразовый ключ `KZVK-XXXX-XXXX-XXXX`, TTL 24 ч, лимиты,
  где лежит `admin.secret` (не печатать содержимое).

Внутри документов поправить относительные ссылки после переноса.

## Проверки перед сдачей

Выполнить и приложить вывод:

1. `powershell -ExecutionPolicy Bypass -File windows\Build.ps1`
   → должен собраться `KZ-VPN.exe` без ошибок.
2. `powershell -ExecutionPolicy Bypass -File windows\Check.ps1`
   → offline-проверки, сейчас 173 Expect. Число не должно уменьшиться.
3. `cd server\enrollment && python -m unittest test_enroll` → 14 тестов OK.
4. Сборка Android: `powershell -ExecutionPolicy Bypass -File android\Build.ps1 -SkipNative`
   (полная сборка native не нужна, если менялись только пути; если
   собираете полностью — это несколько минут).
5. `git status --short` — просмотреть глазами: не появилось ли лишнего.
6. `git ls-files | wc -l` — сравнить с исходным (491). Резкое изменение
   означает, что `.gitignore` поехал.

## Границы

- Не менять логику приложений, только пути и структуру.
- Не трогать `transport/upstream/` (GPL-3.0 форк).
- Не перезаписывать `Releases/`.
- Не публиковать и не логировать: UUID, приватные ключи, `vk_call_url`,
  `admin.secret`, пароли, содержимое профилей.
- Не запускать VPN, не подключаться к серверу, не менять серверные службы.
- Не делать `git commit` и `git push` — изменения оставить в рабочем дереве,
  коммит делает владелец. (Коммит `2592f6b` на `main` уже сделан до начала реструктуризации.)

## Что сдать

1. Новое дерево проекта (список папок верхнего уровня).
2. `README.md` и `docs/*.md`.
3. Обновлённые скрипты и `.gitignore`.
4. Вывод проверок из раздела выше.
5. Короткий отчёт: что перенесено, что удалено и почему, что осталось
   непроверенным.
