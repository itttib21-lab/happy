#ifndef FPSCHESS4P_INSTALLER_CORE_H
#define FPSCHESS4P_INSTALLER_CORE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define FC_MOD_NAME            "FPSChess4P"
#define FC_STEAM_APPID         "2021910"
#define FC_MAX_LIBS            64
#define FC_MAX_PATH_UTF8       1024
#define FC_MAX_URL_UTF8        1024
#define FC_MAX_TAG_UTF8        128

typedef struct {
    char paths[FC_MAX_LIBS][FC_MAX_PATH_UTF8];
    size_t count;
} fc_string_list_t;

typedef struct {
    char tag[FC_MAX_TAG_UTF8];
    char asset_name[256];
    char download_url[FC_MAX_URL_UTF8];
    uint64_t size_bytes;
} fc_release_asset_t;

typedef enum {
    FC_UE4SS_NONE = 0,
    FC_UE4SS_V3_ROOT = 1,   /* <Win64>/UE4SS.dll + <Win64>/Mods */
    FC_UE4SS_V4_SUBDIR = 2  /* <Win64>/ue4ss/UE4SS.dll + <Win64>/ue4ss/Mods */
} fc_ue4ss_layout_t;

typedef bool (*fc_write_file_cb)(
    const char *rel_path_utf8,
    const uint8_t *data,
    size_t size,
    void *userdata,
    char *err_buf,
    size_t err_cap
);

typedef bool (*fc_file_exists_cb)(
    const char *rel_path_utf8,
    void *userdata
);

typedef bool (*fc_extract_progress_cb)(
    size_t done_files,
    size_t total_files,
    const char *current_file,
    void *userdata
);

typedef struct {
    size_t files_extracted;
    size_t files_skipped;
    uint64_t bytes_written;
    fc_ue4ss_layout_t detected_ue4ss_layout;
} fc_extract_stats_t;

/* Add a normalized path to list if not already present (case-insensitive). */
bool fc_list_add_unique(fc_string_list_t *list, const char *path);

/* Parse Steam steamapps/libraryfolders.vdf (supports both modern "path" and legacy numeric keys). */
size_t fc_parse_libraryfolders_vdf(const char *vdf_text, fc_string_list_t *out_libs);

/* Parse Steam steamapps/appmanifest_<appid>.acf to extract "installdir". */
bool fc_parse_appmanifest_installdir(const char *acf_text, char *out_dir, size_t out_cap);

/* Parse GitHub /releases/latest JSON for stable UE4SS_v*.zip (skipping zDEV-*). */
bool fc_find_ue4ss_release_asset(const char *json_text, fc_release_asset_t *out_asset);

/* Parse GitHub /releases/latest JSON for a mod zip asset (FPSChess4P*.zip). */
bool fc_find_mod_release_asset(const char *json_text, fc_release_asset_t *out_asset);

/* Validate and normalize a relative ZIP entry path (blocks Zip Slip, drive letters, unsafe chars). */
bool fc_sanitize_zip_relpath(const char *raw_name, char *out_clean, size_t out_cap);

/* If raw_name belongs to FPSChess4P inside a mod or GitHub repo zip, writes the stripped
 * relative path under FPSChess4P/ (e.g. "Scripts/main.lua") into out_rel and returns true. */
bool fc_match_mod_entry(const char *raw_name, char *out_rel, size_t out_cap);

/* Returns true if the in-memory ZIP archive contains a valid FPSChess4P mod (Scripts/main.lua). */
bool fc_zip_contains_mod(const uint8_t *zip_data, size_t zip_size);

/* Extract FPSChess4P files from a ZIP buffer via callback. Returns true on success. */
bool fc_extract_mod_from_zip(
    const uint8_t *zip_data,
    size_t zip_size,
    bool preserve_user_config,
    fc_write_file_cb write_cb,
    fc_extract_progress_cb progress_cb,
    void *userdata,
    fc_extract_stats_t *out_stats,
    char *err_buf,
    size_t err_cap
);

/* Extract RE-UE4SS archive from a ZIP buffer via callback.
 * If preserve_existing_configs is true, skips overwriting existing UE4SS-settings.ini, mods.txt, mods.json. */
bool fc_extract_ue4ss_from_zip(
    const uint8_t *zip_data,
    size_t zip_size,
    bool preserve_existing_configs,
    fc_file_exists_cb exists_cb,
    fc_write_file_cb write_cb,
    fc_extract_progress_cb progress_cb,
    void *userdata,
    fc_extract_stats_t *out_stats,
    char *err_buf,
    size_t err_cap
);

/* Update mods.txt content in memory (caller must free returned heap string). */
char *fc_update_mods_txt(const char *input_utf8, const char *mod_name, bool enable);

/* Update mods.json content in memory (caller must free returned heap string, NULL on invalid JSON). */
char *fc_update_mods_json(const char *input_utf8, const char *mod_name, bool enable);

/* Format byte size into human-readable UTF-8 string (e.g. "8.35 МБ"). */
void fc_format_bytes(uint64_t bytes, char *out_buf, size_t out_cap);

#ifdef __cplusplus
}
#endif

#endif /* FPSCHESS4P_INSTALLER_CORE_H */
