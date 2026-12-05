Name:           keenetic-gui
Version:        1.4.2
Release:        1%{?dist}
Summary:        Keenetic/Netcraze router GUI (RCI + Entware SSH)
License:        Proprietary
URL:            https://github.com/
Requires:       ca-certificates
Requires:       glibc >= 2.31
Requires:       openssl-libs
Requires:       zlib
Requires:       libX11
Requires:       libXext
Requires:       libXrandr
Requires:       libXi
Requires:       libXcursor
Requires:       libXfixes
Requires:       libICE
Requires:       libSM
Requires:       fontconfig
Requires:       freetype
Requires:       glib2
Requires:       mesa-libGL
Requires:       libxkbcommon
%description
Графическое приложение для управления роутерами Keenetic/Netcraze: дашборд,
пакеты opkg/apk, служба nfqws2, редактор конфигов через веб-панель, DNS,
диски, подключённые устройства, Wi-Fi и прошивка.

%install
install -d %{buildroot}/usr/bin
install -m 0755 %{_sourcedir}/keenetic-gui %{buildroot}/usr/bin/keenetic-gui
install -d %{buildroot}/usr/share/applications
install -m 0644 %{_sourcedir}/keenetic-gui.desktop %{buildroot}/usr/share/applications/keenetic-gui.desktop
install -d %{buildroot}/usr/share/icons/hicolor/256x256/apps
install -m 0644 %{_sourcedir}/keenetic-gui.png %{buildroot}/usr/share/icons/hicolor/256x256/apps/keenetic-gui.png
install -d %{buildroot}/usr/share/doc/keenetic-gui
install -m 0644 %{_sourcedir}/README.md %{buildroot}/usr/share/doc/keenetic-gui/README.md

%files
/usr/bin/keenetic-gui
/usr/share/applications/keenetic-gui.desktop
/usr/share/icons/hicolor/256x256/apps/keenetic-gui.png
/usr/share/doc/keenetic-gui/README.md

%changelog
* Wed Dec 03 2025 Keenetic Manager <noreply@example.invalid> - 1.4.2-1
- Первый пакет: GUI для Linux (Avalonia)
