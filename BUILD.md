# Internet Cafe MP — инструкция по сборке и тесту (Блок 9)

Мультиплеер-мод для **Internet Cafe Simulator 2**: BepInEx 5 + HarmonyX + LiteNetLib, host-authoritative, LAN через Radmin VPN (26.x.x.x), 1 хост + до 3 клиентов.

> Все команды — для Windows (хост и клиенты — Windows-машины, игра Mono/Unity).

---

## 0. Важные уточнения к исходному плану (проверено по состоянию на 2026-12)

| Пункт плана | Что выяснилось | Что делаем |
|---|---|---|
| BepInEx 5.4.x (x64) с GitHub Releases | Актуальная стабильная — **5.4.23.6**, ассет называется `BepInEx_win_x64_5.4.23.6.zip` | Качаем его (см. §1.2) |
| LiteNetLib `.dll` «для .NET Standard 2.0» с GitHub Releases | С 2021 г. (0.9.4) к релизам **DLL не прикладываются** — только исходники. DLL распространяется через **NuGet** | Берём NuGet-пакет `LiteNetLib` (см. §1.3) |
| Версия LiteNetLib | Последняя — **2.1.5**, но ветка 2.x собирается только под `net8.0; netstandard2.1` (нет ни `netstandard2.0`, ни `net471`) и имеет другую структуру API (`LiteNetManager`, `LiteNetPeer`, `NetPacketReader`). Для Unity Mono и кода мода (API 1.x) **не подходит** | Фиксируем **`LiteNetLib 1.3.5`** — последняя ветка 1.x (есть `net471` и `netstandard2.0`, зависимостей нет) |
| NuGet «HarmonyX» | Идентификатор пакета — **`Lib.Harmony`** (актуальная 2.4.3). BepInEx 5.4.23.6 уже содержит свой `0Harmony.dll` в `BepInEx/core` | Подключаем `Lib.Harmony` с `ExcludeAssets="runtime"` (только компиляция), **свой `0Harmony.dll` в plugins не кладём** |
| .NET Framework 4.7.2 | Игра: Unity (SteamDB: Unity Engine, **Mono SDK**), релиз 01.2022 → Unity 2020.3.x. Unity ≥ 2019.2 с профилем «.NET 4.x» совместим с `net472`/`netstandard2.0` (стандартная рекомендация BepInEx) | `net472`. Точную версию Unity смотрите в свойствах `UnityPlayer.dll` в папке игры |
| `Assembly-CSharp.dll` в ссылках | Текущий код **не использует типы игры напрямую** (всё через рефлексию с плейсхолдерами), поэтому для компиляции он не нужен | Ссылку всё равно добавляем (Copy Local = False) — понадобится при замене плейсхолдеров |

### 0.1 Правки кода, сделанные при подготовке этой инструкции
Код Блоков 3–4 писался без библиотеки под рукой; при сверке с исходниками LiteNetLib 1.3.5 найдены и исправлены расхождения, иначе сборка не прошла бы:

| Файл | Было | Стало (API 1.3.5) |
|---|---|---|
| `NetworkManager.cs` | тип `NetEndPoint` (в LiteNetLib 1.x его нет) | `IPEndPoint` (`System.Net`) в обработчике `NetworkErrorEvent` и в очереди событий |
| `NetworkManager.cs` | `OnNetworkReceive(peer, reader, method)` — 3 параметра | `OnNetworkReceive(peer, reader, byte channel, method)` — делегат `OnNetworkReceive` имеет 4 параметра |
| `PacketTypes.cs` | `reader.GetBytes(len)` — такого метода нет | `new byte[len]` + `reader.GetBytes(payload, len)`, длина ограничена `AvailableBytes` |
| `NetPeerExtensions.cs` | `return peer.Send(writer, method);` — `Send` возвращает `void` | `peer.Send(...); return true;` |
| `NetPeerExtensions.cs` | `peer.EndPoint` — у `NetPeer` (наследник `IPEndPoint`) такого свойства нет | `peer.ToString()` → «IP:Port» |
| `NetPeerExtensions.cs` | `ConnectionState.Connected` — enum `ConnectionState` вложен в `NetPeer` | `NetPeer.ConnectionState.Connected` |
| `NetworkManager.cs` | `writer.GetLength()` — у `NetDataWriter` такого метода нет | свойство `writer.Length` (4 вхождения, только лог) |
| все 8 файлов с `NetDataWriter`/`NetDataReader` | нет `using LiteNetLib.Utils;` | добавлено |

### 0.2 Авто-определение классов игры (v0.1.2 — без DnSpy)
Реальные имена классов Internet Cafe Simulator 2 в репозитории не известны, поэтому вместо `null`/заглушек мод **ищет их сам во время выполнения** (рефлексия по всем загруженным типам Assembly-CSharp, с кэшем) и пишет в лог, что нашёл. DnSpy нужен только если авто-поиск промахнулся.

| Что | Где | Как ищет | Что в логе при успехе |
|---|---|---|---|
| Локальный игрок (позиция/поворот) | `PlayerSyncHandler.GameObjects.LocalPlayer` | 13 точных имён → эвристика по подстроке (`PlayerController`/`Character`/`FPSPlayer`…, исключая Remote/Npc/AI/Customer) → `Camera.main` → `CharacterController` в родителях → предок с Rigidbody/Animator → фолбэк на камеру (позиция у ног лучом вниз) | `[GameObjects] Локальный игрок найден: <Тип> (способ)` |
| Модель игрока для клонов | `GameObjects.PlayerPrefab` | приоритет: полное тело локального игрока → лучший «человек» сцены (Animator + ≥10 костей, isHuman, бонус за имя Customer/Npc/Player…) → манекен из примитивов (голова, торс, руки, ноги; цвет по Id игрока) | `[GameObjects] Шаблон модели игрока построен…` |
| Ник игрока | `GameObjects.LocalPlayerName` | конфиг `Network/PlayerName` → Steam persona name (`Steamworks.SteamFriends.GetPersonaName`) → `PlayerNNN` | — |
| Мебель / ПК (класс) | `WorldBridge.FurnitureType` / `PcType` | точные кандидаты → подстроки (`Furniture`, `Placeable`… / `Computer`, `Workstation`…, исключая Manager/UI/Placement) | `[WorldSync] Мебель: класс … (эвристика по подстроке)` |
| Визуал мебели на клиенте | `FurnitureTemplateLibrary` (в `WorldSyncHandler.cs`) | хост шлёт в каждом `FurniturePlace` и в `WorldSnapshot` **полное имя типа** (`TemplateKey`); клиент находит у себя объект того же класса, строит скрытый шаблон (копия без скриптов/коллайдеров/Rigidbody), клонирует его; локальные оригиналы уничтожает как дубликаты | `[WorldSync] Client: шаблон мебели '<тип>' построен из локального объекта …` |
| Цена / покупка | `ShopBridge` (в `EconomySyncHandler.cs`) | методы-кандидаты `GetPrice*/Price*` → геттер каталога → перебор коллекции/словаря; покупка — `BuyFurniture*/BuyPc*/PayService*` с автоподбором аргументов (первое число = itemId, Vector3/Vector2 = позиция, Quaternion/второе число = yaw) | `[ShopBridge] Цена: …`, `[ShopBridge] Методов покупки-кандидатов: N` |
| Сохранение (блок на клиенте) | `Patches/SavePatches.cs` | типы `Save*/GameManager/EconomyManager…` (или любой тип с «Save» в имени) → методы `Save*`; Prefix на клиенте возвращает false | `[SavePatches] Client: <Тип>.<метод> заблокирован` |

**Протокол**: из-за нового поля `TemplateKey` в `FurniturePlace` и `WorldSnapshot` версия протокола поднята до **2** — хост и клиенты должны быть на одной сборке (иначе `[PlayerSync] … версия протокола X != 2 — отказ`).

---

## 1. Подготовка окружения

### 1.1 Visual Studio 2022
1. **Visual Studio 2022 Community** (или выше). В установщике:
   * Workload **«Разработка классических приложений .NET»** (.NET desktop development).
   * Individual components: **«.NET Framework 4.7.2 targeting pack»** (если его нет в списке по умолчанию — отметьте вручную), «Диспетчер пакетов NuGet» (есть по умолчанию).
2. Альтернатива без VS: **.NET SDK 8+** (Windows) — проект SDK-style собирается командой `dotnet build`. Targeting pack 4.7.2 при его отсутствии SDK подтянет сам (пакет `Microsoft.NETFramework.ReferenceAssemblies`).
3. Проверка: `dotnet --version` в терминале.

### 1.2 BepInEx 5.4.23.6 (x64, Mono)
1. Скачать **`BepInEx_win_x64_5.4.23.6.zip`** со страницы релизов: <https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6>.
2. Убедиться, что игра — **Mono**: в папке игры есть `Internet Cafe Simulator 2_Data\Managed\Assembly-CSharp.dll`.
   * Если там `GameAssembly.dll` и нет `Managed\Assembly-CSharp.dll` — игра IL2CPP, нужен BepInEx 6/IL2CPP-сборка; эта инструкция к ней не относится.
3. Распаковать архив **в корень папки игры** (рядом с `Internet Cafe Simulator 2.exe`): появятся `winhttp.dll`, `doorstop_config.ini`, `changelog.txt` и папка `BepInEx\`.
   ```
   <GameFolder>\
   ├── Internet Cafe Simulator 2.exe
   ├── winhttp.dll                  ← doorstop (из архива)
   ├── doorstop_config.ini          ← из архива
   ├── Internet Cafe Simulator 2_Data\
   └── BepInEx\
       ├── core\                    ← BepInEx.dll, 0Harmony.dll, ...
       ├── cache\
       ├── config\                  ← появится после первого запуска
       ├── patchers\
       ├── plugins\                 ← сюда кладём мод
       └── LogOutput.log            ← появится после первого запуска
   ```
4. **Запустить игру один раз** без мода и закрыть. BepInEx создаст `BepInEx\config\BepInEx.cfg`, `plugins\`, `patchers\` и `BepInEx\LogOutput.log`.
5. Открыть `LogOutput.log`: должны быть строки `Chainloader` и `[Info   :BepInEx] ...`. Если файла нет — BepInEx не запустился (см. §6.4, п. 11).
6. Для отладки удобно включить консоль: `BepInEx\config\BepInEx.cfg` → `[Logging.Console] Enabled = true`.

### 1.3 LiteNetLib 1.3.5 (NuGet)
1. Пакет подключается в `.csproj` (см. §2) — вручную ничего скачивать не нужно. При первой сборке NuGet восстановит `LiteNetLib 1.3.5`, и в `bin\Release\` появится **`LiteNetLib.dll`** (для `net472` возьмётся вариант `lib/net471`).
2. Если нужно взять DLL руками (например, для копирования на другую машину без пересборки):
   `%USERPROFILE%\.nuget\packages\litenetlib\1.3.5\lib\net471\LiteNetLib.dll`
3. **Почему не 2.x:** ветка 2.0+ (февраль 2026) содержит только `net8.0`/`netstandard2.1` — Unity 2020.3 с таким DLL не заработает, плюс изменён API (`NetworkReceiveEvent`, классы `LiteNetManager`/`LiteNetPeer`). Если в будущем захотите 2.x — потребуется портирование `NetworkManager.cs`/`PacketTypes.cs`.
4. **Важно:** на хосте и на всех клиентах должен лежать **один и тот же `LiteNetLib.dll`** (1.3.5).

### 1.4 HarmonyX и анализатор BepInEx (NuGet)
* `Lib.Harmony` **2.4.3** — только для компиляции (`ExcludeAssets="runtime"`). В рантайме мод использует `BepInEx\core\0Harmony.dll`, который уже идёт с BepInEx. **Не копируйте `0Harmony.dll` в `plugins`** — получите конфликт сборок.
* `BepInEx.Analyzers` **1.0.8** — диагностики для плагинов BepInEx (`PrivateAssets="all"`, в вывод не попадает).

### 1.5 Radmin VPN
Скачать и установить на **обе** машины: <https://www.radmin-vpn.com/ru/>. Настраивается в §5.

---

## 2. Создание проекта

### Вариант A (рекомендуется): готовый `InternetCafeMP.csproj`
В репозитории уже лежит **`InternetCafeMP.csproj`** (SDK-style, `net472`) со всеми ссылками и пакетами.

1. Скопируйте все `.cs`-файлы и `InternetCafeMP.csproj` в папку проекта (например, `D:\Dev\InternetCafeMP\`). Раскладка по подпапкам — любая (см. §3): SDK-style компилирует все `.cs` рекурсивно, пространства имён от папок не зависят (везде `namespace InternetCafeMP`).
2. Укажите папку игры одним из способов:
   * в самом `.csproj` — свойство `<GameDir>` (по умолчанию `C:\Program Files (x86)\Steam\steamapps\common\Internet Cafe Simulator 2`);
   * или ключом сборки: `-p:GameDir="D:\SteamLibrary\steamapps\common\Internet Cafe Simulator 2"`.
3. Откройте папку в VS 2022 (`File → Open → Folder`) или сразу собирайте: `dotnet build -c Release`.

Что делает `.csproj`:
* `net472`, `AssemblyName=InternetCafeMP`, `LangVersion=latest`, `Nullable=disable`;
* `PackageReference`: `LiteNetLib 1.3.5`, `Lib.Harmony 2.4.3` (`ExcludeAssets="runtime"`), `BepInEx.Analyzers 1.0.8` (`PrivateAssets="all"`);
* `Reference` (все с `<Private>false</Private>`, т.е. Copy Local = False): `BepInEx.dll` из `BepInEx\core`; из `_Data\Managed`: `Assembly-CSharp.dll`, `UnityEngine.dll`, `UnityEngine.CoreModule.dll`, `UnityEngine.AnimationModule.dll`, `UnityEngine.AudioModule.dll`, `UnityEngine.PhysicsModule.dll`, `UnityEngine.TextRenderingModule.dll`, `UnityEngine.IMGUIModule.dll`, `UnityEngine.InputLegacyModule.dll`;
* необязательный таргет `CopyToBepInExPlugins` — при `-p:CopyToPlugins=true` после сборки сам копирует `InternetCafeMP.dll` + `LiteNetLib.dll` в `<GameDir>\BepInEx\plugins\InternetCafeMP\`.

Список модулей UnityEngine — ровно те, что использует код: `Animator` (AnimationModule), `AudioSource` (AudioModule), `Collider`/`Rigidbody` (PhysicsModule), `TextMesh` (TextRenderingModule), `GUI`/`GUILayout` (IMGUIModule), `Input` (InputLegacyModule), остальное — CoreModule. Если компилятор выдаст **CS0012** «type … is defined in an assembly that is not referenced» — добавьте в `.csproj` модуль, названный в тексте ошибки (по той же схеме).

### Вариант B: шаблон VS «Class Library (.NET Framework)»
1. VS 2022 → *Create a new project* → **Class Library (.NET Framework)** → имя `InternetCafeMP` → Framework **.NET Framework 4.7.2**.
2. Удалить `Class1.cs`, добавить существующие `.cs` (или создать папки §3 и переложить).
3. *Project → Manage NuGet Packages*: установить `LiteNetLib` (1.3.5), `Lib.Harmony` (2.4.3), `BepInEx.Analyzers` (1.0.8).
   * Для `Lib.Harmony`: после установки откройте `.csproj` и добавьте `ExcludeAssets="runtime"` в его `<PackageReference>` — иначе `0Harmony.dll` попадёт в вывод.
4. *Project → Add Reference → Browse* — добавить (для каждой **Copy Local = False**):

   | Ссылка | Где взять |
   |---|---|
   | `BepInEx.dll` | `<GameFolder>\BepInEx\core\` |
   | `Assembly-CSharp.dll` | `<GameFolder>\Internet Cafe Simulator 2_Data\Managed\` |
   | `UnityEngine.dll` | там же |
   | `UnityEngine.CoreModule.dll` | там же |
   | `UnityEngine.AnimationModule.dll` | там же |
   | `UnityEngine.AudioModule.dll` | там же |
   | `UnityEngine.PhysicsModule.dll` | там же |
   | `UnityEngine.TextRenderingModule.dll` | там же |
   | `UnityEngine.IMGUIModule.dll` | там же |
   | `UnityEngine.InputLegacyModule.dll` | там же |

5. `LiteNetLib.dll` из NuGet — Copy Local = **True** (это единственная зависимость, которую нужно положить рядом с модом).

---

## 3. Структура проекта

```
InternetCafeMP/
├── InternetCafeMP.csproj            ← SDK-style, net472 (см. §2)
├── BUILD.md                         ← этот файл
├── Plugin.cs                        ← BepInEx-плагин: конфиг, сеть, хендлеры, UI, PatchAll
├── ModConfig.cs                     ← BepInEx config (порт, MaxPlayers, AutoConnectIP, интерполяция, ...)
├── Network/
│   ├── NetworkManager.cs            ← LiteNetLib host/client, очередь событий, отправка
│   ├── NetPeerExtensions.cs         ← IsConnected / GetPeerId / GetEndPointString / TrySend
│   ├── PacketRouter.cs              ← PacketType → SyncHandler.On*(NetPeer, packet)
│   └── PacketTypes.cs               ← все пакеты + ручная сериализация + квантование
├── Sync/
│   ├── PlayerSyncHandler.cs         ← игроки (Блок 5), handshake, Ping/Pong, чат-пакеты
│   ├── RemotePlayer.cs              ← клон удалённого игрока (интерполяция, аниматор)
│   ├── NpcSyncHandler.cs            ← NPC (Блок 6), NpcGameBridge (поиск типов игры)
│   ├── EconomySyncHandler.cs        ← экономика (Блок 7): EconomyBridge, GameMemberLocator
│   ├── WorldSyncHandler.cs          ← мир (Блок 7): мебель/ПК/время/прогресс, WorldBridge
│   └── SaveSyncHandler.cs          ← мир хоста → клиент: передача файлов сохранений чанками (SaveSync*)
├── UI/
│   ├── UIManager.cs                 ← F10, HUD, неймплейты, журнал, GetLocalRadminIP (Блок 8)
│   └── ModLobbyWindow.cs            ← окно лобби (IMGUI)
└── Patches/
    ├── PlayerPatches.cs             ← Harmony: прыжок/присед/взаимодействие/анимация
    ├── NpcPatches.cs                ← Harmony: спавн/удаление/оплата NPC
    ├── EconomyPatches.cs            ← Harmony: блок денег на клиенте, рассылка на хосте
    ├── FurniturePatches.cs          ← Harmony: блок размещения на клиенте, рассылка на хосте
    └── SavePatches.cs               ← Harmony: блок сохранения на клиенте (Sync/BlockClientSaves)
└── Installer/
    ├── InternetCafeMP-Installer.exe ← ГОТОВЫЙ установщик (Windows x64): сам находит игру и ставит BepInEx + мод (§4.5)
    ├── install.ps1                  ← вся логика установщика (единственный источник; встроен в exe)
    ├── installer.c                  ← EXE-обёртка: UAC, распаковка скрипта в %TEMP%, запуск PowerShell
    └── build_exe.py                 ← пересборка exe (встраивает install.ps1 и вызывает zig cc) (§4.6)
```

В репозитории файлы лежат плоско (подпапки — только `Patches/` и `Installer/`). Это ни на что не влияет: при создании проекта их можно разложить по папкам как выше — `namespace InternetCafeMP` везде один и тот же.

---

## 4. Сборка DLL и размещение

> **Короткий путь**: готовые DLL уже собраны — скачайте `InternetCafeMP.dll` и `LiteNetLib.dll` со страницы [Releases](https://github.com/itttib21-lab/happy/releases) (они же лежат в `Installer\dist\` репозитория и собираются автоматически на GitHub Actions) и запустите `Installer\InternetCafeMP-Installer.exe`: он сам найдёт игру, при необходимости скачает мод из Releases, поставит BepInEx, скопирует файлы и откроет порт в брандмауэре (§4.5). Если DLL нет рядом с exe и в `dist\`, установщик попробует собрать мод из исходников (`InternetCafeMP.csproj`), а затем — скачать с Releases. Ниже — установка вручную.

### 4.1 Сборка
```bat
cd D:\Dev\InternetCafeMP
dotnet build -c Release
:: с автокопированием в игру:
dotnet build -c Release -p:CopyToPlugins=true
:: другая папка игры:
dotnet build -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Internet Cafe Simulator 2"
```
Или в VS: конфигурация **Release** → *Build → Build Solution*.

**Без игры и без Visual Studio — сборка в CI.** В репозитории есть `.github/workflows/build-mod.yml`: на каждый push GitHub Actions собирает мод на `windows-latest`, кладёт готовые `InternetCafeMP.dll` + `LiteNetLib.dll` в `Installer\dist\` (коммит в ту же ветку — только если менялись `*.cs`/`*.csproj`, чтобы не засорять историю) и прикладывает их артефактом `InternetCafeMP-mod-v*` на вкладке **Actions**. Ничего устанавливать не нужно: игры на раннере нет, поэтому `BepInEx.dll` берётся из официального архива BepInEx 5.4.23.6, а модули UnityEngine — из NuGet-пакета `UnityEngine.Modules` 2021.3.33 (режим `-p:UseUnityModulesPackage=true` в `InternetCafeMP.csproj`); `Assembly-CSharp` не требуется — мод обращается к игре только через рефлексию. Если в сообщении коммита есть маркер `[release]`, CI дополнительно публикует GitHub Release `v<версия из Plugin.cs>` с обеими DLL — именно оттуда установщик и забирает мод (`https://github.com/itttib21-lab/happy/releases/latest/download/InternetCafeMP.dll`). При ошибке сборки CI коммитит в ветку `ci-logs/build.log`, то есть полный вывод компилятора можно читать прямо в репозитории.

Результат: `bin\Release\InternetCafeMP.dll` и рядом `bin\Release\LiteNetLib.dll`.
**Проверьте**, что в `bin\Release\` **нет** `0Harmony.dll`, `BepInEx.dll`, `UnityEngine*.dll`, `Assembly-CSharp.dll` — если есть, у соответствующей ссылки включён Copy Local; отключите.

### 4.2 Размещение (на хосте и на каждом клиенте — идентично)
```
<GameFolder>\BepInEx\plugins\InternetCafeMP\
├── InternetCafeMP.dll
└── LiteNetLib.dll
```
Обе DLL на всех машинах — **одинаковых версий** (соберите один раз и раздайте один и тот же набор). Сравнить можно хешем: `certutil -hashfile LiteNetLib.dll SHA256`.

### 4.3 Первый запуск
1. Запустите игру (через Steam). Откройте `BepInEx\LogOutput.log` и найдите:
   * строки `Chainloader` — BepInEx инициализировался;
   * строку вида `[Info   :Internet Cafe MP] Запуск v0.1.0...` — плагин загрузился;
   * **`[Info   :Internet Cafe MP] Успешно загружен. Порт: 7777, Макс. игроков: 4`** — главный признак, что всё в порядке;
   * строки хендлеров, например `[InternetCafeMP.WorldSync] Класс мебели не найден по кандидатам (...) TODO: найти в DnSpy` — это **нормально**: классы игры ещё не найдены (плейсхолдеры), синхронизация мебели будет работать на заглушках, пока вы не впишете реальные имена.
2. В `BepInEx\config\` появится **`com.internetcafemp.mod.cfg`** (имя = GUID плагина). Ключевое:
   ```ini
   [Network]
   DefaultPort = 7777
   MaxPlayers = 4            ;; хост + 3 клиента
   AutoConnectIP =           ;; если указать — подставится в поле IP клиента при открытии меню

   [Chat]
   ChatEnabled = true

   [Sync]
   InterpolationSpeed = 10
   TransformSendRate = 20
   NpcTransformSendRate = 10
   FurnitureColliderEnableDelay = 0.5
   ```
   Значения должны быть одинаковыми у хоста и клиентов (особенно порт).
3. В игре нажмите **F10** — откроется окно «Internet Cafe Simulator 2 — Multiplayer (Radmin VPN)». Если открылось — сборка и загрузка точно в порядке.

### 4.4 Типичные ошибки при загрузке
| Симптом в `LogOutput.log` | Причина | Решение |
|---|---|---|
| Нет строки «Internet Cafe MP» вообще | DLL не в `plugins`, или BepInEx не тот (IL2CPP-сборка), или `.NET 4.7.2`-сборка не загрузилась | Проверить путь, Mono (§1.2 п.2), `[Error ...]` выше по логу |
| `FileNotFoundException: LiteNetLib` / `Could not load file or assembly 'LiteNetLib'` | `LiteNetLib.dll` не лежит рядом с модом | Положить `LiteNetLib.dll` в ту же папку |
| `TypeLoadException`/`MissingMethodException` с упоминанием `LiteNetLib` | На машине другая версия `LiteNetLib.dll` (например, 2.x) | Положить 1.3.5 |

### 4.5 Установка одной кнопкой: `Installer\InternetCafeMP-Installer.exe`
Что делает (Windows 10/11, x64):
1. Запрашивает права администратора (UAC) — они нужны для папки Steam и брандмауэра.
2. **Сам находит игру**: реестр Steam (`SteamPath`) → `steamapps\libraryfolders.vdf` → `appmanifest_1563180.acf` → типовые `steamapps\common\Internet Cafe Simulator 2`, плюс раздел «Удаление программ» для не-Steam копий. Несколько копий — спросит; ничего не нашёл — диалог выбора папки.
3. Проверяет, что это Unity **Mono** (есть `<Игра>_Data\Managed\Assembly-CSharp.dll`, нет `GameAssembly.dll`) и что стоит .NET Framework 4.7.2+.
4. Ставит **BepInEx 5.4.23.6 win x64** (скачивает zip с GitHub; уже установлен — не трогает).
5. Кладёт **LiteNetLib.dll 1.3.5** (из папки установщика / `dist\` / `bin\Release`, иначе из NuGet-пакета) и **InternetCafeMP.dll** (из папки установщика / `dist\` / `bin\Release`, иначе с GitHub Releases) в `BepInEx\plugins\InternetCafeMP\`. Устаревшие копии в корне `plugins` удаляет.
6. Добавляет правило брандмауэра «InternetCafeMP UDP 7777» (входящий UDP) — то, что в §5.2 делается вручную.

Откуда берётся `InternetCafeMP.dll` (по порядку):
1. **`Installer\dist\`** — готовые DLL, которые собирает GitHub Actions (workflow `.github/workflows/build-mod.yml`) и коммитит в ветку после каждого push. Клонировали/скачали репозиторий — DLL уже на месте, ничего собирать не нужно. Те же DLL доступны как артефакт `InternetCafeMP-mod-v*` на вкладке **Actions**.
2. **Рядом с exe** — `InternetCafeMP.dll` и `LiteNetLib.dll` (например, из `bin\Release\` после `dotnet build`, §4.1), или ключи `-ModDll`/`-LiteNetLibDll`.
3. **Автосборка**: если DLL нет, а рядом с установщиком (или у его предков) лежит `InternetCafeMP.csproj`, установщик сам выполняет сборку (`dotnet build` из .NET SDK 8+ или `MSBuild.exe` из VS 2022 — ищется через `vswhere`) с `-p:GameDir=<папка игры>`, и берёт `bin\Release\*.dll`. Явно: `-Build`; отключить: `-NoBuild`; другая папка исходников: `-SourceDir`.
4. **GitHub Releases** — `https://github.com/itttib21-lab/happy/releases/latest/download/InternetCafeMP.dll` (если релиз опубликован).

Сборка в CI идёт без игры: `BepInEx.dll` берётся из официального архива, модули UnityEngine — из NuGet-пакета `UnityEngine.Modules` (`-p:UseUnityModulesPackage=true` в `InternetCafeMP.csproj`), `Assembly-CSharp` не нужен (мод использует только рефлексию).

| Ключ | Смысл |
|---|---|
| `-GameDir "D:\...\Internet Cafe Simulator 2"` | не искать, а использовать эту папку |
| `-ModDll <путь>`, `-LiteNetLibDll <путь>`, `-BepInExZip <путь>` | явные пути к файлам (офлайн-установка) |
| `-NoDownload` | ничего не скачивать |
| `-NoFirewall` | не трогать брандмауэр (клиентам не нужно) |
| `-Build` | собрать мод из исходников (`..\InternetCafeMP.csproj`) и поставить результат |
| `-BackupSaves` | сначала скопировать сохранения игры в `<папка игры>\InternetCafeMP-Backups\<дата>` |
| `-Force` | переустановить BepInEx |
| `-Yes` | без вопросов (автоустановка) |
| `-WhatIf` | показать план, ничего не меняя |
| `-Uninstall` | удалить мод (`BepInEx\plugins\InternetCafeMP`, правило брандмауэра); с `-RemoveBepInEx` — и BepInEx целиком |
| `-NoElevate` | не просить UAC (тогда без брандмауэра; запись в `Program Files` может не удаться) |

Коды возврата: `0` OK; `1` ошибка; `2` игра не найдена; `3` ошибка скачивания; `4` не найдена DLL мода; `5` отменено; `6` IL2CPP/не Mono; `7` нужны права администратора.

Что ожидать от Windows: exe без цифровой подписи, поэтому SmartScreen покажет «Windows защитила ваш компьютер» → **Подробнее → Выполнить в любом случае**. Некоторые антивирусы реагируют на «exe, который распаковывает .ps1 в %TEMP% и запускает PowerShell с `-ExecutionPolicy Bypass`» — это и есть механизм установщика, исходники открыты (`Installer\installer.c`, `Installer\install.ps1`). Если это неприемлемо — ставьте вручную (§4.2) или запустите `Installer\install.ps1` напрямую из PowerShell от имени администратора (`powershell -ExecutionPolicy Bypass -File .\install.ps1`), тогда exe не нужен вовсе.

### 4.6 Пересборка установщика
Нужно только если вы правите `install.ps1` или `installer.c` (скрипт встроен в exe как массив байт). Кросс-компиляция через Zig — работает из Linux/macOS/Windows, Visual Studio не нужен:
```bat
pip install ziglang
python Installer\build_exe.py
:: -> Installer\InternetCafeMP-Installer.exe (PE32+ x64, ~130 КБ)
```
`build_exe.py` читает версию из `$script:InstallerVersion` в `install.ps1`, приводит скрипт к UTF-8 BOM + CRLF (PowerShell 5.1 без BOM читает файл как ANSI), генерирует `Installer\build\installer_script.h` и вызывает `zig cc -target x86_64-windows-gnu`. Полученный exe зависит только от системных DLL (UCRT есть в Windows 10+).
| `[Error :Internet Cafe MP] Критическая ошибка в Awake: ...` | Исключение в конструкторе конфига/сети/UI | Читать стек, поправить, пересобрать |
| `[Warning:Internet Cafe MP] Legacy Input недоступен` | У игры Active Input Handling = Input System | F10 не сработает; нужен обход через game-ввод (TODO) |
| `Could not load file or assembly '0Harmony, Version=2.10...'` | В `plugins` попал чужой `0Harmony.dll` | Удалить его из `plugins` (`ExcludeAssets="runtime"` в csproj) |

---

## 5. Настройка Radmin VPN и тест

### 5.1 Сеть
1. Установить Radmin VPN на **обе** машины (§1.5), запустить, нажать «Включить» (кнопка питания вверху) — статус сети должен стать зелёным.
2. Создать сеть: одна машина — *Создать сеть* (имя + пароль), остальные — *Присоединиться* с теми же именем и паролем.
3. После подключения у каждой машины появится адрес **26.x.x.x** (виден в окне Radmin). Проверить на обеих:
   ```bat
   ipconfig | findstr /i "26\."
   ```
   Интерфейс Radmin должен быть в состоянии «Работает» (`GetLocalRadminIP()` мода ищет именно адреса `26.` среди активных интерфейсов).
4. С **клиента** проверить доступность хоста:
   ```bat
   ping 26.x.x.x        :: IP хоста из Radmin
   ```
   Если ping не проходит — дальше идти бессмысленно: чините Radmin (одна сеть? включён? антивирус блокирует драйвер Radmin?).

### 5.2 Брандмауэр Windows (на хосте)
> Если игру настраивали через `Installer\InternetCafeMP-Installer.exe` (§4.5) без `-NoFirewall`, правило уже добавлено — этот раздел можно пропустить (проверка: `Get-NetFirewallRule -DisplayName "InternetCafeMP UDP 7777"`).

Для входящего UDP-трафика на порт 7777 нужно правило. PowerShell **от администратора** на машине хоста:
```powershell
New-NetFirewallRule -DisplayName "InternetCafeMP UDP 7777" -Direction Inbound -Protocol UDP -LocalPort 7777 -Action Allow -Profile Any
```
Или (на время теста) разрешить самой игре:
```powershell
New-NetFirewallRule -DisplayName "Internet Cafe Simulator 2" -Direction Inbound -Program "C:\Program Files (x86)\Steam\steamapps\common\Internet Cafe Simulator 2\Internet Cafe Simulator 2.exe" -Action Allow
```
Исходящий трафик Windows по умолчанию разрешён — на клиентах ничего добавлять не нужно. Сторонние антивирусы (Kaspersky и т.п.) — проверьте отдельно, что они не блокируют игру.

Проверить, что хост действительно слушает порт (после «Создать сервер»):
```bat
netstat -ano -p UDP | findstr :7777
```
Должна появиться строка `0.0.0.0:7777` с PID игры (`tasklist /fi "imagename eq Internet Cafe Simulator 2.exe"` — сверить PID).

### 5.3 Сценарий теста «хост + клиент»
1. **Хост**: запустить игру → загрузить/начать сохранение → **F10** → блок «Хост» → убедиться, что «Локальный IP» показывает `26.x.x.x (Radmin VPN)` → **«Создать сервер»**.
   * В журнале: `Сервер создан: 26.x.x.x:7777. Ожидание игроков... (максимум 4)`.
   * В HUD слева вверху: `MP: HOST | Ping: — | Players: 1/4`.
   * Если в блоке «Хост» красная строка «Radmin VPN не найден» — мод не видит интерфейс 26.x: проверьте §5.1, нажмите «Обновить».
2. **Клиент**: запустить игру → войти в **своё** сохранение (см. предупреждение ниже) → **F10** → блок «Клиент» → «IP-адрес хоста» = `26.x.x.x` хоста, «Порт» = `7777` → **«Подключиться»**.
   * В журнале: `Подключение к 26.x.x.x:7777...` → `Подключено к хосту 26.x.x.x:7777. Ожидание данных мира...` → `В игре: хост «...».`
   * В HUD: `MP: CLIENT | Ping: 12 ms | Players: 2/4`.
   * У хоста в журнале: `Подключён игрок 1 (...)` → `В игре: игрок «...»`.
   * Если через ~8 с появилось `Не удалось подключиться ... (таймаут)` — см. §6.4.
3. **В игре**:
   * оба видят клоны друг друга (заглушки-капсулы, пока префаб игрока не найден) и ник над головой;
   * движение плавное, без рывков (при плохом канале — увеличьте `InterpolationSpeed`);
   * у клиента NPC кафе — клоны с отключённым AI, ходят/сидят за ПК так же, как у хоста;
   * клиент **не может** тратить деньги и размещать/удалять мебель (кнопки игры заблокированы патчами; запрос покупки уходит хосту);
   * HUD показывает пинг и число игроков.
4. **Отключение**: клиент закрывает игру или жмёт F10 → «Отключиться». У хоста: `Игрок 1 отключился`, HUD `Players: 1/4`. Повторное подключение того же клиента должно пройти без перезапуска хоста.
5. **Лимит**: при попытке подключить 4-го клиента хост пишет `Host: лимит игроков (4) превышен, отклоняю ...`, клиент получает «Не удалось подключиться».

> ⚠️ **Сохранения.** Клиент тоже запускает игру со своим сохранением, и его игра пишет свой сейв. Мир клиента строится из состояния хоста (локальная мебель удаляется, деньги блокируются), но другие системы игры продолжают сохраняться локально. Для тестов используйте **отдельный/резервный профиль сохранения** и сделайте бэкап папки `%USERPROFILE%\AppData\LocalLow\Cheesecake Dev\Internet Cafe Simulator 2\` (путь Unity `persistentDataPath`; если компания другая — найдите папку в `LocalLow`).

### 5.4 Тест на одной машине (опционально)
Технически можно: хост `127.0.0.1:7777`, клиент подключается к `127.0.0.1`. Нужно запустить **два экземпляра** игры — Steam по умолчанию этого не даёт; запускайте `Internet Cafe Simulator 2.exe` напрямую из папки (без лаунчера) для второго экземпляра. Удобно для быстрой проверки сборки, но сетевые проблемы (фаервол, Radmin) так не воспроизводятся.

---

## 6. Отладка

### 6.1 Как читать `BepInEx\LogOutput.log`
Формат строки: `[Уровень :Источник] Сообщение`.
* **Уровни**: `[Fatal]`, `[Error]`, `[Warning]`, `[Message]`, `[Info]`, `[Debug]`, `[Trace]`. По умолчанию в файл пишутся все, кроме `Debug`/`Trace` (см. §6.2).
* **Источники мода**: `Internet Cafe MP` (плагин, `Plugin.cs`), `InternetCafeMP.PlayerSync`, `InternetCafeMP.NpcSync`, `InternetCafeMP.EconomySync`, `InternetCafeMP.WorldSync`, `InternetCafeMP.WorldSync`.
* **Полезные фильтры** (PowerShell):
  ```powershell
  Select-String -Path "BepInEx\LogOutput.log" -Pattern "Internet Cafe MP|InternetCafeMP"     # только мод
  Select-String -Path "BepInEx\LogOutput.log" -Pattern "\[Error|\[Warning|\[Fatal"            # все проблемы
  Get-Content "BepInEx\LogOutput.log" -Wait -Tail 50                                           # «хвост» в реальном времени
  ```
* **Что искать по порядку** при проблеме с подключением:
  1. Хост — `Host запущен на порту 7777` → иначе `[NetworkManager] Не удалось запустить Host на порту 7777` (порт занят).
  2. Хост — `Host: пир подключился id=...` → если её нет при подключении клиента, пакет до хоста не дошёл (сеть/фаервол).
  3. Хост — `[PlayerSync] Игрок '...' присоединился: PlayerId=..., протокол v2` → иначе `[PlayerSync] ... версия протокола X != 2 — отказ` (разные версии мода).
  4. Клиент — `Client: подключено к серверу ...` → `[PlayerSync] HandshakeRequest отправлен` → `EconomySnapshot/WorldSnapshot` получены → `снапшот мира применён`.
  5. Клиент — `[GameObjects] Локальный игрок найден: …` (если нет — позиция не шлётся, см. §6.4 п. 13), `[WorldSync] Client: шаблон мебели '…' построен…`.
  6. `[WorldSync] Класс мебели не найден ...` / `[EconomySync] ... не найден` / `[ShopBridge] … не найден` — не ошибки подключения: авто-поиск не нашёл класс, соответствующая часть работает на заглушке (см. §6.5).

### 6.2 Включить Debug-уровень
`BepInEx\config\BepInEx.cfg`:
```ini
[Logging.Disk]
LogLevels = All          ;; по умолчанию: Fatal, Error, Warning, Message, Info
```
После этого в файл пойдут `[Debug]`-строки мода, в том числе **каждый входящий сетевой пакет**: `[Debug :Internet Cafe MP] [NetworkManager] Получен пакет от 26.1.2.3:51344 (37 б, ReliableOrdered)`. Это главный инструмент «доходит ли трафик».
Для консольного окна: `[Logging.Console] Enabled = true` (и `AppendLog = false`, чтобы не дублировать).

### 6.3 Встроенный лог LiteNetLib
LiteNetLib пишет внутренние события (отказы в подключении, таймауты, ошибки сокетов) через `NetDebug.Logger` (интерфейс `INetLogger`, 1.3.5). **Уже встроено** — вложенный класс `NetworkManager.LiteNetLogger` (префикс `[LiteNetLib]`: Error/Warning → в лог как есть, Info → `LogInfo`, Trace → только при включённом Debug). Отдельно ничего добавлять не нужно; ниже — как это сделано (для справки):

```csharp
// NetworkManager(ModConfig config, ManualLogSource logger) — после присвоения _logger:
NetDebug.Logger = new LiteNetLogger(_logger);

/// <summary>Перенаправляет внутренний лог LiteNetLib в BepInEx.</summary>
private sealed class LiteNetLogger : INetLogger
{
    private readonly ManualLogSource _log;
    public LiteNetLogger(ManualLogSource log) { _log = log; }
    public void WriteNet(NetLogLevel level, string str, params object[] args)
    {
        string message = "[LiteNetLib] " + (args != null && args.Length > 0 ? string.Format(str, args) : str);
        if (level == NetLogLevel.Error) _log.LogError(message);
        else if (level == NetLogLevel.Warning) _log.LogWarning(message);
        else _log.LogDebug(message);
    }
}
```
Строки `Trace`/`Info` видны только при `LogLevels = All` (§6.2).

### 6.4 «Клиент не видит сервер» — разбор

> **Сначала сверьте версии.** В `LogOutput.log` обеих машин должно быть `Loading [Internet Cafe MP 0.1.4]`.
> В v0.1.3 и более ранних хост **не отвечал на запросы подключения вообще**: `NetworkManager` не был подписан на
> `ConnectionRequestEvent`, а LiteNetLib 1.x без подписчика молча выбрасывает запрос — клиент ждёт до таймаута и пишет
> «хост не ответил». Исправлено в v0.1.4, поэтому старая DLL на хосте и новая на клиенте (или наоборот) не соединится.

| # | Признак | Причина | Решение |
|---|---|---|---|
| 1 | У клиента в журнале `Не удалось подключиться ... (таймаут 8 с)`; у хоста **нет** строки «пир подключился» | Пакеты клиента не доходят до хоста: брандмауэр хоста (UDP 7777 inbound), антивирус | §5.2 — правило фаервола на хосте; временно отключить фаервол для проверки |
| 2 | То же, что 1, но фаервол отключён | Разные сети Radmin / Radmin выключен / ping не идёт | `ping 26.x.x.x` с клиента; обе машины — в одной сети Radmin |
| 3 | То же, что 1, ping проходит | Введён не тот IP (например, `192.168…` или `127.0.0.1`), не тот порт; клиент в поле «IP» ввёл свой адрес | IP — из окна Radmin **хоста**; порт 7777; у хоста в меню «Локальный IP» = `26.` |
| 4 | У хоста «Не удалось запустить Host на порту 7777» | Порт занят (второй экземпляр игры, другой мод) | `netstat -ano -p UDP \| findstr :7777`, закрыть процесс или сменить `DefaultPort` у **всех** |
| 5 | У хоста `[PlayerSync] ... версия протокола X != 2 — отказ` | Разные версии мода (DLL собраны из разных исходников) | Собрать один раз, раздать один и тот же `InternetCafeMP.dll` |
| 6 | У клиента при старте `TypeLoadException`/`MissingMethodException` (`LiteNetLib`) | Разные версии `LiteNetLib.dll` (или 2.x) | `LiteNetLib.dll` 1.3.5 везде, хеш совпадает |
| 7 | У хоста `Host: лимит игроков (4) превышен, отклоняю` | Уже 3 клиента | Отключить лишнего или поднять `MaxPlayers` (не тестировалось >4) |
| 8 | Клиент подключился (`Подключено к хосту`), но мир пустой/нет игроков | Handshake не дошёл / версия протокола / ошибка в хендлерах | `[Debug]`-лог (§6.2): искать `[PlayerSync]`, `[WorldSync] снапшот мира применён`, `[Error ...]` |
| 9 | Хост подключил Radmin **после** «Создать сервер» | Не мешает (сокет слушает все интерфейсы), но в меню мог показаться не-26.x IP | Нажать «Обновить» в блоке «Хост» |
| 10 | Кнопки «Создать сервер»/«Подключиться» серые | Активна сессия (`Role ≠ None`) | «Остановить сервер» / «Отключиться», затем заново |
| 11 | Плагин не загрузился (нет «Internet Cafe MP» в логе) | Нет DLL в `plugins`; BepInEx IL2CPP-сборка; нет `LiteNetLib.dll` рядом | §4.2, §1.2 п.2, §4.4 |
| 12 | `[WorldSync] Класс мебели не найден`, `[EconomySync] ... не найден`, `[ShopBridge] … не найден` | Авто-поиск не нашёл класс игры | Не ошибка подключения; соответствующая часть на заглушке. См. §6.5 — как вписать имя вручную |
| 13 | Клиент подключился, чужой игрок виден, а **вас** никто не видит / вы «стоя на месте» | `[GameObjects] Локальный игрок не найден` — не удалось определить тело игрока (позиция не отправляется) | `[Debug]`-лог: `[GameObjects] Локатор: …`. Если найден неверный тип — вписать точное имя в `PlayerSyncHandler.GameObjects.PlayerComponentNames` |
| 14 | У клиента мебель — кубы с надписью `Furniture N item M`, а в логе `[WorldSync] Префаб/шаблон мебели не найден` | В сцене клиента нет объекта того же класса, что у хоста (например, у клиента ещё ничего не куплено) | Не ошибка: при появлении в сцене объекта этого класса шаблон построится автоматически; префаб по itemId — §6.5 п. 3 |
| 15 | Установщик: `Установка прервана (код 2)` — «Игра не найдена автоматически» | Нет в Steam-библиотеках / не-Steam копия / папка называется иначе | Запустить с `-GameDir "D:\...\Internet Cafe Simulator 2"`; в папке должен быть `<Имя>_Data\Managed\Assembly-CSharp.dll` |
| 16 | Установщик: `код 4` — «InternetCafeMP.dll не найден» | DLL нет ни рядом с exe, ни в `dist\`, автосборка не удалась, Releases пуст | Готовые DLL лежат в `Installer\dist\` и публикуются в [Releases](https://github.com/itttib21-lab/happy/releases) — установщик скачивает их сам (нужен интернет). Иначе: запустить из папки `Installer\` репозитория (автосборка через `dotnet`/MSBuild VS 2022), `-Build`, `-SourceDir`, или явно `-ModDll`/`-LiteNetLibDll` |
| 17 | Установщик: `код 3` — «Не удалось скачать» | Нет интернета / прокси / блокировка github.com или nuget.org | Скачать вручную `BepInEx_win_x64_5.4.23.6.zip` и передать `-BepInExZip`, LiteNetLib — `-LiteNetLibDll`; или `-NoDownload` |
| 18 | Установщик: `код 6` — «GameAssembly.dll … IL2CPP» | Сборка игры IL2CPP, а не Mono | Этот мод и BepInEx 5 Mono не подойдут; нужна IL2CPP-версия BepInEx и другая сборка мода (вне scope) |
| 19 | При запуске exe — «Windows защитила ваш компьютер» (SmartScreen) | exe без подписи | **Подробнее → Выполнить в любом случае**; исходник открыт (§4.6) |
| 20 | У клиента «хост не ответил», а в логе **хоста** нет строки `Запрос на подключение от … ПРИНЯТ` | Мод ≤ 0.1.3 на хосте (нет подписки на `ConnectionRequestEvent`) либо хост не нажал «Создать сервер» | Обновить обе машины до v0.1.4+ (одинаковые DLL из одного релиза); в логе хоста должно быть `Host запущен: порт 7777 (сокет слушает 7777)` |
| 21 | У хоста есть `Host запущен: порт …`, у клиента `reason=ConnectionFailed — хост не ответил на запрос подключения`, строки «Запрос на подключение» нет | Пакеты не доходят: брандмауэр хоста, Radmin, неверный IP/порт | `ping 26.x.x.x` с клиента; правило «InternetCafeMP UDP 7777» на хосте (§5.2); IP — из Radmin **хоста**, порт совпадает с `DefaultPort` |
| 22 | У хоста `Запрос от … отклонён: ключ не "InternetCafeMP"` | Клиент с другой сборкой/модом (ключ не совпал) | Одна и та же версия мода на всех машинах |
| 23 | У хоста `Запрос от … отклонён: лимит игроков 4` | Уже подключены 3 клиента | Отключить лишнего или поднять `MaxPlayers` в конфиге (не тестировалось >4) |
| 24 | В логе десятки `[Warning: HarmonyX] AccessTools.TypeByName: Could not find type named …` | Мод ≤ 0.1.3 искал классы игры через `AccessTools.TypeByName` (каждый промах — предупреждение) | Не ошибка; в v0.1.4 поиск заменён на «тихий». Реальные промахи авто-поиска видны по строкам `[EconomySync] … не найден`, `[WorldSync] Класс мебели не найден` |
| 25 | Чужой игрок — белая капсула вместо человека; в логе «Шаблон модели игрока не построен … использую временную капсулу» | Мод ≤ 0.1.4 строил шаблон тела только из локального игрока, а в игре от первого лица в его иерархии обычно одни руки | В v0.1.5 шаблон берётся из полноценного персонажа сцены (NPC/посетитель): в логе — «Шаблон модели игрока построен из персонаж сцены '…'». Капсула остаётся, только если в сцене нет подходящих моделей (например, вы в главном меню) |
| 26 | Чужой персонаж «торчит из стены» или провалился в пол | У чужого рига опорная точка не в ногах | В v0.1.5 модель выравнивается по нижней границе рендеров (ноги стоят в «точке ног» из сети) |
| 27 | Тело чужого игрока закрывает весь экран, кажется что «не можешь двигаться» | Оба заспавнились в одной точке: у каждого своя копия игры, и стартовые позиции совпадают | В v0.1.5 модель скрывается, когда аватар вплотную к камере; отойдите на шаг — появится снова |
| 28 | Клиент подключился **из главного меню**, но «Ожидание данных мира…» и в сцене ничего нет | В сцене клиента ещё не загружен мир — снапшоту хоста нечего применять, локальный игрок отсутствует | В v0.2.0 после handshake клиент **принимает сохранения хоста** (`[SaveSync] Принимаю мир хоста: N файлов…`), свои копирует в `InternetCafeMP-Backup`; после «Мир хоста получен» — нажмите «Продолжить»/«Загрузить» в главном меню, мир загрузится и снапшот применится |
| 29 | «Хост не передал мир: …» | Передача сохранений не удалась: `Sync/TransferHostSaves = false` у хоста, превышен лимит (8 МБ файл / 32 МБ всё / 512 файлов), ошибка чтения/записи диска | Включите передачу в конфиге хоста или проверьте свободное место на диске клиента; играть можно и с тем сохранением, что уже есть |
| 30 | Чужой игрок — манекен из примитивов вместо полноценного персонажа | В сцене не нашлось ни одного подходящего персонажа (Animator + ≥10 костей), типичный случай — клиент в меню / только загрузился | Как только в сцене появится настоящий персонаж (посетитель, NPC), шаблон перестроится и модели игроков станут его клонами |
| 28 | Клиент: «Ожидание данных мира…» и ничего не происходит, свой персонаж не двигается | Подключились из главного меню (игра не загружена) либо хост не прислал WorldSnapshot | В журнале мода появится подсказка: «Локальный игрок не найден: … вы в главном меню?» или «Мир от хоста не получен за 15 с». Загрузите сохранение; проверьте лог хоста (строка «[WorldSync] Host: WorldSnapshot → …») |

### 6.5 DnSpy: если авто-поиск промахнулся (опционально)
Мод сам находит классы игры по именам-кандидатам и подстрокам (§0.2). DnSpy нужен, **только** если в логе «не найден» или найден не тот класс (например, `[GameObjects] Локальный игрок найден: CustomerController` — это NPC, а не игрок).
1. Открыть `Assembly-CSharp.dll` в **dnSpy** (или ILSpy). Найти классы: деньги — `Money`/`PlayerMoney`/`Shop`/`PlayerStats`; мебель — `Furniture`/`FurnitureManager`/`BuildManager`; игрок — `Player`/`FPSController`/`PlayerMovement`; время — `TimeManager`/`GameClock`; прогресс — `StatsManager`/`CafeManager`; сохранение — `Save*`/`GameSave`.
2. Быстрый приём для денег: найти UI-текст баланса → его скрипт → поле, которое он читает → ПКМ → *Analyze* → **Writes** — это методы изменения баланса; их имена вписать в `EconomyPatchTargets.ChangeMethodNames`, класс — в `EconomyBridge.MoneyTypeNames`.
3. Имена префабов/цен — таблица магазина (`itemId → prefab, price`), её реализовать в `WorldBridge.GetPrefab` и `EconomyBridge.GetPrice/TryPurchase`.
4. Каждое найденное имя **дописать первым** в соответствующий массив `*Names` (`PlayerComponentNames`, `FurnitureTypeNames`, `PcTypeNames`, `MoneyTypeNames`, `ShopTypeNames`, `SaveManagerTypeNames`…) — точные кандидаты проверяются раньше эвристики. Логи `[WorldSync] Мебель: класс ...`, `[GameObjects] Локальный игрок найден: ...`, `[SavePatches] Цели патча (N)` подтвердят результат.

---

## 7. Ограничения и что дальше

### 7.1 В MVP не входит
* **Физика**: синхронизация `Rigidbody` (выброшенные/уроненные предметы, двери) — только статичная мебель и позиции игроков/NPC.
* **Транспорт** — в Internet Cafe Simulator 2 отсутствует.
* **AI NPC на клиентах** — клиенты рендерят клоны с отключённой логикой; вся симуляция у хоста.
* **Сохранения**: канонический прогресс — только сохранение хоста. На клиенте методы `Save*` блокируются Harmony-патчем (`Patches/SavePatches.cs`, конфиг `Sync/BlockClientSaves`, по умолчанию `true`) — **но только если авто-поиск нашёл метод сохранения** (`[SavePatches] Цели патча` в логе). Если не нашёл — клиент продолжает писать свой сейв; бэкап (§5.3) обязателен.
* **Передача мира при подключении** (`SaveSyncHandler`, пакеты `SaveSync*`, конфиг `Sync/TransferHostSaves`, по умолчанию `true`): хост после handshake пересылает клиенту **все файлы из своей папки сохранений** (`Application.persistentDataPath`, обычно `%USERPROFILE%\AppData\LocalLow\*Internet*Cafe*`), чанками по 16 КБ, до 4 чанков за кадр, лимиты 8 МБ/файл, 32 МБ/всё, 512 файлов. Клиент до приёма копирует свои файлы в `<папка сохранений>\InternetCafeMP-Backup\<дата-время>\`, затем пишет файлы хоста. После приёма клиент должен загрузить это сохранение из главного меню («Продолжить»/«Загрузить»).
* **Свежий снимок после загрузки мира** (пакет `WorldRefreshRequest` = 31, `WorldSyncHandler.RefreshSnapshotTick`): handshake-снимок приходит клиенту ещё в меню и применять его не к чему. Клиент раз в секунду проверяет признак «мир загружен» (`GameObjects.IsWorldSceneLoaded` — персонаж найден не через камеру, — или в сцене есть мебель; через 30 с после подключения — принудительно). В момент загрузки: заглушки-кубы из меню удаляются, строятся шаблоны из локальной мебели, через 1,5 с уходит `WorldRefreshRequest`; хост отвечает `EconomySnapshot` + `WorldSnapshot` (+ все NPC). Пока мир загружен, снимок запрашивается заново не чаще раза в 15 с (самовосстановление); хост отвечает одному клиенту не чаще раза в 2 с. Заглушки-кубы в `EnsureClone` заменяются настоящими клонами, как только шаблон построен (`FurnitureTemplateLibrary.HasTemplate`).
* **Host migration** — при выходе хоста сессия заканчивается (пакет `HostMigration` зарезервирован на v2).
* **Чат UI** — пакеты `ChatMessage` и флаг `ChatEnabled` есть, окна чата нет.
* **Античит** — только серверная проверка баланса/цены при запросе покупки; валидация действий клиента (скорость, позиции) отсутствует.
* **Производительность** при >3 клиентах и на плохом канале не тестировалась.
* **Авто-поиск вместо плейсхолдеров**: классы игры (игрок, мебель, ПК, магазин, сохранение) определяются во время выполнения по именам-кандидатам и подстрокам (§0.2). Части, где класс не найден, работают на заглушках (кубы вместо мебели, манекен вместо модели, нет блокировки сейва) — это видно в логе. Время/прогресс кафе и префаб по itemId по-прежнему требуют DnSpy.

### 7.2 Производительность (что сделано в v0.1.3)
Горячие пути — каждый кадр (`Update`/`OnGUI`), каждый тик (20/10 Гц) и каждый пакет — проверены на аллокации и лишние нативные вызовы:

| Где | Было | Стало |
|---|---|---|
| `PlayerSyncHandler.SendLocalTransformTick` | 20 пакетов/с всегда, даже стоя на месте | Отправка только при смещении ≥ 0.1 м или повороте ≥ 1°; стоя — heartbeat 1 раз/с (`TransformHeartbeatSeconds`). `Sync/TransformSendRate` теперь — верхняя граница, а не константа трафика |
| `PlayerSyncHandler.SendLocalAnimationTick` | Повтор анимации без изменений каждые 0.2 с | Каждые 0.5 с (`AnimationFallbackInterval`) |
| `NetworkManager`, `PacketRouter` | `$"…"`-строка лога на **каждый** отправленный/принятый пакет (десятки в секунду), даже при выключенном Debug | Строка строится только если Debug реально выводится (`ModLog.DebugEnabled`, вычисляется один раз по слушателям BepInEx) |
| `NetworkManager.LiteNetLogger` | `string.Format` для всех уровней LiteNetLib | `Trace` пропускается при выключенном Debug, `Info` → `LogInfo` |
| `NpcGameBridge.FindNavMeshAgent` | `GetComponents<Component>()` — новый массив на каждый тик каждого NPC (200+ массивов/с при 20 NPC) | `GetComponent(typeof(NavMeshAgent))` — без аллокаций (тип разрешается один раз) |
| `NpcGameBridge.GetTarget` / `TryGetState` | `AccessTools.Property` ×2 на каждый тик; `value.ToString()` + разбор имени на каждый тик | Кэш `hasPath`/`destination` по типу агента; кэш «значение enum → NpcState» по типу NPC (строка создаётся один раз на новое значение) |
| `NpcGameBridge.FindAllNpcs`, `WorldBridge.FindAllFurniture`, `FindComponentsOfType` | `new List` + `ToArray()` на каждый вызов | Переиспользуемые буферы (`List<Component>`, действителен до следующего вызова) |
| `RemotePlayer` / `RemoteNpc` интерполяция | `Vector3.Lerp` + `Quaternion.Slerp` + 2 записи в transform каждый кадр, даже когда клон давно в цели | Флаг «осел»: в цели — transform не трогается (проверка смещения раз в 0.5 с), один `SetPositionAndRotation` вместо двух записей |
| `RemotePlayer` / `RemoteNpc` Animator | До 5 `SetFloat/SetBool` на кадр на каждого клона | Запись только изменившихся параметров |
| `WorldSyncHandler` клиент: поиск локальных дублей мебели | `FindObjectsOfType` по каждому классу каждую секунду | Каждые 3 с (`ClientReconcileIntervalSeconds`); на хосте сверка осталась 1 с |
| `UIManager` HUD | Конкатенация строк + `CalcSize` (текстовая расложка IMGUI) 60 раз/с | Кэш строки и размера; пересчёт только при изменении роли/ping/числа игроков (~1 раз/с) |
| `UIManager` неймплейты | `" [хост]"`-конкатенация + `CalcSize` на каждого игрока каждый кадр | Кэш текста/размера по id игрока; сброс при смене ника/роли хоста |
| `UIManager.UpdateKnownPlayers` | Сверка списка игроков для журнала каждый кадр | 4 раза/с |

Что сознательно **не** меняли: пакеты остаются классами (один маленький объект на пакет — переделка в `struct` затронула бы весь `PacketRouter`, выигрыш небольшой); `FindObjectsOfType` на хосте (сверка NPC/мебели раз в 1 с) — стоимость нативного обхода сцены приемлема, а реже — значит дольше замечать новые объекты.

Как проверить эффект: `LogLevels = All` не включать (при выключенном Debug логи больше не стоят ничего); в Unity-профилировщике (или `Platform.Profiler` через BepInEx-отладку) смотреть `GC Alloc` в кадре — в покое (все стоят) аллокаций на кадр почти не остаётся, кроме пакетов.

### 7.3 Roadmap
| Версия | Что |
|---|---|
| **v0.2 — Проверка авто-поиска в игре** | Прогнать тест (§5.3) и сверить лог с §0.2: если что-то «не найдено» или найден неверный класс — вписать точные имена из DnSpy (§6.5). Преfabs мебели по itemId (`WorldBridge.GetPrefab`), время/прогресс кафе, голова модели для неймплейта. Чат-окно на IMGUI (`ChatMessage`). |
| **v0.3 — Сохранение и античит** | ~~Прогресс хоста сохраняется/загружается только хостом; при подключении клиент получает снапшот и не трогает свой сейв.~~ *(сделано в v0.2.0: клиент получает файлы сохранений хоста — `SaveSyncHandler`)* Автозагрузка полученного мира без лишних кнопок, серверная таблица цен вместо `GetPrice`-заглушки, rate-limit запросов покупки (не чаще N/сек), журнал транзакций с `TransactionId`, отклонение «невозможных» изменений баланса. |
| **v0.4 — Устойчивость** | Host migration (передача хоста при выходе), повторное использование `RequestId` при потере ответа, сжатие/дельта-кодирование трансформов, статистика потока в HUD (КБ/с), автоматический паузу игры при потере хоста. |
| **v1.0** | Тест на 4 игроках, документация по DnSpy-находкам, установщик/zip-релиз с фиксированными версиями LiteNetLib. |

---

## 8. Чек-лист «готово к тесту» (15 пунктов)

- [ ] **1.** BepInEx **5.4.23.6 x64** распакован в корень игры на **обеих** машинах; игра запущена один раз, появился `BepInEx\LogOutput.log` и `BepInEx\config\BepInEx.cfg`.
- [ ] **2.** Игра Mono: существует `Internet Cafe Simulator 2_Data\Managed\Assembly-CSharp.dll` (нет `GameAssembly.dll`).
- [ ] **3.** VS 2022 с workload «.NET desktop development» и **.NET Framework 4.7.2 targeting pack** (или .NET SDK 8+); `GameDir` в `InternetCafeMP.csproj` указывает на папку игры.
- [ ] **4.** `dotnet build -c Release` завершается с **0 Error**; предупреждения `BepInEx.Analyzers` (BEPxxx) прочитаны и поняты.
- [ ] **5.** Пакеты: `LiteNetLib` **1.3.5** (не 2.x), `Lib.Harmony` 2.4.3 с `ExcludeAssets="runtime"`, `BepInEx.Analyzers` 1.0.8.
- [ ] **6.** В `bin\Release\` есть `InternetCafeMP.dll` и `LiteNetLib.dll`; **нет** `0Harmony.dll`, `BepInEx.dll`, `UnityEngine*.dll`, `Assembly-CSharp.dll`.
- [ ] **7.** `InternetCafeMP.dll` + `LiteNetLib.dll` скопированы в `BepInEx\plugins\InternetCafeMP\` на обеих машинах — **одинаковые** файлы (хеш SHA256 совпадает).
- [ ] **8.** В `LogOutput.log` есть `[Info   :Internet Cafe MP] Успешно загружен. Порт: 7777, Макс. игроков: 4`, а между `Запуск v0.1.0` и этой строкой нет `[Error ...:Internet Cafe MP]`/`InternetCafeMP.*`.
- [ ] **9.** `BepInEx\config\com.internetcafemp.mod.cfg`: `DefaultPort = 7777`, `MaxPlayers = 4` — одинаково у хоста и клиентов; сохранения на обеих машинах — тестовые/с бэкапом.
- [ ] **10.** Radmin VPN включён на обеих машинах, обе в одной сети, `ipconfig` показывает `26.x.x.x`, `ping 26.x.x.x` (IP хоста) с клиента проходит.
- [ ] **11.** На хосте создано правило брандмауэра **UDP 7777 Inbound** (или брандмауэр временно отключён для теста); антивирус не блокирует игру.
- [ ] **12.** Хост: F10 → «Локальный IP» = `26.x.x.x (Radmin VPN)` → «Создать сервер» → журнал: `Сервер создан: 26.x.x.x:7777. Ожидание игроков...`; HUD `MP: HOST | Players: 1/4`; `netstat -ano -p UDP | findstr :7777` показывает слушающий порт.
- [ ] **13.** Клиент: F10 → IP хоста `26.x.x.x`, порт `7777` → «Подключиться» → журнал: `Подключено к хосту` и `В игре: хост «...»`; HUD `MP: CLIENT | Ping: N ms | Players: 2/4`; у хоста — `Подключён игрок 1` и `В игре: игрок «...»`.
- [ ] **14.** В игре: виден клон второго игрока и ник над головой, движение без рывков; у клиента NPC-клоны синхронны хосту; клиент не может потратить деньги и разместить/удалить мебель; у хоста в логе нет `[Error ...]` от `InternetCafeMP.*`.
- [ ] **15.** Отключение клиента: у хоста `Игрок 1 отключился`, HUD `Players: 1/4`; повторное подключение того же клиента проходит без перезапуска хоста; попытка подключить 4-го клиента отклоняется (`лимит игроков`), хост остаётся работоспособен.
