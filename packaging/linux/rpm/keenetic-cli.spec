Name:           keenetic-cli
Version:        1.2.1
Release:        1%{?dist}
Summary:        Keenetic/Netcraze router CLI (RCI + Entware SSH)
License:        Proprietary
URL:            https://github.com/
Requires:       ca-certificates
Requires:       glibc >= 2.31
Requires:       openssl-libs
Requires:       zlib
%description
CLI для управления роутерами Keenetic/Netcraze: авторизация в RCI, выполнение
CLI-команд, работа с пакетами opkg/apk, проверка и установка обновлений
nfqws2-keenetic и nfqws-keenetic-web через SSH.

%install
install -d %{buildroot}/usr/bin
install -m 0755 %{_sourcedir}/keenetic-cli %{buildroot}/usr/bin/keenetic-cli
install -d %{buildroot}/usr/share/doc/keenetic-cli
install -m 0644 %{_sourcedir}/README.md %{buildroot}/usr/share/doc/keenetic-cli/README.md

%files
/usr/bin/keenetic-cli
/usr/share/doc/keenetic-cli/README.md

%changelog
* Wed Dec 03 2025 Keenetic Manager <noreply@example.invalid> - 1.2.1-1
- Первый пакет: CLI, проверка и установка обновлений nfqws2-keenetic
