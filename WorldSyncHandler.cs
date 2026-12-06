using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Клон мебели/ПК на клиенте (не MonoBehaviour: данными владеет WorldSyncHandler).
    /// Позиция не интерполируется — мебель статична, применяется снапом.
    /// Коллайдеры отключаются при спавне и включаются через задержку (ModConfig.FurnitureColliderEnableDelay) —
    /// защита от физических багов, пока объект «не осел» после загрузки/снапшота.
    /// </summary>
    public sealed class RemoteFurniture
    {
        /// <summary>NetId мебели (выдаёт хост).</summary>
        public uint NetId { get; }

        /// <summary>Id предмета (тип мебели/ПК).</summary>
        public ushort ItemId { get; private set; }

        /// <summary>Текущая позиция.</summary>
        public Vector3 Position { get; private set; }

        /// <summary>Текущий yaw.</summary>
        public float Yaw { get; private set; }

        /// <summary>Кто разместил (PlayerId; 0 = хост/система).</summary>
        public ushort PlacedByPlayerId { get; set; }

        /// <summary>GameObject клона.</summary>
        public GameObject GameObject { get; private set; }

        /// <summary>Transform клона.</summary>
        public Transform Transform { get; private set; }

        /// <summary>Instance ID GameObject клона.</summary>
        public int InstanceId { get; }

        /// <summary>NetId ПК (ushort, для PcStateChange), если это ПК.</summary>
        public ushort? PcNetId { get; set; }

        /// <summary>ПК включён.</summary>
        public bool PcIsOn { get; set; }

        /// <summary>NetId NPC за ПК (0 = свободен). TODO: NetId ПК/NPC связываются через WorldBridge.GetOccupantNpcNetId.</summary>
        public uint OccupiedByNpcId { get; set; }

        /// <summary>PlayerId игрока за ПК (0 = нет).</summary>
        public ushort OccupiedByPlayerId { get; set; }

        /// <summary>Цена сеанса.</summary>
        public int SessionPrice { get; set; }

        /// <summary>Включены ли коллайдеры.</summary>
        public bool CollidersEnabled { get; private set; }

        /// <summary>Отладочная подпись заглушки (только пока нет ни префаба, ни шаблона).</summary>
        public TextMesh DebugLabel { get; set; }

        /// <summary>Полное имя типа компонента мебели в игре (ключ шаблона; присылает хост).</summary>
        public string TemplateKey { get; set; }

        private Collider[] _colliders;
        private float _colliderTimer;

        /// <summary>
        /// Создаёт запись клона.
        /// </summary>
        /// <param name="netId">NetId.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="gameObject">Уже созданный GameObject.</param>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        /// <param name="placedByPlayerId">Кто разместил.</param>
        /// <exception cref="ArgumentNullException">Если gameObject равен null.</exception>
        public RemoteFurniture(uint netId, ushort itemId, GameObject gameObject, Vector3 position, float yaw, ushort placedByPlayerId)
        {
            if (gameObject == null)
            {
                throw new ArgumentNullException(nameof(gameObject));
            }

            NetId = netId;
            ItemId = itemId;
            GameObject = gameObject;
            Transform = gameObject.transform;
            InstanceId = gameObject.GetInstanceID();
            Position = position;
            Yaw = yaw;
            PlacedByPlayerId = placedByPlayerId;
        }

        /// <summary>
        /// Применяет позицию/поворот мгновенно (мебель не интерполируется).
        /// </summary>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        public void ApplyPlacement(Vector3 position, float yaw)
        {
            Position = position;
            Yaw = yaw;
            if (Transform != null)
            {
                Transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            }
        }

        /// <summary>
        /// Отключает все коллайдеры клона и планирует их включение через enableDelay секунд (0 — оставить включёнными).
        /// </summary>
        /// <param name="enableDelay">Задержка, с.</param>
        public void CaptureColliders(float enableDelay)
        {
            if (GameObject == null)
            {
                CollidersEnabled = true;
                return;
            }

            _colliders = GameObject.GetComponentsInChildren<Collider>(true);
            if (enableDelay <= 0f)
            {
                // Сразу: включаем (у клонов из шаблона коллайдеры приходят выключенными).
                foreach (Collider collider in _colliders)
                {
                    if (collider != null)
                    {
                        collider.enabled = true;
                    }
                }

                CollidersEnabled = true;
                return;
            }

            foreach (Collider collider in _colliders)
            {
                if (collider != null)
                {
                    collider.enabled = false;
                }
            }

            CollidersEnabled = false;
            _colliderTimer = enableDelay;
        }

        /// <summary>
        /// Включает коллайдеры.
        /// </summary>
        public void EnableColliders()
        {
            if (_colliders != null)
            {
                foreach (Collider collider in _colliders)
                {
                    if (collider != null)
                    {
                        collider.enabled = true;
                    }
                }
            }

            CollidersEnabled = true;
        }

        /// <summary>
        /// Таймер включения коллайдеров.
        /// </summary>
        /// <param name="deltaTime">Время кадра.</param>
        public void TickColliders(float deltaTime)
        {
            if (CollidersEnabled)
            {
                return;
            }

            _colliderTimer -= deltaTime;
            if (_colliderTimer <= 0f)
            {
                EnableColliders();
            }
        }

        /// <summary>
        /// Обновляет отладочную подпись.
        /// </summary>
        public void RefreshDebugLabel()
        {
            if (DebugLabel == null)
            {
                return;
            }

            DebugLabel.text = PcNetId.HasValue
                ? "Furniture " + NetId + " item " + ItemId + (PcIsOn ? " PC: ON" : " PC: off")
                : "Furniture " + NetId + " item " + ItemId;
        }
    }

    /// <summary>
    /// Синхронизация мира кафе: мебель, ПК, прогресс (уровень/репутация), время суток. Включает FurnitureSyncHandler.
    ///
    /// Хост:
    ///  - реестр мебели: instance ID компонента → запись (NetId uint с 1; для ПК отдельный ushort NetId для PcStateChange);
    ///  - регистрация/перемещение/удаление обнаруживаются сверкой со сценой (FindObjectsOfType по классу мебели) раз в 1 с
    ///    и по сигналам FurniturePatches (Postfix на методах размещения/удаления) → FurniturePlace / FurnitureRemove (ReliableOrdered);
    ///  - состояние ПК (вкл/занят/цена) — на каждой сверке; при изменении → PcStateChange (ReliableOrdered);
    ///  - время: TimeSync (Sequenced) раз в 1 с и немедленно при смене Time.timeScale;
    ///  - прогресс кафе (уровень, репутация): при изменении → CafeProgress (ReliableOrdered);
    ///  - новому клиенту — WorldSnapshot чанками (unicast): уровень, репутация и весь список мебели.
    ///
    /// Клиент:
    ///  - FurniturePlace → Instantiate того же префаба (плейсхолдер WorldBridge.GetPrefab; иначе заглушка-куб),
    ///    локальные скрипты отключаются, Rigidbody.isKinematic, коллайдеры отключаются до «полной загрузки»
    ///    (ModConfig.FurnitureColliderEnableDelay), затем включаются; повторный пакет для того же NetId = перемещение (дубль не создаётся);
    ///  - FurnitureRemove → Destroy; PcStateChange → визуальное состояние ПК;
    ///  - TimeSync / CafeProgress → применяется к локальной игре (через WorldBridge, плейсхолдер) и поднимает события для UI;
    ///  - WorldSnapshot → сборка чанков → применение списка мебели/прогресса/времени, лишние клоны удаляются;
    ///  - локальное размещение мебели заблокировано FurniturePatches; всё, что заспавнилось локально, уничтожается сверкой раз в 1 с
    ///    (мир клиента = мир хоста).
    /// Классы мебели/ПК/времени игры пока неизвестны — см. WorldBridge.
    /// </summary>
    public class WorldSyncHandler : MonoBehaviour
    {
        /// <summary>Интервал сверки реестра мебели/ПК/прогресса (хост), с.</summary>
        public const float ReconcileIntervalSeconds = 1f;

        /// <summary>
        /// Интервал поиска локальных дублей мебели на клиенте, с. Каждый проход — FindObjectsOfType по каждому известному классу
        /// (нативный обход сцены), поэтому реже, чем на хосте: 3 с достаточно — дубликаты появляются только при загрузке сохранения.
        /// </summary>
        public const float ClientReconcileIntervalSeconds = 3f;

        /// <summary>Клиент: как часто обновлять снимок мира у хоста, пока мир загружен (самовосстановление после потерянных пакетов). сек.</summary>
        public const float WorldRefreshIntervalSeconds = 15f;

        /// <summary>Клиент: пауза перед запросом снимка после загрузки мира (сцена должна достроить мебель из сохранения), сек.</summary>
        public const float WorldRefreshDelaySeconds = 1.5f;

        /// <summary>Клиент: минимальная пауза между повторными запросами снимка, сек.</summary>
        public const float WorldRefreshRetrySeconds = 5f;

        /// <summary>Клиент: если признак «мир загружен» так и не сработал — через столько секунд после подключения считаем мир загруженным принудительно.</summary>
        public const float WorldLoadedForceAfterSeconds = 30f;

        /// <summary>Период TimeSync (Блок 1: 1 Гц), с.</summary>
        public const float TimeSyncIntervalSeconds = 1f;

        /// <summary>
        /// Размер чанка WorldSnapshot (payload), байт: ~30 записей мебели по 16 байт.
        /// Намеренно меньше стартового MTU LiteNetLib (576) с запасом на заголовки — чтобы чанки не фрагментировались.
        /// </summary>
        public const int SnapshotChunkSize = 500;

        /// <summary>Версия формата payload снапшота.</summary>
        public const byte SnapshotVersion = 1;

        /// <summary>Максимум записей мебели в снапшоте (TotalChunks — byte: 255 × 500 б ≈ 6000 записей по ~22 байта).</summary>
        public const int SnapshotMaxEntries = 7000;

        /// <summary>Порог смещения мебели (м), при котором хост повторно шлёт FurniturePlace.</summary>
        public const float FurnitureMoveThresholdMeters = 0.1f;

        /// <summary>Порог поворота мебели (градусы).</summary>
        public const float FurnitureYawThresholdDegrees = 2f;

        private static WorldSyncHandler _instance;
        private static ManualLogSource _log;
        private static readonly Dictionary<uint, RemoteFurniture> EmptyFurniture = new Dictionary<uint, RemoteFurniture>();

        /// <summary>
        /// Экземпляр обработчика (singleton). При первом обращении создаёт скрытый GameObject с DontDestroyOnLoad.
        /// </summary>
        public static WorldSyncHandler Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("InternetCafeMP.WorldSyncHandler");
                    go.hideFlags = HideFlags.HideAndDontSave;
                    DontDestroyOnLoad(go);
                    _instance = go.AddComponent<WorldSyncHandler>();
                }

                return _instance;
            }
        }

        /// <summary>
        /// Принудительно создаёт обработчик (вызывается из Plugin.Awake до PatchAll).
        /// </summary>
        public static void EnsureCreated()
        {
            if (Instance == null)
            {
                Log.LogWarning("[WorldSync] Не удалось создать WorldSyncHandler.");
            }
        }

        /// <summary>
        /// Логгер модуля (ленивая инициализация).
        /// </summary>
        internal static ManualLogSource Log
        {
            get
            {
                if (_log == null)
                {
                    _log = BepInEx.Logging.Logger.CreateLogSource("InternetCafeMP.WorldSync");
                }

                return _log;
            }
        }

        /// <summary>Время изменилось (обе роли): день, время суток 0–24, масштаб времени. Для UI (Блок 8).</summary>
        public static event Action<ushort, float, float> TimeChanged;

        /// <summary>Прогресс кафе изменился (обе роли): уровень, репутация.</summary>
        public static event Action<byte, int> CafeProgressChanged;

        /// <summary>Клиент: снапшот мира полностью получен и применён (можно входить в Playing).</summary>
        public static event Action WorldSnapshotReceived;

        /// <summary>
        /// Момент (Time.realtimeSinceStartup) последнего применённого WorldSnapshot. 0 — снимок ещё не применялся.
        /// Используется интерфейсом, чтобы подсказать пользователю, если мир от хоста не пришёл.
        /// </summary>
        public static float LastSnapshotAppliedAt { get; private set; }

        /// <summary>
        /// Клиент: мир считается загруженным (персонаж найден не через камеру, либо в сцене есть мебель, либо истёк
        /// <see cref="WorldLoadedForceAfterSeconds"/>). Пока false — снимок у хоста не запрашиваем (клиент в меню).
        /// </summary>
        public static bool WorldLoaded { get; private set; }

        /// <summary>Клиент: клон мебели создан/обновлён (NetId, ItemId).</summary>
        public static event Action<uint, ushort> FurnitureSpawned;

        /// <summary>Клиент: клон мебели удалён (NetId).</summary>
        public static event Action<uint> FurnitureRemoved;

        /// <summary>Клиент: состояние ПК изменилось (PcNetId, включён).</summary>
        public static event Action<ushort, bool> PcStateChanged;

        /// <summary>Текущий день (у хоста — из игры, у клиента — из TimeSync/снапшота).</summary>
        public static ushort CurrentDay { get; private set; } = 1;

        /// <summary>Текущее время суток 0–24.</summary>
        public static float CurrentTimeOfDay { get; private set; }

        /// <summary>Текущий масштаб времени.</summary>
        public static float CurrentTimeScale { get; private set; } = 1f;

        /// <summary>Уровень кафе.</summary>
        public static byte CafeLevel { get; private set; }

        /// <summary>Репутация кафе.</summary>
        public static int Reputation { get; private set; }

        /// <summary>
        /// Все клоны мебели на клиенте (NetId → запись), только для чтения.
        /// </summary>
        public static IReadOnlyDictionary<uint, RemoteFurniture> Furniture
        {
            get
            {
                WorldSyncHandler handler = _instance;
                return handler != null
                    ? (IReadOnlyDictionary<uint, RemoteFurniture>)handler._clones
                    : (IReadOnlyDictionary<uint, RemoteFurniture>)EmptyFurniture;
            }
        }

        /// <summary>
        /// Число объектов мебели под управлением хоста (0 на клиенте / без сети).
        /// </summary>
        public static int HostFurnitureCount
        {
            get { return _instance != null ? _instance._furniture.Count : 0; }
        }

        /// <summary>
        /// Является ли GameObject клоном мебели, созданным этим обработчиком (используется сверками).
        /// </summary>
        /// <param name="go">Проверяемый объект.</param>
        /// <returns>true, если это наш клон.</returns>
        public static bool IsRemoteFurnitureClone(GameObject go)
        {
            return _instance != null && go != null && _instance._cloneIds.Contains(go.GetInstanceID());
        }

        // ------------------------------------------------------------------
        // Точки входа из PacketRouter (static → Instance)
        // ------------------------------------------------------------------

        /// <summary>FurniturePlace (S→C): хост разместил/переместил мебель.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnFurniturePlace(NetPeer sender, FurniturePlacePacket packet)
        {
            Instance.HandleFurniturePlace(sender, packet);
        }

        /// <summary>FurnitureRemove (S→C): хост удалил мебель.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnFurnitureRemove(NetPeer sender, FurnitureRemovePacket packet)
        {
            Instance.HandleFurnitureRemove(sender, packet);
        }

        /// <summary>PcStateChange (S→C): состояние ПК изменилось.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnPcStateChange(NetPeer sender, PcStateChangePacket packet)
        {
            Instance.HandlePcStateChange(sender, packet);
        }

        /// <summary>WorldSnapshot (S→C unicast, чанками): состояние мира при входе.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnSnapshot(NetPeer sender, WorldSnapshotPacket packet)
        {
            Instance.HandleSnapshot(sender, packet);
        }

        /// <summary>TimeSync (S→C): день, время суток, масштаб времени.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnTimeSync(NetPeer sender, TimeSyncPacket packet)
        {
            Instance.HandleTimeSync(sender, packet);
        }

        /// <summary>CafeProgress (S→C): уровень и репутация кафе.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnCafeProgress(NetPeer sender, CafeProgressPacket packet)
        {
            Instance.HandleCafeProgress(sender, packet);
        }

        /// <summary>HostMigration (S→C, v2): зарезервировано — только лог.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnHostMigration(NetPeer sender, HostMigrationPacket packet)
        {
            Log.LogWarning($"[WorldSync] Получен HostMigration (newHost={packet.NewHostPlayerId}, {packet.NewHostAddress}) — функция зарезервирована за v2, ничего не делаю.");
        }

        // ------------------------------------------------------------------
        // Точки входа из патчей и других хендлеров
        // ------------------------------------------------------------------

        /// <summary>
        /// Хост: игра разместила мебель (Postfix FurniturePatches) → сверка со сценой в следующем кадре → FurniturePlace.
        /// </summary>
        public static void NotifyFurnitureChanged()
        {
            if (_instance != null)
            {
                _instance._reconcileRequested = true;
            }
        }

        /// <summary>
        /// Хост: игра удаляет мебель (Postfix FurniturePatches). Если передан компонент мебели — снимаю с регистрации сразу,
        /// иначе (метод менеджера без экземпляра) — сверка в следующем кадре.
        /// </summary>
        /// <param name="instance">__instance патча (может быть уже уничтожен — используется только Instance ID).</param>
        public static void NotifyFurnitureRemoved(object instance)
        {
            if (_instance == null)
            {
                return;
            }

            Component component = instance as Component;
            if (component != null && !ReferenceEquals(component, null) && WorldBridge.IsFurniture(component))
            {
                _instance.UnregisterFurniture(component.GetInstanceID(), 0, "patch");
            }
            else
            {
                _instance._reconcileRequested = true;
            }
        }

        /// <summary>
        /// Хост: кто размещает мебель прямо сейчас (PlayerId; 0 = хост/система) — для FurniturePlace.PlacedByPlayerId.
        /// Устанавливается EconomySyncHandler перед выполнением покупки клиента и снимается после.
        /// </summary>
        /// <param name="playerId">PlayerId или 0.</param>
        public static void SetPlacementPlayerHint(ushort playerId)
        {
            if (_instance != null)
            {
                _instance._placementPlayerHint = playerId;
            }
        }

        /// <summary>
        /// Хост: отправить новому клиенту WorldSnapshot (чанками) — вызывается из процедуры входа.
        /// </summary>
        /// <param name="peer">Пир клиента.</param>
        public static void SendSnapshotTo(NetPeer peer)
        {
            if (_instance != null)
            {
                _instance.SendSnapshot(peer);
            }
        }

        // ------------------------------------------------------------------
        // Состояние
        // ------------------------------------------------------------------

        /// <summary>Хост: реестр мебели игры, instance ID компонента → запись.</summary>
        private readonly Dictionary<int, HostFurniture> _furniture = new Dictionary<int, HostFurniture>();

        /// <summary>Клиент: клоны, NetId → запись.</summary>
        private readonly Dictionary<uint, RemoteFurniture> _clones = new Dictionary<uint, RemoteFurniture>();

        /// <summary>Клиент: ПК-клоны по PcNetId.</summary>
        private readonly Dictionary<ushort, RemoteFurniture> _pcs = new Dictionary<ushort, RemoteFurniture>();

        /// <summary>Клиент: instance ID GameObject'ов клонов.</summary>
        private readonly HashSet<int> _cloneIds = new HashSet<int>();

        /// <summary>Хост: instance ID мебели, найденной в сцене при последней сверке.</summary>
        private readonly HashSet<int> _seenIds = new HashSet<int>();

        /// <summary>Клиент: NetId из применяемого снапшота.</summary>
        private readonly HashSet<uint> _seenInSnapshot = new HashSet<uint>();

        /// <summary>Клиент: полученные чанки снапшота (индекс → payload).</summary>
        private readonly Dictionary<byte, byte[]> _snapshotChunks = new Dictionary<byte, byte[]>();

        /// <summary>Клиент: PcNetId, для которых уже логировалось отсутствие клона.</summary>
        private readonly HashSet<ushort> _unknownPcsLogged = new HashSet<ushort>();

        /// <summary>Буферы ключей для удаления.</summary>
        private readonly List<uint> _purgeClones = new List<uint>();
        private readonly List<int> _purgeHost = new List<int>();

        private readonly NetDataWriter _writer = new NetDataWriter();

        /// <summary>Отдельный writer для сборки payload снапшота (не должен пересекаться с _writer отправки).</summary>
        private readonly NetDataWriter _payloadWriter = new NetDataWriter();

        private bool _networkSubscribed;
        private uint _nextFurnitureNetId = 1;
        private ushort _nextPcNetId = 1;
        private float _timeAccumulator;
        private float _reconcileAccumulator;

        /// <summary>Клиент: таймер проверки «загрузился ли мир» (раз в секунду).</summary>
        private float _worldLoadedCheckAccumulator;

        /// <summary>Клиент: момент подключения (realtimeSinceStartup), -1 — не подключён.</summary>
        private float _clientSince = -1f;

        /// <summary>Клиент: раньше этого момента снимок не запрашиваем (после загрузки мира — даём сцене достроиться).</summary>
        private float _refreshNotBefore = -1f;

        /// <summary>Клиент: момент последнего WorldRefreshRequest.</summary>
        private float _lastRefreshRequestAt = -999f;

        /// <summary>Клиент: сколько WorldRefreshRequest отправлено (для логов/диагностики).</summary>
        private int _refreshRequestsSent;
        private bool _reconcileRequested;
        private float _lastSentTimeScale = -1f;
        private byte _lastSentLevel = 255;
        private int _lastSentReputation = int.MinValue;
        private bool _progressSent;
        private ushort _placementPlayerHint;
        private byte _snapshotTotalChunks;
        private float _colliderEnableDelay = 0.5f;
        private bool _prefabWarned;
        private bool _furnitureTypeWarned;

        // ------------------------------------------------------------------
        // Unity lifecycle
        // ------------------------------------------------------------------

        /// <summary>
        /// Регистрирует singleton, читает конфиг, подписывается на сеть.
        /// </summary>
        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Log.LogWarning("[WorldSync] Обнаружен дубликат WorldSyncHandler, удаляю компонент.");
                Destroy(this);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);

            ModConfig config = InternetCafeMPPlugin.ModSettings;
            if (config != null)
            {
                _colliderEnableDelay = Mathf.Max(0f, config.FurnitureColliderEnableDelay.Value);
            }

            SubscribeNetwork(NetworkManager.Instance);
        }

        /// <summary>
        /// Снимает подписки.
        /// </summary>
        private void OnDestroy()
        {
            NetworkManager net = NetworkManager.Instance;
            if (net != null && _networkSubscribed)
            {
                net.OnDisconnectedFromServer -= HandleDisconnectedFromServer;
            }

            _networkSubscribed = false;
            if (_instance == this)
            {
                _instance = null;
            }
        }

        /// <summary>
        /// Каждый кадр: хост — время/сверка; клиент — таймеры коллайдеров/поиск дублей.
        /// </summary>
        private void Update()
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null)
            {
                return;
            }

            if (!_networkSubscribed)
            {
                SubscribeNetwork(net);
            }

            NetworkRole role = net.Role;

            if (role == NetworkRole.None)
            {
                // Соли: ничего не синхронизируем. Клоны клиента после отключения оставляем — это мир, который он видел.
                _reconcileRequested = false;
                _timeAccumulator = 0f;
                _reconcileAccumulator = 0f;
                _lastSentTimeScale = -1f;
                _clientSince = -1f;
                _refreshNotBefore = -1f;
                _lastRefreshRequestAt = -999f;
                _refreshRequestsSent = 0;
                WorldLoaded = false;
                return;
            }

            if (role == NetworkRole.Host)
            {
                UpdateHost(net);
            }
            else
            {
                UpdateClient(net);
            }
        }

        // ------------------------------------------------------------------
        // Хост: Update
        // ------------------------------------------------------------------

        /// <summary>
        /// Хостовый кадр: TimeSync 1 Гц (и немедленно при смене timeScale), сверка мебели/ПК/прогресса 1 Гц.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void UpdateHost(NetworkManager net)
        {
            float scale = Time.timeScale;
            if (_lastSentTimeScale >= 0f && Mathf.Abs(scale - _lastSentTimeScale) > 0.0001f)
            {
                SendTimeSync(net);
            }

            _timeAccumulator += Time.deltaTime;
            if (_timeAccumulator >= TimeSyncIntervalSeconds)
            {
                _timeAccumulator = 0f;
                SendTimeSync(net);
                SendProgressIfChanged(net);
            }

            _reconcileAccumulator += Time.deltaTime;
            if (_reconcileRequested || _reconcileAccumulator >= ReconcileIntervalSeconds)
            {
                _reconcileAccumulator = 0f;
                _reconcileRequested = false;
                ReconcileHost(net);
            }
        }

        /// <summary>
        /// Хост: читает время игры и рассылает TimeSync (Sequenced).
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void SendTimeSync(NetworkManager net)
        {
            ushort day = WorldBridge.GetDay();
            float timeOfDay = WorldBridge.GetTimeOfDay();
            float scale = Time.timeScale;

            _lastSentTimeScale = scale;
            ApplyTime(day, timeOfDay, scale);

            _writer.Reset();
            new TimeSyncPacket(day, timeOfDay, scale).Serialize(_writer);
            net.SendToAll(_writer, DeliveryMethod.Sequenced);
        }

        /// <summary>
        /// Хост: уровень/репутация — при изменении рассылает CafeProgress (ReliableOrdered).
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void SendProgressIfChanged(NetworkManager net)
        {
            byte level = WorldBridge.GetCafeLevel();
            int reputation = WorldBridge.GetReputation();
            if (_progressSent && level == _lastSentLevel && reputation == _lastSentReputation)
            {
                return;
            }

            _progressSent = true;
            _lastSentLevel = level;
            _lastSentReputation = reputation;
            ApplyCafeProgress(level, reputation);

            _writer.Reset();
            new CafeProgressPacket(level, reputation).Serialize(_writer);
            net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);
            Log.LogInfo($"[WorldSync] Host: CafeProgress level={level} reputation={reputation} → клиентам.");
        }

        /// <summary>
        /// Хост: сверяет реестр мебели с сценой: новые → FurniturePlace, исчезнувшие → FurnitureRemove,
        /// переместившиеся → повторный FurniturePlace, состояние ПК → PcStateChange.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void ReconcileHost(NetworkManager net)
        {
            if (WorldBridge.FurnitureType == null)
            {
                if (!_furnitureTypeWarned)
                {
                    _furnitureTypeWarned = true;
                    Log.LogWarning("[WorldSync] Класс мебели не найден (плейсхолдер) — синхронизация мебели/ПК неактивна. TODO: найти в DnSpy (Furniture/BuildManager).");
                }

                return;
            }

            List<Component> all = WorldBridge.FindAllFurniture();
            _seenIds.Clear();
            foreach (Component component in all)
            {
                if (component == null || component.GetComponentInParent<RemotePlayer>() != null)
                {
                    continue;
                }

                GameObject go = component.gameObject;
                if (_cloneIds.Contains(go.GetInstanceID()))
                {
                    continue;
                }

                int instanceId = component.GetInstanceID();
                _seenIds.Add(instanceId);
                HostFurniture record;
                if (_furniture.TryGetValue(instanceId, out record))
                {
                    CheckFurnitureMoved(record, net);
                    if (record.IsPc)
                    {
                        CheckPcState(record, net);
                    }
                }
                else
                {
                    RegisterFurniture(component, net);
                }
            }

            _purgeHost.Clear();
            foreach (int instanceId in _furniture.Keys)
            {
                if (!_seenIds.Contains(instanceId))
                {
                    _purgeHost.Add(instanceId);
                }
            }

            foreach (int instanceId in _purgeHost)
            {
                UnregisterFurniture(instanceId, 0, "reconcile");
            }
        }

        /// <summary>
        /// Хост: регистрирует мебель: NetId, ItemId, ПК-идентификатор; рассылает FurniturePlace (+ PcStateChange для ПК).
        /// </summary>
        /// <param name="component">Компонент мебели.</param>
        /// <param name="net">Менеджер сети.</param>
        private void RegisterFurniture(Component component, NetworkManager net)
        {
            int instanceId = component.GetInstanceID();
            if (_furniture.ContainsKey(instanceId))
            {
                return;
            }

            Transform transform = component.transform;
            Vector3 position = transform.position;
            float yaw = transform.eulerAngles.y;
            ushort placedBy = ConsumePlacementHint();
            bool isPc = WorldBridge.IsPc(component);

            // Состояние ПК (isOn/цена/occupant) может жить на отдельном дочернем компоненте ПК.
            Component pcComponent = isPc ? WorldBridge.GetPcComponent(component) : null;
            if (isPc && pcComponent == null)
            {
                pcComponent = component;
            }

            HostFurniture record = new HostFurniture(
                component,
                pcComponent,
                _nextFurnitureNetId++,
                WorldBridge.GetItemId(component),
                isPc,
                isPc ? _nextPcNetId++ : (ushort)0,
                placedBy,
                position,
                yaw);

            if (record.IsPc)
            {
                record.IsOn = WorldBridge.GetPcIsOn(pcComponent);
                record.SessionPrice = WorldBridge.GetSessionPrice(pcComponent);
                record.OccupantNpcNetId = WorldBridge.GetOccupantNpcNetId(pcComponent);
            }

            _furniture[instanceId] = record;

            BroadcastFurniturePlace(record, net);
            if (record.IsPc)
            {
                BroadcastPcState(record, net);
            }

            Log.LogInfo($"[WorldSync] Host: мебель зарегистрирована netId={record.NetId} item={record.ItemId} {(record.IsPc ? "PC pcNetId=" + record.PcNetId : string.Empty)} ({record.TypeName}; всего: {_furniture.Count}).");
        }

        /// <summary>
        /// Хост: снимает мебель с регистрации и рассылает FurnitureRemove.
        /// </summary>
        /// <param name="instanceId">Instance ID компонента.</param>
        /// <param name="removedBy">Кто удалил (PlayerId; 0 = хост/система).</param>
        /// <param name="source">Источник (для лога).</param>
        /// <returns>true, если объект был в реестре.</returns>
        private bool UnregisterFurniture(int instanceId, ushort removedBy, string source)
        {
            HostFurniture record;
            if (!_furniture.TryGetValue(instanceId, out record))
            {
                return false;
            }

            _furniture.Remove(instanceId);

            NetworkManager net = NetworkManager.Instance;
            if (net != null && net.Role == NetworkRole.Host)
            {
                _writer.Reset();
                new FurnitureRemovePacket(record.NetId, removedBy).Serialize(_writer);
                net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);
            }

            Log.LogInfo($"[WorldSync] Host: мебель удалена netId={record.NetId} item={record.ItemId} by={removedBy} source={source} (всего: {_furniture.Count}).");
            return true;
        }

        /// <summary>
        /// Хост: если мебель сдвинулась/повернулась — повторный FurniturePlace (клиент переместит существующий клон).
        /// </summary>
        /// <param name="record">Запись.</param>
        /// <param name="net">Менеджер сети.</param>
        private void CheckFurnitureMoved(HostFurniture record, NetworkManager net)
        {
            if (record.Component == null)
            {
                return;
            }

            Vector3 position = record.Transform.position;
            float yaw = record.Transform.eulerAngles.y;
            bool moved = (position - record.LastSentPosition).sqrMagnitude >= FurnitureMoveThresholdMeters * FurnitureMoveThresholdMeters;
            bool turned = Mathf.Abs(Mathf.DeltaAngle(record.LastSentYaw, yaw)) >= FurnitureYawThresholdDegrees;
            if (moved || turned)
            {
                BroadcastFurniturePlace(record, net);
            }
        }

        /// <summary>
        /// Хост: состояние ПК — при изменении рассылает PcStateChange.
        /// </summary>
        /// <param name="record">Запись ПК.</param>
        /// <param name="net">Менеджер сети.</param>
        private void CheckPcState(HostFurniture record, NetworkManager net)
        {
            if (record.Component == null)
            {
                return;
            }

            if (record.PcComponent == null)
            {
                return;
            }

            bool isOn = WorldBridge.GetPcIsOn(record.PcComponent);
            int price = WorldBridge.GetSessionPrice(record.PcComponent);
            uint occupant = WorldBridge.GetOccupantNpcNetId(record.PcComponent);
            if (isOn != record.IsOn || price != record.SessionPrice || occupant != record.OccupantNpcNetId)
            {
                record.IsOn = isOn;
                record.SessionPrice = price;
                record.OccupantNpcNetId = occupant;
                BroadcastPcState(record, net);
                Log.LogDebug($"[WorldSync] Host: ПК pcNetId={record.PcNetId} on={isOn} price={price} npc={occupant}.");
            }
        }

        /// <summary>
        /// Хост: рассылает FurniturePlace для записи (позиция читается в момент отправки).
        /// </summary>
        /// <param name="record">Запись.</param>
        /// <param name="net">Менеджер сети.</param>
        private void BroadcastFurniturePlace(HostFurniture record, NetworkManager net)
        {
            Vector3 position = record.Transform.position;
            float yaw = record.Transform.eulerAngles.y;
            record.LastSentPosition = position;
            record.LastSentYaw = yaw;

            _writer.Reset();
            new FurniturePlacePacket(record.NetId, record.ItemId, position, yaw, record.PlacedByPlayerId, record.PcNetId, record.TypeFullName).Serialize(_writer);
            net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>
        /// Хост: рассылает PcStateChange для записи.
        /// </summary>
        /// <param name="record">Запись ПК.</param>
        /// <param name="net">Менеджер сети.</param>
        private void BroadcastPcState(HostFurniture record, NetworkManager net)
        {
            _writer.Reset();
            new PcStateChangePacket(record.PcNetId, record.IsOn, record.OccupantNpcNetId, record.OccupantPlayerId, record.SessionPrice).Serialize(_writer);
            net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>
        /// Хост: забирает подсказку «кто размещает» (EconomySyncHandler) — одноразовая.
        /// </summary>
        /// <returns>PlayerId или 0.</returns>
        private ushort ConsumePlacementHint()
        {
            ushort hint = _placementPlayerHint;
            _placementPlayerHint = 0;
            return hint;
        }

        /// <summary>
        /// Хост: WorldSnapshot новому клиенту — чанками (payload: версия, уровень, репутация, список мебели).
        /// Формат payload (SnapshotVersion 1):
        ///   byte version; byte cafeLevel; int reputation; ushort count;
        ///   count × { uint netId; ushort itemId; ushort pcNetId (0 = не ПК); 3×short pos (×10); ushort yaw (×10); string templateKey } — 20 байт + строка на запись.
        /// </summary>
        /// <param name="peer">Пир клиента.</param>
        private void SendSnapshot(NetPeer peer)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || peer == null)
            {
                return;
            }

            // Свежие значения времени/прогресса к моменту снапшота.
            ushort day = WorldBridge.GetDay();
            float timeOfDay = WorldBridge.GetTimeOfDay();
            byte level = WorldBridge.GetCafeLevel();
            int reputation = WorldBridge.GetReputation();

            _payloadWriter.Reset();
            _payloadWriter.Put(SnapshotVersion);
            _payloadWriter.Put(level);
            _payloadWriter.Put(reputation);

            // Первый проход: число живых записей (ограничено SnapshotMaxEntries — TotalChunks это byte).
            int count = 0;
            foreach (HostFurniture record in _furniture.Values)
            {
                if (record.Component != null && ++count >= SnapshotMaxEntries)
                {
                    Log.LogWarning($"[WorldSync] Host: мебели больше {SnapshotMaxEntries} — в снапшот попадут не все (нереалистично для кафе, но формат ограничен byte TotalChunks).");
                    break;
                }
            }

            _payloadWriter.Put((ushort)count);

            // Второй проход: записи.
            int written = 0;
            foreach (HostFurniture record in _furniture.Values)
            {
                if (record.Component == null || written >= count)
                {
                    continue;
                }

                _payloadWriter.Put(record.NetId);
                _payloadWriter.Put(record.ItemId);
                _payloadWriter.Put(record.PcNetId);
                PacketQuantize.WriteVector3(_payloadWriter, record.Transform.position);
                PacketQuantize.WriteYaw(_payloadWriter, record.Transform.eulerAngles.y);
                _payloadWriter.Put(record.TypeFullName ?? string.Empty);
                written++;
            }

            byte[] payload = _payloadWriter.Data;
            int length = _payloadWriter.Length;
            int totalChunks = Mathf.Max(1, (length + SnapshotChunkSize - 1) / SnapshotChunkSize);

            for (int index = 0; index < totalChunks; index++)
            {
                int offset = index * SnapshotChunkSize;
                int size = Math.Min(SnapshotChunkSize, length - offset);
                byte[] chunk = new byte[size];
                Array.Copy(payload, offset, chunk, 0, size);

                _writer.Reset();
                new WorldSnapshotPacket((byte)index, (byte)totalChunks, day, timeOfDay, chunk).Serialize(_writer);
                net.SendToPeer(peer, _writer, DeliveryMethod.ReliableOrdered);
            }

            Log.LogInfo($"[WorldSync] Host: WorldSnapshot → {peer.GetEndPointString()}: {count} объектов мебели, {length} б в {totalChunks} чанк(ах), level={level}, rep={reputation}, day={day}.");
        }

        // ------------------------------------------------------------------
        // Хост: применение к локальным статическим полям (кэш для UI/снапшота)
        // ------------------------------------------------------------------

        /// <summary>
        /// Записывает время в статический кэш и (на клиенте) в игру через WorldBridge; поднимает TimeChanged.
        /// </summary>
        /// <param name="day">День.</param>
        /// <param name="timeOfDay">Время суток 0–24.</param>
        /// <param name="scale">Масштаб времени; отрицательное — не менять Time.timeScale.</param>
        private void ApplyTime(ushort day, float timeOfDay, float scale)
        {
            CurrentDay = day;
            CurrentTimeOfDay = timeOfDay;

            NetworkManager net = NetworkManager.Instance;
            bool isClient = net != null && net.Role == NetworkRole.Client;
            if (isClient)
            {
                WorldBridge.ApplyTime(day, timeOfDay);
            }

            if (scale >= 0f)
            {
                CurrentTimeScale = scale;
                if (isClient)
                {
                    Time.timeScale = Mathf.Clamp(scale, 0f, 100f);
                }
            }

            TimeChanged?.Invoke(CurrentDay, CurrentTimeOfDay, CurrentTimeScale);
        }

        /// <summary>
        /// Записывает прогресс кафе в статический кэш и (на клиенте) в игру через WorldBridge; поднимает CafeProgressChanged.
        /// </summary>
        /// <param name="level">Уровень.</param>
        /// <param name="reputation">Репутация.</param>
        private void ApplyCafeProgress(byte level, int reputation)
        {
            CafeLevel = level;
            Reputation = reputation;

            NetworkManager net = NetworkManager.Instance;
            if (net != null && net.Role == NetworkRole.Client)
            {
                WorldBridge.ApplyCafeProgress(level, reputation);
            }

            CafeProgressChanged?.Invoke(level, reputation);
        }

        // ------------------------------------------------------------------
        // Клиент: приём пакетов
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиент: FurniturePlace → создать клон или переместить существующий.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandleFurniturePlace(NetPeer sender, FurniturePlacePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                if (net != null && net.Role == NetworkRole.Host)
                {
                    Log.LogWarning("[WorldSync] FurniturePlace получен хостом — игнорирую (хост сам источник).");
                }

                return;
            }

            RemoteFurniture existing;
            bool existed = _clones.TryGetValue(packet.FurnitureNetId, out existing);
            RemoteFurniture clone = EnsureClone(packet.FurnitureNetId, packet.ItemId, packet.Position, packet.Yaw, packet.PlacedByPlayerId, packet.PcNetId, packet.TemplateKey);
            Log.LogInfo(existed
                ? $"[WorldSync] Client: мебель netId={packet.FurnitureNetId} перемещена/обновлена ({clone.ItemId})."
                : $"[WorldSync] Client: клон мебели netId={packet.FurnitureNetId} item={packet.ItemId} by={packet.PlacedByPlayerId} (всего: {_clones.Count}).");
            FurnitureSpawned?.Invoke(packet.FurnitureNetId, packet.ItemId);
        }

        /// <summary>
        /// Клиент: FurnitureRemove → Destroy клона.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandleFurnitureRemove(NetPeer sender, FurnitureRemovePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            if (RemoveClone(packet.FurnitureNetId, "host-remove"))
            {
                Log.LogInfo($"[WorldSync] Client: клон мебели netId={packet.FurnitureNetId} удалён by={packet.RemovedByPlayerId} (всего: {_clones.Count}).");
                FurnitureRemoved?.Invoke(packet.FurnitureNetId);
            }
            else
            {
                Log.LogDebug($"[WorldSync] Client: FurnitureRemove для неизвестного netId={packet.FurnitureNetId}.");
            }
        }

        /// <summary>
        /// Клиент: PcStateChange → состояние ПК-клона (+ визуал через WorldBridge).
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandlePcStateChange(NetPeer sender, PcStateChangePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            RemoteFurniture clone;
            if (!_pcs.TryGetValue(packet.PcNetId, out clone) || clone.GameObject == null)
            {
                if (_unknownPcsLogged.Add(packet.PcNetId))
                {
                    Log.LogDebug($"[WorldSync] Client: PcStateChange для неизвестного pcNetId={packet.PcNetId} — жду FurniturePlace.");
                }

                return;
            }

            ApplyPcStateToClone(clone, packet.PcNetId, packet.IsOn, packet.OccupiedByNpcId, packet.OccupiedByPlayerId, packet.SessionPrice);
            Log.LogDebug($"[WorldSync] Client: ПК pcNetId={packet.PcNetId} on={packet.IsOn} npc={packet.OccupiedByNpcId} player={packet.OccupiedByPlayerId} price={packet.SessionPrice}.");
            PcStateChanged?.Invoke(packet.PcNetId, packet.IsOn);
        }

        /// <summary>
        /// Клиент: TimeSync → время.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandleTimeSync(NetPeer sender, TimeSyncPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            ApplyTime(packet.Day, packet.TimeOfDay, packet.TimeScale);
        }

        /// <summary>
        /// Клиент: CafeProgress → прогресс кафе.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandleCafeProgress(NetPeer sender, CafeProgressPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            ApplyCafeProgress(packet.CafeLevel, packet.Reputation);
            Log.LogInfo($"[WorldSync] Client: прогресс кафе level={packet.CafeLevel} reputation={packet.Reputation}.");
        }

        /// <summary>
        /// Клиент: WorldSnapshot → накопление чанков; когда все получены — сборка и применение.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет (чанк).</param>
        private void HandleSnapshot(NetPeer sender, WorldSnapshotPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            if (packet.ChunkIndex == 0)
            {
                _snapshotChunks.Clear();
                _snapshotTotalChunks = packet.TotalChunks;
            }

            if (packet.TotalChunks != _snapshotTotalChunks)
            {
                Log.LogWarning($"[WorldSync] Client: чанк {packet.ChunkIndex}/{packet.TotalChunks} не соответствует текущему снапшоту ({_snapshotTotalChunks}) — игнорирую.");
                return;
            }

            _snapshotChunks[packet.ChunkIndex] = packet.Payload ?? new byte[0];
            if (_snapshotChunks.Count < _snapshotTotalChunks)
            {
                return;
            }

            int total = 0;
            for (byte index = 0; index < _snapshotTotalChunks; index++)
            {
                total += _snapshotChunks[index].Length;
            }

            byte[] payload = new byte[total];
            int offset = 0;
            for (byte index = 0; index < _snapshotTotalChunks; index++)
            {
                byte[] chunk = _snapshotChunks[index];
                Array.Copy(chunk, 0, payload, offset, chunk.Length);
                offset += chunk.Length;
            }

            _snapshotChunks.Clear();
            ApplySnapshot(packet, payload);
        }

        /// <summary>
        /// Клиент: разбор payload снапшота и применение (мебель, прогресс, время).
        /// </summary>
        /// <param name="packet">Последний чанк (заголовок с днём/временем).</param>
        /// <param name="payload">Собранный payload.</param>
        private void ApplySnapshot(WorldSnapshotPacket packet, byte[] payload)
        {
            try
            {
                NetDataReader reader = new NetDataReader(payload);
                if (reader.AvailableBytes < 8) // version + level + reputation(int) + count(ushort)
                {
                    Log.LogWarning("[WorldSync] Client: снапшот мира слишком короткий — игнорирую.");
                    return;
                }

                byte version = reader.GetByte();
                if (version != SnapshotVersion)
                {
                    Log.LogWarning($"[WorldSync] Client: версия снапшота {version} != {SnapshotVersion} — игнорирую (несовпадение версий мода).");
                    return;
                }

                byte level = reader.GetByte();
                int reputation = reader.GetInt();
                ushort count = reader.GetUShort();

                _seenInSnapshot.Clear();
                for (int i = 0; i < count; i++)
                {
                    if (reader.AvailableBytes < 20) // uint + ushort + ushort + 3×short + ushort
                    {
                        Log.LogWarning($"[WorldSync] Client: снапшот обрезан на записи {i} из {count}.");
                        break;
                    }

                    uint netId = reader.GetUInt();
                    ushort itemId = reader.GetUShort();
                    ushort pcNetId = reader.GetUShort();
                    Vector3 position = PacketQuantize.ReadVector3(reader);
                    float yaw = PacketQuantize.ReadYaw(reader);
                    string templateKey = reader.GetString();
                    _seenInSnapshot.Add(netId);
                    EnsureClone(netId, itemId, position, yaw, 0, pcNetId, templateKey);
                }

                // Клоны, которых нет в снапшоте хоста, — устарели.
                _purgeClones.Clear();
                foreach (uint netId in _clones.Keys)
                {
                    if (!_seenInSnapshot.Contains(netId))
                    {
                        _purgeClones.Add(netId);
                    }
                }

                foreach (uint netId in _purgeClones)
                {
                    RemoveClone(netId, "нет в снапшоте");
                }

                ApplyCafeProgress(level, reputation);
                ApplyTime(packet.Day, packet.TimeOfDay, -1f);

                Log.LogInfo($"[WorldSync] Client: снапшот мира применён — мебели: {_clones.Count}, level={level}, reputation={reputation}, day={packet.Day}, time={packet.TimeOfDay:0.00}.");
                LastSnapshotAppliedAt = Time.realtimeSinceStartup;
                WorldSnapshotReceived?.Invoke();
            }
            catch (Exception ex)
            {
                Log.LogError($"[WorldSync] Client: ошибка применения снапшота: {ex}");
            }
        }

        // ------------------------------------------------------------------
        // Клиент: клоны
        // ------------------------------------------------------------------

        /// <summary>
        /// Возвращает клона по NetId, создавая при необходимости. Если ItemId отличается (новая сессия хоста, NetId повторился) — пересоздаёт.
        /// </summary>
        /// <param name="netId">NetId.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        /// <param name="placedByPlayerId">Кто разместил.</param>
        /// <param name="pcNetId">NetId ПК (0 = не ПК) — ключ для последующих PcStateChange.</param>
        /// <param name="templateKey">Полное имя типа компонента мебели (ключ шаблона из локальной сцены).</param>
        /// <returns>Клон.</returns>
        private RemoteFurniture EnsureClone(uint netId, ushort itemId, Vector3 position, float yaw, ushort placedByPlayerId, ushort pcNetId, string templateKey)
        {
            RemoteFurniture existing;
            if (_clones.TryGetValue(netId, out existing))
            {
                if (existing.GameObject != null && existing.ItemId == itemId)
                {
                    // Заглушка-куб (создана, пока шаблона в сцене не было — клиент был в меню) заменяется настоящим клоном,
                    // как только шаблон построен из локальной мебели.
                    bool proxyUpgradable = existing.DebugLabel != null && FurnitureTemplateLibrary.HasTemplate(templateKey);
                    if (!proxyUpgradable)
                    {
                        existing.ApplyPlacement(position, yaw);
                        existing.PlacedByPlayerId = placedByPlayerId;
                        BindPcNetId(existing, pcNetId);
                        return existing;
                    }

                    RemoveClone(netId, "заглушка → клон из шаблона");
                }
                else
                {
                    RemoveClone(netId, existing.GameObject == null ? "объект уничтожен сценой" : "другой ItemId");
                }
            }

            FurnitureTemplateLibrary.NoteKnownType(templateKey);

            // 1) префаб по itemId из каталога игры (DnSpy); 2) скрытый шаблон, построенный из локального объекта того же класса.
            GameObject prefab = WorldBridge.GetPrefab(itemId);
            bool fromTemplate = false;
            if (prefab == null)
            {
                prefab = FurnitureTemplateLibrary.GetTemplate(templateKey, Log);
                fromTemplate = prefab != null;
            }

            GameObject go = null;
            TextMesh label = null;

            if (prefab != null)
            {
                try
                {
                    go = Instantiate(prefab, position, Quaternion.Euler(0f, yaw, 0f));
                    if (fromTemplate && !go.activeSelf)
                    {
                        go.SetActive(true); // шаблон скрыт
                    }
                }
                catch (Exception ex)
                {
                    Log.LogError($"[WorldSync] Client: не удалось Instantiate {(fromTemplate ? "шаблона" : "префаба")} item={itemId} key={templateKey}: {ex}");
                }
            }

            if (go == null)
            {
                if (prefab == null && !_prefabWarned)
                {
                    _prefabWarned = true;
                    Log.LogWarning("[WorldSync] Префаб/шаблон мебели не найден — клоны создаются заглушками-кубами с подписью. Шаблон строится из локального объекта того же класса (если такой есть в сцене клиента); префаб по itemId — TODO: DnSpy (Shop/Catalog).");
                }

                go = CreateFallbackProxy(itemId, out label);
                go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            }

            _cloneIds.Add(go.GetInstanceID());
            go.name = "RemoteFurniture_" + netId + "_" + itemId;

            // Локальные скрипты мебели (интерактив, логика ПК) на клиенте не работают — мир рендерится с хоста.
            WorldBridge.DisableLocalScripts(go, Log);
            foreach (Rigidbody rigidbody in go.GetComponentsInChildren<Rigidbody>(true))
            {
                if (rigidbody != null)
                {
                    rigidbody.isKinematic = true;
                }
            }

            RemoteFurniture clone = new RemoteFurniture(netId, itemId, go, position, yaw, placedByPlayerId);
            clone.TemplateKey = templateKey ?? string.Empty;
            clone.DebugLabel = label;
            clone.CaptureColliders(_colliderEnableDelay);
            _clones[netId] = clone;
            BindPcNetId(clone, pcNetId);
            clone.RefreshDebugLabel();
            return clone;
        }

        /// <summary>
        /// Привязывает клона к PcNetId (0 = не ПК): обновляет индекс _pcs и подпись.
        /// </summary>
        /// <param name="clone">Клон.</param>
        /// <param name="pcNetId">NetId ПК или 0.</param>
        private void BindPcNetId(RemoteFurniture clone, ushort pcNetId)
        {
            if (clone.PcNetId.HasValue && clone.PcNetId.Value != pcNetId)
            {
                RemoteFurniture indexed;
                if (_pcs.TryGetValue(clone.PcNetId.Value, out indexed) && ReferenceEquals(indexed, clone))
                {
                    _pcs.Remove(clone.PcNetId.Value);
                }
            }

            if (pcNetId == 0)
            {
                clone.PcNetId = null;
                return;
            }

            clone.PcNetId = pcNetId;
            _unknownPcsLogged.Remove(pcNetId);
            RemoteFurniture previous;
            if (_pcs.TryGetValue(pcNetId, out previous) && !ReferenceEquals(previous, clone))
            {
                previous.PcNetId = null;
            }

            _pcs[pcNetId] = clone;
        }

        /// <summary>
        /// Удаляет клона (Destroy) и все его записи.
        /// </summary>
        /// <param name="netId">NetId.</param>
        /// <param name="reason">Причина (для лога).</param>
        /// <returns>true, если клон существовал.</returns>
        private bool RemoveClone(uint netId, string reason)
        {
            RemoteFurniture clone;
            if (!_clones.TryGetValue(netId, out clone))
            {
                return false;
            }

            _clones.Remove(netId);
            _cloneIds.Remove(clone.InstanceId);
            if (clone.PcNetId.HasValue)
            {
                _pcs.Remove(clone.PcNetId.Value);
            }

            if (clone.GameObject != null)
            {
                Destroy(clone.GameObject);
            }

            Log.LogDebug($"[WorldSync] Client: клон netId={netId} удалён ({reason}).");
            return true;
        }

        /// <summary>
        /// Клиент: применяет состояние ПК к клону (данные, регистрация по PcNetId, визуал).
        /// </summary>
        private void ApplyPcStateToClone(RemoteFurniture clone, ushort pcNetId, bool isOn, uint occupantNpc, ushort occupantPlayer, int price)
        {
            BindPcNetId(clone, pcNetId);

            clone.PcIsOn = isOn;
            clone.OccupiedByNpcId = occupantNpc;
            clone.OccupiedByPlayerId = occupantPlayer;
            clone.SessionPrice = price;
            WorldBridge.ApplyPcState(clone.GameObject, isOn);
            clone.RefreshDebugLabel();
        }

        /// <summary>
        /// Заглушка клона, пока префаб не найден: куб без коллайдера (коллайдер отключается отдельно) + подпись.
        /// </summary>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="label">Созданная подпись или null.</param>
        /// <returns>GameObject заглушки.</returns>
        private static GameObject CreateFallbackProxy(ushort itemId, out TextMesh label)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.transform.localScale = new Vector3(1f, 1f, 1f);
            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.material.color = new Color(0.55f, 0.45f, 0.35f);
            }

            GameObject labelGo = new GameObject("DebugLabel");
            labelGo.transform.SetParent(go.transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 0.9f, 0f);
            label = labelGo.AddComponent<TextMesh>();
            label.anchor = TextAnchor.MiddleCenter;
            label.alignment = TextAlignment.Center;
            label.characterSize = 0.08f;
            label.fontSize = 40;
            label.color = Color.white;
            label.text = "Furniture item " + itemId;
            return go;
        }

        // ------------------------------------------------------------------
        // Клиент: Update
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиентский кадр: таймеры коллайдеров, очистка уничтоженных сценой, раз в секунду — поиск локальных дублей.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void UpdateClient(NetworkManager net)
        {
            float deltaTime = Time.deltaTime;
            _purgeClones.Clear();
            foreach (KeyValuePair<uint, RemoteFurniture> pair in _clones)
            {
                RemoteFurniture clone = pair.Value;
                if (clone.GameObject == null)
                {
                    _purgeClones.Add(pair.Key);
                    continue;
                }

                clone.TickColliders(deltaTime);
            }

            foreach (uint netId in _purgeClones)
            {
                RemoveClone(netId, "объект уничтожен сценой");
            }

            _reconcileAccumulator += deltaTime;
            if (_reconcileAccumulator >= ClientReconcileIntervalSeconds)
            {
                _reconcileAccumulator = 0f;
                DestroyLocalFurnitureDuplicates();
            }

            RefreshSnapshotTick(net);
        }

        // ------------------------------------------------------------------
        // Клиент: свежий снимок мира после загрузки / самовосстановление
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиент: следит за загрузкой мира и запросами снимка. Сценарий «подключился из главного меню»: handshake-снимок
        /// пришёл в меню и не к чему было применять; клиент получает сохранения хоста, жмёт «Продолжить» — мир загружается,
        /// и здесь мы просим у хоста свежий снимок (экономика, мебель, ПК, время, прогресс). Пока мир загружен, снимок
        /// дополнительно обновляется раз в <see cref="WorldRefreshIntervalSeconds"/> — потерянные события исправляются сами.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void RefreshSnapshotTick(NetworkManager net)
        {
            float now = Time.realtimeSinceStartup;
            if (_clientSince < 0f)
            {
                _clientSince = now;
            }

            _worldLoadedCheckAccumulator += Time.deltaTime;
            if (_worldLoadedCheckAccumulator >= 1f)
            {
                _worldLoadedCheckAccumulator = 0f;

                bool loaded = IsWorldSceneLoaded() || now - _clientSince > WorldLoadedForceAfterSeconds;
                if (loaded != WorldLoaded)
                {
                    WorldLoaded = loaded;
                    if (loaded)
                    {
                        // Мир только что появился: заглушки-кубы из меню не нужны — клоны воссоздадим из настоящих шаблонов,
                        // а снимок — возьмём у хоста заново (сцена могла достроить мебель ещё пару секунд).
                        PurgeFallbackProxies();
                        DestroyLocalFurnitureDuplicates(); // заодно строит шаблоны из локальной мебели до её удаления
                        _refreshNotBefore = now + WorldRefreshDelaySeconds;
                        Log.LogInfo("[WorldSync] Client: мир загружен — запрашиваю у хоста свежий снимок (экономика, мебель, ПК, время, прогресс).");
                    }
                    else
                    {
                        Log.LogInfo("[WorldSync] Client: мир выгружен (главное меню?) — снимок мира у хоста не запрашиваю.");
                    }
                }
            }

            if (!WorldLoaded || now < _refreshNotBefore || net.ServerPeer == null)
            {
                return;
            }

            bool stale = now - LastSnapshotAppliedAt > WorldRefreshIntervalSeconds;
            bool recentlyRequested = now - _lastRefreshRequestAt < WorldRefreshRetrySeconds;
            if (!stale || recentlyRequested)
            {
                return;
            }

            byte reason = _refreshRequestsSent == 0 ? WorldRefreshRequestPacket.ReasonWorldLoaded : WorldRefreshRequestPacket.ReasonPeriodic;
            NetDataWriter writer = new NetDataWriter();
            new WorldRefreshRequestPacket(reason).Serialize(writer);
            if (net.SendToServer(writer, DeliveryMethod.ReliableOrdered))
            {
                _lastRefreshRequestAt = now;
                _refreshRequestsSent++;
                if (ModLog.DebugEnabled)
                {
                    Log.LogDebug($"[WorldSync] Client: WorldRefreshRequest #{_refreshRequestsSent} (reason={reason}) → хосту.");
                }
            }
        }

        /// <summary>
        /// Мир загружен? Признаки: локальный персонаж найден не через камеру (не меню) или в сцене есть мебель.
        /// </summary>
        /// <returns>true, если похоже на загруженную игру.</returns>
        private static bool IsWorldSceneLoaded()
        {
            if (GameObjects.IsWorldSceneLoaded)
            {
                return true;
            }

            List<Component> furniture = WorldBridge.FindAllFurniture();
            return furniture != null && furniture.Count > 0;
        }

        /// <summary>
        /// Удаляет клоны-заглушки (кубы с подписью), созданные, когда шаблона ещё не было (клиент был в меню).
        /// Следующий снимок воссоздаст их из настоящих шаблонов.
        /// </summary>
        private void PurgeFallbackProxies()
        {
            _purgeClones.Clear();
            foreach (KeyValuePair<uint, RemoteFurniture> pair in _clones)
            {
                if (pair.Value != null && pair.Value.DebugLabel != null)
                {
                    _purgeClones.Add(pair.Key);
                }
            }

            foreach (uint netId in _purgeClones)
            {
                RemoveClone(netId, "мир загружен: заглушку заменит клон из шаблона");
            }

            _purgeClones.Clear();
        }

        /// <summary>
        /// Клиент: уничтожает мебель, заспавненную локальной игрой (из сохранения или в обход заблокированных методов):
        /// мир клиента = мир хоста. Клоны хоста не трогает.
        /// </summary>
        private void DestroyLocalFurnitureDuplicates()
        {
            if (WorldBridge.FurnitureType != null)
            {
                DestroyLocalOfComponentType(WorldBridge.FurnitureType, WorldBridge.FindAllFurniture());
            }

            // Типы, присланные хостом (TemplateKey): даже если класс мебели не найден по кандидатам,
            // локальные объекты тех же классов — дубликаты мира хоста.
            foreach (Type type in FurnitureTemplateLibrary.KnownTypesResolved())
            {
                if (type != WorldBridge.FurnitureType)
                {
                    DestroyLocalOfComponentType(type, null);
                }
            }
        }

        /// <summary>
        /// Уничтожает локальные (не клоны) объекты заданного класса мебели. Перед уничтожением первый из них
        /// становится источником скрытого шаблона для клонов (FurnitureTemplateLibrary).
        /// </summary>
        /// <param name="type">Класс мебели.</param>
        /// <param name="prefound">Уже найденные компоненты (или null — поиск здесь).</param>
        private void DestroyLocalOfComponentType(Type type, List<Component> prefound)
        {
            List<Component> all = prefound ?? FindComponentsOfType(type);
            foreach (Component component in all)
            {
                if (component == null || component.GetComponentInParent<RemotePlayer>() != null)
                {
                    continue;
                }

                GameObject go = component.gameObject;
                if (go == null || _cloneIds.Contains(go.GetInstanceID()) || FurnitureTemplateLibrary.IsTemplateObject(go))
                {
                    continue;
                }

                FurnitureTemplateLibrary.RememberSource(type, go, Log);
                Log.LogWarning($"[WorldSync] Client: локальная мебель ({component.GetType().Name} '{go.name}') удалена — мир клиента строится из состояния хоста.");
                Destroy(go);
            }
        }

        /// <summary>Переиспользуемый буфер FindComponentsOfType (результат действителен до следующего вызова).</summary>
        private static readonly List<Component> ComponentsOfTypeBuffer = new List<Component>(32);

        /// <summary>
        /// Все активные компоненты типа в сцене. Возвращается переиспользуаемый буфер — действителен до следующего вызова.
        /// </summary>
        private static List<Component> FindComponentsOfType(Type type)
        {
            ComponentsOfTypeBuffer.Clear();
            if (type == null)
            {
                return ComponentsOfTypeBuffer;
            }

            UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(type);
            foreach (UnityEngine.Object item in found)
            {
                Component component = item as Component;
                if (component != null)
                {
                    ComponentsOfTypeBuffer.Add(component);
                }
            }

            return ComponentsOfTypeBuffer;
        }

        // ------------------------------------------------------------------
        // События NetworkManager
        // ------------------------------------------------------------------

        /// <summary>
        /// Подписывается на события NetworkManager (один раз).
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void SubscribeNetwork(NetworkManager net)
        {
            if (_networkSubscribed || net == null)
            {
                return;
            }

            net.OnDisconnectedFromServer += HandleDisconnectedFromServer;
            _networkSubscribed = true;
        }

        /// <summary>
        /// Клиент: потеря хоста — клоны оставляем (мир, который игрок видел), сбрасываем сборку снапшота.
        /// </summary>
        private void HandleDisconnectedFromServer()
        {
            _snapshotChunks.Clear();
            Log.LogWarning("[WorldSync] Соединение с хостом потеряно — мир более не синхронизируется; клоны мебели оставлены как есть.");
        }

        // ------------------------------------------------------------------
        // Запись реестра хоста
        // ------------------------------------------------------------------

        /// <summary>
        /// Мебель/ПК на хосте: компонент игры, NetId'ы и последние отправленные значения.
        /// </summary>
        private sealed class HostFurniture
        {
            /// <summary>Компонент мебели (null-check = уничтожен).</summary>
            public readonly Component Component;

            /// <summary>Компонент ПК (сам компонент мебели или его дочерний компонент PcType); null если не ПК.</summary>
            public readonly Component PcComponent;

            /// <summary>Transform (кэш).</summary>
            public readonly Transform Transform;

            /// <summary>NetId мебели.</summary>
            public readonly uint NetId;

            /// <summary>Id предмета.</summary>
            public readonly ushort ItemId;

            /// <summary>Является ли ПК.</summary>
            public readonly bool IsPc;

            /// <summary>NetId ПК (ushort; 0 если не ПК).</summary>
            public readonly ushort PcNetId;

            /// <summary>Кто разместил.</summary>
            public readonly ushort PlacedByPlayerId;

            /// <summary>Имя типа для логов.</summary>
            public readonly string TypeName;

            /// <summary>Полное имя типа компонента (TemplateKey для клиентов).</summary>
            public readonly string TypeFullName;

            /// <summary>Последняя отправленная позиция.</summary>
            public Vector3 LastSentPosition;

            /// <summary>Последний отправленный yaw.</summary>
            public float LastSentYaw;

            /// <summary>ПК включён.</summary>
            public bool IsOn;

            /// <summary>Цена сеанса.</summary>
            public int SessionPrice;

            /// <summary>NetId NPC за ПК.</summary>
            public uint OccupantNpcNetId;

            /// <summary>PlayerId за ПК (плейсхолдер 0).</summary>
            public ushort OccupantPlayerId;

            /// <summary>
            /// Создаёт запись.
            /// </summary>
            /// <param name="component">Компонент мебели.</param>
            /// <param name="pcComponent">Компонент ПК (или null).</param>
            /// <param name="netId">NetId.</param>
            /// <param name="itemId">Id предмета.</param>
            /// <param name="isPc">ПК?</param>
            /// <param name="pcNetId">NetId ПК.</param>
            /// <param name="placedByPlayerId">Кто разместил.</param>
            /// <param name="position">Позиция.</param>
            /// <param name="yaw">Yaw.</param>
            public HostFurniture(Component component, Component pcComponent, uint netId, ushort itemId, bool isPc, ushort pcNetId, ushort placedByPlayerId, Vector3 position, float yaw)
            {
                Component = component;
                PcComponent = pcComponent;
                Transform = component.transform;
                NetId = netId;
                ItemId = itemId;
                IsPc = isPc;
                PcNetId = pcNetId;
                PlacedByPlayerId = placedByPlayerId;
                TypeName = component.GetType().Name;
                TypeFullName = component.GetType().FullName ?? string.Empty;
                LastSentPosition = position;
                LastSentYaw = yaw;
            }
        }
    }

    /// <summary>
    /// Библиотека скрытых шаблонов мебели на клиенте — визуал клонов без DnSpy и без передачи префабов по сети.
    /// Хост присылает TemplateKey (полное имя типа компонента мебели). Клиент ищет в своей сцене активный объект того же класса,
    /// делает его копию без скриптов (Behaviours, кроме Animator/AudioSource), с отключёнными коллайдерами, без Rigidbody,
    /// прячет её (SetActive(false), HideAndDontSave, DontDestroyOnLoad) и использует как «префаб» для Instantiate клонов.
    /// Локальные оригиналы этого класса уничтожаются WorldSyncHandler как дубликаты мира хоста.
    /// Если у клиента такой мебели нет — шаблона нет, клон будет заглушкой-кубом.
    /// </summary>
    internal static class FurnitureTemplateLibrary
    {
        private static readonly Dictionary<string, Type> KnownTypes = new Dictionary<string, Type>();
        private static readonly Dictionary<string, GameObject> Templates = new Dictionary<string, GameObject>();
        private static readonly Dictionary<string, GameObject> Sources = new Dictionary<string, GameObject>();
        private static readonly HashSet<int> TemplateIds = new HashSet<int>();

        /// <summary>
        /// Регистрирует тип по полному имени (из пакета хоста). Повторные вызовы дешевле.
        /// </summary>
        /// <param name="typeFullName">Полное имя типа или null/пусто.</param>
        public static void NoteKnownType(string typeFullName)
        {
            if (string.IsNullOrEmpty(typeFullName) || KnownTypes.ContainsKey(typeFullName))
            {
                return;
            }

            KnownTypes[typeFullName] = NpcGameBridge.FindTypeByFullName(typeFullName);
        }

        /// <summary>
        /// Все уже разрешённые типы из пакетов хоста.
        /// </summary>
        /// <returns>Типы (без null).</returns>
        public static List<Type> KnownTypesResolved()
        {
            List<Type> result = new List<Type>();
            foreach (Type type in KnownTypes.Values)
            {
                if (type != null)
                {
                    result.Add(type);
                }
            }

            return result;
        }

        /// <summary>
        /// Является ли GameObject шаблоном библиотеки.
        /// </summary>
        /// <param name="go">Объект.</param>
        /// <returns>true, если это скрытый шаблон.</returns>
        public static bool IsTemplateObject(GameObject go)
        {
            return go != null && TemplateIds.Contains(go.GetInstanceID());
        }

        /// <summary>
        /// Запоминает объект как источник шаблона для типа (первый для типа): копия-шаблон строится сразу, до Destroy источника.
        /// </summary>
        /// <param name="type">Тип компонента мебели.</param>
        /// <param name="source">Локальный объект (будет уничтожен вызывающим кодом).</param>
        /// <param name="log">Логгер.</param>
        public static void RememberSource(Type type, GameObject source, ManualLogSource log)
        {
            if (type == null || source == null || log == null)
            {
                return;
            }

            string key = type.FullName;
            if (string.IsNullOrEmpty(key) || Sources.ContainsKey(key) || Templates.ContainsKey(key))
            {
                return;
            }

            // Строим шаблон сразу: после Destroy(source)Instantiate будет уже не из чего.
            BuildTemplate(key, type, source, log);
        }

        /// <summary>
        /// Возвращает скрытый шаблон для ключа, построив его из локального объекта того же класса при первом обращении.
        /// </summary>
        /// <param name="typeFullName">Полное имя типа (TemplateKey).</param>
        /// <param name="log">Логгер.</param>
        /// <returns>Неактивный GameObject-шаблон или null.</returns>
        /// <summary>Шаблон для типа уже построен и жив? (дешёвая проверка без поиска по сцене)</summary>
        /// <param name="typeFullName">Полное имя типа мебели.</param>
        /// <returns>true, если шаблон есть.</returns>
        public static bool HasTemplate(string typeFullName)
        {
            if (string.IsNullOrEmpty(typeFullName))
            {
                return false;
            }

            GameObject template;
            return Templates.TryGetValue(typeFullName, out template) && template != null;
        }

        public static GameObject GetTemplate(string typeFullName, ManualLogSource log)
        {
            if (string.IsNullOrEmpty(typeFullName))
            {
                return null;
            }

            GameObject template;
            if (Templates.TryGetValue(typeFullName, out template))
            {
                return template != null ? template : null;
            }

            NoteKnownType(typeFullName);
            Type type;
            if (!KnownTypes.TryGetValue(typeFullName, out type) || type == null)
            {
                return null;
            }

            GameObject source = FindLocalSource(type);
            if (source == null)
            {
                log.LogDebug($"[WorldSync] Client: в сцене нет локальной мебели класса {typeFullName} — клон будет заглушкой.");
                return null;
            }

            BuildTemplate(typeFullName, type, source, log);
            Templates.TryGetValue(typeFullName, out template);
            return template;
        }

        /// <summary>
        /// Ищет активный локальный объект класса (не клон — у клонов скрипты удалены; не под RemotePlayer).
        /// </summary>
        private static GameObject FindLocalSource(Type type)
        {
            UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(type);
            foreach (UnityEngine.Object item in found)
            {
                Component component = item as Component;
                if (component == null || !component.gameObject.activeInHierarchy || IsTemplateObject(component.gameObject))
                {
                    continue;
                }

                if (component.GetComponentInParent<RemotePlayer>() != null)
                {
                    continue;
                }

                return component.gameObject;
            }

            return null;
        }

        /// <summary>
        /// Строит скрытый шаблон из источника.
        /// </summary>
        private static void BuildTemplate(string key, Type type, GameObject source, ManualLogSource log)
        {
            GameObject template = null;
            try
            {
                template = UnityEngine.Object.Instantiate(source);
                template.name = "InternetCafeMP.Template_" + (type != null ? type.Name : key);
                template.transform.SetParent(null, false);

                // Скрипты игры удаляем целиком (чтобы FindObjectsOfType(type) не находил шаблон и ничего не «оживало»).
                foreach (Behaviour behaviour in template.GetComponentsInChildren<Behaviour>(true))
                {
                    Animator animator = behaviour as Animator;
                    if (animator != null)
                    {
                        animator.applyRootMotion = false;
                        continue;
                    }

                    if (behaviour is AudioSource)
                    {
                        continue;
                    }

                    UnityEngine.Object.Destroy(behaviour);
                }

                // Коллайдеры оставляем выключенными: Clone CaptureColliders включит их на копии после задержки.
                foreach (Collider childCollider in template.GetComponentsInChildren<Collider>(true))
                {
                    childCollider.enabled = false;
                }

                foreach (Rigidbody childRigidbody in template.GetComponentsInChildren<Rigidbody>(true))
                {
                    UnityEngine.Object.Destroy(childRigidbody);
                }

                foreach (CharacterController childController in template.GetComponentsInChildren<CharacterController>(true))
                {
                    UnityEngine.Object.Destroy(childController);
                }

                template.SetActive(false);
                template.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(template);

                TemplateIds.Add(template.GetInstanceID());
                Templates[key] = template;
                Sources[key] = source;
                log.LogInfo($"[WorldSync] Client: шаблон мебели '{key}' построен из локального объекта '{source.name}'.");
            }
            catch (Exception ex)
            {
                if (template != null)
                {
                    UnityEngine.Object.Destroy(template);
                }

                log.LogDebug($"[WorldSync] Client: не удалось построить шаблон '{key}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Плейсхолдер-мост к классам мира игры: мебель, ПК, время, прогресс кафе. Все имена — кандидаты.
    /// TODO: проверить в DnSpy.
    ///
    /// <remarks>
    /// Стратегия поиска в DnSpy:
    /// 1. Мебель: в игре наведи курсор на объект мебели и найди его в иерархии сцены (имя вида "Desk_01" / "PC_Gaming");
    ///    компоненты объекта в Inspector → класс мебели. В dnSpy: Search → Furniture, Placeable, BuildManager, FurnitureManager.
    ///    Метод размещения — правый клик по Instantiate/полям prefab'а менеджера → Analyze → Used By; имена вроде Place/PlaceFurniture/ConfirmPlacement.
    /// 2. Id предмета: у компонента мебели ищи поля id/itemId/catalogId/typeId (int/enum) или ссылку на ScriptableObject каталога (item/itemData/so).
    /// 3. ПК: класс с полями isOn/isPowered/price и ссылкой на занявшего NPC/игрока; Search → Computer, Pc, PC, GamingPc, Workstation.
    /// 4. Время: Search → TimeManager, DayNight, GameTime, Clock; поля day/currentDay и timeOfDay/hours (0–24). TimeScale — Unity Time.timeScale (без плейсхолдера).
    /// 5. Прогресс: Search → StatsManager, Reputation, Level, CafeManager, Stars; поля level/cafeLevel и reputation/popularity/rating.
    /// 6. Префабы: Resources.Load("...") или таблица магазина (Shop/Catalog: itemId → prefab, price) — это же нужно для EconomyBridge.GetPrice/TryPurchase.
    /// 7. В логе мода: "[WorldSync] Мебель: <тип>", "[WorldSync] ПК: <тип>", "[WorldSync] Время: ..." и "[WorldSync] Прогресс: ..." показывают, что сработало.
    /// Хост — единственный источник мира; клиент только отображает.
    /// </remarks>
    /// </summary>
    internal static class WorldBridge
    {
        /// <summary>Кандидаты класса мебели (MonoBehaviour на объекте). TODO: проверить в DnSpy.</summary>
        public static readonly string[] FurnitureTypeNames =
        {
            "Furniture", "FurnitureObject", "FurnitureItem", "FurniturePiece", "Placeable", "PlaceableObject", "InteractableFurniture", "FurnitureController", "PlaceableFurniture"
        };

        /// <summary>Подстроки-признаки класса мебели (эвристика, если точные кандидаты не нашли). TODO: проверить в DnSpy.</summary>
        public static readonly string[] FurnitureTypeHints = { "Furniture", "Placeable", "Buildable", "Purchasable", "Furnishing" };

        /// <summary>Исключения эвристики класса мебели (менеджеры, призраки размещения, UI).</summary>
        public static readonly string[] FurnitureTypeExcludes =
        {
            "Remote", "Manager", "Placement", "Placer", "Ghost", "Preview", "Builder", "UI", "System", "Installer", "Shop", "Template", "Data", "Slot", "Grid", "Cursor", "Camera"
        };

        /// <summary>Подстроки-признаки класса ПК (эвристика). TODO: проверить в DnSpy.</summary>
        public static readonly string[] PcTypeHints = { "Computer", "Workstation", "GamingPc", "GamingPC", "PcStation", "PcObject", "PcSetup", "PcController" };

        /// <summary>Исключения эвристики класса ПК.</summary>
        public static readonly string[] PcTypeExcludes = { "Remote", "Manager", "UI", "Shop", "Monitor", "Part", "Builder", "Cursor", "Screen" };

        /// <summary>Кандидаты класса ПК. TODO: проверить в DnSpy.</summary>
        public static readonly string[] PcTypeNames =
        {
            "Computer", "Pc", "PC", "GamingPc", "GamingPC", "PcStation", "ComputerStation", "PcObject", "PcSetup", "Workstation", "PcController", "ComputerController"
        };

        /// <summary>Кандидаты класса времени.</summary>
        public static readonly string[] TimeTypeNames =
        {
            "TimeManager", "DayNightManager", "GameTime", "DayManager", "WorldManager", "TimeController", "GameClock", "Clock", "TimeSystem", "DayNightCycle", "EnvironmentManager", "SunController", "LightingManager", "GameManager"
        };

        /// <summary>Кандидаты имени члена «день».</summary>
        public static readonly string[] DayNames = { "day", "Day", "currentDay", "CurrentDay", "dayCount", "DayCount", "days", "Days", "_day", "currentDayNumber" };

        /// <summary>Кандидаты имени члена «время суток» (0–24).</summary>
        public static readonly string[] TimeOfDayNames = { "timeOfDay", "TimeOfDay", "currentTime", "CurrentTime", "dayTime", "DayTime", "hours", "Hours", "hour", "Hour", "clockTime", "ClockTime", "_timeOfDay", "time", "Time" };

        /// <summary>Кандидаты класса прогресса кафе.</summary>
        public static readonly string[] ProgressTypeNames =
        {
            "StatsManager", "PlayerStats", "CafeManager", "CafeStats", "CafeStateManager", "ReputationManager", "Reputation", "LevelManager", "UpgradeManager", "ProgressManager", "InternetCafeManager", "GameManager"
        };

        /// <summary>Кандидаты имени члена «уровень кафе».</summary>
        public static readonly string[] LevelNames = { "cafeLevel", "CafeLevel", "internetCafeLevel", "level", "Level", "upgradeLevel", "UpgradeLevel", "currentLevel", "CurrentLevel", "stars", "Stars", "cafeStars" };

        /// <summary>Кандидаты имени члена «репутация».</summary>
        public static readonly string[] ReputationNames = { "reputation", "Reputation", "rep", "Rep", "popularity", "Popularity", "fame", "Fame", "rating", "Rating", "prestige", "Prestige" };

        /// <summary>Кандидаты имени члена «id предмета» на компоненте мебели.</summary>
        public static readonly string[] ItemIdNames =
        {
            "itemId", "ItemId", "itemID", "ItemID", "furnitureId", "FurnitureId", "furnitureTypeId", "FurnitureTypeId", "catalogId", "CatalogId",
            "typeId", "TypeId", "objectType", "ObjectType", "itemType", "ItemType", "id", "Id", "ID"
        };

        /// <summary>Кандидаты имени члена «ПК включён» (bool).</summary>
        public static readonly string[] PcOnNames = { "isOn", "IsOn", "isPowered", "IsPowered", "powered", "Powered", "turnedOn", "TurnedOn", "isTurnedOn", "IsTurnedOn", "isWorking", "IsWorking", "isRunning", "IsRunning" };

        /// <summary>Кандидаты имени члена «цена сеанса».</summary>
        public static readonly string[] PcPriceNames = { "sessionPrice", "SessionPrice", "pricePerHour", "PricePerHour", "pricePerSession", "PricePerSession", "price", "Price", "cost", "Cost" };

        /// <summary>Кандидаты имени члена «занявший NPC» (ссылка на компонент NPC).</summary>
        public static readonly string[] OccupantNames = { "currentCustomer", "CurrentCustomer", "customer", "Customer", "currentNpc", "CurrentNpc", "npc", "Npc", "occupant", "Occupant", "occupiedBy", "OccupiedBy", "currentUser", "CurrentUser", "client", "Client" };

        private static Type _furnitureType;
        private static bool _furnitureTypeResolved;
        private static Type _pcType;
        private static bool _pcTypeResolved;

        private static bool _timeResolved;
        private static MemberInfo _dayMember;
        private static object _dayTarget;
        private static MemberInfo _timeMember;
        private static object _timeTarget;

        private static bool _progressResolved;
        private static MemberInfo _levelMember;
        private static object _levelTarget;
        private static MemberInfo _reputationMember;
        private static object _reputationTarget;

        /// <summary>Кэш дескрипторов членов по типу компонента мебели/ПК.</summary>
        private static readonly Dictionary<Type, FurnitureAccessors> AccessorCache = new Dictionary<Type, FurnitureAccessors>();

        /// <summary>
        /// Класс мебели игры или null (не найден).
        /// </summary>
        public static Type FurnitureType
        {
            get
            {
                if (!_furnitureTypeResolved)
                {
                    _furnitureTypeResolved = true;
                    foreach (string name in FurnitureTypeNames)
                    {
                        _furnitureType = NpcGameBridge.FindMonoBehaviourType(name);
                        if (_furnitureType != null)
                        {
                            break;
                        }
                    }

                    if (_furnitureType == null)
                    {
                        _furnitureType = NpcGameBridge.FindMonoBehaviourTypeContaining(FurnitureTypeHints, FurnitureTypeExcludes);
                        if (_furnitureType != null)
                        {
                            WorldSyncHandler.Log.LogInfo($"[WorldSync] Мебель: класс {_furnitureType.FullName} (эвристика по подстроке; TODO: проверить в DnSpy).");
                        }
                    }

                    if (_furnitureType != null)
                    {
                        WorldSyncHandler.Log.LogInfo($"[WorldSync] Мебель: класс {_furnitureType.FullName} (кандидат-плейсхолдер; TODO: проверить в DnSpy).");
                    }
                    else
                    {
                        WorldSyncHandler.Log.LogWarning("[WorldSync] Класс мебели не найден по кандидатам (" + string.Join(", ", FurnitureTypeNames) + "). TODO: найти в DnSpy.");
                    }
                }

                return _furnitureType;
            }
        }

        /// <summary>
        /// Класс ПК игры или null (не найден).
        /// </summary>
        public static Type PcType
        {
            get
            {
                if (!_pcTypeResolved)
                {
                    _pcTypeResolved = true;
                    foreach (string name in PcTypeNames)
                    {
                        _pcType = NpcGameBridge.FindMonoBehaviourType(name);
                        if (_pcType != null)
                        {
                            break;
                        }
                    }

                    if (_pcType == null)
                    {
                        _pcType = NpcGameBridge.FindMonoBehaviourTypeContaining(PcTypeHints, PcTypeExcludes);
                    }

                    if (_pcType != null)
                    {
                        WorldSyncHandler.Log.LogInfo($"[WorldSync] ПК: класс {_pcType.FullName} (кандидат-плейсхолдер; TODO: проверить в DnSpy).");
                    }
                    else
                    {
                        WorldSyncHandler.Log.LogWarning("[WorldSync] Класс ПК не найден по кандидатам (" + string.Join(", ", PcTypeNames) + ") — ПК определяются по имени компонента. TODO: найти в DnSpy.");
                    }
                }

                return _pcType;
            }
        }

        /// <summary>
        /// Все активные объекты мебели в сцене.
        /// </summary>
        /// <returns>Компоненты мебели.</returns>
        /// <summary>Переиспользуемый буфер FindAllFurniture (результат действителен до следующего вызова).</summary>
        private static readonly List<Component> AllFurnitureBuffer = new List<Component>(64);

        /// <summary>
        /// Все активные компоненты мебели в сцене (включая клоны — фильтрует вызывающий).
        /// Возвращается переиспользуемый буфер: не сохранять ссылку, действителен до следующего вызова.
        /// </summary>
        /// <returns>Компоненты мебели (пустой список, если класс мебели не найден).</returns>
        public static List<Component> FindAllFurniture()
        {
            AllFurnitureBuffer.Clear();
            Type type = FurnitureType;
            if (type == null)
            {
                return AllFurnitureBuffer;
            }

            UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(type);
            foreach (UnityEngine.Object item in found)
            {
                Component component = item as Component;
                if (component != null)
                {
                    AllFurnitureBuffer.Add(component);
                }
            }

            return AllFurnitureBuffer;
        }

        /// <summary>
        /// Является ли компонент мебелью.
        /// </summary>
        /// <param name="component">Компонент.</param>
        /// <returns>true, если мебель.</returns>
        public static bool IsFurniture(Component component)
        {
            Type type = FurnitureType;
            return type != null && component != null && type.IsInstanceOfType(component);
        }

        /// <summary>
        /// Является ли объект мебели ПК: по классу ПК (сам компонент или дочерний) либо по имени типа.
        /// </summary>
        /// <param name="component">Компонент мебели.</param>
        /// <returns>true, если ПК.</returns>
        public static bool IsPc(Component component)
        {
            if (component == null)
            {
                return false;
            }

            Type pcType = PcType;
            if (pcType != null)
            {
                if (pcType.IsInstanceOfType(component) || component.GetComponentInChildren(pcType) != null)
                {
                    return true;
                }
            }

            string name = component.GetType().Name;
            return name.IndexOf("Computer", StringComparison.OrdinalIgnoreCase) >= 0
                   || name.IndexOf("Pc", StringComparison.Ordinal) >= 0
                   || name.IndexOf("PC", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// Компонент, на котором живут состояние ПК: сам компонент, если он класса ПК, иначе дочерний компонент PcType; null — если не найден.
        /// </summary>
        /// <param name="component">Компонент мебели.</param>
        /// <returns>Компонент ПК или null.</returns>
        public static Component GetPcComponent(Component component)
        {
            if (component == null)
            {
                return null;
            }

            Type pcType = PcType;
            if (pcType == null)
            {
                return null;
            }

            return pcType.IsInstanceOfType(component) ? component : component.GetComponentInChildren(pcType);
        }

        /// <summary>
        /// Id предмета мебели: из поля itemId/id/catalogId (число или enum); иначе — стабильный хеш имени объекта (плейсхолдер).
        /// </summary>
        /// <param name="component">Компонент мебели.</param>
        /// <returns>Id предмета (ushort).</returns>
        public static ushort GetItemId(Component component)
        {
            if (component == null)
            {
                return 0;
            }

            FurnitureAccessors accessors = GetAccessors(component.GetType());
            if (accessors.ItemId != null)
            {
                double value = GameMemberLocator.ReadNumber(accessors.ItemId, component);
                return (ushort)Mathf.Clamp((int)Math.Round(value), 0, ushort.MaxValue);
            }

            string objectName = component.gameObject != null ? component.gameObject.name : component.GetType().Name;
            int paren = objectName.IndexOf('(');
            if (paren > 0)
            {
                objectName = objectName.Substring(0, paren);
            }

            return (ushort)(objectName.GetHashCode() & 0xFFFF);
        }

        /// <summary>
        /// ПК включён (bool-поле isOn/isPowered...). false, если не найдено.
        /// </summary>
        /// <param name="component">Компонент ПК.</param>
        /// <returns>true, если включён.</returns>
        public static bool GetPcIsOn(Component component)
        {
            if (component == null)
            {
                return false;
            }

            FurnitureAccessors accessors = GetAccessors(component.GetType());
            return accessors.IsOn != null && GameMemberLocator.ReadBool(accessors.IsOn, component);
        }

        /// <summary>
        /// Цена сеанса ПК (int; 0, если не найдено).
        /// </summary>
        /// <param name="component">Компонент ПК.</param>
        /// <returns>Цена.</returns>
        public static int GetSessionPrice(Component component)
        {
            if (component == null)
            {
                return 0;
            }

            FurnitureAccessors accessors = GetAccessors(component.GetType());
            if (accessors.Price == null)
            {
                return 0;
            }

            return (int)Math.Round(GameMemberLocator.ReadNumber(accessors.Price, component));
        }

        /// <summary>
        /// NetId NPC, занявшего ПК (через NpcSyncHandler), или 0. TODO: проверить в DnSpy поле «текущий клиент».
        /// OccupantPlayerId (игрок за ПК) — пока не определяется (0).
        /// </summary>
        /// <param name="component">Компонент ПК.</param>
        /// <returns>NetId NPC или 0.</returns>
        public static uint GetOccupantNpcNetId(Component component)
        {
            if (component == null)
            {
                return 0;
            }

            FurnitureAccessors accessors = GetAccessors(component.GetType());
            if (accessors.Occupant == null)
            {
                return 0;
            }

            object value = GameMemberLocator.ReadRaw(accessors.Occupant, component);
            Component occupant = value as Component;
            if (occupant == null || !NpcGameBridge.IsNpc(occupant))
            {
                return 0;
            }

            uint netId;
            return NpcSyncHandler.TryGetNetId(occupant, out netId) ? netId : 0;
        }

        /// <summary>
        /// Префаб предмета по Id. TODO: проверить в DnSpy — таблица магазина/каталога (itemId → prefab) или Resources.Load.
        /// Пока null: WorldSyncHandler создаёт заглушку-куб.
        /// </summary>
        /// <param name="itemId">Id предмета.</param>
        /// <returns>ПреFab или null.</returns>
        public static GameObject GetPrefab(ushort itemId)
        {
            return null;
        }

        /// <summary>
        /// День (или 1, если не найден).
        /// </summary>
        /// <returns>Номер дня.</returns>
        public static ushort GetDay()
        {
            ResolveTime();
            if (_dayMember == null)
            {
                return 1;
            }

            return (ushort)Mathf.Clamp((int)Math.Round(GameMemberLocator.ReadNumber(_dayMember, _dayTarget)), 0, ushort.MaxValue);
        }

        /// <summary>
        /// Время суток 0–24 (или 0, если не найдено).
        /// </summary>
        /// <returns>Время суток.</returns>
        public static float GetTimeOfDay()
        {
            ResolveTime();
            if (_timeMember == null)
            {
                return 0f;
            }

            return (float)GameMemberLocator.ReadNumber(_timeMember, _timeTarget);
        }

        /// <summary>
        /// Уровень кафе (или 0).
        /// </summary>
        /// <returns>Уровень.</returns>
        public static byte GetCafeLevel()
        {
            ResolveProgress();
            if (_levelMember == null)
            {
                return 0;
            }

            return (byte)Mathf.Clamp((int)Math.Round(GameMemberLocator.ReadNumber(_levelMember, _levelTarget)), 0, byte.MaxValue);
        }

        /// <summary>
        /// Репутация кафе (или 0).
        /// </summary>
        /// <returns>Репутация.</returns>
        public static int GetReputation()
        {
            ResolveProgress();
            if (_reputationMember == null)
            {
                return 0;
            }

            return (int)Math.Round(GameMemberLocator.ReadNumber(_reputationMember, _reputationTarget));
        }

        /// <summary>
        /// Клиент: записать день/время суток в игру (если члены найдены и доступны для записи).
        /// </summary>
        /// <param name="day">День.</param>
        /// <param name="timeOfDay">Время суток.</param>
        public static void ApplyTime(ushort day, float timeOfDay)
        {
            ResolveTime();
            if (_dayMember != null)
            {
                GameMemberLocator.TryWriteNumber(_dayMember, _dayTarget, day);
            }

            if (_timeMember != null)
            {
                GameMemberLocator.TryWriteNumber(_timeMember, _timeTarget, timeOfDay);
            }
        }

        /// <summary>
        /// Клиент: записать уровень/репутацию в игру (если члены найдены и доступны для записи).
        /// </summary>
        /// <param name="level">Уровень.</param>
        /// <param name="reputation">Репутация.</param>
        public static void ApplyCafeProgress(byte level, int reputation)
        {
            ResolveProgress();
            if (_levelMember != null)
            {
                GameMemberLocator.TryWriteNumber(_levelMember, _levelTarget, level);
            }

            if (_reputationMember != null)
            {
                GameMemberLocator.TryWriteNumber(_reputationMember, _reputationTarget, reputation);
            }
        }

        /// <summary>
        /// Клиент: визуальное состояние ПК-клона (плейсхолдер): дочерние Light по имени *Light* и экраны (*Screen*/*Monitor*/*Display*).
        /// TODO: проверить в DnSpy — как игра включает экран ПК (материал/свечение), и повторить здесь.
        /// </summary>
        /// <param name="clone">GameObject клона ПК.</param>
        /// <param name="isOn">Включён.</param>
        public static void ApplyPcState(GameObject clone, bool isOn)
        {
            if (clone == null)
            {
                return;
            }

            try
            {
                foreach (Light light in clone.GetComponentsInChildren<Light>(true))
                {
                    if (light != null)
                    {
                        light.enabled = isOn;
                    }
                }

                foreach (Renderer renderer in clone.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer == null)
                    {
                        continue;
                    }

                    string name = renderer.name.ToLowerInvariant();
                    if (name.Contains("screen") || name.Contains("monitor") || name.Contains("display"))
                    {
                        renderer.material.color = isOn ? new Color(0.35f, 0.7f, 1f) : Color.black;
                    }
                }
            }
            catch (Exception ex)
            {
                WorldSyncHandler.Log.LogDebug($"[WorldSync] ApplyPcState: {ex.Message}");
            }
        }

        /// <summary>
        /// Клиент: отключает на клоне мебели локальные скрипты (интерактив, логика), оставляя Animator/AudioSource/визуальные.
        /// </summary>
        /// <param name="clone">GameObject клона.</param>
        /// <param name="log">Логгер.</param>
        public static void DisableLocalScripts(GameObject clone, ManualLogSource log)
        {
            if (clone == null)
            {
                return;
            }

            foreach (Behaviour behaviour in clone.GetComponentsInChildren<Behaviour>(true))
            {
                if (behaviour == null)
                {
                    continue;
                }

                Animator animator = behaviour as Animator;
                if (animator != null)
                {
                    animator.applyRootMotion = false;
                    continue;
                }

                if (behaviour is AudioSource)
                {
                    continue;
                }

                if (NpcGameBridge.IsVisualType(behaviour.GetType().Name))
                {
                    continue;
                }

                if (behaviour.enabled)
                {
                    behaviour.enabled = false;
                    log.LogDebug($"[WorldSync] Client: скрипт отключён на клоне мебели: {behaviour.GetType().FullName}.");
                }
            }
        }

        // ------------------------------------------------------------------
        // Внутреннее
        // ------------------------------------------------------------------

        /// <summary>Однократный поиск членов времени.</summary>
        private static void ResolveTime()
        {
            if (_timeResolved)
            {
                return;
            }

            _timeResolved = true;
            Type declaringType;
            _dayMember = GameMemberLocator.FindMemberOnTypeOrSingleton(TimeTypeNames, DayNames, GameMemberLocator.NumberTypes, out _dayTarget, out declaringType);
            _timeMember = GameMemberLocator.FindMemberOnTypeOrSingleton(TimeTypeNames, TimeOfDayNames, GameMemberLocator.NumberTypes, out _timeTarget, out declaringType);

            if (_dayMember != null || _timeMember != null)
            {
                WorldSyncHandler.Log.LogInfo($"[WorldSync] Время: day={GameMemberLocator.Describe(null, _dayMember)}, timeOfDay={GameMemberLocator.Describe(null, _timeMember)} (плейсхолдер; TODO: DnSpy).");
            }
            else
            {
                WorldSyncHandler.Log.LogWarning("[WorldSync] Члены времени не найдены (" + string.Join(", ", TimeTypeNames) + ") — TimeSync будет слать day=1, time=0, пока не найдёшь их в DnSpy.");
            }
        }

        /// <summary>Однократный поиск членов прогресса.</summary>
        private static void ResolveProgress()
        {
            if (_progressResolved)
            {
                return;
            }

            _progressResolved = true;
            Type declaringType;
            _levelMember = GameMemberLocator.FindMemberOnTypeOrSingleton(ProgressTypeNames, LevelNames, GameMemberLocator.NumberTypes, out _levelTarget, out declaringType);
            _reputationMember = GameMemberLocator.FindMemberOnTypeOrSingleton(ProgressTypeNames, ReputationNames, GameMemberLocator.NumberTypes, out _reputationTarget, out declaringType);

            if (_levelMember != null || _reputationMember != null)
            {
                WorldSyncHandler.Log.LogInfo($"[WorldSync] Прогресс: level={GameMemberLocator.Describe(null, _levelMember)}, reputation={GameMemberLocator.Describe(null, _reputationMember)} (плейсхолдер; TODO: DnSpy).");
            }
            else
            {
                WorldSyncHandler.Log.LogWarning("[WorldSync] Члены прогресса кафе не найдены (" + string.Join(", ", ProgressTypeNames) + ") — CafeProgress будет слать level=0, reputation=0, пока не найдёшь их в DnSpy.");
            }
        }

        /// <summary>
        /// Дескрипторы членов для конкретного типа мебели/ПК (кэш по типу).
        /// </summary>
        private sealed class FurnitureAccessors
        {
            public MemberInfo ItemId;
            public MemberInfo IsOn;
            public MemberInfo Price;
            public MemberInfo Occupant;
        }

        /// <summary>
        /// Возвращает (и кэширует) дескрипторы членов для типа компонента.
        /// </summary>
        /// <param name="type">Тип компонента.</param>
        /// <returns>Дескрипторы.</returns>
        private static FurnitureAccessors GetAccessors(Type type)
        {
            FurnitureAccessors accessors;
            if (AccessorCache.TryGetValue(type, out accessors))
            {
                return accessors;
            }

            // Дескрипторы ищутся на типе переданного компонента: для состояния ПК хост передаёт компонент ПК
            // (GetPcComponent), для id предмета — компонент мебели.
            accessors = new FurnitureAccessors
            {
                ItemId = GameMemberLocator.FindMember(type, ItemIdNames, false, GameMemberLocator.NumberTypes),
                IsOn = GameMemberLocator.FindMember(type, PcOnNames, false, new[] { typeof(bool) }),
                Price = GameMemberLocator.FindMember(type, PcPriceNames, false, GameMemberLocator.NumberTypes),
                Occupant = GameMemberLocator.FindMember(type, OccupantNames, false, new[] { typeof(Component) })
            };

            AccessorCache[type] = accessors;
            return accessors;
        }
    }
}
