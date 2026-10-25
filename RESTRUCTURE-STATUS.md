# Реструктуризация VPN — состояние на 25.10.2026

Работа прервана на середине по указанию владельца. Изменения в рабочем дереве
и в индексе (`git add -A` выполнен), **без commit и без push**.

Открывать чтение этого файла вместе с `HANDOFF-RESTRUCTURE.md` — там исходное
задание, целевая структура и границы.

## Обновлено вечером 25.10.2026 (закрыто)

- **Б0 закрыт:** в `windows/Check.ps1` `$appRoot = Split-Path -Parent $PSScriptRoot`;
  вывод PNG возвращён в `windows/design` (ошибочный `$appRoot\design` создавал
  лишний каталог `design/` в корне проекта).
- **Б2 частично:** `private-location.json` проверен — старого пути `VPS-Control`
  в нём нет (файл в `.gitignore`, значения не выводились).
- **Б5.1–5.3 прогнаны:** `windows/Build.ps1` собирает `windows/KZ-VPN.exe`;
  `windows/Check.ps1` — 202 passed (было 173; добавлены проверки окна подключения и кнопок вставки);
  `server/enrollment`: `python -m unittest test_enroll` — 14 тестов OK.
- **Собран релиз `windows/releases/2026.10.25.1/`** и создан новый ярлык на
  рабочем столе: `KZ VPN.lnk` → `windows\releases\2026.10.25.1\KZ-VPN.exe`,
  флаг «от имени администратора» установлен. Старый `KZ.lnk` не тронут (он
  указывал на временную сборку в `windows/.build/test-2026.10.25.5/`).
- **Починен ввод в окне «Подключение»:** у полей «Ключ регистрации» и «Ссылка на
  звонок VK» появились явные кнопки «Вставить» и контекстное меню
  (Вставить/Скопировать/Очистить), автоформат ключа возвращён через
  `TextChanged -> ReformatLater`. Мёртвые `AttachPaste`/`ReadClipboard` удалены.
  Схему «сначала регистрация, потом конфиги» это не ломает: при наличии
  профилей (`EnrollClient.HasProfiles`) форма скрывается, пути остаются доступными.

## Что уже сделано

### 1. Дерево перенесено (git видит это как rename, история сохранена)

| Было | Стало |
|---|---|
| `VPS-Control/Apple/` | `windows/` |
| `VPS-Control/Design/` | `windows/design/` |
| `VPS-Control/Releases/2026.10.19.1/` | `windows/releases/2026.10.19.1/` |
| `VPS-Control/WINDOWS-README.txt` | `windows/README.txt` |
| `VPS-Control/Android/` | `android/` |
| `VPS-Control/iPhone/` | `ios/` |
| `VPS-Control/Server-KZVK/` | `server/enrollment/` |
| `VPS-Control/Server-VK/` | `server/vk-backend/` |
| `VPS-Control/Transport/` | `transport/` |
| `Context/*.md` | `docs/*.md` (имена ещё НЕ переименованы) |

`VPS-Control/` физически удалён с диска (`rmdir` прошёл). В индексе остались две
`AD`-записи по exe (`VPS-Control/KZ-VPN.exe`, `VPS-Control/Builds/.../KZ-VPN.exe`) —
при `git commit -a` они уйдут как удаления.

Тулчейны в индекс НЕ попали — проверено: `git ls-files | wc -l` = 493, в
`git status --short` нет ни `.tools`, ни `toolchain`, ни `cache`, ни `*.exe` из
тулчейнов. `.gitignore` переписан под новые пути (`android/.tools/`,
`transport/toolchain/`, `transport/cache/`, `android/.build/`,
`transport/bin/*.exe`, `windows/KZ-VPN.exe`, `windows/Checks.exe`,
`windows/.build/`, `transport/upstream/.git-upstream-history/`).

### 2. Пути исправлены в скриптах Windows

- `windows/Build.ps1` — иконка/ресурс: `$PSScriptRoot\design\kz-app-icon.ico`;
  `ProcessHost.cs`: `$appRoot\transport\Diagnostic\ProcessHost.cs`
  (`$appRoot = Split-Path -Parent $PSScriptRoot` = корень проекта);
  выходной exe по умолчанию: `$PSScriptRoot\KZ-VPN.exe`.
- `windows/Build-Release.ps1` — релиз пишется в `$PSScriptRoot\releases\<версия>`;
  runtime-источники и `LICENSE`/`README.txt` — через `$appRoot\transport\...` и
  `$PSScriptRoot\README.txt`.
- `windows/Create-Shortcut.ps1` — цель ярлыка: `windows\releases\2026.10.25.1\KZ-VPN.exe`.

## Что НЕ сделано — продолжать отсюда

### Б0. КРИТИЧНО: сломанная строка в `windows/Check.ps1` (внёс я при правке)

В файле сейчас:

```powershell
$appRoot = $PSScriptRoot          # = ...\VPN\windows
... "$appRoot\transport\Diagnostic\ProcessHost.cs" ...   # -> windows\transport\... НЕ СУЩЕСТВУЕТ
```

Исправить на то же, что в `Build.ps1`:

```powershell
$appRoot = Split-Path -Parent $PSScriptRoot
```

(тогда `$appRoot\transport\Diagnostic\ProcessHost.cs` и вызов
`Checks.exe "$PSScriptRoot\design"` корректны; `$PSScriptRoot\design` для вывода
PNG уже правильный — проверьте, чтоChecks.exe принимает именно папку design.)

### Б1. Не исправлены пути в Android-скриптах (запись блокируется)

`android/Build.ps1` и `android/Configure-Phone.ps1` помечены `Hidden, Archive`
(OneDrive), редактор отдаёт `EPERM: operation not permitted`, `Set-Content` и
`[IO.File]::WriteAllText` — `UnauthorizedAccessException`.

Что менять (после снятия блокировки):

- `android/Build.ps1:19` — `'Transport'` → `'transport'`
  (`$transportRoot = Join-Path (Split-Path $androidRoot -Parent) 'Transport'`)
- `android/Configure-Phone.ps1:7` — `'Transport\Diagnostic\private-location.json'`
  → `'transport\Diagnostic\private-location.json'`

Варианты обхода блокировки: правка через apply_patch в реальном контексте
владельца; либо `attrib -H` + запись; либо временно выгрузить файл, изменить и
вернуть. На Windows пути регистронезависимы, поэтому сборки работают и сейчас —
правка косметическая, но её требует задание («не осталось жёстких строк»).

### Б2. Не обновлён `AGENTS.md`

Там по-прежнему: `VPS-Control`, `VPS-Control/Apple`, ссылки `Context/*.md`,
путь сборки и junction. Нужно:

- корень проекта и путь «Исходное дерево сохранено как `VPS-Control`» — удалить
  или переписать (папки больше нет);
- `Context/SERVER.md` → `docs/SERVER.md` и т.д. (или → новые lowercase-имена,
  если решите переименовать docs);
- упоминание `VPS-Control/Apple` как Windows-исходников → `windows/`;
- команду junction оставить как есть (путь к KIT вне проекта не менялся).

### Б3. Не написаны `README.md` и `docs/architecture.md`

`README.md` в корне существует (старый), требует полной переработки по списку
задания: что это, архитектура в двух абзацах, таблица приложений (Windows /
Android / iOS — где лежит, версия, как собрать), сервер и выдача ключей,
быстрый старт, ссылки на `docs/` и `AGENTS.md`, раздел «Безопасность».

`docs/architecture.md` — не создан. Обязателен по прямой просьбе владельца:
схема потоков, порты (443 VLESS Reality, 56001/51888 WireGuard+TURN), службы,
где какой конфиг, **как генерируются ключи** (Reality X25519, WireGuard X25519,
одноразовые ключи активации `KZVK-XXXX-XXXX-XXXX`, где хранятся `device.key` и
`admin.secret`, что одноразовое, что постоянное). Секреты не печатать.

`docs/server.md` — дополнить разделом выдачи ключей (сервис `kzvk-enroll`,
TTL 24 ч, лимиты, где `admin.secret`).

### Б4. Docs: переименование и относительные ссылки

`docs/` пока содержит `ANDROID.md, DECISIONS.md, HISTORY.md, SERVER.md, WINDOWS.md`.
Задание просит понятные имена (`android.md`, `windows.md`, `server.md`,
`architecture.md`, `decisions.md`, `history.md`). При переименовании через
git mv — затем починить перекрёстные ссылки внутри docs и в `AGENTS.md`.
В `docs/history.md` допустимы исторические упоминания `VPS-Control`.

### Б5. Проверки (пока ни одна после переноса не прогнана)

1. `powershell -ExecutionPolicy Bypass -File windows\Build.ps1` → `windows\KZ-VPN.exe`.
2. `powershell -ExecutionPolicy Bypass -File windows\Check.ps1` → не менее 173 Expect
   (число актуализировано в `HANDOFF-RESTRUCTURE.md`).
3. `cd server/enrollment && python -m unittest test_enroll` → 14 тестов OK.
4. `powershell -ExecutionPolicy Bypass -File android\Build.ps1 -SkipNative`.
5. `git status --short` — глазами на лишнее; `git ls-files | wc -l` ≈ 493.

### Б6. Сломанные ярлыки (последствие переноса)

На рабочем столе (`C:\Users\523ur\OneDrive\Desktop`) `KZ.lnk` указывает на
удалённый `...\VPN\VPS-Control\KZ-VPN.exe`. Пересоздать через
`windows/Create-Shortcut.ps1` (он теперь целиется в `windows\releases\2026.10.25.1\KZ-VPN.exe`,
а такого релиза ещё нет — сначала собрать или поправить цель).
Старый `KZ.lnk` владелец просил не трогать без спроса — пересоздание согласовать.

## Что НЕ тронуто (намеренно)

- `transport/upstream/` (GPL-3.0 форк) — содержимое не менялось;
- `windows/releases/2026.10.19.1/` и `android/Releases/*` — immutable;
- `android/.private/` (development-ключ подписи APK);
- `transport/Diagnostic/private-location.json` — в `.gitignore`, нужен приложению;
- логика приложений не менялась (кроме ранее закоммиченного фикса вставки);
- VPN, серверные службы, телефон — не трогались.

## Мелкие расхождения, замеченные по ходу

- `git status` показывает «перекрёстные» rename для файлов с идентичным
  содержимым (например `Transport/Diagnostic/Common.ps1` ↔
  `releases/2026.10.19.1/Transport/Diagnostic/Common.ps1`, `WINDOWS-README.txt` ↔
  `releases/.../README.txt`, два `LICENSE`). Это особенность определения
  переименований git по содержимому, а не потеря файлов — проверить при желании
  `git log --follow` на любом из них.
- `windows/Build-Release.ps1` в манифесте всё ещё содержит старую строку-описание
  `helper_source='../../Transport/upstream'` (текст, не путь).
- `windows/Checks.exe` лежит на диске, в индекс не входит (в `.gitignore`).
- Версии в `ReleaseInfo.cs` (`2026.10.25.1`) и в `Create-Shortcut.ps1` теперь
  согласованы; в `Build-Release.ps1` релизная папка тоже `2026.10.25.1`.

## Порядок продолжения (рекомендую)

1. Починить `$appRoot` в `windows/Check.ps1` (Б0) — иначе проверки не соберутся.
2. Прогнать `windows/Build.ps1` + `windows/Check.ps1` + unittest сервера (Б5.1–3).
3. Снять блокировку OneDrive и доправить Android-скрипты (Б1), прогнать Б5.4.
4. Обновить `AGENTS.md` (Б2), переименовать и причесать docs (Б3, Б4).
5. Пересобрать ярлык (Б6) — с разрешения владельца.
6. `git status --short` глазами (Б5.5) → владелец коммитит сам.
