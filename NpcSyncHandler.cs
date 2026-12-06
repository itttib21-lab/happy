using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Состояние NPC кафе. Значения совпадают с InitialState / NewState / State
    /// в пакетах NpcSpawn, NpcStateChange и NpcTransform (Блок 4).
    /// Реальные имена состояний игры unknown — маппинг по имени enum'а игры см. NpcGameBridge.MapStateName.
    /// </summary>
    public enum NpcState : byte
    {
        /// <summary>Заходит в кафе / идёт к цели.</summary>
        Enter = 0,

        /// <summary>Заказывает (на рецепции).</summary>
        Order = 1,

        /// <summary>Сидит за ПК (играет) — место внутри кафе синхронизируется через это состояние.</summary>
        Play = 2,

        /// <summary>Платит. Деньги начисляются ТОЛЬКО на хосте (локальной игрой хоста); клиентам баланс уходит через EconomySyncHandler (Блок 7).</summary>
        Pay = 3,

        /// <summary>Уходит.</summary>
        Leave = 4,

        /// <summary>Стоит в очереди.</summary>
        Queue = 5,

        /// <summary>Состояние не удалось прочитать из игры (плейсхолдер).</summary>
        Unknown = 255
    }

    /// <summary>
    /// Клон удалённого NPC на клиенте. Не MonoBehaviour: объектами и интерполяцией владеет NpcSyncHandler
    /// (один Update на всех NPC вместо по одному на каждого).
    /// Хранит цель из последнего NpcTransform, применяет Vector3.Lerp + Quaternion.Slerp к ней
    /// и передаёт скорость/сидение в Animator префаба (только существующие параметры).
    /// </summary>
    public sealed class RemoteNpc
    {
        /// <summary>Скачок больше этого (м) применяется мгновенно, а не интерполируется (спавн, телепорт).</summary>
        public const float SnapDistance = 3f;

        /// <summary>Хеш параметра Animator "Speed". TODO: проверить в DnSpy имена параметров AnimatorController NPC.</summary>
        private static readonly int SpeedHash = Animator.StringToHash("Speed");

        /// <summary>Хеш параметра Animator "IsWalking". TODO: проверить в DnSpy.</summary>
        private static readonly int IsWalkingHash = Animator.StringToHash("IsWalking");

        /// <summary>Хеш параметра Animator "IsSitting". TODO: проверить в DnSpy.</summary>
        private static readonly int IsSittingHash = Animator.StringToHash("IsSitting");

        /// <summary>Хеши параметров, реально присутствующих в AnimatorController клона.</summary>
        private readonly HashSet<int> _animatorParams = new HashSet<int>();

        /// <summary>Клон уже в цели: интерполяция пропускается до следующего пакета (нет нативных обращений к transform каждый кадр).</summary>
        private bool _settled;

        /// <summary>Таймер периодической проверки «не сдвинут ли клон внешними силами», с.</summary>
        private float _settledCheckTimer;

        /// <summary>Квадрат порога «дошёл до цели» (1 см).</summary>
        private const float SettleEpsilonSqr = 0.0001f;

        /// <summary>Порог «доворот завершён», градусы.</summary>
        private const float SettleAngleEpsilon = 0.1f;

        /// <summary>Интервал проверки смещения осевшего клона, с.</summary>
        private const float SettledCheckInterval = 0.5f;

        // Последние значения, переданные в Animator: повторно не пишем.
        private float _lastAnimatorSpeed = -1f;
        private bool _lastAnimatorWalking;
        private bool _lastAnimatorSitting;

        /// <summary>NetId NPC (выдаёт хост).</summary>
        public uint NetId { get; }

        /// <summary>Тип NPC: 0=Client, 1=Worker, 2=Visitor.</summary>
        public byte NpcType { get; }

        /// <summary>Id скина (пока 0 — плейсхолдер).</summary>
        public byte SkinId { get; }

        /// <summary>Текущее состояние (см. <see cref="NpcState"/>).</summary>
        public byte State { get; private set; }

        /// <summary>NetId ПК, за которым сидит (0 = нет). TODO: NetId ПК появятся в блоке мира (WorldSync).</summary>
        public ushort TargetPcId { get; private set; }

        /// <summary>Позиция цели из NpcStateChange (например, ПК, за которым NPC сел).</summary>
        public Vector3 StateTargetPos { get; private set; }

        /// <summary>NPC сидит за ПК (состояние Play).</summary>
        public bool IsSeated
        {
            get { return State == (byte)NpcState.Play; }
        }

        /// <summary>Целевая позиция для интерполяции.</summary>
        public Vector3 TargetPosition { get; private set; }

        /// <summary>Целевой yaw (градусы).</summary>
        public float TargetYaw { get; private set; }

        /// <summary>Куда NPC идёт (или где сидит) — из пакета, для отладки/будущей логики.</summary>
        public Vector3 PathTarget { get; private set; }

        /// <summary>Скорость (м/с) из последнего пакета.</summary>
        public float SpeedMps { get; private set; }

        /// <summary>Последний принятый тик (устаревшие пакеты отбрасываются).</summary>
        public ushort LastTick { get; private set; }

        /// <summary>Получена ли хотя бы одна трансформация.</summary>
        public bool HasTarget { get; private set; }

        /// <summary>Instance ID GameObject клона (ключ в реестре клонов хендлера).</summary>
        public int InstanceId { get; }

        /// <summary>GameObject клона.</summary>
        public GameObject GameObject { get; private set; }

        /// <summary>Transform клона.</summary>
        public Transform Transform { get; private set; }

        /// <summary>Animator клона (может быть null).</summary>
        public Animator Animator { get; private set; }

        /// <summary>Отладочная подпись над заглушкой-капсулой (только пока NpcPrefab не найден).</summary>
        public TextMesh DebugLabel { get; set; }

        /// <summary>
        /// Создаёт запись клона по NpcSpawnPacket.
        /// </summary>
        /// <param name="spawn">Пакет спавна.</param>
        /// <param name="gameObject">Уже созданный объект клона (Instantiate выполнен хендлером).</param>
        /// <exception cref="ArgumentNullException">Если gameObject равен null.</exception>
        public RemoteNpc(NpcSpawnPacket spawn, GameObject gameObject)
        {
            if (gameObject == null)
            {
                throw new ArgumentNullException(nameof(gameObject));
            }

            NetId = spawn.NpcNetId;
            NpcType = spawn.NpcType;
            SkinId = spawn.SkinId;
            State = spawn.InitialState;
            GameObject = gameObject;
            Transform = gameObject.transform;
            InstanceId = gameObject.GetInstanceID();
            TargetPosition = spawn.Position;
            TargetYaw = spawn.Yaw;
            PathTarget = spawn.Position;
            Animator = gameObject.GetComponentInChildren<Animator>(true);
            CacheAnimatorParameters();
            UpdateDebugLabel();
        }

        /// <summary>
        /// Применяет NpcTransformPacket: обновляет цель интерполяции, скорость, состояние и целевую точку.
        /// Первый пакет и скачки больше SnapDistance применяются мгновенно.
        /// </summary>
        /// <param name="packet">Пакет трансформации.</param>
        /// <returns>true, если пакет принят; false, если он старше последнего.</returns>
        public bool ApplyTransform(NpcTransformPacket packet)
        {
            if (HasTarget && !IsNewerTick(packet.Tick, LastTick))
            {
                return false;
            }

            LastTick = packet.Tick;
            TargetPosition = packet.Position;
            TargetYaw = packet.Yaw;
            PathTarget = packet.TargetPos;
            SpeedMps = packet.Speed / 10f;
            _settled = false;

            if (State != packet.State)
            {
                State = packet.State;
                UpdateDebugLabel();
            }

            bool snap = !HasTarget || (packet.Position - Transform.position).sqrMagnitude > SnapDistance * SnapDistance;
            if (snap)
            {
                Transform.SetPositionAndRotation(packet.Position, Quaternion.Euler(0f, packet.Yaw, 0f));
            }

            HasTarget = true;
            return true;
        }

        /// <summary>
        /// Применяет NpcStateChangePacket (сесть за ПК / встать / уйти и т.д.).
        /// Позицию не меняет — за неё отвечают NpcTransform (≤ 100 мс).
        /// </summary>
        /// <param name="state">Новое состояние.</param>
        /// <param name="targetPcId">NetId ПК (0 = нет).</param>
        /// <param name="targetPos">Позиция цели.</param>
        public void ApplyState(byte state, ushort targetPcId, Vector3 targetPos)
        {
            State = state;
            TargetPcId = targetPcId;
            StateTargetPos = targetPos;
            UpdateDebugLabel();
        }

        /// <summary>
        /// Плавное движение к цели: Vector3.Lerp по позиции, Quaternion.Slerp по повороту.
        /// Коэффициент экспоненциальный (не зависит от FPS): t = 1 - exp(-speed * dt).
        /// </summary>
        /// <param name="deltaTime">Время кадра.</param>
        /// <param name="interpolationSpeed">Скорость интерполяции (ModConfig.InterpolationSpeed).</param>
        public void Interpolate(float deltaTime, float interpolationSpeed)
        {
            if (!HasTarget || Transform == null)
            {
                return;
            }

            PushAnimator();

            if (_settled)
            {
                // Стоим на месте: раз в SettledCheckInterval убеждаемся, что клон не сдвинулся (физика/сцена).
                _settledCheckTimer += deltaTime;
                if (_settledCheckTimer < SettledCheckInterval)
                {
                    return;
                }

                _settledCheckTimer = 0f;
                if (IsAtTarget())
                {
                    return;
                }

                _settled = false;
            }

            float t = 1f - Mathf.Exp(-Mathf.Max(0.01f, interpolationSpeed) * deltaTime);
            Vector3 position = Vector3.Lerp(Transform.position, TargetPosition, t);
            Quaternion targetRotation = Quaternion.Euler(0f, TargetYaw, 0f);
            Quaternion rotation = Quaternion.Slerp(Transform.rotation, targetRotation, t);
            Transform.SetPositionAndRotation(position, rotation);

            if ((position - TargetPosition).sqrMagnitude < SettleEpsilonSqr
                && Mathf.Abs(Mathf.DeltaAngle(rotation.eulerAngles.y, TargetYaw)) < SettleAngleEpsilon)
            {
                Transform.SetPositionAndRotation(TargetPosition, targetRotation);
                _settled = true;
                _settledCheckTimer = 0f;
            }
        }

        /// <summary>
        /// Проверяет, находится ли клон точно в цели (позиция и поворот).
        /// </summary>
        /// <returns>true, если в цели.</returns>
        private bool IsAtTarget()
        {
            return (Transform.position - TargetPosition).sqrMagnitude < SettleEpsilonSqr
                   && Mathf.Abs(Mathf.DeltaAngle(Transform.eulerAngles.y, TargetYaw)) < SettleAngleEpsilon;
        }

        /// <summary>
        /// Передаёт скорость и флаг сидения в Animator (только существующие параметры).
        /// </summary>
        private void PushAnimator()
        {
            if (Animator == null || _animatorParams.Count == 0)
            {
                return;
            }

            // Пишем в Animator только изменившиеся параметры (вместо 3 нативных вызовов на кадр на каждого NPC).
            bool walking = SpeedMps > 0.3f;
            if (SpeedMps != _lastAnimatorSpeed && _animatorParams.Contains(SpeedHash))
            {
                _lastAnimatorSpeed = SpeedMps;
                Animator.SetFloat(SpeedHash, SpeedMps);
            }

            if (walking != _lastAnimatorWalking && _animatorParams.Contains(IsWalkingHash))
            {
                _lastAnimatorWalking = walking;
                Animator.SetBool(IsWalkingHash, walking);
            }

            if (IsSeated != _lastAnimatorSitting && _animatorParams.Contains(IsSittingHash))
            {
                _lastAnimatorSitting = IsSeated;
                Animator.SetBool(IsSittingHash, IsSeated);
            }
        }

        /// <summary>
        /// Кэширует хеши параметров AnimatorController клона.
        /// </summary>
        private void CacheAnimatorParameters()
        {
            if (Animator == null || Animator.runtimeAnimatorController == null)
            {
                return;
            }

            AnimatorControllerParameter[] parameters = Animator.parameters;
            if (parameters == null)
            {
                return;
            }

            foreach (AnimatorControllerParameter parameter in parameters)
            {
                _animatorParams.Add(parameter.nameHash);
            }
        }

        /// <summary>
        /// Обновляет отладочную подпись (если есть). Вызывается хендлером после того, как подпись создана.
        /// </summary>
        public void RefreshDebugLabel()
        {
            UpdateDebugLabel();
        }

        /// <summary>
        /// Обновляет текст отладочной подписи.
        /// </summary>
        private void UpdateDebugLabel()
        {
            if (DebugLabel == null)
            {
                return;
            }

            DebugLabel.text = IsSeated ? "NPC " + NetId + " Сидит за ПК" : "NPC " + NetId + " " + (NpcState)State;
        }

        /// <summary>
        /// Сравнение тиков с учётом wraparound ushort: true, если tick новее last.
        /// </summary>
        /// <param name="tick">Новый тик.</param>
        /// <param name="last">Последний принятый тик.</param>
        /// <returns>true, если новый тик новее.</returns>
        private static bool IsNewerTick(ushort tick, ushort last)
        {
            return (short)(tick - last) > 0;
        }
    }

    /// <summary>
    /// Синхронизация NPC кафе (посетителей, работников). NPC полностью управляются хостом:
    /// спавн, AI, заказы и оплата выполняются локальной игрой хоста; клиенты только рендерят клоны.
    ///
    /// Хост:
    ///  - реестр NPC: instance ID компонента → запись (NetId, последние отправленные значения);
    ///  - NetId — uint, выдаётся последовательно с 1; повторная регистрация того же NPC исключена;
    ///  - регистрация: Postfix-патчи спавна (NpcPatches) → сверка со сценой в следующем кадре (FindObjectsOfType);
    ///  - каждый тик (100 мс по умолчанию, ModConfig.NpcTransformSendRate) перебирает всех NPC и шлёт
    ///    NpcTransform (позиция, yaw, скорость, state-id, целевая точка) — только если NPC двигается/изменился,
    ///    для неподвижных refresh раз в 1 с (страховка от потерянных Unreliable-пакетов);
    ///  - при смене состояния (например, сел за ПК — Play) шлёт NpcStateChange (ReliableOrdered);
    ///  - при появлении/исчезновении NPC шлёт NpcSpawn / NpcDespawn (ReliableOrdered);
    ///  - оплата: деньги начисляет локальная игра хоста; факт оплаты помечается событием NpcPaid
    ///    для EconomySyncHandler (Блок 7), который разошлёт EconomyChange клиентам.
    ///
    /// Клиент:
    ///  - NpcSpawn → Instantiate клона (префаб NPC или временная капсула), отключение всей AI
    ///    (NavMeshAgent, скрипты поведения), Rigidbody.isKinematic; повторный спавн того же NetId не создаёт дубль;
    ///  - NpcTransform → цель интерполяции (Lerp/Slerp, ModConfig.InterpolationSpeed);
    ///  - NpcStateChange → состояние (сидит за ПК и т.п.);
    ///  - NpcDespawn → Destroy;
    ///  - локальный спавн NPC блокируется патчами; всё, что всё же заспавнилось локально, уничтожается сверкой раз в 1 с.
    ///
    /// Класс NPC игры пока неизвестен (плейсхолдер): поиск по кандидатам Customer/Client/Npc/Visitor —
    /// см. <see cref="NpcGameBridge"/>. Как найти класс в DnSpy — описано там же.
    /// </summary>
    public class NpcSyncHandler : MonoBehaviour
    {
        /// <summary>Интервал сверки реестра NPC со сценой (хост) / поиска локальных дублей (клиент), с.</summary>
        public const float ReconcileIntervalSeconds = 1f;

        /// <summary>Неподвижный NPC: повторная отправка NpcTransform не чаще раза в этот интервал, с.</summary>
        public const float IdleRefreshIntervalSeconds = 1f;

        /// <summary>Минимальное смещение NPC (м), при котором хост шлёт NpcTransform.</summary>
        public const float MoveThresholdMeters = 0.05f;

        /// <summary>Минимальное смещение целевой точки (м), при котором хост шлёт NpcTransform.</summary>
        public const float TargetChangeThresholdMeters = 0.5f;

        /// <summary>Минимальный поворот (градусы), при котором хост шлёт NpcTransform.</summary>
        public const float YawThresholdDegrees = 5f;

        private static NpcSyncHandler _instance;
        private static ManualLogSource _log;
        private static readonly Dictionary<uint, RemoteNpc> EmptyNpcs = new Dictionary<uint, RemoteNpc>();

        /// <summary>
        /// Экземпляр обработчика (singleton). При первом обращении создаёт скрытый GameObject с DontDestroyOnLoad.
        /// </summary>
        public static NpcSyncHandler Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("InternetCafeMP.NpcSyncHandler");
                    go.hideFlags = HideFlags.HideAndDontSave;
                    DontDestroyOnLoad(go);
                    _instance = go.AddComponent<NpcSyncHandler>();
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
                Log.LogWarning("[NpcSync] Не удалось создать NpcSyncHandler.");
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
                    _log = BepInEx.Logging.Logger.CreateLogSource("InternetCafeMP.NpcSync");
                }

                return _log;
            }
        }

        /// <summary>
        /// Хост: NPC оплатил сеанс. Деньги уже начислены локальной игрой хоста.
        /// Аргументы: NetId NPC, сумма (0 = не удалось прочитать), компонент NPC в игре.
        /// Блок 7: EconomySyncHandler подписывается и рассылает EconomyChange с новым балансом клиентам.
        /// </summary>
        public static event Action<uint, int, Component> NpcPaid;

        /// <summary>
        /// Все клоны NPC на клиенте (NetId → RemoteNpc), только для чтения.
        /// </summary>
        public static IReadOnlyDictionary<uint, RemoteNpc> Npcs
        {
            get
            {
                NpcSyncHandler handler = _instance;
                return handler != null
                    ? (IReadOnlyDictionary<uint, RemoteNpc>)handler._npcs
                    : (IReadOnlyDictionary<uint, RemoteNpc>)EmptyNpcs;
            }
        }

        /// <summary>
        /// Число NPC под управлением хоста (0 на клиенте / без сети).
        /// </summary>
        public static int HostNpcCount
        {
            get { return _instance != null ? _instance._hostNpcs.Count : 0; }
        }

        /// <summary>
        /// Хост: NetId NPC по его игровому компоненту (для PcStateChange.OccupiedByNpcId и т.п.).
        /// </summary>
        /// <param name="npc">Компонент NPC (класс из NpcGameBridge.NpcType).</param>
        /// <param name="netId">Найденный NetId или 0.</param>
        /// <returns>true, если NPC зарегистрирован хостом.</returns>
        public static bool TryGetNetId(Component npc, out uint netId)
        {
            netId = 0;
            if (_instance == null || ReferenceEquals(npc, null) || npc == null)
            {
                return false;
            }

            HostNpc rec;
            if (!_instance._hostNpcs.TryGetValue(npc.GetInstanceID(), out rec))
            {
                return false;
            }

            netId = rec.NetId;
            return true;
        }

        /// <summary>
        /// Является ли GameObject клоном NPC, созданным этим обработчиком (используется патчами,
        /// чтобы не принять клон за локальный спавн игры).
        /// </summary>
        /// <param name="go">Проверяемый объект.</param>
        /// <returns>true, если это наш клон.</returns>
        public static bool IsRemoteClone(GameObject go)
        {
            return _instance != null && go != null && _instance._cloneIds.Contains(go.GetInstanceID());
        }

        // ------------------------------------------------------------------
        // Точки входа из PacketRouter (static → Instance)
        // ------------------------------------------------------------------

        /// <summary>NpcSpawn (S→C): хост сообщает о появлении NPC.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnSpawn(NetPeer sender, NpcSpawnPacket packet)
        {
            Instance.HandleSpawn(sender, packet);
        }

        /// <summary>NpcTransform (S→C): позиция/цель/состояние NPC.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnTransform(NetPeer sender, NpcTransformPacket packet)
        {
            Instance.HandleTransform(sender, packet);
        }

        /// <summary>NpcStateChange (S→C): NPC сменил состояние (сел за ПК, платит, уходит...).</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnStateChange(NetPeer sender, NpcStateChangePacket packet)
        {
            Instance.HandleStateChange(sender, packet);
        }

        /// <summary>NpcDespawn (S→C): NPC исчез.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnDespawn(NetPeer sender, NpcDespawnPacket packet)
        {
            Instance.HandleDespawn(sender, packet);
        }

        // ------------------------------------------------------------------
        // Точки входа из Harmony-патчей (Patches/NpcPatches.cs)
        // ------------------------------------------------------------------

        /// <summary>
        /// Хост: игра заспавнила NPC (Postfix на метод спавна). Регистрация выполняется
        /// в следующем кадре сверкой со сценой — к этому моменту RemotePlayer-клоны игроков
        /// уже помечены компонентом и не будут приняты за NPC.
        /// </summary>
        public static void NotifyNpcChanged()
        {
            if (_instance != null)
            {
                _instance._reconcileRequested = true;
            }
        }

        /// <summary>
        /// Хост: компонент NPC отключён/уничтожен игрой (Postfix на OnDisable/OnDestroy) → NpcDespawn.
        /// Вызывается и для отключённых компонентов клонов игроков — те в реестре не значатся, no-op.
        /// </summary>
        /// <param name="npc">Компонент NPC (может быть уже уничтожен — используется только Instance ID).</param>
        public static void NotifyNpcDisabled(Component npc)
        {
            if (_instance != null && !ReferenceEquals(npc, null))
            {
                _instance.UnregisterNpcById(npc.GetInstanceID(), 0);
            }
        }

        /// <summary>
        /// Хост: NPC оплатил (Postfix на метод оплаты) → пометка для Блока 7.
        /// На клиенте не вызывается: локальная оплата блокируется префиксом.
        /// </summary>
        /// <param name="npc">Компонент NPC.</param>
        public static void NotifyNpcPaid(Component npc)
        {
            if (_instance != null)
            {
                _instance.MarkPayment(npc);
            }
        }

        /// <summary>
        /// Хост: отправляет новому клиенту NpcSpawn всех текущих NPC (late-join).
        /// TODO Блок 8: вызывать из процедуры входа клиента (вместе с WorldSnapshot) —
        /// до этого опоздавший клиент увидит только NPC, появившихся после его подключения.
        /// </summary>
        /// <param name="peer">Пир нового клиента.</param>
        public static void SendAllNpcsTo(NetPeer peer)
        {
            if (_instance != null)
            {
                _instance.SendAllTo(peer);
            }
        }

        // ------------------------------------------------------------------
        // Состояние
        // ------------------------------------------------------------------

        /// <summary>Клиент: клоны NPC, NetId → запись.</summary>
        private readonly Dictionary<uint, RemoteNpc> _npcs = new Dictionary<uint, RemoteNpc>();

        /// <summary>Хост: реестр NPC игры, instance ID компонента → запись.</summary>
        private readonly Dictionary<int, HostNpc> _hostNpcs = new Dictionary<int, HostNpc>();

        /// <summary>Клиент: instance ID GameObject'ов клонов (быстрая проверка IsRemoteClone).</summary>
        private readonly HashSet<int> _cloneIds = new HashSet<int>();

        /// <summary>Хост: instance ID NPC, найденных в сцене при последней сверке.</summary>
        private readonly HashSet<int> _seenIds = new HashSet<int>();

        /// <summary>Клиент: NetId, для которых уже логировалось отсутствие клона (защита от спама 10 Гц).</summary>
        private readonly HashSet<uint> _unknownIdsLogged = new HashSet<uint>();

        /// <summary>Буфер ключей для удаления (без модификации словаря в цикле).</summary>
        private readonly List<uint> _purgeNpcs = new List<uint>();

        /// <summary>Буфер ключей для удаления (хост).</summary>
        private readonly List<int> _purgeHost = new List<int>();

        /// <summary>Переиспользуемый writer (LiteNetLib копирует байты при Send).</summary>
        private readonly NetDataWriter _writer = new NetDataWriter();

        /// <summary>Подписан ли на события NetworkManager.</summary>
        private bool _networkSubscribed;

        /// <summary>Интервал NPC-тика (с) = 1 / NpcTransformSendRate (по умолчанию 0.1).</summary>
        private float _sendInterval = 0.1f;

        /// <summary>Накопитель времени NPC-тиков (хост).</summary>
        private float _transformAccumulator;

        /// <summary>Накопитель времени сверки (хост и клиент).</summary>
        private float _reconcileAccumulator;

        /// <summary>Патч попросил внеплановую сверку (хост).</summary>
        private bool _reconcileRequested;

        /// <summary>Следующий NetId (uint, с 1).</summary>
        private uint _nextNetId = 1;

        /// <summary>Предупреждение об отсутствии префаба NPC уже выведено.</summary>
        private bool _prefabWarned;

        // ------------------------------------------------------------------
        // Unity lifecycle
        // ------------------------------------------------------------------

        /// <summary>
        /// Регистрирует singleton, читает конфиг, выводит подсказки по поиску класса NPC, подписывается на сеть.
        /// </summary>
        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Log.LogWarning("[NpcSync] Обнаружен дубликат NpcSyncHandler, удаляю компонент.");
                Destroy(this);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);
            _sendInterval = 1f / Mathf.Max(1, GetSendRateHz());

            // Подсказка для DnSpy: перечисляем в лог все MonoBehaviour игры с Customer/Npc/Visitor/Client в имени.
            NpcGameBridge.LogCandidateTypes(Log);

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
                net.OnDisconnectedFromServer -= HandleDisconnectedFromServer;
            }

            _networkSubscribed = false;
            DespawnAllClones();
            _hostNpcs.Clear();

            if (_instance == this)
            {
                _instance = null;
            }
        }

        /// <summary>
        /// Каждый кадр: хост — тики 100 мс + сверка; клиент — интерполяция клонов + уничтожение локальных дублей.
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
                if (_npcs.Count > 0)
                {
                    Log.LogInfo("[NpcSync] Сеть остановлена — удаляю все клоны NPC.");
                    DespawnAllClones();
                }

                if (_hostNpcs.Count > 0)
                {
                    // Сети нет — пакеты слать некому; при следующем старте хоста реестр соберётся заново.
                    _hostNpcs.Clear();
                }

                _nextNetId = 1;
                _reconcileRequested = false;
                _transformAccumulator = 0f;
                _reconcileAccumulator = 0f;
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
        // Клиент: приём пакетов
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиент: NpcSpawn → создать клона (или обновить существующего — дубль не создаётся).
        /// Хост игнорирует: он сам источник спавнов.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет спавна.</param>
        private void HandleSpawn(NetPeer sender, NpcSpawnPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null)
            {
                return;
            }

            if (net.Role != NetworkRole.Client)
            {
                if (net.Role == NetworkRole.Host)
                {
                    Log.LogWarning("[NpcSync] NpcSpawn получен хостом — игнорирую (хост сам является источником спавнов NPC).");
                }

                return;
            }

            if (sender != net.ServerPeer)
            {
                Log.LogWarning($"[NpcSync] NpcSpawn от {sender.GetEndPointString()} — не сервер, игнорирую.");
                return;
            }

            RemoteNpc existing;
            if (_npcs.TryGetValue(packet.NpcNetId, out existing))
            {
                if (existing.GameObject != null)
                {
                    existing.ApplyState(packet.InitialState, 0, packet.Position);
                    Log.LogInfo($"[NpcSync] Повторный NpcSpawn netId={packet.NpcNetId} — обновляю существующего клона, новый не создаю.");
                    return;
                }

                // Объект уничтожен сменой сцены — пересоздаём.
                _npcs.Remove(packet.NpcNetId);
                _cloneIds.Remove(existing.InstanceId);
            }

            SpawnClone(packet);
        }

        /// <summary>
        /// Клиент: NpcTransform → цель интерполяции клона.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет трансформации.</param>
        private void HandleTransform(NetPeer sender, NpcTransformPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            RemoteNpc remote;
            if (!_npcs.TryGetValue(packet.NpcNetId, out remote) || remote.GameObject == null)
            {
                LogUnknownOnce(packet.NpcNetId, "Transform");
                return;
            }

            remote.ApplyTransform(packet);
        }

        /// <summary>
        /// Клиент: NpcStateChange → состояние клона (сел за ПК / встал / платит / уходит).
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет смены состояния.</param>
        private void HandleStateChange(NetPeer sender, NpcStateChangePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            RemoteNpc remote;
            if (!_npcs.TryGetValue(packet.NpcNetId, out remote) || remote.GameObject == null)
            {
                LogUnknownOnce(packet.NpcNetId, "StateChange");
                return;
            }

            remote.ApplyState(packet.NewState, packet.TargetPcId, packet.TargetPos);
            Log.LogDebug($"[NpcSync] NPC netId={packet.NpcNetId} → {(NpcState)packet.NewState} (pc={packet.TargetPcId}).");
        }

        /// <summary>
        /// Клиент: NpcDespawn → Destroy клона.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет деспавна.</param>
        private void HandleDespawn(NetPeer sender, NpcDespawnPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            RemoteNpc remote;
            if (!_npcs.TryGetValue(packet.NpcNetId, out remote))
            {
                LogUnknownOnce(packet.NpcNetId, "Despawn");
                return;
            }

            _npcs.Remove(packet.NpcNetId);
            _cloneIds.Remove(remote.InstanceId);
            if (remote.GameObject != null)
            {
                Destroy(remote.GameObject);
            }

            Log.LogInfo($"[NpcSync] Client: клон NPC netId={packet.NpcNetId} удалён (reason={packet.Reason}, всего {_npcs.Count}).");
        }

        // ------------------------------------------------------------------
        // Клиент: создание клонов
        // ------------------------------------------------------------------

        /// <summary>
        /// Создаёт клона NPC: Instantiate префаба (плейсхолдер NpcGameBridge.NpcPrefab) или временная капсула,
        /// отключение всей AI, регистрация в реестре.
        /// </summary>
        /// <param name="packet">Пакет спавна.</param>
        private void SpawnClone(NpcSpawnPacket packet)
        {
            GameObject prefab = NpcGameBridge.NpcPrefab;
            GameObject go = null;
            TextMesh label = null;

            if (prefab != null)
            {
                try
                {
                    go = Instantiate(prefab, packet.Position, Quaternion.Euler(0f, packet.Yaw, 0f));
                }
                catch (Exception ex)
                {
                    Log.LogError($"[NpcSync] Не удалось Instantiate префаба NPC: {ex}");
                }
            }

            if (go == null)
            {
                if (prefab == null && !_prefabWarned)
                {
                    _prefabWarned = true;
                    Log.LogWarning("[NpcSync] NpcGameBridge.NpcPrefab не задан (плейсхолдер) — клоны NPC создаются временными капсулами с подписью. TODO: найти префаб NPC в DnSpy.");
                }

                go = CreateFallbackProxy(packet, out label);
            }

            _cloneIds.Add(go.GetInstanceID());
            go.name = "RemoteNpc_" + packet.NpcNetId;

            // Вся AI (NavMeshAgent, скрипты поведения) на клоне отключается до первого Update.
            NpcGameBridge.DisableAi(go, Log);

            RemoteNpc remote = new RemoteNpc(packet, go);
            remote.DebugLabel = label;
            remote.RefreshDebugLabel();
            _npcs[packet.NpcNetId] = remote;

            Log.LogInfo($"[NpcSync] Client: клон NPC netId={packet.NpcNetId} type={packet.NpcType} state={(NpcState)packet.InitialState} {(prefab != null ? "(префаб)" : "(заглушка)")} — всего {_npcs.Count}.");
        }

        /// <summary>
        /// Временная заглушка клона, пока префаб NPC не найден: капсула без коллайдера + подпись NetId/состояния.
        /// </summary>
        /// <param name="packet">Пакет спавна.</param>
        /// <param name="label">Созданная подпись (для обновления текста) или null.</param>
        /// <returns>GameObject заглушки.</returns>
        private static GameObject CreateFallbackProxy(NpcSpawnPacket packet, out TextMesh label)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.transform.SetPositionAndRotation(packet.Position, Quaternion.Euler(0f, packet.Yaw, 0f));

            Collider collider = go.GetComponent<Collider>();
            if (collider != null)
            {
                collider.enabled = false;
            }

            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer != null)
            {
                // Цвет по типу: клиент — жёлтый, работник — синий, посетитель — зелёный.
                renderer.material.color = packet.NpcType == 1 ? Color.blue : packet.NpcType == 2 ? Color.green : Color.yellow;
            }

            GameObject labelGo = new GameObject("DebugLabel");
            labelGo.transform.SetParent(go.transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 1.4f, 0f);
            label = labelGo.AddComponent<TextMesh>();
            label.anchor = TextAnchor.MiddleCenter;
            label.alignment = TextAlignment.Center;
            label.characterSize = 0.08f;
            label.fontSize = 40;
            label.color = Color.white;
            label.text = "NPC " + packet.NpcNetId;
            return go;
        }

        /// <summary>
        /// Удаляет всех клонов (отключение от хоста, остановка сети).
        /// </summary>
        private void DespawnAllClones()
        {
            foreach (KeyValuePair<uint, RemoteNpc> pair in _npcs)
            {
                if (pair.Value.GameObject != null)
                {
                    Destroy(pair.Value.GameObject);
                }
            }

            _npcs.Clear();
            _cloneIds.Clear();
            _unknownIdsLogged.Clear();
        }

        /// <summary>
        /// Убирает из реестра клоны, уничтоженные сменой сцены.
        /// </summary>
        private void PruneDestroyedClones()
        {
            _purgeNpcs.Clear();
            foreach (KeyValuePair<uint, RemoteNpc> pair in _npcs)
            {
                if (pair.Value.GameObject == null)
                {
                    _purgeNpcs.Add(pair.Key);
                }
            }

            foreach (uint netId in _purgeNpcs)
            {
                RemoteNpc remote = _npcs[netId];
                _cloneIds.Remove(remote.InstanceId);
                _npcs.Remove(netId);
                Log.LogDebug($"[NpcSync] Клон NPC netId={netId} уничтожен сценой — исключаю из реестра.");
            }
        }

        /// <summary>
        /// Однократный лог «клона ещё нет» для NetId (пакет пришёл раньше ReliableOrdered-спавна или NPC уже удалён).
        /// </summary>
        /// <param name="netId">NetId NPC.</param>
        /// <param name="kind">Тип пакета.</param>
        private void LogUnknownOnce(uint netId, string kind)
        {
            if (_unknownIdsLogged.Add(netId))
            {
                Log.LogDebug($"[NpcSync] {kind} для неизвестного netId={netId} — жду NpcSpawn (или NPC уже удалён).");
            }
        }

        // ------------------------------------------------------------------
        // Клиент: Update
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиентский кадр: интерполяция всех клонов + раз в секунду поиск локально заспавненных NPC (дублей).
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void UpdateClient(NetworkManager net)
        {
            PruneDestroyedClones();

            float interpolationSpeed = GetInterpolationSpeed();
            foreach (KeyValuePair<uint, RemoteNpc> pair in _npcs)
            {
                pair.Value.Interpolate(Time.deltaTime, interpolationSpeed);
            }

            _reconcileAccumulator += Time.deltaTime;
            if (_reconcileAccumulator >= ReconcileIntervalSeconds)
            {
                _reconcileAccumulator = 0f;
                DestroyLocalNpcDuplicates();
            }
        }

        /// <summary>
        /// Клиент: находит NPC, заспавненных локальной игрой в обход заблокированных методов, и уничтожает их.
        /// Клоны NpcSyncHandler и клоны игроков (RemotePlayer) не трогает.
        /// </summary>
        private void DestroyLocalNpcDuplicates()
        {
            List<Component> all = NpcGameBridge.FindAllNpcs();
            foreach (Component npc in all)
            {
                if (npc == null)
                {
                    continue;
                }

                GameObject go = npc.gameObject;
                if (_cloneIds.Contains(go.GetInstanceID()) || npc.GetComponentInParent<RemotePlayer>() != null)
                {
                    continue;
                }

                Log.LogWarning($"[NpcSync] Client: обнаружен локально заспавненный NPC ({npc.GetType().Name}) — уничтожаю, дубли запрещены. TODO: добавить путь спавна в NpcGameBridge.SpawnMethodNames/ManagerTypeNames (DnSpy), чтобы блокировать до Instantiate.");
                Destroy(go);
            }
        }

        // ------------------------------------------------------------------
        // Хост: Update
        // ------------------------------------------------------------------

        /// <summary>
        /// Хостовый кадр: NPC-тики (100 мс) и сверка реестра со сценой (1 с или по запросу патча).
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void UpdateHost(NetworkManager net)
        {
            _transformAccumulator += Time.deltaTime;
            if (_transformAccumulator >= _sendInterval)
            {
                _transformAccumulator %= _sendInterval;
                TickHostNpcs(net);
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
        /// Один NPC-тик: для каждого NPC читает позицию/yaw/скорость/состояние/цель,
        /// при смене состояния шлёт NpcStateChange, при движении/изменении (или refresh) — NpcTransform.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void TickHostNpcs(NetworkManager net)
        {
            if (_hostNpcs.Count == 0)
            {
                return;
            }

            float now = Time.time;
            float tickDelta = Mathf.Max(_sendInterval, 0.001f);

            _purgeHost.Clear();
            foreach (KeyValuePair<int, HostNpc> pair in _hostNpcs)
            {
                HostNpc rec = pair.Value;
                Component npc = rec.Component;
                if (npc == null)
                {
                    _purgeHost.Add(pair.Key);
                    continue;
                }

                Vector3 position = rec.Transform.position;
                float yaw = rec.Transform.eulerAngles.y;

                byte state;
                ushort targetPcId;
                NpcGameBridge.TryGetState(npc, out state, out targetPcId);
                Vector3 target = NpcGameBridge.GetTarget(npc, rec.Transform, position);

                // Скорость — по смещению с прошлого тика (не зависит от внутренностей AI).
                float speedMps = rec.HasLastTickPosition ? (position - rec.LastTickPosition).magnitude / tickDelta : 0f;
                rec.LastTickPosition = position;
                rec.HasLastTickPosition = true;
                byte speed = (byte)Mathf.Clamp(Mathf.RoundToInt(speedMps * 10f), 0, 255);

                bool stateChanged = state != rec.LastState || targetPcId != rec.LastTargetPcId;
                if (stateChanged)
                {
                    rec.LastState = state;
                    rec.LastTargetPcId = targetPcId;

                    _writer.Reset();
                    new NpcStateChangePacket(rec.NetId, state, targetPcId, target).Serialize(_writer);
                    net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);
                    Log.LogDebug($"[NpcSync] Host: NPC netId={rec.NetId} → {(NpcState)state} (pc={targetPcId})." + (state == (byte)NpcState.Pay ? " Оплата: деньги начисляет локальная игра хоста; перевод клиентам — EconomySyncHandler (Блок 7)." : string.Empty));
                }

                bool moved = (position - rec.LastSentPosition).sqrMagnitude >= MoveThresholdMeters * MoveThresholdMeters;
                bool turned = Mathf.Abs(Mathf.DeltaAngle(rec.LastSentYaw, yaw)) >= YawThresholdDegrees;
                bool targetChanged = (target - rec.LastSentTarget).sqrMagnitude >= TargetChangeThresholdMeters * TargetChangeThresholdMeters;
                bool idleRefresh = now - rec.LastSentTime >= IdleRefreshIntervalSeconds;
                bool pcIdChanged = targetPcId != rec.LastSentTargetPcId;

                if (!moved && !turned && !targetChanged && !stateChanged && !pcIdChanged && !idleRefresh)
                {
                    continue;
                }

                rec.Tick++;
                rec.LastSentPosition = position;
                rec.LastSentYaw = yaw;
                rec.LastSentTarget = target;
                rec.LastSentTime = now;
                rec.LastSentTargetPcId = targetPcId;

                _writer.Reset();
                new NpcTransformPacket(rec.NetId, position, yaw, speed, state, target, rec.Tick).Serialize(_writer);
                net.SendToAll(_writer, DeliveryMethod.Sequenced);
            }

            foreach (int instanceId in _purgeHost)
            {
                Log.LogWarning($"[NpcSync] Host: NPC объект уничтожен без OnDisable/OnDestroy — деспавн netId={_hostNpcs[instanceId].NetId}.");
                UnregisterNpcById(instanceId, 2);
            }
        }

        /// <summary>
        /// Хост: сверяет реестр NPC с объектами в сцене (FindObjectsOfType по классу NPC).
        /// Новые — регистрирует (NpcSpawn), исчезнувшие — deregister (NpcDespawn).
        /// Клоны игроков (RemotePlayer) пропускаются, даже если префаб игрока содержит компонент NPC.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void ReconcileHost(NetworkManager net)
        {
            if (NpcGameBridge.NpcType == null)
            {
                return;
            }

            List<Component> all = NpcGameBridge.FindAllNpcs();
            if (all.Count == 0 && _hostNpcs.Count == 0)
            {
                return;
            }

            _seenIds.Clear();
            foreach (Component npc in all)
            {
                if (npc == null)
                {
                    continue;
                }

                if (npc.GetComponentInParent<RemotePlayer>() != null)
                {
                    continue;
                }

                int instanceId = npc.GetInstanceID();
                _seenIds.Add(instanceId);
                if (!_hostNpcs.ContainsKey(instanceId))
                {
                    RegisterNpc(npc);
                }
            }

            _purgeHost.Clear();
            foreach (int instanceId in _hostNpcs.Keys)
            {
                if (!_seenIds.Contains(instanceId))
                {
                    _purgeHost.Add(instanceId);
                }
            }

            foreach (int instanceId in _purgeHost)
            {
                UnregisterNpcById(instanceId, 0);
            }
        }

        // ------------------------------------------------------------------
        // Хост: реестр NPC
        // ------------------------------------------------------------------

        /// <summary>
        /// Регистрирует NPC игры в реестре хоста: выдаёт NetId, рассылает NpcSpawn всем клиентам.
        /// Повторная регистрация того же компонента и клонов игроков невозможна.
        /// </summary>
        /// <param name="npc">Компонент NPC (класс из NpcGameBridge.NpcType).</param>
        /// <returns>true, если NPC зарегистрирован впервые.</returns>
        private bool RegisterNpc(Component npc)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || npc == null)
            {
                return false;
            }

            if (npc.GetComponentInParent<RemotePlayer>() != null)
            {
                return false;
            }

            int instanceId = npc.GetInstanceID();
            if (_hostNpcs.ContainsKey(instanceId))
            {
                return false;
            }

            uint netId = _nextNetId++;
            Transform transform = npc.transform;
            Vector3 position = transform.position;
            float yaw = transform.eulerAngles.y;

            byte state;
            ushort targetPcId;
            NpcGameBridge.TryGetState(npc, out state, out targetPcId);
            Vector3 target = NpcGameBridge.GetTarget(npc, transform, position);
            byte npcType = NpcGameBridge.GetNpcType(npc);
            byte skinId = NpcGameBridge.GetSkinId(npc);

            HostNpc rec = new HostNpc(npc, netId, state, targetPcId, position, yaw, target, Time.time);
            _hostNpcs[instanceId] = rec;

            _writer.Reset();
            new NpcSpawnPacket(netId, npcType, position, yaw, skinId, state).Serialize(_writer);
            net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);

            Log.LogInfo($"[NpcSync] Host: NPC spawn netId={netId} type={npcType} state={(NpcState)state} ({npc.GetType().Name}; всего NPC: {_hostNpcs.Count}).");
            return true;
        }

        /// <summary>
        /// Снимает NPC с регистрации по instance ID и рассылает NpcDespawn (ReliableOrdered).
        /// Работает и для уже уничтоженных компонентов (используется только Instance ID).
        /// </summary>
        /// <param name="instanceId">Instance ID компонента NPC.</param>
        /// <param name="reason">Причина: 0=Leave, 1=Kick, 2=Timeout (условные).</param>
        /// <returns>true, если NPC был в реестре.</returns>
        private bool UnregisterNpcById(int instanceId, byte reason)
        {
            HostNpc rec;
            if (!_hostNpcs.TryGetValue(instanceId, out rec))
            {
                return false;
            }

            _hostNpcs.Remove(instanceId);

            NetworkManager net = NetworkManager.Instance;
            if (net != null && net.Role == NetworkRole.Host)
            {
                _writer.Reset();
                new NpcDespawnPacket(rec.NetId, reason).Serialize(_writer);
                net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);
            }

            Log.LogInfo($"[NpcSync] Host: NPC despawn netId={rec.NetId} reason={reason} ({rec.TypeName}; всего NPC: {_hostNpcs.Count}).");
            return true;
        }

        /// <summary>
        /// Хост: NPC оплатил сеанс. Деньги уже начислены локальной игрой хоста — здесь только пометка:
        /// событие NpcPaid для EconomySyncHandler (Блок 7), который разошлёт EconomyChange клиентам.
        /// </summary>
        /// <param name="npc">Компонент NPC.</param>
        private void MarkPayment(Component npc)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || ReferenceEquals(npc, null))
            {
                return;
            }

            HostNpc rec;
            if (!_hostNpcs.TryGetValue(npc.GetInstanceID(), out rec))
            {
                Log.LogDebug("[NpcSync] Host: оплата NPC до его регистрации — пометить нельзя, игнорирую.");
                return;
            }

            int amount = NpcGameBridge.GetPaymentAmount(npc);
            Log.LogInfo($"[NpcSync] Host: NPC netId={rec.NetId} оплатил сеанс (amount={amount}; 0 = сумма не прочитана). Деньги начислены локальной игрой хоста; клиентам баланс разошлёт EconomySyncHandler (Блок 7).");
            NpcPaid?.Invoke(rec.NetId, amount, npc);
        }

        /// <summary>
        /// Хост: шлёт конкретному клиенту NpcSpawn всех текущих NPC (для late-join, Блок 8).
        /// </summary>
        /// <param name="peer">Пир клиента.</param>
        private void SendAllTo(NetPeer peer)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || peer == null)
            {
                return;
            }

            int sent = 0;
            foreach (HostNpc rec in _hostNpcs.Values)
            {
                if (rec.Component == null)
                {
                    continue;
                }

                _writer.Reset();
                new NpcSpawnPacket(rec.NetId, NpcGameBridge.GetNpcType(rec.Component), rec.LastSentPosition, rec.LastSentYaw, NpcGameBridge.GetSkinId(rec.Component), rec.LastState).Serialize(_writer);
                net.SendToPeer(peer, _writer, DeliveryMethod.ReliableOrdered);
                sent++;
            }

            Log.LogInfo($"[NpcSync] Host: отправлено {sent} NpcSpawn новому клиенту {peer.GetEndPointString()} (late-join).");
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
        /// Клиент: потеряно соединение с хостом — удаляем всех клонов.
        /// </summary>
        private void HandleDisconnectedFromServer()
        {
            Log.LogWarning("[NpcSync] Соединение с хостом потеряно — удаляю все клоны NPC.");
            DespawnAllClones();
        }

        // ------------------------------------------------------------------
        // Вспомогательные
        // ------------------------------------------------------------------

        /// <summary>
        /// Частота NPC-тиков из конфига (Гц).
        /// </summary>
        /// <returns>Частота, Гц.</returns>
        private static int GetSendRateHz()
        {
            ModConfig config = InternetCafeMPPlugin.ModSettings;
            return config != null ? config.NpcTransformSendRate.Value : 10;
        }

        /// <summary>
        /// Скорость интерполяции клонов из конфига (общая с игроками: ModConfig.InterpolationSpeed).
        /// </summary>
        /// <returns>Скорость интерполяции.</returns>
        private static float GetInterpolationSpeed()
        {
            ModConfig config = InternetCafeMPPlugin.ModSettings;
            return config != null ? Mathf.Max(0.01f, config.InterpolationSpeed.Value) : 10f;
        }

        /// <summary>
        /// Запись NPC в реестре хоста: компонент игры, NetId и последние отправленные значения
        /// (для решения, изменилось ли что-то с прошлого тика).
        /// </summary>
        private sealed class HostNpc
        {
            /// <summary>Компонент NPC в игре (null-check = уничтожен).</summary>
            public readonly Component Component;

            /// <summary>Transform NPC (кэш).</summary>
            public readonly Transform Transform;

            /// <summary>NetId, назначенный хостом.</summary>
            public readonly uint NetId;

            /// <summary>Имя типа NPC для логов.</summary>
            public readonly string TypeName;

            /// <summary>Последнее отправленное состояние (NpcState).</summary>
            public byte LastState;

            /// <summary>Последний отправленный NetId ПК.</summary>
            public ushort LastTargetPcId;

            /// <summary>Последняя отправленная позиция.</summary>
            public Vector3 LastSentPosition;

            /// <summary>Последний отправленный yaw.</summary>
            public float LastSentYaw;

            /// <summary>Последняя отправленная целевая точка.</summary>
            public Vector3 LastSentTarget;

            /// <summary>Последний отправленный NetId ПК (в NpcTransform).</summary>
            public ushort LastSentTargetPcId;

            /// <summary>Время последней отправки NpcTransform (Time.time).</summary>
            public float LastSentTime;

            /// <summary>Позиция на предыдущем тике (для оценки скорости).</summary>
            public Vector3 LastTickPosition;

            /// <summary>Есть ли позиция предыдущего тика.</summary>
            public bool HasLastTickPosition;

            /// <summary>Счётчик тиков NpcTransform (ushort с wraparound).</summary>
            public ushort Tick;

            /// <summary>
            /// Создаёт запись NPC.
            /// </summary>
            /// <param name="component">Компонент NPC.</param>
            /// <param name="netId">NetId.</param>
            /// <param name="state">Начальное состояние.</param>
            /// <param name="targetPcId">NetId ПК.</param>
            /// <param name="position">Позиция спавна.</param>
            /// <param name="yaw">Yaw спавна.</param>
            /// <param name="target">Целевая точка.</param>
            /// <param name="now">Текущее время (Time.time).</param>
            public HostNpc(Component component, uint netId, byte state, ushort targetPcId, Vector3 position, float yaw, Vector3 target, float now)
            {
                Component = component;
                Transform = component.transform;
                NetId = netId;
                TypeName = component.GetType().Name;
                LastState = state;
                LastTargetPcId = targetPcId;
                LastSentPosition = position;
                LastSentYaw = yaw;
                LastSentTarget = target;
                LastSentTargetPcId = targetPcId;
                LastSentTime = now;
            }
        }
    }

    /// <summary>
    /// Плейсхолдер-мост к игровым классам NPC Internet Cafe Simulator 2 (Assembly-CSharp).
    /// Всё ищется по именам-кандидатам через рефлексию, поэтому мод компилируется без game-сборки
    /// и не падает, если имена не совпали. Каждый член — TODO: проверить в DnSpy.
    ///
    /// <remarks>
    /// Как найти класс NPC в DnSpy:
    /// 1. dnSpy → File → Open → &lt;папка игры&gt;/Internet Cafe Simulator 2_Data/Managed/Assembly-CSharp.dll.
    /// 2. Поиск (поле поиска в обозревателе / Ctrl+Shift+K): вводи по очереди Customer, Client, Npc, Visitor —
    ///    dnSpy ищет по именам типов, методов и полей; смотри классы, унаследованные от MonoBehaviour.
    /// 3. Иди от поведения: найди любой вызов NavMeshAgent.SetDestination или Animator.Play у посетителя —
    ///    в dnSpy: правый клик по методу → Analyze → "Used By / Writes" покажет, кто его вызывает;
    ///    DeclaringType этих вызовов и есть AI-класс NPC. То же самое для метода оплаты (поля вида money/cash/balance).
    /// 4. Поиск строк: в поле поиска включи режим строк (dnSpy 6: «s:» или галка Search in strings) по словам
    ///    "Customer", "Reception", "WantedPc", "Order" — строки обычно лежат в классах NPC/менеджера.
    /// 5. Имя префаба: запусти игру, посмотри в иерархии сцены объект вида "Customer(Clone)"; префаб —
    ///    в Resources (ищи Resources.Load("...Customer...")) или в поле менеджера (customerPrefab / npcPrefab).
    /// 6. Запусти игру с модом: в логе BepInEx строки "[NpcSync] Кандидат NPC: ..." перечисляют все MonoBehaviour игры
    ///    с Customer/Npc/Visitor/Client в имени — впиши подходящее в NpcTypeNames; "[NpcSync] Класс NPC: ..." покажет,
    ///    какой кандидат сработал. Имена методов спавна/оплаты — в SpawnMethodNames / PayMethodNames.
    /// </remarks>
    /// </summary>
    internal static class NpcGameBridge
    {
        /// <summary>Кандидаты класса NPC (посетитель кафе). TODO: проверить в DnSpy.</summary>
        public static readonly string[] NpcTypeNames =
        {
            "Customer", "CustomerController", "CustomerAI", "CustomerBehaviour", "CustomerBehavior", "CustomerLogic",
            "NpcCustomer", "CafeCustomer", "InternetCafeCustomer",
            "Npc", "NPC", "NpcController", "NPCController", "NpcAI",
            "Visitor", "VisitorController", "VisitorAI",
            "Client", "ClientController"
        };

        /// <summary>Кандидаты менеджера/спавнера NPC. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ManagerTypeNames =
        {
            "CustomerManager", "CustomerSpawner", "CustomerSpawnManager",
            "NpcSpawner", "NpcManager", "NPCManager", "NpcSpawnManager",
            "VisitorSpawner", "VisitorManager",
            "ClientSpawner", "ClientManager"
        };

        /// <summary>Кандидаты метода спавна NPC (на менеджере или статической фабрике NPC). TODO: проверить в DnSpy.</summary>
        public static readonly string[] SpawnMethodNames =
        {
            "SpawnCustomer", "SpawnNewCustomer", "SpawnRandomCustomer", "SpawnVisitor",
            "SpawnNpc", "SpawnNPC", "SpawnNewNpc", "SpawnClient",
            "CreateCustomer", "CreateNpc", "CreateNPC"
        };

        /// <summary>Кандидаты метода оплаты NPC. TODO: проверить в DnSpy.</summary>
        public static readonly string[] PayMethodNames =
        {
            "Pay", "OnPay", "MakePayment", "PayMoney", "CompletePayment", "OnPaymentComplete", "OnPaid",
            "PayForPc", "PayForPC", "PaySession", "GiveMoney", "LeaveMoney"
        };

        /// <summary>Кандидаты поля состояния NPC (enum/int/string). TODO: проверить в DnSpy.</summary>
        private static readonly string[] StateFieldNames =
        {
            "state", "currentState", "npcState", "customerState", "_state", "aiState", "status", "Status"
        };

        /// <summary>Кандидаты свойства состояния NPC. TODO: проверить в DnSpy.</summary>
        private static readonly string[] StatePropertyNames =
        {
            "State", "CurrentState", "NpcState", "CustomerState", "Status"
        };

        /// <summary>Кандидаты bool-свойства "сидит за ПК". TODO: проверить в DnSpy.</summary>
        private static readonly string[] SeatedPropertyNames =
        {
            "IsSitting", "isSitting", "IsSeated", "IsAtPc", "IsAtPC", "IsUsingPc", "IsPlaying", "IsOnPc"
        };

        /// <summary>Кандидаты поля суммы оплаты. TODO: проверить в DnSpy.</summary>
        private static readonly string[] AmountFieldNames =
        {
            "paymentAmount", "PaymentAmount", "amount", "Amount", "money", "Money", "price", "Price", "payAmount", "PayAmount"
        };

        /// <summary>Полное имя UnityEngine.AI.NavMeshAgent (сравнение по строке — без ссылки на модуль UnityEngine.AI).</summary>
        private const string NavMeshAgentFullName = "UnityEngine.AI.NavMeshAgent";

        private static Type _npcType;
        private static bool _npcTypeResolved;
        private static List<Type> _allTypes;
        private static List<Type> _monoBehaviourTypes;
        private static readonly Dictionary<Type, StateAccessors> StateAccessorCache = new Dictionary<Type, StateAccessors>();
        private static readonly HashSet<string> LoggedUnknownCloneTypes = new HashSet<string>();

        /// <summary>
        /// Класс NPC игры: первый подходящий кандидат (MonoBehaviour). null — не найден, синхронизация NPC неактивна.
        /// </summary>
        public static Type NpcType
        {
            get
            {
                if (!_npcTypeResolved)
                {
                    _npcTypeResolved = true;
                    foreach (string name in NpcTypeNames)
                    {
                        _npcType = FindMonoBehaviourType(name);
                        if (_npcType != null)
                        {
                            break;
                        }
                    }

                    if (_npcType != null)
                    {
                        NpcSyncHandler.Log.LogInfo($"[NpcSync] Класс NPC: {_npcType.FullName} (кандидат-плейсхолдер). TODO: проверить в DnSpy, что это класс посетителей кафе.");
                    }
                    else
                    {
                        NpcSyncHandler.Log.LogWarning("[NpcSync] Класс NPC не найден по кандидатам (" + string.Join(", ", NpcTypeNames) + "). Синхронизация NPC неактивна. TODO: найти класс в DnSpy (Customer/Client/Npc/Visitor) и вписать в NpcGameBridge.NpcTypeNames.");
                    }
                }

                return _npcType;
            }
        }

        /// <summary>
        /// Префаб NPC для Instantiate клонов на клиенте.
        /// TODO: проверить в DnSpy — Resources.Load("...") или поле менеджера (customerPrefab/npcPrefab).
        /// Пока null: NpcSyncHandler создаёт временную капсулу с подписью.
        /// </summary>
        public static GameObject NpcPrefab
        {
            get { return null; }
        }

        /// <summary>
        /// Все неабстрактные классы загруженных сборок (кроме System/Unity/BepInEx/мода). Собирается один раз.
        /// Общий реестр для поиска игровых типов всеми плейсхолдер-мостами (NPC, Economy, World).
        /// </summary>
        private static List<Type> AllTypes
        {
            get
            {
                if (_allTypes == null)
                {
                    _allTypes = CollectGameTypes();
                }

                return _allTypes;
            }
        }

        /// <summary>
        /// Подмножество <see cref="AllTypes"/>: только MonoBehaviour-классы.
        /// </summary>
        private static List<Type> MonoBehaviourTypes
        {
            get
            {
                if (_monoBehaviourTypes == null)
                {
                    _monoBehaviourTypes = new List<Type>();
                    foreach (Type type in AllTypes)
                    {
                        if (typeof(MonoBehaviour).IsAssignableFrom(type))
                        {
                            _monoBehaviourTypes.Add(type);
                        }
                    }
                }

                return _monoBehaviourTypes;
            }
        }

        /// <summary>
        /// Ищет любой игровой класс по простому имени (без namespace) — для менеджеров экономики, времени и т.п.
        /// </summary>
        /// <param name="name">Простое имя класса.</param>
        /// <returns>Тип или null.</returns>
        public static Type FindGameType(string name)
        {
            return FindType(name, false);
        }

        /// <summary>
        /// Ищет MonoBehaviour-класс по простому имени (без namespace) — сначала точное совпадение по полному
        /// имени (<see cref="FindTypeQuiet"/>), затем перебор загруженных сборок с приоритетом Assembly-CSharp.
        /// </summary>
        /// <param name="name">Простое имя класса.</param>
        /// <returns>Тип или null.</returns>
        public static Type FindMonoBehaviourType(string name)
        {
            return FindType(name, true);
        }

        /// <summary>
        /// Ищет MonoBehaviour-класс игры, простое имя которого содержит любую из подстрок (без учёта регистра)
        /// и не содержит ни одной исключающей. Приоритет — Assembly-CSharp. Для эвристик («*PlayerController*», «*Furniture*»).
        /// </summary>
        /// <param name="contains">Подстроки-признаки.</param>
        /// <param name="excludes">Исключающие подстроки (например, Npc, Remote).</param>
        /// <returns>Тип или null.</returns>
        /// <summary>
        /// Все типы игры (Assembly-CSharp и другие загруженные), в простом имени которых есть подстрока.
        /// </summary>
        /// <param name="contains">Подстрока (без учёта регистра).</param>
        /// <returns>Типы (может быть пусто).</returns>
        public static List<Type> FindGameTypesContaining(string contains)
        {
            List<Type> result = new List<Type>();
            if (string.IsNullOrEmpty(contains))
            {
                return result;
            }

            foreach (Type type in AllTypes)
            {
                if (type == null || IsOurType(type))
                {
                    continue;
                }

                if (type.Name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.Add(type);
                }
            }

            return result;
        }

        public static Type FindMonoBehaviourTypeContaining(string[] contains, string[] excludes)
        {
            if (contains == null || contains.Length == 0)
            {
                return null;
            }

            Type fallback = null;
            foreach (Type candidate in MonoBehaviourTypes)
            {
                if (candidate.IsAbstract || candidate.IsGenericTypeDefinition || IsOurType(candidate))
                {
                    continue;
                }

                string name = candidate.Name;
                bool matched = false;
                foreach (string hint in contains)
                {
                    if (name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    continue;
                }

                bool excluded = false;
                if (excludes != null)
                {
                    foreach (string bad in excludes)
                    {
                        if (name.IndexOf(bad, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            excluded = true;
                            break;
                        }
                    }
                }

                if (excluded)
                {
                    continue;
                }

                string assemblyName = candidate.Assembly.GetName().Name ?? string.Empty;
                if (assemblyName == "Assembly-CSharp")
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
        /// Ищет тип по полному имени (например, присланный хостом «Namespace.Furniture» для шаблона мебели на клиенте).
        /// </summary>
        /// <param name="fullName">Полное имя типа.</param>
        /// <returns>Тип или null.</returns>
        public static Type FindTypeByFullName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName))
            {
                return null;
            }

            foreach (Type candidate in AllTypes)
            {
                if (string.Equals(candidate.FullName, fullName, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Относится ли тип к нашей сборке (не трогаем свои классы при поиске игровых).
        /// </summary>
        private static bool IsOurType(Type type)
        {
            string assemblyName = type.Assembly.GetName().Name ?? string.Empty;
            return assemblyName == "InternetCafeMP" || type.Namespace == "InternetCafeMP";
        }

        /// <summary>
        /// Тихий поиск типа по имени. Отличается от <c>AccessTools.TypeByName</c> тем, что не пишет в лог
        /// предупреждение «Could not find type named …» на каждого несовпавшего кандидата — иначе
        /// BepInEx/LogOutput.log заполняется десятками строк HarmonyX и по нему невозможно искать настоящие ошибки.
        /// Поддерживает полное имя с namespace; простые имена ищет вызывающий код перебором сборок.
        /// </summary>
        /// <param name="name">Имя типа (простое или полное).</param>
        /// <returns>Тип или null.</returns>
        private static Type FindTypeQuiet(string name)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOf('.') < 0)
            {
                return null;
            }

            try
            {
                Type direct = Type.GetType(name);
                if (direct != null && direct.IsClass && !IsOurType(direct))
                {
                    return direct;
                }
            }
            catch
            {
                // имя может быть некорректным для Type.GetType — это штатный путь «не найдено»
            }

            foreach (Type candidate in AllTypes)
            {
                if (candidate.FullName == name)
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Общая реализация поиска типа по имени.
        /// </summary>
        /// <param name="name">Простое имя класса.</param>
        /// <param name="monoBehaviourOnly">Ограничить поиск наследниками MonoBehaviour.</param>
        /// <returns>Тип или null.</returns>
        private static Type FindType(string name, bool monoBehaviourOnly)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            Type exact = FindTypeQuiet(name);
            if (exact != null && (!monoBehaviourOnly || typeof(MonoBehaviour).IsAssignableFrom(exact)))
            {
                return exact;
            }

            Type fallback = null;
            foreach (Type candidate in monoBehaviourOnly ? MonoBehaviourTypes : AllTypes)
            {
                if (candidate.Name != name)
                {
                    continue;
                }

                string assemblyName = candidate.Assembly.GetName().Name ?? string.Empty;
                if (assemblyName == "Assembly-CSharp")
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
        /// Является ли компонент экземпляром класса NPC.
        /// </summary>
        /// <param name="component">Компонент.</param>
        /// <returns>true, если это NPC.</returns>
        public static bool IsNpc(Component component)
        {
            Type npcType = NpcType;
            return npcType != null && component != null && npcType.IsInstanceOfType(component);
        }

        /// <summary>
        /// Все активные NPC в сцене (включая клоны — фильтрация на стороне вызывающего).
        /// </summary>
        /// <returns>Массив компонентов NPC.</returns>
        /// <summary>Переиспользуемый буфер FindAllNpcs (метод вызывается раз в секунду; массив от Unity всё равно новый). Вызывающие не сохраняют ссылку.</summary>
        private static readonly List<Component> AllNpcsBuffer = new List<Component>(64);

        /// <summary>
        /// Все активные NPC в сцене (включая клоны — фильтрация на стороне вызывающего).
        /// Возвращается переиспользуемый буфер: он действителен до следующего вызова, менять/сохранять его нельзя
        /// (так избавляемся от List + ToArray + Component[] на каждый вызов — FindObjectsOfType и так аллоцирует свой массив).
        /// </summary>
        /// <returns>Компоненты NPC (пустой список, если тип NPC не найден).</returns>
        public static List<Component> FindAllNpcs()
        {
            Type npcType = NpcType;
            AllNpcsBuffer.Clear();
            if (npcType == null)
            {
                return AllNpcsBuffer;
            }

            UnityEngine.Object[] found = UnityEngine.Object.FindObjectsOfType(npcType);
            foreach (UnityEngine.Object item in found)
            {
                Component component = item as Component;
                if (component != null)
                {
                    AllNpcsBuffer.Add(component);
                }
            }

            return AllNpcsBuffer;
        }

        /// <summary>
        /// Пишет в лог все MonoBehaviour игры с Customer/Npc/Visitor/Client в имени — подсказка для поиска класса в DnSpy.
        /// </summary>
        /// <param name="log">Логгер.</param>
        public static void LogCandidateTypes(ManualLogSource log)
        {
            try
            {
                int count = 0;
                foreach (Type type in MonoBehaviourTypes)
                {
                    if (type == null || IsOurType(type))
                    {
                        continue;
                    }

                    string name = type.Name;
                    if (name.IndexOf("Customer", StringComparison.OrdinalIgnoreCase) < 0
                        && name.IndexOf("Npc", StringComparison.OrdinalIgnoreCase) < 0
                        && name.IndexOf("Visitor", StringComparison.OrdinalIgnoreCase) < 0
                        && name.IndexOf("Client", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    log.LogInfo($"[NpcSync] Кандидат NPC: {type.FullName} ({type.Assembly.GetName().Name}).");
                    if (++count >= 40)
                    {
                        log.LogInfo("[NpcSync] Список кандидатов обрезан до 40.");
                        break;
                    }
                }

                log.LogInfo($"[NpcSync] Кандидатов NPC в загруженных сборках: {count}.");
            }
            catch (Exception ex)
            {
                log.LogDebug($"[NpcSync] LogCandidateTypes: {ex}");
            }
        }

        /// <summary>
        /// Тип NPC для NpcSpawnPacket: 0=Client, 1=Worker, 2=Visitor — по имени класса. TODO: проверить в DnSpy.
        /// </summary>
        /// <param name="npc">Компонент NPC.</param>
        /// <returns>Код типа.</returns>
        public static byte GetNpcType(Component npc)
        {
            if (npc == null)
            {
                return 0;
            }

            string name = npc.GetType().Name;
            if (name.IndexOf("Worker", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Staff", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Employee", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Technician", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 1;
            }

            if (name.IndexOf("Visitor", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Guest", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 2;
            }

            return 0;
        }

        /// <summary>
        /// Id скина NPC. TODO: проверить в DnSpy — поле скина/внешности посетителя. Пока 0.
        /// </summary>
        /// <param name="npc">Компонент NPC.</param>
        /// <returns>0.</returns>
        public static byte GetSkinId(Component npc)
        {
            return 0;
        }

        /// <summary>
        /// Читает текущее состояние NPC: bool-свойство "сидит за ПК" → Play, иначе enum/int-поле состояния,
        /// имя которого маппится в NpcState по ключевым словам. Если ничего не найдено — Unknown (255).
        /// </summary>
        /// <param name="npc">Компонент NPC.</param>
        /// <param name="state">Состояние (NpcState).</param>
        /// <param name="targetPcId">NetId ПК (пока всегда 0 — TODO: появится в блоке мира WorldSync).</param>
        /// <returns>true, если состояние прочитано.</returns>
        public static bool TryGetState(Component npc, out byte state, out ushort targetPcId)
        {
            state = (byte)NpcState.Unknown;
            targetPcId = 0;

            if (npc == null)
            {
                return false;
            }

            StateAccessors accessors = GetStateAccessors(npc.GetType());
            try
            {
                if (accessors.SeatedProperty != null && (bool)accessors.SeatedProperty.GetValue(npc, null))
                {
                    state = (byte)NpcState.Play;
                    return true;
                }

                object value = null;
                if (accessors.StateField != null)
                {
                    value = accessors.StateField.GetValue(npc);
                }
                else if (accessors.StateProperty != null)
                {
                    value = accessors.StateProperty.GetValue(npc, null);
                }

                if (value == null)
                {
                    return false;
                }

                byte mapped;
                if (!accessors.StateValueCache.TryGetValue(value, out mapped))
                {
                    mapped = MapStateName(value.ToString());
                    accessors.StateValueCache[value] = mapped;
                }

                state = mapped;
                return true;
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogDebug($"[NpcSync] TryGetState({npc.GetType().Name}): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Целевая точка NPC: назначение NavMeshAgent (если агент есть и путь активен), иначе текущая позиция.
        /// </summary>
        /// <param name="npc">Компонент NPC (не используется напрямую, оставлен для будущих полей цели).</param>
        /// <param name="transform">Transform NPC.</param>
        /// <param name="position">Текущая позиция NPC.</param>
        /// <returns>Целевая точка.</returns>
        public static Vector3 GetTarget(Component npc, Transform transform, Vector3 position)
        {
            Component agent = FindNavMeshAgent(transform);
            if (agent == null)
            {
                return position;
            }

            try
            {
                AgentAccessors accessors = GetAgentAccessors(agent.GetType());
                if (accessors.HasPath != null && !(bool)accessors.HasPath.GetValue(agent, null))
                {
                    return position;
                }

                object value = accessors.Destination != null ? accessors.Destination.GetValue(agent, null) : null;
                if (value is Vector3)
                {
                    Vector3 target = (Vector3)value;
                    if ((target - position).sqrMagnitude > 0.0025f)
                    {
                        return target;
                    }
                }
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogDebug($"[NpcSync] GetTarget: {ex.Message}");
            }

            return position;
        }

        /// <summary>
        /// Сумма оплаты NPC из полей amount/money/price (int/float). 0 — если не найдена. TODO: проверить в DnSpy.
        /// </summary>
        /// <param name="npc">Компонент NPC.</param>
        /// <returns>Сумма или 0.</returns>
        public static int GetPaymentAmount(Component npc)
        {
            if (npc == null)
            {
                return 0;
            }

            try
            {
                Type type = npc.GetType();
                foreach (string name in AmountFieldNames)
                {
                    FieldInfo field = AccessTools.Field(type, name);
                    if (field == null)
                    {
                        continue;
                    }

                    object value = field.GetValue(npc);
                    if (value is int)
                    {
                        return (int)value;
                    }

                    if (value is float)
                    {
                        return Mathf.RoundToInt((float)value);
                    }
                }
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogDebug($"[NpcSync] GetPaymentAmount: {ex.Message}");
            }

            return 0;
        }

        /// <summary>
        /// Отключает на клоне NPC всю AI-логику:
        ///  - NavMeshAgent (по типу, без ссылки на UnityEngine.AI) и скрипты поведения (эвристика по имени: AI/Agent/Controller/Brain/StateMachine/Logic/Task/Order/Pay/Customer/Npc/...);
        ///  - Rigidbody → isKinematic; Animator.applyRootMotion = false;
        ///  - визуальные скрипты (Visual/Skin/Model/Animation/Look/Label/Particle/...) остаются включёнными;
        ///  - неизвестные типы остаются включёнными и один раз пишутся в Debug-лог — после проверки в DnSpy
        ///    их можно добавить в blacklist (IsAiType).
        /// </summary>
        /// <param name="clone">GameObject клона.</param>
        /// <param name="log">Логгер.</param>
        public static void DisableAi(GameObject clone, ManualLogSource log)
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

                Type type = behaviour.GetType();
                string typeName = type.Name;

                if (IsNavMeshAgentType(type) || IsAiType(typeName))
                {
                    if (behaviour.enabled)
                    {
                        behaviour.enabled = false;
                        log.LogDebug($"[NpcSync] Client: AI-компонент отключён на клоне NPC: {type.FullName}.");
                    }

                    continue;
                }

                if (IsVisualType(typeName))
                {
                    continue;
                }

                if (LoggedUnknownCloneTypes.Add(type.FullName))
                {
                    log.LogDebug($"[NpcSync] Client: неизвестный компонент на клоне NPC оставлен включённым: {type.FullName}. TODO: проверить в DnSpy — при необходимости добавить в NpcGameBridge.IsAiType.");
                }
            }

            foreach (Rigidbody rigidbody in clone.GetComponentsInChildren<Rigidbody>(true))
            {
                if (rigidbody != null)
                {
                    rigidbody.isKinematic = true;
                }
            }
        }

        // ------------------------------------------------------------------
        // Внутренние хелперы
        // ------------------------------------------------------------------

        /// <summary>
        /// Собирает неабстрактные классы загруженных сборок (кроме служебных).
        /// </summary>
        /// <returns>Список типов.</returns>
        private static List<Type> CollectGameTypes()
        {
            List<Type> result = new List<Type>();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic)
                {
                    continue;
                }

                string assemblyName = assembly.GetName().Name ?? string.Empty;
                if (IsIgnoredAssembly(assemblyName))
                {
                    continue;
                }

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types;
                }
                catch
                {
                    continue;
                }

                foreach (Type type in types)
                {
                    if (type != null && type.IsClass && !type.IsAbstract)
                    {
                        result.Add(type);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Служебные сборки, которые не нужно перебирать в поисках класса NPC.
        /// </summary>
        /// <param name="assemblyName">Имя сборки.</param>
        /// <returns>true, если сборку пропускаем.</returns>
        private static bool IsIgnoredAssembly(string assemblyName)
        {
            return assemblyName.StartsWith("System", StringComparison.Ordinal)
                   || assemblyName.StartsWith("mscorlib", StringComparison.Ordinal)
                   || assemblyName.StartsWith("netstandard", StringComparison.Ordinal)
                   || assemblyName.StartsWith("Mono", StringComparison.Ordinal)
                   || assemblyName.StartsWith("Unity", StringComparison.Ordinal)
                   || assemblyName.StartsWith("BepInEx", StringComparison.Ordinal)
                   || assemblyName.StartsWith("0Harmony", StringComparison.Ordinal)
                   || assemblyName.StartsWith("LiteNetLib", StringComparison.Ordinal)
                   || assemblyName == "InternetCafeMP"; // свой мод игровыми классами не считаем
        }

        /// <summary>
        /// Кэширует для типа NPC найденные члены состояния (поиск один раз, чтение — каждый тик).
        /// </summary>
        private sealed class StateAccessors
        {
            public FieldInfo StateField;
            public PropertyInfo StateProperty;
            public PropertyInfo SeatedProperty;

            /// <summary>Кэш «boxed-значение состояния → NpcState»: ToString()/разбор имени только при первом появлении значения.</summary>
            public readonly Dictionary<object, byte> StateValueCache = new Dictionary<object, byte>();
        }

        /// <summary>Кэш свойств NavMeshAgent по типу агента (hasPath/destination).</summary>
        private sealed class AgentAccessors
        {
            public PropertyInfo HasPath;
            public PropertyInfo Destination;
        }

        private static readonly Dictionary<Type, AgentAccessors> AgentAccessorCache = new Dictionary<Type, AgentAccessors>();

        /// <summary>Разрешённый тип UnityEngine.AI.NavMeshAgent (иначе null — тогда поиск перебором компонентов).</summary>
        private static Type _navMeshAgentType;

        /// <summary>Флаг: тип NavMeshAgent уже искали (положительно или отрицательно).</summary>
        private static bool _navMeshAgentTypeResolved;

        /// <summary>
        /// Возвращает (и кэширует) дескрипторы членов состояния для типа NPC.
        /// </summary>
        /// <param name="type">Тип компонента NPC.</param>
        /// <returns>Дескрипторы (могут быть null внутри).</returns>
        private static StateAccessors GetStateAccessors(Type type)
        {
            StateAccessors accessors;
            if (StateAccessorCache.TryGetValue(type, out accessors))
            {
                return accessors;
            }

            accessors = new StateAccessors();

            foreach (string name in SeatedPropertyNames)
            {
                PropertyInfo property = AccessTools.Property(type, name);
                if (property != null && property.CanRead && property.PropertyType == typeof(bool))
                {
                    accessors.SeatedProperty = property;
                    break;
                }
            }

            foreach (string name in StateFieldNames)
            {
                FieldInfo field = AccessTools.Field(type, name);
                if (field != null && IsStateValueType(field.FieldType))
                {
                    accessors.StateField = field;
                    break;
                }
            }

            if (accessors.StateField == null)
            {
                foreach (string name in StatePropertyNames)
                {
                    PropertyInfo property = AccessTools.Property(type, name);
                    if (property != null && property.CanRead && IsStateValueType(property.PropertyType))
                    {
                        accessors.StateProperty = property;
                        break;
                    }
                }
            }

            StateAccessorCache[type] = accessors;
            return accessors;
        }

        /// <summary>
        /// Годится ли тип для хранения состояния NPC (enum, int, byte, string).
        /// </summary>
        /// <param name="type">Тип поля/свойства.</param>
        /// <returns>true, если подходит.</returns>
        private static bool IsStateValueType(Type type)
        {
            return type.IsEnum || type == typeof(int) || type == typeof(byte) || type == typeof(string);
        }

        /// <summary>
        /// Маппинг имени состояния игры (enum.ToString()) в NpcState по ключевым словам. Порядок важен.
        /// </summary>
        /// <param name="name">Имя состояния игры.</param>
        /// <returns>NpcState или Unknown.</returns>
        private static byte MapStateName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return (byte)NpcState.Unknown;
            }

            if (name.IndexOf("Pay", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return (byte)NpcState.Pay;
            }

            if (name.IndexOf("Play", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Pc", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Sit", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Computer", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Gaming", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return (byte)NpcState.Play;
            }

            if (name.IndexOf("Order", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Reception", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Buy", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return (byte)NpcState.Order;
            }

            if (name.IndexOf("Queue", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Wait", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return (byte)NpcState.Queue;
            }

            if (name.IndexOf("Leave", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Exit", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Going", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return (byte)NpcState.Leave;
            }

            if (name.IndexOf("Enter", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Spawn", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Arriv", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return (byte)NpcState.Enter;
            }

            return (byte)NpcState.Unknown;
        }

        /// <summary>
        /// Ищет NavMeshAgent на Transform NPC (по цепочке базовых типов, без ссылки на UnityEngine.AI).
        /// </summary>
        /// <param name="transform">Transform NPC.</param>
        /// <returns>Компонент NavMeshAgent или null.</returns>
        private static Component FindNavMeshAgent(Transform transform)
        {
            if (transform == null)
            {
                return null;
            }

            Type agentType = GetNavMeshAgentType();
            if (agentType != null)
            {
                // Без аллокаций: один нативный вызов вместо GetComponents<Component>() (массив на каждый вызов).
                return transform.GetComponent(agentType);
            }

            // Тип не разрешён (необычная сборка Unity) — старый путь с перебором.
            foreach (Component component in transform.GetComponents<Component>())
            {
                if (component != null && IsNavMeshAgentType(component.GetType()))
                {
                    return component;
                }
            }

            return null;
        }

        /// <summary>
        /// Является ли тип NavMeshAgent (или его наследником).
        /// </summary>
        /// <param name="type">Тип компонента.</param>
        /// <returns>true, если это NavMeshAgent.</returns>
        /// <summary>
        /// Тип NavMeshAgent (UnityEngine.AI или UnityEngine) — разрешается один раз.
        /// </summary>
        /// <returns>Тип или null.</returns>
        private static Type GetNavMeshAgentType()
        {
            if (_navMeshAgentTypeResolved)
            {
                return _navMeshAgentType;
            }

            _navMeshAgentTypeResolved = true;
            foreach (Type candidate in AllTypes)
            {
                if (candidate != null && candidate.FullName == NavMeshAgentFullName)
                {
                    _navMeshAgentType = candidate;
                    break;
                }
            }

            if (_navMeshAgentType == null)
            {
                _navMeshAgentType = Type.GetType("UnityEngine.AI.NavMeshAgent, UnityEngine.AIModule")
                                   ?? Type.GetType("UnityEngine.AI.NavMeshAgent, UnityEngine");
            }

            return _navMeshAgentType;
        }

        /// <summary>
        /// Кэширует hasPath/destination для типа NavMeshAgent (иначе AccessTools.Property на каждом тике каждого NPC).
        /// </summary>
        /// <param name="agentType">Тип агента.</param>
        /// <returns>Акцессоры (поля могут быть null).</returns>
        private static AgentAccessors GetAgentAccessors(Type agentType)
        {
            AgentAccessors accessors;
            if (AgentAccessorCache.TryGetValue(agentType, out accessors))
            {
                return accessors;
            }

            accessors = new AgentAccessors();
            try
            {
                accessors.HasPath = AccessTools.Property(agentType, "hasPath");
                accessors.Destination = AccessTools.Property(agentType, "destination");
            }
            catch (Exception)
            {
                // доступ к свойствам не критичен: цель = текущая позиция
            }

            AgentAccessorCache[agentType] = accessors;
            return accessors;
        }

        private static bool IsNavMeshAgentType(Type type)
        {
            for (Type current = type; current != null; current = current.BaseType)
            {
                if (current.FullName == NavMeshAgentFullName)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Эвристика: имя компонента похоже на AI/поведение NPC (такие на клоне отключаются).
        /// </summary>
        /// <param name="typeName">Имя типа.</param>
        /// <returns>true, если компонент надо отключить.</returns>
        internal static bool IsAiType(string typeName)
        {
            return typeName.IndexOf("AI", StringComparison.Ordinal) >= 0
                   || typeName.IndexOf("Agent", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Behaviour", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Behavior", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Controller", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Brain", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("StateMachine", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Logic", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Task", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Order", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Pay", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Wallet", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Economy", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Customer", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Npc", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Visitor", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Nav", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Mover", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Movement", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Эвристика: имя компонента похоже на визуальный (скин, модель, анимация, подпись) — такие остаются включёнными.
        /// </summary>
        /// <param name="typeName">Имя типа.</param>
        /// <returns>true, если компонент визуальный.</returns>
        internal static bool IsVisualType(string typeName)
        {
            return typeName.IndexOf("Visual", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Skin", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Model", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Animation", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Animator", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Look", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Label", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Name", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Billboard", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Render", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Shadow", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Hair", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Cloth", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
