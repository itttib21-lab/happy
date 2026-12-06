using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using BepInEx.Logging;
using LiteNetLib;
using LiteNetLib.Utils;

namespace InternetCafeMP
{
    /// <summary>
    /// Роль локального игрока в сетевой сессии.
    /// </summary>
    public enum NetworkRole
    {
        /// <summary>
        /// Сеть не запущена.
        /// </summary>
        None = 0,

        /// <summary>
        /// Локальный игрок является хостом (сервером).
        /// </summary>
        Host = 1,

        /// <summary>
        /// Локальный игрок является клиентом.
        /// </summary>
        Client = 2
    }

    /// <summary>
    /// Менеджер сети на LiteNetLib (UDP, Client-Server, Listen Server).
    /// Отвечает за запуск Host/Client, отправку пакетов и маршрутизацию входящих событий.
    /// Все обработчики LiteNetLib только складывают события в очередь,
    /// обработка происходит в PollEvents() из главного потока Unity.
    /// </summary>
    public class NetworkManager
    {
        /// <summary>
        /// Экземпляр менеджера (singleton) для доступа из других модулей.
        /// </summary>
        public static NetworkManager Instance { get; private set; }

        /// <summary>
        /// Ключ подключения LiteNetLib: клиент передаёт его в <c>Connect</c>, хост сверяет в <c>AcceptIfKey</c>.
        /// Единственный источник ключа в моде — на хосте и клиенте он всегда одинаков.
        /// </summary>
        public const string ConnectionKey = "InternetCafeMP";

        /// <summary>
        /// Человекочитаемое описание последнего разрыва связи или неудачной попытки подключения
        /// (для журнала в окне мода и для BepInEx/LogOutput.log).
        /// </summary>
        public string LastDisconnectDescription { get; private set; }

        /// <summary>
        /// Текущая роль в сессии (None / Host / Client).
        /// </summary>
        public NetworkRole Role { get; private set; } = NetworkRole.None;

        /// <summary>
        /// Пир сервера (доступен только у клиента после подключения).
        /// </summary>
        public NetPeer ServerPeer { get; private set; }

        /// <summary>
        /// Событие успешного подключения клиента к серверу.
        /// </summary>
        public event Action OnConnectedToServer;

        /// <summary>
        /// Событие отключения клиента от сервера.
        /// </summary>
        public event Action OnDisconnectedFromServer;

        /// <summary>
        /// Событие подключения нового пира к хосту (аргумент — peerId).
        /// </summary>
        public event Action<int> OnPeerJoined;

        /// <summary>
        /// Событие отключения пира от хоста (аргумент — peerId).
        /// </summary>
        public event Action<int> OnPeerLeft;

        /// <summary>
        /// Внутренний менеджер LiteNetLib.
        /// </summary>
        private NetManager _netManager;

        /// <summary>
        /// Слушатель событий LiteNetLib.
        /// </summary>
        private EventBasedNetListener _listener;

        /// <summary>
        /// Список подключённых пиров (у хоста).
        /// </summary>
        private readonly List<NetPeer> _connectedPeers = new List<NetPeer>();

        /// <summary>
        /// Очередь событий сети для обработки в главном потоке Unity.
        /// </summary>
        private readonly ConcurrentQueue<QueuedEvent> _eventQueue = new ConcurrentQueue<QueuedEvent>();

        /// <summary>
        /// Конфигурация мода.
        /// </summary>
        private readonly ModConfig _config;

        /// <summary>
        /// Логгер BepInEx.
        /// </summary>
        private readonly ManualLogSource _logger;

        /// <summary>
        /// Маршрутизатор входящих пакетов.
        /// </summary>
        private readonly PacketRouter _router;

        /// <summary>
        /// Создаёт менеджер сети и регистрирует singleton.
        /// </summary>
        /// <param name="config">Конфигурация мода.</param>
        /// <param name="logger">Логгер BepInEx.</param>
        /// <exception cref="ArgumentNullException">Если config или logger равен null.</exception>
        public NetworkManager(ModConfig config, ManualLogSource logger)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            if (Instance != null && Instance != this)
            {
                _logger.LogWarning("[NetworkManager] Обнаружен второй экземпляр, перезаписываю Instance.");
            }

            Instance = this;
            _router = new PacketRouter(logger);
            NetDebug.Logger = new LiteNetLogger(logger);
        }

        /// <summary>
        /// Адаптер NetDebug.Logger → BepInEx ManualLogSource: подробные сообщения LiteNetLib (таймауты, refuse, payload too big)
        /// попадают в BepInEx/LogOutput.log. Потокобезопасно: WriteNet вызывается из сетевого потока LiteNetLib.
        /// </summary>
        private sealed class LiteNetLogger : INetLogger
        {
            private readonly ManualLogSource _log;

            /// <summary>
            /// Создаёт адаптер.
            /// </summary>
            /// <param name="log">Логгер BepInEx.</param>
            public LiteNetLogger(ManualLogSource log)
            {
                _log = log;
            }

            /// <summary>
            /// WriteNet: уровень → метод BepInEx. Trace форматируется только при включённом Debug
            /// (LiteNetLib вызывает WriteNet часто; string.Format «впустую» — лишний мусор для GC).
            /// </summary>
            public void WriteNet(NetLogLevel level, string str, params object[] args)
            {
                if (_log == null)
                {
                    return;
                }

                if (level == NetLogLevel.Trace && !ModLog.DebugEnabled)
                {
                    return;
                }

                string message = "[LiteNetLib] " + (args != null && args.Length > 0 ? string.Format(str, args) : str);
                if (level == NetLogLevel.Error)
                {
                    _log.LogError(message);
                }
                else if (level == NetLogLevel.Warning)
                {
                    _log.LogWarning(message);
                }
                else if (level == NetLogLevel.Info)
                {
                    _log.LogInfo(message);
                }
                else
                {
                    _log.LogDebug(message);
                }
            }
        }

        /// <summary>
        /// Запускает хост на указанном порту.
        /// </summary>
        /// <param name="port">Порт UDP (по умолчанию 7777).</param>
        /// <returns>true если хост запущен, иначе false.</returns>
        public bool StartHost(int port)
        {
            if (Role != NetworkRole.None)
            {
                Stop();
            }

            _listener = new EventBasedNetListener();
            SubscribeListener();

            _netManager = new NetManager(_listener);
            _netManager.DisconnectTimeout = 5000;
            _netManager.ReconnectDelay = 500;
            _netManager.UnconnectedMessagesEnabled = false;
            _netManager.BroadcastReceiveEnabled = false;
            _netManager.NatPunchEnabled = false;

            bool started = _netManager.Start(port);
            if (!started)
            {
                _logger.LogError($"[NetworkManager] Не удалось запустить Host на порту {port}.");
                Cleanup();
                return false;
            }

            Role = NetworkRole.Host;
            _connectedPeers.Clear();
            LastDisconnectDescription = null;
            _logger.LogInfo($"[NetworkManager] Host запущен: порт {port} (сокет слушает {_netManager.LocalPort}), ключ \"{ConnectionKey}\", максимум игроков {_config.MaxPlayers.Value}.");
            return true;
        }

        /// <summary>
        /// Подключается к хосту по IP и порту.
        /// </summary>
        /// <param name="ip">IP хоста (Radmin VPN, вид 26.x.x.x).</param>
        /// <param name="port">Порт хоста.</param>
        /// <returns>true если попытка подключения запущена, иначе false.</returns>
        public bool StartClient(string ip, int port)
        {
            if (string.IsNullOrWhiteSpace(ip))
            {
                _logger.LogError("[NetworkManager] StartClient: IP пустой.");
                return false;
            }

            if (Role != NetworkRole.None)
            {
                Stop();
            }

            _listener = new EventBasedNetListener();
            SubscribeListener();

            _netManager = new NetManager(_listener);
            _netManager.DisconnectTimeout = 5000;
            _netManager.ReconnectDelay = 500;
            _netManager.UnconnectedMessagesEnabled = false;
            _netManager.BroadcastReceiveEnabled = false;
            _netManager.NatPunchEnabled = false;

            bool started = _netManager.Start();
            if (!started)
            {
                _logger.LogError("[NetworkManager] Не удалось запустить Client (NetManager.Start).");
                Cleanup();
                return false;
            }

            Role = NetworkRole.Client;
            ServerPeer = null;
            LastDisconnectDescription = null;
            _netManager.Connect(ip, port, ConnectionKey);
            _logger.LogInfo($"[NetworkManager] Подключение к {ip}:{port}...");
            return true;
        }

        /// <summary>
        /// Корректно останавливает сеть (Host или Client).
        /// </summary>
        public void Stop()
        {
            if (_netManager != null)
            {
                _logger.LogInfo($"[NetworkManager] Остановка сети (Role={Role}).");
                _netManager.Stop();
            }

            Cleanup();
            _logger.LogInfo("[NetworkManager] Сеть остановлена.");
        }

        /// <summary>
        /// Алиас для Stop() — совместимость с Plugin.OnDestroy().
        /// </summary>
        public void Disconnect()
        {
            Stop();
        }

        /// <summary>
        /// Отправляет пакет на сервер (только у клиента).
        /// </summary>
        /// <param name="writer">Заполненный writer с пакетом.</param>
        /// <param name="method">Метод доставки LiteNetLib.</param>
        /// <returns>true если пакет отправлен, иначе false.</returns>
        public bool SendToServer(NetDataWriter writer, DeliveryMethod method)
        {
            if (writer == null)
            {
                _logger.LogWarning("[NetworkManager] SendToServer: writer null.");
                return false;
            }

            if (Role != NetworkRole.Client || ServerPeer == null || !ServerPeer.IsConnected())
            {
                _logger.LogWarning("[NetworkManager] SendToServer: нет подключения к серверу.");
                return false;
            }

            bool sent = ServerPeer.TrySend(writer, method); // NetPeer.Send возвращает void (LiteNetLib 1.3.5)
            if (ModLog.DebugEnabled) _logger.LogDebug($"[NetworkManager] C->S отправлен пакет ({writer.Length} б, {method}).");
            return sent;
        }

        /// <summary>
        /// Рассылает пакет всем подключённым клиентам (только у хоста).
        /// </summary>
        /// <param name="writer">Заполненный writer с пакетом.</param>
        /// <param name="method">Метод доставки LiteNetLib.</param>
        public void SendToAll(NetDataWriter writer, DeliveryMethod method)
        {
            if (writer == null)
            {
                _logger.LogWarning("[NetworkManager] SendToAll: writer null.");
                return;
            }

            if (Role != NetworkRole.Host)
            {
                _logger.LogWarning("[NetworkManager] SendToAll: вызывался не у хоста.");
                return;
            }

            int sentCount = 0;
            foreach (NetPeer peer in _connectedPeers)
            {
                if (peer != null && peer.IsConnected())
                {
                    peer.Send(writer, method);
                    sentCount++;
                }
            }

            if (ModLog.DebugEnabled) _logger.LogDebug($"[NetworkManager] S->C broadcast ({writer.Length} б, {method}) -> {sentCount} пиров.");
        }

        /// <summary>
        /// Отправляет пакет конкретному пиру (Host → клиент или Client → сервер).
        /// </summary>
        /// <param name="peer">Пир-получатель.</param>
        /// <param name="writer">Заполненный writer с пакетом.</param>
        /// <param name="method">Метод доставки LiteNetLib.</param>
        /// <returns>true если пакет отправлен, иначе false.</returns>
        public bool SendToPeer(NetPeer peer, NetDataWriter writer, DeliveryMethod method)
        {
            if (writer == null)
            {
                _logger.LogWarning("[NetworkManager] SendToPeer: writer null.");
                return false;
            }

            if (peer == null || !peer.IsConnected())
            {
                _logger.LogWarning($"[NetworkManager] SendToPeer: пир не подключён ({peer.GetEndPointString()}).");
                return false;
            }

            bool sent = peer.TrySend(writer, method);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[NetworkManager] Пакет ({writer.Length} б, {method}) -> {peer.GetEndPointString()} sent={sent}.");
            return sent;
        }

        /// <summary>
        /// Рассылает пакет всем подключённым клиентам, кроме exclude (только у хоста).
        /// Используется для ретрансляции: автор пакета не получает его обратно.
        /// </summary>
        /// <param name="exclude">Пир, которому пакет отправлять не нужно (может быть null).</param>
        /// <param name="writer">Заполненный writer с пакетом.</param>
        /// <param name="method">Метод доставки LiteNetLib.</param>
        public void SendToAllExcept(NetPeer exclude, NetDataWriter writer, DeliveryMethod method)
        {
            if (writer == null)
            {
                _logger.LogWarning("[NetworkManager] SendToAllExcept: writer null.");
                return;
            }

            if (Role != NetworkRole.Host)
            {
                _logger.LogWarning("[NetworkManager] SendToAllExcept: вызывался не у хоста.");
                return;
            }

            int sentCount = 0;
            foreach (NetPeer peer in _connectedPeers)
            {
                if (peer == null || peer == exclude || !peer.IsConnected())
                {
                    continue;
                }

                if (peer.TrySend(writer, method))
                {
                    sentCount++;
                }
            }

            if (ModLog.DebugEnabled) _logger.LogDebug($"[NetworkManager] S->C relay ({writer.Length} б, {method}) -> {sentCount} пиров (кроме {exclude.GetEndPointString()}).");
        }

        /// <summary>
        /// Возвращает подключённый пир по его Id (только у хоста).
        /// </summary>
        /// <param name="peerId">Id пира (NetPeer.Id).</param>
        /// <returns>Подключённый пир или null.</returns>
        public NetPeer GetPeerById(int peerId)
        {
            if (Role != NetworkRole.Host || _netManager == null)
            {
                return null;
            }

            NetPeer peer = _netManager.GetPeerById(peerId);
            return peer != null && peer.IsConnected() ? peer : null;
        }

        /// <summary>
        /// Опрос событий LiteNetLib. Вызывается из Plugin.Update() в главном потоке Unity.
        /// Сначала PollEvents LiteNetLib, затем обработка очереди.
        /// </summary>
        public void PollEvents()
        {
            if (_netManager != null)
            {
                _netManager.PollEvents();
            }

            while (_eventQueue.TryDequeue(out QueuedEvent evt))
            {
                ProcessEvent(evt);
            }

            SaveSyncHandler.Update(); // хост: докидываем чанки файла мира клиентам
        }

        /// <summary>
        /// Подписывает обработчики на события listener.
        /// </summary>
        private void SubscribeListener()
        {
            _listener.ConnectionRequestEvent += OnConnectionRequest; // без этого хост не отвечает клиентам
            _listener.PeerConnectedEvent += OnPeerConnected;
            _listener.PeerDisconnectedEvent += OnPeerDisconnected;
            _listener.NetworkReceiveEvent += OnNetworkReceive;
            _listener.NetworkErrorEvent += OnNetworkError;
        }

        /// <summary>
        /// Отписывает обработчики и очищает состояние.
        /// </summary>
        private void Cleanup()
        {
            if (_listener != null)
            {
                _listener.ConnectionRequestEvent -= OnConnectionRequest;
                _listener.PeerConnectedEvent -= OnPeerConnected;
                _listener.PeerDisconnectedEvent -= OnPeerDisconnected;
                _listener.NetworkReceiveEvent -= OnNetworkReceive;
                _listener.NetworkErrorEvent -= OnNetworkError;
                _listener = null;
            }

            SaveSyncHandler.Reset();
            _netManager = null;
            ServerPeer = null;
            Role = NetworkRole.None;
            _connectedPeers.Clear();

            while (_eventQueue.TryDequeue(out _)) { }
        }

        /// <summary>
        /// Обработчик подключения пира (LiteNetLib). Только ставит в очередь.
        /// </summary>
        /// <param name="peer">Подключившийся пир.</param>
        private void OnPeerConnected(NetPeer peer)
        {
            _eventQueue.Enqueue(new QueuedEvent
            {
                Type = EventType.PeerConnected,
                Peer = peer
            });
        }

        /// <summary>
        /// Обработчик входящего запроса на подключение (значим только у хоста).
        /// Критично: в LiteNetLib 1.x <see cref="EventBasedNetListener.OnConnectionRequest"/> вызывает
        /// <c>ConnectionRequestEvent</c> только если на него кто-то подписан, иначе запрос молча выбрасывается —
        /// клиент не получает ни подтверждения, ни отказа и ждёт до таймаута («хост не ответил»).
        /// Метод вызывается из <c>PollEvents()</c>, то есть в главном потоке Unity.
        /// </summary>
        /// <param name="request">Запрос на подключение от удалённого пира.</param>
        private void OnConnectionRequest(ConnectionRequest request)
        {
            if (request == null)
            {
                return;
            }

            string remote = request.RemoteEndPoint != null ? request.RemoteEndPoint.ToString() : "?";

            if (Role != NetworkRole.Host)
            {
                _logger.LogWarning($"[NetworkManager] Запрос на подключение от {remote} отклонён: мы не хост (Role={Role}).");
                request.Reject();
                return;
            }

            int maxClients = Math.Max(0, _config.MaxPlayers.Value - 1);
            if (_connectedPeers.Count >= maxClients)
            {
                _logger.LogWarning($"[NetworkManager] Запрос от {remote} отклонён: лимит игроков {_config.MaxPlayers.Value} (уже клиентов: {_connectedPeers.Count}).");
                request.Reject();
                return;
            }

            NetPeer peer = request.AcceptIfKey(ConnectionKey);
            if (peer == null)
            {
                _logger.LogWarning($"[NetworkManager] Запрос от {remote} отклонён: ключ не \"{ConnectionKey}\" (другой мод или другая версия).");
                return;
            }

            _logger.LogInfo($"[NetworkManager] Запрос на подключение от {remote} ПРИНЯТ (peerId={peer.GetPeerId()}).");
        }

        /// <summary>
        /// Обработчик отключения пира (LiteNetLib). Только ставит в очередь.
        /// </summary>
        /// <param name="peer">Отключившийся пир.</param>
        /// <param name="info">Информация об отключении.</param>
        private void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            _eventQueue.Enqueue(new QueuedEvent
            {
                Type = EventType.PeerDisconnected,
                Peer = peer,
                DisconnectInfo = info
            });
        }

        /// <summary>
        /// Обработчик входящего пакета (LiteNetLib). Копирует данные и ставит в очередь.
        /// </summary>
        /// <param name="peer">Пир-отправитель.</param>
        /// <param name="reader">Читатель пакета (NetPacketReader — наследник NetDataReader; данные валидны только внутри обработчика, поэтому копируем).</param>
        /// <param name="channel">Номер канала (не используется — один канал).</param>
        /// <param name="method">Метод доставки.</param>
        private void OnNetworkReceive(NetPeer peer, NetDataReader reader, byte channel, DeliveryMethod method)
        {
            byte[] data = reader.GetRemainingBytes();
            _eventQueue.Enqueue(new QueuedEvent
            {
                Type = EventType.NetworkReceive,
                Peer = peer,
                Data = data,
                DeliveryMethod = method
            });
        }

        /// <summary>
        /// Обработчик сетевой ошибки (LiteNetLib). Только ставит в очередь.
        /// </summary>
        /// <param name="endPoint">Точка подключения (IPEndPoint — NetPeer в LiteNetLib наследуется от него).</param>
        /// <param name="error">Ошибка сокета.</param>
        private void OnNetworkError(IPEndPoint endPoint, SocketError error)
        {
            _eventQueue.Enqueue(new QueuedEvent
            {
                Type = EventType.NetworkError,
                EndPoint = endPoint,
                SocketError = error
            });
        }

        /// <summary>
        /// Обрабатывает одно событие из очереди в главном потоке.
        /// </summary>
        /// <param name="evt">Событие из очереди.</param>
        private void ProcessEvent(QueuedEvent evt)
        {
            if (evt == null)
            {
                return;
            }

            switch (evt.Type)
            {
                case EventType.PeerConnected:
                    ProcessPeerConnected(evt.Peer);
                    break;
                case EventType.PeerDisconnected:
                    ProcessPeerDisconnected(evt.Peer, evt.DisconnectInfo);
                    break;
                case EventType.NetworkReceive:
                    ProcessNetworkReceive(evt.Peer, evt.Data, evt.DeliveryMethod);
                    break;
                case EventType.NetworkError:
                    _logger.LogError($"[NetworkManager] NetworkError: {evt.EndPoint}, {evt.SocketError}");
                    break;
            }
        }

        /// <summary>
        /// Обработка подключения пира в главном потоке.
        /// </summary>
        /// <param name="peer">Подключившийся пир.</param>
        private void ProcessPeerConnected(NetPeer peer)
        {
            if (peer == null)
            {
                return;
            }

            if (Role == NetworkRole.Host)
            {
                int maxClients = Math.Max(0, _config.MaxPlayers.Value - 1);
                if (_connectedPeers.Count >= maxClients)
                {
                    _logger.LogWarning($"[NetworkManager] Host: лимит игроков ({_config.MaxPlayers.Value}) превышен, отклоняю {peer.GetEndPointString()}.");
                    peer.Disconnect();
                    return;
                }

                if (!_connectedPeers.Contains(peer))
                {
                    _connectedPeers.Add(peer);
                }

                _logger.LogInfo($"[NetworkManager] Host: пир подключился id={peer.GetPeerId()} {peer.GetEndPointString()} (всего клиентов: {_connectedPeers.Count}).");
                OnPeerJoined?.Invoke(peer.GetPeerId());
            }
            else if (Role == NetworkRole.Client)
            {
                ServerPeer = peer;
                _logger.LogInfo($"[NetworkManager] Client: подключено к серверу {peer.GetEndPointString()}.");
                OnConnectedToServer?.Invoke();
            }
        }

        /// <summary>
        /// Обработка отключения пира в главном потоке.
        /// </summary>
        /// <param name="peer">Отключившийся пир.</param>
        /// <param name="info">Информация об отключении.</param>
        private void ProcessPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (peer == null)
            {
                return;
            }

            string reason = info.Reason.ToString();
            LastDisconnectDescription = DescribeDisconnect(info.Reason);

            _logger.LogInfo($"[NetworkManager] Пир отключился id={peer.GetPeerId()} {peer.GetEndPointString()} reason={reason} — {LastDisconnectDescription}.");

            if (Role == NetworkRole.Host)
            {
                _connectedPeers.Remove(peer);
                OnPeerLeft?.Invoke(peer.GetPeerId());
            }
            else if (Role == NetworkRole.Client)
            {
                // ServerPeer == peer: разрыв с хостом. ServerPeer == null: попытка подключения не удалась
                // (ConnectionFailed/Timeout) — иначе Role остался бы Client навсегда. В обоих случаях уведомляем подписчиков и сбрасываем сеть.
                if (ServerPeer == peer || ServerPeer == null)
                {
                    ServerPeer = null;
                    OnDisconnectedFromServer?.Invoke();
                    Stop();
                }
            }
        }

        /// <summary>
        /// Расшифровывает <see cref="DisconnectReason"/> в понятный пользователю текст.
        /// Сравнение идёт по именам элементов, чтобы код не зависел от набора значений enum в конкретной
        /// версии LiteNetLib (1.3.x).
        /// </summary>
        /// <param name="reason">Причина разрыва из <see cref="DisconnectInfo"/>.</param>
        /// <returns>Текст для журнала и окна мода.</returns>
        private static string DescribeDisconnect(DisconnectReason reason)
        {
            switch (reason.ToString())
            {
                case "ConnectionFailed":
                    return "хост не ответил на запрос подключения (сервер не запущен, неверный IP/порт, блокирует брандмауэр или Radmin VPN)";
                case "HostNoResponse":
                    return "хост перестал отвечать (keep-alive не приходит)";
                case "Timeout":
                    return "превышено время ожидания ответа хоста";
                case "ConnectionRejected":
                    return "хост отклонил подключение (ключ, версия протокола или лимит игроков)";
                case "InvalidProtocol":
                    return "несовпадение версии протокола LiteNetLib";
                case "HostUnreachable":
                    return "хост недоступен (нет маршрута — проверьте Radmin VPN)";
                case "NetworkUnreachable":
                    return "сеть недоступна";
                case "ConnectionNotFound":
                    return "соединение не найдено";
                case "ReconnectFail":
                    return "не удалось переподключиться";
                case "OutgoingQueueIsFull":
                    return "переполнена очередь отправки";
                case "RemoteConnectionClose":
                    return "удалённая сторона закрыла соединение";
                case "DisconnectPeerCalled":
                    return "отключение инициировано одной из сторон";
                default:
                    return reason.ToString();
            }
        }

        /// <summary>
        /// Обработка входящего пакета в главном потоке.
        /// </summary>
        /// <param name="peer">Пир-отправитель.</param>
        /// <param name="data">Скопированные данные пакета.</param>
        /// <param name="method">Метод доставки.</param>
        private void ProcessNetworkReceive(NetPeer peer, byte[] data, DeliveryMethod method)
        {
            if (peer == null || data == null || data.Length == 0)
            {
                return;
            }

            if (ModLog.DebugEnabled) _logger.LogDebug($"[NetworkManager] Получен пакет от {peer.GetEndPointString()} ({data.Length} б, {method}).");
            NetDataReader reader = new NetDataReader(data);
            RoutePacket(peer, reader);
        }

        /// <summary>
        /// Маршрутизация пакета через PacketRouter.
        /// </summary>
        /// <param name="peer">Пир-отправитель.</param>
        /// <param name="reader">Читатель пакета.</param>
        private void RoutePacket(NetPeer peer, NetDataReader reader)
        {
            _router.Route(peer, reader);
        }

        /// <summary>
        /// Тип события в очереди.
        /// </summary>
        private enum EventType
        {
            /// <summary>Подключение пира.</summary>
            PeerConnected = 0,

            /// <summary>Отключение пира.</summary>
            PeerDisconnected = 1,

            /// <summary>Входящий пакет.</summary>
            NetworkReceive = 2,

            /// <summary>Сетевая ошибка.</summary>
            NetworkError = 3
        }

        /// <summary>
        /// Событие в очереди обработки.
        /// </summary>
        private sealed class QueuedEvent
        {
            /// <summary>Тип события.</summary>
            public EventType Type;

            /// <summary>Пир, связанный с событием.</summary>
            public NetPeer Peer;

            /// <summary>Скопированные данные пакета (для NetworkReceive).</summary>
            public byte[] Data;

            /// <summary>Метод доставки пакета.</summary>
            public DeliveryMethod DeliveryMethod;

            /// <summary>Информация об отключении.</summary>
            public DisconnectInfo DisconnectInfo;

            /// <summary>Точка подключения (для NetworkError).</summary>
            public IPEndPoint EndPoint;

            /// <summary>Ошибка сокета (для NetworkError).</summary>
            public SocketError SocketError;
        }
    }
}
