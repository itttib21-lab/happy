/* Host-side automated unit & integration tests for installer/core.c (runs on Linux gcc). */

#include "core.h"

#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int g_passed = 0;
static int g_failed = 0;

#define EXPECT_TRUE(cond, msg) do { \
    if (!(cond)) { \
        fprintf(stderr, "  [FAIL] %s (line %d): %s\n", __func__, __LINE__, (msg)); \
        g_failed++; \
        return; \
    } \
} while (0)

#define EXPECT_STREQ(a, b, msg) do { \
    if (strcmp((a), (b)) != 0) { \
        fprintf(stderr, "  [FAIL] %s (line %d): %s (got '%s', expected '%s')\n", \
                __func__, __LINE__, (msg), (a), (b)); \
        g_failed++; \
        return; \
    } \
} while (0)

#define RUN_TEST(fn) do { \
    int before = g_failed; \
    fn(); \
    if (g_failed == before) { \
        printf("  [PASS] %s\n", #fn); \
        g_passed++; \
    } \
} while (0)

static uint8_t *read_file(const char *path, size_t *out_sz) {
    FILE *f = fopen(path, "rb");
    if (!f) return NULL;
    fseek(f, 0, SEEK_END);
    long sz = ftell(f);
    fseek(f, 0, SEEK_SET);
    if (sz < 0) { fclose(f); return NULL; }
    uint8_t *buf = (uint8_t *)malloc((size_t)sz + 1);
    if (!buf) { fclose(f); return NULL; }
    size_t got = fread(buf, 1, (size_t)sz, f);
    fclose(f);
    buf[got] = '\0';
    *out_sz = got;
    return buf;
}

static void test_vdf_modern_and_legacy(void) {
    const char *modern =
        "\xEF\xBB\xBF"
        "\"libraryfolders\"\n"
        "{\n"
        "    \"0\"\n"
        "    {\n"
        "        \"path\"        \"C:\\\\Program Files (x86)\\\\Steam\"\n"
        "        \"label\"       \"\"\n"
        "        \"apps\"\n"
        "        {\n"
        "            \"2021910\"   \"2456789012\"\n"
        "            \"730\"       \"99999\"\n"
        "        }\n"
        "    }\n"
        "    \"1\"\n"
        "    {\n"
        "        \"path\"        \"D:\\\\Games\\\\SteamLibrary\\\\\"\n"
        "        \"apps\" { \"228980\" \"100\" }\n"
        "    }\n"
        "    \"2\"\n"
        "    {\n"
        "        \"path\"        \"d:/games/steamlibrary\"\n"
        "    }\n"
        "}\n";

    fc_string_list_t libs;
    memset(&libs, 0, sizeof(libs));
    size_t added = fc_parse_libraryfolders_vdf(modern, &libs);
    EXPECT_TRUE(added == 2, "deduplicated 2 modern library paths");
    EXPECT_STREQ(libs.paths[0], "C:\\Program Files (x86)\\Steam", "lib 0");
    EXPECT_STREQ(libs.paths[1], "D:\\Games\\SteamLibrary", "lib 1");

    const char *legacy =
        "\"LibraryFolders\"\n"
        "{\n"
        "    \"TimeNextStatsReport\" \"123456\"\n"
        "    \"1\" \"E:\\\\SteamGames\"\n"
        "    \"2\" \"F:\\\\Игры\\\\Steam\"\n"
        "}\n";
    size_t added2 = fc_parse_libraryfolders_vdf(legacy, &libs);
    EXPECT_TRUE(added2 == 2, "parsed 2 legacy numeric library paths");
    EXPECT_STREQ(libs.paths[2], "E:\\SteamGames", "legacy 1");
    EXPECT_STREQ(libs.paths[3], "F:\\Игры\\Steam", "legacy cyrillic 2");
}

static void test_appmanifest_acf(void) {
    const char *acf =
        "\"AppState\"\n"
        "{\n"
        "    \"appid\"      \"2021910\"\n"
        "    \"name\"       \"FPS Chess\"\n"
        "    \"installdir\" \"FPS Chess\"\n"
        "    \"MountedDepots\" { \"installdir\" \"should_ignore\" }\n"
        "}\n";
    char dir[128] = {0};
    EXPECT_TRUE(fc_parse_appmanifest_installdir(acf, dir, sizeof(dir)), "parsed installdir");
    EXPECT_STREQ(dir, "FPS Chess", "exact installdir");

    const char *evil = "\"AppState\" { \"installdir\" \"..\\\\..\\\\Windows\" }";
    EXPECT_TRUE(!fc_parse_appmanifest_installdir(evil, dir, sizeof(dir)), "rejected traversal installdir");
}

static void test_github_release_json_parser(void) {
    const char *ue4ss_json =
        "{"
        "  \"tag_name\": \"v4.0.0\","
        "  \"prerelease\": false,"
        "  \"body\": \"Text with \\\"escaped\\\" quotes and {braces}\","
        "  \"assets\": ["
        "    {\"name\": \"zCustomGameConfigs.zip\", \"size\": 423798, \"browser_download_url\": \"https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/zCustomGameConfigs.zip\"},"
        "    {\"name\": \"zDEV-UE4SS_v4.0.0.zip\", \"size\": 39134774, \"browser_download_url\": \"https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/zDEV-UE4SS_v4.0.0.zip\"},"
        "    {\"name\": \"UE4SS_v4.0.0.zip\", \"size\": 8758673, \"browser_download_url\": \"https:\\/\\/github.com\\/UE4SS-RE\\/RE-UE4SS\\/releases\\/download\\/v4.0.0\\/UE4SS_v4.0.0.zip\"}"
        "  ]"
        "}";
    fc_release_asset_t a;
    EXPECT_TRUE(fc_find_ue4ss_release_asset(ue4ss_json, &a), "found UE4SS_v4.0.0.zip");
    EXPECT_STREQ(a.tag, "v4.0.0", "tag matches");
    EXPECT_STREQ(a.asset_name, "UE4SS_v4.0.0.zip", "skipped zDEV & zCustomGameConfigs");
    EXPECT_STREQ(a.download_url,
                 "https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/UE4SS_v4.0.0.zip",
                 "unescaped URL");
    EXPECT_TRUE(a.size_bytes == 8758673ULL, "size parsed");

    const char *mod_json =
        "{\"tag_name\":\"v1.2.0\",\"assets\":["
        "{\"name\":\"FPSChess4P-Setup.exe\",\"size\":220000,\"browser_download_url\":\"https://github.com/itttib21-lab/happy/releases/download/v1.2.0/FPSChess4P-Setup.exe\"},"
        "{\"name\":\"FPSChess4P-v1.2.0.zip\",\"size\":51234,\"browser_download_url\":\"https://github.com/itttib21-lab/happy/releases/download/v1.2.0/FPSChess4P-v1.2.0.zip\"}"
        "]}";
    fc_release_asset_t m;
    EXPECT_TRUE(fc_find_mod_release_asset(mod_json, &m), "found mod zip asset");
    EXPECT_STREQ(m.asset_name, "FPSChess4P-v1.2.0.zip", "skipped .exe asset");
    EXPECT_STREQ(m.tag, "v1.2.0", "mod tag");

    const char *http_downgrade =
        "{\"tag_name\":\"v9\",\"assets\":[{\"name\":\"UE4SS_v9.0.zip\",\"size\":10,\"browser_download_url\":\"http://evil.example/a.zip\"}]}";
    EXPECT_TRUE(!fc_find_ue4ss_release_asset(http_downgrade, &a), "rejected non-HTTPS asset URL");
}

static void test_zip_slip_and_mod_matching(void) {
    char clean[256];
    EXPECT_TRUE(fc_sanitize_zip_relpath("ue4ss\\Mods/./FPSChess4P/enabled.txt", clean, sizeof(clean)), "valid");
    EXPECT_STREQ(clean, "ue4ss/Mods/FPSChess4P/enabled.txt", "normalized slashes");

    EXPECT_TRUE(!fc_sanitize_zip_relpath("../evil.dll", clean, sizeof(clean)), "blocked leading ..");
    EXPECT_TRUE(!fc_sanitize_zip_relpath("ue4ss/../../Windows/evil.dll", clean, sizeof(clean)), "blocked nested ..");
    EXPECT_TRUE(!fc_sanitize_zip_relpath("/etc/passwd", clean, sizeof(clean)), "blocked abs unix path");
    EXPECT_TRUE(!fc_sanitize_zip_relpath("\\\\server\\share\\x", clean, sizeof(clean)), "blocked UNC path");
    EXPECT_TRUE(!fc_sanitize_zip_relpath("C:\\Windows\\system32\\x.dll", clean, sizeof(clean)), "blocked drive letter");
    EXPECT_TRUE(!fc_sanitize_zip_relpath("foo/bar:stream", clean, sizeof(clean)), "blocked NTFS ADS colon");
    EXPECT_TRUE(!fc_sanitize_zip_relpath("foo/bad.", clean, sizeof(clean)), "blocked trailing dot");

    char rel[256];
    EXPECT_TRUE(fc_match_mod_entry("Mods/FPSChess4P/Scripts/main.lua", rel, sizeof(rel)), "direct Mods/");
    EXPECT_STREQ(rel, "Scripts/main.lua", "stripped Mods/FPSChess4P/");

    EXPECT_TRUE(fc_match_mod_entry("happy-main/Mods/FPSChess4P/Scripts/core/chess_rules.lua", rel, sizeof(rel)), "github archive");
    EXPECT_STREQ(rel, "Scripts/core/chess_rules.lua", "stripped github repo prefix");

    EXPECT_TRUE(fc_match_mod_entry("happy-arena-68c2d862-happy/Mods/FPSChess4P/enabled.txt", rel, sizeof(rel)), "branch archive");
    EXPECT_STREQ(rel, "enabled.txt", "stripped branch prefix");

    EXPECT_TRUE(fc_match_mod_entry("FPSChess4P/mod.json", rel, sizeof(rel)), "flat release zip");
    EXPECT_STREQ(rel, "mod.json", "stripped FPSChess4P/");

    EXPECT_TRUE(!fc_match_mod_entry("happy-main/README.md", rel, sizeof(rel)), "ignored README");
    EXPECT_TRUE(!fc_match_mod_entry("happy-main/Mods/OtherMod/Scripts/main.lua", rel, sizeof(rel)), "ignored other mod");
}

static void test_mods_txt_update(void) {
    const char *initial =
        "CheatManagerEnablerMod : 1\r\n"
        "ActorDumperMod : 0\r\n"
        "; comment line\r\n";

    char *enabled = fc_update_mods_txt(initial, "FPSChess4P", true);
    EXPECT_TRUE(enabled != NULL, "enabled non-null");
    EXPECT_TRUE(strstr(enabled, "FPSChess4P : 1\r\n") != NULL, "added FPSChess4P : 1");
    EXPECT_TRUE(strstr(enabled, "CheatManagerEnablerMod : 1\r\n") != NULL, "kept existing mod");

    /* Re-enabling an already disabled duplicate line deduplicates & turns into 1 */
    const char *dup =
        "FPSChess4P : 0\n"
        "OtherMod : 1\n"
        "  fpschess4p:0  \n";
    char *fixed = fc_update_mods_txt(dup, "FPSChess4P", true);
    EXPECT_STREQ(fixed, "FPSChess4P : 1\nOtherMod : 1\n", "deduplicated & enabled");

    /* Disabling removes entry cleanly */
    char *removed = fc_update_mods_txt(enabled, "FPSChess4P", false);
    EXPECT_STREQ(removed, initial, "roundtrip remove matches original");

    /* User mods must always be inserted ABOVE Keybinds : 1 (and relocated if previously below) */
    const char *with_keybinds =
        "CheatManagerEnablerMod : 1\r\n"
        "\r\n"
        "; Built-in keybinds, do not move up!\r\n"
        "Keybinds : 1\r\n";
    char *above = fc_update_mods_txt(with_keybinds, "FPSChess4P", true);
    EXPECT_TRUE(above != NULL, "above non-null");
    const char *pos_mod = strstr(above, "FPSChess4P : 1");
    const char *pos_kb_hdr = strstr(above, "; Built-in keybinds");
    const char *pos_kb = strstr(above, "Keybinds : 1");
    EXPECT_TRUE(pos_mod && pos_kb_hdr && pos_kb && pos_mod < pos_kb_hdr && pos_kb_hdr < pos_kb,
                "inserted FPSChess4P above Keybinds header");

    const char *below_kb =
        "CheatManagerEnablerMod : 1\n"
        "; Built-in keybinds, do not move up!\n"
        "Keybinds : 1\n"
        "FPSChess4P : 1\n";
    char *moved = fc_update_mods_txt(below_kb, "FPSChess4P", true);
    EXPECT_TRUE(moved != NULL, "moved non-null");
    const char *m_first = strstr(moved, "FPSChess4P : 1");
    const char *m_kb = strstr(moved, "Keybinds : 1");
    EXPECT_TRUE(m_first && m_kb && m_first < m_kb, "relocated FPSChess4P above Keybinds");
    EXPECT_TRUE(strstr(m_first + 1, "FPSChess4P") == NULL, "no duplicate below Keybinds");

    free(enabled);
    free(fixed);
    free(removed);
    free(above);
    free(moved);
}

static void test_mods_json_update(void) {
    const char *initial =
        "[\n"
        "  { \"mod_name\": \"ConsoleEnablerMod\", \"mod_enabled\": true },\n"
        "  { \"mod_name\": \"FPSChess4P\", \"mod_enabled\": false }\n"
        "]\n";
    char *on = fc_update_mods_json(initial, "FPSChess4P", true);
    EXPECT_TRUE(on != NULL, "updated mods.json");
    EXPECT_TRUE(strstr(on, "\"mod_name\": \"ConsoleEnablerMod\"") != NULL, "kept ConsoleEnablerMod");
    EXPECT_TRUE(strstr(on, "\"mod_name\": \"FPSChess4P\"") != NULL, "kept FPSChess4P");
    EXPECT_TRUE(strstr(on, "\"mod_enabled\": false") == NULL, "flipped to true");

    char *off = fc_update_mods_json(on, "FPSChess4P", false);
    EXPECT_TRUE(off != NULL, "removed from mods.json");
    EXPECT_TRUE(strstr(off, "FPSChess4P") == NULL, "FPSChess4P removed");
    EXPECT_TRUE(strstr(off, "ConsoleEnablerMod") != NULL, "other mod intact");

    char *added = fc_update_mods_json("[]", "FPSChess4P", true);
    EXPECT_TRUE(added != NULL && strstr(added, "\"mod_name\": \"FPSChess4P\"") != NULL, "added to empty []");

    EXPECT_TRUE(fc_update_mods_json("{not_an_array}", "FPSChess4P", true) == NULL, "rejects invalid JSON");

    free(on);
    free(off);
    free(added);
}

typedef struct {
    size_t count;
    bool saw_main_lua;
    bool saw_enabled_txt;
    bool saw_mod_json;
    bool saw_user_config;
    bool skip_ini;
} mem_sink_t;

static bool mem_exists(const char *rel, void *ud) {
    mem_sink_t *s = (mem_sink_t *)ud;
    return s->skip_ini && (strcmp(rel, "ue4ss/UE4SS-settings.ini") == 0);
}

static bool mem_write(const char *rel, const uint8_t *data, size_t size, void *ud, char *err, size_t err_cap) {
    (void)data; (void)err; (void)err_cap;
    mem_sink_t *s = (mem_sink_t *)ud;
    s->count++;
    if (strcmp(rel, "Scripts/main.lua") == 0 && size > 100) s->saw_main_lua = true;
    if (strcmp(rel, "enabled.txt") == 0) s->saw_enabled_txt = true;
    if (strcmp(rel, "mod.json") == 0 && size > 50) s->saw_mod_json = true;
    if (strcmp(rel, "user_config.lua") == 0) s->saw_user_config = true;
    return true;
}

static void test_extract_real_embedded_mod_zip(void) {
    size_t sz = 0;
    uint8_t *zip = read_file("installer/embedded_mod.zip", &sz);
    EXPECT_TRUE(zip != NULL && sz > 1024, "loaded installer/embedded_mod.zip");
    EXPECT_TRUE(fc_zip_contains_mod(zip, sz), "zip_contains_mod == true");

    mem_sink_t sink;
    memset(&sink, 0, sizeof(sink));
    fc_extract_stats_t stats;
    char err[256] = {0};
    bool ok = fc_extract_mod_from_zip(zip, sz, true, mem_write, NULL, &sink, &stats, err, sizeof(err));
    free(zip);

    EXPECT_TRUE(ok, "extract succeeded");
    EXPECT_TRUE(stats.files_extracted == 20, "18 lua + enabled.txt + mod.json = 20 files");
    EXPECT_TRUE(sink.saw_main_lua, "extracted Scripts/main.lua");
    EXPECT_TRUE(sink.saw_enabled_txt, "extracted enabled.txt");
    EXPECT_TRUE(sink.saw_mod_json, "extracted mod.json");
    EXPECT_TRUE(!sink.saw_user_config, "no user_config.lua inside zip");
}

static void test_extract_synthetic_ue4ss_and_github_zips(void) {
    /* Verify synthetic zips produced by test harness in /tmp */
    size_t sz = 0;
    uint8_t *uz = read_file("/tmp/fc_test_ue4ss_v4.zip", &sz);
    EXPECT_TRUE(uz != NULL, "loaded synthetic UE4SS v4 zip");

    mem_sink_t sink;
    memset(&sink, 0, sizeof(sink));
    sink.skip_ini = true;
    fc_extract_stats_t stats;
    char err[256] = {0};
    bool ok = fc_extract_ue4ss_from_zip(uz, sz, true, mem_exists, mem_write, NULL, &sink, &stats, err, sizeof(err));
    free(uz);
    EXPECT_TRUE(ok, "UE4SS v4 extract succeeded");
    EXPECT_TRUE(stats.detected_ue4ss_layout == FC_UE4SS_V4_SUBDIR, "detected v4 ue4ss/ subdir layout");
    EXPECT_TRUE(stats.files_skipped == 1, "preserved existing ue4ss/UE4SS-settings.ini");

    /* Verify Zip Slip archive gets hard-rejected */
    uint8_t *evil = read_file("/tmp/fc_test_zipslip.zip", &sz);
    EXPECT_TRUE(evil != NULL, "loaded synthetic zipslip zip");
    memset(&sink, 0, sizeof(sink));
    ok = fc_extract_ue4ss_from_zip(evil, sz, true, NULL, mem_write, NULL, &sink, &stats, err, sizeof(err));
    free(evil);
    EXPECT_TRUE(!ok && sink.count == 0, "rejected Zip Slip archive BEFORE writing any file");

    /* Verify GitHub codeload branch archive layout (happy-main/Mods/FPSChess4P/...) */
    uint8_t *gh = read_file("/tmp/fc_test_github_branch.zip", &sz);
    EXPECT_TRUE(gh != NULL, "loaded synthetic github branch zip");
    EXPECT_TRUE(fc_zip_contains_mod(gh, sz), "detected mod inside happy-main/");
    memset(&sink, 0, sizeof(sink));
    ok = fc_extract_mod_from_zip(gh, sz, true, mem_write, NULL, &sink, &stats, err, sizeof(err));
    free(gh);
    EXPECT_TRUE(ok, "extracted mod from github branch archive");
    EXPECT_TRUE(sink.saw_main_lua && !sink.saw_user_config, "skipped user_config.lua when preserve=true");
}

int main(void) {
    printf("=== Suite: installer_core (C11 + miniz) ===\n");
    RUN_TEST(test_vdf_modern_and_legacy);
    RUN_TEST(test_appmanifest_acf);
    RUN_TEST(test_github_release_json_parser);
    RUN_TEST(test_zip_slip_and_mod_matching);
    RUN_TEST(test_mods_txt_update);
    RUN_TEST(test_mods_json_update);
    RUN_TEST(test_extract_real_embedded_mod_zip);
    RUN_TEST(test_extract_synthetic_ue4ss_and_github_zips);
    printf("========================================\n");
    printf("INSTALLER CORE: %d passed, %d failed\n", g_passed, g_failed);
    printf("========================================\n");
    return g_failed == 0 ? 0 : 1;
}
