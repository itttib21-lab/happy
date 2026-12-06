using System;
using System.Net;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Область видимости для GUI.enabled: using (new GuiEnabledScope(false)) { ... } — кнопки внутри отключены.
    /// </summary>
    internal sealed class GuiEnabledScope : IDisposable
    {
        private readonly bool _previous;

        /// <summary>
        /// Создаёт область: пока она жива, GUI.enabled = enabled (с учётом предыдущего состояния).
        /// </summary>
        /// <param name="enabled">Доступность элементов.</param>
        public GuiEnabledScope(bool enabled)
        {
            _previous = GUI.enabled;
            GUI.enabled = enabled && _previous;
        }

        /// <summary>
        /// Восстанавливает предыдущее GUI.enabled.
        /// </summary>
        public void Dispose()
        {
            GUI.enabled = _previous;
        }
    }

    /// <summary>
    /// Окно лобби мультиплеера (IMGUI, рисуется из UIManager.OnGUI):
    ///  — заголовок «Internet Cafe Simulator 2 — Multiplayer (Radmin VPN)»;
    ///  — блок «Хост»: локальный IP (26.x.x.x из Radmin VPN, иначе первый IPv4), порт, кнопка «Создать сервер»;
    ///  — блок «Клиент»: поля «IP-адрес хоста» / «Порт» (по умолчанию 7777), кнопка «Подключиться»;
    ///  — скроллируемый журнал («Ожидание...», «Подключён игрок X»);
    ///  — статус-бар: Role | Ping | Players.
    /// Во время сессии (Role ≠ None) кнопки «Создать сервер»/«Подключиться» отключены; вместо них — «Остановить сервер»/«Отключиться».
    /// Все действия идут через UIManager → NetworkManager (StartHost / StartClient / Stop).
    /// </summary>
    public sealed class ModLobbyWindow
    {
        /// <summary>Уникальный id окна IMGUI.</summary>
        public const int WindowId = 0x49434D;

        /// <summary>Заголовок окна.</summary>
        public const string WindowTitle = "Internet Cafe Simulator 2 — Multiplayer (Radmin VPN)";

        /// <summary>Ширина окна.</summary>
        public const float Width = 560f;

        /// <summary>Минимальная высота окна (GUILayout при необходимости увеличивает).</summary>
        public const float MinHeight = 480f;

        /// <summary>Высота области журнала.</summary>
        public const float LogHeight = 150f;

        /// <summary>Ширина колонки подписей.</summary>
        private const float LabelWidth = 150f;

        private readonly UIManager _owner;
        private Rect _rect;
        private bool _positioned;
        private Vector2 _scroll;
        private int _logVersion = -1;
        private string _ipText;
        private string _portText;
        private string _error;

        /// <summary>
        /// Создаёт окно. Поле IP заполняется из конфига AutoConnectIP (если задан), порт — из DefaultPort.
        /// </summary>
        /// <param name="owner">Владелец (UIManager).</param>
        /// <exception cref="ArgumentNullException">Если owner равен null.</exception>
        public ModLobbyWindow(UIManager owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));

            string autoIp = _owner.Config.AutoConnectIP != null ? _owner.Config.AutoConnectIP.Value : null;
            _ipText = string.IsNullOrEmpty(autoIp) ? string.Empty : autoIp.Trim();
            _portText = _owner.Config.DefaultPort.Value.ToString();
            _rect = new Rect(100f, 100f, Width, MinHeight);
        }

        /// <summary>Текущий текст поля IP (для тестов/отладки).</summary>
        public string IpText
        {
            get { return _ipText; }
        }

        /// <summary>Текущий текст поля порта.</summary>
        public string PortText
        {
            get { return _portText; }
        }

        /// <summary>
        /// Вызывается UIManager при открытии меню: сброс ошибки (позиционирование по центру — при первой отрисовке).
        /// </summary>
        public void OnOpened()
        {
            _error = null;
        }

        /// <summary>
        /// Рисует окно (из UIManager.OnGUI, только когда меню открыто).
        /// </summary>
        public void OnGUI()
        {
            if (!_positioned)
            {
                _rect = new Rect(
                    Mathf.Max(10f, (Screen.width - Width) * 0.5f),
                    Mathf.Max(10f, (Screen.height - MinHeight) * 0.5f),
                    Width,
                    MinHeight);
                _positioned = true;
            }

            _rect = GUILayout.Window(WindowId, _rect, DrawWindow, WindowTitle, _owner.Styles.Window, GUILayout.Width(Width), GUILayout.MinHeight(MinHeight));
            ClampToScreen();
        }

        /// <summary>
        /// Содержимое окна.
        /// </summary>
        /// <param name="id">Id окна (требуется делегатом GUI.WindowFunction).</param>
        private void DrawWindow(int id)
        {
            NetworkManager net = _owner.Net;
            ModGuiStyles styles = _owner.Styles;
            bool sessionActive = net.Role != NetworkRole.None;
            bool isHost = net.Role == NetworkRole.Host;
            bool isClient = net.Role == NetworkRole.Client;
            bool connecting = _owner.IsConnecting;

            // ---------------- Хост ----------------
            GUILayout.Label("ХОСТ", styles.SectionHeader);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Локальный IP:", styles.Label, GUILayout.Width(LabelWidth));
            GUILayout.Label(_owner.DescribeLocalAddress(), styles.ValueLabel, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Обновить", styles.Button, GUILayout.Width(90f), GUILayout.Height(24f)))
            {
                _owner.RefreshLocalAddress();
            }
            GUILayout.EndHorizontal();

            if (!_owner.LocalAddressIsRadmin)
            {
                GUILayout.Label("Radmin VPN не найден (нет адреса 26.x.x.x). Запустите Radmin VPN и убедитесь, что все игроки в одной сети.", styles.ErrorLabel);
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Порт:", styles.Label, GUILayout.Width(LabelWidth));
            GUILayout.Label(_owner.Config.DefaultPort.Value.ToString(), styles.ValueLabel, GUILayout.Width(80f));
            GUILayout.Label("(из конфига: секция Network, DefaultPort)", styles.HintLabel);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            using (new GuiEnabledScope(!sessionActive))
            {
                if (GUILayout.Button("Создать сервер", styles.Button, GUILayout.Width(180f), GUILayout.Height(30f)))
                {
                    _error = null;
                    _owner.StartHost(_owner.Config.DefaultPort.Value);
                }
            }

            if (isHost)
            {
                if (GUILayout.Button("Остановить сервер", styles.Button, GUILayout.Width(180f), GUILayout.Height(30f)))
                {
                    _owner.StopNetwork();
                }
            }
            else if (sessionActive)
            {
                GUILayout.Label("недоступно во время сессии", styles.HintLabel);
            }

            GUILayout.EndHorizontal();

            GUILayout.Space(10f);

            // ---------------- Клиент ----------------
            GUILayout.Label("КЛИЕНТ", styles.SectionHeader);
            GUILayout.BeginHorizontal();
            GUILayout.Label("IP-адрес хоста:", styles.Label, GUILayout.Width(LabelWidth));
            string newIp = GUILayout.TextField(_ipText ?? string.Empty, styles.TextField, GUILayout.Width(200f));
            if (newIp != _ipText)
            {
                _ipText = newIp;
                _error = null;
            }

            GUILayout.Label("пример: 26.1.2.3", styles.HintLabel);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Порт:", styles.Label, GUILayout.Width(LabelWidth));
            string newPort = GUILayout.TextField(_portText ?? string.Empty, styles.TextField, GUILayout.Width(80f));
            if (newPort != _portText)
            {
                _portText = newPort;
                _error = null;
            }

            GUILayout.Label("у хоста и клиентов порт одинаковый (по умолчанию 7777)", styles.HintLabel);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            using (new GuiEnabledScope(!sessionActive))
            {
                if (GUILayout.Button("Подключиться", styles.Button, GUILayout.Width(180f), GUILayout.Height(30f)))
                {
                    string ip;
                    int port;
                    if (TryGetTarget(out ip, out port))
                    {
                        _error = null;
                        _owner.Connect(ip, port);
                    }
                }
            }

            if (isClient)
            {
                if (GUILayout.Button(connecting ? "Отменить подключение" : "Отключиться", styles.Button, GUILayout.Width(180f), GUILayout.Height(30f)))
                {
                    _owner.StopNetwork();
                }
            }
            else if (sessionActive)
            {
                GUILayout.Label("недоступно во время сессии", styles.HintLabel);
            }

            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_error))
            {
                GUILayout.Label(_error, styles.ErrorLabel);
            }
            else
            {
                string trimmedIp = (_ipText ?? string.Empty).Trim();
                if (trimmedIp.Length > 0 && !UIManager.IsRadminAddress(trimmedIp))
                {
                    GUILayout.Label("Это не адрес Radmin VPN (ожидается 26.x.x.x) — убедитесь, что хост и клиент в одной сети.", styles.HintLabel);
                }
            }

            GUILayout.Space(10f);

            // ---------------- Журнал ----------------
            GUILayout.Label("ЖУРНАЛ", styles.SectionHeader);
            LobbyLog log = _owner.Log;
            if (_logVersion != log.Version)
            {
                _logVersion = log.Version;
                _scroll = new Vector2(0f, 100000f); // к низу; Unity ограничит по содержимому
            }

            // Перегрузка: (scroll, alwaysShowH, alwaysShowV, styleHScrollbar, styleVScrollbar, styleBackground, options)
            _scroll = GUILayout.BeginScrollView(_scroll, false, true, GUI.skin.horizontalScrollbar, GUI.skin.verticalScrollbar, styles.ScrollView, GUILayout.Height(LogHeight));
            using (new GuiEnabledScope(false))
            {
                GUILayout.TextArea(log.Text, styles.LogArea, GUILayout.ExpandHeight(true), GUILayout.ExpandWidth(true));
            }

            GUILayout.EndScrollView();

            // ---------------- Статус ----------------
            GUILayout.Space(4f);
            GUILayout.Label(_owner.StatusText, styles.StatusBox);
            GUILayout.Label("F10 — закрыть меню. Во время сессии «Создать сервер» и «Подключиться» недоступны.", styles.HintLabel);

            GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
        }

        /// <summary>
        /// Проверяет введённые IP и порт. При ошибке заполняет _error.
        /// </summary>
        /// <param name="ip">IP хоста.</param>
        /// <param name="port">Порт.</param>
        /// <returns>true, если значения корректны.</returns>
        private bool TryGetTarget(out string ip, out int port)
        {
            ip = (_ipText ?? string.Empty).Trim();
            port = 0;
            if (ip.Length == 0)
            {
                _error = "Введите IP-адрес хоста (например 26.1.2.3 — из окна Radmin VPN у хоста).";
                return false;
            }

            IPAddress parsed;
            if (!IPAddress.TryParse(ip, out parsed))
            {
                _error = "Неверный формат IP-адреса: " + ip;
                return false;
            }

            if (!int.TryParse((_portText ?? string.Empty).Trim(), out port) || port < 1 || port > 65535)
            {
                _error = "Порт должен быть числом от 1 до 65535.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Удерживает окно в пределах экрана.
        /// </summary>
        private void ClampToScreen()
        {
            float x = Mathf.Clamp(_rect.x, -_rect.width + 120f, Screen.width - 120f);
            float y = Mathf.Clamp(_rect.y, 0f, Mathf.Max(0f, Screen.height - 60f));
            _rect.x = x;
            _rect.y = y;
        }
    }
}
