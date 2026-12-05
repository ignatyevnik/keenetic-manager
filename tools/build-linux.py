#!/usr/bin/env python3
"""Сборка keenetic-cli и keenetic-gui для Linux.

Что делает:
  1. публикует self-contained single-file бинарники (`dotnet publish`) под linux-x64 и linux-arm64;
  2. собирает portable tar.gz;
  3. собирает .deb (структура как у dpkg-deb: ar + control.tar.gz + data.tar.gz);
     если в системе есть dpkg-deb, используется он — это эталонный сборщик;
  4. проверяет получившиеся .deb и пишет SHA256SUMS.

Запускается и на Windows, и на Linux — нужен только установленный .NET SDK 10.
RPM/Arch/AppImage собираются на Linux скриптами в packaging/linux.

Примеры:
  python tools/build-linux.py
  python tools/build-linux.py --targets gui
  python tools/build-linux.py --version 1.2.0 --rids linux-x64 --no-deb
"""

from __future__ import annotations

import argparse
import hashlib
import io
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")

REPO_ROOT = Path(__file__).resolve().parent.parent
README = REPO_ROOT / "README.md"

# target -> (csproj, binary, package name)
TARGETS: dict[str, tuple[Path, str, str]] = {
    "cli": (REPO_ROOT / "Keenetic.Cli" / "Keenetic.Cli.csproj", "keenetic-cli", "keenetic-cli"),
    "gui": (REPO_ROOT / "Keenetic.Gui" / "Keenetic.Gui.csproj", "keenetic-gui", "keenetic-gui"),
}

# rid -> (dpkg arch, rpm arch)
ARCH = {
    "linux-x64": ("amd64", "x86_64"),
    "linux-arm64": ("arm64", "aarch64"),
}

# Жёсткие зависимости: альтернативы покрывают имена пакетов в Debian/Ubuntu разных выпусков (t64-переход).
CLI_DEPENDS = "ca-certificates, libc6 (>= 2.31), libssl3 | libssl3t64 | libssl1.1, libstdc++6, zlib1g"

CLI_RECOMMENDS = ""

# Для GUI X-библиотеки вынесены в Recommends: apt ставит их по умолчанию,
# но установка не падает, если в дистрибутиве другое имя пакета.
GUI_RECOMMENDS = ", ".join(
    [
        "libx11-6",
        "libice6 | libice6t64",
        "libsm6 | libsm6t64",
        "libfontconfig1",
        "libfreetype6",
        "libglib2.0-0 | libglib2.0-0t64",
        "libgl1",
        "libxext6",
        "libxrandr2",
        "libxi6",
        "libxcursor1",
        "libxfixes3",
        "libxkbcommon0",
        "libxcb1",
        "libxcb-render0",
        "libxcb-shm0",
        "libxcb-randr0",
        "libxcb-xfixes0",
        "libxcb-shape0",
    ]
)

DESCRIPTIONS = {
    "cli": (
        "CLI для управления роутерами Keenetic/Netcraze через RCI и SSH:",
        "авторизация RCI, выполнение CLI-команд, пакеты opkg/apk, проверка и",
        "установка обновлений nfqws2-keenetic и nfqws-keenetic-web.",
    ),
    "gui": (
        "Графическое приложение для управления роутерами Keenetic/Netcraze:",
        "дашборд, пакеты opkg/apk, служба nfqws2, редактор конфигов через",
        "веб-панель, DNS, диски, клиенты, Wi-Fi и прошивка.",
    ),
}

GUI_EXTRAS = {
    "usr/share/applications/keenetic-gui.desktop": REPO_ROOT / "packaging" / "linux" / "gui" / "keenetic-gui.desktop",
    "usr/share/icons/hicolor/256x256/apps/keenetic-gui.png": REPO_ROOT / "packaging" / "linux" / "gui" / "keenetic-gui.png",
}


def log(message: str) -> None:
    print(f"[build-linux] {message}", flush=True)


def run(cmd: list[str], cwd: Path | None = None) -> None:
    log("+ " + " ".join(str(part) for part in cmd))
    subprocess.run(cmd, cwd=cwd, check=True)


def publish(target: str, rid: str, version: str, out_root: Path) -> Path:
    project, binary_name, _ = TARGETS[target]
    if not project.exists():
        raise SystemExit(f"не найден проект: {project}")

    target_dir = out_root / "publish" / target / rid
    if target_dir.exists():
        shutil.rmtree(target_dir)
    target_dir.mkdir(parents=True, exist_ok=True)

    run(
        [
            "dotnet", "publish", str(project),
            "-c", "Release",
            "-r", rid,
            "--self-contained", "true",
            "-p:PublishSingleFile=true",
            "-p:IncludeNativeLibrariesForSelfExtract=true",
            "-p:EnableCompressionInSingleFile=true",
            "-p:DebugType=None",
            "-p:DebugSymbols=false",
            f"-p:Version={version}",
            "-o", str(target_dir),
        ]
    )

    binary = target_dir / binary_name
    if not binary.exists():
        candidates = sorted(p for p in target_dir.iterdir() if p.name.startswith(binary_name))
        if not candidates:
            raise SystemExit(f"не найден бинарник {binary_name} в {target_dir}")
        binary = candidates[0]

    if binary.read_bytes()[:4] != b"\x7fELF":
        raise SystemExit(f"{binary} не является ELF-файлом")

    log(f"{target} ELF ok: {binary.name} ({binary.stat().st_size / 1_048_576:.1f} MiB)")
    return target_dir


def build_tarball(target: str, rid: str, version: str, publish_dir: Path, out_root: Path) -> Path:
    _, binary_name, _ = TARGETS[target]
    path = out_root / f"{binary_name}-{version}-{rid}.tar.gz"
    with tarfile.open(path, "w:gz", format=tarfile.GNU_FORMAT) as tar:
        tar.add(publish_dir / binary_name, arcname=binary_name)
        if README.exists():
            tar.add(README, arcname="README.md")
    log(f"tar.gz: {path.name}")
    return path


# ================= .deb =================


def _control_text(target: str, package: str, version: str, deb_arch: str, installed_kb: int) -> str:
    depends = CLI_DEPENDS
    recommends = GUI_RECOMMENDS if target == "gui" else CLI_RECOMMENDS

    lines = [
        f"Package: {package}",
        f"Version: {version}",
        f"Architecture: {deb_arch}",
        "Maintainer: Keenetic Manager <noreply@example.invalid>",
        f"Installed-Size: {installed_kb}",
        f"Depends: {depends}",
    ]
    if recommends:
        lines.append(f"Recommends: {recommends}")
    lines += [
        "Section: net",
        "Priority: optional",
        f"Description: Keenetic/Netcraze router {target.upper()}",
        *[f" {line}" for line in DESCRIPTIONS[target]],
        "Multi-Arch: foreign",
    ]
    return "\n".join(lines) + "\n"


def _deb_files(target: str, package: str, publish_dir: Path) -> dict[str, tuple[bytes, int]]:
    _, binary_name, _ = TARGETS[target]
    files: dict[str, tuple[bytes, int]] = {
        f"usr/bin/{binary_name}": ((publish_dir / binary_name).read_bytes(), 0o755),
    }

    if target == "gui":
        for destination, source in GUI_EXTRAS.items():
            if source.exists():
                files[destination] = (source.read_bytes(), 0o644)

    if README.exists():
        files[f"usr/share/doc/{package}/README.md"] = (README.read_bytes(), 0o644)

    return files


def _dir_names(files: dict[str, tuple[bytes, int]]) -> list[str]:
    dirs = {"."}
    for path in files:
        parts = path.split("/")
        for index in range(1, len(parts)):
            dirs.add("./" + "/".join(parts[:index]))
    return sorted(dirs, key=lambda name: (name != ".", name.count("/"), name))


def _add_entry(tar: tarfile.TarFile, name: str, mode: int, data: bytes | None = None) -> None:
    info = tarfile.TarInfo(name)
    info.mtime = int(time.time())
    info.mode = mode
    info.uname = "root"
    info.gname = "root"
    if data is None:
        info.type = tarfile.DIRTYPE
        info.size = 0
        tar.addfile(info)
    else:
        info.size = len(data)
        tar.addfile(info, io.BytesIO(data))


def _write_ar(path: Path, members: list[tuple[str, bytes]]) -> None:
    """ar-архив в том же виде, что делает dpkg-deb: имя без завершающего «/»."""
    with path.open("wb") as handle:
        handle.write(b"!<arch>\n")
        for name, data in members:
            header = "{:<16}{:<12}{:<6}{:<6}{:<8}{:<10}`\n".format(
                name, int(time.time()), 0, 0, "100644", len(data)
            )
            handle.write(header.encode("ascii"))
            handle.write(data)
            if len(data) % 2:
                handle.write(b"\n")


def build_deb_native(target: str, version: str, publish_dir: Path, out_root: Path, deb_arch: str, package: str) -> Path:
    """Эталонная сборка через dpkg-deb (если он есть)."""
    files = _deb_files(target, package, publish_dir)

    with tempfile.TemporaryDirectory() as tmp_name:
        stage = Path(tmp_name) / "stage"
        for name, (content, mode) in files.items():
            destination = stage / name
            destination.parent.mkdir(parents=True, exist_ok=True)
            destination.write_bytes(content)
            destination.chmod(mode)

        control_dir = stage / "DEBIAN"
        control_dir.mkdir(parents=True, exist_ok=True)
        installed_kb = max(1, sum((len(content) + 1023) // 1024 for content, _ in files.values()))
        (control_dir / "control").write_text(
            _control_text(target, package, version, deb_arch, installed_kb), encoding="utf-8"
        )
        (control_dir / "md5sums").write_text(
            "\n".join(f"{hashlib.md5(c).hexdigest()}  {n}" for n, (c, _) in files.items()) + "\n",
            encoding="utf-8",
        )

        deb_path = out_root / f"{package}_{version}_{deb_arch}.deb"
        run(["dpkg-deb", "--root-owner-group", "--build", str(stage), str(deb_path)])
        return deb_path


def build_deb_python(target: str, version: str, publish_dir: Path, out_root: Path, deb_arch: str, package: str) -> Path:
    """Кросс-сборка .deb без dpkg (Windows/Linux)."""
    files = _deb_files(target, package, publish_dir)
    installed_kb = max(1, sum((len(content) + 1023) // 1024 for content, _ in files.values()))
    control = _control_text(target, package, version, deb_arch, installed_kb)
    md5sums = "\n".join(f"{hashlib.md5(c).hexdigest()}  {n}" for n, (c, _) in files.items()) + "\n"

    with tempfile.TemporaryDirectory() as tmp_name:
        tmp = Path(tmp_name)

        control_tar = tmp / "control.tar.gz"
        with tarfile.open(control_tar, "w:gz", format=tarfile.GNU_FORMAT) as tar:
            _add_entry(tar, ".", 0o755)
            _add_entry(tar, "./control", 0o644, control.encode("utf-8"))
            _add_entry(tar, "./md5sums", 0o644, md5sums.encode("utf-8"))

        data_tar = tmp / "data.tar.gz"
        with tarfile.open(data_tar, "w:gz", format=tarfile.GNU_FORMAT) as tar:
            for directory in _dir_names(files):
                _add_entry(tar, directory, 0o755)
            for name in sorted(files):
                content, mode = files[name]
                _add_entry(tar, "./" + name, mode, content)

        deb_path = out_root / f"{package}_{version}_{deb_arch}.deb"
        _write_ar(
            deb_path,
            [
                ("debian-binary", b"2.0\n"),
                ("control.tar.gz", control_tar.read_bytes()),
                ("data.tar.gz", data_tar.read_bytes()),
            ],
        )
        return deb_path


def build_deb(target: str, rid: str, version: str, publish_dir: Path, out_root: Path) -> Path:
    _, binary_name, package = TARGETS[target]
    deb_arch = ARCH[rid][0]

    if shutil.which("dpkg-deb") and not os.environ.get("KEENETIC_PY_DEB"):
        deb_path = build_deb_native(target, version, publish_dir, out_root, deb_arch, package)
    else:
        deb_path = build_deb_python(target, version, publish_dir, out_root, deb_arch, package)

    verify_deb(deb_path, binary_name)
    log(f".deb: {deb_path.name}")
    return deb_path


def _ar_members(data: bytes) -> list[tuple[str, bytes]]:
    assert data.startswith(b"!<arch>\n"), "не ar-архив"
    offset = 8
    members: list[tuple[str, bytes]] = []
    while offset + 60 <= len(data):
        header = data[offset:offset + 60]
        name = header[0:16].decode().strip().rstrip("/")
        size = int(header[48:58].decode().strip())
        members.append((name, data[offset + 60:offset + 60 + size]))
        offset += 60 + size + (size % 2)
    return members


def verify_deb(path: Path, binary_name: str) -> None:
    """Проверяем структуру .deb так, как её читает dpkg/apt."""
    members = dict(_ar_members(path.read_bytes()))
    names = set(members)
    if "debian-binary" not in names:
        raise SystemExit(f"{path.name}: нет debian-binary")
    if members["debian-binary"] != b"2.0\n":
        raise SystemExit(f"{path.name}: некорректный debian-binary")

    control_name = next((n for n in names if n.startswith("control.tar")), None)
    data_name = next((n for n in names if n.startswith("data.tar")), None)
    if control_name is None or data_name is None:
        raise SystemExit(f"{path.name}: нет control.tar.* или data.tar.*")

    with tarfile.open(fileobj=io.BytesIO(members[control_name]), mode="r:*") as control:
        control_file = control.extractfile("./control")
        if control_file is None:
            raise SystemExit(f"{path.name}: нет control")
        text = control_file.read().decode("utf-8")
    for field in ("Package: ", "Architecture: ", "Version: ", "Description: "):
        if field not in text:
            raise SystemExit(f"{path.name}: в control нет поля «{field.strip()}»")

    with tarfile.open(fileobj=io.BytesIO(members[data_name]), mode="r:*") as data:
        entries = data.getnames()
        if "." not in entries:
            raise SystemExit(f"{path.name}: в data.tar нет корневой записи «.»")
        binary = next((name for name in entries if name.endswith(f"bin/{binary_name}")), None)
        if binary is None:
            raise SystemExit(f"{path.name}: в data.tar нет {binary_name}")
        if not any(name.rstrip("/") == "./usr/bin" for name in entries):
            raise SystemExit(f"{path.name}: в data.tar нет каталога ./usr/bin")
        extracted = data.extractfile(binary)
        if extracted is None or extracted.read(4) != b"\x7fELF":
            raise SystemExit(f"{path.name}: {binary} не ELF")


def write_sha256sums(artifacts: list[Path], out_root: Path) -> Path:
    path = out_root / "SHA256SUMS"
    lines = []
    for artifact in artifacts:
        digest = hashlib.sha256(artifact.read_bytes()).hexdigest()
        lines.append(f"{digest}  {artifact.name}")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    log(f"контрольные суммы: {path.name}")
    return path


def _read_project_version() -> str:
    """Версия по умолчанию — из <Version> в csproj CLI, чтобы не забывать её менять."""
    project = REPO_ROOT / "Keenetic.Cli" / "Keenetic.Cli.csproj"
    try:
        match = re.search(r"<Version>([^<]+)</Version>", project.read_text(encoding="utf-8"))
        if match:
            return match.group(1).strip()
    except OSError:
        pass
    return "1.0.0"


def main() -> int:
    parser = argparse.ArgumentParser(description="Сборка keenetic-cli/keenetic-gui для Linux")
    parser.add_argument("--version", default=None, help="версия пакета (по умолчанию из csproj)")
    parser.add_argument("--rids", default="linux-x64,linux-arm64", help="RID через запятую")
    parser.add_argument("--targets", default="cli,gui", help="cli,gui (по умолчанию оба)")
    parser.add_argument("--out", default="dist", help="каталог для артефактов (по умолчанию dist)")
    parser.add_argument("--no-deb", action="store_true", help="не собирать .deb")
    parser.add_argument("--no-tar", action="store_true", help="не собирать tar.gz")
    args = parser.parse_args()
    version = args.version or _read_project_version()
    log(f"версия: {version}")

    rids = [rid.strip() for rid in args.rids.split(",") if rid.strip()]
    unknown_rids = [rid for rid in rids if rid not in ARCH]
    if unknown_rids:
        raise SystemExit(f"неизвестные RID: {', '.join(unknown_rids)} (ожидаются: {', '.join(ARCH)})")

    targets = [target.strip() for target in args.targets.split(",") if target.strip()]
    unknown_targets = [target for target in targets if target not in TARGETS]
    if unknown_targets:
        raise SystemExit(f"неизвестные targets: {', '.join(unknown_targets)} (ожидаются: {', '.join(TARGETS)})")

    out_root = (REPO_ROOT / args.out).resolve()
    out_root.mkdir(parents=True, exist_ok=True)

    artifacts: list[Path] = []
    for target in targets:
        for rid in rids:
            log(f"=== {target} / {rid} ===")
            publish_dir = publish(target, rid, version, out_root)
            if not args.no_tar:
                artifacts.append(build_tarball(target, rid, version, publish_dir, out_root))
            if not args.no_deb:
                artifacts.append(build_deb(target, rid, version, publish_dir, out_root))

    write_sha256sums(artifacts, out_root)

    log("готово:")
    for artifact in artifacts:
        log(f"  {artifact.relative_to(REPO_ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
