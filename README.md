# Internet Cafe MP — мультиплеер-мод для Internet Cafe Simulator 2

Кооператив на 1–4 игроков (хост + до 3 клиентов) через LAN / Radmin VPN. BepInEx 5 (Unity Mono) + HarmonyX + LiteNetLib 1.3.5 (ветка 1.x, UDP). Хост авторитетен: он симулирует мир и экономику, клиенты рендерят и отправляют ввод.

**Хотите просто играть?** Короткий гайд «от двух ПК до совместной игры» — **[HOWTO-PLAY.md](HOWTO-PLAY.md)**.

Подробная инструкция по сборке, установке, сети и отладке — **[BUILD.md](BUILD.md)**.

## Быстрый старт

1. Установите игру в Steam (app **1563180**).
2. Возьмите готовые DLL: скачайте `InternetCafeMP.dll` и `LiteNetLib.dll` со страницы [**Releases**](https://github.com/itttib21-lab/happy/releases) (они же лежат в `Installer\dist\` и собираются автоматически на GitHub Actions). Либо соберите сами: `dotnet build -c Release` → `bin\Release\`.
3. Положите обе DLL рядом с `Installer\InternetCafeMP-Installer.exe` и запустите его (нужен интернет: если DLL нет рядом, установщик сам скачает `InternetCafeMP.dll` из Releases, а BepInEx 5.4.23.6 — с официального сайта).
   Установщик сам найдёт папку игры, поставит BepInEx, скопирует мод в `BepInEx\plugins\InternetCafeMP\` и откроет UDP 7777 в брандмауэре.
4. Запустите игру, нажмите **F10**: хост — «Создать сервер», клиенты — IP хоста из Radmin VPN (26.x.x.x) → «Подключиться».

## Что синхронизируется

| | |
|---|---|
| Игроки | позиции/поворот (20 Гц), модель, ник (Steam / конфиг), неймплейты, Ping |
| NPC-посетители | спавн/движение/состояние — симуляция только у хоста |
| Экономика | баланс, покупки мебели/ПК/услуг — выполняет хост, клиенты шлют запросы |
| Мир | мебель и ПК (позиция, поворот, состояние ПК), время, прогресс кафе; позднее подключение — через снапшоты |
| Одинаковый мир | при подключении клиент **получает сохранения хоста** (по сети, чанками по 16 КБ) — свои файлы он копирует в `InternetCafeMP-Backup`; подключиться можно прямо из главного меню. После загрузки сохранения клиент сам просит у хоста свежий снимок (экономика, мебель, ПК, время), а дальше снимок обновляется каждые 15 с — потерянные события исправляются сами |
| Защита | на клиенте блокируются траты, размещение мебели и сохранение игры (`Sync/BlockClientSaves`) |

## Структура

```
Plugin.cs, ModConfig.cs          точка входа BepInEx и конфиг
NetworkManager.cs, Packet*.cs    LiteNetLib 1.x: host/client, маршрутизация, 26 типов пакетов
PlayerSyncHandler.cs, NpcSyncHandler.cs, EconomySyncHandler.cs, WorldSyncHandler.cs   хендлеры синхронизации
RemotePlayer.cs                  клоны удалённых игроков
UIManager.cs, ModLobbyWindow.cs  IMGUI-интерфейс (F10)
Patches/                         Harmony-патчи (игрок, NPC, экономика, мебель, сохранения)
InternetCafeMP.csproj            net472, SDK-style; NuGet: LiteNetLib 1.3.5, Lib.Harmony 2.4.3
Installer/                       установщик для Windows + его исходники (install.ps1, installer.c, build_exe.py)
BUILD.md                         инструкция на русском
```

Реальные имена классов игры в коде не захардкожены: мод ищет их во время выполнения по кандидатам и подстрокам и пишет результат в лог (`[GameObjects] Локальный игрок найден: …`, `[ShopBridge] …`, `[SavePatches] …`). Если что-то не нашлось — имя вписывается вручную (BUILD.md §6.5).

## Статус

Ветка `v0.2.0`, протокол `2`. Мод собирается в CI (GitHub Actions, `windows-latest`): готовые `InternetCafeMP.dll` + `LiteNetLib.dll` — в [Releases](https://github.com/itttib21-lab/happy/releases) и в `Installer\dist\`. Прогон в игре — по чек-листу BUILD.md §8. Что оптимизировано по производительности — BUILD.md §7.2.
