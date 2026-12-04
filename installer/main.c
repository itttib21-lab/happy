#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <objbase.h>
#include <shellapi.h>

#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "core.h"
#include "resource.h"
#include "win_detect.h"
#include "win_net.h"

/* -------------------------------------------------------------------------
 * Remote endpoints (GitHub)
 * ------------------------------------------------------------------------- */

#define URL_UE4SS_RELEASE_API   "https://api.github.com/repos/UE4SS-RE/RE-UE4SS/releases/latest"
#define URL_UE4SS_FALLBACK_ZIP  "https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/UE4SS_v4.0.0.zip"
#define URL_MOD_RELEASE_API     "https://api.github.com/repos/itttib21-lab/happy/releases/latest"
#define URL_MOD_MAIN_ZIP        "https://codeload.github.com/itttib21-lab/happy/zip/refs/heads/main"
#define URL_MOD_BRANCH_ZIP      "https://codeload.github.com/itttib21-lab/happy/zip/refs/heads/arena/68c2d862-happy"
#define URL_REPO_PAGE           L"https://github.com/itttib21-lab/happy"
#define URL_STEAM_LAUNCH        L"steam://rungameid/2021910"

#define MAX_API_JSON_BYTES      (4U * 1024U * 1024U)
#define MAX_MOD_ZIP_BYTES       (64U * 1024U * 1024U)
#define MAX_UE4SS_ZIP_BYTES     (128U * 1024U * 1024U)

/* -------------------------------------------------------------------------
 * Modes & options
 * ------------------------------------------------------------------------- */

typedef enum {
    MOD_SRC_AUTO_GITHUB = 0,  /* Download from GitHub; fall back to embedded v1.0.0 on failure */
    MOD_SRC_GITHUB_ONLY = 1,  /* Strictly download from GitHub (or custom URL) */
    MOD_SRC_OFFLINE     = 2   /* Install embedded v1.0.0 directly without network */
} mod_source_mode_t;

typedef enum {
    TASK_INSTALL   = 1,
    TASK_UNINSTALL = 2
} task_kind_t;

typedef struct {
    task_kind_t kind;
    wchar_t game_dir[FC_WPATH_MAX];
    mod_source_mode_t source_mode;
    char custom_mod_url[FC_MAX_URL_UTF8];
    bool install_ue4ss;
    bool force_ue4ss;
    bool preserve_user_config;
    bool cli_mode;
    bool silent;
} install_options_t;

typedef struct {
    bool success;
    bool cancelled;
    bool needs_elevation;
    bool used_offline_fallback;
    wchar_t summary[512];
    wchar_t installed_mod_dir[FC_WPATH_MAX];
} task_result_t;

/* -------------------------------------------------------------------------
 * UI control IDs & custom messages
 * ------------------------------------------------------------------------- */

enum {
    IDC_EDIT_DIR        = 1001,
    IDC_BTN_BROWSE      = 1002,
    IDC_BTN_DETECT      = 1003,
    IDC_LBL_DIR_STATUS  = 1004,
    IDC_COMBO_SOURCE    = 1005,
    IDC_CHK_UE4SS       = 1006,
    IDC_CHK_FORCE_UE4SS = 1007,
    IDC_CHK_KEEP_CFG    = 1008,
    IDC_LBL_STEP        = 1009,
    IDC_PROGRESS        = 1010,
    IDC_EDIT_LOG        = 1011,
    IDC_BTN_INSTALL     = 1012,
    IDC_BTN_UNINSTALL   = 1013,
    IDC_BTN_OPEN_DIR    = 1014,
    IDC_BTN_LAUNCH      = 1015,
    IDC_BTN_CLOSE       = 1016
};

#define WM_APP_LOG       (WM_APP + 1)
#define WM_APP_STEP      (WM_APP + 2)
#define WM_APP_PROGRESS  (WM_APP + 3)  /* wParam: 0..1000, or -1 for marquee */
#define WM_APP_DONE      (WM_APP + 4)  /* lParam: task_result_t* (heap) */

typedef struct {
    HINSTANCE hinst;
    HWND hwnd;
    HWND edit_dir;
    HWND btn_browse;
    HWND btn_detect;
    HWND lbl_dir_status;
    HWND combo_source;
    HWND chk_ue4ss;
    HWND chk_force_ue4ss;
    HWND chk_keep_cfg;
    HWND lbl_step;
    HWND progress;
    HWND edit_log;
    HWND btn_install;
    HWND btn_uninstall;
    HWND btn_open_dir;
    HWND btn_launch;
    HWND btn_close;

    HFONT font_ui;
    HFONT font_ui_bold;
    HFONT font_title;
    HFONT font_subtitle;
    HFONT font_mono;
    HBRUSH brush_bg;
    COLORREF status_color;
    UINT dpi;
    bool marquee_on;

    HANDLE worker_thread;
    volatile long busy;
    volatile long cancel_flag;

    fc_game_status_t game_status;
    install_options_t initial_opts;
} app_state_t;

static app_state_t g_app;

/* -------------------------------------------------------------------------
 * Logging & progress sink (works in both GUI and CLI modes)
 * ------------------------------------------------------------------------- */

typedef struct {
    HWND hwnd;          /* NULL in CLI mode */
    bool silent;
    volatile long *cancel_flag;
    int last_progress;
    DWORD last_ui_tick;
    int base_permille;
    int span_permille;
    const char *dl_label;
} task_ctx_t;

static wchar_t *dup_utf8_to_wide(const char *s) {
    if (!s) s = "";
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    if (n <= 0) return NULL;
    wchar_t *w = (wchar_t *)malloc((size_t)n * sizeof(wchar_t));
    if (!w) return NULL;
    MultiByteToWideChar(CP_UTF8, 0, s, -1, w, n);
    return w;
}

static void cli_print_utf8(const char *line) {
    HANDLE hOut = GetStdHandle(STD_OUTPUT_HANDLE);
    if (!hOut || hOut == INVALID_HANDLE_VALUE) return;
    DWORD mode = 0;
    if (GetConsoleMode(hOut, &mode)) {
        wchar_t *w = dup_utf8_to_wide(line);
        if (w) {
            DWORD written = 0;
            WriteConsoleW(hOut, w, (DWORD)wcslen(w), &written, NULL);
            WriteConsoleW(hOut, L"\r\n", 2, &written, NULL);
            free(w);
        }
    } else {
        DWORD written = 0;
        WriteFile(hOut, line, (DWORD)strlen(line), &written, NULL);
        WriteFile(hOut, "\n", 1, &written, NULL);
    }
}

static void ctx_log(task_ctx_t *ctx, const char *fmt, ...) {
    char buf[2048];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);

    if (ctx->hwnd) {
        wchar_t *w = dup_utf8_to_wide(buf);
        if (w && !PostMessageW(ctx->hwnd, WM_APP_LOG, 0, (LPARAM)w)) {
            free(w);
        }
    } else if (!ctx->silent) {
        cli_print_utf8(buf);
    }
}

static void ctx_step(task_ctx_t *ctx, const char *text_utf8) {
    if (ctx->hwnd) {
        wchar_t *w = dup_utf8_to_wide(text_utf8);
        if (w && !PostMessageW(ctx->hwnd, WM_APP_STEP, 0, (LPARAM)w)) {
            free(w);
        }
    }
}

static void ctx_progress(task_ctx_t *ctx, int permille) {
    if (!ctx->hwnd) return;
    if (permille == ctx->last_progress) return;
    ctx->last_progress = permille;
    PostMessageW(ctx->hwnd, WM_APP_PROGRESS, (WPARAM)permille, 0);
}

static bool ctx_is_cancelled(const task_ctx_t *ctx) {
    if (!ctx || !ctx->cancel_flag) return false;
    return InterlockedCompareExchange((volatile long *)ctx->cancel_flag, 0, 0) != 0;
}

static bool on_http_progress(uint64_t downloaded, uint64_t total, void *userdata) {
    task_ctx_t *ctx = (task_ctx_t *)userdata;
    if (ctx_is_cancelled(ctx)) return false;

    DWORD now = GetTickCount();
    if (downloaded > 0 && downloaded != total && (now - ctx->last_ui_tick) < 100) {
        return true;
    }
    ctx->last_ui_tick = now;

    char d_str[64], t_str[64], step[256];
    fc_format_bytes(downloaded, d_str, sizeof(d_str));
    if (total > 0) {
        fc_format_bytes(total, t_str, sizeof(t_str));
        double frac = (double)downloaded / (double)total;
        if (frac > 1.0) frac = 1.0;
        int pct = (int)(frac * 100.0 + 0.5);
        snprintf(step, sizeof(step), "%s: %s / %s (%d%%)",
                 ctx->dl_label ? ctx->dl_label : "Загрузка", d_str, t_str, pct);
        ctx_step(ctx, step);
        ctx_progress(ctx, ctx->base_permille + (int)(frac * (double)ctx->span_permille));
    } else {
        snprintf(step, sizeof(step), "%s: %s...",
                 ctx->dl_label ? ctx->dl_label : "Загрузка", d_str);
        ctx_step(ctx, step);
        ctx_progress(ctx, -1);
    }
    return true;
}

/* -------------------------------------------------------------------------
 * Extraction callbacks for Win32 Unicode filesystem
 * ------------------------------------------------------------------------- */

typedef struct {
    wchar_t base_dir[FC_WPATH_MAX];
    task_ctx_t *ctx;
    int base_permille;
    int span_permille;
    const char *label;
    unsigned long last_win_err;
} extract_cb_data_t;

static bool win_exists_cb(const char *rel_utf8, void *userdata) {
    extract_cb_data_t *ed = (extract_cb_data_t *)userdata;
    wchar_t full[FC_WPATH_MAX];
    if (!fc_wjoin_rel_utf8(ed->base_dir, rel_utf8, full, FC_WPATH_MAX)) return false;
    return fc_wfile_exists(full);
}

static bool win_write_cb(
    const char *rel_utf8,
    const uint8_t *data,
    size_t size,
    void *userdata,
    char *err_buf,
    size_t err_cap
) {
    extract_cb_data_t *ed = (extract_cb_data_t *)userdata;
    wchar_t full[FC_WPATH_MAX];
    if (!fc_wjoin_rel_utf8(ed->base_dir, rel_utf8, full, FC_WPATH_MAX)) {
        snprintf(err_buf, err_cap, "Слишком длинный путь файла: %s", rel_utf8);
        return false;
    }
    unsigned long werr = 0;
    if (!fc_wwrite_all_file(full, data, size, &werr)) {
        ed->last_win_err = werr;
        if (werr == ERROR_ACCESS_DENIED) {
            snprintf(err_buf, err_cap, "Нет прав на запись: %s (запустите установщик от имени администратора).", rel_utf8);
        } else if (werr == ERROR_SHARING_VIOLATION || werr == ERROR_LOCK_VIOLATION) {
            snprintf(err_buf, err_cap, "Файл занят другим процессом: %s (закройте FPS Chess и повторите).", rel_utf8);
        } else {
            snprintf(err_buf, err_cap, "Не удалось записать файл %s (код Windows: %lu).", rel_utf8, werr);
        }
        return false;
    }
    return true;
}

static bool win_extract_progress_cb(size_t done, size_t total, const char *current_file, void *userdata) {
    extract_cb_data_t *ed = (extract_cb_data_t *)userdata;
    if (ctx_is_cancelled(ed->ctx)) return false;
    if (total > 0) {
        int pm = ed->base_permille + (int)(((double)done / (double)total) * (double)ed->span_permille);
        ctx_progress(ed->ctx, pm);
    }
    DWORD now = GetTickCount();
    if (done == total || (now - ed->ctx->last_ui_tick) >= 80) {
        ed->ctx->last_ui_tick = now;
        char step[256];
        snprintf(step, sizeof(step), "%s (%zu/%zu): %s",
                 ed->label ? ed->label : "Распаковка", done, total, current_file ? current_file : "");
        ctx_step(ed->ctx, step);
    }
    return true;
}

/* -------------------------------------------------------------------------
 * Embedded RCDATA mod ZIP loader
 * ------------------------------------------------------------------------- */

static bool load_embedded_mod_zip(const uint8_t **out_ptr, size_t *out_size) {
    HMODULE hmod = GetModuleHandleW(NULL);
    HRSRC hrsrc = FindResourceW(hmod, MAKEINTRESOURCEW(IDR_EMBEDDED_MOD), RT_RCDATA);
    if (!hrsrc) return false;
    DWORD sz = SizeofResource(hmod, hrsrc);
    if (sz < 22) return false;
    HGLOBAL hglob = LoadResource(hmod, hrsrc);
    if (!hglob) return false;
    const void *ptr = LockResource(hglob);
    if (!ptr) return false;
    *out_ptr = (const uint8_t *)ptr;
    *out_size = (size_t)sz;
    return true;
}

/* -------------------------------------------------------------------------
 * mods.txt & mods.json disk updater
 * ------------------------------------------------------------------------- */

static void update_ue4ss_mod_lists(const wchar_t *mods_dir, bool enable, task_ctx_t *ctx,
                                   unsigned long *out_err) {
    wchar_t path[FC_WPATH_MAX];
    char path_u8[FC_MAX_PATH_UTF8];
    uint8_t *raw = NULL;
    size_t raw_sz = 0;

    /* 1. mods.txt */
    _snwprintf(path, FC_WPATH_MAX, L"%ls\\mods.txt", mods_dir);
    if (fc_wread_all_file(path, &raw, &raw_sz)) {
        char *updated = fc_update_mods_txt((const char *)raw, FC_MOD_NAME, enable);
        free(raw);
        if (updated) {
            unsigned long werr = 0;
            if (fc_wwrite_all_file(path, (const uint8_t *)updated, strlen(updated), &werr)) {
                fc_wide_to_utf8(path, path_u8, sizeof(path_u8));
                ctx_log(ctx, "[OK] Обновлён файл: %s", path_u8);
            } else {
                if (out_err && *out_err == 0) *out_err = werr;
                ctx_log(ctx, "[!] Не удалось обновить mods.txt (код %lu).", werr);
            }
            free(updated);
        }
    }

    /* 2. mods.json (used in RE-UE4SS v3.x / v4.x when present) */
    _snwprintf(path, FC_WPATH_MAX, L"%ls\\mods.json", mods_dir);
    raw = NULL;
    raw_sz = 0;
    if (fc_wread_all_file(path, &raw, &raw_sz)) {
        char *updated = fc_update_mods_json((const char *)raw, FC_MOD_NAME, enable);
        free(raw);
        if (updated) {
            unsigned long werr = 0;
            if (fc_wwrite_all_file(path, (const uint8_t *)updated, strlen(updated), &werr)) {
                fc_wide_to_utf8(path, path_u8, sizeof(path_u8));
                ctx_log(ctx, "[OK] Обновлён файл: %s", path_u8);
            } else {
                if (out_err && *out_err == 0) *out_err = werr;
                ctx_log(ctx, "[!] Не удалось обновить mods.json (код %lu).", werr);
            }
            free(updated);
        } else {
            ctx_log(ctx, "[i] mods.json имеет нестандартный формат — мод всё равно активирован через enabled.txt.");
        }
    }
}

/* -------------------------------------------------------------------------
 * Core install / uninstall workflow (runs on worker thread or CLI main)
 * ------------------------------------------------------------------------- */

static bool try_download_mod_zip(
    const install_options_t *opts,
    task_ctx_t *ctx,
    fc_http_response_t *out_zip,
    char *out_source_label,
    size_t label_cap,
    char *err_buf,
    size_t err_cap
) {
    char tmp_err[512] = {0};

    /* Custom explicit URL (--mod-url) */
    if (opts->custom_mod_url[0] != '\0') {
        ctx_log(ctx, "[*] Скачивание мода по адресу: %s", opts->custom_mod_url);
        ctx->dl_label = "Загрузка FPSChess4P";
        if (!fc_http_get(opts->custom_mod_url, "application/zip, */*", MAX_MOD_ZIP_BYTES,
                         on_http_progress, ctx, ctx->cancel_flag, out_zip, err_buf, err_cap)) {
            return false;
        }
        if (!fc_zip_contains_mod(out_zip->data, out_zip->size)) {
            fc_http_response_free(out_zip);
            snprintf(err_buf, err_cap, "Скачанный архив не содержит Mods/FPSChess4P/Scripts/main.lua.");
            return false;
        }
        snprintf(out_source_label, label_cap, "%s", opts->custom_mod_url);
        return true;
    }

    /* 1. Try latest GitHub Release zip if one was published */
    ctx_step(ctx, "Проверка релизов FPSChess4P на GitHub...");
    ctx_log(ctx, "[*] Проверка последнего релиза: %s", URL_MOD_RELEASE_API);
    fc_http_response_t api_resp = {0};
    if (fc_http_get(URL_MOD_RELEASE_API, "application/vnd.github+json", MAX_API_JSON_BYTES,
                    NULL, NULL, ctx->cancel_flag, &api_resp, tmp_err, sizeof(tmp_err))) {
        fc_release_asset_t rel;
        if (fc_find_mod_release_asset((const char *)api_resp.data, &rel)) {
            ctx_log(ctx, "[*] Найден релиз %s (%s). Скачиваю...",
                    rel.tag[0] ? rel.tag : "latest", rel.asset_name);
            ctx->dl_label = "Загрузка FPSChess4P";
            if (fc_http_get(rel.download_url, "application/octet-stream, */*", MAX_MOD_ZIP_BYTES,
                            on_http_progress, ctx, ctx->cancel_flag, out_zip, tmp_err, sizeof(tmp_err))) {
                if (fc_zip_contains_mod(out_zip->data, out_zip->size)) {
                    snprintf(out_source_label, label_cap, "GitHub Release %s (%s)",
                             rel.tag[0] ? rel.tag : "latest", rel.asset_name);
                    fc_http_response_free(&api_resp);
                    return true;
                }
                fc_http_response_free(out_zip);
                ctx_log(ctx, "[i] В релизном архиве нет Scripts/main.lua, пробую ветку репозитория...");
            } else {
                ctx_log(ctx, "[i] Не удалось скачать релиз: %s", tmp_err);
            }
        }
        fc_http_response_free(&api_resp);
    } else if (ctx_is_cancelled(ctx)) {
        snprintf(err_buf, err_cap, "Загрузка отменена пользователем.");
        return false;
    } else {
        ctx_log(ctx, "[i] Опубликованных релизов нет (%s), проверяю ветки GitHub...", tmp_err);
    }

    /* 2. Try GitHub repository branch ZIP archives (main, then feature branch) */
    static const struct {
        const char *name;
        const char *url;
    } branches[] = {
        { "main", URL_MOD_MAIN_ZIP },
        { "arena/68c2d862-happy", URL_MOD_BRANCH_ZIP }
    };

    for (size_t i = 0; i < sizeof(branches) / sizeof(branches[0]); i++) {
        if (ctx_is_cancelled(ctx)) {
            snprintf(err_buf, err_cap, "Загрузка отменена пользователем.");
            return false;
        }
        ctx_log(ctx, "[*] Скачивание ветки '%s': %s", branches[i].name, branches[i].url);
        ctx->dl_label = "Загрузка FPSChess4P (GitHub)";
        tmp_err[0] = '\0';
        if (fc_http_get(branches[i].url, "application/zip, */*", MAX_MOD_ZIP_BYTES,
                        on_http_progress, ctx, ctx->cancel_flag, out_zip, tmp_err, sizeof(tmp_err))) {
            char sz_str[64];
            fc_format_bytes(out_zip->size, sz_str, sizeof(sz_str));
            if (fc_zip_contains_mod(out_zip->data, out_zip->size)) {
                ctx_log(ctx, "[OK] Загружен архив ветки '%s' (%s).", branches[i].name, sz_str);
                snprintf(out_source_label, label_cap, "GitHub (ветка %s)", branches[i].name);
                return true;
            }
            ctx_log(ctx, "[i] Ветка '%s' скачана (%s), но Mods/FPSChess4P там ещё нет.",
                    branches[i].name, sz_str);
            fc_http_response_free(out_zip);
            snprintf(tmp_err, sizeof(tmp_err), "В ветке %s отсутствует Mods/FPSChess4P.", branches[i].name);
        } else {
            ctx_log(ctx, "[i] Ветка '%s' недоступна: %s", branches[i].name, tmp_err);
        }
    }

    snprintf(err_buf, err_cap, "%s",
             tmp_err[0] ? tmp_err : "Не удалось скачать мод с GitHub.");
    return false;
}

static void run_install_task(const install_options_t *opts, task_ctx_t *ctx, task_result_t *res) {
    memset(res, 0, sizeof(*res));

    fc_game_status_t st;
    fc_inspect_game_dir(opts->game_dir, &st);
    if (!st.valid_game) {
        ctx_log(ctx, "[ОШИБКА] В указанной папке не найден FPSChess\\Binaries\\Win64\\FPSChess-Win64-Shipping.exe.");
        wcscpy(res->summary, L"Не найдена игра FPS Chess в указанной папке.");
        return;
    }

    char game_u8[FC_MAX_PATH_UTF8], win64_u8[FC_MAX_PATH_UTF8];
    fc_wide_to_utf8(st.game_dir, game_u8, sizeof(game_u8));
    fc_wide_to_utf8(st.win64_dir, win64_u8, sizeof(win64_u8));
    ctx_log(ctx, "==================================================");
    ctx_log(ctx, "Установка FPSChess4P v%s (установщик v%s)", MOD_VERSION_STR, APP_VERSION_STR);
    ctx_log(ctx, "Папка игры: %s", game_u8);
    ctx_log(ctx, "Win64:      %s", win64_u8);

    /* Quick write permission check in Win64 before downloading big archives */
    wchar_t probe_file[FC_WPATH_MAX];
    _snwprintf(probe_file, FC_WPATH_MAX, L"%ls\\.fpschess4p_write_test.tmp", st.win64_dir);
    unsigned long probe_err = 0;
    const uint8_t ping = '1';
    if (!fc_wwrite_all_file(probe_file, &ping, 1, &probe_err)) {
        if (probe_err == ERROR_ACCESS_DENIED) {
            res->needs_elevation = true;
            ctx_log(ctx, "[ОШИБКА] Нет прав на запись в папку игры (требуются права администратора).");
            wcscpy(res->summary, L"Нет прав на запись в папку игры. Запустите установщик от имени администратора.");
        } else {
            ctx_log(ctx, "[ОШИБКА] Не удалось проверить запись в папку игры (код Windows: %lu).", probe_err);
            _snwprintf(res->summary, 512, L"Ошибка доступа к папке игры (код Windows: %lu).", probe_err);
        }
        return;
    }
    DeleteFileW(probe_file);

    /* ------------------------------------------------------------------
     * Step 1: Backup existing user_config.lua (check both v4 and v3 paths)
     * ------------------------------------------------------------------ */
    uint8_t *saved_user_cfg = NULL;
    size_t saved_user_cfg_sz = 0;
    if (opts->preserve_user_config) {
        wchar_t cfg_paths[2][FC_WPATH_MAX];
        _snwprintf(cfg_paths[0], FC_WPATH_MAX, L"%ls\\ue4ss\\Mods\\FPSChess4P\\user_config.lua", st.win64_dir);
        _snwprintf(cfg_paths[1], FC_WPATH_MAX, L"%ls\\Mods\\FPSChess4P\\user_config.lua", st.win64_dir);
        for (int i = 0; i < 2; i++) {
            if (fc_wread_all_file(cfg_paths[i], &saved_user_cfg, &saved_user_cfg_sz)) {
                ctx_log(ctx, "[OK] Создана резервная копия user_config.lua (%zu байт).", saved_user_cfg_sz);
                break;
            }
        }
    }

    /* ------------------------------------------------------------------
     * Step 2: Download & install RE-UE4SS if missing (or forced)
     * ------------------------------------------------------------------ */
    bool need_ue4ss = opts->force_ue4ss || (st.ue4ss_layout == FC_UE4SS_NONE) || (!st.has_proxy_dll);
    if (need_ue4ss && opts->install_ue4ss && opts->source_mode != MOD_SRC_OFFLINE) {
        if (st.ue4ss_layout != FC_UE4SS_NONE && !st.has_proxy_dll && !opts->force_ue4ss) {
            ctx_log(ctx, "[!] Обнаружен UE4SS.dll, но отсутствует прокси dwmapi.dll — переустанавливаю RE-UE4SS...");
        } else if (opts->force_ue4ss) {
            ctx_log(ctx, "[*] Принудительное обновление RE-UE4SS...");
        } else {
            ctx_log(ctx, "[*] RE-UE4SS не найден. Определяю последний стабильный релиз...");
        }

        ctx_step(ctx, "Поиск последнего релиза RE-UE4SS на GitHub...");
        ctx_progress(ctx, 30);

        char ue_url[FC_MAX_URL_UTF8];
        char ue_tag[FC_MAX_TAG_UTF8] = "v4.0.0";
        char ue_name[256] = "UE4SS_v4.0.0.zip";
        snprintf(ue_url, sizeof(ue_url), "%s", URL_UE4SS_FALLBACK_ZIP);

        fc_http_response_t api_resp = {0};
        char err[512] = {0};
        if (fc_http_get(URL_UE4SS_RELEASE_API, "application/vnd.github+json", MAX_API_JSON_BYTES,
                        NULL, NULL, ctx->cancel_flag, &api_resp, err, sizeof(err))) {
            fc_release_asset_t rel;
            if (fc_find_ue4ss_release_asset((const char *)api_resp.data, &rel)) {
                snprintf(ue_url, sizeof(ue_url), "%s", rel.download_url);
                snprintf(ue_tag, sizeof(ue_tag), "%s", rel.tag[0] ? rel.tag : "latest");
                snprintf(ue_name, sizeof(ue_name), "%s", rel.asset_name);
                char sz_str[64];
                fc_format_bytes(rel.size_bytes, sz_str, sizeof(sz_str));
                ctx_log(ctx, "[OK] Найден RE-UE4SS %s (%s, %s).", ue_tag, ue_name, sz_str);
            } else {
                ctx_log(ctx, "[i] Не удалось выбрать ассет из GitHub API — использую RE-UE4SS v4.0.0.");
            }
            fc_http_response_free(&api_resp);
        } else if (ctx_is_cancelled(ctx)) {
            free(saved_user_cfg);
            res->cancelled = true;
            wcscpy(res->summary, L"Установка отменена пользователем.");
            return;
        } else {
            ctx_log(ctx, "[i] GitHub API недоступен (%s) — качаю напрямую RE-UE4SS v4.0.0.", err);
        }

        ctx->base_permille = 50;
        ctx->span_permille = 450;
        ctx->dl_label = "Загрузка RE-UE4SS";
        ctx_log(ctx, "[*] Скачивание: %s", ue_url);

        fc_http_response_t ue_zip = {0};
        err[0] = '\0';
        if (!fc_http_get(ue_url, "application/octet-stream, */*", MAX_UE4SS_ZIP_BYTES,
                         on_http_progress, ctx, ctx->cancel_flag, &ue_zip, err, sizeof(err))) {
            free(saved_user_cfg);
            if (ctx_is_cancelled(ctx)) {
                res->cancelled = true;
                ctx_log(ctx, "[!] Установка отменена.");
                wcscpy(res->summary, L"Установка отменена пользователем.");
            } else {
                ctx_log(ctx, "[ОШИБКА] Не удалось скачать RE-UE4SS: %s", err);
                ctx_log(ctx, "[i] Совет: можно скачать вручную с https://github.com/UE4SS-RE/RE-UE4SS/releases");
                ctx_log(ctx, "    и запустить установку снова, сняв галочку скачивания RE-UE4SS.");
                wchar_t werr[384];
                fc_utf8_to_wide(err, werr, 384);
                _snwprintf(res->summary, 512, L"Не удалось скачать RE-UE4SS: %ls", werr);
            }
            return;
        }

        char got_sz[64];
        fc_format_bytes(ue_zip.size, got_sz, sizeof(got_sz));
        ctx_log(ctx, "[OK] RE-UE4SS %s загружен (%s). Распаковываю в Win64...", ue_tag, got_sz);

        extract_cb_data_t ed;
        memset(&ed, 0, sizeof(ed));
        wcsncpy(ed.base_dir, st.win64_dir, FC_WPATH_MAX - 1);
        ed.ctx = ctx;
        ed.base_permille = 500;
        ed.span_permille = 150;
        ed.label = "Распаковка RE-UE4SS";

        fc_extract_stats_t ustats;
        err[0] = '\0';
        bool extracted = fc_extract_ue4ss_from_zip(
            ue_zip.data, ue_zip.size,
            true, /* preserve existing UE4SS-settings.ini / mods.txt / mods.json */
            win_exists_cb, win_write_cb, win_extract_progress_cb, &ed,
            &ustats, err, sizeof(err)
        );
        fc_http_response_free(&ue_zip);

        if (!extracted) {
            free(saved_user_cfg);
            if (ctx_is_cancelled(ctx)) {
                res->cancelled = true;
                wcscpy(res->summary, L"Установка отменена пользователем.");
            } else {
                if (ed.last_win_err == ERROR_ACCESS_DENIED) res->needs_elevation = true;
                ctx_log(ctx, "[ОШИБКА] %s", err);
                fc_utf8_to_wide(err, res->summary, 512);
            }
            return;
        }

        ctx_log(ctx, "[OK] RE-UE4SS установлен: %zu файлов распаковано (%zu конфигов сохранено, схема: %s).",
                ustats.files_extracted, ustats.files_skipped,
                ustats.detected_ue4ss_layout == FC_UE4SS_V4_SUBDIR ? "v4 ue4ss\\" : "v3 Win64\\");

        /* Re-inspect game folder so st.mods_dir matches the installed UE4SS layout */
        wchar_t saved_game_dir[FC_WPATH_MAX];
        wcsncpy(saved_game_dir, st.game_dir, FC_WPATH_MAX - 1);
        saved_game_dir[FC_WPATH_MAX - 1] = L'\0';
        fc_inspect_game_dir(saved_game_dir, &st);
        if (!st.valid_game || st.mods_dir[0] == L'\0') {
            free(saved_user_cfg);
            ctx_log(ctx, "[ОШИБКА] Не удалось повторно определить папку Mods после установки RE-UE4SS.");
            wcscpy(res->summary, L"Не удалось определить папку Mods после установки RE-UE4SS.");
            return;
        }
        char mods_u8[FC_MAX_PATH_UTF8];
        fc_wide_to_utf8(st.mods_dir, mods_u8, sizeof(mods_u8));
        ctx_log(ctx, "[OK] Целевая папка модов: %s", mods_u8);
    } else if (st.ue4ss_layout == FC_UE4SS_NONE) {
        ctx_log(ctx, "[!] ВНИМАНИЕ: RE-UE4SS не установлен и его загрузка отключена.");
        ctx_log(ctx, "    Для работы мода скачайте RE-UE4SS с https://github.com/UE4SS-RE/RE-UE4SS/releases");
    } else {
        ctx_log(ctx, "[OK] RE-UE4SS уже установлен (%s) — пропуск загрузки.",
                st.ue4ss_layout == FC_UE4SS_V4_SUBDIR ? "ue4ss\\ (v4)" : "Win64\\ (v3)");
    }

    if (ctx_is_cancelled(ctx)) {
        free(saved_user_cfg);
        res->cancelled = true;
        wcscpy(res->summary, L"Установка отменена пользователем.");
        return;
    }

    /* ------------------------------------------------------------------
     * Step 3: Obtain FPSChess4P mod ZIP (GitHub download or embedded)
     * ------------------------------------------------------------------ */
    fc_http_response_t downloaded_mod = {0};
    const uint8_t *mod_zip_ptr = NULL;
    size_t mod_zip_sz = 0;
    char source_label[512] = {0};

    ctx->base_permille = 650;
    ctx->span_permille = 200;

    if (opts->source_mode == MOD_SRC_OFFLINE) {
        ctx_step(ctx, "Чтение встроенного архива FPSChess4P...");
        if (!load_embedded_mod_zip(&mod_zip_ptr, &mod_zip_sz)) {
            free(saved_user_cfg);
            ctx_log(ctx, "[ОШИБКА] Встроенный архив мода не найден в ресурсах .exe.");
            wcscpy(res->summary, L"Внутренняя ошибка: встроенный архив мода отсутствует.");
            return;
        }
        snprintf(source_label, sizeof(source_label), "встроенная копия v%s (офлайн)", MOD_VERSION_STR);
        ctx_log(ctx, "[OK] Используется %s (%zu байт).", source_label, mod_zip_sz);
    } else {
        char dl_err[512] = {0};
        if (try_download_mod_zip(opts, ctx, &downloaded_mod, source_label, sizeof(source_label),
                                 dl_err, sizeof(dl_err))) {
            mod_zip_ptr = downloaded_mod.data;
            mod_zip_sz = downloaded_mod.size;
        } else if (ctx_is_cancelled(ctx)) {
            free(saved_user_cfg);
            res->cancelled = true;
            wcscpy(res->summary, L"Установка отменена пользователем.");
            return;
        } else if (opts->source_mode == MOD_SRC_AUTO_GITHUB &&
                   opts->custom_mod_url[0] == '\0' &&
                   load_embedded_mod_zip(&mod_zip_ptr, &mod_zip_sz)) {
            res->used_offline_fallback = true;
            snprintf(source_label, sizeof(source_label), "встроенная копия v%s (резерв)", MOD_VERSION_STR);
            ctx_log(ctx, "[!] Онлайн-загрузка с GitHub не удалась (%s).", dl_err);
            ctx_log(ctx, "[*] Переключаюсь на встроенную копию FPSChess4P v%s внутри установщика...", MOD_VERSION_STR);
        } else {
            free(saved_user_cfg);
            ctx_log(ctx, "[ОШИБКА] Не удалось скачать мод: %s", dl_err);
            wchar_t werr[384];
            fc_utf8_to_wide(dl_err, werr, 384);
            _snwprintf(res->summary, 512, L"Не удалось скачать мод: %ls", werr);
            return;
        }
    }

    /* ------------------------------------------------------------------
     * Step 4: Clean previous mod folder & extract FPSChess4P
     * ------------------------------------------------------------------ */
    ctx_step(ctx, "Подготовка папки Mods\\FPSChess4P...");
    ctx_progress(ctx, 860);

    unsigned long fs_err = 0;
    if (!fc_wmkdir_recursive(st.mods_dir, &fs_err)) {
        fc_http_response_free(&downloaded_mod);
        free(saved_user_cfg);
        if (fs_err == ERROR_ACCESS_DENIED) res->needs_elevation = true;
        char mods_u8[FC_MAX_PATH_UTF8];
        fc_wide_to_utf8(st.mods_dir, mods_u8, sizeof(mods_u8));
        if (fs_err == ERROR_ALREADY_EXISTS && fc_wfile_exists(st.mods_dir)) {
            ctx_log(ctx, "[ОШИБКА] По пути %s находится файл вместо папки (код %lu).", mods_u8, fs_err);
            _snwprintf(res->summary, 512,
                       L"Не удалось создать папку Mods (%ls): существует одноимённый файл (код %lu).",
                       st.mods_dir, fs_err);
        } else {
            ctx_log(ctx, "[ОШИБКА] Не удалось создать папку Mods: %s (код Windows: %lu).", mods_u8, fs_err);
            _snwprintf(res->summary, 512,
                       L"Не удалось создать папку Mods:\n%ls\n(код Windows: %lu).",
                       st.mods_dir, fs_err);
        }
        res->summary[511] = L'\0';
        return;
    }

    if (fc_wdir_exists(st.target_mod_dir)) {
        if (!fc_wremove_recursive(st.target_mod_dir, &fs_err)) {
            fc_http_response_free(&downloaded_mod);
            free(saved_user_cfg);
            if (fs_err == ERROR_ACCESS_DENIED) res->needs_elevation = true;
            ctx_log(ctx, "[ОШИБКА] Не удалось очистить старую версию мода (код %lu). Закройте игру!", fs_err);
            wcscpy(res->summary, L"Не удалось заменить файлы мода. Убедитесь, что FPS Chess закрыта.");
            return;
        }
    }

    extract_cb_data_t med;
    memset(&med, 0, sizeof(med));
    wcsncpy(med.base_dir, st.target_mod_dir, FC_WPATH_MAX - 1);
    med.ctx = ctx;
    med.base_permille = 860;
    med.span_permille = 100;
    med.label = "Распаковка FPSChess4P";

    fc_extract_stats_t mstats;
    char ex_err[512] = {0};
    bool ok_mod = fc_extract_mod_from_zip(
        mod_zip_ptr, mod_zip_sz,
        opts->preserve_user_config,
        win_write_cb, win_extract_progress_cb, &med,
        &mstats, ex_err, sizeof(ex_err)
    );
    fc_http_response_free(&downloaded_mod);

    if (!ok_mod) {
        free(saved_user_cfg);
        if (ctx_is_cancelled(ctx)) {
            res->cancelled = true;
            wcscpy(res->summary, L"Установка отменена пользователем.");
        } else {
            if (med.last_win_err == ERROR_ACCESS_DENIED) res->needs_elevation = true;
            ctx_log(ctx, "[ОШИБКА] %s", ex_err);
            fc_utf8_to_wide(ex_err, res->summary, 512);
        }
        return;
    }

    /* Guarantee enabled.txt exists so UE4SS enables the mod even without mods.txt */
    wchar_t enabled_path[FC_WPATH_MAX];
    _snwprintf(enabled_path, FC_WPATH_MAX, L"%ls\\enabled.txt", st.target_mod_dir);
    if (!fc_wfile_exists(enabled_path)) {
        const uint8_t empty = 0;
        fc_wwrite_all_file(enabled_path, &empty, 0, NULL);
    }

    /* Restore backed-up user_config.lua if any */
    if (saved_user_cfg) {
        wchar_t dst_cfg[FC_WPATH_MAX];
        _snwprintf(dst_cfg, FC_WPATH_MAX, L"%ls\\user_config.lua", st.target_mod_dir);
        unsigned long cerr = 0;
        if (fc_wwrite_all_file(dst_cfg, saved_user_cfg, saved_user_cfg_sz, &cerr)) {
            ctx_log(ctx, "[OK] Восстановлен пользовательский user_config.lua.");
        } else {
            ctx_log(ctx, "[!] Не удалось восстановить user_config.lua (код %lu).", cerr);
        }
        free(saved_user_cfg);
        saved_user_cfg = NULL;
    }

    /* Update mods.txt & mods.json */
    ctx_step(ctx, "Регистрация мода в mods.txt / mods.json...");
    ctx_progress(ctx, 975);
    unsigned long list_err = 0;
    update_ue4ss_mod_lists(st.mods_dir, true, ctx, &list_err);

    char target_u8[FC_MAX_PATH_UTF8], bytes_u8[64];
    fc_wide_to_utf8(st.target_mod_dir, target_u8, sizeof(target_u8));
    fc_format_bytes(mstats.bytes_written, bytes_u8, sizeof(bytes_u8));

    ctx_progress(ctx, 1000);
    ctx_step(ctx, "Готово! Мод FPSChess4P успешно установлен.");
    ctx_log(ctx, "[OK] Распаковано %zu файлов (%s) из источника: %s",
            mstats.files_extracted, bytes_u8, source_label);
    ctx_log(ctx, "[OK] Папка мода: %s", target_u8);

    /* Sanity check: verify proxy DLL is still present (Defender/AV occasionally quarantines dwmapi.dll) */
    bool missing_proxy = false;
    if (st.ue4ss_layout != FC_UE4SS_NONE) {
        wchar_t dwmapi_path[FC_WPATH_MAX];
        wchar_t xinput_path[FC_WPATH_MAX];
        _snwprintf(dwmapi_path, FC_WPATH_MAX, L"%ls\\dwmapi.dll", st.win64_dir);
        _snwprintf(xinput_path, FC_WPATH_MAX, L"%ls\\xinput1_3.dll", st.win64_dir);
        bool has_dwm = fc_wfile_exists(dwmapi_path);
        bool has_xin = fc_wfile_exists(xinput_path);
        if (!has_dwm && !has_xin) {
            missing_proxy = true;
            ctx_log(ctx, "[!] ВНИМАНИЕ: В папке Win64 отсутствует dwmapi.dll (и xinput1_3.dll)!");
            ctx_log(ctx, "    Без proxy DLL загрузчик RE-UE4SS не запустится. Проверьте карантин Windows Defender / антивируса.");
        } else {
            ctx_log(ctx, "[OK] Proxy DLL на месте: %s", has_dwm ? "dwmapi.dll" : "xinput1_3.dll");
        }
        char win64_u8[FC_MAX_PATH_UTF8];
        fc_wide_to_utf8(st.win64_dir, win64_u8, sizeof(win64_u8));
        ctx_log(ctx, "[i] Лог UE4SS после запуска: %s%s\\UE4SS.log",
                win64_u8, st.ue4ss_layout == FC_UE4SS_V4_SUBDIR ? "\\ue4ss" : "");
        ctx_log(ctx, "[i] Лог мода после запуска:  %s\\boot.log", target_u8);
    }

    ctx_log(ctx, "");
    ctx_log(ctx, "Управление в игре:");
    ctx_log(ctx, "  Insert / F8 — меню настроек мода (FFA / 2v2, бои, слоты, боты)");
    ctx_log(ctx, "  F9          — пересоздать доску 14x14 (4 игрока)");
    ctx_log(ctx, "  M           — мини-карта 14x14");
    ctx_log(ctx, "  Tab         — переключить камеру наблюдателя в 1v1 дуэли");
    ctx_log(ctx, "  F6          — сдаться текущим игроком");
    ctx_log(ctx, "  F7          — быстрый авто-исход активного FPS-боя (хост/hot-seat)");
    ctx_log(ctx, "  F10         — сохранить дамп диагностики (diagnostic_dump.txt)");
    ctx_log(ctx, "==================================================");

    res->success = true;
    wcsncpy(res->installed_mod_dir, st.target_mod_dir, FC_WPATH_MAX - 1);
    if (st.ue4ss_layout == FC_UE4SS_NONE) {
        wcscpy(res->summary, L"Мод FPSChess4P установлен, но RE-UE4SS не обнаружен — установите его отдельно или повторите с включённой галочкой RE-UE4SS.");
    } else if (missing_proxy) {
        wcscpy(res->summary, L"Мод установлен, но в Win64 нет dwmapi.dll (возможно, удалён антивирусом). Добавьте папку игры в исключения и повторите установку с переустановкой RE-UE4SS.");
    } else if (res->used_offline_fallback) {
        _snwprintf(res->summary, 512,
                   L"Мод FPSChess4P v%ls установлен из встроенного резерва (GitHub был недоступен). Можно запускать игру!",
                   MOD_VERSION_WSTR);
    } else {
        wcscpy(res->summary, L"Мод FPSChess4P успешно установлен! Нажмите «Запустить игру» и откройте меню по Insert или F8.");
    }
}

static void run_uninstall_task(const install_options_t *opts, task_ctx_t *ctx, task_result_t *res) {
    memset(res, 0, sizeof(*res));

    fc_game_status_t st;
    fc_inspect_game_dir(opts->game_dir, &st);
    if (!st.valid_game) {
        ctx_log(ctx, "[ОШИБКА] Папка FPS Chess не найдена.");
        wcscpy(res->summary, L"Не найдена игра FPS Chess в указанной папке.");
        return;
    }

    ctx_log(ctx, "==================================================");
    ctx_log(ctx, "Удаление мода FPSChess4P...");
    ctx_step(ctx, "Удаление файлов FPSChess4P...");
    ctx_progress(ctx, 300);

    wchar_t mods_dirs[2][FC_WPATH_MAX];
    _snwprintf(mods_dirs[0], FC_WPATH_MAX, L"%ls\\ue4ss\\Mods", st.win64_dir);
    _snwprintf(mods_dirs[1], FC_WPATH_MAX, L"%ls\\Mods", st.win64_dir);

    bool removed_any = false;
    for (int i = 0; i < 2; i++) {
        wchar_t mod_dir[FC_WPATH_MAX];
        _snwprintf(mod_dir, FC_WPATH_MAX, L"%ls\\FPSChess4P", mods_dirs[i]);
        if (fc_wdir_exists(mod_dir)) {
            unsigned long err = 0;
            if (!fc_wremove_recursive(mod_dir, &err)) {
                if (err == ERROR_ACCESS_DENIED) res->needs_elevation = true;
                ctx_log(ctx, "[ОШИБКА] Не удалось удалить папку мода (код %lu). Закройте FPS Chess.", err);
                wcscpy(res->summary, L"Не удалось удалить папку мода. Проверьте права доступа и закройте игру.");
                return;
            }
            char u8[FC_MAX_PATH_UTF8];
            fc_wide_to_utf8(mod_dir, u8, sizeof(u8));
            ctx_log(ctx, "[OK] Удалена папка: %s", u8);
            removed_any = true;
        }
        if (fc_wdir_exists(mods_dirs[i])) {
            update_ue4ss_mod_lists(mods_dirs[i], false, ctx, NULL);
        }
    }

    ctx_progress(ctx, 1000);
    ctx_step(ctx, removed_any ? "Мод FPSChess4P удалён." : "Файлы мода не найдены.");
    ctx_log(ctx, removed_any
                     ? "[OK] Удаление завершено. RE-UE4SS оставлен нетронутым."
                     : "[i] Папка FPSChess4P уже отсутствует.");
    ctx_log(ctx, "==================================================");

    res->success = true;
    wcscpy(res->summary, removed_any
                             ? L"Мод FPSChess4P успешно удалён (RE-UE4SS сохранён)."
                             : L"Мод FPSChess4P не был установлен в этой папке.");
}

/* -------------------------------------------------------------------------
 * Worker thread wrapper
 * ------------------------------------------------------------------------- */

typedef struct {
    install_options_t opts;
    HWND hwnd;
} worker_args_t;

static DWORD WINAPI worker_thread_proc(LPVOID param) {
    worker_args_t *wa = (worker_args_t *)param;
    task_result_t *res = (task_result_t *)calloc(1, sizeof(task_result_t));
    if (res) {
        task_ctx_t ctx;
        memset(&ctx, 0, sizeof(ctx));
        ctx.hwnd = wa->hwnd;
        ctx.cancel_flag = &g_app.cancel_flag;
        ctx.last_progress = -999;

        if (wa->opts.kind == TASK_UNINSTALL) {
            run_uninstall_task(&wa->opts, &ctx, res);
        } else {
            run_install_task(&wa->opts, &ctx, res);
        }
        PostMessageW(wa->hwnd, WM_APP_DONE, 0, (LPARAM)res);
    }
    free(wa);
    return 0;
}

/* -------------------------------------------------------------------------
 * GUI helpers
 * ------------------------------------------------------------------------- */

static int S(int px) {
    return MulDiv(px, (int)(g_app.dpi ? g_app.dpi : 96), 96);
}

static UINT query_system_dpi(HWND hwnd) {
    typedef UINT (WINAPI *GetDpiForWindow_t)(HWND);
    HMODULE u32 = GetModuleHandleW(L"user32.dll");
    if (u32 && hwnd) {
        GetDpiForWindow_t fn = (GetDpiForWindow_t)(void *)GetProcAddress(u32, "GetDpiForWindow");
        if (fn) {
            UINT d = fn(hwnd);
            if (d >= 72 && d <= 384) return d;
        }
    }
    HDC hdc = GetDC(hwnd);
    UINT d = hdc ? (UINT)GetDeviceCaps(hdc, LOGPIXELSY) : 96;
    if (hdc) ReleaseDC(hwnd, hdc);
    return d ? d : 96;
}

static void append_log_wide(const wchar_t *line) {
    if (!g_app.edit_log || !line) return;
    int len = GetWindowTextLengthW(g_app.edit_log);
    if (len > 48000) {
        SendMessageW(g_app.edit_log, EM_SETSEL, 0, 16000);
        SendMessageW(g_app.edit_log, EM_REPLACESEL, FALSE, (LPARAM)L"");
        len = GetWindowTextLengthW(g_app.edit_log);
    }
    SendMessageW(g_app.edit_log, EM_SETSEL, (WPARAM)len, (LPARAM)len);
    size_t l = wcslen(line);
    wchar_t *tmp = (wchar_t *)malloc((l + 3) * sizeof(wchar_t));
    if (!tmp) return;
    memcpy(tmp, line, l * sizeof(wchar_t));
    tmp[l] = L'\r';
    tmp[l + 1] = L'\n';
    tmp[l + 2] = L'\0';
    SendMessageW(g_app.edit_log, EM_REPLACESEL, FALSE, (LPARAM)tmp);
    SendMessageW(g_app.edit_log, EM_SCROLLCARET, 0, 0);
    free(tmp);
}

static void append_log_utf8(const char *s) {
    wchar_t *w = dup_utf8_to_wide(s);
    if (w) {
        append_log_wide(w);
        free(w);
    }
}

static void set_progress_bar(int permille) {
    if (!g_app.progress) return;
    if (permille < 0) {
        if (!g_app.marquee_on) {
            LONG_PTR style = GetWindowLongPtrW(g_app.progress, GWL_STYLE);
            SetWindowLongPtrW(g_app.progress, GWL_STYLE, style | PBS_MARQUEE);
            SendMessageW(g_app.progress, PBM_SETMARQUEE, TRUE, 35);
            g_app.marquee_on = true;
        }
    } else {
        if (g_app.marquee_on) {
            SendMessageW(g_app.progress, PBM_SETMARQUEE, FALSE, 0);
            LONG_PTR style = GetWindowLongPtrW(g_app.progress, GWL_STYLE);
            SetWindowLongPtrW(g_app.progress, GWL_STYLE, style & ~PBS_MARQUEE);
            g_app.marquee_on = false;
        }
        if (permille > 1000) permille = 1000;
        SendMessageW(g_app.progress, PBM_SETPOS, (WPARAM)permille, 0);
    }
}

static void set_controls_busy(bool busy) {
    EnableWindow(g_app.edit_dir, !busy);
    EnableWindow(g_app.btn_browse, !busy);
    EnableWindow(g_app.btn_detect, !busy);
    EnableWindow(g_app.combo_source, !busy);
    EnableWindow(g_app.chk_keep_cfg, !busy);

    int src_sel = (int)SendMessageW(g_app.combo_source, CB_GETCURSEL, 0, 0);
    bool offline = (src_sel == MOD_SRC_OFFLINE);
    EnableWindow(g_app.chk_ue4ss, !busy && !offline);
    bool ue_checked = (SendMessageW(g_app.chk_ue4ss, BM_GETCHECK, 0, 0) == BST_CHECKED);
    EnableWindow(g_app.chk_force_ue4ss, !busy && !offline && ue_checked &&
                 g_app.game_status.ue4ss_layout != FC_UE4SS_NONE);

    EnableWindow(g_app.btn_install, !busy && g_app.game_status.valid_game);
    EnableWindow(g_app.btn_uninstall, !busy && g_app.game_status.valid_game && g_app.game_status.mod_installed);
    EnableWindow(g_app.btn_open_dir, !busy && g_app.game_status.valid_game && g_app.game_status.mod_installed);
    EnableWindow(g_app.btn_launch, !busy && g_app.game_status.valid_game);
    SetWindowTextW(g_app.btn_close, busy ? L"Отмена" : L"Закрыть");
}

static void refresh_game_status(void) {
    wchar_t cur_dir[FC_WPATH_MAX] = {0};
    GetWindowTextW(g_app.edit_dir, cur_dir, FC_WPATH_MAX);
    fc_inspect_game_dir(cur_dir, &g_app.game_status);

    wchar_t text[512];
    if (!g_app.game_status.valid_game) {
        g_app.status_color = RGB(179, 38, 30);
        wcscpy(text, L"✗ FPSChess-Win64-Shipping.exe не найден — укажите папку FPS Chess через «Обзор...»");
        SetWindowTextW(g_app.btn_install, L"Установить мод");
    } else {
        const wchar_t *ue_str = L"не найден (будет скачан)";
        if (g_app.game_status.ue4ss_layout == FC_UE4SS_V4_SUBDIR) {
            ue_str = g_app.game_status.has_proxy_dll ? L"установлен (v4: ue4ss\\)" : L"нет dwmapi.dll (переустановится)";
        } else if (g_app.game_status.ue4ss_layout == FC_UE4SS_V3_ROOT) {
            ue_str = g_app.game_status.has_proxy_dll ? L"установлен (v3: Win64\\)" : L"нет dwmapi.dll (переустановится)";
        }
        const wchar_t *mod_str = g_app.game_status.mod_installed ? L"установлен" : L"не установлен";

        bool ue_ok = (g_app.game_status.ue4ss_layout != FC_UE4SS_NONE) && g_app.game_status.has_proxy_dll;
        g_app.status_color = ue_ok ? RGB(19, 115, 51) : RGB(176, 96, 0);
        _snwprintf(text, 512, L"✓ Игра найдена  |  RE-UE4SS: %ls  |  FPSChess4P: %ls", ue_str, mod_str);
        SetWindowTextW(g_app.btn_install,
                       g_app.game_status.mod_installed ? L"Обновить мод" : L"Установить мод");
    }

    SetWindowTextW(g_app.lbl_dir_status, text);
    InvalidateRect(g_app.lbl_dir_status, NULL, TRUE);
    set_controls_busy(InterlockedCompareExchange(&g_app.busy, 0, 0) != 0);
}

static void run_autodetect(bool log_result) {
    wchar_t found[FC_WPATH_MAX] = {0};
    if (fc_detect_fps_chess(found, FC_WPATH_MAX)) {
        SetWindowTextW(g_app.edit_dir, found);
        if (log_result) {
            char u8[FC_MAX_PATH_UTF8];
            fc_wide_to_utf8(found, u8, sizeof(u8));
            char msg[FC_MAX_PATH_UTF8 + 64];
            snprintf(msg, sizeof(msg), "[OK] Игра найдена автоматически: %s", u8);
            append_log_utf8(msg);
        }
    } else if (log_result) {
        append_log_utf8("[!] Папка FPS Chess не найдена автоматически. Нажмите «Обзор...» и выберите папку игры.");
    }
    refresh_game_status();
}

static void relaunch_elevated(HWND hwnd) {
    wchar_t self_path[FC_WPATH_MAX] = {0};
    if (GetModuleFileNameW(NULL, self_path, FC_WPATH_MAX) == 0) return;

    wchar_t game_dir[FC_WPATH_MAX] = {0};
    GetWindowTextW(g_app.edit_dir, game_dir, FC_WPATH_MAX);
    wchar_t params[FC_WPATH_MAX + 32] = {0};
    if (game_dir[0]) {
        _snwprintf(params, FC_WPATH_MAX + 32, L"--game-dir \"%ls\"", game_dir);
    }
    HINSTANCE hi = ShellExecuteW(hwnd, L"runas", self_path, params[0] ? params : NULL, NULL, SW_SHOWNORMAL);
    if ((INT_PTR)hi > 32) {
        DestroyWindow(hwnd);
    }
}

static void start_worker(task_kind_t kind) {
    if (InterlockedCompareExchange(&g_app.busy, 1, 0) != 0) return;

    if (fc_is_game_running()) {
        int ans = MessageBoxW(
            g_app.hwnd,
            L"Обнаружен запущенный процесс FPSChess-Win64-Shipping.exe.\n\n"
            L"Закройте игру перед установкой или удалением, иначе Windows может заблокировать DLL-файлы.\n\n"
            L"Продолжить всё равно?",
            L"FPS Chess запущена",
            MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2
        );
        if (ans != IDYES) {
            InterlockedExchange(&g_app.busy, 0);
            return;
        }
    }

    if (kind == TASK_UNINSTALL) {
        int ans = MessageBoxW(
            g_app.hwnd,
            L"Удалить мод FPSChess4P из папки FPS Chess?\n\n"
            L"RE-UE4SS и другие ваши моды останутся нетронутыми.",
            L"Подтверждение удаления",
            MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2
        );
        if (ans != IDYES) {
            InterlockedExchange(&g_app.busy, 0);
            return;
        }
    }

    worker_args_t *wa = (worker_args_t *)calloc(1, sizeof(worker_args_t));
    if (!wa) {
        InterlockedExchange(&g_app.busy, 0);
        return;
    }

    wa->hwnd = g_app.hwnd;
    wa->opts.kind = kind;
    GetWindowTextW(g_app.edit_dir, wa->opts.game_dir, FC_WPATH_MAX);
    int sel = (int)SendMessageW(g_app.combo_source, CB_GETCURSEL, 0, 0);
    wa->opts.source_mode = (sel >= 0 && sel <= 2) ? (mod_source_mode_t)sel : MOD_SRC_AUTO_GITHUB;
    snprintf(wa->opts.custom_mod_url, sizeof(wa->opts.custom_mod_url), "%s", g_app.initial_opts.custom_mod_url);
    wa->opts.install_ue4ss = (SendMessageW(g_app.chk_ue4ss, BM_GETCHECK, 0, 0) == BST_CHECKED);
    wa->opts.force_ue4ss = (SendMessageW(g_app.chk_force_ue4ss, BM_GETCHECK, 0, 0) == BST_CHECKED);
    wa->opts.preserve_user_config = (SendMessageW(g_app.chk_keep_cfg, BM_GETCHECK, 0, 0) == BST_CHECKED);

    InterlockedExchange(&g_app.cancel_flag, 0);
    set_progress_bar(0);
    set_controls_busy(true);

    g_app.worker_thread = CreateThread(NULL, 0, worker_thread_proc, wa, 0, NULL);
    if (!g_app.worker_thread) {
        free(wa);
        InterlockedExchange(&g_app.busy, 0);
        set_controls_busy(false);
        MessageBoxW(g_app.hwnd, L"Не удалось запустить фоновый поток установки.", L"Ошибка", MB_ICONERROR);
    }
}

/* -------------------------------------------------------------------------
 * Header banner painter
 * ------------------------------------------------------------------------- */

static void paint_header(HWND hwnd, HDC hdc) {
    RECT rc;
    GetClientRect(hwnd, &rc);
    int hdr_h = S(76);

    /* Smooth dark-navy vertical gradient (pure GDI, zero extra DLLs) */
    for (int row = 0; row < hdr_h; row += 2) {
        int r = 18 + (14 * row) / (hdr_h > 0 ? hdr_h : 1);
        int g = 25 + (19 * row) / (hdr_h > 0 ? hdr_h : 1);
        int b = 44 + (29 * row) / (hdr_h > 0 ? hdr_h : 1);
        HBRUSH sb = CreateSolidBrush(RGB(r, g, b));
        RECT band = { 0, row, rc.right, row + 2 <= hdr_h ? row + 2 : hdr_h };
        FillRect(hdc, &band, sb);
        DeleteObject(sb);
    }

    /* Draw 4-player cross emblem on left */
    int bx = S(20);
    int by = S(16);
    int cell = S(11);
    struct { int gx, gy; COLORREF col; } tiles[] = {
        { 1, 0, RGB(230, 74, 85)  }, /* Red (North) */
        { 2, 0, RGB(188, 46, 58)  },
        { 0, 1, RGB(68, 150, 245) }, /* Blue (West) */
        { 0, 2, RGB(42, 102, 188) },
        { 3, 1, RGB(96, 108, 128) }, /* Black/Slate (East) */
        { 3, 2, RGB(52, 59, 74)   },
        { 1, 3, RGB(244, 246, 250)}, /* White (South) */
        { 2, 3, RGB(204, 212, 224)},
        { 1, 1, RGB(212, 218, 228)}, /* Center 2x2 */
        { 2, 1, RGB(70, 82, 106)  },
        { 1, 2, RGB(70, 82, 106)  },
        { 2, 2, RGB(212, 218, 228)}
    };
    for (size_t i = 0; i < sizeof(tiles) / sizeof(tiles[0]); i++) {
        RECT tr = {
            bx + tiles[i].gx * cell,
            by + tiles[i].gy * cell,
            bx + (tiles[i].gx + 1) * cell,
            by + (tiles[i].gy + 1) * cell
        };
        HBRUSH br = CreateSolidBrush(tiles[i].col);
        FillRect(hdc, &tr, br);
        DeleteObject(br);
    }

    /* Gold crosshair dot in emblem center */
    HBRUSH gold = CreateSolidBrush(RGB(238, 192, 74));
    RECT dot = {
        bx + cell * 2 - S(3),
        by + cell * 2 - S(3),
        bx + cell * 2 + S(3),
        by + cell * 2 + S(3)
    };
    FillRect(hdc, &dot, gold);

    /* Gold bottom accent line */
    RECT line = { 0, hdr_h - S(3), rc.right, hdr_h };
    FillRect(hdc, &line, gold);
    DeleteObject(gold);

    /* Title & subtitle */
    SetBkMode(hdc, TRANSPARENT);
    HFONT old_font = (HFONT)SelectObject(hdc, g_app.font_title);
    SetTextColor(hdc, RGB(248, 250, 252));
    RECT tr_title = { S(78), S(15), rc.right - S(20), S(43) };
    DrawTextW(hdc, L"FPSChess4P — Установщик мода  v" APP_VERSION_WSTR, -1,
              &tr_title, DT_LEFT | DT_SINGLELINE | DT_VCENTER);

    SelectObject(hdc, g_app.font_subtitle);
    SetTextColor(hdc, RGB(184, 198, 224));
    RECT tr_sub = { S(78), S(42), rc.right - S(20), S(64) };
    DrawTextW(hdc, L"Режим на 4 игрока (FFA и 2v2, доска 14×14, онлайн/LAN) для Steam FPS Chess", -1,
              &tr_sub, DT_LEFT | DT_SINGLELINE | DT_VCENTER);
    SelectObject(hdc, old_font);
}

/* -------------------------------------------------------------------------
 * Window creation & message loop
 * ------------------------------------------------------------------------- */

static HFONT make_font(const wchar_t *face, int pt_px, int weight) {
    return CreateFontW(
        -S(pt_px), 0, 0, 0, weight, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
        CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_DONTCARE, face
    );
}

static void create_ui_controls(HWND hwnd) {
    g_app.dpi = query_system_dpi(hwnd);
    g_app.font_ui       = make_font(L"Segoe UI", 13, FW_NORMAL);
    g_app.font_ui_bold  = make_font(L"Segoe UI", 13, FW_SEMIBOLD);
    g_app.font_title    = make_font(L"Segoe UI", 18, FW_BOLD);
    g_app.font_subtitle = make_font(L"Segoe UI", 12, FW_NORMAL);
    g_app.font_mono     = make_font(L"Consolas", 12, FW_NORMAL);
    g_app.brush_bg      = CreateSolidBrush(RGB(244, 246, 249));
    g_app.status_color  = RGB(80, 90, 105);

    HINSTANCE hi = g_app.hinst;
    int pad = S(18);
    int w_client = S(640);
    int cw = w_client - pad * 2;
    int y = S(92);

    /* Section 1: Game directory */
    HWND lbl1 = CreateWindowW(L"STATIC", L"1. Папка игры FPS Chess (Steam AppID 2021910):",
                              WS_CHILD | WS_VISIBLE, pad, y, cw, S(20), hwnd, NULL, hi, NULL);
    SendMessageW(lbl1, WM_SETFONT, (WPARAM)g_app.font_ui_bold, FALSE);
    y += S(23);

    int btn_det_w = S(78);
    int btn_brw_w = S(92);
    int gap = S(6);
    int edit_w = cw - btn_brw_w - btn_det_w - gap * 2;

    g_app.edit_dir = CreateWindowExW(
        WS_EX_CLIENTEDGE, L"EDIT", L"",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL,
        pad, y, edit_w, S(26), hwnd, (HMENU)(INT_PTR)IDC_EDIT_DIR, hi, NULL
    );
    SendMessageW(g_app.edit_dir, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);

    g_app.btn_browse = CreateWindowW(
        L"BUTTON", L"Обзор...",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
        pad + edit_w + gap, y - S(1), btn_brw_w, S(28),
        hwnd, (HMENU)(INT_PTR)IDC_BTN_BROWSE, hi, NULL
    );
    SendMessageW(g_app.btn_browse, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);

    g_app.btn_detect = CreateWindowW(
        L"BUTTON", L"Найти",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
        pad + edit_w + gap + btn_brw_w + gap, y - S(1), btn_det_w, S(28),
        hwnd, (HMENU)(INT_PTR)IDC_BTN_DETECT, hi, NULL
    );
    SendMessageW(g_app.btn_detect, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    y += S(31);

    g_app.lbl_dir_status = CreateWindowW(
        L"STATIC", L"Поиск игры...",
        WS_CHILD | WS_VISIBLE | SS_PATHELLIPSIS,
        pad, y, cw, S(19), hwnd, (HMENU)(INT_PTR)IDC_LBL_DIR_STATUS, hi, NULL
    );
    SendMessageW(g_app.lbl_dir_status, WM_SETFONT, (WPARAM)g_app.font_ui_bold, FALSE);
    y += S(28);

    /* Section 2: Download & install options */
    HWND lbl2 = CreateWindowW(L"STATIC", L"2. Параметры скачивания и установки:",
                              WS_CHILD | WS_VISIBLE, pad, y, cw, S(20), hwnd, NULL, hi, NULL);
    SendMessageW(lbl2, WM_SETFONT, (WPARAM)g_app.font_ui_bold, FALSE);
    y += S(24);

    HWND lbl_src = CreateWindowW(L"STATIC", L"Источник мода:",
                                 WS_CHILD | WS_VISIBLE, pad, y + S(4), S(108), S(20), hwnd, NULL, hi, NULL);
    SendMessageW(lbl_src, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);

    g_app.combo_source = CreateWindowW(
        L"COMBOBOX", L"",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | CBS_DROPDOWNLIST,
        pad + S(112), y, cw - S(112), S(140),
        hwnd, (HMENU)(INT_PTR)IDC_COMBO_SOURCE, hi, NULL
    );
    SendMessageW(g_app.combo_source, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    SendMessageW(g_app.combo_source, CB_ADDSTRING, 0,
                 (LPARAM)L"Авто: скачать с GitHub (если недоступно — встроенная копия v" MOD_VERSION_WSTR L")");
    SendMessageW(g_app.combo_source, CB_ADDSTRING, 0,
                 (LPARAM)L"Только скачать с GitHub (itttib21-lab/happy)");
    SendMessageW(g_app.combo_source, CB_ADDSTRING, 0,
                 (LPARAM)L"Встроенная копия v" MOD_VERSION_WSTR L" (офлайн, без интернета)");
    SendMessageW(g_app.combo_source, CB_SETCURSEL, (WPARAM)g_app.initial_opts.source_mode, 0);
    y += S(30);

    g_app.chk_ue4ss = CreateWindowW(
        L"BUTTON", L"Автоматически скачать и установить RE-UE4SS (если отсутствует)",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
        pad, y, cw, S(21), hwnd, (HMENU)(INT_PTR)IDC_CHK_UE4SS, hi, NULL
    );
    SendMessageW(g_app.chk_ue4ss, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    SendMessageW(g_app.chk_ue4ss, BM_SETCHECK,
                 g_app.initial_opts.install_ue4ss ? BST_CHECKED : BST_UNCHECKED, 0);
    y += S(23);

    g_app.chk_force_ue4ss = CreateWindowW(
        L"BUTTON", L"Обновить / переустановить RE-UE4SS до последней версии (с сохранением настроек)",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
        pad, y, cw, S(21), hwnd, (HMENU)(INT_PTR)IDC_CHK_FORCE_UE4SS, hi, NULL
    );
    SendMessageW(g_app.chk_force_ue4ss, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    SendMessageW(g_app.chk_force_ue4ss, BM_SETCHECK,
                 g_app.initial_opts.force_ue4ss ? BST_CHECKED : BST_UNCHECKED, 0);
    y += S(23);

    g_app.chk_keep_cfg = CreateWindowW(
        L"BUTTON", L"Сохранять пользовательский user_config.lua при обновлении мода",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX,
        pad, y, cw, S(21), hwnd, (HMENU)(INT_PTR)IDC_CHK_KEEP_CFG, hi, NULL
    );
    SendMessageW(g_app.chk_keep_cfg, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    SendMessageW(g_app.chk_keep_cfg, BM_SETCHECK,
                 g_app.initial_opts.preserve_user_config ? BST_CHECKED : BST_UNCHECKED, 0);
    y += S(29);

    /* Section 3: Progress & log */
    g_app.lbl_step = CreateWindowW(
        L"STATIC", L"Готов к установке.",
        WS_CHILD | WS_VISIBLE | SS_ENDELLIPSIS,
        pad, y, cw, S(18), hwnd, (HMENU)(INT_PTR)IDC_LBL_STEP, hi, NULL
    );
    SendMessageW(g_app.lbl_step, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    y += S(21);

    g_app.progress = CreateWindowExW(
        0, PROGRESS_CLASSW, NULL,
        WS_CHILD | WS_VISIBLE | PBS_SMOOTH,
        pad, y, cw, S(18), hwnd, (HMENU)(INT_PTR)IDC_PROGRESS, hi, NULL
    );
    SendMessageW(g_app.progress, PBM_SETRANGE32, 0, 1000);
    SendMessageW(g_app.progress, PBM_SETPOS, 0, 0);
    y += S(26);

    g_app.edit_log = CreateWindowExW(
        WS_EX_CLIENTEDGE, L"EDIT", L"",
        WS_CHILD | WS_VISIBLE | WS_VSCROLL | ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL,
        pad, y, cw, S(150), hwnd, (HMENU)(INT_PTR)IDC_EDIT_LOG, hi, NULL
    );
    SendMessageW(g_app.edit_log, WM_SETFONT, (WPARAM)g_app.font_mono, FALSE);
    y += S(162);

    /* Bottom action bar */
    int bh = S(32);
    int x = pad;
    g_app.btn_install = CreateWindowW(
        L"BUTTON", L"Установить мод",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON,
        x, y, S(140), bh, hwnd, (HMENU)(INT_PTR)IDC_BTN_INSTALL, hi, NULL
    );
    SendMessageW(g_app.btn_install, WM_SETFONT, (WPARAM)g_app.font_ui_bold, FALSE);
    x += S(148);

    g_app.btn_uninstall = CreateWindowW(
        L"BUTTON", L"Удалить мод",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
        x, y, S(104), bh, hwnd, (HMENU)(INT_PTR)IDC_BTN_UNINSTALL, hi, NULL
    );
    SendMessageW(g_app.btn_uninstall, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    x += S(112);

    g_app.btn_open_dir = CreateWindowW(
        L"BUTTON", L"Открыть папку",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
        x, y, S(112), bh, hwnd, (HMENU)(INT_PTR)IDC_BTN_OPEN_DIR, hi, NULL
    );
    SendMessageW(g_app.btn_open_dir, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
    x += S(120);

    g_app.btn_launch = CreateWindowW(
        L"BUTTON", L"Запустить игру",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
        x, y, S(116), bh, hwnd, (HMENU)(INT_PTR)IDC_BTN_LAUNCH, hi, NULL
    );
    SendMessageW(g_app.btn_launch, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);

    g_app.btn_close = CreateWindowW(
        L"BUTTON", L"Закрыть",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON,
        w_client - pad - S(94), y, S(94), bh, hwnd, (HMENU)(INT_PTR)IDC_BTN_CLOSE, hi, NULL
    );
    SendMessageW(g_app.btn_close, WM_SETFONT, (WPARAM)g_app.font_ui, FALSE);
}

static LRESULT CALLBACK main_wnd_proc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {
        case WM_CREATE:
            g_app.hwnd = hwnd;
            create_ui_controls(hwnd);
            append_log_utf8("FPSChess4P Setup v" APP_VERSION_STR " — https://github.com/itttib21-lab/happy");
            if (g_app.initial_opts.game_dir[0] != L'\0') {
                SetWindowTextW(g_app.edit_dir, g_app.initial_opts.game_dir);
                refresh_game_status();
            } else {
                run_autodetect(true);
            }
            return 0;

        case WM_PAINT: {
            PAINTSTRUCT ps;
            HDC hdc = BeginPaint(hwnd, &ps);
            RECT rc;
            GetClientRect(hwnd, &rc);
            RECT body = { 0, S(76), rc.right, rc.bottom };
            FillRect(hdc, &body, g_app.brush_bg);
            paint_header(hwnd, hdc);
            EndPaint(hwnd, &ps);
            return 0;
        }

        case WM_CTLCOLORSTATIC: {
            HDC hdc = (HDC)wParam;
            HWND ctrl = (HWND)lParam;
            if (ctrl == g_app.edit_log) {
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            }
            SetBkColor(hdc, RGB(244, 246, 249));
            if (ctrl == g_app.lbl_dir_status) {
                SetTextColor(hdc, g_app.status_color);
            } else {
                SetTextColor(hdc, RGB(28, 36, 52));
            }
            return (LRESULT)g_app.brush_bg;
        }

        case WM_COMMAND: {
            int id = LOWORD(wParam);
            int code = HIWORD(wParam);

            if (id == IDC_EDIT_DIR && code == EN_CHANGE) {
                refresh_game_status();
                return 0;
            }
            if ((id == IDC_COMBO_SOURCE && code == CBN_SELCHANGE) ||
                (id == IDC_CHK_UE4SS && code == BN_CLICKED)) {
                set_controls_busy(InterlockedCompareExchange(&g_app.busy, 0, 0) != 0);
                return 0;
            }
            if (id == IDC_BTN_BROWSE && code == BN_CLICKED) {
                wchar_t cur[FC_WPATH_MAX] = {0};
                wchar_t picked[FC_WPATH_MAX] = {0};
                GetWindowTextW(g_app.edit_dir, cur, FC_WPATH_MAX);
                if (fc_browse_for_folder(hwnd, L"Выберите папку игры FPS Chess", cur, picked, FC_WPATH_MAX)) {
                    fc_game_status_t tmp;
                    fc_inspect_game_dir(picked, &tmp);
                    SetWindowTextW(g_app.edit_dir, tmp.valid_game ? tmp.game_dir : picked);
                    refresh_game_status();
                }
                return 0;
            }
            if (id == IDC_BTN_DETECT && code == BN_CLICKED) {
                run_autodetect(true);
                return 0;
            }
            if (id == IDC_BTN_INSTALL && code == BN_CLICKED) {
                start_worker(TASK_INSTALL);
                return 0;
            }
            if (id == IDC_BTN_UNINSTALL && code == BN_CLICKED) {
                start_worker(TASK_UNINSTALL);
                return 0;
            }
            if (id == IDC_BTN_OPEN_DIR && code == BN_CLICKED) {
                if (fc_wdir_exists(g_app.game_status.target_mod_dir)) {
                    ShellExecuteW(hwnd, L"open", g_app.game_status.target_mod_dir, NULL, NULL, SW_SHOWNORMAL);
                } else if (fc_wdir_exists(g_app.game_status.mods_dir)) {
                    ShellExecuteW(hwnd, L"open", g_app.game_status.mods_dir, NULL, NULL, SW_SHOWNORMAL);
                }
                return 0;
            }
            if (id == IDC_BTN_LAUNCH && code == BN_CLICKED) {
                ShellExecuteW(hwnd, L"open", URL_STEAM_LAUNCH, NULL, NULL, SW_SHOWNORMAL);
                return 0;
            }
            if (id == IDC_BTN_CLOSE && code == BN_CLICKED) {
                if (InterlockedCompareExchange(&g_app.busy, 0, 0) != 0) {
                    InterlockedExchange(&g_app.cancel_flag, 1);
                    SetWindowTextW(g_app.lbl_step, L"Отмена операции...");
                    EnableWindow(g_app.btn_close, FALSE);
                } else {
                    DestroyWindow(hwnd);
                }
                return 0;
            }
            break;
        }

        case WM_APP_LOG: {
            wchar_t *w = (wchar_t *)lParam;
            if (w) {
                append_log_wide(w);
                free(w);
            }
            return 0;
        }

        case WM_APP_STEP: {
            wchar_t *w = (wchar_t *)lParam;
            if (w) {
                SetWindowTextW(g_app.lbl_step, w);
                free(w);
            }
            return 0;
        }

        case WM_APP_PROGRESS:
            set_progress_bar((int)(INT_PTR)wParam);
            return 0;

        case WM_APP_DONE: {
            task_result_t *res = (task_result_t *)lParam;
            if (g_app.worker_thread) {
                WaitForSingleObject(g_app.worker_thread, 5000);
                CloseHandle(g_app.worker_thread);
                g_app.worker_thread = NULL;
            }
            InterlockedExchange(&g_app.busy, 0);
            EnableWindow(g_app.btn_close, TRUE);
            if (res && !res->success) {
                set_progress_bar(0);
            }
            refresh_game_status();

            if (res) {
                if (res->needs_elevation) {
                    int ans = MessageBoxW(
                        hwnd,
                        L"Для записи в папку FPS Chess требуются права администратора.\n\n"
                        L"Перезапустить установщик от имени администратора?",
                        L"Требуются права администратора",
                        MB_YESNO | MB_ICONWARNING
                    );
                    if (ans == IDYES) {
                        free(res);
                        relaunch_elevated(hwnd);
                        return 0;
                    }
                } else if (res->cancelled) {
                    SetWindowTextW(g_app.lbl_step, L"Операция отменена.");
                } else if (res->success) {
                    MessageBoxW(hwnd, res->summary, L"FPSChess4P Setup", MB_OK | MB_ICONINFORMATION);
                } else {
                    SetWindowTextW(g_app.lbl_step, L"Ошибка. Подробности в журнале ниже.");
                    MessageBoxW(hwnd, res->summary, L"Ошибка установки", MB_OK | MB_ICONERROR);
                }
                free(res);
            }
            return 0;
        }

        case WM_CLOSE:
            if (InterlockedCompareExchange(&g_app.busy, 0, 0) != 0) {
                InterlockedExchange(&g_app.cancel_flag, 1);
                SetWindowTextW(g_app.lbl_step, L"Отмена операции, подождите...");
                return 0;
            }
            DestroyWindow(hwnd);
            return 0;

        case WM_DESTROY:
            if (g_app.font_ui) DeleteObject(g_app.font_ui);
            if (g_app.font_ui_bold) DeleteObject(g_app.font_ui_bold);
            if (g_app.font_title) DeleteObject(g_app.font_title);
            if (g_app.font_subtitle) DeleteObject(g_app.font_subtitle);
            if (g_app.font_mono) DeleteObject(g_app.font_mono);
            if (g_app.brush_bg) DeleteObject(g_app.brush_bg);
            PostQuitMessage(0);
            return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

/* -------------------------------------------------------------------------
 * Command-line parsing & entry point
 * ------------------------------------------------------------------------- */

static void print_cli_help(void) {
    cli_print_utf8(
        "FPSChess4P-Setup.exe v" APP_VERSION_STR " — Установщик мода на 4 игрока для FPS Chess\n"
        "\n"
        "Запуск без флагов открывает графическое окно установщика.\n"
        "\n"
        "Параметры командной строки:\n"
        "  --install, -i         Установить или обновить мод в консольном режиме\n"
        "  --uninstall, -u       Удалить мод FPSChess4P (RE-UE4SS сохраняется)\n"
        "  --game-dir <путь>     Путь к папке FPS Chess (иначе автопоиск Steam)\n"
        "  --mod-url <url>       Скачать ZIP-архив мода по указанному URL\n"
        "  --online-only         Только загрузка с GitHub (без встроенного резерва)\n"
        "  --offline             Установить встроенную копию без доступа к сети\n"
        "  --no-ue4ss            Не скачивать RE-UE4SS автоматически\n"
        "  --force-ue4ss         Принудительно обновить RE-UE4SS до последней версии\n"
        "  --overwrite-config    Не сохранять существующий user_config.lua\n"
        "  --silent, -q          Тихий режим (без вывода и окон)\n"
        "  --help, -h            Показать эту справку"
    );
}

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, LPWSTR lpCmdLine, int nCmdShow) {
    (void)hPrevInstance;
    (void)lpCmdLine;

    memset(&g_app, 0, sizeof(g_app));
    g_app.hinst = hInstance;
    g_app.initial_opts.kind = TASK_INSTALL;
    g_app.initial_opts.source_mode = MOD_SRC_AUTO_GITHUB;
    g_app.initial_opts.install_ue4ss = true;
    g_app.initial_opts.force_ue4ss = false;
    g_app.initial_opts.preserve_user_config = true;

    bool show_help = false;
    int argc = 0;
    LPWSTR *argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (argv) {
        for (int i = 1; i < argc; i++) {
            const wchar_t *a = argv[i];
            if (_wcsicmp(a, L"--help") == 0 || _wcsicmp(a, L"-h") == 0 || wcscmp(a, L"/?") == 0) {
                show_help = true;
                g_app.initial_opts.cli_mode = true;
            } else if (_wcsicmp(a, L"--install") == 0 || _wcsicmp(a, L"-i") == 0) {
                g_app.initial_opts.cli_mode = true;
                g_app.initial_opts.kind = TASK_INSTALL;
            } else if (_wcsicmp(a, L"--uninstall") == 0 || _wcsicmp(a, L"-u") == 0) {
                g_app.initial_opts.cli_mode = true;
                g_app.initial_opts.kind = TASK_UNINSTALL;
            } else if (_wcsicmp(a, L"--silent") == 0 || _wcsicmp(a, L"-q") == 0) {
                g_app.initial_opts.cli_mode = true;
                g_app.initial_opts.silent = true;
            } else if (_wcsicmp(a, L"--offline") == 0) {
                g_app.initial_opts.source_mode = MOD_SRC_OFFLINE;
            } else if (_wcsicmp(a, L"--online-only") == 0) {
                g_app.initial_opts.source_mode = MOD_SRC_GITHUB_ONLY;
            } else if (_wcsicmp(a, L"--no-ue4ss") == 0) {
                g_app.initial_opts.install_ue4ss = false;
            } else if (_wcsicmp(a, L"--force-ue4ss") == 0) {
                g_app.initial_opts.force_ue4ss = true;
                g_app.initial_opts.install_ue4ss = true;
            } else if (_wcsicmp(a, L"--overwrite-config") == 0) {
                g_app.initial_opts.preserve_user_config = false;
            } else if ((_wcsicmp(a, L"--game-dir") == 0 || _wcsicmp(a, L"-d") == 0) && i + 1 < argc) {
                wcsncpy(g_app.initial_opts.game_dir, argv[++i], FC_WPATH_MAX - 1);
            } else if (_wcsicmp(a, L"--mod-url") == 0 && i + 1 < argc) {
                fc_wide_to_utf8(argv[++i], g_app.initial_opts.custom_mod_url,
                                sizeof(g_app.initial_opts.custom_mod_url));
                g_app.initial_opts.source_mode = MOD_SRC_GITHUB_ONLY;
            }
        }
        LocalFree(argv);
    }

    /* CLI execution mode */
    if (g_app.initial_opts.cli_mode) {
        if (!g_app.initial_opts.silent) {
            AttachConsole(ATTACH_PARENT_PROCESS);
        }
        if (show_help) {
            print_cli_help();
            return 0;
        }
        if (g_app.initial_opts.game_dir[0] == L'\0') {
            if (!fc_detect_fps_chess(g_app.initial_opts.game_dir, FC_WPATH_MAX)) {
                if (!g_app.initial_opts.silent) {
                    cli_print_utf8("[ОШИБКА] Папка FPS Chess не найдена автоматически. Укажите --game-dir \"<путь>\".");
                }
                return 1;
            }
        }
        task_ctx_t ctx;
        memset(&ctx, 0, sizeof(ctx));
        ctx.silent = g_app.initial_opts.silent;
        task_result_t res;
        if (g_app.initial_opts.kind == TASK_UNINSTALL) {
            run_uninstall_task(&g_app.initial_opts, &ctx, &res);
        } else {
            run_install_task(&g_app.initial_opts, &ctx, &res);
        }
        return res.success ? 0 : 1;
    }

    /* GUI execution mode */
    HRESULT hr_com = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
    INITCOMMONCONTROLSEX icc;
    icc.dwSize = sizeof(icc);
    icc.dwICC = ICC_STANDARD_CLASSES | ICC_PROGRESS_CLASS;
    InitCommonControlsEx(&icc);

    const wchar_t *cls_name = L"FPSChess4PSetupWindowClass";
    WNDCLASSEXW wc;
    memset(&wc, 0, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = main_wnd_proc;
    wc.hInstance = hInstance;
    wc.hIcon = LoadIconW(hInstance, MAKEINTRESOURCEW(IDI_APP_ICON));
    wc.hIconSm = (HICON)LoadImageW(hInstance, MAKEINTRESOURCEW(IDI_APP_ICON),
                                   IMAGE_ICON, 16, 16, LR_DEFAULTCOLOR);
    wc.hCursor = LoadCursorW(NULL, IDC_ARROW);
    wc.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1);
    wc.lpszClassName = cls_name;
    if (!RegisterClassExW(&wc)) {
        if (SUCCEEDED(hr_com)) CoUninitialize();
        return 1;
    }

    g_app.dpi = query_system_dpi(NULL);
    DWORD style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    RECT wr = { 0, 0, S(640), S(562) };
    AdjustWindowRectEx(&wr, style, FALSE, 0);
    int win_w = wr.right - wr.left;
    int win_h = wr.bottom - wr.top;
    int screen_w = GetSystemMetrics(SM_CXSCREEN);
    int screen_h = GetSystemMetrics(SM_CYSCREEN);
    int pos_x = (screen_w > win_w) ? (screen_w - win_w) / 2 : CW_USEDEFAULT;
    int pos_y = (screen_h > win_h) ? (screen_h - win_h) / 2 : CW_USEDEFAULT;

    HWND hwnd = CreateWindowExW(
        0, cls_name, L"FPSChess4P — Установщик мода v" APP_VERSION_WSTR,
        style, pos_x, pos_y, win_w, win_h,
        NULL, NULL, hInstance, NULL
    );
    if (!hwnd) {
        if (SUCCEEDED(hr_com)) CoUninitialize();
        return 1;
    }

    ShowWindow(hwnd, nCmdShow);
    UpdateWindow(hwnd);

    MSG msg;
    while (GetMessageW(&msg, NULL, 0, 0) > 0) {
        if (!IsDialogMessageW(hwnd, &msg)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    if (SUCCEEDED(hr_com)) CoUninitialize();
    return (int)msg.wParam;
}
