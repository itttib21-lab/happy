/*
 * InternetCafeMP Installer — EXE-обёртка (Windows x64).
 *
 * Назначение: дать пользователю один файл «InternetCafeMP-Installer.exe», который
 *   1) сам запрашивает права администратора (UAC) — они нужны для папки Steam и правила брандмауэра;
 *   2) распаковывает встроенный install.ps1 во временную папку;
 *   3) запускает его системным Windows PowerShell 5.1 (-ExecutionPolicy Bypass, -NoProfile),
 *      передавая все аргументы командной строки как есть + -InstallerDir <папка exe>;
 *   4) дожидается завершения, показывает код возврата и (при двойном щелчке) ждёт Enter.
 *
 * Вся логика установки — в install.ps1 (единственный источник). Этот файл только запускает его.
 * Сборка: python build_exe.py (встраивает install.ps1 как массив байт и вызывает zig cc -target x86_64-windows-gnu).
 *
 * Вывод в консоль: строки в этом файле — UTF-8, консоль переключена на CP_UTF8 (SetConsoleOutputCP),
 * wide-пути конвертируются WideCharToMultiByte(CP_UTF8). Это не зависит от C-локали msvcrt.
 */
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0601 /* TokenElevation/ShellExecuteExW runas: Vista+ */
#endif
#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#define WIN32_LEAN_AND_MEAN
#define CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <shellapi.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>

#include "installer_script.h" /* генерируется build_exe.py: kInstallerScript[], INSTALLER_SCRIPT_SIZE, INSTALLER_VERSION */

#define EXIT_GENERIC_ERROR 1
#define EXIT_UAC_CANCELLED 1223
#define ENV_ELEVATED L"INTERNETCAFEMP_LAUNCHER_ELEVATED"

/* Полный путь к этому exe и его папка (без завершающего слэша). */
static wchar_t g_exePath[MAX_PATH];
static wchar_t g_exeDir[MAX_PATH];

/* ------------------------------------------------------------------ */
/* Консоль                                                            */
/* ------------------------------------------------------------------ */

static void ConsoleUtf8(void)
{
    SetConsoleOutputCP(CP_UTF8);
    SetConsoleCP(CP_UTF8);
}

/* wide -> UTF-8 в статическом буфере (для печати; один аргумент на printf). */
static const char *U8(const wchar_t *wide, char *buf, size_t cap)
{
    if (wide == NULL)
    {
        return "";
    }
    int n = WideCharToMultiByte(CP_UTF8, 0, wide, -1, buf, (int)cap, NULL, NULL);
    if (n <= 0)
    {
        buf[0] = '\0';
    }
    return buf;
}

#define U8A(w) U8((w), g_u8bufA, sizeof(g_u8bufA))
static char g_u8bufA[MAX_PATH * 3];

/* Есть ли ключ (без учёта регистра) среди аргументов: -Name или /Name. */
static BOOL HasSwitch(const wchar_t *name)
{
    int argc = 0;
    wchar_t **argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    BOOL found = FALSE;
    if (argv != NULL)
    {
        for (int i = 1; i < argc && !found; i++)
        {
            if ((argv[i][0] == L'-' || argv[i][0] == L'/') && _wcsicmp(argv[i] + 1, name) == 0)
            {
                found = TRUE;
            }
        }
        LocalFree(argv);
    }
    return found;
}

/* Остаток командной строки после имени exe (аргументы «как есть», без изменений). */
static const wchar_t *ArgumentsTail(void)
{
    const wchar_t *cmd = GetCommandLineW();
    if (*cmd == L'"')
    {
        cmd++;
        while (*cmd != L'\0' && *cmd != L'"')
        {
            cmd++;
        }
        if (*cmd == L'"')
        {
            cmd++;
        }
    }
    else
    {
        while (*cmd != L'\0' && *cmd != L' ' && *cmd != L'\t')
        {
            cmd++;
        }
    }
    while (*cmd == L' ' || *cmd == L'\t')
    {
        cmd++;
    }
    return cmd;
}

/* ------------------------------------------------------------------ */
/* Права администратора                                               */
/* ------------------------------------------------------------------ */

static BOOL IsElevated(void)
{
    HANDLE token = NULL;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
    {
        return FALSE;
    }
    TOKEN_ELEVATION elevation;
    DWORD size = 0;
    BOOL ok = GetTokenInformation(token, TokenElevation, &elevation, sizeof(elevation), &size);
    CloseHandle(token);
    return ok && elevation.TokenIsElevated;
}

/* Кавычит значение при необходимости; завершающие обратные слэши удваивает
 * (правила разбора командной строки Windows: \" — экранированная кавычка, "\\" — литеральный слэш перед "). */
static void QuoteArg(const wchar_t *value, wchar_t *out, size_t cap)
{
    size_t n = wcslen(value);
    BOOL needQuotes = wcspbrk(value, L" \t\"") != NULL;
    size_t pos = 0;
    if (cap == 0)
    {
        return;
    }
    if (needQuotes && pos + 1 < cap)
    {
        out[pos++] = L'"';
    }
    for (size_t i = 0; i < n && pos + 2 < cap; i++)
    {
        out[pos++] = value[i];
        if (needQuotes && value[i] == L'\\')
        {
            size_t j = i;
            while (j < n && value[j] == L'\\')
            {
                j++;
            }
            if (j == n)
            {
                out[pos++] = L'\\'; /* завершающие слэши: удваиваем */
            }
        }
    }
    if (needQuotes && pos + 1 < cap)
    {
        out[pos++] = L'"';
    }
    out[pos] = L'\0';
}

/* Перезапуск себя от имени администратора; возвращает код возврата запущенного процесса. */
static int RelaunchElevated(const wchar_t *args)
{
    wchar_t params[4096];
    wchar_t quotedDir[MAX_PATH + 16];
    QuoteArg(g_exeDir, quotedDir, (sizeof(quotedDir) / sizeof(quotedDir[0])));

    _snwprintf(params, (sizeof(params) / sizeof(params[0])) - 1, L"%ls -InstallerDir %ls", args, quotedDir);
    params[(sizeof(params) / sizeof(params[0])) - 1] = L'\0';

    printf("Запрашиваются права администратора (UAC): они нужны для папки Steam и правила брандмауэра...\n");
    fflush(stdout);

    /* Дочерний процесс узнаёт, что запущен через UAC, по переменной окружения. */
    SetEnvironmentVariableW(ENV_ELEVATED, L"1");

    SHELLEXECUTEINFOW sei;
    ZeroMemory(&sei, sizeof(sei));
    sei.cbSize = sizeof(sei);
    sei.fMask = SEE_MASK_NOCLOSEPROCESS;
    sei.hwnd = NULL;
    sei.lpVerb = L"runas";
    sei.lpFile = g_exePath;
    sei.lpParameters = params;
    sei.nShow = SW_SHOWNORMAL;

    if (!ShellExecuteExW(&sei))
    {
        DWORD err = GetLastError();
        if (err == ERROR_CANCELLED)
        {
            printf("Запрос UAC отклонён. Установка отменена.\n");
            return EXIT_UAC_CANCELLED;
        }
        printf("Не удалось запуститься с правами администратора (ошибка %lu).\n", (unsigned long)err);
        printf("Щёлкните файл правой кнопкой -> «Запуск от имени администратора».\n");
        return EXIT_GENERIC_ERROR;
    }

    int code = 0;
    if (sei.hProcess != NULL)
    {
        WaitForSingleObject(sei.hProcess, INFINITE);
        DWORD exitCode = EXIT_GENERIC_ERROR;
        GetExitCodeProcess(sei.hProcess, &exitCode);
        CloseHandle(sei.hProcess);
        code = (int)exitCode;
    }
    return code;
}

/* ------------------------------------------------------------------ */
/* Запуск PowerShell                                                  */
/* ------------------------------------------------------------------ */

static BOOL FileExists(const wchar_t *path)
{
    DWORD attrs = GetFileAttributesW(path);
    return attrs != INVALID_FILE_ATTRIBUTES && !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

/* %TEMP%\InternetCafeMP-Installer-<pid>\install.ps1 */
static void TempScriptPaths(wchar_t *dir, size_t dirCap, wchar_t *file, size_t fileCap)
{
    wchar_t tempRoot[MAX_PATH];
    DWORD n = GetTempPathW((DWORD)(sizeof(tempRoot) / sizeof(tempRoot[0])), tempRoot);
    if (n == 0 || n >= (sizeof(tempRoot) / sizeof(tempRoot[0])))
    {
        wcscpy(tempRoot, L".\\");
    }
    _snwprintf(dir, dirCap - 1, L"%lsInternetCafeMP-Installer-%lu", tempRoot, (unsigned long)GetCurrentProcessId());
    dir[dirCap - 1] = L'\0';
    _snwprintf(file, fileCap - 1, L"%ls\\install.ps1", dir);
    file[fileCap - 1] = L'\0';
}

static BOOL WriteScript(const wchar_t *dir, const wchar_t *file)
{
    if (!CreateDirectoryW(dir, NULL) && GetLastError() != ERROR_ALREADY_EXISTS)
    {
        return FALSE;
    }
    HANDLE h = CreateFileW(file, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE)
    {
        return FALSE;
    }
    DWORD written = 0;
    BOOL ok = WriteFile(h, kInstallerScript, (DWORD)INSTALLER_SCRIPT_SIZE, &written, NULL);
    CloseHandle(h);
    return ok && written == (DWORD)INSTALLER_SCRIPT_SIZE;
}

static void CleanupTemp(const wchar_t *dir, const wchar_t *file)
{
    DeleteFileW(file);
    RemoveDirectoryW(dir);
}

static int RunPowerShell(const wchar_t *scriptFile, const wchar_t *args)
{
    wchar_t sysDir[MAX_PATH];
    UINT len = GetSystemDirectoryW(sysDir, (UINT)(sizeof(sysDir) / sizeof(sysDir[0])));
    const wchar_t *psExe = L"powershell.exe";
    wchar_t psPath[MAX_PATH];
    if (len > 0 && len < (sizeof(sysDir) / sizeof(sysDir[0])))
    {
        _snwprintf(psPath, (sizeof(psPath) / sizeof(psPath[0])) - 1, L"%ls\\WindowsPowerShell\\v1.0\\powershell.exe", sysDir);
        psPath[(sizeof(psPath) / sizeof(psPath[0])) - 1] = L'\0';
        if (FileExists(psPath))
        {
            psExe = psPath; /* системный PowerShell 5.1, а не какой-нибудь из PATH */
        }
    }

    wchar_t quotedScript[MAX_PATH + 16];
    wchar_t quotedDir[MAX_PATH + 16];
    QuoteArg(scriptFile, quotedScript, (sizeof(quotedScript) / sizeof(quotedScript[0])));
    QuoteArg(g_exeDir, quotedDir, (sizeof(quotedDir) / sizeof(quotedDir[0])));

    /* "<ps>" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "<script>" <аргументы пользователя> [-InstallerDir "<dir>"]
     * -InstallerDir добавляем, только если его ещё нет (после UAC-перезапуска он уже передан). */
    BOOL hasInstallerDir = HasSwitch(L"InstallerDir");
    const wchar_t *installerArg = hasInstallerDir ? L"" : L"-InstallerDir";
    const wchar_t *dirArg = hasInstallerDir ? L"" : quotedDir;
    size_t cap = 8192;
    wchar_t *cmd = (wchar_t *)calloc(cap, sizeof(wchar_t));
    if (cmd == NULL)
    {
        return -1;
    }
    _snwprintf(cmd, cap - 1, L"\"%ls\" -NoLogo -NoProfile -ExecutionPolicy Bypass -File %ls %ls %ls %ls",
               psExe, quotedScript, args, installerArg, dirArg);
    cmd[cap - 1] = L'\0';

    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    ZeroMemory(&si, sizeof(si));
    si.cb = sizeof(si);
    ZeroMemory(&pi, sizeof(pi));

    /* Консоль наследуется: PowerShell пишет прямо в наше окно. Рабочая папка — папка exe. */
    BOOL ok = CreateProcessW(psExe, cmd, NULL, NULL, TRUE, 0, NULL, g_exeDir, &si, &pi);
    free(cmd);
    if (!ok)
    {
        return -1;
    }

    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD code = EXIT_GENERIC_ERROR;
    GetExitCodeProcess(pi.hProcess, &code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return (int)code;
}

/* ------------------------------------------------------------------ */

int main(void)
{
    ConsoleUtf8();

    DWORD n = GetModuleFileNameW(NULL, g_exePath, (DWORD)(sizeof(g_exePath) / sizeof(g_exePath[0])));
    if (n == 0 || n >= (sizeof(g_exePath) / sizeof(g_exePath[0])))
    {
        fprintf(stderr, "Не удалось определить путь к exe.\n");
        return EXIT_GENERIC_ERROR;
    }
    wcscpy(g_exeDir, g_exePath);
    wchar_t *slash = wcsrchr(g_exeDir, L'\\');
    if (slash != NULL)
    {
        *slash = L'\0';
        if (wcslen(g_exeDir) == 2 && g_exeDir[1] == L':')
        {
            wcscat(g_exeDir, L"\\"); /* exe в корне диска: "C:" -> "C:\\" (иначе "C:" = текущий каталог диска) */
        }
    }

    const wchar_t *args = ArgumentsTail();
    BOOL userArgs = (args[0] != L'\0');
    BOOL elevatedChild = GetEnvironmentVariableW(ENV_ELEVATED, NULL, 0) > 0;
    /* Пауза в конце: при двойном щелчке (нет аргументов) и в окне, открытом через UAC (иначе оно закроется сразу). */
    BOOL pauseAtEnd = (!userArgs || elevatedChild) && !HasSwitch(L"NoPause");

    printf("InternetCafeMP Installer %s  (BepInEx 5 + Internet Cafe Simulator 2)\n", INSTALLER_VERSION);
    printf("Папка установщика: %s\n\n", U8A(g_exeDir));

    /* 1. Права администратора */
    if (!IsElevated() && !HasSwitch(L"NoElevate"))
    {
        int code = RelaunchElevated(args);
        if (pauseAtEnd)
        {
            printf("\nНажмите Enter для выхода...");
            fflush(stdout);
            getchar();
        }
        return code;
    }

    /* 2. Скрипт во временную папку */
    wchar_t tempDir[MAX_PATH];
    wchar_t scriptFile[MAX_PATH];
    TempScriptPaths(tempDir, (sizeof(tempDir) / sizeof(tempDir[0])), scriptFile, (sizeof(scriptFile) / sizeof(scriptFile[0])));
    if (!WriteScript(tempDir, scriptFile))
    {
        fprintf(stderr, "Не удалось записать install.ps1 во временную папку: %s\n", U8A(scriptFile));
        return EXIT_GENERIC_ERROR;
    }

    /* 3. Запуск */
    int code = RunPowerShell(scriptFile, args);
    if (code < 0)
    {
        fprintf(stderr, "Не удалось запустить Windows PowerShell (powershell.exe).\n");
        code = EXIT_GENERIC_ERROR;
    }
    else if (code != 0)
    {
        printf("\nУстановка прервана (код %d).\n", code);
        printf("Коды: 1 — ошибка; 2 — игра не найдена; 3 — ошибка скачивания; 4 — не найдена DLL мода;\n");
        printf("      5 — отменено пользователем; 6 — неподдерживаемая сборка игры (IL2CPP); 7 — нужны права администратора.\n");
    }

    CleanupTemp(tempDir, scriptFile);

    if (pauseAtEnd)
    {
        printf("\nНажмите Enter для выхода...");
        fflush(stdout);
        getchar();
    }
    return code;
}
