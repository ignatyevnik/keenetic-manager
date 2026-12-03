#!/usr/bin/env python3
"""Сборка keenetic-cli и keenetic-gui для Linux.

Что делает:
  1. публикует self-contained single-file бинарники (`dotnet publish`) под linux-x64 и linux-arm64;
  2. собирает portable tar.gz;
  3. собирает .deb (ar + control.tar.gz + data.tar.gz, без dpkg-deb);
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
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
from pathlib import Path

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

CLI_DEPENDS = "ca-certificates, libc6 (>= 2.31), libssl3 | libssl1.1, libstdc++6, zlib1g"

GUI_DEPENDS = ", ".join(
    [
        CLI_DEPENDS,
        "libx11-6",
        "libice6",
        "libsm6",
        "libfontconfig1",
        "libfreetype6",
        "libglib2.0-0",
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
    "usr/share/applications/keenetic-gui.desktop": (REPO_ROOT / "packaging" / "linux" / "gui" / "keenetic-gui.desktop"),
    "usr/share/icons/hicolor/256x256/apps/keenetic-gui.png": (REPO_ROOT / "packaging" / "linux" / "gui" / "keenetic-gui.png"),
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

    magic = binary.read_bytes()[:4]
    if magic != b"\x7fELF":
        raise SystemExit(f"{binary} не является ELF-файлом (первые байты: {magic!r})")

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


def _add_bytes(tar: tarfile.TarFile, name: str, data: bytes, mode: int) -> None:
    info = tarfile.TarInfo(name)
    info.size = len(data)
    info.mode = mode
    info.mtime = int(time.time())
    info.uname = "root"
    info.gname = "root"
    tar.addfile(info, io.BytesIO(data))


def _write_ar(path: Path, members: list[tuple[str, bytes]]) -> None:
    with path.open("wb") as handle:
        handle.write(b"!<arch>\n")
        for name, data in members:
            header = "{:<16}{:<12}{:<6}{:<6}{:<8}{:<10}`\n".format(
                name + "/", int(time.time()), 0, 0, "100644", len(data)
            )
            handle.write(header.encode("ascii"))
            handle.write(data)
            if len(data) % 2:
                handle.write(b"\n")


def _ar_members(data: bytes) -> list[tuple[str, bytes]]:
    assert data.startswith(b"!<arch>\n"), "не ar-архив"
    offset = 8
    members: list[tuple[str, bytes]] = []
    while offset + 60 <= len(data):
        header = data[offset:offset + 60]
        name = header[0:16].decode().strip().rstrip("/")
        size = int(header[48:58].decode().strip())
        payload = data[offset + 60:offset + 60 + size]
        members.append((name, payload))
        offset += 60 + size + (size % 2)
    return members


def build_deb(target: str, rid: str, version: str, publish_dir: Path, out_root: Path) -> Path:
    _, binary_name, package = TARGETS[target]
    deb_arch = ARCH[rid][0]

    files: dict[str, tuple[bytes, int]] = {
        f"usr/bin/{binary_name}": ((publish_dir / binary_name).read_bytes(), 0o755),
    }

    if target == "gui":
        for destination, source in GUI_EXTRAS.items():
            if source.exists():
                files[destination] = (source.read_bytes(), 0o644 if destination.endswith(".desktop") else 0o644)

    if README.exists():
        files[f"usr/share/doc/{package}/README.md"] = (README.read_bytes(), 0o644)

    installed_kb = max(1, sum((len(content) + 1023) // 1024 for content, _ in files.values()))
    depends = GUI_DEPENDS if target == "gui" else CLI_DEPENDS
    description = DESCRIPTIONS[target]

    control = "\n".join(
        [
            f"Package: {package}",
            f"Version: {version}",
            f"Architecture: {deb_arch}",
            "Maintainer: Keenetic Manager <noreply@example.invalid>",
            f"Installed-Size: {installed_kb}",
            f"Depends: {depends}",
            "Section: net",
            "Priority: optional",
            f"Description: Keenetic/Netcraze router {target.upper()}",
            *[f" {line}" for line in description],
            "Multi-Arch: foreign",
        ]
    ) + "\n"

    md5sums = "\n".join(
        f"{hashlib.md5(content).hexdigest()}  {name}" for name, (content, _) in files.items()
    ) + "\n"

    with tempfile.TemporaryDirectory() as tmp_name:
        tmp = Path(tmp_name)
        control_tar = tmp / "control.tar.gz"
        with tarfile.open(control_tar, "w:gz", format=tarfile.GNU_FORMAT) as tar:
            _add_bytes(tar, "./control", control.encode("utf-8"), 0o644)
            _add_bytes(tar, "./md5sums", md5sums.encode("utf-8"), 0o644)

        data_tar = tmp / "data.tar.gz"
        with tarfile.open(data_tar, "w:gz", format=tarfile.GNU_FORMAT) as tar:
            for name, (content, mode) in files.items():
                _add_bytes(tar, "./" + name, content, mode)

        deb_path = out_root / f"{package}_{version}_{deb_arch}.deb"
        _write_ar(
            deb_path,
            [
                ("debian-binary", b"2.0\n"),
                ("control.tar.gz", control_tar.read_bytes()),
                ("data.tar.gz", data_tar.read_bytes()),
            ],
        )

    verify_deb(deb_path, binary_name)
    log(f".deb: {deb_path.name}")
    return deb_path


def verify_deb(path: Path, binary_name: str) -> None:
    """Проверяем структуру .deb так, как её читает dpkg/apt."""
    members = dict(_ar_members(path.read_bytes()))
    for required in ("debian-binary", "control.tar.gz", "data.tar.gz"):
        if required not in members:
            raise SystemExit(f"{path.name}: отсутствует член {required}")
    if members["debian-binary"] != b"2.0\n":
        raise SystemExit(f"{path.name}: некорректный debian-binary")

    with tarfile.open(fileobj=io.BytesIO(members["control.tar.gz"]), mode="r:gz") as control:
        control_file = control.extractfile("./control")
        if control_file is None:
            raise SystemExit(f"{path.name}: нет control")
        text = control_file.read().decode("utf-8")
    if "Architecture: " not in text or "Version: " not in text:
        raise SystemExit(f"{path.name}: в control нет обязательных полей")

    with tarfile.open(fileobj=io.BytesIO(members["data.tar.gz"]), mode="r:gz") as data:
        names = data.getnames()
        binary = next((name for name in names if name.endswith(f"bin/{binary_name}")), None)
        if binary is None:
            raise SystemExit(f"{path.name}: в data.tar.gz нет {binary_name}")
        extracted = data.extractfile(binary)
        if extracted is None:
            raise SystemExit(f"{path.name}: не читается {binary}")
        if extracted.read(4) != b"\x7fELF":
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


def main() -> int:
    parser = argparse.ArgumentParser(description="Сборка keenetic-cli/keenetic-gui для Linux")
    parser.add_argument("--version", default="1.1.0", help="версия пакета (по умолчанию 1.1.0)")
    parser.add_argument("--rids", default="linux-x64,linux-arm64", help="RID через запятую")
    parser.add_argument("--targets", default="cli,gui", help="cli,gui (по умолчанию оба)")
    parser.add_argument("--out", default="dist", help="каталог для артефактов (по умолчанию dist)")
    parser.add_argument("--no-deb", action="store_true", help="не собирать .deb")
    parser.add_argument("--no-tar", action="store_true", help="не собирать tar.gz")
    args = parser.parse_args()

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
            publish_dir = publish(target, rid, args.version, out_root)
            if not args.no_tar:
                artifacts.append(build_tarball(target, rid, args.version, publish_dir, out_root))
            if not args.no_deb:
                artifacts.append(build_deb(target, rid, args.version, publish_dir, out_root))

    write_sha256sums(artifacts, out_root)

    log("готово:")
    for artifact in artifacts:
        log(f"  {artifact.relative_to(REPO_ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
