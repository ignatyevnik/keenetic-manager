#!/usr/bin/env python3
"""Сборка Windows-артефактов: WPF-приложение и CLI (win-x64, self-contained).

Результат в dist/:
  keenetic-wpf-<ver>-win-x64.zip
  keenetic-cli-<ver>-win-x64.zip
и обновлённый SHA256SUMS (суммы Linux-файлов сохраняются).

Запускается на Windows (dotnet publish под win-x64). Версия по умолчанию — из csproj.

Примеры:
  python tools/build-windows.py
  python tools/build-windows.py --version 1.2.0 --targets cli
"""

from __future__ import annotations

import argparse
import hashlib
import re
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")

REPO_ROOT = Path(__file__).resolve().parent.parent
README = REPO_ROOT / "README.md"
RID = "win-x64"
INSTALLER_SCRIPT = REPO_ROOT / "packaging" / "windows" / "keenetic-manager.wxs"
INSTALLER_LICENSE = REPO_ROOT / "packaging" / "windows" / "license.rtf"
INSTALLER_ICON = REPO_ROOT / "KeeneticWPF" / "icon.ico"
WIX_UI_EXTENSION = "WixToolset.UI.wixext/5.0.2"

# target -> (csproj, exe, package name)
TARGETS: dict[str, tuple[Path, str, str]] = {
    "wpf": (REPO_ROOT / "KeeneticWPF" / "KeeneticWPF.csproj", "KeeneticWPF.exe", "keenetic-wpf"),
    "cli": (REPO_ROOT / "Keenetic.Cli" / "Keenetic.Cli.csproj", "keenetic-cli.exe", "keenetic-cli"),
}


def log(message: str) -> None:
    print(f"[build-windows] {message}", flush=True)


def run(cmd: list[str]) -> None:
    log("+ " + " ".join(str(part) for part in cmd))
    subprocess.run(cmd, check=True)


def _read_project_version() -> str:
    project = REPO_ROOT / "Keenetic.Cli" / "Keenetic.Cli.csproj"
    try:
        match = re.search(r"<Version>([^<]+)</Version>", project.read_text(encoding="utf-8"))
        if match:
            return match.group(1).strip()
    except OSError:
        pass
    return "1.0.0"


def publish(target: str, version: str, out_root: Path) -> Path:
    project, exe_name, _ = TARGETS[target]
    if not project.exists():
        raise SystemExit(f"не найден проект: {project}")

    publish_dir = out_root / "publish" / "windows" / target
    if publish_dir.exists():
        shutil.rmtree(publish_dir)
    publish_dir.mkdir(parents=True, exist_ok=True)

    run(
        [
            "dotnet", "publish", str(project),
            "-c", "Release",
            "-r", RID,
            "--self-contained", "true",
            "-p:PublishSingleFile=true",
            "-p:IncludeNativeLibrariesForSelfExtract=true",
            "-p:EnableCompressionInSingleFile=true",
            "-p:DebugType=None",
            "-p:DebugSymbols=false",
            f"-p:Version={version}",
            "-o", str(publish_dir),
        ]
    )

    exe = publish_dir / exe_name
    if not exe.exists():
        candidates = sorted(publish_dir.glob("*.exe"))
        if not candidates:
            raise SystemExit(f"не найден exe в {publish_dir}")
        exe = candidates[0]

    if exe.read_bytes()[:2] != b"MZ":
        raise SystemExit(f"{exe} не является PE-файлом")

    log(f"{target} PE ok: {exe.name} ({exe.stat().st_size / 1_048_576:.1f} MiB)")
    return publish_dir


def build_zip(target: str, version: str, publish_dir: Path, out_root: Path) -> Path:
    _, exe_name, package = TARGETS[target]
    path = out_root / f"{package}-{version}-{RID}.zip"

    with zipfile.ZipFile(path, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        archive.write(publish_dir / exe_name, arcname=exe_name)
        if README.exists():
            archive.write(README, arcname="README.md")

    log(f"zip: {path.name}")
    return path


def _find_wix() -> str | None:
    found = shutil.which("wix")
    if found:
        return found
    candidate = Path.home() / ".dotnet" / "tools" / "wix.exe"
    return str(candidate) if candidate.exists() else None


def build_installer(version: str, out_root: Path) -> Path | None:
    wix = _find_wix()
    if not wix:
        log("wix не найден — MSI пропущен (dotnet tool install --global wix --version 5.0.2)")
        return None

    if not INSTALLER_SCRIPT.exists():
        raise SystemExit(f"не найден сценарий установщика: {INSTALLER_SCRIPT}")

    wpf_dir = out_root / "publish" / "windows" / "wpf"
    cli_dir = out_root / "publish" / "windows" / "cli"
    for required in (wpf_dir / "KeeneticWPF.exe", cli_dir / "keenetic-cli.exe"):
        if not required.exists():
            log(f"нет {required.name} — MSI пропущен")
            return None

    subprocess.run([wix, "extension", "add", "-g", WIX_UI_EXTENSION], capture_output=True, check=False)

    msi = out_root / f"keenetic-manager-{version}-{RID}.msi"
    cmd = [
        wix, "build", str(INSTALLER_SCRIPT),
        "-o", str(msi),
        "-ext", "WixToolset.UI.wixext",
        "-d", f"WpfDir={wpf_dir}",
        "-d", f"CliDir={cli_dir}",
        "-d", f"DocsDir={REPO_ROOT}",
        "-d", f"IconFile={INSTALLER_ICON}",
        "-d", f"LicenseRtf={INSTALLER_LICENSE}",
        "-d", f"ProductVersion={version}",
    ]
    log("+ " + " ".join(str(part) for part in cmd))
    subprocess.run(cmd, check=True)

    if not msi.exists() or msi.stat().st_size < 1_000_000:
        raise SystemExit(f"MSI не собран: {msi}")

    pdb = msi.with_suffix(".wixpdb")
    if pdb.exists():
        pdb.unlink()

    log(f"msi: {msi.name} ({msi.stat().st_size / 1_048_576:.1f} MiB)")
    return msi


def update_sha256sums(artifacts: list[Path], out_root: Path) -> Path:
    """Дописывает суммы Windows-файлов к существующему SHA256SUMS (Linux-сборка)."""
    path = out_root / "SHA256SUMS"
    sums: dict[str, str] = {}

    if path.exists():
        for line in path.read_text(encoding="utf-8").splitlines():
            parts = line.split("  ", 1)
            if len(parts) == 2 and parts[1]:
                sums[parts[1].strip()] = parts[0].strip()

    for artifact in artifacts:
        sums[artifact.name] = hashlib.sha256(artifact.read_bytes()).hexdigest()

    path.write_text(
        "\n".join(f"{digest}  {name}" for name, digest in sorted(sums.items())) + "\n",
        encoding="utf-8",
    )
    log(f"контрольные суммы: {path.name} ({len(sums)} файлов)")
    return path


def main() -> int:
    parser = argparse.ArgumentParser(description="Сборка keenetic-wpf/keenetic-cli для Windows")
    parser.add_argument("--version", default=None, help="версия пакета (по умолчанию из csproj)")
    parser.add_argument("--targets", default="wpf,cli", help="wpf,cli (по умолчанию оба)")
    parser.add_argument("--out", default="dist", help="каталог для артефактов (по умолчанию dist)")
    parser.add_argument("--no-zip", action="store_true", help="только publish, без zip (для подписи в CI)")
    parser.add_argument("--zip-only", action="store_true", help="только zip из уже опубликованных файлов")
    parser.add_argument("--no-installer", action="store_true", help="не собирать MSI-установщик")
    args = parser.parse_args()

    targets = [target.strip() for target in args.targets.split(",") if target.strip()]
    unknown = [target for target in targets if target not in TARGETS]
    if unknown:
        raise SystemExit(f"неизвестные targets: {', '.join(unknown)} (ожидаются: {', '.join(TARGETS)})")

    version = args.version or _read_project_version()
    out_root = (REPO_ROOT / args.out).resolve()
    out_root.mkdir(parents=True, exist_ok=True)

    artifacts: list[Path] = []
    log(f"версия: {version}")

    for target in targets:
        if not args.zip_only:
            publish(target, version, out_root)

    if not args.no_zip:
        for target in targets:
            publish_dir = out_root / "publish" / "windows" / target
            if not (publish_dir / TARGETS[target][1]).exists():
                raise SystemExit(f"нет {TARGETS[target][1]} в {publish_dir} — сначала запустите без --zip-only")
            artifacts.append(build_zip(target, version, publish_dir, out_root))

        if not args.no_installer:
            msi = build_installer(version, out_root)
            if msi:
                artifacts.append(msi)

        update_sha256sums(artifacts, out_root)

    log("готово:")
    for artifact in artifacts:
        log(f"  {artifact.relative_to(REPO_ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
