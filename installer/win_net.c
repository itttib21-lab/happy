#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>

#include "win_net.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifndef WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY
#define WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY 4
#endif

#ifndef WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2
#define WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2 0x00000800
#endif

#ifndef WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_3
#define WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_3 0x00002000
#endif

#ifndef WINHTTP_OPTION_DECOMPRESSION
#define WINHTTP_OPTION_DECOMPRESSION 118
#endif

#ifndef WINHTTP_DECOMPRESSION_FLAG_ALL
#define WINHTTP_DECOMPRESSION_FLAG_ALL 0x00000003
#endif

static wchar_t *utf8_to_wide_alloc(const char *s) {
    if (!s) return NULL;
    int len = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    if (len <= 0) return NULL;
    wchar_t *w = (wchar_t *)malloc((size_t)len * sizeof(wchar_t));
    if (!w) return NULL;
    if (MultiByteToWideChar(CP_UTF8, 0, s, -1, w, len) <= 0) {
        free(w);
        return NULL;
    }
    return w;
}

static void format_win32_err(unsigned long code, char *buf, size_t cap, const char *prefix) {
    if (!buf || cap == 0) return;
    switch (code) {
        case ERROR_WINHTTP_TIMEOUT:
            snprintf(buf, cap, "%s: превышено время ожидания ответа сервера.", prefix);
            return;
        case ERROR_WINHTTP_NAME_NOT_RESOLVED:
            snprintf(buf, cap, "%s: не удалось разрешить имя сервера (проверьте интернет/DNS).", prefix);
            return;
        case ERROR_WINHTTP_CANNOT_CONNECT:
            snprintf(buf, cap, "%s: не удалось подключиться к серверу.", prefix);
            return;
        case ERROR_WINHTTP_SECURE_FAILURE:
            snprintf(buf, cap, "%s: ошибка TLS/SSL соединения.", prefix);
            return;
        case ERROR_WINHTTP_CONNECTION_ERROR:
            snprintf(buf, cap, "%s: соединение разорвано сервером.", prefix);
            return;
        default:
            snprintf(buf, cap, "%s (код ошибки Windows: %lu).", prefix, code);
            return;
    }
}

void fc_http_response_free(fc_http_response_t *resp) {
    if (!resp) return;
    free(resp->data);
    resp->data = NULL;
    resp->size = 0;
    resp->status_code = 0;
}

bool fc_http_get(
    const char *url_utf8,
    const char *accept_header_utf8,
    size_t max_bytes,
    fc_http_progress_cb progress_cb,
    void *userdata,
    const volatile long *cancel_flag,
    fc_http_response_t *out_resp,
    char *err_buf,
    size_t err_cap
) {
    if (out_resp) memset(out_resp, 0, sizeof(*out_resp));
    if (!url_utf8 || !*url_utf8 || !out_resp) {
        if (err_buf && err_cap) snprintf(err_buf, err_cap, "Пустой URL загрузки.");
        return false;
    }

    if (strncmp(url_utf8, "https://", 8) != 0 && strncmp(url_utf8, "http://", 7) != 0) {
        if (err_buf && err_cap) snprintf(err_buf, err_cap, "Поддерживаются только URL http:// и https://.");
        return false;
    }

    wchar_t *wurl = utf8_to_wide_alloc(url_utf8);
    if (!wurl) {
        if (err_buf && err_cap) snprintf(err_buf, err_cap, "Не удалось декодировать URL.");
        return false;
    }

    URL_COMPONENTS uc;
    memset(&uc, 0, sizeof(uc));
    uc.dwStructSize = sizeof(uc);
    wchar_t host[512] = {0};
    wchar_t path[2048] = {0};
    wchar_t extra[1024] = {0};
    uc.lpszHostName = host;
    uc.dwHostNameLength = (DWORD)(sizeof(host) / sizeof(host[0]));
    uc.lpszUrlPath = path;
    uc.dwUrlPathLength = (DWORD)(sizeof(path) / sizeof(path[0]));
    uc.lpszExtraInfo = extra;
    uc.dwExtraInfoLength = (DWORD)(sizeof(extra) / sizeof(extra[0]));

    if (!WinHttpCrackUrl(wurl, 0, 0, &uc) || host[0] == L'\0') {
        free(wurl);
        if (err_buf && err_cap) snprintf(err_buf, err_cap, "Некорректный формат URL: %s", url_utf8);
        return false;
    }
    free(wurl);

    wchar_t full_path[3072];
    if (path[0] == L'\0') {
        wcscpy(full_path, L"/");
    } else {
        wcsncpy(full_path, path, 2047);
        full_path[2047] = L'\0';
    }
    if (extra[0] != L'\0') {
        size_t cur = wcslen(full_path);
        wcsncpy(full_path + cur, extra, (sizeof(full_path) / sizeof(full_path[0])) - cur - 1);
        full_path[(sizeof(full_path) / sizeof(full_path[0])) - 1] = L'\0';
    }

    HINTERNET hSession = WinHttpOpen(
        L"FPSChess4P-Setup/1.0.0 (+https://github.com/itttib21-lab/happy)",
        WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
        WINHTTP_NO_PROXY_NAME,
        WINHTTP_NO_PROXY_BYPASS,
        0
    );
    if (!hSession) {
        hSession = WinHttpOpen(
            L"FPSChess4P-Setup/1.0.0 (+https://github.com/itttib21-lab/happy)",
            WINHTTP_ACCESS_TYPE_DEFAULT_PROXY,
            WINHTTP_NO_PROXY_NAME,
            WINHTTP_NO_PROXY_BYPASS,
            0
        );
    }
    if (!hSession) {
        format_win32_err(GetLastError(), err_buf, err_cap, "WinHttpOpen");
        return false;
    }

    /* Resolve=15s, Connect=15s, Send=20s, Receive=45s */
    WinHttpSetTimeouts(hSession, 15000, 15000, 20000, 45000);

    /* Ensure TLS 1.2 (and 1.3 where supported) are enabled */
    DWORD tls_flags = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2 | WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_3;
    if (!WinHttpSetOption(hSession, WINHTTP_OPTION_SECURE_PROTOCOLS, &tls_flags, sizeof(tls_flags))) {
        tls_flags = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2;
        WinHttpSetOption(hSession, WINHTTP_OPTION_SECURE_PROTOCOLS, &tls_flags, sizeof(tls_flags));
    }

    bool ok = false;
    HINTERNET hConnect = NULL;
    HINTERNET hRequest = NULL;
    uint8_t *buf = NULL;

    hConnect = WinHttpConnect(hSession, host, uc.nPort, 0);
    if (!hConnect) {
        format_win32_err(GetLastError(), err_buf, err_cap, "WinHttpConnect");
        goto cleanup;
    }

    DWORD req_flags = (uc.nScheme == INTERNET_SCHEME_HTTPS) ? WINHTTP_FLAG_SECURE : 0;
    hRequest = WinHttpOpenRequest(
        hConnect,
        L"GET",
        full_path,
        NULL,
        WINHTTP_NO_REFERER,
        WINHTTP_DEFAULT_ACCEPT_TYPES,
        req_flags
    );
    if (!hRequest) {
        format_win32_err(GetLastError(), err_buf, err_cap, "WinHttpOpenRequest");
        goto cleanup;
    }

    /* Follow redirects across hosts (GitHub -> codeload / release-assets.githubusercontent.com)
     * but never silently downgrade HTTPS -> HTTP. */
    DWORD redir = WINHTTP_OPTION_REDIRECT_POLICY_DISALLOW_HTTPS_TO_HTTP;
    WinHttpSetOption(hRequest, WINHTTP_OPTION_REDIRECT_POLICY, &redir, sizeof(redir));

    DWORD max_redir = 10;
    WinHttpSetOption(hRequest, WINHTTP_OPTION_MAX_HTTP_AUTOMATIC_REDIRECTS, &max_redir, sizeof(max_redir));

    if (accept_header_utf8 && *accept_header_utf8) {
        char hdr[512];
        snprintf(hdr, sizeof(hdr), "Accept: %s\r\n", accept_header_utf8);
        wchar_t *whdr = utf8_to_wide_alloc(hdr);
        if (whdr) {
            WinHttpAddRequestHeaders(hRequest, whdr, (DWORD)-1, WINHTTP_ADDREQ_FLAG_ADD | WINHTTP_ADDREQ_FLAG_REPLACE);
            free(whdr);
        }
        /* For JSON API responses, transparent gzip saves bandwidth */
        if (strstr(accept_header_utf8, "json") != NULL) {
            DWORD decomp = WINHTTP_DECOMPRESSION_FLAG_ALL;
            WinHttpSetOption(hRequest, WINHTTP_OPTION_DECOMPRESSION, &decomp, sizeof(decomp));
        }
    }

    if (!WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                            WINHTTP_NO_REQUEST_DATA, 0, 0, 0)) {
        format_win32_err(GetLastError(), err_buf, err_cap, "Не удалось отправить запрос");
        goto cleanup;
    }

    if (!WinHttpReceiveResponse(hRequest, NULL)) {
        format_win32_err(GetLastError(), err_buf, err_cap, "Ошибка получения ответа");
        goto cleanup;
    }

    DWORD status = 0;
    DWORD status_len = sizeof(status);
    if (!WinHttpQueryHeaders(
            hRequest,
            WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
            WINHTTP_HEADER_NAME_BY_INDEX,
            &status,
            &status_len,
            WINHTTP_NO_HEADER_INDEX)) {
        format_win32_err(GetLastError(), err_buf, err_cap, "Ошибка чтения HTTP-статуса");
        goto cleanup;
    }

    out_resp->status_code = status;
    if (status < 200 || status >= 300) {
        if (err_buf && err_cap) {
            if (status == 404) {
                snprintf(err_buf, err_cap, "HTTP 404: файл или ветка не найдены по адресу.");
            } else if (status == 403 || status == 429) {
                snprintf(err_buf, err_cap, "HTTP %lu: превышен лимит запросов GitHub API.", (unsigned long)status);
            } else {
                snprintf(err_buf, err_cap, "Сервер вернул HTTP %lu.", (unsigned long)status);
            }
        }
        goto cleanup;
    }

    uint64_t content_len = 0;
    wchar_t cl_buf[64] = {0};
    DWORD cl_size = sizeof(cl_buf);
    if (WinHttpQueryHeaders(
            hRequest,
            WINHTTP_QUERY_CONTENT_LENGTH,
            WINHTTP_HEADER_NAME_BY_INDEX,
            cl_buf,
            &cl_size,
            WINHTTP_NO_HEADER_INDEX)) {
        content_len = (uint64_t)_wcstoui64(cl_buf, NULL, 10);
    }

    if (max_bytes > 0 && content_len > (uint64_t)max_bytes) {
        if (err_buf && err_cap) {
            snprintf(err_buf, err_cap, "Файл превышает допустимый размер (%llu байт).",
                     (unsigned long long)content_len);
        }
        goto cleanup;
    }

    size_t cap = (content_len > 0 && content_len <= 32ULL * 1024ULL * 1024ULL)
                     ? (size_t)content_len + 1
                     : (64 * 1024);
    buf = (uint8_t *)malloc(cap);
    if (!buf) {
        if (err_buf && err_cap) snprintf(err_buf, err_cap, "Недостаточно памяти для загрузки.");
        goto cleanup;
    }

    size_t total_read = 0;
    uint8_t chunk[65536];

    if (progress_cb && !progress_cb(0, content_len, userdata)) {
        if (err_buf && err_cap) snprintf(err_buf, err_cap, "Загрузка отменена пользователем.");
        goto cleanup;
    }

    for (;;) {
        if (cancel_flag && InterlockedCompareExchange((volatile long *)cancel_flag, 0, 0) != 0) {
            if (err_buf && err_cap) snprintf(err_buf, err_cap, "Загрузка отменена пользователем.");
            goto cleanup;
        }

        DWORD got = 0;
        if (!WinHttpReadData(hRequest, chunk, sizeof(chunk), &got)) {
            format_win32_err(GetLastError(), err_buf, err_cap, "Ошибка чтения данных");
            goto cleanup;
        }
        if (got == 0) break;

        if (max_bytes > 0 && total_read + (size_t)got > max_bytes) {
            if (err_buf && err_cap) snprintf(err_buf, err_cap, "Загружаемый файл слишком большой.");
            goto cleanup;
        }

        if (total_read + (size_t)got + 1 > cap) {
            size_t new_cap = cap * 2;
            while (new_cap < total_read + (size_t)got + 1) {
                new_cap *= 2;
            }
            uint8_t *tmp = (uint8_t *)realloc(buf, new_cap);
            if (!tmp) {
                if (err_buf && err_cap) snprintf(err_buf, err_cap, "Недостаточно памяти при загрузке.");
                goto cleanup;
            }
            buf = tmp;
            cap = new_cap;
        }

        memcpy(buf + total_read, chunk, got);
        total_read += (size_t)got;

        if (progress_cb && !progress_cb((uint64_t)total_read, content_len, userdata)) {
            if (err_buf && err_cap) snprintf(err_buf, err_cap, "Загрузка отменена пользователем.");
            goto cleanup;
        }
    }

    buf[total_read] = '\0';
    out_resp->data = buf;
    out_resp->size = total_read;
    buf = NULL;
    ok = true;

cleanup:
    free(buf);
    if (hRequest) WinHttpCloseHandle(hRequest);
    if (hConnect) WinHttpCloseHandle(hConnect);
    if (hSession) WinHttpCloseHandle(hSession);
    return ok;
}
