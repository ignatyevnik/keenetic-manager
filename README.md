# Keenetic Manager

Приложение для управления роутерами Keenetic/Netcraze: RCI (KeeneticOS CLI), SSH-доступ в Entware,
веб-панель `nfqws-keenetic-web`, пакеты `opkg`/`apk` и проверка/установка обновлений **nfqws2**.

Подробное описание архитектуры, структуры и внутренних сценариев: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

Политика подписи и приватности: [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md),
[PRIVACY.md](PRIVACY.md).

| Проект | Платформы | Назначение |
|---|---|---|
| `Keenetic.Core` | `net10.0` | Общая библиотека: настройки, SSH, RCI, пакетные менеджеры, nfqws, веб-панель |
| `Keenetic.Gui` | Linux/Windows/macOS (`net10.0`, Avalonia) | Графическое приложение `keenetic-gui` |
| `Keenetic.Cli` | Linux/Windows/macOS (`net10.0`) | Консольное приложение `keenetic-cli` |
| `KeeneticWPF` | Windows (`net10.0-windows`) | Графическое приложение на WPF |

Решение: [KeeneticManager.slnx](KeeneticManager.slnx).

## Возможности

* Дашборд: CPU, RAM, uptime, соединения, SSID 2.4/5 ГГц, задержка RCI, перезагрузка.
* Пакеты: `opkg` (Entware/Keenetic) или `apk` (OpenWrt 25+) — проверка и установка обновлений.
* NFQWS: статус/версия, start/stop/restart, проверка и установка обновлений `nfqws2-keenetic`
  (и `nfqws-keenetic-web`), автоопределение `S51nfqws2`/`S51nfqws`.
* Редактор конфигов NFQWS через веб-панель: чтение, сохранение, создание, удаление,
  экспорт/импорт ZIP; форма `nfqws2.conf` с пресетами стратегий и проверкой портов.
* Автообновление логов NFQWS в редакторе (каждые 2 секунды, для выбранного `.log`).
* DNS (DoT/DoH), диски (Entware + media), подключённые устройства, Wi-Fi (SSID/пароль/вкл-выкл),
  прошивка KeeneticOS (каналы stable/preview/draft).
* Настройки в одном `settings.json` (Windows: `%APPDATA%\KeeneticManager`, Linux:
  `$XDG_CONFIG_HOME/keenetic`), переопределение через `KEENETIC_CONFIG_DIR`. Шаблон:
  [settings.example.json](settings.example.json).
* Проверка обновлений **самого приложения** по GitHub Releases: кнопка внизу боковой панели
  в GUI и `keenetic-cli update` (с `--open` — сразу открыть страницу релиза).

## Сборка

```powershell
dotnet build KeeneticManager.slnx -c Release

python tools/build-windows.py     # keenetic-wpf + keenetic-cli (win-x64, self-contained)
python tools/build-linux.py      # .deb и tar.gz (linux-x64/arm64)
```

Сборка на GitHub: `.github/workflows/build.yml` проверяет Windows-решение и Linux-проекты на push/PR,
`.github/workflows/release.yml` по тегу `v*` собирает Linux-пакеты и Windows-zip и публикует релиз
с ассетами автоматически.

## keenetic-cli

```
keenetic-cli [параметры] <команда> [аргументы]

info                            состояние роутера, менеджер пакетов, nfqws
check                           проверить обновления NFQWS и всех пакетов
update                          проверить обновление самого приложения
nfqws status|start|stop|restart
nfqws check                     проверить только nfqws2-keenetic + nfqws-keenetic-web
nfqws update [--yes]            установить обновления и перезапустить службу
packages list|check
packages upgrade [--all] [--yes]
config path|show|init [--force]
```

Параметры: `--ssh-host`, `--ssh-port`, `--ssh-user`, `--ssh-password`, `--base-url`, `--login`,
`--password`, `--web-url`, `--web-login`, `--web-password`, `--package-manager opkg|apk|auto`,
`--insecure`, `--timeout <сек>`, `--json`, `--yes`, `--open`, `--config <путь>`.

Коды возврата: `0` — успех, `1` — ошибка, `2` — неверные аргументы, `3` — доступны обновления.

```bash
keenetic-cli --ssh-host 192.168.1.1 --ssh-password '...' info
keenetic-cli update
keenetic-cli nfqws check --json
keenetic-cli nfqws update --yes
keenetic-cli packages upgrade --all --yes
```

## Linux GUI (Avalonia)

![Linux GUI](docs/linux-gui.png)

`keenetic-gui` — тот же функционал, что у WPF-версии, на Avalonia 11: левое меню, панели
«Дашборд», «Устройства», «Пакеты OPKG», «Сервис NFQWS», «Редактор NFQWS», «DNS», «Диски»,
«Wi-Fi», «Прошивка», «Подключение». Настройки общие с CLI (`settings.json` из Core).

Требования: X11-сессия (в Wayland работает через XWayland), `libx11`, `libfontconfig`,
`libfreetype`, `libgl`/`mesa`, `libxkbcommon`. Сам бинарник — self-contained single-file,
отдельный .NET Runtime не нужен (Avalonia/FontConfig/Skia поставляются внутри).

Запуск из распакованного tar.gz:

```bash
tar -xzf keenetic-gui-1.4.0-linux-x64.tar.gz
./keenetic-gui
```

> Если `$TMPDIR` смонтирован с `noexec`, single-file не сможет распаковать нативные библиотеки:
> задайте `DOTNET_BUNDLE_EXTRACT_BASE_DIR=$HOME/.cache/keenetic-gui` (каталог должен быть исполняемым).

## Обновления NFQWS

Обновление идёт **через SSH** и не требует веб-панели:

1. Определяется, что установлено: `nfqws2-keenetic` (init-скрипт `S51nfqws2`) или старый
   `nfqws-keenetic` (`S51nfqws`), и доступный пакетный менеджер — `opkg` или `apk`.
2. Проверка: `opkg update` + `opkg list-upgradable` (для apk — `apk --simulate -U upgrade`),
   фильтр по пакету nfqws и `nfqws-keenetic-web` (панель обновляется вместе с nfqws, если стоит).
3. Установка: `opkg upgrade <пакеты>` → перезапуск init-скрипта службы.

В GUI — кнопки на панели «Сервис NFQWS», в CLI — `nfqws check` / `nfqws update`.

Важно для `nfqws2`: пакет называется `nfqws2-keenetic`, фид —
`https://nfqws.github.io/nfqws2-keenetic/all` (`/opt/etc/opkg/nfqws2-keenetic.conf`). Если пакет
когда-то ставили вручную из `.ipk`, обновлений через opkg не будет — проверьте `ls /opt/etc/opkg/*.conf`.
Старый `nfqws-keenetic` и новый `nfqws2-keenetic` — разные пакеты, апгрейд выполняется только для установленного.

## Форма nfqws2.conf и пресеты стратегий

В редакторе NFQWS выберите `nfqws2.conf` и нажмите **«Форма…»** — конфиг откроется формой:
интерфейс, базовые аргументы, HTTP/QUIC/UDP/IPSet/дополнительная стратегия, режим
`NFQWS_EXTRA_ARGS`, порты, политика, IPv6, подробный лог. Форма меняет только значения: комментарии,
кавычки, отступы и многострочные блоки сохраняются (форматтер не переписывает файл «с нуля»).

* **Пресеты стратегий** — 28 готовых наборов из каталога `nfqws-keenetic-web` (MIT). «Применить
  пресет» подставляет аргументы во все разделы, добавляет недостающие `--blob`/`--lua-init` в
  `NFQWS_BASE_ARGS` и мёржит порты из `--filter-tcp/udp` в `TCP_PORTS`/`UDP_PORTS`.
* Недостающие списки ipset (`ipset_*.list`), на которые ссылается пресет, догружаются в
  `/opt/etc/nfqws2/lists/` через веб-панель.
* Проверка лимита `xt_multiport`: не больше 15 слотов (диапазон `1000:2000` занимает 2 слота).

Форма работает для `nfqws2.conf`; для старого `nfqws.conf` (nfqws v1) остаётся текстовый редактор.
Каталог вшит в `Keenetic.Core/Resources/strategies/`, источник и лицензия — в README рядом.

## Обновление приложения

Приложение проверяет свои обновления по GitHub Releases (репозиторий
`ignatyevnik/keenetic-manager`, переопределяется переменной `KEENETIC_UPDATE_REPO`):

* в GUI кнопка **«Проверить обновления»** находится внизу левой панели, под статусом подключения;
  если версия новее — предлагается открыть страницу релиза в браузере;
* в CLI — `keenetic-cli update` (код возврата `3`, если доступна новая версия) и
  `keenetic-cli update --open`, чтобы сразу открыть релиз; `--json` даёт машиночитаемый вывод.

Сравнивается версия запущенной сборки (`<Version>` из csproj, т.е. 1.4.0) с `tag_name`
последнего релиза. Автоматической установки нет: приложение не подменяет свои файлы, а открывает
страницу релиза, откуда скачивается нужный пакет (`.deb`/tar.gz для Linux, `.zip` для Windows). Такой
подход не требует прав администратора и одинаково работает для установленной версии и для
распакованного архива.

## Linux-сборка пакетов

`Docker`/`dpkg`/`rpmbuild` не нужны для базовых артефактов — публикация кросс-платформенная:

```bash
python3 tools/build-linux.py --version 1.4.0            # cli + gui, linux-x64 и linux-arm64
python3 tools/build-linux.py --targets gui              # только GUI
```

Готовые артефакты складываются в `dist/`:

| Формат | Как собрать | Файл |
|---|---|---|
| tar.gz | `python3 tools/build-linux.py` | `keenetic-{cli,gui}-<ver>-<rid>.tar.gz` |
| `.zip` (Windows) | `python tools/build-windows.py` | `keenetic-{wpf,cli}-<ver>-win-x64.zip` |
| `.msi` (Windows) | `python tools/build-windows.py` (нужен WiX 5) | `keenetic-manager-<ver>-win-x64.msi` |
| `.deb` | `python3 tools/build-linux.py` (без dpkg-deb) | `keenetic-{cli,gui}_<ver>_amd64.deb` |
| `.rpm` | `packaging/linux/rpm/build-rpm.sh` (нужен `rpmbuild`, целевая арх.) | `keenetic-{cli,gui}-<ver>-1.*.rpm` |
| pacman | `packaging/linux/arch/build-pacman.sh` (нужен `makepkg`; `TARGET=cli` или `TARGET=gui`) | `keenetic-{cli,gui}-<ver>-1-*.pkg.tar.zst` |
| AppImage | `packaging/linux/appimage/build-appimage.sh` (`TARGET=cli` или `TARGET=gui`) | `keenetic-{cli,gui}-<ver>-x86_64.AppImage` |
| всё сразу | `packaging/linux/build-all.sh` | `dist/` |

Скрипты рассчитаны на Linux — перед запуском выставьте права:
`chmod +x packaging/linux/*.sh packaging/linux/*/*.sh`.

Установка `.deb`:

```bash
sudo apt install ./dist/keenetic-gui_1.4.0_amd64.deb   # GUI + ярлык в меню
sudo apt install ./dist/keenetic-cli_1.4.0_amd64.deb   # CLI
```

## Windows-сборка

```powershell
python tools/build-windows.py            # wpf + cli, win-x64 (+ MSI, если установлен WiX)
python tools/build-windows.py --targets cli
```

Результат в `dist/`:

* `keenetic-manager-1.4.0-win-x64.msi` — установщик: `Keenetic Manager` в меню «Пуск» и на рабочем
  столе, обычное удаление через «Программы и компоненты»; ярлыки ведут на `KeeneticWPF.exe`, рядом
  в папке установки лежит `keenetic-cli.exe` и документация;
* `keenetic-wpf-1.4.0-win-x64.zip` — переносимый вариант WPF-приложения;
* `keenetic-cli-1.4.0-win-x64.zip` — переносимый CLI.

Установка MSI: двойной клик или `msiexec /i dist\keenetic-manager-1.4.0-win-x64.msi`.
Удаление: «Программы и компоненты» → Keenetic Manager, либо `msiexec /x dist\keenetic-manager-1.4.0-win-x64.msi`.
Переносимые zip распаковать и запустить. При первом запуске SmartScreen может предупредить о
неподписанном файле («Подробнее» → «Выполнить всё равно»). Настройки —
`%APPDATA%\KeeneticManager\settings.json`, общие с CLI и Linux-версией.

Для сборки MSI нужен WiX 5 (бесплатная версия, ставится как .NET-инструмент):

```powershell
dotnet tool install --global wix --version 5.0.2
wix extension add -g WixToolset.UI.wixext/5.0.2
```

Без WiX скрипт собирает только zip (`--no-installer` отключает MSI принудительно).

### Подпись Windows (SignPath)

Для open-source подпись можно получить бесплатно через [SignPath Foundation](https://signpath.org/)
(сертификат и ключ остаются у SignPath, в репозитории ничего не хранится).

Что нужно сделать один раз:

1. Зарегистрироваться в SignPath и подать заявку в SignPath Foundation (проект должен быть публичным
   и с открытой лицензией).
2. Установить SignPath GitHub App на репозиторий `ignatyevnik/keenetic-manager`.
3. Создать проект `keenetic-manager`, политику подписи `release-signing` и конфигурацию артефакта
   `windows-executables` (ZIP, внутри — один PE-артефакт с шаблоном `*.exe`). Имена можно поменять,
   но тогда их надо поправить в [release.yml](.github/workflows/release.yml).
4. Добавить в GitHub Secrets:
   * `SIGNPATH_API_TOKEN` — API-токен SignPath;
   * `SIGNPATH_ORGANIZATION_ID` — идентификатор организации из SignPath.

После этого workflow `release` на тег `v*` собирает exe, отправляет их в SignPath, проверяет подпись
через `Get-AuthenticodeSignature` и упаковывает уже подписанные файлы в zip. Если секреты не заданы,
шаг подписи пропускается и релиз собирается неподписанным — пайплайн не падает.

## Безопасность и ограничения

* Сохранённые значения (адреса, логины, пароли) в GUI по умолчанию **не показываются**: пустое поле
  при сохранении оставляет прежнее значение, кнопка «Удалить сохранённые настройки» стирает
  `settings.json`. В WPF-версии пароли также не отображаются.
* Самоподписанный TLS-сертификат роутера не принимается по умолчанию — включите `--insecure`
  (CLI) или галочку в настройках GUI. Отключение проверки снижает защиту от MITM.
* SSH.NET не проверяет host key: подключение защищено паролем, но не привязкой к ключу хоста.
* `settings.json` хранит пароли открытым текстом (chmod 600 на Linux). Для общих машин используйте
  переменные окружения `KEENETIC_PASSWORD` / `KEENETIC_SSH_PASSWORD`.
* `opkg update/upgrade` меняет состояние роутера — CLI спрашивает подтверждение, для скриптов есть `--yes`.
* Linux-бинарники собраны и проверены структурно (ELF, состав пакетов), но не запускались на живом
  Linux-хосте в этой среде; GUI дополнительно не проверялся на реальном дисплее.
