using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using BepInEx.Logging;
using LiteNetLib;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Журнал лобби: строки с меткой времени, ограничение длины, версия для автопрокрутки.
    /// </summary>
    public sealed class LobbyLog
    {
        /// <summary>Максимум строк (старые удаляются).</summary>
        public const int MaxEntries = 300;

        private readonly List<string> _entries = new List<string>();
        private readonly StringBuilder _builder = new StringBuilder();

        /// <summary>Растёт при каждом изменении — ModLobbyWindow использует для автопрокрутки вниз.</summary>
        public int Version { get; private set; }

        /// <summary>Число строк.</summary>
        public int Count
        {
            get { return _entries.Count; }
        }

        /// <summary>Весь журнал одним текстом (пересобирается при запросе; вызывать только из OnGUI).</summary>
        public string Text
        {
            get
            {
                _builder.Length = 0;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (i > 0)
                    {
                        _builder.Append('\n');
                    }

                    _builder.Append(_entries[i]);
                }

                return _builder.ToString();
            }
        }

        /// <summary>
        /// Добавляет строку с текущим временем.
        /// </summary>
        /// <param name="message">Сообщение.</param>
        public void Append(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            _entries.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message);
            while (_entries.Count > MaxEntries)
            {
                _entries.RemoveAt(0);
            }

            Version++;
        }

        /// <summary>
        /// Очищает журнал.
        /// </summary>
        public void Clear()
        {
            _entries.Clear();
            Version++;
        }
    }

    /// <summary>
    /// IMGUI-стили мода: тёмный фон, белый текст, без внешних ассетов (фоны — текстуры 1×1, созданные в рантайме).
    /// Создаются лениво в первом OnGUI (GUI.skin доступен только там).
    /// </summary>
    internal sealed class ModGuiStyles
    {
        /// <summary>Цвет фона окон/панелей.</summary>
        public static readonly Color PanelColor = new Color(0.08f, 0.09f, 0.11f, 0.97f);

        /// <summary>Цвет фона полей ввода/журнала.</summary>
        public static readonly Color FieldColor = new Color(0.13f, 0.14f, 0.17f, 1f);

        /// <summary>Цвет кнопки (норма).</summary>
        public static readonly Color ButtonColor = new Color(0.18f, 0.21f, 0.26f, 1f);

        /// <summary>Цвет кнопки (наведение/фокус).</summary>
        public static readonly Color ButtonHoverColor = new Color(0.24f, 0.29f, 0.36f, 1f);

        /// <summary>Цвет кнопки (нажатие).</summary>
        public static readonly Color ButtonActiveColor = new Color(0.30f, 0.36f, 0.44f, 1f);

        /// <summary>Цвет отключённой кнопки.</summary>
        public static readonly Color DisabledColor = new Color(0.14f, 0.15f, 0.17f, 1f);

        /// <summary>Цвет статус-бара.</summary>
        public static readonly Color StatusColor = new Color(0.11f, 0.13f, 0.17f, 1f);

        /// <summary>Цвет текста.</summary>
        public static readonly Color TextColor = new Color(0.95f, 0.96f, 1f, 1f);

        /// <summary>Цвет подсказок.</summary>
        public static readonly Color HintColor = new Color(0.62f, 0.65f, 0.72f, 1f);

        /// <summary>Цвет ошибок.</summary>
        public static readonly Color ErrorColor = new Color(1f, 0.47f, 0.42f, 1f);

        /// <summary>Цвет заголовков секций.</summary>
        public static readonly Color HeaderColor = new Color(0.78f, 0.86f, 1f, 1f);

        private bool _ready;
        private Texture2D _panelTex;
        private Texture2D _fieldTex;
        private Texture2D _buttonTex;
        private Texture2D _buttonHoverTex;
        private Texture2D _buttonActiveTex;
        private Texture2D _disabledTex;
        private Texture2D _statusTex;
        private Texture2D _hudTex;
        private Texture2D _nameplateTex;

        /// <summary>Окно лобби (GUI.skin.window с тёмным фоном).</summary>
        public GUIStyle Window { get; private set; }

        /// <summary>Заголовок секции (жирный, голубоватый).</summary>
        public GUIStyle SectionHeader { get; private set; }

        /// <summary>Обычная подпись.</summary>
        public GUIStyle Label { get; private set; }

        /// <summary>Значение (жирным).</summary>
        public GUIStyle ValueLabel { get; private set; }

        /// <summary>Подсказка (серым).</summary>
        public GUIStyle HintLabel { get; private set; }

        /// <summary>Ошибка (красным).</summary>
        public GUIStyle ErrorLabel { get; private set; }

        /// <summary>Кнопка.</summary>
        public GUIStyle Button { get; private set; }

        /// <summary>Поле ввода.</summary>
        public GUIStyle TextField { get; private set; }

        /// <summary>Область журнала (только чтение — используется с GUI.enabled = false).</summary>
        public GUIStyle LogArea { get; private set; }

        /// <summary>Фон скролл-вью.</summary>
        public GUIStyle ScrollView { get; private set; }

        /// <summary>Статус-бар внизу окна.</summary>
        public GUIStyle StatusBox { get; private set; }

        /// <summary>HUD-плашка в углу экрана.</summary>
        public GUIStyle HudLabel { get; private set; }

        /// <summary>Подпись над головой игрока (тёмная полупрозрачная подложка, по центру).</summary>
        public GUIStyle Nameplate { get; private set; }

        /// <summary>
        /// Создаёт стили при первом вызове (повторные вызовы — no-op).
        /// </summary>
        public void Ensure()
        {
            if (_ready)
            {
                return;
            }

            _panelTex = MakeTexture(PanelColor);
            _fieldTex = MakeTexture(FieldColor);
            _buttonTex = MakeTexture(ButtonColor);
            _buttonHoverTex = MakeTexture(ButtonHoverColor);
            _buttonActiveTex = MakeTexture(ButtonActiveColor);
            _disabledTex = MakeTexture(DisabledColor);
            _statusTex = MakeTexture(StatusColor);
            _hudTex = MakeTexture(new Color(0.06f, 0.07f, 0.09f, 0.72f));
            _nameplateTex = MakeTexture(new Color(0.05f, 0.06f, 0.08f, 0.6f));

            Window = new GUIStyle(GUI.skin.window)
            {
                normal = { background = _panelTex, textColor = TextColor },
                onNormal = { background = _panelTex, textColor = TextColor },
                hover = { background = _panelTex, textColor = TextColor },
                focused = { background = _panelTex, textColor = TextColor },
                active = { background = _panelTex, textColor = TextColor },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(14, 14, 26, 12),
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.UpperCenter
            };

            SectionHeader = new GUIStyle(GUI.skin.label)
            {
                normal = { background = null, textColor = HeaderColor },
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 8, 2),
                alignment = TextAnchor.MiddleLeft
            };

            Label = new GUIStyle(GUI.skin.label)
            {
                normal = { background = null, textColor = TextColor },
                fontSize = 13,
                alignment = TextAnchor.MiddleLeft
            };

            ValueLabel = new GUIStyle(GUI.skin.label)
            {
                normal = { background = null, textColor = TextColor },
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };

            HintLabel = new GUIStyle(GUI.skin.label)
            {
                normal = { background = null, textColor = HintColor },
                fontSize = 12,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = true
            };

            ErrorLabel = new GUIStyle(GUI.skin.label)
            {
                normal = { background = null, textColor = ErrorColor },
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = true
            };

            Button = new GUIStyle(GUI.skin.button)
            {
                normal = { background = _buttonTex, textColor = TextColor },
                hover = { background = _buttonHoverTex, textColor = Color.white },
                focused = { background = _buttonHoverTex, textColor = Color.white },
                active = { background = _buttonActiveTex, textColor = Color.white },
                onNormal = { background = _buttonActiveTex, textColor = Color.white },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(10, 10, 6, 6),
                margin = new RectOffset(4, 4, 3, 3),
                overflow = new RectOffset(0, 0, 0, 0),
                contentOffset = Vector2.zero,
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };

            TextField = new GUIStyle(GUI.skin.textField)
            {
                normal = { background = _fieldTex, textColor = TextColor },
                hover = { background = _fieldTex, textColor = TextColor },
                focused = { background = _fieldTex, textColor = Color.white },
                active = { background = _fieldTex, textColor = TextColor },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(8, 8, 5, 4),
                margin = new RectOffset(4, 4, 3, 3),
                fontSize = 13,
                alignment = TextAnchor.MiddleLeft
            };

            LogArea = new GUIStyle(GUI.skin.textArea)
            {
                normal = { background = _fieldTex, textColor = TextColor },
                hover = { background = _fieldTex, textColor = TextColor },
                focused = { background = _fieldTex, textColor = TextColor },
                active = { background = _fieldTex, textColor = TextColor },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(8, 8, 6, 6),
                fontSize = 12,
                alignment = TextAnchor.UpperLeft,
                wordWrap = true,
                richText = false
            };

            ScrollView = new GUIStyle(GUI.skin.scrollView)
            {
                normal = { background = _fieldTex, textColor = TextColor },
                hover = { background = _fieldTex, textColor = TextColor },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(2, 2, 2, 2)
            };

            StatusBox = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _statusTex, textColor = TextColor },
                hover = { background = _statusTex, textColor = TextColor },
                active = { background = _statusTex, textColor = TextColor },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(10, 10, 7, 7),
                margin = new RectOffset(0, 0, 6, 0),
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };

            HudLabel = new GUIStyle(GUI.skin.label)
            {
                normal = { background = _hudTex, textColor = TextColor },
                hover = { background = _hudTex, textColor = TextColor },
                active = { background = _hudTex, textColor = TextColor },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(10, 10, 5, 5),
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };

            Nameplate = new GUIStyle(GUI.skin.label)
            {
                normal = { background = _nameplateTex, textColor = Color.white },
                hover = { background = _nameplateTex, textColor = Color.white },
                active = { background = _nameplateTex, textColor = Color.white },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(6, 6, 2, 2),
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };

            _ready = true;
        }

        /// <summary>
        /// Текстура 1×1 заданного цвета.
        /// </summary>
        /// <param name="color">Цвет.</param>
        /// <returns>Текстура.</returns>
        private static Texture2D MakeTexture(Color color)
        {
            Texture2D texture = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }
    }

    /// <summary>
    /// Менеджер UI мультиплеера (Блок 8). Не MonoBehaviour: Plugin пробрасывает сюда Update() и OnGUI().
    ///
    ///  - F10 (Update) — открыть/закрыть окно лобби (ModLobbyWindow); пока окно открыто — курсор разблокирован;
    ///  - подписки на события NetworkManager → строки журнала лобби («Ожидание...», «Подключён игрок X» и т.п.);
    ///  - watchdog подключения: если клиент не получил ServerPeer за ConnectTimeoutSeconds — «не удалось подключиться» + Stop();
    ///  - HUD в углу (Role | Ping | Players) и неймплейты над головами удалённых игроков (Camera.WorldToScreenPoint);
    ///  - GetLocalRadminIP(): адрес 26.x.x.x (Radmin VPN) среди интерфейсов, иначе первый IPv4.
    /// Все кнопки лобби вызывают только методы NetworkManager (StartHost / StartClient / Stop).
    /// </summary>
    public class UIManager : IDisposable
    {
        /// <summary>Клававиша открытия/закрытия меню.</summary>
        public const KeyCode ToggleKey = KeyCode.F10;

        /// <summary>Префикс адресов Radmin VPN (диапазон 26.0.0.0/8).</summary>
        public const string RadminPrefix = "26.";

        /// <summary>Таймаут подключения клиента (сек). LiteNetLib: DisconnectTimeout = 5000 мс в NetworkManager.</summary>
        public const float ConnectTimeoutSeconds = 8f;

        /// <summary>Высота неймплейта над pivot игрока, м. TODO: DnSpy — кость Head у модели игрока для точной привязки.</summary>
        public const float NameplateHeightOffset = 2.2f;

        /// <summary>Дистанция, с которой неймплейт начинает затухать, м.</summary>
        public const float NameplateFadeStartDistance = 25f;

        /// <summary>Дистанция, после которой неймплейт не рисуется, м.</summary>
        public const float NameplateMaxDistance = 40f;

        /// <summary>Период обновления локального IP, пока лобби открыто, с.</summary>
        public const float LocalAddressRefreshSeconds = 5f;

        private readonly NetworkManager _net;
        private readonly ModConfig _config;
        private readonly ManualLogSource _log;
        private readonly LobbyLog _lobbyLog;
        private readonly ModGuiStyles _styles;
        private readonly ModLobbyWindow _lobby;
        private readonly Dictionary<ushort, string> _knownPlayers = new Dictionary<ushort, string>();
        private readonly List<ushort> _removedPlayerIds = new List<ushort>();

        /// <summary>Интервал UpdateKnownPlayers (сверка списка игроков для журнала), с: каждый кадр не нужно.</summary>
        private const float KnownPlayersRefreshSeconds = 0.25f;

        /// <summary>Время следующей сверки списка игроков (unscaledTime).</summary>
        private float _knownPlayersRefreshAt;

        /// <summary>Кэш текста неймплейта по id игрока: строка и её размер (CalcSize — текстовая раскладка IMGUI, каждый кадр дорого).</summary>
        private sealed class NameplateCache
        {
            public string Name = string.Empty;
            public bool IsHost;
            public string Text = string.Empty;
            public Vector2 Size;
        }

        private readonly Dictionary<ushort, NameplateCache> _nameplateCache = new Dictionary<ushort, NameplateCache>();

        // Кэш HUD-строки: пересобирается только при изменении роли/ping/числа игроков (ping меняется раз в секунду), а не каждый кадр.
        private string _hudText = string.Empty;
        private Vector2 _hudTextSize;
        private NetworkRole _hudRole = (NetworkRole)(-1);
        private int _hudPingMs = -1;
        private int _hudPlayers = -1;
        private int _hudMaxPlayers = -1;
        private bool _hudServerPeerNull;

        /// <summary>Кэш «размера» статической строки при Role == None.</summary>
        private static readonly GUIContent IdleHudContent = new GUIContent("Internet Cafe MP  —  F10: меню");
        private readonly GUIContent _hudContent = new GUIContent();

        private bool _disposed;
        private bool _lobbyOpen;
        private bool _cursorSaved;
        private CursorLockMode _savedCursorLock;
        private bool _savedCursorVisible;
        private bool _connectPending;
        private float _connectRequestedAt;

        /// <summary>Момент подключения к хосту (Time.realtimeSinceStartup); -1 — сессии нет.</summary>
        private float _connectedAt = -1f;

        /// <summary>Предупреждение «мир не пришёл» уже показано в этой сессии.</summary>
        private bool _worldWaitWarned;

        /// <summary>Подсказка «вы в главном меню — загрузите полученное сохранение» уже показана.</summary>
        private bool _menuHintShown;

        /// <summary>С какого момента не находится локальный игрок; -1 — игрок есть.</summary>
        private float _localPlayerMissingSince = -1f;

        /// <summary>Подсказка «вы в главном меню?» уже показана в этой сессии.</summary>
        private bool _localPlayerWarned;
        private string _connectTarget = string.Empty;
        private string _localAddress = string.Empty;
        private bool _localAddressIsRadmin;
        private float _localAddressRefreshAt;
        private bool _inputWarned;

        /// <summary>
        /// Создаёт менеджер UI, подписывается на события сети и создаёт окно лобби.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        /// <param name="config">Конфигурация мода.</param>
        /// <param name="log">Логгер BepInEx.</param>
        /// <exception cref="ArgumentNullException">Если net, config или log равны null.</exception>
        public UIManager(NetworkManager net, ModConfig config, ManualLogSource log)
        {
            _net = net ?? throw new ArgumentNullException(nameof(net));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            _lobbyLog = new LobbyLog();
            _styles = new ModGuiStyles();
            _lobby = new ModLobbyWindow(this);

            _net.OnPeerJoined += HandlePeerJoined;
            _net.OnPeerLeft += HandlePeerLeft;
            _net.OnConnectedToServer += HandleConnectedToServer;
            _net.OnDisconnectedFromServer += HandleDisconnectedFromServer;
            SaveSyncHandler.Progress += HandleSaveSyncProgress; // «мир хоста получен», ошибки передачи

            AppendLog("Мод загружен. F10 — открыть/закрыть меню. Хост и клиенты должны быть в одной сети Radmin VPN.");
        }

        /// <summary>Менеджер сети.</summary>
        public NetworkManager Net
        {
            get { return _net; }
        }

        /// <summary>Конфигурация мода.</summary>
        public ModConfig Config
        {
            get { return _config; }
        }

        /// <summary>Логгер BepInEx.</summary>
        public ManualLogSource Logger
        {
            get { return _log; }
        }

        /// <summary>Журнал лобби.</summary>
        public LobbyLog Log
        {
            get { return _lobbyLog; }
        }

        /// <summary>Стили IMGUI (создаются в первом OnGUI).</summary>
        internal ModGuiStyles Styles
        {
            get { return _styles; }
        }

        /// <summary>Окно лобби.</summary>
        public ModLobbyWindow Lobby
        {
            get { return _lobby; }
        }

        /// <summary>Открыто ли меню.</summary>
        public bool IsLobbyOpen
        {
            get { return _lobbyOpen; }
        }

        /// <summary>Клиент пытается подключиться (Role = Client, ServerPeer ещё нет).</summary>
        public bool IsConnecting
        {
            get { return _net.Role == NetworkRole.Client && _net.ServerPeer == null; }
        }

        /// <summary>Активна ли сессия (хост запущен или клиент подключён).</summary>
        public bool IsConnected
        {
            get { return _net.Role == NetworkRole.Host || (_net.Role == NetworkRole.Client && _net.ServerPeer != null); }
        }

        /// <summary>Всего игроков в сессии, включая себя (0, если сессии нет).</summary>
        public int PlayerCount
        {
            get { return IsConnected ? PlayerSyncHandler.Players.Count + 1 : 0; }
        }

        /// <summary>Лимит игроков из конфига.</summary>
        public int MaxPlayers
        {
            get { return Mathf.Max(1, _config.MaxPlayers.Value); }
        }

        /// <summary>Пинг (RTT) из PlayerSyncHandler, мс.</summary>
        public int PingMs
        {
            get { return PlayerSyncHandler.RttMs; }
        }

        /// <summary>Пинг текстом: «12 ms» или «—», если Pong ещё не приходил.</summary>
        public string PingText
        {
            get { return PingMs > 0 ? PingMs + " ms" : "—"; }
        }

        /// <summary>Роль для статус-бара: «Не подключено» / «Хост» / «Клиент» / «Клиент (подключение...)».</summary>
        public string RoleText
        {
            get
            {
                switch (_net.Role)
                {
                    case NetworkRole.Host:
                        return "Хост";
                    case NetworkRole.Client:
                        return _net.ServerPeer != null ? "Клиент" : "Клиент (подключение...)";
                    default:
                        return "Не подключено";
                }
            }
        }

        /// <summary>Роль для HUD: HOST / CLIENT / CONNECTING / OFF.</summary>
        public string RoleShortText
        {
            get
            {
                switch (_net.Role)
                {
                    case NetworkRole.Host:
                        return "HOST";
                    case NetworkRole.Client:
                        return _net.ServerPeer != null ? "CLIENT" : "CONNECTING";
                    default:
                        return "OFF";
                }
            }
        }

        /// <summary>Строка статус-бара: «Роль: ... | Пинг: ... | Игроки: .../...».</summary>
        public string StatusText
        {
            get
            {
                string players = IsConnected ? PlayerCount + "/" + MaxPlayers : "—/" + MaxPlayers;
                return "Роль: " + RoleText + "   |   Пинг: " + (IsConnected ? PingText : "—") + "   |   Игроки: " + players;
            }
        }

        /// <summary>Локальный IP-адрес для блока «Хост» (обновляется RefreshLocalAddress).</summary>
        public string LocalAddress
        {
            get { return _localAddress; }
        }

        /// <summary>Является ли найденный локальный IP адресом Radmin VPN (26.x.x.x).</summary>
        public bool LocalAddressIsRadmin
        {
            get { return _localAddressIsRadmin; }
        }

        /// <summary>
        /// Открыть/закрыть меню.
        /// </summary>
        /// <param name="open">true — открыть.</param>
        public void SetLobbyOpen(bool open)
        {
            if (_lobbyOpen == open)
            {
                return;
            }

            _lobbyOpen = open;
            if (open)
            {
                RefreshLocalAddress();
                _lobby.OnOpened();
            }
            else
            {
                RestoreCursor();
            }

            _log.LogInfo($"[UI] Меню {(open ? "открыто" : "закрыто")}.");
        }

        /// <summary>
        /// Переключает меню (F10).
        /// </summary>
        public void ToggleLobby()
        {
            SetLobbyOpen(!_lobbyOpen);
        }

        /// <summary>
        /// Каждый кадр (из Plugin.Update после Network.PollEvents): F10, курсор, обновление IP,
        /// контроль игроков (журнал), таймаут подключения.
        /// </summary>
        public void Update()
        {
            if (WasToggleKeyPressed())
            {
                ToggleLobby();
            }

            if (_lobbyOpen)
            {
                UnlockCursor();
                if (Time.unscaledTime >= _localAddressRefreshAt)
                {
                    RefreshLocalAddress();
                }
            }

            if (Time.unscaledTime >= _knownPlayersRefreshAt)
            {
                _knownPlayersRefreshAt = Time.unscaledTime + KnownPlayersRefreshSeconds;
                UpdateKnownPlayers();
            }

            UpdateConnectWatchdog();
            UpdateSessionDiagnostics();
        }

        /// <summary>
        /// Рисует HUD, неймплейты и (если открыто) окно лобби. Вызывается из Plugin.OnGUI.
        /// </summary>
        public void OnGUI()
        {
            _styles.Ensure();

            int previousDepth = GUI.depth;
            GUI.depth = -100; // поверх IMGUI игры
            try
            {
                if (_lobbyOpen)
                {
                    UnlockCursor();
                }

                DrawHud();
                DrawNameplates();
                if (_lobbyOpen)
                {
                    _lobby.OnGUI();
                }
            }
            catch (Exception ex)
            {
                _log.LogError($"[UI] Ошибка отрисовки: {ex}");
            }
            finally
            {
                GUI.depth = previousDepth;
            }
        }

        /// <summary>
        /// Создать сервер (кнопка «Создать сервер»).
        /// </summary>
        /// <param name="port">Порт.</param>
        /// <returns>true, если хост запущен.</returns>
        public bool StartHost(int port)
        {
            if (_net.Role != NetworkRole.None)
            {
                AppendLog("Сервер не создан: уже есть активная сессия. Сначала остановите её.");
                return false;
            }

            RefreshLocalAddress();
            if (!_net.StartHost(port))
            {
                AppendLog($"Не удалось создать сервер на порту {port} (порт занят?).");
                return false;
            }

            AppendLog(IsRadminAddress(_localAddress)
                ? $"Сервер создан: {_localAddress}:{port}. Ожидание игроков... (максимум {MaxPlayers})"
                : $"Сервер создан: {_localAddress}:{port}. Ожидание игроков... ВНИМАНИЕ: Radmin VPN не найден — клиенты из другой сети не подключатся.");
            return true;
        }

        /// <summary>
        /// Подключиться к хосту (кнопка «Подключиться»). Включает таймаут подключения.
        /// </summary>
        /// <param name="ip">IP хоста.</param>
        /// <param name="port">Порт.</param>
        /// <returns>true, если попытка запущена.</returns>
        public bool Connect(string ip, int port)
        {
            if (_net.Role != NetworkRole.None)
            {
                AppendLog("Подключение не начато: уже есть активная сессия. Сначала отключитесь.");
                return false;
            }

            if (!_net.StartClient(ip, port))
            {
                AppendLog($"Не удалось начать подключение к {ip}:{port} (NetManager.Start).");
                return false;
            }

            _connectPending = true;
            _connectRequestedAt = Time.realtimeSinceStartup;
            _connectTarget = ip + ":" + port;
            AppendLog($"Подключение к {_connectTarget}...");
            return true;
        }

        /// <summary>
        /// Остановить сессию (сервер или подключение).
        /// </summary>
        public void StopNetwork()
        {
            if (_net.Role == NetworkRole.None)
            {
                return;
            }

            string what = _net.Role == NetworkRole.Host ? "Сервер остановлен." : (_connectPending ? "Подключение отменено." : "Отключено от хоста.");
            _connectPending = false;
            _net.Stop();
            _knownPlayers.Clear();
            AppendLog(what);
        }

        /// <summary>
        /// Добавляет строку в журнал лобби и в лог BepInEx.
        /// </summary>
        /// <param name="message">Сообщение.</param>
        public void AppendLog(string message)
        {
            _lobbyLog.Append(message);
            _log.LogInfo("[UI] " + message);
        }

        /// <summary>
        /// Ищет локальный IPv4 Radmin VPN: перебор NetworkInterface.GetAllNetworkInterfaces(),
        /// первый адрес, начинающийся с «26.». Если не найден — первый IPv4 активного интерфейса.
        /// Если и его нет — «127.0.0.1».
        /// </summary>
        /// <returns>IPv4-адрес строкой.</returns>
        public static string GetLocalRadminIP()
        {
            string firstIpv4 = null;
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    IPInterfaceProperties properties = nic.GetIPProperties();
                    if (properties == null)
                    {
                        continue;
                    }

                    foreach (UnicastIPAddressInformation unicast in properties.UnicastAddresses)
                    {
                        IPAddress address = unicast.Address;
                        if (address == null || address.AddressFamily != AddressFamily.InterNetwork)
                        {
                            continue;
                        }

                        string ip = address.ToString();
                        if (ip.StartsWith(RadminPrefix, StringComparison.Ordinal))
                        {
                            return ip;
                        }

                        if (firstIpv4 == null && !IPAddress.IsLoopback(address))
                        {
                            firstIpv4 = ip;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                InternetCafeMPPlugin.Log?.LogDebug($"[UI] GetLocalRadminIP: {ex.Message}");
            }

            return firstIpv4 ?? "127.0.0.1";
        }

        /// <summary>
        /// Начинается ли адрес с «26.» (диапазон Radmin VPN).
        /// </summary>
        /// <param name="ip">Адрес.</param>
        /// <returns>true, если это адрес Radmin.</returns>
        public static bool IsRadminAddress(string ip)
        {
            return !string.IsNullOrEmpty(ip) && ip.StartsWith(RadminPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// Обновляет кэш локального адреса.
        /// </summary>
        public void RefreshLocalAddress()
        {
            _localAddress = GetLocalRadminIP();
            _localAddressIsRadmin = IsRadminAddress(_localAddress);
            _localAddressRefreshAt = Time.unscaledTime + LocalAddressRefreshSeconds;
        }

        /// <summary>
        /// Подпись локального адреса для блока «Хост».
        /// </summary>
        /// <returns>«26.1.2.3 (Radmin VPN)» или «192.168.1.5 (Radmin VPN не найден)».</returns>
        public string DescribeLocalAddress()
        {
            if (string.IsNullOrEmpty(_localAddress))
            {
                RefreshLocalAddress();
            }

            return _localAddressIsRadmin
                ? _localAddress + "  (Radmin VPN)"
                : _localAddress + "  (Radmin VPN не найден)";
        }

        /// <summary>
        /// Снимает подписки.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _net.OnPeerJoined -= HandlePeerJoined;
            _net.OnPeerLeft -= HandlePeerLeft;
            _net.OnConnectedToServer -= HandleConnectedToServer;
            _net.OnDisconnectedFromServer -= HandleDisconnectedFromServer;
            SaveSyncHandler.Progress -= HandleSaveSyncProgress;
        }

        // ------------------------------------------------------------------
        // События сети → журнал
        // ------------------------------------------------------------------

        /// <summary>Сообщения передачи мира (сохранения хоста → клиент) → журнал мода.</summary>
        private void HandleSaveSyncProgress(string message)
        {
            AppendLog(message ?? string.Empty);
        }

        /// <summary>Хост: подключился пир (имя узнаем позже, после handshake → UpdateKnownPlayers).</summary>
        private void HandlePeerJoined(int peerId)
        {
            NetPeer peer = _net.GetPeerById(peerId);
            string endpoint = peer != null ? peer.GetEndPointString() : "id=" + peerId;
            AppendLog($"Подключён игрок {peerId} ({endpoint}). Ожидание данных игрока...");
        }

        /// <summary>Хост: пир отключился.</summary>
        private void HandlePeerLeft(int peerId)
        {
            AppendLog($"Игрок {peerId} отключился.");
        }

        /// <summary>Клиент: подключено к хосту.</summary>
        private void HandleConnectedToServer()
        {
            _connectPending = false;
            _connectedAt = Time.realtimeSinceStartup;
            _worldWaitWarned = false;
            _menuHintShown = false;
            _localPlayerWarned = false;
            _localPlayerMissingSince = -1f;
            AppendLog($"Подключено к хосту {_connectTarget}. Ожидание данных мира...");
        }

        /// <summary>Клиент: соединение с хостом потеряно либо попытка подключения не удалась (NetworkManager сбрасывает Role в обоих случаях).</summary>
        private void HandleDisconnectedFromServer()
        {
            bool neverConnected = _connectPending;
            _connectPending = false;
            _connectedAt = -1f;
            string reason = _net.LastDisconnectDescription;
            if (string.IsNullOrEmpty(reason))
            {
                reason = "хост не ответил";
            }

            AppendLog(neverConnected
                ? $"Не удалось подключиться к {_connectTarget}: {reason}. Проверьте: 1) на хосте нажато «Создать сервер» (в его логе есть строка «Host запущен»); 2) IP взят из Radmin VPN (26.x.x.x), порт {Config.DefaultPort.Value}; 3) на хосте разрешён входящий UDP {Config.DefaultPort.Value} (правило «InternetCafeMP UDP {Config.DefaultPort.Value}»); 4) обе машины в одной сети Radmin VPN."
                : $"Соединение с хостом потеряно ({reason}). Синхронизация остановлена; мир останется в том состоянии, в котором вы его видели.");
        }

        /// <summary>
        /// Отслеживает появление/уход/переименование игроков (PlayerSyncHandler.Players) → строки журнала с именами.
        /// </summary>
        private void UpdateKnownPlayers()
        {
            if (!IsConnected)
            {
                if (_knownPlayers.Count > 0)
                {
                    _knownPlayers.Clear();
                }

                if (_nameplateCache.Count > 0)
                {
                    _nameplateCache.Clear();
                }

                return;
            }

            IReadOnlyDictionary<ushort, RemotePlayer> players = PlayerSyncHandler.Players;
            foreach (KeyValuePair<ushort, RemotePlayer> pair in players)
            {
                RemotePlayer player = pair.Value;
                if (player == null)
                {
                    continue;
                }

                string name = string.IsNullOrEmpty(player.PlayerName) ? "Игрок " + pair.Key : player.PlayerName;
                string previous;
                if (!_knownPlayers.TryGetValue(pair.Key, out previous))
                {
                    _knownPlayers[pair.Key] = name;
                    AppendLog(player.IsHost
                        ? $"В игре: хост «{name}»."
                        : $"В игре: игрок «{name}» (id={pair.Key}).");
                }
                else if (previous != name)
                {
                    _knownPlayers[pair.Key] = name;
                    AppendLog($"Игрок id={pair.Key} сменил имя: «{previous}» теперь «{name}».");
                }
            }

            _removedPlayerIds.Clear();
            foreach (ushort playerId in _knownPlayers.Keys)
            {
                if (!players.ContainsKey(playerId))
                {
                    _removedPlayerIds.Add(playerId);
                }
            }

            foreach (ushort playerId in _removedPlayerIds)
            {
                AppendLog($"Вышел: игрок «{_knownPlayers[playerId]}» (id={playerId}).");
                _knownPlayers.Remove(playerId);
                _nameplateCache.Remove(playerId);
            }
        }

        /// <summary>Сколько ждать снимок мира от хоста, прежде чем подсказать об этом (сек).</summary>
        private const float WorldSnapshotWaitSeconds = 15f;

        /// <summary>Сколько ждать появления локального игрока, прежде чем подсказать (сек).</summary>
        private const float LocalPlayerMissingSeconds = 8f;

        /// <summary>
        /// Подсказки по типовым «зависаниям» уже после подключения: мир от хоста не пришёл и/или не найден
        /// локальный игрок (чаще всего — игра не загружена: подключились из главного меню, а персонажа в сцене нет).
        /// Ничего не блокирует — только пишет в журнал мода, чтобы причина была видна сразу.
        /// </summary>
        private void UpdateSessionDiagnostics()
        {
            if (_connectedAt < 0f || _net.Role != NetworkRole.Client)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;

            if (!_worldWaitWarned && now - _connectedAt > WorldSnapshotWaitSeconds
                && WorldSyncHandler.LastSnapshotAppliedAt < _connectedAt)
            {
                _worldWaitWarned = true;
                AppendLog($"Мир от хоста не получен за {WorldSnapshotWaitSeconds:0} с (WorldSnapshot). Проверьте лог хоста — там должна быть строка «[WorldSync] Host: WorldSnapshot → …». Играть можно и без этого: не будет только чужой мебели и состояния кафе.");
            }

            // Подключились из главного меню: мир ещё не загружен — подсказываем, что делать дальше.
            if (!_menuHintShown && now - _connectedAt > WorldSnapshotWaitSeconds && !WorldSyncHandler.WorldLoaded)
            {
                _menuHintShown = true;
                string saveState;
                if (SaveSyncHandler.IsReceiving)
                {
                    saveState = "сохранения хоста ещё принимаются (прогресс — строками выше)";
                }
                else if (SaveSyncHandler.WorldReceived)
                {
                    saveState = "сохранения хоста уже приняты (свои — в папке InternetCafeMP-Backup)";
                }
                else if (SaveSyncHandler.LastError != null)
                {
                    saveState = "сохранения хоста получить не удалось (" + SaveSyncHandler.LastError + ") — загрузите своё сохранение";
                }
                else
                {
                    saveState = "сохранения хоста пока не получены";
                }

                AppendLog("Похоже, вы в главном меню — " + saveState + ". Нажмите «Продолжить»/«Загрузить»: загрузится мир хоста, и мод сам догонит его (свежий снимок придёт автоматически).");
            }

            if (GameObjects.LocalPlayer == null)
            {
                if (_localPlayerMissingSince < 0f)
                {
                    _localPlayerMissingSince = now;
                }

                if (!_localPlayerWarned && now - _localPlayerMissingSince > LocalPlayerMissingSeconds)
                {
                    _localPlayerWarned = true;
                    AppendLog("Локальный игрок не найден: похоже, игра ещё не загружена (вы в главном меню?). После получения мира хоста нажмите «Продолжить»/«Загрузить» — позиция и модель подхватятся сами. Если вы уже в игре, пришлите BepInEx/LogOutput.log: строка [GameObjects] покажет, что нашлось.");
                }
            }
            else
            {
                _localPlayerMissingSince = -1f;
            }
        }

        /// <summary>
        /// Клиент не получил ServerPeer за ConnectTimeoutSeconds — «не удалось подключиться» + Stop().
        /// (NetworkManager не сбрасывает Role при неудачном connect — закрываем пробел здесь.)
        /// </summary>
        private void UpdateConnectWatchdog()
        {
            if (!_connectPending)
            {
                return;
            }

            if (_net.Role != NetworkRole.Client || _net.ServerPeer != null)
            {
                _connectPending = false;
                return;
            }

            if (Time.realtimeSinceStartup - _connectRequestedAt < ConnectTimeoutSeconds)
            {
                return;
            }

            _connectPending = false;
            _connectedAt = -1f;
            _net.Stop();
            AppendLog($"Не удалось подключиться к {_connectTarget} (таймаут {ConnectTimeoutSeconds:0} с, ответа хоста не было). Проверьте, что хост запустил сервер (в его логе: «Host запущен: порт …»), IP из Radmin VPN (26.x.x.x) и правило брандмауэра «InternetCafeMP UDP {Config.DefaultPort.Value}» на хосте.");
        }

        // ------------------------------------------------------------------
        // Ввод и курсор
        // ------------------------------------------------------------------

        /// <summary>
        /// Нажата ли F10 (с защитой: при Active Input Handling = Input System только legacy Input бросает исключение).
        /// </summary>
        /// <returns>true, если клавиша нажата в этом кадре.</returns>
        private bool WasToggleKeyPressed()
        {
            try
            {
                return Input.GetKeyDown(ToggleKey);
            }
            catch (Exception ex)
            {
                if (!_inputWarned)
                {
                    _inputWarned = true;
                    _log.LogWarning($"[UI] Legacy Input недоступен ({ex.GetType().Name}): горячая клавиша F10 не работает. TODO: обход через game-ввод или BepInEx Input.");
                }

                return false;
            }
        }

        /// <summary>
        /// Разблокирует курсор, пока меню открыто (игра может блокировать его каждый кадр — поэтому вызываем каждый кадр).
        /// </summary>
        private void UnlockCursor()
        {
            if (!_cursorSaved)
            {
                _savedCursorLock = Cursor.lockState;
                _savedCursorVisible = Cursor.visible;
                _cursorSaved = true;
            }

            if (Cursor.lockState != CursorLockMode.None)
            {
                Cursor.lockState = CursorLockMode.None;
            }

            if (!Cursor.visible)
            {
                Cursor.visible = true;
            }
        }

        /// <summary>
        /// Возвращает курсор в состояние до открытия меню.
        /// </summary>
        private void RestoreCursor()
        {
            if (!_cursorSaved)
            {
                return;
            }

            Cursor.lockState = _savedCursorLock;
            Cursor.visible = _savedCursorVisible;
            _cursorSaved = false;
        }

        // ------------------------------------------------------------------
        // HUD и неймплейты
        // ------------------------------------------------------------------

        /// <summary>
        /// HUD в левом верхнем углу: «MP: HOST | Ping: 12 ms | Players: 2/4». Без сессии — короткая подсказка про F10.
        /// </summary>
        private void DrawHud()
        {
            NetworkRole role = _net.Role;
            bool serverPeerNull = _net.ServerPeer == null;
            int pingMs = PingMs;
            int players = PlayerCount;
            int maxPlayers = MaxPlayers;
            bool connected = IsConnected;

            // Пересобираем строку и её размер только когда входные данные изменились (обычно ~1 раз/с из-за ping).
            bool dirty = role != _hudRole || pingMs != _hudPingMs || players != _hudPlayers || maxPlayers != _hudMaxPlayers
                         || serverPeerNull != _hudServerPeerNull;
            if (dirty)
            {
                _hudRole = role;
                _hudPingMs = pingMs;
                _hudPlayers = players;
                _hudMaxPlayers = maxPlayers;
                _hudServerPeerNull = serverPeerNull;

                GUIStyle style = _styles.HudLabel;
                style.fontStyle = role == NetworkRole.None ? FontStyle.Normal : FontStyle.Bold;
                _hudText = role == NetworkRole.None
                    ? IdleHudContent.text
                    : "MP: " + RoleShortText + " | Ping: " + (connected ? (pingMs > 0 ? pingMs + " ms" : "—") : "...")
                      + " | Players: " + (connected ? players.ToString() + "/" + maxPlayers : "—/" + maxPlayers);
                _hudContent.text = _hudText;
                _hudTextSize = style.CalcSize(_hudContent);
            }

            GUIStyle drawStyle = _styles.HudLabel;
            drawStyle.fontStyle = role == NetworkRole.None ? FontStyle.Normal : FontStyle.Bold;
            _hudContent.text = _hudText;
            Rect rect = new Rect(10f, 10f, _hudTextSize.x + 20f, _hudTextSize.y + 10f);
            GUI.Label(rect, _hudContent, drawStyle);
        }

        /// <summary>
        /// Ники над головами удалённых игроков: Camera.main.WorldToScreenPoint (IMGUI: y = Screen.height - screen.y).
        /// Рисуются только для точек перед камерой (z > 0), затухают с дистанции.
        /// </summary>
        private void DrawNameplates()
        {
            if (!IsConnected)
            {
                return;
            }

            Camera camera = Camera.main;
            if (camera == null)
            {
                return;
            }

            IReadOnlyDictionary<ushort, RemotePlayer> players = PlayerSyncHandler.Players;
            if (players.Count == 0)
            {
                return;
            }

            Vector3 cameraPosition = camera.transform.position;
            GUIStyle style = _styles.Nameplate;
            Color previousColor = GUI.color;
            try
            {
                foreach (KeyValuePair<ushort, RemotePlayer> pair in players)
                {
                    RemotePlayer player = pair.Value;
                    if (player == null || !player.HasTarget)
                    {
                        continue;
                    }

                    Vector3 world = player.transform.position + Vector3.up * NameplateHeightOffset;
                    float distance = Vector3.Distance(cameraPosition, world);
                    if (distance > NameplateMaxDistance)
                    {
                        continue;
                    }

                    Vector3 screen = camera.WorldToScreenPoint(world);
                    if (screen.z <= 0f)
                    {
                        continue;
                    }

                    // Текст и его размер кэшируются по игроку: пересчёт только при смене ника/роли хоста.
                    NameplateCache cache;
                    if (!_nameplateCache.TryGetValue(pair.Key, out cache))
                    {
                        cache = new NameplateCache();
                        _nameplateCache[pair.Key] = cache;
                    }

                    string playerName = player.PlayerName ?? string.Empty;
                    if (cache.Name != playerName || cache.IsHost != player.IsHost)
                    {
                        cache.Name = playerName;
                        cache.IsHost = player.IsHost;
                        cache.Text = (playerName.Length == 0 ? "Игрок " + pair.Key : playerName) + (player.IsHost ? " [хост]" : string.Empty);
                        _hudContent.text = cache.Text;
                        cache.Size = style.CalcSize(_hudContent);
                    }

                    _hudContent.text = cache.Text;
                    Vector2 size = cache.Size;
                    float alpha = distance <= NameplateFadeStartDistance
                        ? 1f
                        : Mathf.Clamp01(1f - (distance - NameplateFadeStartDistance) / (NameplateMaxDistance - NameplateFadeStartDistance));

                    Rect rect = new Rect(screen.x - size.x * 0.5f, Screen.height - screen.y - size.y * 0.5f, size.x, size.y);
                    GUI.color = new Color(1f, 1f, 1f, alpha);
                    GUI.Label(rect, _hudContent, style);
                }
            }
            finally
            {
                GUI.color = previousColor;
            }
        }
    }
}
