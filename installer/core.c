#include "core.h"

#include <ctype.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "third_party/miniz/miniz.h"

/* -------------------------------------------------------------------------
 * Small string helpers (no locale / platform differences)
 * ------------------------------------------------------------------------- */

static int fc_ascii_tolower(unsigned char c) {
    return (c >= 'A' && c <= 'Z') ? (c - 'A' + 'a') : (int)c;
}

static int fc_strcasecmp(const char *a, const char *b) {
    while (*a && *b) {
        int da = fc_ascii_tolower((unsigned char)*a);
        int db = fc_ascii_tolower((unsigned char)*b);
        if (da != db) return da - db;
        a++;
        b++;
    }
    return fc_ascii_tolower((unsigned char)*a) - fc_ascii_tolower((unsigned char)*b);
}

static int fc_strncasecmp(const char *a, const char *b, size_t n) {
    for (size_t i = 0; i < n; i++) {
        int da = fc_ascii_tolower((unsigned char)a[i]);
        int db = fc_ascii_tolower((unsigned char)b[i]);
        if (da != db || a[i] == '\0' || b[i] == '\0') return da - db;
    }
    return 0;
}

static bool fc_ends_with_ci(const char *str, const char *suffix) {
    size_t sl = strlen(str);
    size_t sufl = strlen(suffix);
    if (sl < sufl) return false;
    return fc_strcasecmp(str + (sl - sufl), suffix) == 0;
}

static void fc_set_err(char *buf, size_t cap, const char *msg) {
    if (!buf || cap == 0) return;
    snprintf(buf, cap, "%s", msg ? msg : "");
}

static bool fc_is_all_digits(const char *s) {
    if (!s || !*s) return false;
    while (*s) {
        if (*s < '0' || *s > '9') return false;
        s++;
    }
    return true;
}

/* Dynamic UTF-8 string builder */
typedef struct {
    char *data;
    size_t len;
    size_t cap;
    bool oom;
} fc_sbuf_t;

static void sb_init(fc_sbuf_t *sb, size_t initial_cap) {
    sb->len = 0;
    sb->cap = initial_cap > 64 ? initial_cap : 64;
    sb->data = (char *)malloc(sb->cap);
    sb->oom = (sb->data == NULL);
    if (sb->data) sb->data[0] = '\0';
}

static void sb_append_n(fc_sbuf_t *sb, const char *s, size_t n) {
    if (sb->oom || n == 0) return;
    if (sb->len + n + 1 > sb->cap) {
        size_t new_cap = sb->cap * 2;
        while (new_cap < sb->len + n + 1) {
            if (new_cap > ((size_t)-1) / 2) {
                sb->oom = true;
                return;
            }
            new_cap *= 2;
        }
        char *p = (char *)realloc(sb->data, new_cap);
        if (!p) {
            sb->oom = true;
            return;
        }
        sb->data = p;
        sb->cap = new_cap;
    }
    memcpy(sb->data + sb->len, s, n);
    sb->len += n;
    sb->data[sb->len] = '\0';
}

static void sb_append(fc_sbuf_t *sb, const char *s) {
    if (s) sb_append_n(sb, s, strlen(s));
}

static void sb_append_char(fc_sbuf_t *sb, char c) {
    sb_append_n(sb, &c, 1);
}

/* -------------------------------------------------------------------------
 * Library list & Steam VDF / ACF parsing
 * ------------------------------------------------------------------------- */

bool fc_list_add_unique(fc_string_list_t *list, const char *path) {
    if (!list || !path || !*path || list->count >= FC_MAX_LIBS) return false;

    char norm[FC_MAX_PATH_UTF8];
    size_t out = 0;
    for (size_t i = 0; path[i] && out + 1 < sizeof(norm); i++) {
        char c = path[i];
        if (c == '/') c = '\\';
        /* Collapse duplicate backslashes except leading UNC "\\" */
        if (c == '\\' && out > 1 && norm[out - 1] == '\\') continue;
        norm[out++] = c;
    }
    while (out > 0 && (norm[out - 1] == '\\' || norm[out - 1] == ' ' || norm[out - 1] == '\t')) {
        /* Preserve drive root like "C:\" */
        if (out == 3 && isalpha((unsigned char)norm[0]) && norm[1] == ':' && norm[2] == '\\') {
            break;
        }
        out--;
    }
    norm[out] = '\0';
    if (out == 0) return false;

    for (size_t i = 0; i < list->count; i++) {
        if (fc_strcasecmp(list->paths[i], norm) == 0) return false;
    }
    memcpy(list->paths[list->count], norm, out + 1);
    list->count++;
    return true;
}

/* Read a double-quoted Valve KeyValues token starting at *pp == '"'. */
static bool vdf_read_quoted(const char **pp, char *out, size_t out_cap) {
    const char *p = *pp;
    if (*p != '"') return false;
    p++;
    size_t len = 0;
    while (*p && *p != '"') {
        char c = *p++;
        if (c == '\\' && *p) {
            char next = *p++;
            if (next == '\\') c = '\\';
            else if (next == '"') c = '"';
            else if (next == '/') c = '/';
            else if (next == 't') c = '\t';
            else if (next == 'n') c = '\n';
            else {
                /* Unrecognized escape inside Windows path (e.g. unescaped \S): keep both */
                if (len + 1 < out_cap) out[len++] = '\\';
                c = next;
            }
        }
        if (len + 1 < out_cap) out[len++] = c;
    }
    if (*p == '"') p++;
    if (out_cap > 0) out[len] = '\0';
    *pp = p;
    return true;
}

static void vdf_skip_ws_and_comments(const char **pp) {
    const char *p = *pp;
    while (*p) {
        if (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') {
            p++;
        } else if (p[0] == '/' && p[1] == '/') {
            p += 2;
            while (*p && *p != '\n') p++;
        } else {
            break;
        }
    }
    *pp = p;
}

size_t fc_parse_libraryfolders_vdf(const char *vdf_text, fc_string_list_t *out_libs) {
    if (!vdf_text || !out_libs) return 0;

    size_t added = 0;
    const char *p = vdf_text;
    /* Skip UTF-8 BOM if present */
    if ((unsigned char)p[0] == 0xEF && (unsigned char)p[1] == 0xBB && (unsigned char)p[2] == 0xBF) {
        p += 3;
    }

    int depth = 0;
    bool in_apps_block = false;
    int apps_depth = -1;
    char key[256];
    char val[FC_MAX_PATH_UTF8];

    while (*p) {
        vdf_skip_ws_and_comments(&p);
        if (!*p) break;
        if (*p == '{') {
            depth++;
            p++;
            continue;
        }
        if (*p == '}') {
            if (in_apps_block && depth == apps_depth) {
                in_apps_block = false;
                apps_depth = -1;
            }
            if (depth > 0) depth--;
            p++;
            continue;
        }
        if (*p == '"') {
            if (!vdf_read_quoted(&p, key, sizeof(key))) break;
            vdf_skip_ws_and_comments(&p);
            if (*p == '{') {
                depth++;
                if (fc_strcasecmp(key, "apps") == 0 && !in_apps_block) {
                    in_apps_block = true;
                    apps_depth = depth;
                }
                p++;
            } else if (*p == '"') {
                if (!vdf_read_quoted(&p, val, sizeof(val))) break;
                if (!in_apps_block) {
                    bool is_path_key = (fc_strcasecmp(key, "path") == 0);
                    bool is_legacy_lib = (
                        depth == 1 &&
                        fc_is_all_digits(key) &&
                        (strchr(val, '\\') != NULL || strchr(val, '/') != NULL || strchr(val, ':') != NULL)
                    );
                    if ((is_path_key || is_legacy_lib) && fc_list_add_unique(out_libs, val)) {
                        added++;
                    }
                }
            }
        } else {
            p++;
        }
    }
    return added;
}

bool fc_parse_appmanifest_installdir(const char *acf_text, char *out_dir, size_t out_cap) {
    if (!acf_text || !out_dir || out_cap == 0) return false;
    out_dir[0] = '\0';

    const char *p = acf_text;
    if ((unsigned char)p[0] == 0xEF && (unsigned char)p[1] == 0xBB && (unsigned char)p[2] == 0xBF) {
        p += 3;
    }

    char key[256];
    char val[FC_MAX_PATH_UTF8];
    int depth = 0;

    while (*p) {
        vdf_skip_ws_and_comments(&p);
        if (!*p) break;
        if (*p == '{') { depth++; p++; continue; }
        if (*p == '}') { if (depth > 0) depth--; p++; continue; }
        if (*p == '"') {
            if (!vdf_read_quoted(&p, key, sizeof(key))) break;
            vdf_skip_ws_and_comments(&p);
            if (*p == '"') {
                if (!vdf_read_quoted(&p, val, sizeof(val))) break;
                if (depth == 1 && fc_strcasecmp(key, "installdir") == 0 && val[0] != '\0') {
                    /* Guard against path traversal inside malformed manifest */
                    if (strchr(val, '\\') || strchr(val, '/') || strstr(val, "..")) {
                        return false;
                    }
                    snprintf(out_dir, out_cap, "%s", val);
                    return true;
                }
            }
        } else {
            p++;
        }
    }
    return false;
}

/* -------------------------------------------------------------------------
 * Minimal safe JSON string/object parser for GitHub Releases API
 * ------------------------------------------------------------------------- */

static void json_skip_ws(const char **pp) {
    const char *p = *pp;
    while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') p++;
    *pp = p;
}

static bool json_read_string(const char **pp, char *out, size_t out_cap) {
    const char *p = *pp;
    if (*p != '"') return false;
    p++;
    size_t len = 0;
    while (*p && *p != '"') {
        unsigned char c = (unsigned char)*p++;
        if (c == '\\') {
            if (!*p) return false;
            char esc = *p++;
            switch (esc) {
                case '"':  c = '"'; break;
                case '\\': c = '\\'; break;
                case '/':  c = '/'; break;
                case 'b':  c = '\b'; break;
                case 'f':  c = '\f'; break;
                case 'n':  c = '\n'; break;
                case 'r':  c = '\r'; break;
                case 't':  c = '\t'; break;
                case 'u': {
                    unsigned int cp = 0;
                    for (int i = 0; i < 4; i++) {
                        if (!isxdigit((unsigned char)p[i])) return false;
                        cp <<= 4;
                        char h = p[i];
                        if (h >= '0' && h <= '9') cp |= (unsigned int)(h - '0');
                        else if (h >= 'a' && h <= 'f') cp |= (unsigned int)(h - 'a' + 10);
                        else cp |= (unsigned int)(h - 'A' + 10);
                    }
                    p += 4;
                    if (cp < 0x80) {
                        if (out && len + 1 < out_cap) out[len++] = (char)cp;
                    } else if (cp < 0x800) {
                        if (out && len + 2 < out_cap) {
                            out[len++] = (char)(0xC0 | (cp >> 6));
                            out[len++] = (char)(0x80 | (cp & 0x3F));
                        }
                    } else {
                        if (out && len + 3 < out_cap) {
                            out[len++] = (char)(0xE0 | (cp >> 12));
                            out[len++] = (char)(0x80 | ((cp >> 6) & 0x3F));
                            out[len++] = (char)(0x80 | (cp & 0x3F));
                        }
                    }
                    continue;
                }
                default:
                    c = (unsigned char)esc;
                    break;
            }
        }
        if (out && len + 1 < out_cap) out[len++] = (char)c;
    }
    if (*p != '"') return false;
    p++;
    if (out && out_cap > 0) out[len] = '\0';
    *pp = p;
    return true;
}

static bool json_read_uint64(const char **pp, uint64_t *out_val) {
    const char *p = *pp;
    if (!isdigit((unsigned char)*p)) return false;
    uint64_t v = 0;
    while (isdigit((unsigned char)*p)) {
        v = v * 10 + (uint64_t)(*p - '0');
        p++;
    }
    *out_val = v;
    *pp = p;
    return true;
}

static bool json_skip_value(const char **pp);

static bool json_skip_container(const char **pp, char open_ch, char close_ch) {
    const char *p = *pp;
    if (*p != open_ch) return false;
    p++;
    json_skip_ws(&p);
    if (*p == close_ch) {
        *pp = p + 1;
        return true;
    }
    while (*p) {
        if (open_ch == '{') {
            if (!json_read_string(&p, NULL, 0)) return false;
            json_skip_ws(&p);
            if (*p != ':') return false;
            p++;
            json_skip_ws(&p);
        }
        if (!json_skip_value(&p)) return false;
        json_skip_ws(&p);
        if (*p == ',') {
            p++;
            json_skip_ws(&p);
            continue;
        }
        if (*p == close_ch) {
            *pp = p + 1;
            return true;
        }
        return false;
    }
    return false;
}

static bool json_skip_value(const char **pp) {
    const char *p = *pp;
    json_skip_ws(&p);
    if (!*p) return false;
    if (*p == '"') {
        if (!json_read_string(&p, NULL, 0)) return false;
    } else if (*p == '{') {
        if (!json_skip_container(&p, '{', '}')) return false;
    } else if (*p == '[') {
        if (!json_skip_container(&p, '[', ']')) return false;
    } else if (strncmp(p, "true", 4) == 0) {
        p += 4;
    } else if (strncmp(p, "false", 5) == 0) {
        p += 5;
    } else if (strncmp(p, "null", 4) == 0) {
        p += 4;
    } else if (*p == '-' || isdigit((unsigned char)*p)) {
        if (*p == '-') p++;
        while (isdigit((unsigned char)*p)) p++;
        if (*p == '.') { p++; while (isdigit((unsigned char)*p)) p++; }
        if (*p == 'e' || *p == 'E') {
            p++;
            if (*p == '+' || *p == '-') p++;
            while (isdigit((unsigned char)*p)) p++;
        }
    } else {
        return false;
    }
    *pp = p;
    return true;
}

typedef bool (*asset_match_fn)(const char *asset_name);

static bool match_ue4ss_zip(const char *name) {
    /* Accept UE4SS_v4.0.0.zip, UE4SS_v3.0.1.zip, etc.; skip zDEV-*, zCustomGameConfigs*, source zips */
    if (fc_strncasecmp(name, "UE4SS_v", 7) != 0) return false;
    if (!fc_ends_with_ci(name, ".zip")) return false;
    return true;
}

static bool match_mod_zip(const char *name) {
    if (fc_strncasecmp(name, "FPSChess4P", 10) != 0) return false;
    if (!fc_ends_with_ci(name, ".zip")) return false;
    return true;
}

static bool parse_github_release_json(
    const char *json_text,
    asset_match_fn matcher,
    fc_release_asset_t *out_asset
) {
    if (!json_text || !out_asset) return false;
    memset(out_asset, 0, sizeof(*out_asset));

    const char *p = json_text;
    if ((unsigned char)p[0] == 0xEF && (unsigned char)p[1] == 0xBB && (unsigned char)p[2] == 0xBF) {
        p += 3;
    }
    json_skip_ws(&p);
    if (*p != '{') return false;
    p++;

    char tag[FC_MAX_TAG_UTF8] = {0};
    bool found_asset = false;
    char key[128];

    while (*p) {
        json_skip_ws(&p);
        if (*p == '}') break;
        if (!json_read_string(&p, key, sizeof(key))) return false;
        json_skip_ws(&p);
        if (*p != ':') return false;
        p++;
        json_skip_ws(&p);

        if (strcmp(key, "tag_name") == 0 && *p == '"') {
            if (!json_read_string(&p, tag, sizeof(tag))) return false;
        } else if (strcmp(key, "assets") == 0 && *p == '[') {
            p++;
            json_skip_ws(&p);
            while (*p && *p != ']') {
                if (*p != '{') {
                    if (!json_skip_value(&p)) return false;
                } else {
                    p++;
                    char aname[256] = {0};
                    char aurl[FC_MAX_URL_UTF8] = {0};
                    uint64_t asize = 0;
                    char akey[128];
                    while (*p) {
                        json_skip_ws(&p);
                        if (*p == '}') { p++; break; }
                        if (!json_read_string(&p, akey, sizeof(akey))) return false;
                        json_skip_ws(&p);
                        if (*p != ':') return false;
                        p++;
                        json_skip_ws(&p);
                        if (strcmp(akey, "name") == 0 && *p == '"') {
                            if (!json_read_string(&p, aname, sizeof(aname))) return false;
                        } else if (strcmp(akey, "browser_download_url") == 0 && *p == '"') {
                            if (!json_read_string(&p, aurl, sizeof(aurl))) return false;
                        } else if (strcmp(akey, "size") == 0 && isdigit((unsigned char)*p)) {
                            if (!json_read_uint64(&p, &asize)) return false;
                        } else {
                            if (!json_skip_value(&p)) return false;
                        }
                        json_skip_ws(&p);
                        if (*p == ',') p++;
                    }
                    if (!found_asset && aname[0] && aurl[0] && matcher(aname) &&
                        strncmp(aurl, "https://", 8) == 0) {
                        snprintf(out_asset->asset_name, sizeof(out_asset->asset_name), "%s", aname);
                        snprintf(out_asset->download_url, sizeof(out_asset->download_url), "%s", aurl);
                        out_asset->size_bytes = asize;
                        found_asset = true;
                    }
                }
                json_skip_ws(&p);
                if (*p == ',') {
                    p++;
                    json_skip_ws(&p);
                }
            }
            if (*p == ']') p++;
        } else {
            if (!json_skip_value(&p)) return false;
        }
        json_skip_ws(&p);
        if (*p == ',') p++;
    }

    if (found_asset) {
        snprintf(out_asset->tag, sizeof(out_asset->tag), "%s", tag);
    }
    return found_asset;
}

bool fc_find_ue4ss_release_asset(const char *json_text, fc_release_asset_t *out_asset) {
    return parse_github_release_json(json_text, match_ue4ss_zip, out_asset);
}

bool fc_find_mod_release_asset(const char *json_text, fc_release_asset_t *out_asset) {
    return parse_github_release_json(json_text, match_mod_zip, out_asset);
}

/* -------------------------------------------------------------------------
 * ZIP path sanitization & extraction (miniz)
 * ------------------------------------------------------------------------- */

bool fc_sanitize_zip_relpath(const char *raw_name, char *out_clean, size_t out_cap) {
    if (!raw_name || !out_clean || out_cap == 0) return false;
    out_clean[0] = '\0';

    /* Reject absolute paths & Windows drive-letter paths */
    if (raw_name[0] == '/' || raw_name[0] == '\\') return false;
    if (isalpha((unsigned char)raw_name[0]) && raw_name[1] == ':') return false;

    char tmp[FC_MAX_PATH_UTF8];
    size_t len = 0;

    const char *p = raw_name;
    while (*p) {
        unsigned char c = (unsigned char)*p++;
        if (c < 0x20 || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|' || c == ':') {
            return false;
        }
        if (c == '\\') c = '/';
        if (c == '/' && len > 0 && tmp[len - 1] == '/') continue;
        if (len + 1 >= sizeof(tmp)) return false;
        tmp[len++] = (char)c;
    }
    tmp[len] = '\0';

    /* Validate segments & drop harmless "." segments */
    size_t out_len = 0;
    const char *seg = tmp;
    while (*seg) {
        const char *slash = strchr(seg, '/');
        size_t slen = slash ? (size_t)(slash - seg) : strlen(seg);
        if (slen == 0) {
            if (!slash) break;
            seg = slash + 1;
            continue;
        }
        if (slen == 2 && seg[0] == '.' && seg[1] == '.') {
            return false; /* Zip Slip blocked */
        }
        if (!(slen == 1 && seg[0] == '.')) {
            /* Disallow trailing dot or space in Windows path components */
            if (seg[slen - 1] == ' ' || seg[slen - 1] == '.') {
                return false;
            }
            if (out_len > 0) {
                if (out_len + 1 >= out_cap) return false;
                out_clean[out_len++] = '/';
            }
            if (out_len + slen >= out_cap) return false;
            memcpy(out_clean + out_len, seg, slen);
            out_len += slen;
        }
        if (!slash) break;
        seg = slash + 1;
    }

    out_clean[out_len] = '\0';
    return out_len > 0;
}

bool fc_match_mod_entry(const char *raw_name, char *out_rel, size_t out_cap) {
    char clean[FC_MAX_PATH_UTF8];
    if (!fc_sanitize_zip_relpath(raw_name, clean, sizeof(clean))) return false;

    const char *prefix1 = "Mods/FPSChess4P/";
    const char *prefix2 = "FPSChess4P/";
    const char *sub = NULL;

    if (fc_strncasecmp(clean, prefix1, strlen(prefix1)) == 0) {
        sub = clean + strlen(prefix1);
    } else if (fc_strncasecmp(clean, prefix2, strlen(prefix2)) == 0) {
        sub = clean + strlen(prefix2);
    } else {
        /* Look for "<top_dir>/Mods/FPSChess4P/..." (GitHub archive layout) or ".../Mods/FPSChess4P/..." */
        const char *slash = strchr(clean, '/');
        while (slash) {
            const char *after = slash + 1;
            if (fc_strncasecmp(after, prefix1, strlen(prefix1)) == 0) {
                sub = after + strlen(prefix1);
                break;
            }
            if (fc_strncasecmp(after, prefix2, strlen(prefix2)) == 0 && slash == strchr(clean, '/')) {
                sub = after + strlen(prefix2);
                break;
            }
            slash = strchr(after, '/');
        }
    }

    if (!sub || *sub == '\0') return false;
    if (strlen(sub) + 1 > out_cap) return false;
    strcpy(out_rel, sub);
    return true;
}

bool fc_zip_contains_mod(const uint8_t *zip_data, size_t zip_size) {
    if (!zip_data || zip_size < 22) return false;
    mz_zip_archive zip;
    memset(&zip, 0, sizeof(zip));
    if (!mz_zip_reader_init_mem(&zip, zip_data, zip_size, 0)) {
        return false;
    }

    bool found_main = false;
    mz_uint count = mz_zip_reader_get_num_files(&zip);
    for (mz_uint i = 0; i < count; i++) {
        if (mz_zip_reader_is_file_a_directory(&zip, i)) continue;
        char fname[FC_MAX_PATH_UTF8];
        mz_uint n = mz_zip_reader_get_filename(&zip, i, fname, (mz_uint)sizeof(fname));
        if (n == 0 || n >= sizeof(fname)) continue;
        char rel[FC_MAX_PATH_UTF8];
        if (fc_match_mod_entry(fname, rel, sizeof(rel))) {
            if (fc_strcasecmp(rel, "Scripts/main.lua") == 0) {
                found_main = true;
                break;
            }
        }
    }
    mz_zip_reader_end(&zip);
    return found_main;
}

static bool is_excluded_mod_file(const char *rel, bool preserve_user_config) {
    if (fc_strcasecmp(rel, "diagnostic_dump.txt") == 0) return true;
    if (preserve_user_config && fc_strcasecmp(rel, "user_config.lua") == 0) return true;
    if (fc_ends_with_ci(rel, ".log") || fc_ends_with_ci(rel, "/.DS_Store") ||
        fc_strcasecmp(rel, ".DS_Store") == 0 || fc_strcasecmp(rel, "Thumbs.db") == 0) {
        return true;
    }
    return false;
}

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
) {
    if (out_stats) memset(out_stats, 0, sizeof(*out_stats));
    if (!zip_data || zip_size < 22 || !write_cb) {
        fc_set_err(err_buf, err_cap, "Некорректный ZIP-архив мода.");
        return false;
    }

    mz_zip_archive zip;
    memset(&zip, 0, sizeof(zip));
    if (!mz_zip_reader_init_mem(&zip, zip_data, zip_size, 0)) {
        fc_set_err(err_buf, err_cap, "Не удалось открыть ZIP-архив мода (файл повреждён).");
        return false;
    }

    mz_uint count = mz_zip_reader_get_num_files(&zip);
    size_t total_mod_files = 0;
    bool has_main_lua = false;

    for (mz_uint i = 0; i < count; i++) {
        if (mz_zip_reader_is_file_a_directory(&zip, i)) continue;
        char fname[FC_MAX_PATH_UTF8];
        mz_uint n = mz_zip_reader_get_filename(&zip, i, fname, (mz_uint)sizeof(fname));
        if (n == 0 || n >= sizeof(fname)) continue;
        char rel[FC_MAX_PATH_UTF8];
        if (fc_match_mod_entry(fname, rel, sizeof(rel))) {
            if (fc_strcasecmp(rel, "Scripts/main.lua") == 0) has_main_lua = true;
            total_mod_files++;
        }
    }

    if (!has_main_lua || total_mod_files == 0) {
        mz_zip_reader_end(&zip);
        fc_set_err(err_buf, err_cap, "В архиве не найдена папка Mods/FPSChess4P (отсутствует Scripts/main.lua).");
        return false;
    }

    size_t done = 0;
    bool ok = true;
    for (mz_uint i = 0; i < count; i++) {
        if (mz_zip_reader_is_file_a_directory(&zip, i)) continue;
        char fname[FC_MAX_PATH_UTF8];
        mz_uint n = mz_zip_reader_get_filename(&zip, i, fname, (mz_uint)sizeof(fname));
        if (n == 0 || n >= sizeof(fname)) continue;

        char rel[FC_MAX_PATH_UTF8];
        if (!fc_match_mod_entry(fname, rel, sizeof(rel))) continue;

        done++;
        if (is_excluded_mod_file(rel, preserve_user_config)) {
            if (out_stats) out_stats->files_skipped++;
            continue;
        }

        mz_zip_archive_file_stat st;
        if (!mz_zip_reader_file_stat(&zip, i, &st)) {
            fc_set_err(err_buf, err_cap, "Ошибка чтения заголовка файла в ZIP-архиве мода.");
            ok = false;
            break;
        }
        /* Sanity cap against zip bombs (single mod script/asset <= 32 MB) */
        if (st.m_uncomp_size > 32ULL * 1024ULL * 1024ULL) {
            fc_set_err(err_buf, err_cap, "Слишком большой файл внутри архива мода (> 32 МБ).");
            ok = false;
            break;
        }

        size_t out_size = 0;
        uint8_t *buf = NULL;
        if (st.m_uncomp_size > 0) {
            buf = (uint8_t *)mz_zip_reader_extract_to_heap(&zip, i, &out_size, 0);
            if (!buf) {
                snprintf(err_buf, err_cap, "Ошибка распаковки файла: %s", rel);
                ok = false;
                break;
            }
        }

        static const uint8_t empty_byte = 0;
        bool wrote = write_cb(rel, buf ? buf : &empty_byte, out_size, userdata, err_buf, err_cap);
        if (buf) mz_free(buf);
        if (!wrote) {
            ok = false;
            break;
        }

        if (out_stats) {
            out_stats->files_extracted++;
            out_stats->bytes_written += out_size;
        }
        if (progress_cb && !progress_cb(done, total_mod_files, rel, userdata)) {
            fc_set_err(err_buf, err_cap, "Установка отменена пользователем.");
            ok = false;
            break;
        }
    }

    mz_zip_reader_end(&zip);
    return ok;
}

static bool is_ue4ss_user_config(const char *rel) {
    return (
        fc_strcasecmp(rel, "UE4SS-settings.ini") == 0 ||
        fc_strcasecmp(rel, "ue4ss/UE4SS-settings.ini") == 0 ||
        fc_strcasecmp(rel, "Mods/mods.txt") == 0 ||
        fc_strcasecmp(rel, "ue4ss/Mods/mods.txt") == 0 ||
        fc_strcasecmp(rel, "Mods/mods.json") == 0 ||
        fc_strcasecmp(rel, "ue4ss/Mods/mods.json") == 0
    );
}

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
) {
    if (out_stats) memset(out_stats, 0, sizeof(*out_stats));
    if (!zip_data || zip_size < 22 || !write_cb) {
        fc_set_err(err_buf, err_cap, "Некорректный ZIP-архив RE-UE4SS.");
        return false;
    }

    mz_zip_archive zip;
    memset(&zip, 0, sizeof(zip));
    if (!mz_zip_reader_init_mem(&zip, zip_data, zip_size, 0)) {
        fc_set_err(err_buf, err_cap, "Не удалось открыть ZIP-архив RE-UE4SS.");
        return false;
    }

    mz_uint count = mz_zip_reader_get_num_files(&zip);
    size_t total_files = 0;
    fc_ue4ss_layout_t layout = FC_UE4SS_NONE;

    for (mz_uint i = 0; i < count; i++) {
        if (mz_zip_reader_is_file_a_directory(&zip, i)) continue;
        char fname[FC_MAX_PATH_UTF8];
        mz_uint n = mz_zip_reader_get_filename(&zip, i, fname, (mz_uint)sizeof(fname));
        if (n == 0 || n >= sizeof(fname)) {
            mz_zip_reader_end(&zip);
            fc_set_err(err_buf, err_cap, "Слишком длинный путь в архиве RE-UE4SS.");
            return false;
        }
        char clean[FC_MAX_PATH_UTF8];
        if (!fc_sanitize_zip_relpath(fname, clean, sizeof(clean))) {
            mz_zip_reader_end(&zip);
            snprintf(err_buf, err_cap, "Небезопасный путь в архиве RE-UE4SS: %s", fname);
            return false;
        }
        if (fc_strcasecmp(clean, "ue4ss/UE4SS.dll") == 0) {
            layout = FC_UE4SS_V4_SUBDIR;
        } else if (fc_strcasecmp(clean, "UE4SS.dll") == 0 && layout == FC_UE4SS_NONE) {
            layout = FC_UE4SS_V3_ROOT;
        }
        total_files++;
    }

    if (layout == FC_UE4SS_NONE) {
        mz_zip_reader_end(&zip);
        fc_set_err(err_buf, err_cap, "В архиве RE-UE4SS не найден файл UE4SS.dll.");
        return false;
    }

    if (out_stats) out_stats->detected_ue4ss_layout = layout;

    size_t done = 0;
    bool ok = true;
    for (mz_uint i = 0; i < count; i++) {
        if (mz_zip_reader_is_file_a_directory(&zip, i)) continue;
        char fname[FC_MAX_PATH_UTF8];
        mz_zip_reader_get_filename(&zip, i, fname, (mz_uint)sizeof(fname));
        char clean[FC_MAX_PATH_UTF8];
        if (!fc_sanitize_zip_relpath(fname, clean, sizeof(clean))) {
            ok = false;
            break;
        }
        done++;

        if (preserve_existing_configs && exists_cb && is_ue4ss_user_config(clean) &&
            exists_cb(clean, userdata)) {
            if (out_stats) out_stats->files_skipped++;
            if (progress_cb && !progress_cb(done, total_files, clean, userdata)) {
                fc_set_err(err_buf, err_cap, "Установка отменена пользователем.");
                ok = false;
                break;
            }
            continue;
        }

        mz_zip_archive_file_stat st;
        if (!mz_zip_reader_file_stat(&zip, i, &st)) {
            fc_set_err(err_buf, err_cap, "Ошибка чтения записи RE-UE4SS ZIP.");
            ok = false;
            break;
        }
        if (st.m_uncomp_size > 256ULL * 1024ULL * 1024ULL) {
            fc_set_err(err_buf, err_cap, "Слишком большой файл в архиве RE-UE4SS.");
            ok = false;
            break;
        }

        size_t out_size = 0;
        uint8_t *buf = NULL;
        if (st.m_uncomp_size > 0) {
            buf = (uint8_t *)mz_zip_reader_extract_to_heap(&zip, i, &out_size, 0);
            if (!buf) {
                snprintf(err_buf, err_cap, "Ошибка распаковки RE-UE4SS: %s", clean);
                ok = false;
                break;
            }
        }

        static const uint8_t empty_byte = 0;
        bool wrote = write_cb(clean, buf ? buf : &empty_byte, out_size, userdata, err_buf, err_cap);
        if (buf) mz_free(buf);
        if (!wrote) {
            ok = false;
            break;
        }

        if (out_stats) {
            out_stats->files_extracted++;
            out_stats->bytes_written += out_size;
        }
        if (progress_cb && !progress_cb(done, total_files, clean, userdata)) {
            fc_set_err(err_buf, err_cap, "Установка отменена пользователем.");
            ok = false;
            break;
        }
    }

    mz_zip_reader_end(&zip);
    return ok;
}

/* -------------------------------------------------------------------------
 * mods.txt & mods.json updaters
 * ------------------------------------------------------------------------- */

static bool line_matches_mod_txt(const char *line, size_t len, const char *mod_name) {
    size_t i = 0;
    while (i < len && (line[i] == ' ' || line[i] == '\t')) i++;
    size_t mlen = strlen(mod_name);
    if (len - i < mlen || fc_strncasecmp(line + i, mod_name, mlen) != 0) return false;
    i += mlen;
    while (i < len && (line[i] == ' ' || line[i] == '\t')) i++;
    if (i >= len || line[i] != ':') return false;
    i++;
    while (i < len && (line[i] == ' ' || line[i] == '\t')) i++;
    if (i >= len || (line[i] != '0' && line[i] != '1')) return false;
    i++;
    while (i < len && (line[i] == ' ' || line[i] == '\t')) i++;
    return (i == len);
}

static bool line_is_keybinds_comment(const char *line, size_t len) {
    size_t i = 0;
    while (i < len && (line[i] == ' ' || line[i] == '\t')) i++;
    if (i >= len || line[i] != ';') return false;
    /* Match default RE-UE4SS header: "; Built-in keybinds, do not move up!" */
    for (; i + 17 <= len; i++) {
        if (fc_strncasecmp(line + i, "built-in keybinds", 17) == 0) return true;
    }
    return false;
}

char *fc_update_mods_txt(const char *input_utf8, const char *mod_name, bool enable) {
    if (!mod_name || !*mod_name) return NULL;
    const char *src = input_utf8 ? input_utf8 : "";

    /* Detect line ending style (default CRLF on Windows files) */
    const char *eol = (strstr(src, "\r\n") != NULL || *src == '\0') ? "\r\n" : "\n";

    /* Preserve optional UTF-8 BOM only by skipping during match */
    bool has_bom = (
        (unsigned char)src[0] == 0xEF &&
        (unsigned char)src[1] == 0xBB &&
        (unsigned char)src[2] == 0xBF
    );
    if (has_bom) src += 3;

    fc_sbuf_t sb;
    sb_init(&sb, strlen(src) + 128);

    bool written_mod = false;
    bool target_is_keybinds = (fc_strcasecmp(mod_name, "Keybinds") == 0);
    const char *p = src;
    while (*p) {
        const char *nl = strchr(p, '\n');
        size_t raw_len = nl ? (size_t)(nl - p) : strlen(p);
        size_t clean_len = raw_len;
        if (clean_len > 0 && p[clean_len - 1] == '\r') clean_len--;

        if (line_matches_mod_txt(p, clean_len, mod_name)) {
            if (enable && !written_mod) {
                sb_append(&sb, mod_name);
                sb_append(&sb, " : 1");
                sb_append(&sb, eol);
                written_mod = true;
            }
            /* Skip duplicates, misplaced entries below Keybinds, or remove when !enable */
        } else {
            /* UE4SS requires user mods to be placed ABOVE `Keybinds : 1` */
            if (enable && !written_mod && !target_is_keybinds &&
                (line_is_keybinds_comment(p, clean_len) || line_matches_mod_txt(p, clean_len, "Keybinds"))) {
                sb_append(&sb, mod_name);
                sb_append(&sb, " : 1");
                sb_append(&sb, eol);
                written_mod = true;
            }
            sb_append_n(&sb, p, clean_len);
            if (nl || enable) sb_append(&sb, eol);
        }

        if (!nl) break;
        p = nl + 1;
    }

    if (enable && !written_mod) {
        if (sb.len > 0 && sb.data[sb.len - 1] != '\n') {
            sb_append(&sb, eol);
        }
        sb_append(&sb, mod_name);
        sb_append(&sb, " : 1");
        sb_append(&sb, eol);
    }

    if (sb.oom) {
        free(sb.data);
        return NULL;
    }
    return sb.data;
}

typedef struct {
    char name[256];
    bool enabled;
} fc_mod_json_entry_t;

static void sb_append_json_escaped(fc_sbuf_t *sb, const char *s) {
    sb_append_char(sb, '"');
    for (; *s; s++) {
        unsigned char c = (unsigned char)*s;
        if (c == '"') sb_append(sb, "\\\"");
        else if (c == '\\') sb_append(sb, "\\\\");
        else if (c == '\n') sb_append(sb, "\\n");
        else if (c == '\r') sb_append(sb, "\\r");
        else if (c == '\t') sb_append(sb, "\\t");
        else sb_append_char(sb, (char)c);
    }
    sb_append_char(sb, '"');
}

char *fc_update_mods_json(const char *input_utf8, const char *mod_name, bool enable) {
    if (!input_utf8 || !mod_name || !*mod_name) return NULL;
    const char *p = input_utf8;
    if ((unsigned char)p[0] == 0xEF && (unsigned char)p[1] == 0xBB && (unsigned char)p[2] == 0xBF) {
        p += 3;
    }
    json_skip_ws(&p);
    if (*p != '[') return NULL;
    p++;

    fc_mod_json_entry_t *entries = NULL;
    size_t count = 0;
    size_t cap = 0;
    bool found = false;

    json_skip_ws(&p);
    while (*p && *p != ']') {
        if (*p != '{') {
            free(entries);
            return NULL;
        }
        p++;
        fc_mod_json_entry_t item;
        memset(&item, 0, sizeof(item));
        bool has_name = false;
        char key[128];

        while (*p) {
            json_skip_ws(&p);
            if (*p == '}') { p++; break; }
            if (!json_read_string(&p, key, sizeof(key))) { free(entries); return NULL; }
            json_skip_ws(&p);
            if (*p != ':') { free(entries); return NULL; }
            p++;
            json_skip_ws(&p);

            if (strcmp(key, "mod_name") == 0 && *p == '"') {
                if (!json_read_string(&p, item.name, sizeof(item.name))) { free(entries); return NULL; }
                has_name = true;
            } else if (strcmp(key, "mod_enabled") == 0) {
                if (strncmp(p, "true", 4) == 0) { item.enabled = true; p += 4; }
                else if (strncmp(p, "false", 5) == 0) { item.enabled = false; p += 5; }
                else { free(entries); return NULL; }
            } else {
                if (!json_skip_value(&p)) { free(entries); return NULL; }
            }
            json_skip_ws(&p);
            if (*p == ',') p++;
        }

        if (has_name) {
            if (fc_strcasecmp(item.name, mod_name) == 0) {
                if (enable && !found) {
                    item.enabled = true;
                    found = true;
                } else {
                    goto next_item;
                }
            }
            if (count == cap) {
                size_t new_cap = cap == 0 ? 16 : cap * 2;
                fc_mod_json_entry_t *tmp = (fc_mod_json_entry_t *)realloc(entries, new_cap * sizeof(*tmp));
                if (!tmp) { free(entries); return NULL; }
                entries = tmp;
                cap = new_cap;
            }
            entries[count++] = item;
        }
next_item:
        json_skip_ws(&p);
        if (*p == ',') {
            p++;
            json_skip_ws(&p);
        }
    }

    if (*p != ']') {
        free(entries);
        return NULL;
    }

    if (enable && !found) {
        if (count == cap) {
            size_t new_cap = cap == 0 ? 16 : cap * 2;
            fc_mod_json_entry_t *tmp = (fc_mod_json_entry_t *)realloc(entries, new_cap * sizeof(*tmp));
            if (!tmp) { free(entries); return NULL; }
            entries = tmp;
            cap = new_cap;
        }
        memset(&entries[count], 0, sizeof(entries[count]));
        snprintf(entries[count].name, sizeof(entries[count].name), "%s", mod_name);
        entries[count].enabled = true;
        count++;
    }

    fc_sbuf_t sb;
    sb_init(&sb, 128 + count * 80);
    sb_append(&sb, "[\r\n");
    for (size_t i = 0; i < count; i++) {
        sb_append(&sb, "    {\r\n");
        sb_append(&sb, "        \"mod_name\": ");
        sb_append_json_escaped(&sb, entries[i].name);
        sb_append(&sb, ",\r\n");
        sb_append(&sb, "        \"mod_enabled\": ");
        sb_append(&sb, entries[i].enabled ? "true" : "false");
        sb_append(&sb, "\r\n    }");
        if (i + 1 < count) sb_append_char(&sb, ',');
        sb_append(&sb, "\r\n");
    }
    sb_append(&sb, "]\r\n");
    free(entries);

    if (sb.oom) {
        free(sb.data);
        return NULL;
    }
    return sb.data;
}

void fc_format_bytes(uint64_t bytes, char *out_buf, size_t out_cap) {
    if (!out_buf || out_cap == 0) return;
    if (bytes >= 1024ULL * 1024ULL) {
        snprintf(out_buf, out_cap, "%.2f МБ", (double)bytes / (1024.0 * 1024.0));
    } else if (bytes >= 1024ULL) {
        snprintf(out_buf, out_cap, "%.1f КБ", (double)bytes / 1024.0);
    } else {
        snprintf(out_buf, out_cap, "%llu Б", (unsigned long long)bytes);
    }
}
