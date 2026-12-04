#ifndef FPSCHESS4P_WIN_DETECT_H
#define FPSCHESS4P_WIN_DETECT_H

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "core.h"

#define FC_WPATH_MAX 1024

typedef struct {
    bool valid_game;
    wchar_t game_dir[FC_WPATH_MAX];
    wchar_t win64_dir[FC_WPATH_MAX];
    wchar_t exe_path[FC_WPATH_MAX];

    fc_ue4ss_layout_t ue4ss_layout;
    bool has_proxy_dll;
    wchar_t mods_dir[FC_WPATH_MAX];
    wchar_t target_mod_dir[FC_WPATH_MAX];
    bool mod_installed;
    bool has_user_config;
} fc_game_status_t;

/* UTF-8 <-> UTF-16 helpers */
bool fc_utf8_to_wide(const char *src, wchar_t *dst, size_t dst_chars);
bool fc_wide_to_utf8(const wchar_t *src, char *dst, size_t dst_bytes);

/* Filesystem helpers (Unicode safe) */
bool fc_wfile_exists(const wchar_t *path);
bool fc_wdir_exists(const wchar_t *path);
bool fc_wmkdir_recursive(const wchar_t *dir_path, unsigned long *out_win_err);
bool fc_wremove_recursive(const wchar_t *path, unsigned long *out_win_err);
bool fc_wread_all_file(const wchar_t *path, uint8_t **out_data, size_t *out_size);
bool fc_wwrite_all_file(const wchar_t *path, const uint8_t *data, size_t size, unsigned long *out_win_err);
bool fc_wjoin_rel_utf8(const wchar_t *base_dir, const char *rel_utf8, wchar_t *out_path, size_t out_chars);

/* Auto-detect Steam installation of FPS Chess (AppID 2021910). */
bool fc_detect_fps_chess(wchar_t *out_game_dir, size_t out_chars);

/* Inspect a candidate game folder (accepts root "FPS Chess", "FPSChess", or "Win64" subfolder!). */
void fc_inspect_game_dir(const wchar_t *input_dir, fc_game_status_t *out_status);

/* Returns true if FPSChess-Win64-Shipping.exe is currently running. */
bool fc_is_game_running(void);

/* Modern Windows folder picker (IFileOpenDialog with SHBrowseForFolderW fallback). */
bool fc_browse_for_folder(HWND owner, const wchar_t *title, const wchar_t *initial_dir,
                          wchar_t *out_dir, size_t out_chars);

#endif /* FPSCHESS4P_WIN_DETECT_H */
