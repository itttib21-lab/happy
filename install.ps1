<#
.SYNOPSIS
    Установщик / удалитель мода FPSChess4P (RE-UE4SS Lua) для Steam FPS Chess (AppID 2021910).
.PARAMETER GameDir
    Путь к папке FPS Chess (содержащей FPSChess\Binaries\Win64\FPSChess-Win64-Shipping.exe).
    Если не указан — определяется автоматически через реестр Steam и libraryfolders.vdf.
.PARAMETER Uninstall
    Удалить мод FPSChess4P из папки игры и убрать запись из mods.txt / mods.json.
.EXAMPLE
    .\install.ps1
    .\install.ps1 -GameDir "D:\SteamLibrary\steamapps\common\FPS Chess"
    .\install.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [string]$GameDir = "",
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"
$ModName = "FPSChess4P"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$SourceModDir = Join-Path $ScriptDir "Mods\$ModName"

function Find-SteamFpsChess {
    $candidates = @()

    # Check Steam registry paths
    foreach ($regPath in @(
        "HKCU:\Software\Valve\Steam",
        "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam",
        "HKLM:\SOFTWARE\Valve\Steam"
    )) {
        if (Test-Path $regPath) {
            $props = Get-ItemProperty -Path $regPath -ErrorAction SilentlyContinue
            if ($props.SteamPath)    { $candidates += $props.SteamPath }
            if ($props.InstallPath)  { $candidates += $props.InstallPath }
        }
    }

    # Default common folders
    $candidates += @(
        "C:\Program Files (x86)\Steam",
        "C:\Program Files\Steam",
        "D:\Steam",
        "D:\SteamLibrary",
        "E:\SteamLibrary"
    )

    $libraries = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($c in $candidates) {
        if (-not $c) { continue }
        $norm = $c.Replace("/", "\").TrimEnd("\")
        if (Test-Path $norm) {
            [void]$libraries.Add($norm)
            $vdf = Join-Path $norm "steamapps\libraryfolders.vdf"
            if (Test-Path $vdf) {
                $content = Get-Content -Raw -Path $vdf -ErrorAction SilentlyContinue
                $matches = [regex]::Matches($content, '"path"\s+"([^"]+)"')
                foreach ($m in $matches) {
                    $lib = $m.Groups[1].Value.Replace("\\", "\").TrimEnd("\")
                    if (Test-Path $lib) {
                        [void]$libraries.Add($lib)
                    }
                }
            }
        }
    }

    foreach ($lib in $libraries) {
        foreach ($folderName in @("FPS Chess", "FPSChess")) {
            $dir = Join-Path $lib "steamapps\common\$folderName"
            $exe = Join-Path $dir "FPSChess\Binaries\Win64\FPSChess-Win64-Shipping.exe"
            if (Test-Path $exe) {
                return $dir
            }
        }
    }
    return $null
}

function Update-ModsTxt {
    param([string]$ModsDir, [bool]$Enable)
    $modsTxt = Join-Path $ModsDir "mods.txt"
    if (-not (Test-Path $modsTxt)) { return }

    $lines = Get-Content -Path $modsTxt
    $pattern = "^\s*$ModName\s*:\s*[01]\s*$"
    $found = $false
    $newLines = @()

    foreach ($line in $lines) {
        if ($line -match $pattern) {
            if ($Enable -and -not $found) {
                $newLines += "$ModName : 1"
                $found = $true
            }
        } else {
            if ($Enable -and -not $found -and ($line -match "^\s*;.*built-in keybinds" -or $line -match "^\s*Keybinds\s*:\s*[01]\s*$")) {
                $newLines += "$ModName : 1"
                $found = $true
            }
            $newLines += $line
        }
    }

    if ($Enable -and -not $found) {
        $newLines += "$ModName : 1"
    }

    Set-Content -Path $modsTxt -Value $newLines -Encoding UTF8
    Write-Host "[OK] Обновлён файл: $modsTxt" -ForegroundColor Green
}

function Update-ModsJson {
    param([string]$ModsDir, [bool]$Enable)
    $modsJson = Join-Path $ModsDir "mods.json"
    if (-not (Test-Path $modsJson)) { return }

    try {
        $raw = Get-Content -Raw -Path $modsJson
        $arr = @($raw | ConvertFrom-Json)
        $filtered = @($arr | Where-Object { $_.mod_name -ne $ModName })
        if ($Enable) {
            $filtered += [PSCustomObject]@{
                mod_name    = $ModName
                mod_enabled = $true
            }
        }
        $filtered | ConvertTo-Json -Depth 4 | Set-Content -Path $modsJson -Encoding UTF8
        Write-Host "[OK] Обновлён файл: $modsJson" -ForegroundColor Green
    } catch {
        Write-Warning "Не удалось автоматически обновить mods.json (мод всё равно включён через enabled.txt): $_"
    }
}

Write-Host "===============================================" -ForegroundColor Cyan
Write-Host "   FPSChess4P — Установщик мода (4 игрока)" -ForegroundColor Cyan
Write-Host "===============================================" -ForegroundColor Cyan

if (-not $GameDir) {
    $GameDir = Find-SteamFpsChess
}

if (-not $GameDir) {
    Write-Host "[!] Папка FPS Chess не найдена автоматически." -ForegroundColor Yellow
    $GameDir = Read-Host "Введите полный путь к папке FPS Chess (например, C:\Program Files (x86)\Steam\steamapps\common\FPS Chess)"
}

$GameDir = $GameDir.Trim('"').TrimEnd("\")
$Win64Dir = Join-Path $GameDir "FPSChess\Binaries\Win64"
$ExePath = Join-Path $Win64Dir "FPSChess-Win64-Shipping.exe"

if (-not (Test-Path $ExePath)) {
    throw "Не найден исполняемый файл FPSChess-Win64-Shipping.exe по пути: $ExePath"
}

$ModsDir = Join-Path $Win64Dir "Mods"
$TargetModDir = Join-Path $ModsDir $ModName

if ($Uninstall) {
    if (Test-Path $TargetModDir) {
        Remove-Item -Recurse -Force -Path $TargetModDir
        Write-Host "[OK] Удалена папка мода: $TargetModDir" -ForegroundColor Green
    } else {
        Write-Host "[i] Папка мода не найдена: $TargetModDir" -ForegroundColor Gray
    }
    Update-ModsTxt -ModsDir $ModsDir -Enable $false
    Update-ModsJson -ModsDir $ModsDir -Enable $false
    Write-Host "Удаление завершено." -ForegroundColor Cyan
    exit 0
}

if (-not (Test-Path $SourceModDir)) {
    throw "Исходная папка мода не найдена: $SourceModDir"
}

# Check RE-UE4SS presence
$ue4ssDll = Join-Path $Win64Dir "UE4SS.dll"
$ue4ssSub = Join-Path $Win64Dir "ue4ss\UE4SS.dll"
$hasUe4ss = (Test-Path $ue4ssDll) -or (Test-Path $ue4ssSub)
if (Test-Path $ue4ssSub) {
    $subMods = Join-Path $Win64Dir "ue4ss\Mods"
    if (Test-Path $subMods) {
        $ModsDir = $subMods
        $TargetModDir = Join-Path $ModsDir $ModName
    }
}

if (-not (Test-Path $ModsDir)) {
    New-Item -ItemType Directory -Path $ModsDir -Force | Out-Null
}

# Preserve user_config.lua if upgrading
$UserCfgBackup = $null
$ExistingUserCfg = Join-Path $TargetModDir "user_config.lua"
if (Test-Path $ExistingUserCfg) {
    $UserCfgBackup = Get-Content -Raw -Path $ExistingUserCfg
}

if (Test-Path $TargetModDir) {
    Remove-Item -Recurse -Force -Path $TargetModDir
}

Copy-Item -Recurse -Force -Path $SourceModDir -Destination $TargetModDir

if ($null -ne $UserCfgBackup) {
    Set-Content -Path (Join-Path $TargetModDir "user_config.lua") -Value $UserCfgBackup -Encoding UTF8
    Write-Host "[OK] Сохранён пользовательский user_config.lua" -ForegroundColor Green
}

Update-ModsTxt -ModsDir $ModsDir -Enable $true
Update-ModsJson -ModsDir $ModsDir -Enable $true

Write-Host ""
Write-Host "[OK] Мод FPSChess4P установлен в: $TargetModDir" -ForegroundColor Green

if (-not $hasUe4ss) {
    Write-Host ""
    Write-Host "[ВНИМАНИЕ] RE-UE4SS не обнаружен в $Win64Dir!" -ForegroundColor Yellow
    Write-Host "Скачайте последний релиз RE-UE4SS (v3.0.1 или v4.0.0+) с:" -ForegroundColor Yellow
    Write-Host "  https://github.com/UE4SS-RE/RE-UE4SS/releases" -ForegroundColor White
    Write-Host "И распакуйте содержимое архива в:" -ForegroundColor Yellow
    Write-Host "  $Win64Dir" -ForegroundColor White
} else {
    Write-Host "[OK] RE-UE4SS обнаружен. Можно запускать FPS Chess!" -ForegroundColor Green
}

Write-Host ""
Write-Host "Управление в игре:" -ForegroundColor Cyan
Write-Host "  Insert / F8  - открыть меню мода FPSChess4P (FFA / 2v2, бои, слоты, боты)"
Write-Host "  F9           - пересоздать доску 14x14 (4 игрока)"
Write-Host "  M            - показать/скрыть мини-карту 14x14"
Write-Host "  Tab          - переключить камеру спектатора во время дуэли"
Write-Host "  F7           - быстрый авто-исход дуэли (для локального теста / hot-seat)"
Write-Host "  F10          - дамп диагностики SDK (diagnostic_dump.txt)"
