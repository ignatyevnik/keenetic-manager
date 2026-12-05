# Privacy policy

Keenetic Manager is a desktop client for a router owned and operated by the user. It does not collect
telemetry, analytics, crash reports or personal data, and it does not send anything to the project
author.

## Network connections

The application connects only to:

1. **The user's router** — the address entered by the user in the settings:
   * `https://<router>` — KeeneticOS RCI API (`/auth`, `/rci/show/...`, `/rci/`);
   * `ssh://<router>:222` — Entware shell (SSH.NET), for `opkg`/`apk` and service management;
   * `http://<router>:90` — the optional `nfqws-keenetic-web` panel, used only by the config editor.
2. **`api.github.com`** — only when the user presses «Проверить обновления» in the GUI or runs
   `keenetic-cli update`: a `GET /repos/ignatyevnik/keenetic-manager/releases/latest` request.
   Only a User-Agent with the application version is sent; no user or router data is transmitted.
3. **The GitHub release page** — opened in the default browser only after the user confirms it.

No information is transferred to the author or to any other third party. The application contains no
advertising, no analytics SDKs and no background network activity.

## Local data

Settings, including router addresses and credentials, are stored locally in
`%APPDATA%\KeeneticManager\settings.json` (Windows) or `$XDG_CONFIG_HOME/keenetic/settings.json`
(Linux/macOS). On Linux the file is created with permissions `600`. Credentials are never displayed in
the UI unless the user explicitly enables «Показывать сохранённые значения», and they can be erased with
«Удалить сохранённые настройки» or by deleting the file.

## Third-party components

The application uses open-source libraries (Avalonia, WPF, SSH.NET, AvalonEdit, SkiaSharp) that do not
perform network requests on their own. Their licenses are listed in the repositories/nuget packages.

This program will not transfer any information to other networked systems unless specifically
requested by the user or the person installing or operating it.
