"""Клиент официального REST API Яндекс Телемоста.

Документация: https://yandex.ru/dev/yandex-360/telemost/ru/

Базовый адрес: https://cloud-api.yandex.net/v1/telemost-api
Авторизация: заголовок `Authorization: OAuth <токен>`.

Используется только стандартная библиотека Python (urllib).
"""

from __future__ import annotations

import json
import urllib.error
import urllib.parse
import urllib.request

BASE_URL = "https://cloud-api.yandex.net/v1/telemost-api"


class TelemostError(Exception):
    """Ошибка API Телемоста с HTTP-статусом и телом ответа."""

    def __init__(self, status: int, error: str = "", message: str = "", details=None):
        self.status = status
        self.error = error or f"http_{status}"
        self.message = message or error or f"HTTP {status}"
        self.details = details
        super().__init__(f"[{status}] {self.message}")


class TelemostClient:
    def __init__(self, token: str):
        token = (token or "").strip()
        if token.lower().startswith("oauth "):
            token = token[6:].strip()
        self.token = token

    # ------------------------------------------------------------------
    # Низкоуровневый запрос
    # ------------------------------------------------------------------
    def _request(self, method: str, path: str, body=None, params: dict | None = None):
        url = BASE_URL + path
        if params:
            qs = urllib.parse.urlencode({k: v for k, v in params.items() if v is not None})
            url = f"{url}?{qs}"
        data = None
        headers = {
            "Authorization": f"OAuth {self.token}",
            "Accept": "application/json",
        }
        if body is not None:
            data = json.dumps(body, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json"

        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=20) as resp:
                raw = resp.read().decode("utf-8", errors="replace")
                return json.loads(raw) if raw.strip() else {}
        except urllib.error.HTTPError as e:
            raw = e.read().decode("utf-8", errors="replace")
            try:
                payload = json.loads(raw) if raw.strip() else {}
            except json.JSONDecodeError:
                payload = {}
            raise TelemostError(
                status=e.code,
                error=payload.get("error", ""),
                message=payload.get("message") or payload.get("description") or raw[:300],
                details=payload.get("details"),
            ) from e
        except urllib.error.URLError as e:
            raise TelemostError(status=0, error="network_error", message=f"Нет соединения с API Телемоста: {e.reason}") from e

    # ------------------------------------------------------------------
    # Пользователи
    # ------------------------------------------------------------------
    def me(self) -> dict:
        """GET /users/me — текущий пользователь и его организации."""
        return self._request("GET", "/users/me")

    def search_users(self, query: str, org_id=None, limit: int = 50) -> dict:
        """POST /users/search — поиск по организации и личным чатам."""
        body = {"query": query, "limit": limit}
        if org_id is not None:
            body["org_id"] = org_id
        return self._request("POST", "/users/search", body=body)

    def get_user_by_login(self, login: str) -> dict:
        """GET /users/login/{login} — профиль по логину/email."""
        return self._request("GET", f"/users/login/{urllib.parse.quote(login, safe='')}")

    def get_user(self, user_id: str) -> dict:
        """GET /users/{user_id} — профиль по идентификатору."""
        return self._request("GET", f"/users/{urllib.parse.quote(user_id, safe='')}")

    # ------------------------------------------------------------------
    # Чаты и участники
    # ------------------------------------------------------------------
    def list_chats(self, limit: int = 100, iteration_key: str | None = None) -> dict:
        """GET /chats — страница чатов текущего пользователя."""
        return self._request("GET", "/chats", params={"limit": limit, "iteration_key": iteration_key})

    def list_all_chats(self, max_chats: int = 500) -> list:
        """Все чаты постранично (с ограничением, чтобы не уйти в бесконечность)."""
        items, key = [], None
        while len(items) < max_chats:
            page = self.list_chats(limit=100, iteration_key=key)
            items.extend(page.get("items", []))
            key = page.get("iteration_key")
            if not key:
                break
        return items[:max_chats]

    def get_chat(self, chat_id: str) -> dict:
        """GET /chats/{chat_id} — сведения о чате."""
        return self._request("GET", f"/chats/{urllib.parse.quote(chat_id, safe='')}")

    def search_chats(self, query: str, limit: int = 50) -> dict:
        """POST /chats/search — поиск чатов по строке."""
        return self._request("POST", "/chats/search", body={"query": query, "limit": limit})

    def list_members(self, chat_id: str, limit: int = 100, iteration_key: str | None = None) -> dict:
        """GET /chats/{chat_id}/members — страница участников чата."""
        return self._request(
            "GET",
            f"/chats/{urllib.parse.quote(chat_id, safe='')}/members",
            params={"limit": limit, "iteration_key": iteration_key},
        )

    def list_all_members(self, chat_id: str, max_members: int = 1000) -> list:
        items, key = [], None
        while len(items) < max_members:
            page = self.list_members(chat_id, limit=100, iteration_key=key)
            items.extend(page.get("items", []))
            key = page.get("iteration_key")
            if not key:
                break
        return items[:max_members]

    def search_members(self, chat_id: str, query: str, limit: int = 50) -> dict:
        """POST /chats/{chat_id}/members/search — поиск участника в чате."""
        return self._request(
            "POST",
            f"/chats/{urllib.parse.quote(chat_id, safe='')}/members/search",
            body={"query": query, "limit": limit},
        )

    # ------------------------------------------------------------------
    # Видеовстречи (конференции)
    # ------------------------------------------------------------------
    def get_conference(self, conference_id: str) -> dict:
        """GET /conferences/{id} — параметры встречи: join_url, SIP, трансляция."""
        return self._request("GET", f"/conferences/{urllib.parse.quote(conference_id, safe='')}")

    def list_cohosts(self, conference_id: str) -> dict:
        """GET /conferences/{id}/cohosts — соорганизаторы встречи."""
        return self._request("GET", f"/conferences/{urllib.parse.quote(conference_id, safe='')}/cohosts")

    def create_conference(self, waiting_room_level: str = "PUBLIC", cohosts: list | None = None,
                          is_auto_summarization_enabled: bool = False) -> dict:
        """POST /conferences — создать встречу."""
        body = {
            "waiting_room_level": waiting_room_level,
            "is_auto_summarization_enabled": is_auto_summarization_enabled,
        }
        if cohosts:
            body["cohosts"] = [{"email": e} for e in cohosts]
        return self._request("POST", "/conferences", body=body)


def extract_conference_id(value: str) -> str:
    """Выделить ID встречи из ссылки вида telemost.yandex.ru/j/<id> или вернуть как есть."""
    value = (value or "").strip()
    if not value:
        return ""
    # https://telemost.yandex.ru/j/abc123 или .../conf/abc123
    for marker in ("/j/", "/conf/", "/conferences/"):
        if marker in value:
            tail = value.split(marker, 1)[1]
            return tail.split("/")[0].split("?")[0].split("#")[0].strip()
    return value
