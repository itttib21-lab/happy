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
    /// Состояние анимации игрока (значение AnimState в PlayerAnimationPacket).
    /// </summary>
    public enum PlayerAnimState : byte
    {
        /// <summary>Стоит на месте.</summary>
        Idle = 0,

        /// <summary>Идёт.</summary>
        Walk = 1,

        /// <summary>Бежит.</summary>
        Run = 2,

        /// <summary>Сидит.</summary>
        Sit = 3,

        /// <summary>Пользуется ПК.</summary>
        UsePc = 4
    }

    /// <summary>
    /// Действие игрока (значение ActionType в PlayerStatePacket).
    /// </summary>
    public enum PlayerActionType : byte
    {
        /// <summary>Сел за ПК.</summary>
        SitPc = 0,

        /// <summary>Встал.</summary>
        Stand = 1,

        /// <summary>Взаимодействовал с объектом.</summary>
        Interact = 2,

        /// <summary>Использовал мебель.</summary>
        UseFurniture = 3
    }

    /// <summary>
    /// Синхронизация игроков (Host и Client).
    ///
    /// Идентификаторы: хост всегда PlayerId = 0; клиентские PlayerId = peerId + 1,
    /// где peerId — NetPeer.Id на хосте (0 зарезервирован за хостом).
    /// Хост подменяет PlayerId в пакетах клиентов на авторитетный — значение из пакета игнорируется.
    ///
    /// Хост (авторитет):
    ///  - принимает позиции/анимацию клиентов, применяет их к своим клонам (RemotePlayer) и
    ///    ретранслирует остальным клиентам (автор пакета его не получает обратно);
    ///  - позицию своего реального игрока НЕ меняет из сети — только рассылает её клиентам.
    ///
    /// Клиент:
    ///  - каждый кадр копит время и раз в 1/TransformSendRate секунд отправляет свою позицию/поворот хосту;
    ///  - применяет чужие трансформации к RemotePlayer с интерполяцией (Vector3.Lerp + Slerp).
    ///
    /// Словарь игроков: PlayerId → RemotePlayer (на хосте peerId однозначно отображается в PlayerId,
    /// на клиенте пир известен только для сервера, поэтому ключ — PlayerId).
    /// Спавн выполняется при HandshakeRequest (логический join с именем), а не при транспортном PeerConnected.
    /// Повторный спавн исключён: если запись уже есть, новый объект не создаётся.
    /// </summary>
    public class PlayerSyncHandler : MonoBehaviour
    {
        /// <summary>Версия протокола handshake. Несовпадение → отказ (Result = 1).</summary>
        /// <summary>
        /// Версия протокола. 2: FurniturePlace и WorldSnapshot дополнены полем TemplateKey (полное имя типа мебели) — см. PacketTypes.cs/WorldSyncHandler.cs.
        /// </summary>
        public const byte ProtocolVersion = 2;

        /// <summary>PlayerId хоста (фиксирован).</summary>
        public const ushort HostPlayerId = 0;

        /// <summary>Имя хоста в HandshakeResponse. TODO: брать из UI/конфига (Блок UI).</summary>
        public const string ServerName = "Internet Cafe MP Host";

        /// <summary>Порог скорости (м/с) для перехода Idle → Walk при оценке локальной анимации.</summary>
        private const float WalkThreshold = 0.3f;

        /// <summary>Порог скорости (м/с) для перехода Walk → Run.</summary>
        private const float RunThreshold = 3.2f;

        /// <summary>Интервал fallback-отправки анимации (5 Гц), если состояние не изменилось.</summary>
        /// <summary>Интервал повторной отправки анимации без изменений (Sequenced-пакеты могут теряться).</summary>
        private const float AnimationFallbackInterval = 0.5f;

        /// <summary>Порог смещения для отправки трансформации (м); равно кванту позиции (0.1 м) — меньше нет смысла.</summary>
        private const float TransformMoveThreshold = 0.1f;

        /// <summary>Порог поворота для отправки трансформации (градусы).</summary>
        private const float TransformYawThreshold = 1f;

        /// <summary>Если игрок стоит, трансформация всё равно шлётся раз в столько секунд (heartbeat для поздних подключений/потерь).</summary>
        private const float TransformHeartbeatSeconds = 1f;

        /// <summary>Минимальное изменение скорости (в десятых м/с), при котором анимация отправляется сразу.</summary>
        private const int AnimationSpeedDelta = 2;

        /// <summary>Интервал отправки Ping (1 Гц).</summary>
        private const float PingInterval = 1f;

        /// <summary>Интервал повтора HandshakeRequest, если ответ не пришёл (надёжный канал, но на случай гонки при подключении).</summary>
        private const float HandshakeRetryInterval = 3f;

        /// <summary>Интервал сверки списка клиентов с NetManager на хосте (защита от пропущенного OnPeerLeft).</summary>
        private const float ReconcileInterval = 1f;

        private static PlayerSyncHandler _instance;
        private static ManualLogSource _log;
        private static readonly Dictionary<ushort, RemotePlayer> EmptyPlayers = new Dictionary<ushort, RemotePlayer>();

        /// <summary>
        /// Экземпляр обработчика (singleton). При первом обращении создаёт скрытый GameObject
        /// с DontDestroyOnLoad — обработчик переживает смену сцены.
        /// </summary>
        public static PlayerSyncHandler Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("InternetCafeMP.PlayerSyncHandler");
                    go.hideFlags = HideFlags.HideAndDontSave;
                    DontDestroyOnLoad(go);
                    _instance = go.AddComponent<PlayerSyncHandler>();
                }

                return _instance;
            }
        }

        /// <summary>
        /// Принудительно создаёт обработчик (вызывается из Plugin.Awake, чтобы он успел
        /// подписаться на события NetworkManager до первого подключения).
        /// </summary>
        public static void EnsureCreated()
        {
            if (Instance == null)
            {
                Log.LogWarning("[PlayerSync] Не удалось создать PlayerSyncHandler.");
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
                    _log = BepInEx.Logging.Logger.CreateLogSource("InternetCafeMP.PlayerSync");
                }

                return _log;
            }
        }

        /// <summary>
        /// Событие входящего сообщения чата (для UIManager). Хост вызывает его после валидации отправителя.
        /// </summary>
        public static event Action<ChatMessagePacket> ChatMessageReceived;

        /// <summary>
        /// Последний измеренный RTT до хоста (мс) или 0, если Pong ещё не приходил.
        /// </summary>
        public static int RttMs { get; private set; }

        /// <summary>
        /// Все известные удалённые игроки (PlayerId → RemotePlayer), только для чтения.
        /// </summary>
        public static IReadOnlyDictionary<ushort, RemotePlayer> Players
        {
            get
            {
                PlayerSyncHandler handler = _instance;
                return handler != null
                    ? (IReadOnlyDictionary<ushort, RemotePlayer>)handler._players
                    : (IReadOnlyDictionary<ushort, RemotePlayer>)EmptyPlayers;
            }
        }

        /// <summary>
        /// Хост: авторитетный PlayerId клиента по его пиру (peerId + 1). 0 — если пир null или роль не хост.
        /// Используется EconomySyncHandler / WorldSyncHandler для атрибуции покупок и размещённой мебели.
        /// </summary>
        /// <param name="peer">Пир клиента.</param>
        /// <returns>PlayerId или 0.</returns>
        public static ushort GetPlayerIdForPeer(NetPeer peer)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || peer == null)
            {
                return 0;
            }

            return PlayerIdFromPeerId(peer.GetPeerId());
        }

        // ------------------------------------------------------------------
        // Точки входа из PacketRouter (static → Instance).
        // ------------------------------------------------------------------

        /// <summary>HandshakeRequest (C→S): клиент представился хосту.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnHandshakeRequest(NetPeer sender, HandshakeRequestPacket packet)
        {
            Instance.HandleHandshakeRequest(sender, packet);
        }

        /// <summary>HandshakeResponse (S→C): ответ хоста на handshake.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnHandshakeResponse(NetPeer sender, HandshakeResponsePacket packet)
        {
            Instance.HandleHandshakeResponse(sender, packet);
        }

        /// <summary>PlayerSpawn (S→C): появился удалённый игрок.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnSpawn(NetPeer sender, PlayerSpawnPacket packet)
        {
            Instance.HandleSpawn(sender, packet);
        }

        /// <summary>PlayerDespawn (S→C): удалённый игрок вышел.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnDespawn(NetPeer sender, PlayerDespawnPacket packet)
        {
            Instance.HandleDespawn(sender, packet);
        }

        /// <summary>PlayerTransform (C→S→C): позиция/поворот игрока.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnTransform(NetPeer sender, PlayerTransformPacket packet)
        {
            Instance.HandleTransform(sender, packet);
        }

        /// <summary>PlayerAnimation (C→S→C): анимация игрока.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnAnimation(NetPeer sender, PlayerAnimationPacket packet)
        {
            Instance.HandleAnimation(sender, packet);
        }

        /// <summary>PlayerState (C→S→C): действие игрока (сесть/встать/взаимодействие).</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnState(NetPeer sender, PlayerStatePacket packet)
        {
            Instance.HandleState(sender, packet);
        }

        /// <summary>ChatMessage (C→S→C): сообщение чата.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnChatMessage(NetPeer sender, ChatMessagePacket packet)
        {
            Instance.HandleChatMessage(sender, packet);
        }

        /// <summary>Ping: запрос задержки, отвечает Pong.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnPing(NetPeer sender, PingPacket packet)
        {
            Instance.HandlePing(sender, packet);
        }

        /// <summary>Pong: ответ на Ping, обновляет RTT.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnPong(NetPeer sender, PongPacket packet)
        {
            Instance.HandlePong(sender, packet);
        }

        /// <summary>Disconnect: игрок отключается (или хост завершает сессию).</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnDisconnect(NetPeer sender, DisconnectPacket packet)
        {
            Instance.HandleDisconnect(sender, packet);
        }

        // ------------------------------------------------------------------
        // Состояние
        // ------------------------------------------------------------------

        /// <summary>Удалённые игроки: PlayerId → клон. peerId хоста = PlayerId - 1.</summary>
        private readonly Dictionary<ushort, RemotePlayer> _players = new Dictionary<ushort, RemotePlayer>();

        /// <summary>Переиспользуемый writer (LiteNetLib копирует байты при Send, Reset безопасен).</summary>
        private readonly NetDataWriter _writer = new NetDataWriter();

        /// <summary>Буфер ключей для удаления мёртвых клонов без модификации словаря в цикле.</summary>
        private readonly List<ushort> _purgeBuffer = new List<ushort>();

        /// <summary>Подписан ли на события NetworkManager.</summary>
        private bool _networkSubscribed;

        /// <summary>HandshakeRequest отправлен.</summary>
        private bool _handshakeSent;

        /// <summary>HandshakeResponse получен (клиент допущен хостом).</summary>
        private bool _handshakeDone;

        /// <summary>Момент отправки HandshakeRequest (мс) для повтора.</summary>
        private uint _handshakeSentAtMs;

        /// <summary>Мой PlayerId (назначается хостом в HandshakeResponse).</summary>
        private ushort _localPlayerId = HostPlayerId;

        /// <summary>Интервал отправки трансформации (сек) = 1 / TransformSendRate.</summary>
        private float _sendInterval = 1f / 20f;

        /// <summary>Накопитель времени отправки трансформации.</summary>
        private float _transformAccumulator;

        /// <summary>Последняя отправленная позиция (сырая, до квантования) — для «слать только при изменении».</summary>
        private Vector3 _lastSentPosition;

        /// <summary>Последний отправленный yaw.</summary>
        private float _lastSentYaw;

        /// <summary>Отправлялась ли трансформация в этой сессии (первая — всегда).</summary>
        private bool _hasSentTransform;

        /// <summary>Время без изменений трансформации (с).</summary>
        private float _transformIdleSeconds;

        /// <summary>Накопитель времени fallback-отправки анимации.</summary>
        private float _animationAccumulator;

        /// <summary>Накопитель времени Ping.</summary>
        private float _pingAccumulator;

        /// <summary>Накопитель времени сверки пиров (хост).</summary>
        private float _reconcileAccumulator;

        /// <summary>Тик трансформации (ushort с wraparound).</summary>
        private ushort _tick;

        /// <summary>Номер Ping-последовательности.</summary>
        private ushort _pingSequence;

        /// <summary>Последнее отправленное состояние анимации (255 = ещё не отправляли).</summary>
        private byte _lastSentAnimState = 255;

        /// <summary>Последняя отправленная скорость (десятые м/с).</summary>
        private byte _lastSentSpeed;

        /// <summary>Последний отправленный флаг сидения.</summary>
        private bool _lastSentSitting;

        /// <summary>Последний отправленный NetId объекта, за которым сидит локальный игрок.</summary>
        private ushort _lastSentSittingTargetId;

        /// <summary>Последняя позиция локального игрока (для оценки скорости).</summary>
        private Vector3 _lastLocalPosition;

        /// <summary>Сглаженная скорость локального игрока (м/с).</summary>
        private Vector3 _localVelocity;

        /// <summary>Есть ли предыдущая позиция локального игрока.</summary>
        private bool _hasLastLocalPosition;

        /// <summary>Локальный игрок сидит (ставится патчами/будущими блоками).</summary>
        private bool _localIsSitting;

        /// <summary>NetId объекта, за которым сидит локальный игрок.</summary>
        private ushort _localSittingTargetId;

        /// <summary>Предупреждение об отсутствии PlayerPrefab уже выведено.</summary>
        private bool _prefabWarned;

        /// <summary>Предупреждение об отсутствии LocalPlayer уже выведено.</summary>
        private bool _localPlayerWarned;

        /// <summary>Старт сессии (мс, realtime) для ServerTime в HandshakeResponse.</summary>
        private uint _sessionStartMs;

        // ------------------------------------------------------------------
        // Unity lifecycle
        // ------------------------------------------------------------------

        /// <summary>
        /// Регистрирует singleton, скрывает объект от сцены, читает конфиг, подписывается на сеть.
        /// </summary>
        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Log.LogWarning("[PlayerSync] Обнаружен дубликат PlayerSyncHandler, удаляю компонент.");
                Destroy(this);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);
            _sessionStartMs = NowMs;
            _sendInterval = 1f / Mathf.Max(1, GetSendRateHz());
            SubscribeNetwork(NetworkManager.Instance);
        }

        /// <summary>
        /// Снимает подписки и удаляет всех клонов.
        /// </summary>
        private void OnDestroy()
        {
            NetworkManager net = NetworkManager.Instance;
            if (net != null && _networkSubscribed)
            {
                net.OnConnectedToServer -= HandleConnectedToServer;
                net.OnPeerJoined -= HandlePeerJoined;
                net.OnPeerLeft -= HandlePeerLeft;
                net.OnDisconnectedFromServer -= HandleDisconnectedFromServer;
            }

            _networkSubscribed = false;
            DespawnAll();

            if (_instance == this)
            {
                _instance = null;
            }
        }

        /// <summary>
        /// Каждый кадр: клиент шлёт свою позицию/анимацию хосту с частотой TransformSendRate,
        /// хост рассылает свою позицию/анимацию клиентам; обе стороны шлют Ping раз в секунду.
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
                if (_players.Count > 0)
                {
                    Log.LogInfo("[PlayerSync] Сеть остановлена — удаляю всех клонов.");
                    DespawnAll();
                }

                ResetSessionState();
                return;
            }

            PruneDestroyed();

            if (role == NetworkRole.Client)
            {
                UpdateClient(net);
            }
            else
            {
                UpdateHost(net);
            }
        }

        // ------------------------------------------------------------------
        // Public API для патчей и следующих блоков
        // ------------------------------------------------------------------

        /// <summary>
        /// Немедленно отправляет текущее состояние локальной анимации (вызывается Harmony-постфиксами
        /// прыжка/приседания). На клиенте — хосту, на хосте — всем клиентам.
        /// </summary>
        public void SendLocalAnimationNow()
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role == NetworkRole.None)
            {
                return;
            }

            if (net.Role == NetworkRole.Client && !_handshakeDone)
            {
                return;
            }

            SendLocalAnimationTick(net, true);
        }

        /// <summary>
        /// Клиент: отправляет хосту запрос на взаимодействие (PlayerStatePacket, Interact).
        /// Сам клиент объект локально не трогает — взаимодействие авторитетно на хосте.
        /// </summary>
        /// <param name="targetNetId">NetId цели (0, если неизвестен). TODO: проверить в DnSpy.</param>
        /// <param name="targetPos">Позиция цели/игрока.</param>
        /// <returns>true, если запрос отправлен.</returns>
        public bool SendInteractionRequest(ushort targetNetId, Vector3 targetPos)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || !_handshakeDone)
            {
                return false;
            }

            _writer.Reset();
            new PlayerStatePacket(_localPlayerId, (byte)PlayerActionType.Interact, targetNetId, targetPos).Serialize(_writer);
            return net.SendToServer(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>
        /// Устанавливает флаг сидения локального игрока (для пакета анимации).
        /// Вызывается будущими патчами сесть/встать.
        /// </summary>
        /// <param name="isSitting">Сидит ли.</param>
        /// <param name="targetNetId">NetId объекта, за которым сидит.</param>
        public void SetLocalSitting(bool isSitting, ushort targetNetId)
        {
            _localIsSitting = isSitting;
            _localSittingTargetId = isSitting ? targetNetId : (ushort)0;
        }

        /// <summary>
        /// Ищет клона удалённого игрока по PlayerId.
        /// </summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="remotePlayer">Найденный клон или null.</param>
        /// <returns>true, если клон найден и жив.</returns>
        public bool TryGetRemotePlayer(ushort playerId, out RemotePlayer remotePlayer)
        {
            return _players.TryGetValue(playerId, out remotePlayer) && remotePlayer != null;
        }

        // ------------------------------------------------------------------
        // Handshake
        // ------------------------------------------------------------------

        /// <summary>
        /// Хост: клиент прислал HandshakeRequest. Проверяет версию протокола, назначает PlayerId,
        /// создаёт клон (без дублирования), шлёт ответ и спавны всех игроков.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет handshake-запроса.</param>
        private void HandleHandshakeRequest(NetPeer sender, HandshakeRequestPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || sender == null)
            {
                Log.LogWarning("[PlayerSync] HandshakeRequest получен не хостом — игнорирую.");
                return;
            }

            int peerId = sender.GetPeerId();
            ushort playerId = PlayerIdFromPeerId(peerId);

            if (packet.ProtocolVersion != ProtocolVersion)
            {
                Log.LogWarning($"[PlayerSync] HandshakeRequest от {sender.GetEndPointString()}: версия протокола {packet.ProtocolVersion} != {ProtocolVersion} — отказ.");
                _writer.Reset();
                new HandshakeResponsePacket(1, ServerName, GetMaxPlayersByte(), HostPlayerId, playerId, ServerTimeMs).Serialize(_writer);
                net.SendToPeer(sender, _writer, DeliveryMethod.ReliableOrdered);
                return;
            }

            bool created;
            RemotePlayer remote = EnsureRemote(playerId, peerId, packet.PlayerName, false, GetDefaultSpawnPosition(), 0f, out created);

            if (created)
            {
                Log.LogInfo($"[PlayerSync] Игрок '{packet.PlayerName}' присоединился: PlayerId={playerId}, peerId={peerId}, мод {packet.ModVersion}.");
            }
            else
            {
                Log.LogInfo($"[PlayerSync] Повторный HandshakeRequest от '{packet.PlayerName}' (PlayerId={playerId}) — отвечаю без повторного спавна.");
            }

            // Ответ новому клиенту (надёжно, один раз).
            _writer.Reset();
            new HandshakeResponsePacket(0, ServerName, GetMaxPlayersByte(), HostPlayerId, playerId, ServerTimeMs).Serialize(_writer);
            net.SendToPeer(sender, _writer, DeliveryMethod.ReliableOrdered);

            // Уже присутствующие игроки (хост + остальные клиенты) — только новому клиенту.
            SendExistingPlayersTo(net, sender, playerId);

            // Блок 7: снапшеты экономики и мира (прогресс + время + мебель), затем текущие NPC — новому клиенту.
            // Порядок важен: клиент применяет их последовательно (ReliableOrdered) до входа в Playing.
            EconomySyncHandler.SendSnapshotTo(sender);
            WorldSyncHandler.SendSnapshotTo(sender);
            NpcSyncHandler.SendAllNpcsTo(sender);

            // Новый игрок — остальным клиентам (надёжно, один раз).
            if (created)
            {
                _writer.Reset();
                SpawnPacketFor(remote).Serialize(_writer);
                net.SendToAllExcept(sender, _writer, DeliveryMethod.ReliableOrdered);
            }
        }

        /// <summary>
        /// Клиент: получен HandshakeResponse. Запоминает свой PlayerId или отключается при отказе.
        /// </summary>
        /// <param name="sender">Пир-отправитель (должен быть сервером).</param>
        /// <param name="packet">Пакет handshake-ответа.</param>
        private void HandleHandshakeResponse(NetPeer sender, HandshakeResponsePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                Log.LogWarning("[PlayerSync] HandshakeResponse получен не от сервера — игнорирую.");
                return;
            }

            if (packet.Result != 0)
            {
                Log.LogError($"[PlayerSync] Хост отказал в подключении: result={packet.Result} (1=VersionMismatch, 2=Full). Отключаюсь.");
                net.Stop();
                return;
            }

            _localPlayerId = packet.AssignedPlayerId;
            _handshakeDone = true;
            _handshakeSent = true;
            Log.LogInfo($"[PlayerSync] Handshake OK: мой PlayerId={_localPlayerId}, хост '{packet.ServerName}', max={packet.MaxPlayers}, hostId={packet.HostPlayerId}.");

            // Мир хоста (его сохранения) — чтобы у всех был один и тот же мир. Работает и из главного меню:
            // получив файлы, клиент просто жмёт «Продолжить»/«Загрузить».
            SaveSyncHandler.RequestWorld();
        }

        // ------------------------------------------------------------------
        // Спавн / деспавн
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиент: получен PlayerSpawn от хоста. Создаёт клона, если его ещё нет.
        /// </summary>
        /// <param name="sender">Пир-отправитель (должен быть сервером).</param>
        /// <param name="packet">Пакет спавна.</param>
        private void HandleSpawn(NetPeer sender, PlayerSpawnPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null)
            {
                return;
            }

            if (net.Role == NetworkRole.Host)
            {
                Log.LogWarning("[PlayerSync] PlayerSpawn получен хостом — хост сам является источником спавнов, игнорирую.");
                return;
            }

            if (sender != net.ServerPeer)
            {
                Log.LogWarning($"[PlayerSync] PlayerSpawn от {sender.GetEndPointString()} — не сервер, игнорирую.");
                return;
            }

            if (packet.PlayerId == _localPlayerId)
            {
                Log.LogDebug($"[PlayerSync] PlayerSpawn для себя (id={packet.PlayerId}) — игнорирую.");
                return;
            }

            bool created;
            EnsureRemote(packet.PlayerId, -1, packet.PlayerName, packet.IsHost, packet.Position, packet.Yaw, out created);
            Log.LogInfo($"[PlayerSync] {(created ? "Спавн" : "Обновление")} удалённого игрока '{packet.PlayerName}' id={packet.PlayerId} host={packet.IsHost}.");
        }

        /// <summary>
        /// Получен PlayerDespawn. На клиенте — от хоста, удаляет клона; на хосте — невозможен (игнор).
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет деспавна.</param>
        private void HandleDespawn(NetPeer sender, PlayerDespawnPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                Log.LogWarning("[PlayerSync] PlayerDespawn получен не клиентом от сервера — игнорирую.");
                return;
            }

            if (packet.PlayerId == HostPlayerId || packet.PlayerId == _localPlayerId)
            {
                Log.LogWarning($"[PlayerSync] Хост сообщает о завершении сессии (PlayerId={packet.PlayerId}, reason={packet.Reason}). Удаляю всех клонов.");
                DespawnAll();
                return;
            }

            if (Despawn(packet.PlayerId, false, packet.Reason))
            {
                Log.LogInfo($"[PlayerSync] Игрок id={packet.PlayerId} вышел (reason={packet.Reason}).");
            }
        }

        /// <summary>
        /// Создаёт клона или возвращает существующего. Повторный Instantiate исключён.
        /// </summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="peerId">Id пира на хосте или -1.</param>
        /// <param name="playerName">Имя игрока.</param>
        /// <param name="isHost">Является ли хостом.</param>
        /// <param name="position">Начальная позиция.</param>
        /// <param name="yaw">Начальный yaw.</param>
        /// <param name="created">true, если объект создан заново.</param>
        /// <returns>Клон игрока.</returns>
        private RemotePlayer EnsureRemote(ushort playerId, int peerId, string playerName, bool isHost, Vector3 position, float yaw, out bool created)
        {
            RemotePlayer existing;
            if (_players.TryGetValue(playerId, out existing) && existing != null)
            {
                created = false;
                existing.Rename(playerName);
                return existing;
            }

            created = true;
            return SpawnRemote(playerId, peerId, playerName, isHost, position, yaw);
        }

        /// <summary>
        /// Инстанцирует клон игрока через игровой префаб (плейсхолдер GameObjects.PlayerPrefab).
        /// Если префаб не найден — временная заглушка-капсула, чтобы сеть можно было тестировать до DnSpy.
        /// </summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="peerId">Id пира на хосте или -1.</param>
        /// <param name="playerName">Имя игрока.</param>
        /// <param name="isHost">Является ли хостом.</param>
        /// <param name="position">Начальная позиция.</param>
        /// <param name="yaw">Начальный yaw.</param>
        /// <returns>Клон игрока.</returns>
        private RemotePlayer SpawnRemote(ushort playerId, int peerId, string playerName, bool isHost, Vector3 position, float yaw)
        {
            GameObject prefab = GameObjects.PlayerPrefab;
            GameObject go;

            if (prefab != null)
            {
                // Шаблон скрыт (SetActive(false)) — клон обязательно включаем.
                go = Instantiate(prefab, position, Quaternion.Euler(0f, yaw, 0f));
                go.SetActive(true);
            }
            else
            {
                if (!_prefabWarned)
                {
                    _prefabWarned = true;
                    Log.LogWarning("[PlayerSync] Полноценная модель в сцене не нашлась — клоны будут манекенами (голова, торс, руки, ноги). Как только в сцене появится подходящий персонаж, шаблон построится из него.");
                }

                go = BuildMannequin(playerId);
                go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            }

            RemotePlayer remote = go.GetComponent<RemotePlayer>();
            if (remote == null)
            {
                remote = go.AddComponent<RemotePlayer>();
            }

            remote.Initialize(peerId, playerId, playerName, isHost, position, yaw);
            _players[playerId] = remote;
            return remote;
        }

        /// <summary>
        /// Запасная модель игрока — манекен из примитивов: голова, торс, руки и ноги. Используется, когда в сцене
        /// не нашлось полноценного персонажа для шаблона (типичный случай — клиент подключился из главного меню
        /// и мира в сцене ещё нет). Выглядит как человек, а не как белая капсула; цвет торса и рук зависит от Id
        /// игрока, чтобы людей можно было различать.
        /// </summary>
        /// <param name="playerId">Id игрока (для цвета).</param>
        /// <returns>Корневой объект манекена (ноги на y = 0).</returns>
        private static GameObject BuildMannequin(ushort playerId)
        {
            GameObject root = new GameObject("InternetCafeMP.Mannequin");
            Color cloth = Color.HSVToRGB((playerId * 0.23f) % 1f, 0.45f, 0.85f);
            Color skin = new Color(0.93f, 0.85f, 0.76f);
            Color trousers = new Color(0.24f, 0.26f, 0.32f);

            AddMannequinPart(root, PrimitiveType.Capsule, new Vector3(0f, 1.0f, 0f), new Vector3(0.42f, 0.55f, 0.28f), cloth);   // торс
            AddMannequinPart(root, PrimitiveType.Sphere, new Vector3(0f, 1.62f, 0f), new Vector3(0.26f, 0.28f, 0.26f), skin);    // голова
            AddMannequinPart(root, PrimitiveType.Capsule, new Vector3(-0.3f, 1.05f, 0f), new Vector3(0.14f, 0.42f, 0.14f), cloth); // левая рука
            AddMannequinPart(root, PrimitiveType.Capsule, new Vector3(0.3f, 1.05f, 0f), new Vector3(0.14f, 0.42f, 0.14f), cloth);  // правая рука
            AddMannequinPart(root, PrimitiveType.Capsule, new Vector3(-0.13f, 0.45f, 0f), new Vector3(0.18f, 0.45f, 0.18f), trousers); // левая нога
            AddMannequinPart(root, PrimitiveType.Capsule, new Vector3(0.13f, 0.45f, 0f), new Vector3(0.18f, 0.45f, 0.18f), trousers);  // правая нога

            return root;
        }

        /// <summary>
        /// Добавляет часть манекена (примитив без коллайдера, с указанным положением, масштабом и цветом).
        /// </summary>
        /// <param name="root">Корень манекена.</param>
        /// <param name="type">Тип примитива.</param>
        /// <param name="localPosition">Локальная позиция части.</param>
        /// <param name="scale">Локальный масштаб части.</param>
        /// <param name="color">Цвет материала.</param>
        private static void AddMannequinPart(GameObject root, PrimitiveType type, Vector3 localPosition, Vector3 scale, Color color)
        {
            GameObject part = GameObject.CreatePrimitive(type);
            part.name = "Mannequin" + type;

            Collider collider = part.GetComponent<Collider>();
            if (collider != null)
            {
                UnityEngine.Object.Destroy(collider); // клон не должен мешать проходу
            }

            part.transform.SetParent(root.transform, false);
            part.transform.localPosition = localPosition;
            part.transform.localScale = scale;

            Renderer renderer = part.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.material.color = color;
            }
        }

        /// <summary>
        /// Удаляет клона игрока. На хосте дополнительно рассылает PlayerDespawn всем клиентам.
        /// </summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="broadcast">Рассылать ли PlayerDespawn (только хост).</param>
        /// <param name="reason">Причина: 0=Leave, 1=Kick, 2=Timeout.</param>
        /// <returns>true, если клон существовал и удалён.</returns>
        private bool Despawn(ushort playerId, bool broadcast, byte reason)
        {
            RemotePlayer remote;
            if (!_players.TryGetValue(playerId, out remote))
            {
                return false;
            }

            _players.Remove(playerId);
            if (remote != null)
            {
                Destroy(remote.gameObject);
            }

            NetworkManager net = NetworkManager.Instance;
            if (broadcast && net != null && net.Role == NetworkRole.Host)
            {
                _writer.Reset();
                new PlayerDespawnPacket(playerId, reason).Serialize(_writer);
                net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);
            }

            return true;
        }

        /// <summary>
        /// Удаляет всех клонов (отключение, остановка сети, выход хоста).
        /// </summary>
        private void DespawnAll()
        {
            foreach (KeyValuePair<ushort, RemotePlayer> pair in _players)
            {
                if (pair.Value != null)
                {
                    Destroy(pair.Value.gameObject);
                }
            }

            _players.Clear();
        }

        /// <summary>
        /// Убирает из словаря записи, чьи объекты уничтожены сменой сцены.
        /// </summary>
        private void PruneDestroyed()
        {
            _purgeBuffer.Clear();
            foreach (KeyValuePair<ushort, RemotePlayer> pair in _players)
            {
                if (pair.Value == null)
                {
                    _purgeBuffer.Add(pair.Key);
                }
            }

            foreach (ushort playerId in _purgeBuffer)
            {
                _players.Remove(playerId);
                Log.LogDebug($"[PlayerSync] Клон id={playerId} уничтожен сценой — исключаю из реестра.");
            }
        }

        // ------------------------------------------------------------------
        // Трансформация / анимация / действие
        // ------------------------------------------------------------------

        /// <summary>
        /// Обработка PlayerTransformPacket.
        /// Хост: применяет к своему клону отправителя (НЕ к реальному игроку) и ретранслирует остальным
        /// с авторитетным PlayerId. Клиент: применяет к RemotePlayer с интерполяцией.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет трансформации.</param>
        private void HandleTransform(NetPeer sender, PlayerTransformPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || sender == null)
            {
                return;
            }

            if (net.Role == NetworkRole.Host)
            {
                ushort authoritativeId = PlayerIdFromPeerId(sender.GetPeerId());
                RemotePlayer remote;
                if (!_players.TryGetValue(authoritativeId, out remote) || remote == null)
                {
                    Log.LogDebug($"[PlayerSync] Transform от пира {sender.GetPeerId()} до handshake — игнорирую.");
                    return;
                }

                remote.ApplyTransform(packet.Position, packet.Yaw, packet.Tick);

                _writer.Reset();
                new PlayerTransformPacket(authoritativeId, packet.Position, packet.Yaw, packet.Tick).Serialize(_writer);
                net.SendToAllExcept(sender, _writer, DeliveryMethod.Sequenced);
                return;
            }

            if (net.Role == NetworkRole.Client && sender == net.ServerPeer && packet.PlayerId != _localPlayerId)
            {
                RemotePlayer remote;
                if (_players.TryGetValue(packet.PlayerId, out remote) && remote != null)
                {
                    remote.ApplyTransform(packet.Position, packet.Yaw, packet.Tick);
                }
                else
                {
                    Log.LogDebug($"[PlayerSync] Transform для неизвестного id={packet.PlayerId} — жду PlayerSpawn.");
                }
            }
        }

        /// <summary>
        /// Обработка PlayerAnimationPacket (аналогично трансформации: хост — клон + ретрансляция, клиент — клон).
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет анимации.</param>
        private void HandleAnimation(NetPeer sender, PlayerAnimationPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || sender == null)
            {
                return;
            }

            if (net.Role == NetworkRole.Host)
            {
                ushort authoritativeId = PlayerIdFromPeerId(sender.GetPeerId());
                RemotePlayer remote;
                if (!_players.TryGetValue(authoritativeId, out remote) || remote == null)
                {
                    return;
                }

                remote.ApplyAnimation(packet);

                _writer.Reset();
                new PlayerAnimationPacket(authoritativeId, packet.AnimState, packet.Speed, packet.IsSitting, packet.SittingPcId).Serialize(_writer);
                net.SendToAllExcept(sender, _writer, DeliveryMethod.Sequenced);
                return;
            }

            if (net.Role == NetworkRole.Client && sender == net.ServerPeer && packet.PlayerId != _localPlayerId)
            {
                RemotePlayer remote;
                if (_players.TryGetValue(packet.PlayerId, out remote) && remote != null)
                {
                    remote.ApplyAnimation(packet);
                }
            }
        }

        /// <summary>
        /// Обработка PlayerStatePacket (сесть/встать/взаимодействие).
        /// Хост применяет к клону и ретранслирует; клиент применяет к клону.
        /// TODO: валидация действий на хосте (занятость ПК и т.п.) — Блок мира/экономики.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет состояния.</param>
        private void HandleState(NetPeer sender, PlayerStatePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || sender == null)
            {
                return;
            }

            if (net.Role == NetworkRole.Host)
            {
                ushort authoritativeId = PlayerIdFromPeerId(sender.GetPeerId());
                RemotePlayer remote;
                if (!_players.TryGetValue(authoritativeId, out remote) || remote == null)
                {
                    return;
                }

                remote.ApplyState(packet);
                Log.LogDebug($"[PlayerSync] PlayerState от id={authoritativeId}: action={packet.ActionType} target={packet.TargetNetId}.");

                _writer.Reset();
                new PlayerStatePacket(authoritativeId, packet.ActionType, packet.TargetNetId, packet.TargetPos).Serialize(_writer);
                net.SendToAllExcept(sender, _writer, DeliveryMethod.ReliableOrdered);
                return;
            }

            if (net.Role == NetworkRole.Client && sender == net.ServerPeer && packet.PlayerId != _localPlayerId)
            {
                RemotePlayer remote;
                if (_players.TryGetValue(packet.PlayerId, out remote) && remote != null)
                {
                    remote.ApplyState(packet);
                }
            }
        }

        // ------------------------------------------------------------------
        // Чат / Ping / Disconnect
        // ------------------------------------------------------------------

        /// <summary>
        /// Обработка ChatMessagePacket. Хост подменяет отправителя авторитетным id/именем,
        /// ретранслирует остальным и сам вызывает событие; клиент только вызывает событие.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет сообщения.</param>
        private void HandleChatMessage(NetPeer sender, ChatMessagePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || sender == null)
            {
                return;
            }

            ModConfig config = InternetCafeMPPlugin.ModSettings;
            if (config != null && !config.ChatEnabled.Value)
            {
                Log.LogDebug("[PlayerSync] Чат отключён в конфиге — сообщение проигнорировано.");
                return;
            }

            if (net.Role == NetworkRole.Host)
            {
                ushort authoritativeId = PlayerIdFromPeerId(sender.GetPeerId());
                string authorName = packet.SenderName;
                RemotePlayer remote;
                if (_players.TryGetValue(authoritativeId, out remote) && remote != null)
                {
                    authorName = remote.PlayerName;
                }

                ChatMessagePacket relayed = new ChatMessagePacket(authoritativeId, authorName, packet.Text, packet.Timestamp);
                _writer.Reset();
                relayed.Serialize(_writer);
                net.SendToAllExcept(sender, _writer, DeliveryMethod.ReliableOrdered);
                ChatMessageReceived?.Invoke(relayed);
                return;
            }

            if (net.Role == NetworkRole.Client && sender == net.ServerPeer)
            {
                ChatMessageReceived?.Invoke(packet);
            }
        }

        /// <summary>
        /// Обработка Ping: отвечает Pong с эхом sequence/sendTime.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет ping.</param>
        private void HandlePing(NetPeer sender, PingPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || sender == null)
            {
                return;
            }

            bool valid = net.Role == NetworkRole.Host || (net.Role == NetworkRole.Client && sender == net.ServerPeer);
            if (!valid)
            {
                return;
            }

            _writer.Reset();
            new PongPacket(packet.Sequence, packet.SendTime, NowMs).Serialize(_writer);
            net.SendToPeer(sender, _writer, DeliveryMethod.Unreliable);
        }

        /// <summary>
        /// Обработка Pong: RTT = now - EchoSendTime.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет pong.</param>
        private void HandlePong(NetPeer sender, PongPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || sender == null)
            {
                return;
            }

            bool valid = net.Role == NetworkRole.Host || (net.Role == NetworkRole.Client && sender == net.ServerPeer);
            if (!valid)
            {
                return;
            }

            RttMs = (int)(NowMs - packet.EchoSendTime);
            if (RttMs < 0)
            {
                RttMs = 0;
            }
        }

        /// <summary>
        /// Обработка DisconnectPacket: если вышел конкретный игрок — удаляем клона;
        /// если хост завершает сессию (клиент) — удаляем всех клонов.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет отключения.</param>
        private void HandleDisconnect(NetPeer sender, DisconnectPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || sender == null)
            {
                return;
            }

            bool fromServer = net.Role == NetworkRole.Client && sender == net.ServerPeer;
            if (fromServer && (packet.PlayerId == HostPlayerId || packet.PlayerId == _localPlayerId))
            {
                Log.LogWarning($"[PlayerSync] Хост завершает сессию: {packet.Reason}. Удаляю всех клонов.");
                DespawnAll();
                return;
            }

            // На хосте PlayerId из пакета клиента не доверяем — берём авторитетный по отправителю.
            ushort targetId = net.Role == NetworkRole.Host ? PlayerIdFromPeerId(sender.GetPeerId()) : packet.PlayerId;
            if (Despawn(targetId, net.Role == NetworkRole.Host, 0))
            {
                Log.LogInfo($"[PlayerSync] Игрок id={targetId} отключился: {packet.Reason}.");
            }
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

            net.OnConnectedToServer += HandleConnectedToServer;
            net.OnPeerJoined += HandlePeerJoined;
            net.OnPeerLeft += HandlePeerLeft;
            net.OnDisconnectedFromServer += HandleDisconnectedFromServer;
            _networkSubscribed = true;
        }

        /// <summary>
        /// Клиент: транспортное подключение прошло — отправляем HandshakeRequest.
        /// </summary>
        private void HandleConnectedToServer()
        {
            _handshakeSent = false;
            _handshakeDone = false;
            NetworkManager net = NetworkManager.Instance;
            if (net != null && net.Role == NetworkRole.Client)
            {
                SendHandshakeRequest(net);
            }
        }

        /// <summary>
        /// Хост: пир подключился на транспортном уровне. Спавн — только после HandshakeRequest.
        /// </summary>
        /// <param name="peerId">Id пира.</param>
        private void HandlePeerJoined(int peerId)
        {
            Log.LogDebug($"[PlayerSync] PeerConnected peerId={peerId} — жду HandshakeRequest.");
        }

        /// <summary>
        /// Хост: пир отключился — удаляем клона и рассылаем PlayerDespawn.
        /// </summary>
        /// <param name="peerId">Id пира.</param>
        private void HandlePeerLeft(int peerId)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host)
            {
                return;
            }

            ushort playerId = PlayerIdFromPeerId(peerId);
            if (Despawn(playerId, true, 0))
            {
                Log.LogInfo($"[PlayerSync] Игрок id={playerId} (peerId={peerId}) отключился — рассылаю PlayerDespawn.");
            }
        }

        /// <summary>
        /// Клиент: потеряно соединение с хостом — удаляем всех клонов и сбрасываем handshake.
        /// </summary>
        private void HandleDisconnectedFromServer()
        {
            Log.LogWarning("[PlayerSync] Соединение с хостом потеряно — удаляю всех клонов.");
            DespawnAll();
            ResetSessionState();
        }

        // ------------------------------------------------------------------
        // Update: клиент / хост
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиентский кадр: handshake (с повтором), отправка своей трансформации/анимации, Ping.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void UpdateClient(NetworkManager net)
        {
            if (net.ServerPeer == null || !net.ServerPeer.IsConnected())
            {
                return;
            }

            if (!_handshakeDone)
            {
                if (!_handshakeSent || unchecked(NowMs - _handshakeSentAtMs) > HandshakeRetryInterval * 1000f)
                {
                    SendHandshakeRequest(net);
                }

                return;
            }

            SendLocalTransformTick(net);
            SendLocalAnimationTick(net, false);
            SendPingTick(net);
        }

        /// <summary>
        /// Хостовый кадр: рассылка своей трансформации/анимации, Ping, периодическая сверка пиров.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void UpdateHost(NetworkManager net)
        {
            SendLocalTransformTick(net);
            SendLocalAnimationTick(net, false);
            SendPingTick(net);

            _reconcileAccumulator += Time.deltaTime;
            if (_reconcileAccumulator >= ReconcileInterval)
            {
                _reconcileAccumulator = 0f;
                ReconcilePeers(net);
            }
        }

        /// <summary>
        /// Отправляет HandshakeRequest хосту (ReliableOrdered).
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void SendHandshakeRequest(NetworkManager net)
        {
            _writer.Reset();
            new HandshakeRequestPacket(ProtocolVersion, GameObjects.LocalPlayerName, InternetCafeMPPlugin.PluginVersion).Serialize(_writer);
            if (net.SendToServer(_writer, DeliveryMethod.ReliableOrdered))
            {
                _handshakeSent = true;
                _handshakeSentAtMs = NowMs;
                Log.LogInfo($"[PlayerSync] HandshakeRequest отправлен (name='{GameObjects.LocalPlayerName}', протокол v{ProtocolVersion}).");
            }
        }

        /// <summary>Хост: когда последний раз отвечали на WorldRefreshRequest каждому пиру (peerId → мс), для защиты от спама.</summary>
        private static readonly Dictionary<int, long> LastWorldRefreshMs = new Dictionary<int, long>();

        /// <summary>Минимальный интервал между ответами одному клиенту на WorldRefreshRequest, мс.</summary>
        private const long WorldRefreshMinIntervalMs = 2000;

        /// <summary>
        /// Хост: клиент просит свежий снимок мира (подключился из меню → загрузил сохранение хоста; или периодическое
        /// самовосстановление). Отвечаем тем же набором, что новому клиенту: экономика, мир (мебель, ПК, время, прогресс),
        /// при «мир только что загрузился» — ещё и всех NPC.
        /// </summary>
        /// <param name="sender">Пир клиента.</param>
        /// <param name="packet">Пакет запроса (причина).</param>
        public static void OnWorldRefreshRequest(NetPeer sender, WorldRefreshRequestPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || sender == null || !sender.IsConnected())
            {
                return;
            }

            int peerId = sender.GetPeerId();
            long now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            long last;
            if (LastWorldRefreshMs.TryGetValue(peerId, out last) && now - last < WorldRefreshMinIntervalMs)
            {
                return; // слишком часто — клиент повторит сам
            }

            LastWorldRefreshMs[peerId] = now;
            if (ModLog.DebugEnabled)
            {
                Log.LogDebug($"[PlayerSync] WorldRefreshRequest от {sender.GetEndPointString()} (reason={packet.Reason}) — шлю снимки.");
            }

            EconomySyncHandler.SendSnapshotTo(sender);
            WorldSyncHandler.SendSnapshotTo(sender);
            if (packet.Reason == WorldRefreshRequestPacket.ReasonWorldLoaded)
            {
                NpcSyncHandler.SendAllNpcsTo(sender);
            }
        }

        /// <summary>
        /// Отправка своей позиции/поворота с частотой TransformSendRate (клиент — хосту, хост — всем).
        /// Состояние реального игрока хоста из сети никогда не меняется — только читается.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void SendLocalTransformTick(NetworkManager net)
        {
            _transformAccumulator += Time.deltaTime;
            if (_transformAccumulator < _sendInterval)
            {
                return;
            }

            _transformAccumulator %= _sendInterval;

            Transform local = GameObjects.LocalPlayer;
            if (local == null)
            {
                WarnLocalPlayerMissing();
                return;
            }

            Vector3 position = local.position;
            float yaw = local.eulerAngles.y;

            // Слаём только при реальном изменении; стоя на месте — heartbeat раз в TransformHeartbeatSeconds.
            bool moved = !_hasSentTransform || (position - _lastSentPosition).sqrMagnitude >= TransformMoveThreshold * TransformMoveThreshold;
            bool turned = !_hasSentTransform || Mathf.Abs(Mathf.DeltaAngle(_lastSentYaw, yaw)) >= TransformYawThreshold;
            if (!moved && !turned)
            {
                _transformIdleSeconds += _sendInterval;
                if (_transformIdleSeconds < TransformHeartbeatSeconds)
                {
                    return;
                }
            }

            _transformIdleSeconds = 0f;
            _lastSentPosition = position;
            _lastSentYaw = yaw;
            _hasSentTransform = true;
            _tick++;

            _writer.Reset();
            if (net.Role == NetworkRole.Client)
            {
                new PlayerTransformPacket(_localPlayerId, position, yaw, _tick).Serialize(_writer);
                net.SendToServer(_writer, DeliveryMethod.Sequenced);
            }
            else
            {
                new PlayerTransformPacket(HostPlayerId, position, yaw, _tick).Serialize(_writer);
                net.SendToAll(_writer, DeliveryMethod.Sequenced);
            }
        }

        /// <summary>
        /// Оценка и отправка локальной анимации: по изменению состояния либо fallback раз в 0.2 с.
        /// Скорость берётся из смещения реального игрока за кадр (сглаженная).
        /// TODO: проверить в DnSpy реальные флаги ходьбы/бега/приседания/сидения игрока.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        /// <param name="force">Отправить немедленно, даже если состояние не изменилось (прыжок/приседание).</param>
        private void SendLocalAnimationTick(NetworkManager net, bool force)
        {
            byte animState;
            byte speed;
            bool isSitting;
            ushort sittingTargetId;
            SampleLocalAnimation(out animState, out speed, out isSitting, out sittingTargetId);

            _animationAccumulator += Time.deltaTime;
            bool changed = animState != _lastSentAnimState
                           || isSitting != _lastSentSitting
                           || sittingTargetId != _lastSentSittingTargetId
                           || Mathf.Abs(speed - _lastSentSpeed) >= AnimationSpeedDelta;
            bool fallback = _animationAccumulator >= AnimationFallbackInterval;

            if (!force && !changed && !fallback)
            {
                return;
            }

            _animationAccumulator = 0f;
            _lastSentAnimState = animState;
            _lastSentSpeed = speed;
            _lastSentSitting = isSitting;
            _lastSentSittingTargetId = sittingTargetId;

            _writer.Reset();
            if (net.Role == NetworkRole.Client)
            {
                new PlayerAnimationPacket(_localPlayerId, animState, speed, isSitting, sittingTargetId).Serialize(_writer);
                net.SendToServer(_writer, DeliveryMethod.Sequenced);
            }
            else
            {
                new PlayerAnimationPacket(HostPlayerId, animState, speed, isSitting, sittingTargetId).Serialize(_writer);
                net.SendToAll(_writer, DeliveryMethod.Sequenced);
            }
        }

        /// <summary>
        /// Вычисляет состояние анимации локального игрока по скорости его смещения.
        /// </summary>
        /// <param name="animState">0=Idle, 1=Walk, 2=Run.</param>
        /// <param name="speed">Скорость, десятые м/с (0–255).</param>
        /// <param name="isSitting">Сидит ли (ставится SetLocalSitting).</param>
        /// <param name="sittingTargetId">NetId объекта, за которым сидит.</param>
        private void SampleLocalAnimation(out byte animState, out byte speed, out bool isSitting, out ushort sittingTargetId)
        {
            Transform local = GameObjects.LocalPlayer;
            float deltaTime = Time.deltaTime;

            if (local != null)
            {
                if (_hasLastLocalPosition && deltaTime > 0f)
                {
                    Vector3 instantVelocity = (local.position - _lastLocalPosition) / deltaTime;
                    _localVelocity = Vector3.Lerp(_localVelocity, instantVelocity, 0.35f);
                }

                _lastLocalPosition = local.position;
                _hasLastLocalPosition = true;
            }
            else
            {
                _localVelocity = Vector3.zero;
            }

            float metersPerSecond = new Vector3(_localVelocity.x, 0f, _localVelocity.z).magnitude;
            speed = (byte)Mathf.Clamp(Mathf.RoundToInt(metersPerSecond * 10f), 0, 255);
            animState = metersPerSecond < WalkThreshold
                ? (byte)PlayerAnimState.Idle
                : metersPerSecond < RunThreshold ? (byte)PlayerAnimState.Walk : (byte)PlayerAnimState.Run;

            isSitting = _localIsSitting;
            sittingTargetId = _localSittingTargetId;
        }

        /// <summary>
        /// Ping раз в секунду (клиент — хосту, хост — всем).
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void SendPingTick(NetworkManager net)
        {
            _pingAccumulator += Time.deltaTime;
            if (_pingAccumulator < PingInterval)
            {
                return;
            }

            _pingAccumulator = 0f;
            _pingSequence++;
            ushort senderId = net.Role == NetworkRole.Client ? _localPlayerId : HostPlayerId;

            _writer.Reset();
            new PingPacket(senderId, NowMs, _pingSequence).Serialize(_writer);
            if (net.Role == NetworkRole.Client)
            {
                net.SendToServer(_writer, DeliveryMethod.Unreliable);
            }
            else
            {
                net.SendToAll(_writer, DeliveryMethod.Unreliable);
            }
        }

        /// <summary>
        /// Хост: сверяет реестр клонов с подключёнными пирами. Если пир исчез без события — деспавн + broadcast.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void ReconcilePeers(NetworkManager net)
        {
            _purgeBuffer.Clear();
            foreach (KeyValuePair<ushort, RemotePlayer> pair in _players)
            {
                RemotePlayer remote = pair.Value;
                if (remote == null || remote.PeerId < 0)
                {
                    continue;
                }

                NetPeer peer = net.GetPeerById(remote.PeerId);
                if (peer == null)
                {
                    _purgeBuffer.Add(pair.Key);
                }
            }

            foreach (ushort playerId in _purgeBuffer)
            {
                Log.LogWarning($"[PlayerSync] Клиент id={playerId} исчез без PeerDisconnected — деспавн.");
                Despawn(playerId, true, 2);
            }
        }

        /// <summary>
        /// Сбрасывает состояние сессии (handshake, тики, накопители).
        /// </summary>
        private void ResetSessionState()
        {
            _handshakeSent = false;
            _handshakeDone = false;
            _handshakeSentAtMs = 0;
            _localPlayerId = HostPlayerId;
            _transformAccumulator = 0f;
            _animationAccumulator = 0f;
            _pingAccumulator = 0f;
            _reconcileAccumulator = 0f;
            _hasSentTransform = false;
            _transformIdleSeconds = 0f;
            _lastSentAnimState = 255;
            _localIsSitting = false;
            _localSittingTargetId = 0;
        }

        // ------------------------------------------------------------------
        // Вспомогательные
        // ------------------------------------------------------------------

        /// <summary>
        /// Хост: шлёт новому клиенту спавны всех уже присутствующих игроков (хост + остальные клиенты).
        /// Собственный спавн клиент не получает — он знает свой id из HandshakeResponse.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        /// <param name="target">Пир нового клиента.</param>
        /// <param name="excludePlayerId">PlayerId нового клиента.</param>
        private void SendExistingPlayersTo(NetworkManager net, NetPeer target, ushort excludePlayerId)
        {
            _writer.Reset();
            HostSpawnPacket().Serialize(_writer);
            net.SendToPeer(target, _writer, DeliveryMethod.ReliableOrdered);

            foreach (KeyValuePair<ushort, RemotePlayer> pair in _players)
            {
                if (pair.Key == excludePlayerId || pair.Value == null)
                {
                    continue;
                }

                _writer.Reset();
                SpawnPacketFor(pair.Value).Serialize(_writer);
                net.SendToPeer(target, _writer, DeliveryMethod.ReliableOrdered);
            }
        }

        /// <summary>
        /// PlayerSpawnPacket для хоста (PlayerId = 0) на текущей позиции реального игрока.
        /// </summary>
        /// <returns>Пакет спавна хоста.</returns>
        private static PlayerSpawnPacket HostSpawnPacket()
        {
            Transform local = GameObjects.LocalPlayer;
            Vector3 position = local != null ? local.position : Vector3.zero;
            float yaw = local != null ? local.eulerAngles.y : 0f;
            return new PlayerSpawnPacket(HostPlayerId, GameObjects.LocalPlayerName, position, yaw, true);
        }

        /// <summary>
        /// PlayerSpawnPacket для клона (его текущие цель/имя).
        /// </summary>
        /// <param name="remote">Клон игрока.</param>
        /// <returns>Пакет спавна.</returns>
        private static PlayerSpawnPacket SpawnPacketFor(RemotePlayer remote)
        {
            Vector3 position = remote.TargetPosition;
            float yaw = remote.TargetYaw;
            if (!remote.HasTarget)
            {
                position = remote.transform.position;
                yaw = remote.transform.eulerAngles.y;
            }

            return new PlayerSpawnPacket(remote.PlayerId, remote.PlayerName, position, yaw, remote.IsHost);
        }

        /// <summary>
        /// Стартовая позиция для клона нового клиента (до первого PlayerTransform).
        /// </summary>
        /// <returns>Позиция рядом с локальным игроком или ноль.</returns>
        private static Vector3 GetDefaultSpawnPosition()
        {
            Transform local = GameObjects.LocalPlayer;
            return local != null ? local.position + new Vector3(1.5f, 0f, 1.5f) : Vector3.zero;
        }

        /// <summary>
        /// Отображает peerId (NetPeer.Id на хосте) в клиентский PlayerId: peerId + 1.
        /// </summary>
        /// <param name="peerId">Id пира.</param>
        /// <returns>PlayerId клиента.</returns>
        private static ushort PlayerIdFromPeerId(int peerId)
        {
            return (ushort)(Mathf.Max(0, peerId) + 1);
        }

        /// <summary>
        /// Макс. игроков из конфига как byte для HandshakeResponse.
        /// </summary>
        /// <returns>Макс. игроков (1–255).</returns>
        private static byte GetMaxPlayersByte()
        {
            ModConfig config = InternetCafeMPPlugin.ModSettings;
            int maxPlayers = config != null ? config.MaxPlayers.Value : 4;
            return (byte)Mathf.Clamp(maxPlayers, 1, 255);
        }

        /// <summary>
        /// Частота отправки трансформации из конфига (Гц).
        /// </summary>
        /// <returns>Частота, Гц.</returns>
        private static int GetSendRateHz()
        {
            ModConfig config = InternetCafeMPPlugin.ModSettings;
            return config != null ? config.TransformSendRate.Value : 20;
        }

        /// <summary>
        /// Текущее время (мс, монотонное в рамках сессии).
        /// </summary>
        private static uint NowMs
        {
            get { return (uint)(Time.realtimeSinceStartup * 1000f); }
        }

        /// <summary>
        /// Время сервера с момента запуска обработчика (мс) для HandshakeResponse.
        /// </summary>
        private uint ServerTimeMs
        {
            get { return unchecked(NowMs - _sessionStartMs); }
        }

        /// <summary>
        /// Однократное предупреждение об отсутствии локального игрока (плейсхолдер).
        /// </summary>
        private void WarnLocalPlayerMissing()
        {
            if (_localPlayerWarned)
            {
                return;
            }

            _localPlayerWarned = true;
            Log.LogWarning("[PlayerSync] GameObjects.LocalPlayer не задан (плейсхолдер) — своя позиция не отправляется. TODO: проверить в DnSpy.");
        }
    }

    /// <summary>
    /// Доступ к реальным объектам игры без прямых ссылок на Assembly-CSharp.
    ///  - <see cref="LocalPlayer"/>: универсальный локатор (см. <see cref="Resolve"/>): точные кандидаты (PlayerController/…),
    ///    затем эвристика по подстроке, затем Camera.main → CharacterController / предок с Rigidbody|Animator, фолбэк — сама камера
    ///    (позиция = луч вниз до пола, yaw камеры). Возвращает Transform скрытого прокси, обновляемого раз в кадр.
    ///  - <see cref="LocalPlayerName"/>: конфиг Network/PlayerName → Steam persona name (Steamworks.NET, рефлексия) → «PlayerNNN».
    ///  - <see cref="PlayerPrefab"/>: шаблон модели из тела локального игрока (Instantiate корня, вырезаются камеры/коллайдеры/скрипты),
    ///    если найдено полное тело; иначе null — PlayerSyncHandler использует капсулу.
    /// TODO: проверить в DnSpy — при найденных реальных классах локатор можно заменить прямыми ссылками.
    /// </summary>
    internal static class GameObjects
    {
        /// <summary>Высота глаз, если луч до пола не попал, м.</summary>
        private const float EyeHeightFallback = 1.6f;

        /// <summary>Длина луча вниз от камеры до пола, м.</summary>
        private const float GroundProbeMeters = 3f;

        /// <summary>Повтор поиска игрока/шаблона, с.</summary>
        private const float RetrySeconds = 2f;

        /// <summary>Ограничение длины ника (пакеты/подписи).</summary>
        private const int MaxNameLength = 24;

        /// <summary>Имя по умолчанию (стабильное в рамках запуска).</summary>
        /// <summary>Сгенерированное запасное имя (создаётся один раз, лениво).</summary>
        private static string _fallbackName;

        /// <summary>Интервал предупреждений «игрок не найден», с.</summary>
        private const float NotFoundWarnIntervalSeconds = 10f;

        /// <summary>Время следующего предупреждения «игрок не найден» (unscaledTime).</summary>
        private static float _nextNotFoundWarnAt;

        /// <summary>Точные кандидаты класса локального игрока. TODO: проверить в DnSpy.</summary>
        private static readonly string[] PlayerComponentNames =
        {
            "PlayerController", "PlayerMovement", "FPSController", "FirstPersonController", "PlayerMotor", "PlayerManager",
            "Player", "CafePlayer", "PlayerCharacter", "PlayerBehaviour", "MovementController", "FirstPersonMovement", "PlayerLocomotion"
        };

        /// <summary>Подстроки-признаки класса игрока (эвристика). TODO: проверить в DnSpy.</summary>
        private static readonly string[] PlayerComponentHints = { "PlayerController", "PlayerMovement", "FirstPerson", "FPSController", "PlayerMotor" };

        /// <summary>Исключения эвристики (чужие «игроки»: NPC, ИИ, клоны).</summary>
        private static readonly string[] PlayerComponentExcludes = { "Remote", "Npc", "NPC", "AI", "Enemy", "Customer", "Camera" };

        private static Transform _source;
        private static bool _sourceIsCamera;
        private static string _sourceDescription = "не найден";
        private static float _nextResolveAt;
        private static int _lastFrame = -1;
        private static GameObject _proxyObject;
        private static Transform _proxy;

        private static string _name;
        private static bool _nameResolved;

        private static GameObject _playerTemplate;
        private static float _nextTemplateAttemptAt;

        /// <summary>Когда можно повторить поиск персонажа сцены для шаблона тела.</summary>
        private static float _nextHumanoidScanAt;

        /// <summary>
        /// Transform локального игрока (прокси). Позиция — у ног, yaw — тела. null только если прокси не создан.
        /// </summary>
        public static Transform LocalPlayer
        {
            get
            {
                RefreshProxy();
                return _proxy;
            }
        }

        /// <summary>
        /// Мир действительно загружен (мы в игре, а не в главном меню): локальный игрок найден НЕ через фолбэк на камеру.
        /// В меню персонажа нет и локатор останавливается на камере — это и есть признак «ещё не в игре».
        /// </summary>
        public static bool IsWorldSceneLoaded
        {
            get
            {
                RefreshProxy();
                return _source != null && !_sourceIsCamera;
            }
        }

        /// <summary>Описание источника (для логов/UI): «компонент PlayerController», «Camera.main (фолбэк)» и т.п.</summary>
        public static string LocalPlayerSource
        {
            get { return _sourceDescription; }
        }

        /// <summary>Реальный transform источника (тело или камера) или null.</summary>
        public static Transform ResolvedPlayerTransform
        {
            get
            {
                RefreshProxy();
                return _source;
            }
        }

        /// <summary>
        /// Имя локального игрока для HandshakeRequest / PlayerSpawn: конфиг Network/PlayerName → Steam persona name → «PlayerNNN».
        /// </summary>
        public static string LocalPlayerName
        {
            get
            {
                if (_nameResolved)
                {
                    return _name;
                }

                _nameResolved = true;
                string resolved = null;
                ModConfig config = InternetCafeMPPlugin.ModSettings;
                if (config != null && config.PlayerName != null)
                {
                    resolved = config.PlayerName.Value; // приоритет: имя из конфига
                }

                if (string.IsNullOrWhiteSpace(resolved))
                {
                    resolved = TryGetSteamPersonaName();
                }

                if (string.IsNullOrWhiteSpace(resolved))
                {
                    resolved = FallbackNameNNN();
                }

                resolved = resolved.Trim();
                _name = resolved.Length > MaxNameLength ? resolved.Substring(0, MaxNameLength) : resolved;
                return _name;
            }
        }

        /// <summary>
        /// Шаблон модели игрока для клонов (скрытый, DontDestroyOnLoad) или null — тогда капсула.
        /// </summary>
        public static GameObject PlayerPrefab
        {
            get { return BuildPlayerTemplate(); }
        }

        // ------------------------------------------------------------------
        // Прокси и локатор
        // ------------------------------------------------------------------

        /// <summary>
        /// Создаёт прокси и обновляет его позицию/yaw раз в кадр.
        /// </summary>
        private static void RefreshProxy()
        {
            if (_proxy == null)
            {
                _proxyObject = new GameObject("InternetCafeMP.LocalPlayerProxy");
                _proxyObject.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(_proxyObject);
                _proxy = _proxyObject.transform;
            }

            int frame = Time.frameCount;
            if (frame == _lastFrame)
            {
                return;
            }

            _lastFrame = frame;

            if (_source == null)
            {
                if (Time.unscaledTime < _nextResolveAt)
                {
                    return;
                }

                Resolve();
                if (_source == null)
                {
                    _nextResolveAt = Time.unscaledTime + RetrySeconds;
                    if (Time.unscaledTime >= _nextNotFoundWarnAt)
                    {
                        _nextNotFoundWarnAt = Time.unscaledTime + NotFoundWarnIntervalSeconds;
                        PlayerSyncHandler.Log.LogWarning("[GameObjects] Локальный игрок не найден (ни один кандидат класса, ни активная камера) — позиция/поворот не отправляются. Повтор каждые " + RetrySeconds.ToString("0") + " с; после загрузки сцены поиск продолжится.");
                    }

                    return;
                }
            }

            Vector3 position = _sourceIsCamera ? GroundPosition(_source.position) : _source.position;
            float yaw = _source.eulerAngles.y;
            _proxy.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
        }

        /// <summary>
        /// Поиск локального игрока: точные кандидаты → эвристика по подстроке → Camera.main и его предки → фолбэк (камера).
        /// </summary>
        private static void Resolve()
        {
            foreach (string typeName in PlayerComponentNames)
            {
                Type type = NpcGameBridge.FindMonoBehaviourType(typeName);
                Transform body = type != null ? FindBodyOfComponentType(type) : null;
                if (body != null)
                {
                    SetSource(body, false, "компонент " + type.FullName);
                    return;
                }
            }

            Type hinted = NpcGameBridge.FindMonoBehaviourTypeContaining(PlayerComponentHints, PlayerComponentExcludes);
            if (hinted != null)
            {
                Transform body = FindBodyOfComponentType(hinted);
                if (body != null)
                {
                    SetSource(body, false, "компонент (эвристика) " + hinted.FullName);
                    return;
                }
            }

            Camera camera = FindActiveCamera();
            if (camera == null)
            {
                return; // сцена ещё не загружена / нет камеры — попробуем через RetrySeconds
            }

            CharacterController controller = camera.GetComponentInParent<CharacterController>();
            if (controller != null)
            {
                SetSource(controller.transform, false, "Camera.main → CharacterController (" + controller.name + ")");
                return;
            }

            Transform cameraTransform = camera.transform;
            for (Transform current = cameraTransform.parent; current != null; current = current.parent)
            {
                if (current.GetComponent<Rigidbody>() != null || current.GetComponent<Animator>() != null || current.GetComponent<CharacterController>() != null)
                {
                    SetSource(current, false, "Camera.main → предок " + current.name);
                    return;
                }
            }

            Transform root = cameraTransform.root;
            if (root != cameraTransform && root.GetComponentInChildren<Animator>() != null)
            {
                SetSource(root, false, "Camera.main → root " + root.name);
                return;
            }

            SetSource(cameraTransform, true, "Camera.main (фолбэк: позиция — луч вниз до пола, yaw камеры)");
        }

        /// <summary>
        /// Camera.main, иначе первая активная включённая камера (предпочтение — с AudioListener в предках/потомках).
        /// </summary>
        /// <returns>Камера или null.</returns>
        private static Camera FindActiveCamera()
        {
            Camera main = Camera.main;
            if (main != null)
            {
                return main;
            }

            Camera fallback = null;
            foreach (Camera candidate in UnityEngine.Object.FindObjectsOfType<Camera>())
            {
                if (candidate == null || !candidate.enabled || !candidate.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (candidate.GetComponentInChildren<AudioListener>() != null || candidate.GetComponentInParent<AudioListener>() != null)
                {
                    return candidate;
                }

                if (fallback == null)
                {
                    fallback = candidate;
                }
            }

            return fallback;
        }

        /// <summary>
        /// Запоминает источник и пишет строку в лог (один раз на источник).
        /// </summary>
        private static void SetSource(Transform source, bool isCamera, string description)
        {
            _source = source;
            _sourceIsCamera = isCamera;
            _sourceDescription = description;
            PlayerSyncHandler.Log.LogInfo($"[GameObjects] Локальный игрок найден: {description}.");
        }

        /// <summary>
        /// Ищет активный объект с компонентом типа, похожий на тело игрока (сам или root с CharacterController/Rigidbody/Animator/Collider).
        /// </summary>
        private static Transform FindBodyOfComponentType(Type type)
        {
            UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(type);
            foreach (UnityEngine.Object item in found)
            {
                Component component = item as Component;
                if (component == null || !component.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (component.GetComponentInParent<RemotePlayer>() != null)
                {
                    continue;
                }

                Transform body = component.transform;
                if (LooksLikeBody(body))
                {
                    return body;
                }

                Transform root = body.root;
                if (root != body && LooksLikeBody(root))
                {
                    return root;
                }
            }

            return null;
        }

        /// <summary>
        /// Есть ли у объекта (или детей) признаки тела: CharacterController / Rigidbody / Animator / Collider.
        /// </summary>
        private static bool LooksLikeBody(Transform body)
        {
            return body != null
                   && (body.GetComponentInChildren<CharacterController>() != null
                       || body.GetComponentInChildren<Rigidbody>() != null
                       || body.GetComponentInChildren<Animator>() != null
                       || body.GetComponentInChildren<Collider>() != null);
        }

        /// <summary>
        /// Позиция у ног: луч вниз от точки (камеры) до пола, иначе минус высота глаз.
        /// </summary>
        private static Vector3 GroundPosition(Vector3 origin)
        {
            RaycastHit hit;
            if (Physics.Raycast(origin, Vector3.down, out hit, GroundProbeMeters, ~0, QueryTriggerInteraction.Ignore))
            {
                return hit.point;
            }

            return origin - Vector3.up * EyeHeightFallback;
        }

        // ------------------------------------------------------------------
        // Имя
        // ------------------------------------------------------------------

        /// <summary>
        /// Steam persona name через Steamworks.NET (рефлексия: тип Steamworks.SteamFriends, статический GetPersonaName()).
        /// </summary>
        /// <returns>Имя или null, если Steamworks недоступен/не инициализирован.</returns>
        /// <summary>
        /// Запасное имя «PlayerNNN» (одинаковое на всё время сессии).
        /// </summary>
        /// <returns>Имя.</returns>
        private static string FallbackNameNNN()
        {
            if (string.IsNullOrEmpty(_fallbackName))
            {
                _fallbackName = "Player" + UnityEngine.Random.Range(100, 999);
            }

            return _fallbackName;
        }

        private static string TryGetSteamPersonaName()
        {
            try
            {
                Type steamFriends = NpcGameBridge.FindGameType("SteamFriends");
                if (steamFriends == null || steamFriends.Namespace != "Steamworks")
                {
                    return null;
                }

                MethodInfo method = steamFriends.GetMethod("GetPersonaName", BindingFlags.Public | BindingFlags.Static);
                if (method == null)
                {
                    return null;
                }

                string name = method.Invoke(null, null) as string;
                return string.IsNullOrEmpty(name) || name == "unnamed" ? null : name;
            }
            catch (Exception ex)
            {
                PlayerSyncHandler.Log.LogDebug($"[GameObjects] Steam persona name недоступен: {ex.Message}");
                return null;
            }
        }

        // ------------------------------------------------------------------
        // Шаблон модели
        // ------------------------------------------------------------------

        /// <summary>
        /// Строит (один раз) скрытый шаблон из тела локального игрока. Неудача повторяется не чаще раза в RetrySeconds.
        /// </summary>
        /// <returns>Шаблон (неактивный) или null.</returns>
        private static GameObject BuildPlayerTemplate()
        {
            if (_playerTemplate != null)
            {
                return _playerTemplate;
            }

            if (Time.unscaledTime < _nextTemplateAttemptAt)
            {
                return null;
            }

            // 1) Тело локального игрока. В играх от первого лица в иерархии игрока часто есть только руки —
            //    тогда полноценного тела не получится, и пробуем другой источник (см. п. 2).
            Transform source = ResolvedPlayerTransform;
            if (_sourceIsCamera)
            {
                // От первого лица тела в иерархии камеры может не быть — пробуем корень иерархии камеры.
                Transform root = source != null ? source.root : null;
                source = root != source && LooksLikeBody(root) ? root : null;
            }

            if (source != null)
            {
                GameObject fromPlayer = BuildTemplateFrom(source.gameObject, "локальный игрок");
                if (fromPlayer != null)
                {
                    return fromPlayer;
                }
            }

            // 2) Полноценный персонаж сцены (NPC/посетитель/работник): у него есть всё тело с костями,
            //    поэтому клоны получаются нормальными людьми, а не капсулами.
            GameObject humanoid = FindSceneHumanoid();
            if (humanoid != null)
            {
                GameObject fromScene = BuildTemplateFrom(humanoid, "персонаж сцены");
                if (fromScene != null)
                {
                    return fromScene;
                }
            }

            _nextTemplateAttemptAt = Time.unscaledTime + (source == null ? RetrySeconds : 10f);
            return null;
        }

        /// <summary>
        /// Строит шаблон из указанного объекта: копия иерархии без камер, коллайдеров, физики, контроллеров и
        /// скриптов игры (остаются Animator и SkinnedMeshRenderer — по ним клоны двигаются и выглядят).
        /// Шаблон принимается, только если в нём есть «полное тело», а не одни конечности (руки от первого лица).
        /// </summary>
        /// <param name="source">Объект-источник: тело игрока или персонаж сцены.</param>
        /// <param name="description">Описание источника (для лога).</param>
        /// <returns>Шаблон (скрытый, DontDestroyOnLoad) или null, если источник не подошёл.</returns>
        private static GameObject BuildTemplateFrom(GameObject source, string description)
        {
            GameObject template = null;
            try
            {
                template = UnityEngine.Object.Instantiate(source);
                template.name = "InternetCafeMP.PlayerTemplate";

                foreach (Camera childCamera in template.GetComponentsInChildren<Camera>(true))
                {
                    UnityEngine.Object.Destroy(childCamera);
                }

                foreach (AudioListener listener in template.GetComponentsInChildren<AudioListener>(true))
                {
                    UnityEngine.Object.Destroy(listener);
                }

                foreach (Collider childCollider in template.GetComponentsInChildren<Collider>(true))
                {
                    UnityEngine.Object.Destroy(childCollider);
                }

                foreach (Rigidbody childRigidbody in template.GetComponentsInChildren<Rigidbody>(true))
                {
                    UnityEngine.Object.Destroy(childRigidbody);
                }

                foreach (CharacterController childController in template.GetComponentsInChildren<CharacterController>(true))
                {
                    UnityEngine.Object.Destroy(childController);
                }

                // Скрипты игры (в т.ч. NavMeshAgent — это Behaviour) на клоне не нужны, Animator оставляем для параметров.
                foreach (Behaviour behaviour in template.GetComponentsInChildren<Behaviour>(true))
                {
                    if (!(behaviour is Animator))
                    {
                        UnityEngine.Object.Destroy(behaviour);
                    }
                }

                int skinnedCount = 0;
                bool fullBody = false;
                foreach (SkinnedMeshRenderer skinned in template.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    skinnedCount++;
                    if (!IsLimbName(skinned.name))
                    {
                        fullBody = true;
                    }
                }

                if (!fullBody)
                {
                    UnityEngine.Object.Destroy(template);
                    PlayerSyncHandler.Log.LogInfo($"[GameObjects] {description} '{source.name}' не подходит как шаблон: полного тела нет (SkinnedMeshRenderer: {skinnedCount} — похоже, только руки).");
                    return null;
                }

                template.SetActive(false);
                template.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(template);
                _playerTemplate = template;
                PlayerSyncHandler.Log.LogInfo($"[GameObjects] Шаблон модели игрока построен из {description} '{source.name}' (SkinnedMeshRenderer: {skinnedCount}).");
                return template;
            }
            catch (Exception ex)
            {
                if (template != null)
                {
                    UnityEngine.Object.Destroy(template);
                }

                PlayerSyncHandler.Log.LogDebug($"[GameObjects] BuildTemplateFrom({description}): {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Ищет в сцене полноценного персонажа для шаблона: объект с Animator и SkinnedMeshRenderer,
        /// у которого достаточно костей (не отдельная конечность). Приоритет — гуманоидный риг (avatar.isHuman),
        /// затем — наибольшее число костей. Свои объекты (клоны, шаблоны, прокси мода) не рассматриваются.
        /// </summary>
        /// <returns>GameObject персонажа или null, если в сцене никого подходящего нет.</returns>
        private static GameObject FindSceneHumanoid()
        {
            if (Time.unscaledTime < _nextHumanoidScanAt)
            {
                return null;
            }

            _nextHumanoidScanAt = Time.unscaledTime + 2f;

            GameObject best = null;
            int bestScore = 0;
            int bestBones = 0;

            foreach (Animator animator in UnityEngine.Object.FindObjectsOfType<Animator>())
            {
                if (animator == null)
                {
                    continue;
                }

                GameObject candidate = animator.gameObject;
                if (candidate == null || !candidate.activeInHierarchy || IsOurObject(candidate))
                {
                    continue;
                }

                int bones = 0;
                bool fullBody = false;
                foreach (SkinnedMeshRenderer skinned in candidate.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (skinned == null || skinned.sharedMesh == null)
                    {
                        continue;
                    }

                    bones += skinned.bones != null ? skinned.bones.Length : 0;
                    if (!IsLimbName(skinned.name))
                    {
                        fullBody = true;
                    }
                }

                if (!fullBody || bones < 10)
                {
                    continue;
                }

                int score = bones + (animator.avatar != null && animator.avatar.isHuman ? 1000 : 0) + HumanNameBonus(candidate.name);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestBones = bones;
                    best = candidate;
                }
            }

            if (best != null)
            {
                PlayerSyncHandler.Log.LogInfo($"[GameObjects] В качестве шаблона тела выбран персонаж сцены '{best.name}' (костей: {bestBones}).");
            }

            return best;
        }

        /// <summary>
        /// Бонус за «человеческое» имя объекта: персонажи сцены обычно называются Customer/Npc/Worker/Player…,
        /// а случайно подходящие под критерии объекты (двери, техника с аниматором) — иначе.
        /// </summary>
        /// <param name="objectName">Имя объекта сцены.</param>
        /// <returns>Бонус к оценке (0 или 100).</returns>
        private static int HumanNameBonus(string objectName)
        {
            if (string.IsNullOrEmpty(objectName))
            {
                return 0;
            }

            string lower = objectName.ToLowerInvariant();
            string[] hints = { "customer", "npc", "worker", "player", "character", "human", "visitor", "client", "man", "woman", "girl" };
            foreach (string hint in hints)
            {
                if (lower.IndexOf(hint, StringComparison.Ordinal) >= 0)
                {
                    return 100;
                }
            }

            return 0;
        }

        /// <summary>
        /// Проверяет, что объект создан модом (клоны игроков/NPC, шаблон, прокси локального игрока) —
        /// такие объекты нельзя использовать как шаблон тела.
        /// </summary>
        /// <param name="go">Проверяемый объект.</param>
        /// <returns>true, если это объект мода.</returns>
        private static bool IsOurObject(GameObject go)
        {
            string objectName = go.name ?? string.Empty;
            if (objectName.StartsWith("InternetCafeMP", StringComparison.Ordinal)
                || objectName.StartsWith("RemotePlayer_", StringComparison.Ordinal)
                || objectName.StartsWith("RemoteNpc", StringComparison.Ordinal))
            {
                return true;
            }

            foreach (Component component in go.GetComponents<Component>())
            {
                if (component != null && component.GetType().Namespace == "InternetCafeMP")
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Похоже ли имя рендерера на руки/оружие от первого лица (не тело).
        /// </summary>
        private static bool IsLimbName(string rendererName)
        {
            string lower = (rendererName ?? string.Empty).ToLowerInvariant();
            return lower.Contains("arm") || lower.Contains("hand") || lower.Contains("fp_") || lower.Contains("fparm") || lower == "fp";
        }
    }
}
