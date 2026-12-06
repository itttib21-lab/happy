#requires -Version 5.0
<#
.SYNOPSIS
    InternetCafeMP Installer — находит Internet Cafe Simulator 2 (Steam) и устанавливает BepInEx 5 + мод InternetCafeMP.

.DESCRIPTION
    Шаги (каждый можно отключить ключом):
      1. Поиск папки игры: реестр Steam (SteamPath/InstallPath) -> steamapps\libraryfolders.vdf -> appmanifest_1563180.acf,
         затем типовые пути и раздел Uninstall реестра. Несколько совпадений — выбор; ничего — диалог выбора папки
         (или ключ -GameDir).
      2. Проверка: игра Unity Mono (есть <Игра>_Data\Managed\Assembly-CSharp.dll), не IL2CPP; .NET Framework 4.7.2+.
      3. BepInEx 5.4.23.6 win x64: скачивание zip с GitHub (или ключ -BepInExZip). Уже установлен — не трогается (кроме -Force).
      4. LiteNetLib.dll 1.3.5: из папки установщика / dist / bin\Release, либо из NuGet-пакета (lib/net471).
      5. InternetCafeMP.dll: из папки установщика / dist / bin\Release, сборка через dotnet build (-Build), либо GitHub Releases.
         Обе DLL кладутся в BepInEx\plugins\InternetCafeMP\.
      6. Правило брандмауэра «InternetCafeMP UDP 7777» (входящий UDP) — нужно хосту; -NoFirewall — пропустить.
      7. (-BackupSaves) копия сохранений (AppData\LocalLow\...\Internet Cafe*) в папку резервных копий.
    Права администратора: EXE-обёртка (InternetCafeMP-Installer.exe) запрашивает UAC сама. При прямом запуске .ps1
    без прав скрипт перезапускает себя от имени администратора.

.PARAMETER GameDir
    Папка игры (например, D:\Steam\steamapps\common\Internet Cafe Simulator 2). Если не указана — ищется автоматически.
.PARAMETER ModDll
    Путь к собранному InternetCafeMP.dll. По умолчанию: папка установщика -> dist -> bin\Release -> GitHub Releases.
.PARAMETER LiteNetLibDll
    Путь к LiteNetLib.dll (1.3.5). По умолчанию: bin\Release -> папка установщика -> dist -> NuGet.
.PARAMETER BepInExZip
    Путь к заранее скачанному BepInEx_win_x64_5.4.23.6.zip (офлайн-установка).
.PARAMETER Port
    UDP-порт для правила брандмауэра (по умолчанию 7777 = Network/DefaultPort мода).
.PARAMETER NoFirewall
    Не добавлять правило брандмауэра (нужно только клиентам).
.PARAMETER NoDownload
    Ничего не скачивать (только локальные файлы).
.PARAMETER Force
    Переустановить BepInEx, даже если он уже есть.
.PARAMETER Uninstall
    Удалить мод (BepInEx\plugins\InternetCafeMP, правило брандмауэра). С -RemoveBepInEx — ещё и BepInEx целиком.
.PARAMETER RemoveBepInEx
    С -Uninstall: удалить также BepInEx (папку BepInEx, winhttp.dll, doorstop_config.ini).
.PARAMETER BackupSaves
    Перед установкой скопировать сохранения игры в <папка игры>\InternetCafeMP-Backups\<дата>.
.PARAMETER Build
    Собрать мод из исходников: dotnet build ..\InternetCafeMP.csproj -c Release (нужны .NET SDK и папка репозитория рядом).
.PARAMETER NoBuild
    Не пытаться собрать мод из исходников, если InternetCafeMP.dll не найден рядом с установщиком.
.PARAMETER SourceDir
    Папка репозитория с InternetCafeMP.csproj (по умолчанию — папка установщика и её предки).
.PARAMETER Yes
    Не задавать вопросов (для автоматического запуска).
.PARAMETER WhatIf
    Показать план, ничего не меняя.

.EXAMPLE
    .\install.ps1
    Авто-поиск игры, интерактивные уточнения.
.EXAMPLE
    .\install.ps1 -GameDir "D:\Steam\steamapps\common\Internet Cafe Simulator 2" -ModDll .\dist\InternetCafeMP.dll -Yes
.EXAMPLE
    .\install.ps1 -Build -Yes
    Собрать мод из исходников (папка репозитория) и установить.
.EXAMPLE
    .\install.ps1 -Uninstall
.EXAMPLE
    .\install.ps1 -WhatIf
.NOTES
    Коды возврата: 0 OK; 1 ошибка; 2 игра не найдена; 3 ошибка скачивания; 4 мод/ LiteNetLib не найдены; 5 отменено пользователем;
    6 неподдерживаемая сборка игры (IL2CPP / нет Assembly-CSharp); 7 нужны права администратора.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$GameDir,
    [string]$ModDll,
    [string]$LiteNetLibDll,
    [string]$BepInExZip,
    [int]$Port = 7777,
    [switch]$NoFirewall,
    [switch]$NoDownload,
    [switch]$Force,
    [switch]$Uninstall,
    [switch]$RemoveBepInEx,
    [switch]$BackupSaves,
    [switch]$Build,
    [switch]$NoBuild,
    [string]$SourceDir,
    [switch]$Yes,
    [string]$InstallerDir,
    [string]$BepInExVersion = '5.4.23.6',
    [string]$BepInExUrl = '',
    [string]$LiteNetLibVersion = '1.3.5',
    [string]$LiteNetLibNupkgUrl = '',
    [string]$ModReleaseUrl = 'https://github.com/itttib21-lab/happy/releases/latest/download/InternetCafeMP.dll',
    [switch]$NoSelfElevate,
    [switch]$NoElevate
)

# ---------------------------------------------------------------------------------------
# Инициализация
# ---------------------------------------------------------------------------------------
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$ProgressPreference = 'SilentlyContinue'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }

$script:InstallerVersion = '1.0.0'
$script:SteamAppId = 1563180
$script:PluginSubdir = 'InternetCafeMP'
$script:Interactive = ([Environment]::UserInteractive) -and -not ([Console]::IsInputRedirected)
$script:DryRun = [bool]$WhatIfPreference

if ([string]::IsNullOrWhiteSpace($InstallerDir)) {
    $InstallerDir = Split-Path -Parent $PSCommandPath
}
if (-not (Test-Path -LiteralPath $InstallerDir)) {
    $InstallerDir = (Get-Location).Path
}
$InstallerDir = Remove-TrailingSlash (Resolve-Path -LiteralPath $InstallerDir).Path
$script:TempDir = Join-Path ([IO.Path]::GetTempPath()) ('InternetCafeMP-Installer-' + [Guid]::NewGuid().ToString('N'))
$script:TempCreated = $false

if ([string]::IsNullOrWhiteSpace($BepInExUrl)) {
    $BepInExUrl = 'https://github.com/BepInEx/BepInEx/releases/download/v{0}/BepInEx_win_x64_{0}.zip' -f $BepInExVersion
}
if ([string]::IsNullOrWhiteSpace($LiteNetLibNupkgUrl)) {
    $LiteNetLibNupkgUrl = 'https://www.nuget.org/api/v2/package/LiteNetLib/{0}' -f $LiteNetLibVersion
}

# ---------------------------------------------------------------------------------------
# Вывод
# ---------------------------------------------------------------------------------------
function Write-Step { param([string]$Message) Write-Host ("==> {0}" -f $Message) -ForegroundColor Cyan }
function Write-Ok   { param([string]$Message) Write-Host ("    [OK] {0}" -f $Message) -ForegroundColor Green }
function Write-Info { param([string]$Message) Write-Host ("    {0}" -f $Message) }
function Write-WarnText { param([string]$Message) Write-Host ("    [!] {0}" -f $Message) -ForegroundColor Yellow }
function Write-ErrText { param([string]$Message) Write-Host ("    [X] {0}" -f $Message) -ForegroundColor Red }

function Write-Header {
    Write-Host ''
    Write-Host '==============================================================' -ForegroundColor DarkCyan
    Write-Host (" InternetCafeMP Installer {0}  (BepInEx 5 + Internet Cafe Simulator 2)" -f $script:InstallerVersion) -ForegroundColor White
    Write-Host '==============================================================' -ForegroundColor DarkCyan
}

# ---------------------------------------------------------------------------------------
# Вспомогательное
# ---------------------------------------------------------------------------------------
# Убирает завершающий слэш, но оставляет корень диска ("D:\") как есть.
function Remove-TrailingSlash {
    param([string]$Path)
    if ($Path.Length -gt 3 -and $Path.EndsWith('\')) { return $Path.Substring(0, $Path.Length - 1) }
    return $Path
}

function New-TempDir {
    if (-not $script:TempCreated) {
        New-Item -ItemType Directory -Path $script:TempDir -Force | Out-Null
        $script:TempCreated = $true
    }
    return $script:TempDir
}

function Remove-TempDir {
    if ($script:TempCreated) {
        Remove-Item -LiteralPath $script:TempDir -Recurse -Force -ErrorAction SilentlyContinue
        $script:TempCreated = $false
    }
}

# Строка для аргументов: в кавычках, завершающие обратные слэши удваиваются (правила разбора командной строки Windows).
function ConvertTo-ArgString {
    param([string]$Value)
    if ($Value -notmatch '[\s"]') { return $Value }
    $escaped = $Value -replace '(\\+)$', '$1$1'
    return ('"{0}"' -f $escaped)
}

function Test-Admin {
    try {
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        $principal = New-Object Security.Principal.WindowsPrincipal($identity)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch {
        return $false
    }
}

function Read-Choice {
    param([string]$Prompt, [string[]]$Options, [int]$Default = 1)
    if (-not $script:Interactive) { return $Default }
    Write-Host $Prompt
    for ($i = 0; $i -lt $Options.Length; $i++) {
        Write-Host ("    [{0}] {1}" -f ($i + 1), $Options[$i])
    }
    while ($true) {
        $raw = Read-Host ("    Выбор (Enter = {0}): " -f $Default)
        if ([string]::IsNullOrWhiteSpace($raw)) { return $Default }
        $n = 0
        if ([int]::TryParse($raw, [ref]$n) -and $n -ge 1 -and $n -le $Options.Length) { return $n }
    }
}

function Read-Confirm {
    param([string]$Prompt, [bool]$Default = $true)
    if ($Yes) { return $true }
    if (-not $script:Interactive) { return $Default }
    $hint = 'Y/n'
    if (-not $Default) { $hint = 'y/N' }
    $raw = Read-Host ("{0} [{1}]: " -f $Prompt, $hint)
    if ([string]::IsNullOrWhiteSpace($raw)) { return $Default }
    return ($raw.Trim() -match '^(y|yes|д|да)$')
}

function Read-FolderDialog {
    param([string]$Description)
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
        $dialog.Description = $Description
        $dialog.ShowNewFolderButton = $false
        if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) { return $dialog.SelectedPath }
    } catch {
        Write-WarnText ("Диалог выбора папки недоступен: {0}" -f $_.Exception.Message)
    }
    return $null
}

function Get-AssemblyInfo {
    param([string]$Path)
    try {
        return [Reflection.AssemblyName]::GetAssemblyName($Path)
    } catch {
        return $null
    }
}

function Format-Size {
    param([long]$Bytes)
    if ($Bytes -ge 1MB) { return ('{0:N1} МБ' -f ($Bytes / 1MB)) }
    return ('{0:N0} КБ' -f ($Bytes / 1KB))
}

# ---------------------------------------------------------------------------------------
# Скачивание и распаковка
# ---------------------------------------------------------------------------------------
function Invoke-Download {
    param([string]$Url, [string]$OutFile)
    if ($NoDownload) { throw "Скачивание отключено (-NoDownload), а локальный файл не найден. Источник: $Url" }
    Write-Step ("Скачивание {0}" -f $Url)
    $ok = $false
    try {
        $request = @{
            Uri             = $Url
            OutFile         = $OutFile
            UseBasicParsing = $true
            UserAgent       = ('InternetCafeMP-Installer/{0}' -f $script:InstallerVersion)
            ErrorAction     = 'Stop'
            TimeoutSec      = 180
        }
        Invoke-WebRequest @request
        $ok = (Test-Path -LiteralPath $OutFile)
        if (-not $ok) { Write-WarnText 'Invoke-WebRequest завершился без файла.' }
    } catch {
        Write-WarnText ("Invoke-WebRequest не удалось: {0}" -f $_.Exception.Message)
    }
    if (-not $ok) {
        $curl = Get-Command -Name 'curl.exe' -ErrorAction SilentlyContinue
        if ($curl) {
            & $curl.Source '-L' '--fail' '--silent' '--show-error' '-o' $OutFile $Url | Out-Host
            $code = $LASTEXITCODE
            $ok = ($code -eq 0) -and (Test-Path -LiteralPath $OutFile)
            if (-not $ok) { Write-WarnText ("curl.exe не удалось (код {0})." -f $code) }
        }
    }
    if (-not $ok) { throw "Не удалось скачать: $Url" }
    Write-Ok ("получено {0}" -f (Format-Size (Get-Item -LiteralPath $OutFile).Length))
}

function Expand-ZipTo {
    param([string]$ZipPath, [string]$Destination)
    # Expand-Archive требует расширение .zip — nupkg копируем во временный файл с таким расширением.
    $tempZip = Join-Path (New-TempDir) ('archive-' + [Guid]::NewGuid().ToString('N') + '.zip')
    Copy-Item -LiteralPath $ZipPath -Destination $tempZip -Force
    try {
        if (-not (Test-Path -LiteralPath $Destination)) {
            New-Item -ItemType Directory -Path $Destination -Force | Out-Null
        }
        $expanded = $false
        try {
            Expand-Archive -LiteralPath $tempZip -DestinationPath $Destination -Force -ErrorAction Stop
            $expanded = $true
        } catch {
            Write-WarnText ("Expand-Archive не удалось: {0}" -f $_.Exception.Message)
        }
        if (-not $expanded) {
            $tar = Get-Command -Name 'tar.exe' -ErrorAction SilentlyContinue
            if (-not $tar) { throw 'Не удалось распаковать архив: нет ни Expand-Archive, ни tar.exe.' }
            & $tar.Source '-xf' $tempZip '-C' $Destination | Out-Host
            if ($LASTEXITCODE -ne 0) { throw ("tar.exe вернул код {0}" -f $LASTEXITCODE) }
        }
    } finally {
        Remove-Item -LiteralPath $tempZip -Force -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------------------------------
# Поиск игры
# ---------------------------------------------------------------------------------------
function Get-SteamRoots {
    $roots = @()
    $keys = @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')
    foreach ($key in $keys) {
        if (-not (Test-Path -LiteralPath $key)) { continue }
        foreach ($value in @('SteamPath', 'InstallPath')) {
            try {
                $path = (Get-ItemProperty -LiteralPath $key -Name $value -ErrorAction Stop).$value
                if ($path -and (Test-Path -LiteralPath $path)) { $roots += $path }
            } catch { }
        }
    }
    if (${env:ProgramFiles(x86)}) {
        $default = Join-Path ${env:ProgramFiles(x86)} 'Steam'
        if (Test-Path -LiteralPath $default) { $roots += $default }
    }
    if ($env:ProgramFiles) {
        $default = Join-Path $env:ProgramFiles 'Steam'
        if (Test-Path -LiteralPath $default) { $roots += $default }
    }
    return @($roots | Select-Object -Unique)
}

function Get-SteamLibraries {
    param([string[]]$SteamRoots)
    $libraries = @()
    foreach ($root in @($SteamRoots | Where-Object { $_ })) {
        $libraries += $root
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if (-not (Test-Path -LiteralPath $vdf)) { continue }
        try {
            $text = Get-Content -LiteralPath $vdf -Raw -ErrorAction Stop
            # Новый формат: "path"  "D:\\SteamLibrary" ; старый: "1"  "D:\\SteamLibrary"
            # (в новом формате внутри "apps" есть строки вида "228980" "0" — отсеиваются проверкой абсолютного пути)
            foreach ($match in [regex]::Matches($text, '"(?:path|\d+)"\s+"([^"]+)"')) {
                $library = ($match.Groups[1].Value -replace '\\\\', '\')
                if ($library -match '^[A-Za-z]:\\') { $libraries += $library }
            }
        } catch { }
    }
    return @($libraries | Select-Object -Unique)
}

# Папка <Игра>_Data\Managed, если в ней есть Assembly-CSharp.dll (Unity Mono). Иначе $null.
function Get-ManagedDir {
    param([string]$GameDir)
    if (-not $GameDir -or -not (Test-Path -LiteralPath $GameDir -PathType Container)) { return $null }
    foreach ($data in @(Get-ChildItem -LiteralPath $GameDir -Directory -Filter '*_Data' -ErrorAction SilentlyContinue)) {
        $managed = Join-Path $data.FullName 'Managed\Assembly-CSharp.dll'
        if (Test-Path -LiteralPath $managed -PathType Leaf) { return (Split-Path -Parent $managed) }
    }
    return $null
}

function Get-GameCandidates {
    param([string[]]$Libraries)
    $found = @()
    foreach ($library in @($Libraries | Where-Object { $_ })) {
        $common = Join-Path $library 'steamapps\common'
        $manifest = Join-Path $library ('steamapps\appmanifest_{0}.acf' -f $script:SteamAppId)
        if (Test-Path -LiteralPath $manifest -PathType Leaf) {
            try {
                $text = Get-Content -LiteralPath $manifest -Raw -ErrorAction Stop
                $match = [regex]::Match($text, '"installdir"\s+"([^"]+)"')
                if ($match.Success) {
                    $candidate = Join-Path $common $match.Groups[1].Value
                    if (Test-Path -LiteralPath $candidate -PathType Container) { $found += $candidate }
                }
            } catch { }
        }
        if (Test-Path -LiteralPath $common -PathType Container) {
            foreach ($sub in @(Get-ChildItem -LiteralPath $common -Directory -ErrorAction SilentlyContinue)) {
                if ($sub.Name -like '*Internet*Cafe*') { $found += $sub.FullName }
            }
        }
    }
    # Не-Steam копии: раздел Uninstall реестра
    $uninstallKeys = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    )
    foreach ($key in $uninstallKeys) {
        Get-ItemProperty -Path $key -ErrorAction SilentlyContinue | Where-Object {
            ($_.DisplayName -like '*Internet Cafe Simulator 2*') -and ($_.InstallLocation)
        } | ForEach-Object { $found += $_.InstallLocation }
    }
    $valid = @()
    foreach ($candidate in @($found | Where-Object { $_ } | Select-Object -Unique)) {
        if (Get-ManagedDir -GameDir $candidate) {
            $valid += (Remove-TrailingSlash (Resolve-Path -LiteralPath $candidate).Path)
        }
    }
    return @($valid | Select-Object -Unique)
}

function Resolve-GameDir {
    if (-not [string]::IsNullOrWhiteSpace($GameDir)) {
        if (-not (Test-Path -LiteralPath $GameDir -PathType Container)) {
            Write-ErrText ("Указанная папка игры не существует: {0}" -f $GameDir)
            exit 2
        }
        $GameDir = Remove-TrailingSlash (Resolve-Path -LiteralPath $GameDir).Path
        if (-not (Get-ManagedDir -GameDir $GameDir)) {
            Write-ErrText ("В папке нет <Игра>_Data\Managed\Assembly-CSharp.dll: {0}" -f $GameDir)
            Write-ErrText 'Это должна быть корневая папка игры (рядом с Internet Cafe Simulator 2.exe).'
            exit 2
        }
        return $GameDir
    }

    Write-Step 'Поиск Internet Cafe Simulator 2 (Steam app 1563180)'
    $libraries = @(Get-SteamLibraries -SteamRoots (Get-SteamRoots))
    if ($libraries.Count -eq 0) { Write-Info 'Steam не найден в реестре и типовых папках.' }
    $candidates = @(Get-GameCandidates -Libraries $libraries)

    if ($candidates.Count -eq 0) {
        Write-WarnText 'Игра не найдена автоматически.'
        if ($script:Interactive) {
            $picked = Read-FolderDialog -Description 'Укажите папку Internet Cafe Simulator 2 (где лежит Internet Cafe Simulator 2.exe)'
            if ($picked -and (Test-Path -LiteralPath $picked)) {
                $picked = Remove-TrailingSlash (Resolve-Path -LiteralPath $picked).Path
                if (Get-ManagedDir -GameDir $picked) { return $picked }
                Write-ErrText 'В выбранной папке нет <Игра>_Data\Managed\Assembly-CSharp.dll.'
            }
        }
        Write-ErrText 'Запустите с ключом -GameDir "D:\...\Internet Cafe Simulator 2" или установите игру в Steam.'
        exit 2
    }

    foreach ($candidate in $candidates) { Write-Info ("найдено: {0}" -f $candidate) }
    if ($candidates.Count -eq 1) { return $candidates[0] }
    if ($Yes) { return $candidates[0] }
    $choice = Read-Choice -Prompt 'Найдено несколько копий игры. Какую использовать?' -Options $candidates -Default 1
    return $candidates[$choice - 1]
}

function Test-GameSupported {
    param([string]$GameDir)
    if (Test-Path -LiteralPath (Join-Path $GameDir 'GameAssembly.dll') -PathType Leaf) {
        Write-ErrText 'В папке игры есть GameAssembly.dll — это IL2CPP-сборка. BepInEx 5 для Mono (и этот установщик) не подходят: нужен BepInEx IL2CPP.'
        exit 6
    }
    if (-not (Test-Path -LiteralPath (Join-Path $GameDir 'UnityPlayer.dll') -PathType Leaf)) {
        Write-WarnText 'В папке игры нет UnityPlayer.dll — это может быть не Unity-игра или необычная сборка.'
    }
    $release = 0
    try {
        $release = [int](Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release -ErrorAction Stop).Release
    } catch { }
    if ($release -lt 461808) {
        Write-WarnText (".NET Framework 4.7.2 не обнаружен (Release={0}). Установите .NET Framework 4.7.2+ или 4.8 — иначе BepInEx не загрузится." -f $release)
    } else {
        Write-Ok (".NET Framework: Release {0} (4.7.2+)" -f $release)
    }
    $managed = Get-ManagedDir -GameDir $GameDir
    Write-Ok ("Unity Mono: {0}" -f $managed)
}

function Get-GameProcesses {
    param([string]$GameDir)
    $processes = @()
    foreach ($process in @(Get-Process -ErrorAction SilentlyContinue)) {
        try {
            if ($process.Path -and $process.Path.StartsWith($GameDir + '\', [StringComparison]::OrdinalIgnoreCase)) {
                $processes += $process
            }
        } catch { }
    }
    return $processes
}

function Stop-GameProcesses {
    param([string]$GameDir)
    $processes = @(Get-GameProcesses -GameDir $GameDir)
    if ($processes.Count -eq 0) { return $true }
    foreach ($process in $processes) {
        Write-WarnText ("Игра запущена: {0} (PID {1})" -f $process.ProcessName, $process.Id)
    }
    if (-not (Read-Confirm -Prompt 'Файлы будут заняты. Закрыть игру сейчас?' -Default $true)) { return $false }
    foreach ($process in $processes) {
        try { $process.CloseMainWindow() | Out-Null } catch { }
    }
    Start-Sleep -Seconds 3
    foreach ($process in @(Get-GameProcesses -GameDir $GameDir)) {
        try { Stop-Process -Id $process.Id -Force -ErrorAction Stop } catch { }
    }
    Start-Sleep -Seconds 1
    return (@(Get-GameProcesses -GameDir $GameDir).Count -eq 0)
}

# ---------------------------------------------------------------------------------------
# BepInEx
# ---------------------------------------------------------------------------------------
function Test-BepInExInstalled {
    param([string]$GameDir)
    return (Test-Path -LiteralPath (Join-Path $GameDir 'BepInEx\core\BepInEx.Preloader.dll') -PathType Leaf)
}

function Install-BepInEx {
    param([string]$GameDir)
    if ((Test-BepInExInstalled -GameDir $GameDir) -and -not $Force) {
        Write-Ok 'BepInEx уже установлен (BepInEx\core\BepInEx.Preloader.dll) — пропускаю. Переустановить: -Force.'
        return
    }
    if (-not $PSCmdlet.ShouldProcess($GameDir, 'установить BepInEx 5 (win x64)')) { return }
    $zip = $BepInExZip
    if ([string]::IsNullOrWhiteSpace($zip)) {
        $zip = Join-Path (New-TempDir) ("BepInEx_win_x64_{0}.zip" -f $BepInExVersion)
        Invoke-Download -Url $BepInExUrl -OutFile $zip
    } elseif (-not (Test-Path -LiteralPath $zip -PathType Leaf)) {
        throw "Файл -BepInExZip не найден: $zip"
    }
    $extract = Join-Path (New-TempDir) 'bepinex'
    Expand-ZipTo -ZipPath $zip -Destination $extract
    $preloader = Join-Path $extract 'BepInEx\core\BepInEx.Preloader.dll'
    if (-not (Test-Path -LiteralPath $preloader -PathType Leaf)) {
        throw 'В архиве BepInEx нет BepInEx\core\BepInEx.Preloader.dll — неожиданное содержимое архива.'
    }
    if ($Force) {
        foreach ($stale in @('BepInEx\core', 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version')) {
            $path = Join-Path $GameDir $stale
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    Copy-Item -Path (Join-Path $extract '*') -Destination $GameDir -Recurse -Force
    foreach ($dir in @('BepInEx\plugins', 'BepInEx\patchers', 'BepInEx\config')) {
        $path = Join-Path $GameDir $dir
        if (-not (Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Path $path -Force | Out-Null }
    }
    Write-Ok ("BepInEx {0} установлен в {1}" -f $BepInExVersion, (Join-Path $GameDir 'BepInEx'))
}

# ---------------------------------------------------------------------------------------
# Мод и LiteNetLib
# ---------------------------------------------------------------------------------------
# Путь к InternetCafeMP.csproj: -SourceDir, иначе папка установщика и её предки (до 4 уровней — exe может лежать в Installer\).
function Find-ModProject {
    if (-not [string]::IsNullOrWhiteSpace($SourceDir)) {
        $candidate = Join-Path $SourceDir 'InternetCafeMP.csproj'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        throw ("-SourceDir указан, но в нём нет InternetCafeMP.csproj: {0}" -f $SourceDir)
    }
    $dir = $InstallerDir
    for ($depth = 0; $depth -lt 4 -and -not [string]::IsNullOrWhiteSpace($dir); $depth++) {
        $candidate = Join-Path $dir 'InternetCafeMP.csproj'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        $parent = Split-Path -Parent $dir
        if ($parent -eq $dir) { break }
        $dir = $parent
    }
    return $null
}

# Инструмент сборки: dotnet (PATH / Program Files\dotnet), иначе MSBuild из VS 2022 (vswhere или типовые пути).
function Find-BuildTool {
    $dotnet = Get-Command -Name 'dotnet' -ErrorAction SilentlyContinue
    if ($dotnet) { return @{ Exe = $dotnet.Source; Kind = 'dotnet' } }
    $dotnetCandidates = @()
    if ($env:ProgramFiles) { $dotnetCandidates += (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe') }
    if (${env:ProgramFiles(x86)}) { $dotnetCandidates += (Join-Path ${env:ProgramFiles(x86)} 'dotnet\dotnet.exe') }
    foreach ($candidate in $dotnetCandidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return @{ Exe = $candidate; Kind = 'dotnet' } }
    }

    $msbuildCandidates = @()
    $vswhere = $null
    if (${env:ProgramFiles(x86)}) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    }
    if ($vswhere -and (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
        try {
            $found = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null | Select-Object -First 1
            if ($found) { $msbuildCandidates += ([string]$found).Trim() }
        } catch { }
    }
    if ($env:ProgramFiles) {
        foreach ($edition in @('Community', 'Professional', 'Enterprise', 'BuildTools')) {
            $msbuildCandidates += (Join-Path $env:ProgramFiles ("Microsoft Visual Studio\2022\{0}\MSBuild\Current\Bin\MSBuild.exe" -f $edition))
        }
    }
    foreach ($candidate in $msbuildCandidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { return @{ Exe = $candidate; Kind = 'msbuild' } }
    }
    return $null
}

function Invoke-ModBuild {
    param([string]$GameDir)
    $csproj = Find-ModProject
    if (-not $csproj) {
        throw ("Не найден InternetCafeMP.csproj рядом с установщиком ({0} или предками). Запустите установщик из папки Installer\ репозитория, укажите -SourceDir или положите готовый InternetCafeMP.dll рядом с exe." -f $InstallerDir)
    }
    $tool = Find-BuildTool
    if (-not $tool) {
        throw 'Не найден ни dotnet (.NET SDK 8+), ни MSBuild из Visual Studio 2022. Установите одно из них (BUILD.md §1.1), либо соберите DLL на другой машине / скачайте с GitHub Actions (BUILD.md §4.5).'
    }
    $repoRoot = Split-Path -Parent $csproj
    $output = Join-Path $repoRoot 'bin\Release'
    $gameArg = '-p:GameDir=' + $GameDir
    if ($tool.Kind -eq 'dotnet') {
        Write-Step ("Сборка мода: dotnet build -c Release `"{0}`"" -f $csproj)
        & $tool.Exe build $csproj -c Release -nologo -v m $gameArg '-p:CopyToPlugins=false' | Out-Host
    } else {
        Write-Step ("Сборка мода: MSBuild -restore -p:Configuration=Release `"{0}`"" -f $csproj)
        & $tool.Exe $csproj -restore -nologo -v:m '-p:Configuration=Release' $gameArg '-p:CopyToPlugins=false' | Out-Host
    }
    $code = $LASTEXITCODE
    if ($code -ne 0) { throw ("Сборка мода завершилась с ошибкой (код {0}) — см. строки выше." -f $code) }
    if (-not (Test-Path -LiteralPath (Join-Path $output 'InternetCafeMP.dll') -PathType Leaf)) {
        throw ("Сборка прошла, но {0} не создан." -f (Join-Path $output 'InternetCafeMP.dll'))
    }
    Write-Ok "Сборка мода: $output"
    return $output
}

# Кандидаты InternetCafeMP.dll в порядке приоритета (без скачивания).
function Get-ModDllCandidates {
    param([string]$BuildOutput)
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ModDll)) { $candidates += $ModDll }
    if ($BuildOutput) { $candidates += (Join-Path $BuildOutput 'InternetCafeMP.dll') }
    $candidates += (Join-Path $InstallerDir 'InternetCafeMP.dll')
    $candidates += (Join-Path $InstallerDir 'dist\InternetCafeMP.dll')
    $candidates += (Join-Path $InstallerDir 'bin\Release\InternetCafeMP.dll')
    $candidates += (Join-Path (Split-Path -Parent $InstallerDir) 'bin\Release\InternetCafeMP.dll')
    return @($candidates | Where-Object { $_ })
}

# Первый существующий валидный InternetCafeMP.dll из кандидатов или $null.
function Find-FirstModDll {
    param([string]$BuildOutput)
    foreach ($candidate in (Get-ModDllCandidates -BuildOutput $BuildOutput)) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $info = Get-AssemblyInfo -Path $candidate
            if ($info -and $info.Name -eq 'InternetCafeMP') { return (Resolve-Path -LiteralPath $candidate).Path }
            Write-WarnText ("{0} — это не сборка InternetCafeMP (Name='{1}'), пропускаю." -f $candidate, $(if ($info) { $info.Name } else { '?' }))
        }
    }
    return $null
}

function Resolve-ModDll {
    param([string]$BuildOutput)
    $local = Find-FirstModDll -BuildOutput $BuildOutput
    if ($local) {
        $info = Get-AssemblyInfo -Path $local
        Write-Info ("мод: {0} (версия {1})" -f $local, $info.Version)
        return $local
    }
    foreach ($candidate in (Get-ModDllCandidates -BuildOutput $BuildOutput)) {
        Write-Info ("нет: {0}" -f $candidate)
    }
    if (-not $NoDownload -and -not [string]::IsNullOrWhiteSpace($ModReleaseUrl)) {
        $target = Join-Path (New-TempDir) 'InternetCafeMP.dll'
        try {
            Invoke-Download -Url $ModReleaseUrl -OutFile $target
            $info = Get-AssemblyInfo -Path $target
            if ($info -and $info.Name -eq 'InternetCafeMP') { return $target }
            Write-WarnText 'Скачанный с GitHub файл не является сборкой InternetCafeMP.'
        } catch {
            Write-WarnText ("Скачать мод с GitHub Releases не удалось ({0}): {1}" -f $ModReleaseUrl, $_.Exception.Message)
        }
    }
    return $null
}

function Resolve-LiteNetLibDll {
    param([string]$BuildOutput)
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($LiteNetLibDll)) { $candidates += $LiteNetLibDll }
    if ($BuildOutput) { $candidates += (Join-Path $BuildOutput 'LiteNetLib.dll') }
    $candidates += (Join-Path $InstallerDir 'LiteNetLib.dll')
    $candidates += (Join-Path $InstallerDir 'dist\LiteNetLib.dll')
    $candidates += (Join-Path $InstallerDir 'bin\Release\LiteNetLib.dll')
    $candidates += (Join-Path (Split-Path -Parent $InstallerDir) 'bin\Release\LiteNetLib.dll')
    $best = $null
    foreach ($candidate in $candidates) {
        if (-not $candidate -or -not (Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        $info = Get-AssemblyInfo -Path $candidate
        if (-not $info -or $info.Name -ne 'LiteNetLib') {
            Write-WarnText ("{0} — не LiteNetLib.dll (Name='{1}'), пропускаю." -f $candidate, $(if ($info) { $info.Name } else { '?' }))
            continue
        }
        $best = (Resolve-Path -LiteralPath $candidate).Path
        Write-Info ("LiteNetLib: {0} (версия {1})" -f $best, $info.Version)
        if ($info.Version.Major -ne 1 -or $info.Version.Minor -ne 3) {
            Write-WarnText ("Внимание: мод писался под LiteNetLib {0} (API 1.3.x), найдена версия {1}. Ветка 2.x несовместима." -f $LiteNetLibVersion, $info.Version)
        }
        break
    }
    if ($best) { return $best }

    if ($NoDownload) { return $null }
    # NuGet-пакет (nupkg = zip): lib/net471/LiteNetLib.dll (иначе netstandard2.0)
    $nupkg = Join-Path (New-TempDir) ("LiteNetLib.{0}.nupkg" -f $LiteNetLibVersion)
    Invoke-Download -Url $LiteNetLibNupkgUrl -OutFile $nupkg
    $extract = Join-Path (New-TempDir) 'litenetlib'
    Expand-ZipTo -ZipPath $nupkg -Destination $extract
    $preference = @('net472', 'net471', 'net47', 'net462', 'net461', 'net46', 'net452', 'net45', 'net40', 'netstandard2.0', 'netstandard1.1')
    $dll = $null
    foreach ($framework in $preference) {
        $probe = Join-Path $extract ('lib\{0}\LiteNetLib.dll' -f $framework)
        if (Test-Path -LiteralPath $probe -PathType Leaf) { $dll = $probe; break }
    }
    if (-not $dll) {
        $any = Get-ChildItem -LiteralPath (Join-Path $extract 'lib') -Filter 'LiteNetLib.dll' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($any) { $dll = $any.FullName }
    }
    if (-not $dll) { throw 'В NuGet-пакете LiteNetLib не найдено lib/*/LiteNetLib.dll.' }
    $info = Get-AssemblyInfo -Path $dll
    Write-Ok ("LiteNetLib {0} из NuGet: {1}" -f $(if ($info) { $info.Version } else { $LiteNetLibVersion }), (Split-Path -Leaf (Split-Path -Parent $dll)))
    return $dll
}

function Install-ModFiles {
    param([string]$GameDir, [string]$ModPath, [string]$LiteNetLibPath)
    if (-not $PSCmdlet.ShouldProcess($GameDir, 'установить InternetCafeMP.dll + LiteNetLib.dll в BepInEx\plugins')) { return $null }
    $pluginDir = Join-Path $GameDir ('BepInEx\plugins\{0}' -f $script:PluginSubdir)
    New-Item -ItemType Directory -Path $pluginDir -Force | Out-Null
    Copy-Item -LiteralPath $ModPath -Destination (Join-Path $pluginDir 'InternetCafeMP.dll') -Force
    Copy-Item -LiteralPath $LiteNetLibPath -Destination (Join-Path $pluginDir 'LiteNetLib.dll') -Force
    # Устаревшие копии в корне plugins (ручная установка) — убираем, иначе BepInEx загрузит сборки дважды.
    $pluginsRoot = Join-Path $GameDir 'BepInEx\plugins'
    foreach ($stale in @('InternetCafeMP.dll', 'LiteNetLib.dll')) {
        $path = Join-Path $pluginsRoot $stale
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            Remove-Item -LiteralPath $path -Force
            Write-Ok ("удалена устаревшая копия {0}" -f $path)
        }
    }
    Write-Ok ("установлено: {0}" -f (Join-Path $pluginDir 'InternetCafeMP.dll'))
    Write-Ok ("установлено: {0}" -f (Join-Path $pluginDir 'LiteNetLib.dll'))
    return $pluginDir
}

# ---------------------------------------------------------------------------------------
# Брандмауэр и сохранения
# ---------------------------------------------------------------------------------------
function Get-FirewallRuleName { return ('InternetCafeMP UDP {0}' -f $Port) }

function Set-FirewallRule {
    $name = Get-FirewallRuleName
    $existing = $null
    try { $existing = Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue } catch { }
    if ($existing) {
        Write-Ok ("правило брандмауэра «{0}» уже существует" -f $name)
        return
    }
    if (-not $PSCmdlet.ShouldProcess('брандмауэр Windows', ("добавить входящее правило «{0}»" -f $name))) { return }
    $done = $false
    try {
        New-NetFirewallRule -DisplayName $name -Description 'InternetCafeMP (мод Internet Cafe Simulator 2): входящий UDP для хоста' `
            -Direction Inbound -Protocol UDP -LocalPort $Port -Action Allow -Profile Any -ErrorAction Stop | Out-Null
        $done = $true
    } catch {
        Write-WarnText ("New-NetFirewallRule не удалось: {0}; пробую netsh" -f $_.Exception.Message)
    }
    if (-not $done) {
        & netsh.exe advfirewall firewall add rule ("name={0}" -f $name) dir=in action=allow protocol=UDP ("localport={0}" -f $Port) | Out-Host
        if ($LASTEXITCODE -ne 0) { throw ("netsh вернул код {0}" -f $LASTEXITCODE) }
    }
    Write-Ok ("правило брандмауэра «{0}» добавлено (входящий UDP {1})" -f $name, $Port)
}

function Remove-FirewallRule {
    $name = Get-FirewallRuleName
    $existing = $null
    try { $existing = Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue } catch { }
    if (-not $existing) {
        Write-Info ("правила брандмауэра «{0}» нет" -f $name)
        return
    }
    if (-not $PSCmdlet.ShouldProcess('брандмауэр Windows', ("удалить правило «{0}»" -f $name))) { return }
    $done = $false
    try {
        $existing | Remove-NetFirewallRule -ErrorAction Stop
        $done = $true
    } catch {
        Write-WarnText ("Remove-NetFirewallRule не удалось: {0}; пробую netsh" -f $_.Exception.Message)
    }
    if (-not $done) {
        & netsh.exe advfirewall firewall delete rule ("name={0}" -f $name) | Out-Host
    }
    Write-Ok ("правило брандмауэра «{0}» удалено" -f $name)
}

function Backup-Saves {
    param([string]$GameDir)
    if (-not $PSCmdlet.ShouldProcess('сохранения игры', 'сделать резервную копию')) { return }
    $low = Join-Path $env:USERPROFILE 'AppData\LocalLow'
    if (-not (Test-Path -LiteralPath $low)) {
        Write-WarnText ("нет папки {0} — сохранения не найдены" -f $low)
        return
    }
    $targets = @()
    foreach ($company in @(Get-ChildItem -LiteralPath $low -Directory -ErrorAction SilentlyContinue)) {
        if ($company.Name -like '*Internet*Cafe*') { $targets += $company.FullName; continue }
        foreach ($product in @(Get-ChildItem -LiteralPath $company.FullName -Directory -ErrorAction SilentlyContinue)) {
            if ($product.Name -like '*Internet*Cafe*') { $targets += $product.FullName }
        }
    }
    $targets = @($targets | Select-Object -Unique)
    if ($targets.Count -eq 0) {
        Write-WarnText ("сохранения игры не найдены в {0}\* — возможно, игра ещё не запускалась" -f $low)
        return
    }
    $backupRoot = Join-Path $GameDir 'InternetCafeMP-Backups'
    $destination = Join-Path $backupRoot ('saves-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($target in $targets) {
        Copy-Item -LiteralPath $target -Destination (Join-Path $destination (Split-Path -Leaf $target)) -Recurse -Force
    }
    Write-Ok ("сохранения скопированы в {0}" -f $destination)
}

# ---------------------------------------------------------------------------------------
# Удаление
# ---------------------------------------------------------------------------------------
function Invoke-Uninstall {
    param([string]$GameDir)
    Write-Step 'Удаление мода'
    $pluginDir = Join-Path $GameDir ('BepInEx\plugins\{0}' -f $script:PluginSubdir)
    if (Test-Path -LiteralPath $pluginDir) {
        if ($PSCmdlet.ShouldProcess($pluginDir, 'удалить папку мода')) {
            Remove-Item -LiteralPath $pluginDir -Recurse -Force
            Write-Ok ("удалено: {0}" -f $pluginDir)
        }
    } else {
        Write-Info 'папка BepInEx\plugins\InternetCafeMP не найдена'
    }
    foreach ($stale in @('InternetCafeMP.dll', 'LiteNetLib.dll')) {
        $path = Join-Path $GameDir ('BepInEx\plugins\{0}' -f $stale)
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            if ($PSCmdlet.ShouldProcess($path, 'удалить')) { Remove-Item -LiteralPath $path -Force; Write-Ok ("удалено: {0}" -f $path) }
        }
    }
    if (-not $NoFirewall) { Remove-FirewallRule }
    if ($RemoveBepInEx) {
        if (Read-Confirm -Prompt 'Удалить BepInEx целиком (BepInEx\, winhttp.dll, doorstop_config.ini)? Другие моды перестанут работать.' -Default $false) {
            foreach ($item in @('BepInEx', 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version')) {
                $path = Join-Path $GameDir $item
                if (Test-Path -LiteralPath $path) {
                    if ($PSCmdlet.ShouldProcess($path, 'удалить')) {
                        Remove-Item -LiteralPath $path -Recurse -Force
                        Write-Ok ("удалено: {0}" -f $path)
                    }
                }
            }
        }
    }
    Write-Host ''
    Write-Host ' Мод удалён. Игра снова запускается без BepInEx-модов (BepInEx оставлен).' -ForegroundColor Green
    exit 0
}

# ---------------------------------------------------------------------------------------
# Главная последовательность
# ---------------------------------------------------------------------------------------
try {
    Write-Header

    if ($script:DryRun) { Write-WarnText 'Режим -WhatIf: ничего не изменяется, показывается план.' }

    # --- Права администратора ---
    if (-not (Test-Admin)) {
        if ($NoElevate) {
            Write-WarnText 'Запущено без прав администратора (-NoElevate): запись в Program Files и правило брандмауэра могут не сработать.'
            $NoFirewall = $true
        } elseif ($NoSelfElevate) {
            Write-ErrText 'Нужны права администратора (папка Steam, брандмауэр). Запустите InternetCafeMP-Installer.exe или PowerShell от имени администратора.'
            exit 7
        } else {
            Write-Step 'Запрос прав администратора (UAC)...'
            $parts = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (ConvertTo-ArgString $PSCommandPath))
            foreach ($key in $PSBoundParameters.Keys) {
                $value = $PSBoundParameters[$key]
                if ($value -is [switch]) {
                    if ($value.IsPresent) { $parts += ('-{0}' -f $key) }
                } elseif ($value -is [string]) {
                    $parts += ('-{0}' -f $key)
                    $parts += (ConvertTo-ArgString $value)
                } else {
                    $parts += ('-{0}' -f $key)
                    $parts += [string]$value
                }
            }
            $parts += '-NoSelfElevate'
            $commandLine = ($parts -join ' ')
            try {
                $process = Start-Process -FilePath 'powershell.exe' -ArgumentList $commandLine -Verb RunAs -Wait -PassThru
                exit $process.ExitCode
            } catch {
                Write-ErrText ("Не удалось получить права администратора: {0}" -f $_.Exception.Message)
                exit 7
            }
        }
    } else {
        Write-Ok 'права администратора: да'
    }

    # --- Папка игры ---
    $GameDir = Resolve-GameDir
    Write-Ok ("папка игры: {0}" -f $GameDir)
    Test-GameSupported -GameDir $GameDir

    if ($Uninstall) {
        Invoke-Uninstall -GameDir $GameDir
    }

    # --- Игра запущена? ---
    if (-not (Stop-GameProcesses -GameDir $GameDir)) {
        Write-ErrText 'Игра запущена — закройте её и повторите.'
        exit 5
    }

    $bepInExPresent = Test-BepInExInstalled -GameDir $GameDir
    Write-Host ''
    Write-Step 'План установки'
    Write-Info ("папка игры:            {0}" -f $GameDir)
    Write-Info ("BepInEx {0}:          {1}" -f $BepInExVersion, $(if ($bepInExPresent -and -not $Force) { 'уже установлен (пропуск)' } else { 'установить' }))
    Write-Info ("LiteNetLib {0}:        {1}" -f $LiteNetLibVersion, $(if ($Build) { 'из сборки мода' } else { 'локально или из NuGet' }))
    Write-Info ("InternetCafeMP.dll:    {0}" -f $(if ($Build) { 'собрать из исходников (-Build)' } elseif ($NoBuild) { 'только готовая DLL (без автосборки)' } else { 'готовая DLL рядом / Installer\dist\, иначе автосборка из исходников, иначе GitHub Releases' }))
    Write-Info ("брандмауэр UDP {0}:    {1}" -f $Port, $(if ($NoFirewall) { 'пропуск' } else { 'входящее правило' }))
    Write-Info ("бэкап сохранений:      {0}" -f $(if ($BackupSaves) { 'да' } else { 'нет' }))
    if (-not (Read-Confirm -Prompt 'Продолжить?' -Default $true)) {
        Write-WarnText 'Отменено пользователем.'
        exit 5
    }

    if ($BackupSaves) { Backup-Saves -GameDir $GameDir }

    # --- BepInEx ---
    Write-Host ''
    Write-Step 'BepInEx'
    Install-BepInEx -GameDir $GameDir
    if (-not $script:DryRun -and -not (Test-BepInExInstalled -GameDir $GameDir)) {
        Write-ErrText 'BepInEx не установлен — продолжать нельзя.'
        exit 1
    }

    # --- Сборка мода (опционально) ---
    $buildOutput = $null
    if ($Build) {
        Write-Host ''
        Write-Step 'Сборка мода из исходников (-Build)'
        $buildOutput = Invoke-ModBuild -GameDir $GameDir
    } elseif (-not $NoBuild -and -not (Find-FirstModDll -BuildOutput $null)) {
        # DLL нет рядом с установщиком — пробуем собрать из исходников репозитория (если он рядом).
        $csproj = Find-ModProject
        if ($csproj) {
            Write-Host ''
            Write-Step 'InternetCafeMP.dll не найден рядом с установщиком — собираю из исходников'
            try {
                $buildOutput = Invoke-ModBuild -GameDir $GameDir
            } catch {
                Write-WarnText ("Автосборка не удалась: {0}" -f $_.Exception.Message)
            }
        } else {
            Write-WarnText 'InternetCafeMP.dll не найден рядом с установщиком, а исходников (InternetCafeMP.csproj) рядом нет — автосборка невозможна.'
        }
    }

    # --- LiteNetLib ---
    Write-Host ''
    Write-Step 'LiteNetLib'
    $liteNetLibPath = Resolve-LiteNetLibDll -BuildOutput $buildOutput
    if (-not $liteNetLibPath) {
        Write-ErrText 'LiteNetLib.dll не найден. Укажите -LiteNetLibDll <путь> (возьмите из bin\Release после сборки мода или из NuGet-пакета LiteNetLib 1.3.5, lib/net471).'
        exit 4
    }

    # --- Мод ---
    Write-Host ''
    Write-Step 'InternetCafeMP.dll'
    $modPath = Resolve-ModDll -BuildOutput $buildOutput
    if (-not $modPath) {
        Write-ErrText 'InternetCafeMP.dll не найден: ни рядом с установщиком, ни в dist\, автосборка не удалась/невозможна, GitHub Releases пуст.'
        Write-Info 'Варианты (любой):'
        Write-Info '  1. Скачайте готовые DLL: репозиторий на GitHub → Actions → последний запуск «Build mod (Windows)» → артефакт InternetCafeMP-mod-v* (или папка Installer\dist\ в ветке). Положите обе DLL рядом с InternetCafeMP-Installer.exe.'
        Write-Info '  2. Запустите установщик из папки Installer\ клонированного репозитория — он соберёт мод сам (нужны .NET SDK 8+ или VS 2022).'
        Write-Info '  3. Соберите вручную: dotnet build -c Release (BUILD.md §4.1) и запустите с -ModDll <путь\к\InternetCafeMP.dll>.'
        exit 4
    }

    # --- Установка файлов ---
    Write-Host ''
    Write-Step 'Установка файлов'
    $pluginDir = Install-ModFiles -GameDir $GameDir -ModPath $modPath -LiteNetLibPath $liteNetLibPath

    # --- Брандмауэр ---
    Write-Host ''
    Write-Step 'Брандмауэр Windows'
    if ($NoFirewall) {
        Write-Info 'пропуск (-NoFirewall). Хосту нужно открыть входящий UDP 7777 вручную (BUILD.md §5.2).'
    } else {
        Set-FirewallRule
    }

    # --- Итог ---
    Write-Host ''
    Write-Host '==============================================================' -ForegroundColor DarkCyan
    Write-Host ' Установка завершена' -ForegroundColor Green
    Write-Host '==============================================================' -ForegroundColor DarkCyan
    if ($pluginDir) {
        foreach ($file in @('InternetCafeMP.dll', 'LiteNetLib.dll')) {
            $path = Join-Path $pluginDir $file
            if (Test-Path -LiteralPath $path -PathType Leaf) {
                $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.Substring(0, 16)
                Write-Info ("{0,-20} {1,10}  sha256:{2}..." -f $file, (Format-Size (Get-Item -LiteralPath $path).Length), $hash)
            }
        }
    }
    Write-Host ''
    Write-Host ' Дальнейшие шаги:' -ForegroundColor White
    Write-Host '   1. Запустите игру через Steam. При первом запуске BepInEx создаст BepInEx\config и BepInEx\LogOutput.log.'
    Write-Host '   2. В логе должны быть строки «[Internet Cafe MP] Успешно загружен» и «[GameObjects] Локальный игрок найден: ...».'
    Write-Host '   3. В игре нажмите F10 — откроется окно мультиплеера (хост: «Создать сервер», клиент: IP хоста из Radmin VPN).'
    Write-Host ("   4. Лог: {0}" -f (Join-Path $GameDir 'BepInEx\LogOutput.log'))
    Write-Host ("   5. Удаление мода: {0} -Uninstall" -f 'InternetCafeMP-Installer.exe')
    Write-Host ''
    exit 0
} catch {
    Write-Host ''
    Write-ErrText ("Ошибка: {0}" -f $_.Exception.Message)
    if ($_.Exception.InnerException -and $_.Exception.InnerException.Message -ne $_.Exception.Message) {
        Write-ErrText ("Причина: {0}" -f $_.Exception.InnerException.Message)
    }
    Write-ErrText ($_.ScriptStackTrace)
    exit 3
} finally {
    Remove-TempDir
}
