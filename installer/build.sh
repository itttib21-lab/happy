#!/usr/bin/env bash
# Build native Windows x64 installer FPSChess4P-Setup.exe (using zig cc or mingw-w64).
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
OUT_EXE="${1:-$ROOT_DIR/FPSChess4P-Setup.exe}"
RES_OBJ="$SCRIPT_DIR/resource.res"

echo "[1/4] Generating icon and embedded_mod.zip from Mods/FPSChess4P..."
python3 "$SCRIPT_DIR/gen_assets.py"

ZIG_BIN="${ZIG_BIN:-}"
if [ -z "$ZIG_BIN" ]; then
    if command -v zig >/dev/null 2>&1; then
        ZIG_BIN="$(command -v zig)"
    elif [ -x "/tmp/zigenv/ziglang/zig" ]; then
        ZIG_BIN="/tmp/zigenv/ziglang/zig"
    fi
fi

MINIZ_FLAGS=(
    -DMINIZ_NO_DEFLATE_APIS
    -DMINIZ_NO_ZLIB_COMPATIBLE_NAMES
    -DMINIZ_NO_STDIO
)

WIN_LIBS=(
    -luser32
    -lgdi32
    -lcomctl32
    -lshell32
    -lole32
    -luuid
    -ladvapi32
    -lwinhttp
)

if [ -n "$ZIG_BIN" ]; then
    echo "[2/4] Compiling Windows resource (.rc -> .res) with zig rc..."
    (cd "$SCRIPT_DIR" && "$ZIG_BIN" rc -I "$SCRIPT_DIR" resource.rc resource.res)

    echo "[3/4] Cross-compiling x86_64-windows-gnu PE32+ executable with zig cc..."
    MINIZ_OBJ="$SCRIPT_DIR/miniz.obj"
    "$ZIG_BIN" cc -target x86_64-windows-gnu -std=c11 -Os -c \
        "${MINIZ_FLAGS[@]}" -Wno-unused-function \
        "$SCRIPT_DIR/third_party/miniz/miniz.c" -o "$MINIZ_OBJ"

    "$ZIG_BIN" cc \
        -target x86_64-windows-gnu \
        -std=c11 \
        -Os -s \
        -municode \
        -Wall -Wextra \
        -I"$SCRIPT_DIR" \
        "${MINIZ_FLAGS[@]}" \
        "$SCRIPT_DIR/main.c" \
        "$SCRIPT_DIR/core.c" \
        "$SCRIPT_DIR/win_net.c" \
        "$SCRIPT_DIR/win_detect.c" \
        "$MINIZ_OBJ" \
        "$RES_OBJ" \
        -Wl,--subsystem,windows \
        "${WIN_LIBS[@]}" \
        -o "$OUT_EXE"
    rm -f "$MINIZ_OBJ"
elif command -v x86_64-w64-mingw32-gcc >/dev/null 2>&1; then
    echo "[2/4] Compiling Windows resource (.rc -> .o) with x86_64-w64-mingw32-windres..."
    RES_OBJ="$SCRIPT_DIR/resource.o"
    (cd "$SCRIPT_DIR" && x86_64-w64-mingw32-windres -c 65001 -I "$SCRIPT_DIR" resource.rc -O coff -o resource.o)

    echo "[3/4] Cross-compiling x86_64 Windows PE32+ executable with mingw-w64..."
    MINIZ_OBJ="$SCRIPT_DIR/miniz.o"
    x86_64-w64-mingw32-gcc -std=c11 -Os -c \
        "${MINIZ_FLAGS[@]}" -Wno-unused-function \
        "$SCRIPT_DIR/third_party/miniz/miniz.c" -o "$MINIZ_OBJ"

    x86_64-w64-mingw32-gcc \
        -std=c11 \
        -Os -s \
        -municode -mwindows \
        -Wall -Wextra \
        -I"$SCRIPT_DIR" \
        "${MINIZ_FLAGS[@]}" \
        "$SCRIPT_DIR/main.c" \
        "$SCRIPT_DIR/core.c" \
        "$SCRIPT_DIR/win_net.c" \
        "$SCRIPT_DIR/win_detect.c" \
        "$MINIZ_OBJ" \
        "$RES_OBJ" \
        "${WIN_LIBS[@]}" \
        -o "$OUT_EXE"
    rm -f "$MINIZ_OBJ"
else
    echo "ERROR: Neither 'zig' nor 'x86_64-w64-mingw32-gcc' found." >&2
    echo "Install zig (e.g. pip install ziglang) or mingw-w64 and retry." >&2
    exit 1
fi

rm -f "$RES_OBJ"

echo "[4/4] Built: $OUT_EXE ($(wc -c < "$OUT_EXE") bytes)"
