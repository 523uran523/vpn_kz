# Дополнительный APK/test сервер (TecnoServer)

- Отдельный личный проект: `C:\Users\523ur\Documents\MyProjects\TecnoServer`; Git: https://github.com/523uran523/TecnoServer.
- Хост: Android (Termux) на телефоне TECNO PHANTOM V Flip 5G. Nginx слушает порт `8080`, root `/data/data/com.termux/files/home/MeWeb`; SSH — `8022`.
- Назначение: раздача тестовых APK, испытания синхронизации пользователей/данных и безопасные эксперименты вне основного KZ VPN. Это не production-сервер VPN: он не заменяет sing-box, VK backend/relay и protected ports `443`, `56001`, `51888` сервера `212.19.134.251`.
- Канон проекта и подключение: `TecnoServer\README.md`, `CURRENT_STATE.md`, `QUICKSTART.md`. Логины, SSH-ключ, пароли Termux и команды `run-as` хранятся только там и в локальном приватном окружении; их не копировать в MD/Git.
- Для Android-сборок по-прежнему основные артефакты лежат в `android/Releases/`; TecnoServer подходит для ручных проверок/раздачи и сбора обратной связи.
- Не менять сеть, firewall, nginx/SSH/Termux этого телефона из чата VPN без отдельной согласованной задачи. Не считать его частью KZ/VK peer scheme.
