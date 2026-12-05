# Internet Cafe MP — мультиплеер-мод для Internet Cafe Simulator 2

Кооператив на 1–4 игроков (хост + до 3 клиентов) через LAN / Radmin VPN. BepInEx 5 (Unity Mono) + HarmonyX + LiteNetLib 1.3.5 (ветка 1.x, UDP). Хост авторитетен: он симулирует мир и экономику, клиенты рендерят и отправляют ввод.

Подробная инструкция по сборке, установке, сети и отладке — **[BUILD.md](BUILD.md)**.

## Быстрый старт

1. Установите игру в Steam (app **1563180**).
2. Соберите мод (один раз): `dotnet build -c Release` → `bin\Release\InternetCafeMP.dll` + `LiteNetLib.dll`.
3. Положите обе DLL рядом с `Installer\InternetCafeMP-Installer.exe` и запустите его (нужен интернет — он скачает BepInEx 5.4.23.6, если его ещё нет).
   Установщик сам найдёт папку игры, поставит BepInEx, скопирует мод в `BepInEx\plugins\InternetCafeMP\` и откроет UDP 7777 в брандмауэре.
4. Запустите игру, нажмите **F10**: хост — «Создать сервер», клиенты — IP хоста из Radmin VPN (26.x.x.x) → «Подключиться».

## Что синхронизируется

| | |
|---|---|
| Игроки | позиции/поворот (20 Гц), модель, ник (Steam / конфиг), неймплейты, Ping |
| NPC-посетители | спавн/движение/состояние — симуляция только у хоста |
| Экономика | баланс, покупки мебели/ПК/услуг — выполняет хост, клиенты шлют запросы |
| Мир | мебель и ПК (позиция, поворот, состояние ПК), время, прогресс кафе; позднее подключение — через снапшоты |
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

Ветка `v0.1.2`, протокол `2`. Код проверен статически; первая сборка и прогон в игре — по чек-листу BUILD.md §8.
