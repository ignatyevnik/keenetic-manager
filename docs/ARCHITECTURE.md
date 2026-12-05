# Архитектура Keenetic Manager

Документ отвечает на вопросы «что где лежит», «кто за что отвечает» и «как это работает целиком» —
от нажатия кнопки в GUI до команды `opkg upgrade` на роутере и до собранного `.deb`.

Версия на момент описания: **1.4.2**. Репозиторий: `github.com/ignatyevnik/keenetic-manager`.

---

## 1. Что делает проект

Управление роутерами Keenetic/Netcraze (и OpenWrt с Entware) с компьютера:

| Возможность | Как реализовано |
|---|---|
| Авторизация в веб-интерфейсе роутера | RCI-API KeeneticOS (`/auth`, challenge/realm) |
| Выполнение CLI-команд роутера | RCI `POST /rci/` с `{"parse": "..."}` |
| Дашборд (CPU/RAM/uptime/соединения) | `GET /rci/show/system` |
| Пакеты OPKG/APK | SSH в Entware, `opkg`/`apk` |
| Обновления nfqws2 | SSH + opkg/apk: проверка и установка `nfqws2-keenetic` |
| Редактор конфигов NFQWS | веб-панель `nfqws-keenetic-web` (`index.php`, `cmd=...`) |
| DNS, диски, клиенты, Wi-Fi, прошивка | RCI show/parse + SSH |
| GUI | WPF (Windows) и Avalonia (Linux/Windows/macOS) |
| CLI | `keenetic-cli` (Linux/Windows/macOS) |
| Пакеты | `.deb`, `.rpm`, pacman, AppImage, tar.gz, `.zip` (Windows) |

---

## 2. Структура репозитория

```
KeeneticDesktop/
├── KeeneticManager.slnx            # решение: Core + Cli + Gui + WPF
├── README.md                       # пользовательская документация
├── LICENSE                         # лицензия репозитория (MIT)
├── CODE_SIGNING_POLICY.md          # политика подписи для SignPath Foundation
├── PRIVACY.md                      # политика приватности (сеть, данные)
├── settings.example.json           # шаблон settings.json без секретов
├── .gitignore                      # bin/obj/dist/.tools, settings.json, .vs/.idea
├── .gitattributes                  # LF для скриптов, binary для png/ico/deb
│
├── Keenetic.Core/                  # общая библиотека (net10.0) — вся логика работы с роутером
│   ├── Keenetic.Core.csproj        # зависимости: SSH.NET
│   ├── AppSettings.cs              # модель настроек (адреса, логины, таймауты, флаги)
│   ├── SettingsStore.cs            # чтение/запись/удаление settings.json, пути ОС
│   ├── SshShell.cs                 # SSH.NET: одна команда = одно подключение, таймауты, stderr, exit code
│   ├── RciClient.cs                # Keenetic RCI: авторизация challenge/realm, show/parse/JSON
│   ├── PackageManagers.cs          # IPackageManager: opkg и apk (определение, список, upgrade)
│   ├── Nfqws.cs                    # поиск установленного nfqws, статус/старт/рестарт, обновления
│   ├── NfqwsWebClient.cs           # клиент веб-панели nfqws-keenetic-web (cmd=...)
│   ├── NfqwsConfig.cs              # разбор/формат nfqws2.conf + схема формы (порт configParser.ts)
│   ├── StrategyCatalog.cs          # каталог пресетов стратегий, применение, списки ipset
│   ├── Resources/strategies/       # catalog.json и ipset_*.list (из nfqws-keenetic-web, MIT)
│   ├── AppUpdateChecker.cs         # проверка обновлений приложения по GitHub Releases
│   └── KeeneticService.cs          # фасад: RCI + SSH + пакеты + nfqws + веб-панель для GUI/CLI
│
├── Keenetic.Cli/                   # консольное приложение (net10.0)
│   ├── Keenetic.Cli.csproj         # AssemblyName=keenetic-cli, InvariantGlobalization
│   ├── Program.cs                  # разбор аргументов, команды, вывод, коды возврата
│   └── legacy/Program.console-original.cs.txt  # архив первого прототипа (не компилируется)
│
├── Keenetic.Gui/                   # кросс-платформенный GUI (Avalonia 11)
│   ├── Keenetic.Gui.csproj         # Avalonia, Fluent-тема, Inter-шрифт, Assets
│   ├── Program.cs                  # AppBuilder, UsePlatformDetect, WithInterFont
│   ├── App.axaml / App.axaml.cs    # тема Dark, создание главного окна
│   ├── MainWindow.axaml            # разметка: меню + 10 панелей
│   ├── MainWindow.axaml.cs         # обработчики, таймер дашборда, диалоги, ZIP
│   ├── Assets/keenetic.png         # иконка окна (avares://keenetic-gui/...)
│   └── app.manifest                # DPI-aware для Windows (игнорируется на Linux)
│
├── KeeneticWPF/                    # Windows GUI (WPF, net10.0-windows)
│   ├── KeeneticWPF.csproj          # UseWPF, AvalonEdit, ссылка на Core
│   ├── App.xaml / App.xaml.cs      # точка входа приложения
│   ├── MainWindow.xaml             # тёмная тема, меню + панели
│   ├── MainWindow.xaml.cs          # та же логика, что в Avalonia-GUI
│   ├── AssemblyInfo.cs             # ThemeInfo
│   └── icon.ico                    # иконка
│
├── tools/
│   ├── build-linux.py              # publish + tar.gz + .deb + SHA256SUMS для linux-x64/arm64
│   └── build-windows.py            # publish + zip для win-x64 (WPF и CLI)
│
├── .github/workflows/
│   ├── build.yml                   # push/PR: сборка Windows-решения и Linux-проектов
│   └── release.yml                 # тег v*: Linux+Windows пакеты → GitHub Release
│
├── packaging/windows/
│   ├── keenetic-manager.wxs        # WiX 5: MSI-установщик (ярлыки, удаление, лицензия)
│   └── license.rtf                 # MIT для диалога лицензии в MSI
│
├── packaging/linux/
│   ├── build-all.sh                # всё сразу (deb + rpm + pacman + AppImage, если есть инструменты)
│   ├── deb/build-deb.sh            # обёртка над tools/build-linux.py --targets …
│   ├── rpm/keenetic-cli.spec       # RPM-спека CLI
│   ├── rpm/keenetic-gui.spec       # RPM-спека GUI (desktop + иконка)
│   ├── rpm/build-rpm.sh            # rpmbuild для cli/gui
│   ├── arch/PKGBUILD               # Arch-пакет CLI
│   ├── arch/PKGBUILD.gui           # Arch-пакет GUI
│   ├── arch/build-pacman.sh        # makepkg для cli/gui
│   ├── appimage/build-appimage.sh  # AppImage (TARGET=cli|gui)
│   ├── appimage/keenetic-cli.desktop
│   └── gui/keenetic-gui.desktop, keenetic-gui.png
│
├── docs/
│   ├── linux-gui.png               # скриншот GUI для README
│   └── ARCHITECTURE.md             # этот документ
│
└── dist/                           # артефакты сборки (в git не попадает)
    ├── keenetic-{cli,gui}_1.4.2_{amd64,arm64}.deb
    ├── keenetic-{cli,gui}-1.4.2-linux-{x64,arm64}.tar.gz
    ├── keenetic-{wpf,cli}-1.4.2-win-x64.zip
    └── SHA256SUMS
```

Что игнорируется и почему: `bin/`, `obj/` — результаты сборки; `dist/` — артефакты (публикуются в
GitHub Releases); `.tools/` — скачанный appimagetool; `settings.json` — локальные адреса/пароли.

---

## 3. Архитектура слоёв

```
┌──────────────────────────────┐   ┌──────────────────────────────┐
│ Keenetic.Gui (Avalonia)      │   │ KeeneticWPF (WPF, Windows)   │
│ MainWindow: панели + код-бин  │   │ MainWindow: те же панели      │
└──────────────┬───────────────┘   └──────────────┬───────────────┘
               │                                  │
               └──────────────┬───────────────────┘
                              ▼
                 ┌──────────────────────────┐
                 │ Keenetic.Core            │
                 │ KeeneticService (фасад)  │
                 │  ├─ RciClient            │  HTTPS + JSON, cookies
                 │  ├─ SshShell             │  SSH.NET, одна команда
                 │  ├─ IPackageManager      │  opkg / apk
                 │  ├─ NfqwsManager         │  поиск/статус/обновления
                 │  └─ NfqwsWebClient       │  index.php, cmd=...
                 └────────────┬─────────────┘
                              ▼
                 ┌──────────────────────────┐
                 │ Роутер                   │
                 │  KeeneticOS RCI (:443)   │
                 │  Entware SSH (:222)      │
                 │  nfqws-keenetic-web (:90)│
                 └──────────────────────────┘

                 ┌──────────────────────────┐
                 │ Keenetic.Cli             │
                 │ Program.cs → KeeneticService
                 └──────────────────────────┘
```

Ключевая идея: **вся работа с роутером живёт в `Keenetic.Core`**, а GUI и CLI — тонкие оболочки.
Логика не дублируется: один и тот же `KeeneticService` вызывается из трёх приложений.

---

## 4. Ядро: файл за файлом

### AppSettings.cs
Модель настроек, сериализуется в `settings.json`:

| Поле | Смысл |
|---|---|
| `BaseUrl`, `Login`, `Password` | RCI (KeeneticOS), например `https://192.168.1.1` |
| `SshHost/Port/User/Pass` | SSH в Entware (по умолчанию `root:222`) |
| `NfqwsWebUrl/Login/Pass` | веб-панель, обычно `http://router:90` |
| `NfqwsPackage`, `NfqwsWebPackage` | переопределение имён пакетов (`nfqws2-keenetic`, `nfqws-keenetic-web`) |
| `AllowUntrustedTls` | принимать самоподписанный сертификат |
| `CommandTimeoutSeconds` | таймаут SSH-команды (по умолчанию 300 с) |

Вычисляемые свойства: `EffectiveSshHost` (если SSH-хост пуст — берётся хост из `BaseUrl`),
`EffectiveSshUser`, `CommandTimeout`.

### SettingsStore.cs
Единая точка хранения настроек:

| ОС | Путь |
|---|---|
| Windows | `%APPDATA%\KeeneticManager\settings.json` |
| Linux/macOS | `$XDG_CONFIG_HOME/keenetic/settings.json` (обычно `~/.config/keenetic/…`) |
| Переопределение | `KEENETIC_CONFIG_DIR` |

Умеет: `Load` (с fallback на старый `settings.json` рядом с `.exe`), `Save` (создаёт каталог, на Unix
ставит права `600`), `Delete` (кнопка «Удалить сохранённые настройки»). Пароли в файле лежат
открытым текстом — это осознанное решение, поэтому файл закрыт правами владельца.

### SshShell.cs
Обёртка над SSH.NET. Модель: **одна команда = одно подключение** (просто и без состояния, роутер не
держит лишних сессий). Что делает:

1. `ConnectionInfo` с таймаутом подключения 15 с;
2. `client.Connect()`, команда с префиксом `export PATH=/opt/bin:/opt/sbin:$PATH`;
3. `cmd.CommandTimeout` из настроек; `cmd.Execute()`, `cmd.Error`, `cmd.ExitStatus`;
4. возвращает `SshResult(Output, Error, ExitCode)` + `Combined`;
5. при исключении — `SshResult.Failure(...)` с текстом, а не падение приложения.

### RciClient.cs
Работа с KeeneticOS RCI по HTTPS, `HttpClient` с `CookieContainer`.

Авторизация (как в веб-интерфейсе Keenetic):

```
GET  {BaseUrl}/auth
  → 401 + X-NDM-Challenge + X-NDM-Realm
md5    = MD5("login:realm:password")
key    = SHA256(challenge + md5)
POST {BaseUrl}/auth  {"login": "...", "password": key}   → cookie сессии
```

Далее:

* `GetJsonAsync("rci/show/system")` и т.п. — чтение состояния;
* `ParseAsync("interface WifiMaster0/AccessPoint0 ssid …")` — `POST /rci/` с `{"parse": "..."}`;
* `PostJsonAsync("rci/components/list", payload)` — служебные POST-эндпоинты;
* при `401` — одна повторная авторизация и повтор запроса;
* `AllowUntrustedTls` включает `ServerCertificateCustomValidationCallback`.

### PackageManagers.cs
Абстракция пакетного менеджера `IPackageManager` и две реализации.

Определение: `command -v opkg` / `command -v apk` по SSH. Opkg — приоритет (Keenetic/Entware).

| Операция | opkg | apk |
|---|---|---|
| обновить индексы | `opkg update` | `apk update` |
| список обновлений | `opkg list-upgradable` (формат `pkg - old - new`) | `apk --simulate -U upgrade [pkgs]` (разбор `Upgrading pkg (old -> new)`) |
| обновить | `opkg upgrade <pkg…>` (имена обязательны) | `apk -U upgrade <pkg…>` |
| версия | `opkg status pkg \| awk -F': ' '/^Version:/{print $2}'` | `apk list --installed pkg` → отрезать префикс |

Формат вывода opkg (`pkg - old - new`) — важная деталь: без разбора по `" - "` список обновлений
всегда был пустым, это была одна из найденных и исправленных ошибок.

### Nfqws.cs
Знает, как устроен пакет `nfqws2-keenetic` (и старый `nfqws-keenetic`):

* **поиск установленного**: init-скрипты `/opt/etc/init.d/S51nfqws2` (v2) и `/opt/etc/init.d/S51nfwsws`
  (v1), пакеты `nfqws2-keenetic` / `nfqws-keenetic` (+ `nfqws-keenetic-web`);
* **статус**: запуск init-скрипта с `status`, признак «работает» — строка `is running`;
* **версия**: из пакетного менеджера;
* **действия**: `start` / `stop` / `restart` того же скрипта;
* **проверка обновлений**: `opkg update` → `list-upgradable` → фильтр по пакету nfqws и веб-панели
  (веб-панель обновляется вместе с nfqws, если установлена);
* **установка**: `opkg upgrade <пакеты>` → `restart` службы; возвращается полный лог.

### NfqwsWebClient.cs
Клиент веб-панели `nfqws-keenetic-web` (PHP, `index.php`, form-urlencoded, `cmd=...`):

```
POST /index.php  cmd=login user=… password=…
POST /index.php  cmd=status | filenames | filecontent | filesave | filecreate |
                 fileremove | start | stop | restart | upgrade
```

Панель отвечает JSON: `{"status":0,"service":true,"version":"0.1.4-1",…}`; файлы — `files`,
`content`; действия — `output[]`. Клиент сам повторяет логин при `401`, кидает `KeeneticException`
на HTTP-ошибки.

### KeeneticService.cs
Фасад для UI/CLI. Держит `RciClient`, `NfqwsWebClient`, `IPackageManager` и найденную
`NfqwsInstallation` в кеше (поиск по SSH — дорогая операция), умеет `Invalidate()` после смены
настроек.

Методы по группам:

* RCI: `AuthenticateAsync`, `GetSystemAsync`, `ParseAsync`, `RebootAsync`;
* SSH/пакеты: `ProbeSshAsync`, `GetPackageManagerAsync`, `GetPackageUpdatesAsync`, `UpgradePackagesAsync`;
* nfqws: `DetectNfqwsAsync`, `GetNfqwsStatusAsync`, `CheckNfqwsUpdatesAsync`,
  `InstallNfqwsUpdatesAsync`, `NfqwsActionAsync`;
* данные: `GetDevicesAsync`, `GetDisksAsync`, `GetDnsServersAsync`, `ApplyDnsAsync`,
  `GetWifiInfoAsync`, `ApplyWifiSettingsAsync`, `ToggleWifiAsync`;
* диски: `DiskParser.ParseMedia` понимает оба формата `show media` — объект устройств в корне
  (`FlashStorage`, `Media0`) и `parse.media` от CLI; каждый смонтированный раздел выводится
  отдельной строкой (`устройство — label`), устройство без разделов — одной строкой с общим размером;
* прошивка: `GetFirmwareInfoAsync`, `CheckFirmwareAsync`, `InstallFirmwareAsync`;
* утилиты: `GetLocalIpAddress`, `HasSsh`, `HasWebPanel`.

Возвращаемые типы — записи (`DiskRow`, `DeviceRow`, `DnsServerRow`, `WifiInfo`, `FirmwareInfo`,
`FirmwareCheckResult`, `SystemSnapshot`), чтобы GUI/CLI не парсили JSON вручную.

---

## 5. Как работают ключевые сценарии

### 5.1. Дашборд

1. `KeeneticService.GetSystemAsync()` → `RciClient.GetJsonAsync("rci/show/system")`.
2. Разбор: `cpuload`, `memory` (`"45/512"`), `uptime` (секунды), `conntotal`, `hostname`.
3. GUI: раз в 3 секунды по `DispatcherTimer`, время ответа = замер HTTP-запроса (подписано
   «Ответ RCI», а не ping).
4. Wi-Fi SSID читаются из `rci/show/interface` (`WifiMaster0/AccessPoint0`).

### 5.2. Проверка обновлений NFQWS (через SSH)

```
DetectNfqwsAsync()          → init-скрипт + имя пакета (v1/v2)
GetPackageManagerAsync()    → opkg или apk
CheckNfqwsUpdatesAsync():
    <pm> update
    <pm> list-upgradable            (opkg)
    <pm> --simulate -U upgrade      (apk)
    фильтр: пакет nfqws + nfqws-keenetic-web (если установлен)
```

Результат — `NfqwsUpdateReport` с парами «текущая → доступная».

### 5.3. Установка обновлений NFQWS

```
InstallNfqwsUpdatesAsync():
    opkg upgrade nfqws2-keenetic nfqws-keenetic-web
    /opt/etc/init.d/S51nfqws2 restart
    вернуть лог (stdout + stderr + exit code)
```

В GUI после установки панель перечитывает статус и версию; в CLI — `nfqws update --yes`.

### 5.4. Редактор конфигов

1. `filenames` → список файлов (conf, list, log, lua);
2. выбор файла → `filecontent` → текст в редактор;
3. «Сохранить» → `filesave` (`filename`, `content`);
4. «Создать/Удалить» → `filecreate` / `fileremove` (системные файлы удалять нельзя);
5. «Экспорт/Импорт ZIP» → локально через `StorageProvider` GUI и `System.IO.Compression`.

### 5.5. Настройки и приватность

* При открытии панели «Подключение» сохранённые значения **скрыты**: поля пустые, в подсказке
  «сохранено — оставьте пустым, чтобы не менять».
* Пустое поле при сохранении не затирает сохранённое.
* Галочка «Показывать сохранённые значения» раскрывает адрес/логины/пароли (пароли под `*`).
* Кнопка «Удалить сохранённые настройки» удаляет `settings.json` и сбрасывает подключение.
* В WPF пароли не подставляются в поля, пустое поле = оставить прежнее значение.

### 5.6. Прошивка

```http
POST /rci/components/list  {"sandbox":"stable"}
← {"continued": true}
GET  /rci/components/list  (до 20 попыток, 1 раз в секунду)
← {"firmware":{"version":"…"},"local":{"version":"…"}}
```

Если версии различаются — предлагается установка: CLI-команда `components commit` (RCI parse),
роутер перезагружается.

---

### 5.7. Проверка обновлений приложения

`AppUpdateChecker` (Core) ходит в GitHub Releases API:

```text
GET https://api.github.com/repos/<owner>/<repo>/releases/latest
← { tag_name: "v1.4.2", html_url: "…/releases/tag/v1.4.2", body: "…", assets: [ { name: "….deb" }, … ] }
```

* версия приложения — `Assembly.GetEntryAssembly().GetName().Version` (то есть `<Version>` из csproj);
* репозиторий по умолчанию `ignatyevnik/keenetic-manager`, переопределяется `KEENETIC_UPDATE_REPO`
  (например, для форка);
* сравнение — по числовым компонентам (`v1.4.2` → `1.4.2`, суффиксы `-rc1`/`+build` отбрасываются);
* ответ `404` — «репозиторий/релизы не найдены», `403/429` — «GitHub ограничил частоту запросов»;
* автоустановки нет: GUI предлагает открыть страницу релиза (`Process.Start` + `UseShellExecute`,
  на Linux это xdg-open), CLI печатает ссылку и список файлов.

В GUI кнопка **«Проверить обновления»** стоит внизу левой панели под статусом подключения;
в CLI — команда `update` (и `--open`, `--json`).

## 6. CLI (`keenetic-cli`)

```
keenetic-cli [параметры] <команда>

info                      RCI + менеджер пакетов + статус nfqws
check                     обновления nfqws и всех пакетов
update                    обновление самого приложения (--open, --json)
nfqws status|start|stop|restart
nfqws check|update [--yes]
packages list|check|upgrade [--all] [--yes]
config path|show|init [--force]
```

Параметры: `--config`, `--base-url`, `--login`, `--password`, `--ssh-host`, `--ssh-port`,
`--ssh-user`, `--ssh-password`, `--web-url`, `--web-login`, `--web-password`,
`--package-manager opkg|apk|auto`, `--insecure`, `--timeout`, `--json`, `--yes`, `--open`,
`--help`, `--version`.

Окружение: `KEENETIC_CONFIG_DIR`, `KEENETIC_BASE_URL`, `KEENETIC_PASSWORD`, `KEENETIC_SSH_HOST`,
`KEENETIC_SSH_PASSWORD`, `KEENETIC_UPDATE_REPO`.

Коды возврата: `0` — успех, `1` — ошибка, `2` — аргументы, `3` — есть обновления (для скриптов).

Устройство: `Program.cs` разбирает аргументы в `Options`, загружает настройки, диспетчеризует
команды; всё остальное делает `KeeneticService`. `--json` сериализует те же данные, что выводятся
текстом.

---

## 7. Avalonia GUI (`keenetic-gui`)

* Одно окно `MainWindow`: слева меню, справа заголовок + панели.
* Все 10 панелей лежат в одном `Grid`, переключаются `IsVisible` (метод `ShowPanel`).
* Дашборд обновляется `DispatcherTimer` раз в 3 с; флаги `_dashboardBusy`, `_opkgBusy`,
  `_nfqwsBusy` и т.п. не дают запускать операции параллельно.
* Все обработчики — `async void` с `try/catch`, ошибки показываются в статусных `TextBlock`.
* Долгие операции (opkg update/upgrade) идут через `KeeneticService` (там `Task.Run` внутри
  `SshShell.RunAsync`), UI не блокируется.
* ZIP — через `StorageProvider` (нативные диалоги Linux/Windows/macOS).
* Тема — Fluent Dark, шрифт Inter вшит в приложение (кириллица не зависит от системы).
* Внизу левой панели — версия приложения и кнопка «Проверить обновления» (`AppUpdateChecker`).

## 8. WPF GUI (`KeeneticWPF`)

Windows-версия с тем же набором панелей и той же библиотекой `Keenetic.Core`. Отличия:

* разметка WPF, стили тёмной темы в `MainWindow.xaml`;
* редактор — `AvalonEdit` (подсветка INI), а не `TextBox`;
* диалоги — WPF `MessageBox` / `SaveFileDialog`;
* таймер и флаги — те же;
* настройки читаются/пишутся через `SettingsStore`, пароли в поля не подставляются.

WPF не собирается под Linux — для Linux сделан Avalonia-GUI, общий Core.

---

## 9. Сборка и упаковка

### 9.1. .NET-сборка

```powershell
dotnet build KeeneticManager.slnx -c Release
```

Версия задаётся `<Version>` в трёх `csproj` (`1.4.2`). `tools/build-linux.py` берёт её оттуда,
если не передан `--version`.

### 9.2. Linux-публикация

```bash
python3 tools/build-linux.py            # cli + gui, linux-x64 + linux-arm64
```

Для каждого RID: `dotnet publish -c Release -r <rid> --self-contained true` с опциями:

| Опция | Зачем |
|---|---|
| `PublishSingleFile=true` | один файл, без зависимостей от установленного .NET |
| `IncludeNativeLibrariesForSelfExtract=true` | нативные библиотеки (Skia, Avalonia, SSH.NET) внутри |
| `EnableCompressionInSingleFile=true` | меньше размер |
| `-p:Version=…` | версия в артефактах |
| `InvariantGlobalization=true` (в csproj) | не тянуть libicu на Linux |

Результат: ELF-бинарник ~40 МБ (GUI ~48 МБ), проверка магией `\x7fELF`.

### 9.3. Windows-публикация

```powershell
python tools/build-windows.py           # wpf + cli, win-x64
```

Те же флаги single-file, только RID `win-x64`. `KeeneticWPF.exe` (WPF) и `keenetic-cli.exe`
упаковываются в zip вместе с README: `keenetic-wpf-<ver>-win-x64.zip`,
`keenetic-cli-<ver>-win-x64.zip`. Проверка — PE-магия `MZ`. Скрипт дописывает суммы Windows-файлов
к существующему `dist/SHA256SUMS`. Есть режимы `--no-zip` (только publish, для подписи в CI) и
`--zip-only` (упаковать уже подписанные exe).

Установщик: WiX 5 (`dotnet tool install --global wix --version 5.0.2`,
`wix extension add -g WixToolset.UI.wixext/5.0.2`). Сценарий
`packaging/windows/keenetic-manager.wxs` собирает `keenetic-manager-<ver>-win-x64.msi`:
Program Files, ярлыки в «Пуск» и на рабочем столе, запись в «Программы и компоненты» с иконкой,
диалог лицензии (MIT), штатное удаление. Пути к exe, иконке и версия передаются в WiX через
`-d WpfDir=… -d CliDir=… -d ProductVersion=…`, поэтому скрипт не зависит от фиксированных каталогов.
Без WiX MSI пропускается (`--no-installer` отключает принудительно).

Подпись (опционально): в CI на тег `v*` exe отправляются в SignPath
(`signpath/github-action-submit-signing-request`), подписанные файлы проверяются через
`Get-AuthenticodeSignature` и только потом пакуются в zip и MSI. Без секретов `SIGNPATH_*` шаг
пропускается, релиз остаётся неподписанным.

### 9.4. `.deb`

`build-linux.py`:

* если в системе есть `dpkg-deb` — **эталонная сборка** через `dpkg-deb --root-owner-group --build`;
* иначе (Windows) — Python-сборщик в точности по формату `dpkg-deb`:
  ar-архив (`debian-binary`, `control.tar.gz`, `data.tar.gz`, имена без `/`),
  в `data.tar` есть корень `.` и все каталоги, `control` + `md5sums`;
* `Depends`: `ca-certificates`, `libc6`, `libssl3|libssl3t64|libssl1.1`, `libstdc++6`, `zlib1g`;
* `Recommends` (GUI): X11/fontconfig/GL-библиотеки с альтернативами `*t64` — apt ставит их по
  умолчанию, но установка не падает из-за переименований в Debian 13 / Ubuntu 24.04;
* имена пакетов: `keenetic-cli` и `keenetic-gui`.

После сборки выполняется самопроверка (`verify_deb`): состав ar, поля `control`, наличие корня,
каталога `./usr/bin`, ELF-магия и режим `0755`.

### 9.5. rpm / pacman / AppImage

Скрипты в `packaging/linux/` принимают `VERSION`, `RID`, `TARGET=cli|gui`:

```bash
packaging/linux/rpm/build-rpm.sh        # нужен rpmbuild
packaging/linux/arch/build-pacman.sh    # нужен makepkg
packaging/linux/appimage/build-appimage.sh  # нужен appimagetool (скачается в .tools/)
packaging/linux/build-all.sh            # всё, что доступно в системе
```

### 9.6. Релиз

Теги `v1.1.0`, `v1.1.1`, `v1.4.2` (аннотированные). В релиз кладутся **8 Linux-файлов + 2 Windows-zip
+ MSI + `SHA256SUMS`**; проверка у пользователя — `sha256sum -c SHA256SUMS`.

Релиз собирается автоматически: push тега `v*` запускает `.github/workflows/release.yml` — два джоба
(`ubuntu-latest` собирает `.deb`/tar.gz, `windows-latest` — exe, при наличии секретов подписывает их
через SignPath, затем zip), затем джоб `publish` скачивает артефакты, пересчитывает `SHA256SUMS`,
создаёт релиз (`--generate-notes`) и прикладывает все файлы.
Вручную то же самое можно сделать через `gh release create`.

### 9.7. Форма nfqws2.conf и пресеты стратегий

`NfqwsConfigDocument.Parse` разбирает `nfqws2.conf` в `NfqwsConfigValues`: поддерживает комментарии,
одинарные/двойные кавычки, многострочные значения, подстановку `$VAR`/`${VAR}` (глубина 5),
`NFQWS_EXTRA_ARGS` как `$MODE_*` или через `MODE_*`-переменные. `Format` меняет только значения
известных ключей, сохраняя комментарии, отступы и кавычки; отсутствующие не-default ключи
дописываются в конец. Round-trip на реальном `nfqws2.conf` из `nfqws2-keenetic` совпадает байт-в-байт.

`StrategyCatalog` грузит вшитый `Resources/strategies/catalog.json` (28 пресетов, MIT,
`nfqws-keenetic-web`). `ApplyPreset` переносит аргументы раздела, добавляет недостающие
`--blob`/`--lua-init` в `NFQWS_BASE_ARGS` (с учётом `--blob=alias:` и `--fastpath-workaround=`),
мёржит порты из `--filter-tcp/udp` в `TCP_PORTS`/`UDP_PORTS`. `ExceedsPortLimit` повторяет
ограничение `xt_multiport` (15 слотов, диапазон = 2).

В GUI кнопка «Форма…» в редакторе строит диалог по `NfqwsConfigSchema.Fields` (текст, многострочный
текст, чекбокс, режим). «Применить пресет» обновляет значения формы, «Сохранить в конфиг» —
`Format` + `filesave`, затем `EnsureStrategyListsAsync` догружает недостающие `ipset_*.list`
в `/opt/etc/nfqws2/lists/`. Форма доступна для `.conf`-файлов; для старого `nfqws.conf` остаётся
текстовый редактор.

### 9.8. Тесты

Отдельного тест-проекта нет. Проверки: `dotnet build` без предупреждений (в CI —
`.github/workflows/build.yml` на Windows и Linux), смоук-запуск GUI с тестовым конфигом,
структурная валидация `.deb` (сравнение с эталонным Debian-пакетом), `SHA256SUMS`, ручные прогоны
CLI (`info`, `update`, `config`, `nfqws check`).

---

## 10. Безопасность и ограничения

* TLS: самоподписанный сертификат роутера по умолчанию отклоняется; включается галочкой/`--insecure`.
  Keenetic Cloud (`*.keenetic.pro`) обычно отдаёт валидный сертификат.
* SSH host key не проверяется SSH.NET — защита только паролем.
* `settings.json` хранит пароли открытым текстом; на Linux ставится `chmod 600`, в UI они скрыты.
  Альтернатива для общих машин — переменные окружения.
* `opkg upgrade` меняет состояние роутера: CLI спрашивает подтверждение, для скриптов есть `--yes`.
* GUI требует X11 (Wayland через XWayland) и стандартные библиотеки; при `noexec` на `/tmp`
  single-file не распакуется — нужен `DOTNET_BUNDLE_EXTRACT_BASE_DIR`.
* Реальная проверка на живом Linux-хосте и на роутере из этой среды не выполнялась (нет доступа),
  поэтому всё проверялось сборкой/структурно/на тестовом конфиге.

---

## 11. Вопросы, которые могут задать (и короткие ответы)

**Почему два GUI?**
WPF не работает на Linux, а Avalonia кроссплатформенная. Логика вынесена в Core, поэтому обе
версии используют один `KeeneticService`.

**Почему SSH, а не веб-API для обновлений?**
Веб-панель `nfqws-keenetic-web` не имеет команды «только проверить обновление». Через SSH
получаем `list-upgradable`, версии и полный лог opkg. Веб-панель остаётся для редактора файлов.

**Как отличаете nfqws2 от nfqws?**
По наличию init-скрипта `S51nfqws2` / `S51nfwsws` и пакета `nfqws2-keenetic` / `nfqws-keenetic`.
Пакет v1 и v2 — разные, обновляется только установленный.

**Почему `opkg upgrade` с именами пакетов?**
В opkg-lede команда `upgrade` требует аргументов: без них печатается usage и ничего не обновляется.
Список берём из `list-upgradable`.

**Как поддерживается OpenWrt 25 (apk)?**
`PackageManagers.DetectAsync` проверяет `command -v opkg` и `command -v apk`; для apk проверка
обновлений идёт через `apk --simulate -U upgrade` и разбор `Upgrading pkg (old -> new)`.

**Почему .deb собирается без Linux?**
Формат `.deb` — это `ar` + `tar.gz`, его можно собрать на Python; на Linux при наличии
`dpkg-deb` используется он как эталон. Это и был баг 1.1.0: имена членов ar со слэшем и отсутствие
каталогов в `data.tar` — исправлено в 1.1.1.

**Почему бинарник 40 МБ?**
Self-contained single-file: внутри .NET-рантайм, Avalonia/Skia, SSH.NET. Зато не нужно ставить
.NET на машину пользователя.

**Зачем `InvariantGlobalization`?**
Чтобы .NET не требовал `libicu` (иначе пакет зависел бы от `libicu*`, у которого разные имена в
дистрибутивах).

**Где хранятся настройки?**
`%APPDATA%\KeeneticManager` (Windows) или `$XDG_CONFIG_HOME/keenetic` (Linux), переопределение —
`KEENETIC_CONFIG_DIR`. Пароли в UI скрыты, есть кнопка удаления.

**Что если роутер за NAT/без SSH?**
Будут работать RCI-панели; обновления пакетов и редактор через SSH/веб-панель — нет (нужны порты
222 и 90).

**Как добавить новую панель?**
1) метод в `KeeneticService` (RCI или SSH); 2) панель в `MainWindow.axaml` и `ShowPanel`;
3) обработчики в `MainWindow.axaml.cs`; 4) при необходимости — команда в CLI. Логику в UI не писать.

**Как приложение узнаёт о своих обновлениях?**
`AppUpdateChecker` запрашивает `releases/latest` на GitHub, сравнивает `tag_name` с версией сборки
(`<Version>` из csproj) и предлагает открыть страницу релиза. Кнопка — внизу левой панели GUI,
команда — `keenetic-cli update`. Репозиторий можно переопределить через `KEENETIC_UPDATE_REPO`.

**Есть ли тесты?**
Пока нет; проверки — сборка, смоук GUI, структурная проверка `.deb`, ручные прогоны CLI. Следующий
шаг — юнит-тесты на `SshShell`/`PackageManagers` с фейковым SSH и на парсер deb.

---

## 12. Куда смотреть при отладке

| Симптом | Где искать |
|---|---|
| «Ошибка RCI» | `RciClient.AuthenticateAsync`, сертификат (`AllowUntrustedTls`), `BaseUrl` |
| nfqws «не установлен» | `NfqwsManager.DetectAsync`, наличие `S51nfqws2` и пакета |
| «нет обновлений», хотя они есть | `PackageManagers.ListUpgradableAsync` (формат opkg), `opkg update` |
| ошибка SSH | `SshShell.Run` → `SshResult.Error`, `ProbeSshAsync` |
| редактор пуст | `NfqwsWebClient.GetFileNamesAsync`, URL панели, логин/пароль |
| «Не удалось проверить обновление» | `AppUpdateChecker.CheckAsync`, доступ к api.github.com, `KEENETIC_UPDATE_REPO` |
| GUI не стартует на Linux | зависимости X11/libGL, `DOTNET_BUNDLE_EXTRACT_BASE_DIR`, вывод stderr |
| .deb не ставится | `dpkg-deb -I`, `dpkg --print-architecture`, `apt --fix-broken install` |
