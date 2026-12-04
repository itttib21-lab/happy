#!/usr/bin/env python3
"""Программа «В каком звонке Телемост находится аккаунт».

Веб-интерфейс + прокси к официальному REST API Яндекс Телемоста.

Запуск:
    python3 app.py            # http://localhost:8000
    PORT=8080 python3 app.py  # другой порт

Без OAuth-токена работает демо-режим с тестовыми данными,
чтобы можно было посмотреть интерфейс. Токен вводится в интерфейсе
(хранится только в браузере) и передаётся локальному серверу,
который ходит в API Телемоста. Токен нигде не логируется.

Ограничение официального API (важно знать):
Яндекс НЕ отдаёт список «всех активных звонков» и не показывает,
кто прямо сейчас сидит в каком звонке. Доступно:
  * данные конкретной встречи по ID/ссылке + список соорганизаторов;
  * чаты пользователя и их участники;
  * поиск пользователей по организации и личным чатам.
Программа собирает картину из этих источников + ведёт локальный
реестр созданных через неё звонков.
"""

from __future__ import annotations

import json
import os
import re
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlparse, parse_qs, unquote

sys.path.insert(0, str(Path(__file__).resolve().parent))
from telemost_client import TelemostClient, TelemostError, extract_conference_id  # noqa: E402

ROOT = Path(__file__).resolve().parent
STATIC = ROOT / "static"
PORT = int(os.environ.get("PORT", "8000"))

# ----------------------------------------------------------------------
# Демо-данные (когда токен не задан)
# ----------------------------------------------------------------------
DEMO_USERS = [
    {"id": "11111111-1111-1111-1111-111111111111", "display_name": "Анна Смирнова", "login": "anna.smirnova", "is_bot": False, "avatar_url": ""},
    {"id": "22222222-2222-2222-2222-222222222222", "display_name": "Иван Петров", "login": "ivan.petrov", "is_bot": False, "avatar_url": ""},
    {"id": "33333333-3333-3333-3333-333333333333", "display_name": "Мария Козлова", "login": "maria.kozlova", "is_bot": False, "avatar_url": ""},
    {"id": "44444444-4444-4444-4444-444444444444", "display_name": "Дмитрий Волков", "login": "dmitry.volkov", "is_bot": False, "avatar_url": ""},
]
DEMO_CHATS = [
    {"id": "0/0/aaaaaaaa-0000-0000-0000-000000000001", "type": "group", "name": "Команда разработки", "description": "Ежедневные созвоны и планёрки", "members_count": 3, "is_unread": True},
    {"id": "0/0/aaaaaaaa-0000-0000-0000-000000000002", "type": "group", "name": "Проект «Альфа»", "description": "Обсуждение запуска", "members_count": 2, "is_unread": False},
    {"id": "0/0/aaaaaaaa-0000-0000-0000-000000000003", "type": "private", "name": "Анна Смирнова", "members_count": 2, "is_unread": False},
]
DEMO_MEMBERS = {
    DEMO_CHATS[0]["id"]: [DEMO_USERS[0], DEMO_USERS[1], DEMO_USERS[2]],
    DEMO_CHATS[1]["id"]: [DEMO_USERS[1], DEMO_USERS[3]],
    DEMO_CHATS[2]["id"]: [DEMO_USERS[0], DEMO_USERS[1]],
}
DEMO_CONFERENCES = {
    "demo-call-1": {
        "id": "demo-call-1",
        "join_url": "https://telemost.yandex.ru/j/demo-call-1",
        "waiting_room_level": "PUBLIC",
        "is_auto_summarization_enabled": True,
        "cohosts": [{"email": "anna.smirnova@yandex.ru"}, {"email": "ivan.petrov@yandex.ru"}],
    },
    "demo-call-2": {
        "id": "demo-call-2",
        "join_url": "https://telemost.yandex.ru/j/demo-call-2",
        "waiting_room_level": "ORGANIZATION",
        "is_auto_summarization_enabled": False,
        "cohosts": [{"email": "maria.kozlova@yandex.ru"}],
    },
}


def demo_response(path: str, method: str, body: dict | None) -> tuple[int, object]:
    """Ответы демо-режима: повторяют форму реального API."""
    body = body or {}
    if path == "/api/me":
        return 200, {**DEMO_USERS[0], "organizations": [{"id": 100, "name": "Демо-организация"}]}
    if path == "/api/users/search":
        q = (body.get("query") or "").lower()
        hits = [u for u in DEMO_USERS if q in u["display_name"].lower() or q in u["login"].lower()]
        return 200, {"items": [{"user": u, "highlights": []} for u in hits]}
    m = re.match(r"^/api/users/login/(.+)$", path)
    if m:
        login = unquote(m.group(1)).lower()
        for u in DEMO_USERS:
            if u["login"].lower() == login or login in u["login"].lower():
                return 200, u
        return 404, {"error": "not_found", "message": "Пользователь не найден (демо)"}
    m = re.match(r"^/api/users/(.+)$", path)
    if m:
        user_id = unquote(m.group(1)).lower()
        for u in DEMO_USERS:
            if u["id"].lower() == user_id:
                return 200, u
        return 404, {"error": "not_found", "message": "Пользователь не найден (демо)"}
    if path == "/api/chats":
        return 200, {"items": DEMO_CHATS}
    if path == "/api/chats/search":
        q = (body.get("query") or "").lower()
        return 200, {"items": [c for c in DEMO_CHATS if q in c["name"].lower()]}
    m = re.match(r"^/api/chats/(.+)/members/search$", path)
    if m:
        chat_id = unquote(m.group(1))
        q = (body.get("query") or "").lower()
        members = DEMO_MEMBERS.get(chat_id, [])
        return 200, {"items": [{"user": u, "role": "member"} for u in members
                                if q in u["display_name"].lower() or q in u["login"].lower()]}
    m = re.match(r"^/api/chats/(.+)/members$", path)
    if m:
        chat_id = unquote(m.group(1))
        return 200, {"items": [{"user": u, "role": "member"} for u in DEMO_MEMBERS.get(chat_id, [])]}
    m = re.match(r"^/api/chats/(.+)$", path)
    if m:
        chat_id = unquote(m.group(1))
        for c in DEMO_CHATS:
            if c["id"] == chat_id:
                return 200, c
        return 404, {"error": "not_found", "message": "Чат не найден (демо)"}
    m = re.match(r"^/api/conferences/(.+)/cohosts$", path)
    if m:
        conf = DEMO_CONFERENCES.get(unquote(m.group(1)))
        if conf:
            return 200, {"items": conf["cohosts"]}
        return 404, {"error": "not_found", "message": "Встреча не найдена (демо)"}
    m = re.match(r"^/api/conferences/(.+)$", path)
    if m:
        conf = DEMO_CONFERENCES.get(unquote(m.group(1)))
        if conf:
            return 200, {k: v for k, v in conf.items() if k != "cohosts"}
        return 404, {"error": "not_found", "message": "Встреча не найдена (демо)"}
    if path == "/api/conferences" and method == "POST":
        new_id = f"demo-call-{len(DEMO_CONFERENCES) + 1}"
        conf = {
            "id": new_id,
            "join_url": f"https://telemost.yandex.ru/j/{new_id}",
            "waiting_room_level": body.get("waiting_room_level", "PUBLIC"),
            "is_auto_summarization_enabled": bool(body.get("is_auto_summarization_enabled", False)),
            "cohosts": body.get("cohosts", []),
        }
        DEMO_CONFERENCES[new_id] = conf
        return 200, {k: v for k, v in conf.items() if k != "cohosts"}
    return 404, {"error": "not_found", "message": f"Неизвестный путь: {path}"}


# ----------------------------------------------------------------------
# HTTP-сервер
# ----------------------------------------------------------------------
class Handler(BaseHTTPRequestHandler):
    server_version = "TelemostFinder/1.0"

    def log_message(self, fmt, *args):  # тихий лог в консоль
        sys.stderr.write("[%s] %s\n" % (self.log_date_time_string(), fmt % args))

    # -- helpers -------------------------------------------------------
    def _send(self, status: int, payload, content_type="application/json; charset=utf-8"):
        data = payload if isinstance(payload, bytes) else json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Headers", "Content-Type, X-Telemost-Token")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.end_headers()
        self.wfile.write(data)

    def _read_json(self):
        length = int(self.headers.get("Content-Length") or 0)
        if not length:
            return {}
        try:
            return json.loads(self.rfile.read(length).decode("utf-8") or "{}")
        except (json.JSONDecodeError, UnicodeDecodeError):
            return {}

    def _token(self) -> str:
        return (self.headers.get("X-Telemost-Token") or "").strip()

    # -- routing -------------------------------------------------------
    def do_OPTIONS(self):
        self._send(204, b"")

    def do_GET(self):
        self._route("GET")

    def do_POST(self):
        self._route("POST")

    def _route(self, method: str):
        parsed = urlparse(self.path)
        path = parsed.path.rstrip("/") or "/"
        query = {k: v[0] for k, v in parse_qs(parsed.query).items()}

        if path in ("/", "/index.html"):
            f = STATIC / "index.html"
            if f.exists():
                self._send(200, f.read_bytes(), "text/html; charset=utf-8")
            else:
                self._send(404, {"error": "not_found", "message": "index.html не найден"})
            return

        if path.startswith("/static/"):
            f = STATIC / path[len("/static/"):]
            if f.exists() and f.is_file():
                ctype = "text/css" if f.suffix == ".css" else "text/javascript" if f.suffix == ".js" else "application/octet-stream"
                self._send(200, f.read_bytes(), ctype)
            else:
                self._send(404, {"error": "not_found", "message": "Файл не найден"})
            return

        if path.startswith("/api/"):
            self._api(method, path, query)
            return

        self._send(404, {"error": "not_found", "message": f"Неизвестный путь: {path}"})

    def _api(self, method: str, path: str, query: dict):
        body = self._read_json() if method == "POST" else None
        token = self._token()

        if not token:
            status, payload = demo_response(path, method, body)
            if isinstance(payload, dict):
                payload = {**payload, "demo": True}
            self._send(status, payload)
            return

        client = TelemostClient(token)
        try:
            result = self._call_api(client, method, path, query, body)
            self._send(200, result)
        except TelemostError as e:
            self._send(e.status or 502, {"error": e.error, "message": e.message, "details": e.details})
        except Exception as e:  # noqa: BLE001
            self._send(500, {"error": "internal_error", "message": str(e)})

    @staticmethod
    def _call_api(client: TelemostClient, method: str, path: str, query: dict, body):
        """Сопоставление /api/... с методами официального API."""
        api = path[len("/api"):]

        if api == "/me" and method == "GET":
            return client.me()
        if api == "/users/search" and method == "POST":
            return client.search_users(body.get("query", ""), body.get("org_id"), int(body.get("limit", 50)))
        m = re.match(r"^/users/login/(.+)$", api)
        if m and method == "GET":
            return client.get_user_by_login(unquote(m.group(1)))
        m = re.match(r"^/users/(.+)$", api)
        if m and method == "GET":
            return client.get_user(unquote(m.group(1)))

        if api == "/chats" and method == "GET":
            return client.list_chats(int(query.get("limit", 100)), query.get("iteration_key"))
        if api == "/chats/search" and method == "POST":
            return client.search_chats(body.get("query", ""), int(body.get("limit", 50)))
        m = re.match(r"^/chats/(.+)/members/search$", api)
        if m and method == "POST":
            return client.search_members(unquote(m.group(1)), body.get("query", ""), int(body.get("limit", 50)))
        m = re.match(r"^/chats/(.+)/members$", api)
        if m and method == "GET":
            return client.list_members(unquote(m.group(1)), int(query.get("limit", 100)), query.get("iteration_key"))
        m = re.match(r"^/chats/(.+)$", api)
        if m and method == "GET":
            return client.get_chat(unquote(m.group(1)))

        if api == "/conferences" and method == "POST":
            return client.create_conference(
                body.get("waiting_room_level", "PUBLIC"),
                body.get("cohosts") or None,
                bool(body.get("is_auto_summarization_enabled", False)),
            )
        m = re.match(r"^/conferences/(.+)/cohosts$", api)
        if m and method == "GET":
            return client.list_cohosts(extract_conference_id(unquote(m.group(1))))
        m = re.match(r"^/conferences/(.+)$", api)
        if m and method == "GET":
            return client.get_conference(extract_conference_id(unquote(m.group(1))))

        raise TelemostError(404, "not_found", f"Неизвестный API-путь: {api}")


def main():
    server = ThreadingHTTPServer(("0.0.0.0", PORT), Handler)
    print(f"Телемост-поиск запущен: http://localhost:{PORT}")
    print("Без токена работает демо-режим. Токен вводится в интерфейсе.")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nОстановлено.")


if __name__ == "__main__":
    main()
