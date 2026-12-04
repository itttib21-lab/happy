#ifndef FPSCHESS4P_WIN_NET_H
#define FPSCHESS4P_WIN_NET_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

typedef bool (*fc_http_progress_cb)(
    uint64_t downloaded,
    uint64_t total,
    void *userdata
);

typedef struct {
    uint8_t *data;
    size_t size;
    unsigned long status_code;
} fc_http_response_t;

/* Download an HTTPS/HTTP URL into a heap-allocated buffer (with trailing NUL byte for text convenience).
 * Caller must free(out_resp->data). Returns true only on HTTP 2xx and complete read. */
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
);

void fc_http_response_free(fc_http_response_t *resp);

#endif /* FPSCHESS4P_WIN_NET_H */
