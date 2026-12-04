#include "win_detect.h"

#include <shlobj.h>
#include <shobjidl.h>
#include <tlhelp32.h>

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* -------------------------------------------------------------------------
 * UTF-8 <-> UTF-16 conversion
 * ------------------------------------------------------------------------- */

bool fc_utf8_to_wide(const char *src, wchar_t *dst, size_t dst_chars) {
    if (!dst || dst_chars == 0) return false;
    dst[0] = L'\0';
    if (!src || !*src) return true;
    int n = MultiByteToWideChar(CP_UTF8, 0, src, -1, dst, (int)dst_chars);
    return n > 0;
}

bool fc_wide_to_utf8(const wchar_t *src, char *dst, size_t dst_bytes) {
    if (!dst || dst_bytes == 0) return false;
    dst[0] = '\0';
    if (!src || !*src) return true;
    int n = WideCharToMultiByte(CP_UTF8, 0, src, -1, dst, (int)dst_bytes, NULL, NULL);
    return n > 0;
}

/* -------------------------------------------------------------------------
 * Unicode Win32 filesystem helpers
 * ------------------------------------------------------------------------- */

bool fc_wfile_exists(const wchar_t *path) {
    if (!path || !*path) return false;
    DWORD attr = GetFileAttributesW(path);
    return (attr != INVALID_FILE_ATTRIBUTES) && ((attr & FILE_ATTRIBUTE_DIRECTORY) == 0);
}

bool fc_wdir_exists(const wchar_t *path) {
    if (!path || !*path) return false;
    DWORD attr = GetFileAttributesW(path);
    return (attr != INVALID_FILE_ATTRIBUTES) && ((attr & FILE_ATTRIBUTE_DIRECTORY) != 0);
}

static void strip_trailing_slashes(wchar_t *p) {
    size_t len = wcslen(p);
    while (len > 0 && (p[len - 1] == L'\\' || p[len - 1] == L'/' || p[len - 1] == L' ' || p[len - 1] == L'"')) {
        if (len == 3 && iswalpha(p[0]) && p[1] == L':' && p[2] == L'\\') break;
        p[--len] = L'\0';
    }
}

static void normalize_wpath(const wchar_t *src, wchar_t *dst, size_t dst_chars) {
    if (!dst || dst_chars == 0) return;
    dst[0] = L'\0';
    if (!src) return;
    while (*src == L' ' || *src == L'\t' || *src == L'"') src++;
    size_t o = 0;
    for (size_t i = 0; src[i] && o + 1 < dst_chars; i++) {
        wchar_t c = src[i];
        if (c == L'"') continue;
        if (c == L'/') c = L'\\';
        if (c == L'\\' && o > 1 && dst[o - 1] == L'\\') continue;
        dst[o++] = c;
    }
    dst[o] = L'\0';
    strip_trailing_slashes(dst);
}

bool fc_wmkdir_recursive(const wchar_t *dir_path, unsigned long *out_win_err) {
    if (out_win_err) *out_win_err = 0;
    if (!dir_path || !*dir_path) {
        if (out_win_err) *out_win_err = ERROR_INVALID_PARAMETER;
        return false;
    }
    if (fc_wdir_exists(dir_path)) return true;

    wchar_t tmp[FC_WPATH_MAX];
    normalize_wpath(dir_path, tmp, FC_WPATH_MAX);
    size_t len = wcslen(tmp);
    if (len == 0) {
        if (out_win_err) *out_win_err = ERROR_INVALID_PARAMETER;
        return false;
    }

    size_t start = 0;
    if (len >= 4 && wcsncmp(tmp, L"\\\\?\\", 4) == 0) {
        if (len >= 8 && _wcsnicmp(tmp, L"\\\\?\\UNC\\", 8) == 0) {
            start = 8;
            while (start < len && tmp[start] != L'\\') start++;
            if (start < len) start++;
            while (start < len && tmp[start] != L'\\') start++;
            if (start < len) start++;
        } else {
            start = (len >= 7 && tmp[6] == L'\\') ? 7 : 6;
        }
    } else if (len >= 2 && iswalpha(tmp[0]) && tmp[1] == L':') {
        start = (len >= 3 && tmp[2] == L'\\') ? 3 : 2;
    } else if (len >= 2 && tmp[0] == L'\\' && tmp[1] == L'\\') {
        /* Skip \\server\share */
        start = 2;
        while (start < len && tmp[start] != L'\\') start++;
        if (start < len) start++;
        while (start < len && tmp[start] != L'\\') start++;
        if (start < len) start++;
    }

    for (size_t i = start; i <= len; i++) {
        if (tmp[i] == L'\\' || tmp[i] == L'\0') {
            wchar_t saved = tmp[i];
            tmp[i] = L'\0';
            if (tmp[0] != L'\0' && !fc_wdir_exists(tmp)) {
                if (!CreateDirectoryW(tmp, NULL)) {
                    DWORD err = GetLastError();
                    if (err != ERROR_ALREADY_EXISTS || !fc_wdir_exists(tmp)) {
                        if (out_win_err) *out_win_err = err;
                        return false;
                    }
                }
            }
            tmp[i] = saved;
        }
    }
    return true;
}

bool fc_wremove_recursive(const wchar_t *path, unsigned long *out_win_err) {
    if (out_win_err) *out_win_err = 0;
    if (!path || !*path) return true;
    DWORD attr = GetFileAttributesW(path);
    if (attr == INVALID_FILE_ATTRIBUTES) return true;

    if ((attr & FILE_ATTRIBUTE_DIRECTORY) == 0) {
        if (attr & FILE_ATTRIBUTE_READONLY) {
            SetFileAttributesW(path, attr & ~FILE_ATTRIBUTE_READONLY);
        }
        if (!DeleteFileW(path)) {
            if (out_win_err) *out_win_err = GetLastError();
            return false;
        }
        return true;
    }

    /* Do not follow junctions/symlinks outside target dir */
    if (attr & FILE_ATTRIBUTE_REPARSE_POINT) {
        if (!RemoveDirectoryW(path)) {
            if (out_win_err) *out_win_err = GetLastError();
            return false;
        }
        return true;
    }

    wchar_t pattern[FC_WPATH_MAX];
    _snwprintf(pattern, FC_WPATH_MAX, L"%ls\\*", path);
    pattern[FC_WPATH_MAX - 1] = L'\0';

    WIN32_FIND_DATAW fd;
    HANDLE hFind = FindFirstFileW(pattern, &fd);
    if (hFind != INVALID_HANDLE_VALUE) {
        do {
            if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) continue;
            wchar_t child[FC_WPATH_MAX];
            _snwprintf(child, FC_WPATH_MAX, L"%ls\\%ls", path, fd.cFileName);
            child[FC_WPATH_MAX - 1] = L'\0';
            if (!fc_wremove_recursive(child, out_win_err)) {
                FindClose(hFind);
                return false;
            }
        } while (FindNextFileW(hFind, &fd));
        FindClose(hFind);
    }

    if (attr & FILE_ATTRIBUTE_READONLY) {
        SetFileAttributesW(path, attr & ~FILE_ATTRIBUTE_READONLY);
    }
    if (!RemoveDirectoryW(path)) {
        if (out_win_err) *out_win_err = GetLastError();
        return false;
    }
    return true;
}

bool fc_wread_all_file(const wchar_t *path, uint8_t **out_data, size_t *out_size) {
    if (out_data) *out_data = NULL;
    if (out_size) *out_size = 0;
    if (!path || !out_data || !out_size) return false;

    HANDLE h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE) return false;

    LARGE_INTEGER li;
    if (!GetFileSizeEx(h, &li) || li.QuadPart < 0 || li.QuadPart > 64LL * 1024LL * 1024LL) {
        CloseHandle(h);
        return false;
    }

    size_t sz = (size_t)li.QuadPart;
    uint8_t *buf = (uint8_t *)malloc(sz + 1);
    if (!buf) {
        CloseHandle(h);
        return false;
    }

    size_t done = 0;
    while (done < sz) {
        DWORD to_read = (sz - done > 1024 * 1024) ? (1024 * 1024) : (DWORD)(sz - done);
        DWORD got = 0;
        if (!ReadFile(h, buf + done, to_read, &got, NULL) || got == 0) {
            free(buf);
            CloseHandle(h);
            return false;
        }
        done += got;
    }
    buf[sz] = '\0';
    CloseHandle(h);
    *out_data = buf;
    *out_size = sz;
    return true;
}

bool fc_wwrite_all_file(const wchar_t *path, const uint8_t *data, size_t size, unsigned long *out_win_err) {
    if (out_win_err) *out_win_err = 0;
    if (!path || !*path) return false;

    /* Ensure parent directory exists */
    wchar_t parent[FC_WPATH_MAX];
    wcsncpy(parent, path, FC_WPATH_MAX - 1);
    parent[FC_WPATH_MAX - 1] = L'\0';
    wchar_t *slash = wcsrchr(parent, L'\\');
    if (slash && slash > parent) {
        *slash = L'\0';
        if (!fc_wmkdir_recursive(parent, out_win_err)) return false;
    }

    DWORD existing_attr = GetFileAttributesW(path);
    if (existing_attr != INVALID_FILE_ATTRIBUTES && (existing_attr & FILE_ATTRIBUTE_READONLY)) {
        SetFileAttributesW(path, existing_attr & ~FILE_ATTRIBUTE_READONLY);
    }

    HANDLE h = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE) {
        if (out_win_err) *out_win_err = GetLastError();
        return false;
    }

    size_t done = 0;
    while (done < size) {
        DWORD chunk = (size - done > 1024 * 1024) ? (1024 * 1024) : (DWORD)(size - done);
        DWORD written = 0;
        if (!WriteFile(h, data + done, chunk, &written, NULL) || written != chunk) {
            if (out_win_err) *out_win_err = GetLastError();
            CloseHandle(h);
            return false;
        }
        done += written;
    }
    CloseHandle(h);
    return true;
}

bool fc_wjoin_rel_utf8(const wchar_t *base_dir, const char *rel_utf8, wchar_t *out_path, size_t out_chars) {
    if (!base_dir || !rel_utf8 || !out_path || out_chars == 0) return false;
    wchar_t rel_w[FC_WPATH_MAX];
    if (!fc_utf8_to_wide(rel_utf8, rel_w, FC_WPATH_MAX)) return false;
    for (size_t i = 0; rel_w[i]; i++) {
        if (rel_w[i] == L'/') rel_w[i] = L'\\';
    }
    int n = _snwprintf(out_path, out_chars, L"%ls\\%ls", base_dir, rel_w);
    return n > 0 && (size_t)n < out_chars;
}

/* -------------------------------------------------------------------------
 * Registry + Steam library + fixed-drive auto-detection
 * ------------------------------------------------------------------------- */

static bool read_reg_string(HKEY root, const wchar_t *subkey, const wchar_t *val_name,
                            wchar_t *out_buf, size_t out_chars) {
    HKEY hk = NULL;
    if (RegOpenKeyExW(root, subkey, 0, KEY_READ, &hk) != ERROR_SUCCESS) {
        return false;
    }
    DWORD type = 0;
    DWORD bytes = (DWORD)((out_chars - 1) * sizeof(wchar_t));
    LONG rc = RegQueryValueExW(hk, val_name, NULL, &type, (LPBYTE)out_buf, &bytes);
    RegCloseKey(hk);
    if (rc != ERROR_SUCCESS || (type != REG_SZ && type != REG_EXPAND_SZ)) {
        return false;
    }
    size_t idx = (size_t)bytes / sizeof(wchar_t);
    if (idx >= out_chars) idx = out_chars - 1;
    out_buf[idx] = L'\0';
    return out_buf[0] != L'\0';
}

static bool try_resolve_game_root(const wchar_t *candidate, wchar_t *out_root, size_t out_chars) {
    wchar_t norm[FC_WPATH_MAX];
    normalize_wpath(candidate, norm, FC_WPATH_MAX);
    if (norm[0] == L'\0') return false;

    wchar_t probe[FC_WPATH_MAX];

    /* 1. Candidate is "<GameDir>" (standard: contains FPSChess\Binaries\Win64\FPSChess-Win64-Shipping.exe) */
    _snwprintf(probe, FC_WPATH_MAX, L"%ls\\FPSChess\\Binaries\\Win64\\FPSChess-Win64-Shipping.exe", norm);
    if (fc_wfile_exists(probe)) {
        wcsncpy(out_root, norm, out_chars - 1);
        out_root[out_chars - 1] = L'\0';
        return true;
    }

    /* 2. User picked "<GameDir>\FPSChess" */
    _snwprintf(probe, FC_WPATH_MAX, L"%ls\\Binaries\\Win64\\FPSChess-Win64-Shipping.exe", norm);
    if (fc_wfile_exists(probe)) {
        wchar_t *slash = wcsrchr(norm, L'\\');
        if (slash && _wcsicmp(slash + 1, L"FPSChess") == 0) {
            *slash = L'\0';
            wcsncpy(out_root, norm, out_chars - 1);
            out_root[out_chars - 1] = L'\0';
            return true;
        }
    }

    /* 3. User picked "<GameDir>\FPSChess\Binaries\Win64" */
    _snwprintf(probe, FC_WPATH_MAX, L"%ls\\FPSChess-Win64-Shipping.exe", norm);
    if (fc_wfile_exists(probe)) {
        /* Step up 3 directories if matching \FPSChess\Binaries\Win64 */
        size_t len = wcslen(norm);
        const wchar_t *suffix = L"\\FPSChess\\Binaries\\Win64";
        size_t suflen = wcslen(suffix);
        if (len > suflen && _wcsicmp(norm + len - suflen, suffix) == 0) {
            norm[len - suflen] = L'\0';
            wcsncpy(out_root, norm, out_chars - 1);
            out_root[out_chars - 1] = L'\0';
            return true;
        }
    }

    return false;
}

static void add_library_from_wide(fc_string_list_t *libs, const wchar_t *wpath) {
    if (!wpath || !*wpath) return;
    char utf8[FC_MAX_PATH_UTF8];
    if (fc_wide_to_utf8(wpath, utf8, sizeof(utf8))) {
        fc_list_add_unique(libs, utf8);
    }
}

static void scan_vdf_under_steam_dir(fc_string_list_t *libs, const wchar_t *steam_dir) {
    wchar_t vdf_path[FC_WPATH_MAX];
    _snwprintf(vdf_path, FC_WPATH_MAX, L"%ls\\steamapps\\libraryfolders.vdf", steam_dir);
    uint8_t *data = NULL;
    size_t sz = 0;
    if (fc_wread_all_file(vdf_path, &data, &sz)) {
        fc_parse_libraryfolders_vdf((const char *)data, libs);
        free(data);
    }
    /* Older Steam also mirrored config/libraryfolders.vdf */
    _snwprintf(vdf_path, FC_WPATH_MAX, L"%ls\\config\\libraryfolders.vdf", steam_dir);
    if (fc_wread_all_file(vdf_path, &data, &sz)) {
        fc_parse_libraryfolders_vdf((const char *)data, libs);
        free(data);
    }
}

bool fc_detect_fps_chess(wchar_t *out_game_dir, size_t out_chars) {
    if (!out_game_dir || out_chars == 0) return false;
    out_game_dir[0] = L'\0';

    wchar_t reg_val[FC_WPATH_MAX];

    /* 1. Direct Steam App 2021910 uninstall registry entry (fastest, exact!) */
    static const wchar_t *const uninstall_keys[] = {
        L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Steam App 2021910",
        L"SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Steam App 2021910"
    };
    for (size_t i = 0; i < sizeof(uninstall_keys) / sizeof(uninstall_keys[0]); i++) {
        if (read_reg_string(HKEY_LOCAL_MACHINE, uninstall_keys[i], L"InstallLocation", reg_val, FC_WPATH_MAX)) {
            if (try_resolve_game_root(reg_val, out_game_dir, out_chars)) {
                return true;
            }
        }
    }

    /* 2. Collect Steam root & library folders from Registry */
    fc_string_list_t libs;
    memset(&libs, 0, sizeof(libs));

    if (read_reg_string(HKEY_CURRENT_USER, L"Software\\Valve\\Steam", L"SteamPath", reg_val, FC_WPATH_MAX)) {
        add_library_from_wide(&libs, reg_val);
    }
    if (read_reg_string(HKEY_CURRENT_USER, L"Software\\Valve\\Steam", L"SteamExe", reg_val, FC_WPATH_MAX)) {
        wchar_t *slash = wcsrchr(reg_val, L'\\');
        if (!slash) slash = wcsrchr(reg_val, L'/');
        if (slash) {
            *slash = L'\0';
            add_library_from_wide(&libs, reg_val);
        }
    }
    if (read_reg_string(HKEY_LOCAL_MACHINE, L"SOFTWARE\\WOW6432Node\\Valve\\Steam", L"InstallPath", reg_val, FC_WPATH_MAX)) {
        add_library_from_wide(&libs, reg_val);
    }
    if (read_reg_string(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Valve\\Steam", L"InstallPath", reg_val, FC_WPATH_MAX)) {
        add_library_from_wide(&libs, reg_val);
    }

    /* 3. Enumerate all local fixed & removable drives for common Steam/game locations */
    DWORD drive_mask = GetLogicalDrives();
    for (int d = 0; d < 26; d++) {
        if ((drive_mask & (1u << d)) == 0) continue;
        wchar_t root[4] = { (wchar_t)(L'A' + d), L':', L'\\', L'\0' };
        UINT dtype = GetDriveTypeW(root);
        if (dtype != DRIVE_FIXED && dtype != DRIVE_REMOVABLE) continue;

        static const wchar_t *const subdirs[] = {
            L"Program Files (x86)\\Steam",
            L"Program Files\\Steam",
            L"Steam",
            L"SteamLibrary",
            L"Games\\Steam",
            L"Games\\SteamLibrary",
            L"SteamGames"
        };
        for (size_t s = 0; s < sizeof(subdirs) / sizeof(subdirs[0]); s++) {
            wchar_t cand[FC_WPATH_MAX];
            _snwprintf(cand, FC_WPATH_MAX, L"%lc:\\%ls", (wchar_t)(L'A' + d), subdirs[s]);
            if (fc_wdir_exists(cand)) {
                add_library_from_wide(&libs, cand);
            }
        }
    }

    /* 4. Expand every discovered Steam folder via libraryfolders.vdf */
    size_t initial_count = libs.count;
    for (size_t i = 0; i < initial_count; i++) {
        wchar_t lib_w[FC_WPATH_MAX];
        if (fc_utf8_to_wide(libs.paths[i], lib_w, FC_WPATH_MAX)) {
            scan_vdf_under_steam_dir(&libs, lib_w);
        }
    }

    /* 5. Search each library using appmanifest_2021910.acf first, then known folder names */
    for (size_t i = 0; i < libs.count; i++) {
        wchar_t lib_w[FC_WPATH_MAX];
        if (!fc_utf8_to_wide(libs.paths[i], lib_w, FC_WPATH_MAX)) continue;

        wchar_t acf_path[FC_WPATH_MAX];
        _snwprintf(acf_path, FC_WPATH_MAX, L"%ls\\steamapps\\appmanifest_2021910.acf", lib_w);
        uint8_t *acf_data = NULL;
        size_t acf_sz = 0;
        if (fc_wread_all_file(acf_path, &acf_data, &acf_sz)) {
            char inst_dir_u8[256];
            if (fc_parse_appmanifest_installdir((const char *)acf_data, inst_dir_u8, sizeof(inst_dir_u8))) {
                wchar_t inst_w[256];
                if (fc_utf8_to_wide(inst_dir_u8, inst_w, 256)) {
                    wchar_t game_cand[FC_WPATH_MAX];
                    _snwprintf(game_cand, FC_WPATH_MAX, L"%ls\\steamapps\\common\\%ls", lib_w, inst_w);
                    if (try_resolve_game_root(game_cand, out_game_dir, out_chars)) {
                        free(acf_data);
                        return true;
                    }
                }
            }
            free(acf_data);
        }

        static const wchar_t *const names[] = { L"FPS Chess", L"FPSChess" };
        for (size_t n = 0; n < sizeof(names) / sizeof(names[0]); n++) {
            wchar_t game_cand[FC_WPATH_MAX];
            _snwprintf(game_cand, FC_WPATH_MAX, L"%ls\\steamapps\\common\\%ls", lib_w, names[n]);
            if (try_resolve_game_root(game_cand, out_game_dir, out_chars)) {
                return true;
            }
        }
    }

    /* 6. Standalone portable fallback: <Drive>:\Games\FPS Chess or <Drive>:\FPS Chess */
    for (int d = 0; d < 26; d++) {
        if ((drive_mask & (1u << d)) == 0) continue;
        wchar_t root[4] = { (wchar_t)(L'A' + d), L':', L'\\', L'\0' };
        if (GetDriveTypeW(root) != DRIVE_FIXED) continue;

        static const wchar_t *const direct[] = { L"Games\\FPS Chess", L"FPS Chess" };
        for (size_t s = 0; s < sizeof(direct) / sizeof(direct[0]); s++) {
            wchar_t cand[FC_WPATH_MAX];
            _snwprintf(cand, FC_WPATH_MAX, L"%lc:\\%ls", (wchar_t)(L'A' + d), direct[s]);
            if (try_resolve_game_root(cand, out_game_dir, out_chars)) {
                return true;
            }
        }
    }

    return false;
}

void fc_inspect_game_dir(const wchar_t *input_dir, fc_game_status_t *out_status) {
    if (!out_status) return;

    /* Copy input_dir BEFORE zeroing out_status so callers can safely pass out_status->game_dir */
    wchar_t saved_input[FC_WPATH_MAX];
    saved_input[0] = L'\0';
    if (input_dir && *input_dir) {
        wcsncpy(saved_input, input_dir, FC_WPATH_MAX - 1);
        saved_input[FC_WPATH_MAX - 1] = L'\0';
    }

    memset(out_status, 0, sizeof(*out_status));
    if (saved_input[0] == L'\0') return;

    wchar_t root[FC_WPATH_MAX];
    if (!try_resolve_game_root(saved_input, root, FC_WPATH_MAX)) {
        return;
    }

    out_status->valid_game = true;
    wcsncpy(out_status->game_dir, root, FC_WPATH_MAX - 1);
    _snwprintf(out_status->win64_dir, FC_WPATH_MAX, L"%ls\\FPSChess\\Binaries\\Win64", root);
    _snwprintf(out_status->exe_path, FC_WPATH_MAX, L"%ls\\FPSChess-Win64-Shipping.exe", out_status->win64_dir);

    wchar_t probe[FC_WPATH_MAX];
    _snwprintf(probe, FC_WPATH_MAX, L"%ls\\dwmapi.dll", out_status->win64_dir);
    bool has_dwm = fc_wfile_exists(probe);
    _snwprintf(probe, FC_WPATH_MAX, L"%ls\\xinput1_3.dll", out_status->win64_dir);
    bool has_xin = fc_wfile_exists(probe);
    out_status->has_proxy_dll = has_dwm || has_xin;

    wchar_t v4_dll[FC_WPATH_MAX];
    wchar_t v3_dll[FC_WPATH_MAX];
    _snwprintf(v4_dll, FC_WPATH_MAX, L"%ls\\ue4ss\\UE4SS.dll", out_status->win64_dir);
    _snwprintf(v3_dll, FC_WPATH_MAX, L"%ls\\UE4SS.dll", out_status->win64_dir);

    if (fc_wfile_exists(v4_dll)) {
        out_status->ue4ss_layout = FC_UE4SS_V4_SUBDIR;
        _snwprintf(out_status->mods_dir, FC_WPATH_MAX, L"%ls\\ue4ss\\Mods", out_status->win64_dir);
    } else if (fc_wfile_exists(v3_dll)) {
        out_status->ue4ss_layout = FC_UE4SS_V3_ROOT;
        _snwprintf(out_status->mods_dir, FC_WPATH_MAX, L"%ls\\Mods", out_status->win64_dir);
    } else {
        out_status->ue4ss_layout = FC_UE4SS_NONE;
        /* Check if a user already created ue4ss\Mods or Mods manually */
        wchar_t sub_mods[FC_WPATH_MAX];
        _snwprintf(sub_mods, FC_WPATH_MAX, L"%ls\\ue4ss\\Mods", out_status->win64_dir);
        if (fc_wdir_exists(sub_mods)) {
            wcsncpy(out_status->mods_dir, sub_mods, FC_WPATH_MAX - 1);
        } else {
            _snwprintf(out_status->mods_dir, FC_WPATH_MAX, L"%ls\\Mods", out_status->win64_dir);
        }
    }

    _snwprintf(out_status->target_mod_dir, FC_WPATH_MAX, L"%ls\\FPSChess4P", out_status->mods_dir);
    _snwprintf(probe, FC_WPATH_MAX, L"%ls\\Scripts\\main.lua", out_status->target_mod_dir);
    out_status->mod_installed = fc_wfile_exists(probe);

    /* Also check alternate layout in case user upgraded UE4SS v3 -> v4 */
    if (!out_status->mod_installed) {
        wchar_t alt[FC_WPATH_MAX];
        if (out_status->ue4ss_layout == FC_UE4SS_V4_SUBDIR) {
            _snwprintf(alt, FC_WPATH_MAX, L"%ls\\Mods\\FPSChess4P\\Scripts\\main.lua", out_status->win64_dir);
        } else {
            _snwprintf(alt, FC_WPATH_MAX, L"%ls\\ue4ss\\Mods\\FPSChess4P\\Scripts\\main.lua", out_status->win64_dir);
        }
        if (fc_wfile_exists(alt)) {
            out_status->mod_installed = true;
        }
    }

    _snwprintf(probe, FC_WPATH_MAX, L"%ls\\user_config.lua", out_status->target_mod_dir);
    out_status->has_user_config = fc_wfile_exists(probe);
}

bool fc_is_game_running(void) {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return false;
    PROCESSENTRY32W pe;
    pe.dwSize = sizeof(pe);
    bool running = false;
    if (Process32FirstW(snap, &pe)) {
        do {
            if (_wcsicmp(pe.szExeFile, L"FPSChess-Win64-Shipping.exe") == 0) {
                running = true;
                break;
            }
        } while (Process32NextW(snap, &pe));
    }
    CloseHandle(snap);
    return running;
}

static int CALLBACK browse_cb(HWND hwnd, UINT uMsg, LPARAM lParam, LPARAM lpData) {
    (void)lParam;
    if (uMsg == BFFM_INITIALIZED && lpData != 0) {
        SendMessageW(hwnd, BFFM_SETSELECTIONW, TRUE, lpData);
    }
    return 0;
}

bool fc_browse_for_folder(HWND owner, const wchar_t *title, const wchar_t *initial_dir,
                          wchar_t *out_dir, size_t out_chars) {
    if (!out_dir || out_chars == 0) return false;
    out_dir[0] = L'\0';

    /* Try modern Vista+ IFileOpenDialog with FOS_PICKFOLDERS */
    IFileOpenDialog *pfd = NULL;
    HRESULT hr = CoCreateInstance(&CLSID_FileOpenDialog, NULL, CLSCTX_INPROC_SERVER,
                                  &IID_IFileOpenDialog, (void **)&pfd);
    if (SUCCEEDED(hr) && pfd) {
        DWORD opts = 0;
        pfd->lpVtbl->GetOptions(pfd, &opts);
        pfd->lpVtbl->SetOptions(pfd, opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
        if (title) pfd->lpVtbl->SetTitle(pfd, title);

        if (initial_dir && fc_wdir_exists(initial_dir)) {
            IShellItem *psiInit = NULL;
            if (SUCCEEDED(SHCreateItemFromParsingName(initial_dir, NULL, &IID_IShellItem, (void **)&psiInit)) && psiInit) {
                pfd->lpVtbl->SetFolder(pfd, psiInit);
                psiInit->lpVtbl->Release(psiInit);
            }
        }

        bool picked = false;
        hr = pfd->lpVtbl->Show(pfd, owner);
        if (SUCCEEDED(hr)) {
            IShellItem *psi = NULL;
            if (SUCCEEDED(pfd->lpVtbl->GetResult(pfd, &psi)) && psi) {
                PWSTR path = NULL;
                if (SUCCEEDED(psi->lpVtbl->GetDisplayName(psi, SIGDN_FILESYSPATH, &path)) && path) {
                    wcsncpy(out_dir, path, out_chars - 1);
                    out_dir[out_chars - 1] = L'\0';
                    CoTaskMemFree(path);
                    picked = true;
                }
                psi->lpVtbl->Release(psi);
            }
        }
        pfd->lpVtbl->Release(pfd);
        return picked;
    }

    /* Legacy fallback: SHBrowseForFolderW */
    BROWSEINFOW bi;
    memset(&bi, 0, sizeof(bi));
    bi.hwndOwner = owner;
    bi.lpszTitle = title ? title : L"Выберите папку FPS Chess";
    bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE | BIF_NONEWFOLDERBUTTON;
    bi.lpfn = browse_cb;
    bi.lParam = (LPARAM)((initial_dir && fc_wdir_exists(initial_dir)) ? initial_dir : NULL);

    PIDLIST_ABSOLUTE pidl = SHBrowseForFolderW(&bi);
    if (!pidl) return false;
    bool ok = SHGetPathFromIDListW(pidl, out_dir) != FALSE;
    CoTaskMemFree(pidl);
    return ok;
}
