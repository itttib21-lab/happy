#!/usr/bin/env python3
"""
build_exe.py — собирает InternetCafeMP-Installer.exe (Windows x64 PE) из installer.c + install.ps1.

Как это работает:
  1. install.ps1 читается как байты; гарантируется UTF-8 BOM (PowerShell 5.1 без BOM читает файл как ANSI) и CRLF.
  2. Генерируется build/installer_script.h: массив байт kInstallerScript[], размер, версия.
  3. Кросс-компиляция: `zig cc -target x86_64-windows-gnu` (Zig несёт свои MinGW-w64 заголовки и библиотеки,
     поэтому работает из Linux/macOS и не требует Visual Studio). Результат — обычный консольный PE32+ x64.

Требования: Python 3.8+, `pip install ziglang` (Zig в виде wheels с PyPI, ~60 МБ). Больше ничего.

Запуск:
    python Installer/build_exe.py            # -> Installer/InternetCafeMP-Installer.exe
    python Installer/build_exe.py --zig /path/to/zig   # если zig установлен отдельно

Пересобирать установщик нужно после любого изменения install.ps1 или installer.c —
скрипт встраивается в exe как массив байт.
"""
import argparse
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "install.ps1"
SOURCE = HERE / "installer.c"
OUTPUT = HERE / "InternetCafeMP-Installer.exe"
BUILD_DIR = HERE / "build"
HEADER = BUILD_DIR / "installer_script.h"

TARGET = "x86_64-windows-gnu"


def read_version() -> str:
    """Версия установщика — из install.ps1 ($script:InstallerVersion = '...'), чтобы не расходилась со скриптом."""
    text = SCRIPT.read_text(encoding="utf-8-sig")
    match = re.search(r"\$script:InstallerVersion\s*=\s*'([^']+)'", text)
    if not match:
        raise SystemExit("В install.ps1 не найден $script:InstallerVersion")
    return match.group(1)


def normalize_script(data: bytes) -> bytes:
    """UTF-8 с BOM + CRLF — то, что PowerShell 5.1 и Блокнот понимают без оговорок."""
    if data.startswith(b"\xef\xbb\xbf"):
        data = data[3:]
    data = data.replace(b"\r\n", b"\n").replace(b"\r", b"\n").replace(b"\n", b"\r\n")
    return b"\xef\xbb\xbf" + data


def write_header(data: bytes, version: str) -> None:
    BUILD_DIR.mkdir(exist_ok=True)
    lines = [
        "// АВТОГЕНЕРИРОВАННО build_exe.py — не редактировать. Содержимое install.ps1 (UTF-8 BOM, CRLF) как массив байт.",
        f"#define INSTALLER_SCRIPT_SIZE {len(data)}u",
        f'#define INSTALLER_VERSION "{version}"',
        "static const unsigned char kInstallerScript[] = {",
    ]
    for i in range(0, len(data), 20):
        chunk = ", ".join(f"0x{b:02x}" for b in data[i:i + 20])
        lines.append(f"    {chunk},")
    lines.append("};")
    HEADER.write_text("\n".join(lines) + "\n", encoding="utf-8")


def find_zig(explicit: str | None) -> list[str]:
    """Команда запуска zig: явный путь, zig из PATH, либо модуль python -m ziglang."""
    if explicit:
        return [explicit]
    found = shutil.which("zig")
    if found:
        return [found]
    try:
        subprocess.run([sys.executable, "-m", "ziglang", "version"], check=True, capture_output=True)
        return [sys.executable, "-m", "ziglang"]
    except (OSError, subprocess.CalledProcessError):
        pass
    raise SystemExit(
        "Zig не найден. Установите:  pip install ziglang   (или передайте --zig /путь/к/zig)."
    )


def compile_exe(zig: list[str]) -> None:
    cmd = zig + [
        "cc",
        "-target", TARGET,
        "-std=c11",
        "-O2",
        "-Wall", "-Wextra",
        "-Wno-unused-parameter",
        "-I", str(BUILD_DIR),
        str(SOURCE),
        "-o", str(OUTPUT),
        "-lshell32", "-ladvapi32", "-luser32",
        "-Wl,--strip-all",
    ]
    print("Компиляция:", " ".join(cmd))
    subprocess.run(cmd, check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--zig", help="путь к исполняемому файлу zig (по умолчанию: PATH или python -m ziglang)")
    args = parser.parse_args()

    if not SCRIPT.exists():
        raise SystemExit(f"Нет {SCRIPT}")
    if not SOURCE.exists():
        raise SystemExit(f"Нет {SOURCE}")

    version = read_version()
    data = normalize_script(SCRIPT.read_bytes())
    write_header(data, version)
    print(f"install.ps1: {len(data)} байт (UTF-8 BOM, CRLF), версия установщика {version}")

    compile_exe(find_zig(args.zig))

    size = OUTPUT.stat().st_size
    head = OUTPUT.read_bytes()[:2]
    if head != b"MZ":
        raise SystemExit(f"{OUTPUT} не является PE-файлом (нет сигнатуры MZ)")
    print(f"Готово: {OUTPUT} ({size / 1024:.0f} КБ)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
