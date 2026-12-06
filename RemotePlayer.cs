using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Компонент клона удалённого игрока. Вешается на Instantiate игрового префаба игрока:
    /// на хосте — для каждого клиента, на клиенте — для хоста и остальных клиентов.
    /// Отключает всё локальное управление (Input / Camera / PlayerController.isLocal = false),
    /// интерполирует позицию и поворот к цели (Vector3.Lerp + Quaternion.Slerp) и
    /// воспроизводит анимацию через Animator.SetFloat / SetBool по PlayerAnimationPacket.
    /// </summary>
    public class RemotePlayer : MonoBehaviour
    {
        /// <summary>
        /// Дистанция (м), дальше которой вместо интерполяции выполняется телепорт (снап).
        /// </summary>
        public const float SnapDistance = 5f;

        /// <summary>Хеш параметра Animator "Speed". TODO: проверить в DnSpy имена параметров AnimatorController игрока.</summary>
        private static readonly int SpeedHash = Animator.StringToHash("Speed");

        /// <summary>Хеш параметра Animator "IsWalking". TODO: проверить в DnSpy.</summary>
        private static readonly int IsWalkingHash = Animator.StringToHash("IsWalking");

        /// <summary>Хеш параметра Animator "IsRunning". TODO: проверить в DnSpy.</summary>
        private static readonly int IsRunningHash = Animator.StringToHash("IsRunning");

        /// <summary>Хеш параметра Animator "IsCrouching". TODO: проверить в DnSpy.</summary>
        private static readonly int IsCrouchingHash = Animator.StringToHash("IsCrouching");

        /// <summary>Хеш параметра Animator "IsSitting". TODO: проверить в DnSpy.</summary>
        private static readonly int IsSittingHash = Animator.StringToHash("IsSitting");

        /// <summary>Хеш триггера Animator "Interact". TODO: проверить в DnSpy.</summary>
        private static readonly int InteractHash = Animator.StringToHash("Interact");

        /// <summary>Id пира (NetPeer.Id на хосте) или -1, если пир неизвестен (на клиенте).</summary>
        public int PeerId { get; private set; } = -1;

        /// <summary>Id игрока: 0 = хост, клиентские id = peerId + 1 (см. PlayerSyncHandler).</summary>
        public ushort PlayerId { get; private set; }

        /// <summary>Отображаемое имя игрока.</summary>
        public string PlayerName { get; private set; } = string.Empty;

        /// <summary>Является ли удалённый игрок хостом сессии.</summary>
        public bool IsHost { get; private set; }

        /// <summary>Целевая позиция из последнего PlayerTransformPacket.</summary>
        public Vector3 TargetPosition { get; private set; }

        /// <summary>Целевой yaw в градусах из последнего PlayerTransformPacket.</summary>
        public float TargetYaw { get; private set; }

        /// <summary>Последний принятый тик (устаревшие пакеты отбрасываются).</summary>
        public ushort LastTick { get; private set; }

        /// <summary>Получена ли хотя бы одна трансформация. До этого интерполяция не запускается.</summary>
        public bool HasTarget { get; private set; }

        /// <summary>Идёт (AnimState == Walk).</summary>
        public bool IsWalking { get; private set; }

        /// <summary>Бежит (AnimState == Run).</summary>
        public bool IsRunning { get; private set; }

        /// <summary>
        /// Приседает. В PlayerAnimationPacket пока нет флага приседания — всегда false.
        /// TODO: добавить флаг IsCrouching в PlayerAnimationPacket (Блок 4) и заполнять здесь.
        /// </summary>
        public bool IsCrouching { get; private set; }

        /// <summary>Сидит (за ПК или на мебели).</summary>
        public bool IsSitting { get; private set; }

        /// <summary>NetId объекта, за которым сидит (0 = нет).</summary>
        public ushort SittingTargetId { get; private set; }

        /// <summary>Скорость движения (м/с) из пакета: Speed / 10.</summary>
        public float SpeedMps { get; private set; }

        /// <summary>Animator клона (может быть null, если в префабе его нет).</summary>
        public Animator Animator { get; private set; }

        /// <summary>Хеши параметров, реально присутствующих в AnimatorController (защита от предупреждений Unity).</summary>
        private HashSet<int> _animatorParams;

        /// <summary>Локальное управление уже отключено (флаг против повторного обхода).</summary>
        private bool _localControlDisabled;

        /// <summary>Рендеры клона (кэш, чтобы не искать каждый кадр).</summary>
        private Renderer[] _renderers;

        /// <summary>Исходное состояние enabled рендеров (индекс соответствует <see cref="_renderers"/>).</summary>
        private bool[] _rendererDefaultEnabled;

        /// <summary>Модель сейчас скрыта, потому что стоит вплотную к камере локального игрока.</summary>
        private bool _hiddenByCamera;

        /// <summary>Когда в следующий раз проверять расстояние до камеры.</summary>
        private float _nextVisibilityCheckAt;

        /// <summary>Периодичность проверки «аватар в камере».</summary>
        private const float VisibilityCheckInterval = 0.25f;

        /// <summary>Квадрат расстояния (0.4 м), ближе которого аватар закрывает обзор.</summary>
        private const float HideInsideCameraDistanceSqr = 0.16f;

        /// <summary>Клон уже в цели: интерполяция пропускается (нет нативных обращений к transform каждый кадр), пока не придёт новая цель.</summary>
        private bool _settled;

        /// <summary>Таймер периодической проверки «не сдвинули ли клон внешние силы» (с).</summary>
        private float _settledCheckTimer;

        /// <summary>Квадрат порога «дошёл до цели» (1 см).</summary>
        private const float SettleEpsilonSqr = 0.0001f;

        /// <summary>Порог «доворот завершён», градусы.</summary>
        private const float SettleAngleEpsilon = 0.1f;

        /// <summary>Интервал проверки смещения осевшего клона, с.</summary>
        private const float SettledCheckInterval = 0.5f;

        // Последние значения, переданные в Animator: повторно не пишем (нативные вызовы без изменений — лишняя работа).
        private float _lastAnimatorSpeed = -1f;
        private bool _lastAnimatorWalking;
        private bool _lastAnimatorRunning;
        private bool _lastAnimatorCrouching;
        private bool _lastAnimatorSitting;

        /// <summary>
        /// Ищет Animator и кэширует его параметры.
        /// </summary>
        private void Awake()
        {
            Animator = GetComponentInChildren<Animator>(true);
            CacheAnimatorParameters();
            DisableLocalControl();
        }

        /// <summary>
        /// Инициализирует клона. Вызывается сразу после Instantiate / AddComponent.
        /// </summary>
        /// <param name="peerId">Id пира на хосте или -1.</param>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="playerName">Имя игрока.</param>
        /// <param name="isHost">Является ли игрок хостом.</param>
        /// <param name="position">Начальная позиция (снап, без интерполяции).</param>
        /// <param name="yaw">Начальный yaw в градусах.</param>
        public void Initialize(int peerId, ushort playerId, string playerName, bool isHost, Vector3 position, float yaw)
        {
            PeerId = peerId;
            PlayerId = playerId;
            PlayerName = playerName ?? string.Empty;
            IsHost = isHost;

            TargetPosition = position;
            TargetYaw = yaw;
            HasTarget = false;
            LastTick = 0;
            _settled = false;

            transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            gameObject.name = "RemotePlayer_" + PlayerId + "_" + PlayerName;

            if (Animator == null)
            {
                Animator = GetComponentInChildren<Animator>(true);
                CacheAnimatorParameters();
            }

            DisableLocalControl();
            AlignModelToFeet();
            CacheRenderers();
        }

        /// <summary>
        /// Обновляет имя игрока (например, при повторном спавне).
        /// </summary>
        /// <param name="playerName">Новое имя.</param>
        public void Rename(string playerName)
        {
            if (string.IsNullOrEmpty(playerName))
            {
                return;
            }

            PlayerName = playerName;
            gameObject.name = "RemotePlayer_" + PlayerId + "_" + PlayerName;
        }

        /// <summary>
        /// Применяет трансформацию из PlayerTransformPacket: обновляет цель для интерполяции.
        /// Первый пакет и большие скачки (> SnapDistance) применяются мгновенно.
        /// </summary>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw в градусах.</param>
        /// <param name="tick">Тик пакета (устаревшие отбрасываются).</param>
        /// <returns>true, если пакет принят; false, если он старше последнего.</returns>
        public bool ApplyTransform(Vector3 position, float yaw, ushort tick)
        {
            if (HasTarget && !IsNewerTick(tick, LastTick))
            {
                return false;
            }

            LastTick = tick;
            TargetPosition = position;
            TargetYaw = yaw;
            _settled = false;

            bool snap = !HasTarget || (position - transform.position).sqrMagnitude > SnapDistance * SnapDistance;
            if (snap)
            {
                transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            }

            HasTarget = true;
            return true;
        }

        /// <summary>
        /// Применяет анимацию из PlayerAnimationPacket.
        /// </summary>
        /// <param name="packet">Пакет анимации.</param>
        public void ApplyAnimation(PlayerAnimationPacket packet)
        {
            SetAnimation(packet.AnimState, packet.Speed, packet.IsSitting, packet.SittingPcId);
        }

        /// <summary>
        /// Устанавливает состояние анимации: флаги ходьбы/бега/сидения и скорость.
        /// </summary>
        /// <param name="animState">0=Idle, 1=Walk, 2=Run, 3=Sit, 4=UsePc.</param>
        /// <param name="speed">Скорость в десятых м/с (0–255).</param>
        /// <param name="isSitting">Сидит ли.</param>
        /// <param name="sittingTargetId">NetId объекта, за которым сидит.</param>
        public void SetAnimation(byte animState, byte speed, bool isSitting, ushort sittingTargetId)
        {
            IsWalking = animState == (byte)PlayerAnimState.Walk;
            IsRunning = animState == (byte)PlayerAnimState.Run;
            IsSitting = isSitting || animState == (byte)PlayerAnimState.Sit || animState == (byte)PlayerAnimState.UsePc;
            SittingTargetId = IsSitting ? sittingTargetId : (ushort)0;
            SpeedMps = speed / 10f;

            // TODO: проверить в DnSpy — реальный флаг приседания; в текущем пакете его нет.
            IsCrouching = false;
        }

        /// <summary>
        /// Применяет действие из PlayerStatePacket (сесть / встать / взаимодействие).
        /// </summary>
        /// <param name="packet">Пакет состояния.</param>
        public void ApplyState(PlayerStatePacket packet)
        {
            switch ((PlayerActionType)packet.ActionType)
            {
                case PlayerActionType.SitPc:
                case PlayerActionType.UseFurniture:
                    IsSitting = true;
                    SittingTargetId = packet.TargetNetId;
                    break;

                case PlayerActionType.Stand:
                    IsSitting = false;
                    SittingTargetId = 0;
                    break;

                case PlayerActionType.Interact:
                    if (HasAnimatorParam(InteractHash))
                    {
                        Animator.SetTrigger(InteractHash);
                    }

                    break;
            }
        }

        /// <summary>
        /// Каждый кадр: интерполяция к цели и передача параметров в Animator.
        /// </summary>
        private void Update()
        {
            Interpolate(Time.deltaTime);
            PushAnimator();
            UpdateVisibility();
        }

        /// <summary>
        /// Выравнивает модель по ногам. У чужих ригов опорная точка бывает в центре тела или у головы, из-за чего
        /// клон проваливается в пол или висит в воздухе (в кадре — «торчащий из стены» персонаж). Сдвигаем прямых
        /// потомков так, чтобы нижняя граница рендеров совпала с <c>transform.position</c> — это «точка ног» из сети.
        /// </summary>
        private void AlignModelToFeet()
        {
            Bounds bounds;
            if (!TryGetModelBounds(out bounds))
            {
                return;
            }

            float delta = transform.position.y - bounds.min.y;
            if (Mathf.Abs(delta) < 0.01f)
            {
                return;
            }

            foreach (Transform child in transform)
            {
                Vector3 position = child.position;
                position.y += delta;
                child.position = position;
            }
        }

        /// <summary>
        /// Объединённые границы всех включённых рендеров клона.
        /// </summary>
        /// <param name="bounds">Границы (недействительны, если возвращено false).</param>
        /// <returns>true, если найден хотя бы один рендер.</returns>
        private bool TryGetModelBounds(out Bounds bounds)
        {
            bounds = default(Bounds);
            bool any = false;
            foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || !renderer.enabled)
                {
                    continue;
                }

                if (!any)
                {
                    bounds = renderer.bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            return any;
        }

        /// <summary>
        /// Кэширует рендеры и их исходное состояние enabled — чтобы скрытие у камеры не включало то,
        /// что было выключено изначально (например, служебные или теневые части модели).
        /// </summary>
        private void CacheRenderers()
        {
            _renderers = GetComponentsInChildren<Renderer>(true);
            _rendererDefaultEnabled = new bool[_renderers.Length];
            for (int i = 0; i < _renderers.Length; i++)
            {
                _rendererDefaultEnabled[i] = _renderers[i] != null && _renderers[i].enabled;
            }
        }

        /// <summary>
        /// Скрывает модель, если аватар оказался вплотную к камере локального игрока (чаще всего — оба
        /// заспавнились в одной точке: у каждого своя копия игры, и стартовые позиции совпадают). Иначе тело
        /// закрывает весь экран и кажется, что персонаж «застрял и не может двигаться».
        /// </summary>
        private void UpdateVisibility()
        {
            if (Time.unscaledTime < _nextVisibilityCheckAt)
            {
                return;
            }

            _nextVisibilityCheckAt = Time.unscaledTime + VisibilityCheckInterval;

            Camera camera = Camera.main;
            bool hide = false;
            if (camera != null)
            {
                Vector3 offset = camera.transform.position - transform.position;
                offset.y = 0f; // вблизи считаем только по горизонтали
                hide = offset.sqrMagnitude < HideInsideCameraDistanceSqr
                       && Mathf.Abs(camera.transform.position.y - transform.position.y) < 2.2f;
            }

            if (hide == _hiddenByCamera)
            {
                return;
            }

            _hiddenByCamera = hide;
            if (_renderers == null || _rendererDefaultEnabled == null || _renderers.Length != _rendererDefaultEnabled.Length)
            {
                CacheRenderers();
            }

            if (_renderers == null)
            {
                return;
            }

            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer renderer = _renderers[i];
                if (renderer == null)
                {
                    continue;
                }

                renderer.enabled = hide ? false : _rendererDefaultEnabled[i];
            }
        }

        /// <summary>
        /// Плавное движение к цели: Vector3.Lerp по позиции и Quaternion.Slerp по повороту.
        /// Коэффициент экспоненциальный (независим от FPS): t = 1 - exp(-speed * dt).
        /// </summary>
        /// <param name="deltaTime">Время кадра.</param>
        private void Interpolate(float deltaTime)
        {
            if (!HasTarget)
            {
                return;
            }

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

            float speed = GetInterpolationSpeed();
            float t = 1f - Mathf.Exp(-speed * deltaTime);

            Vector3 position = Vector3.Lerp(transform.position, TargetPosition, t);
            Quaternion targetRotation = Quaternion.Euler(0f, TargetYaw, 0f);
            Quaternion rotation = Quaternion.Slerp(transform.rotation, targetRotation, t);
            transform.SetPositionAndRotation(position, rotation);

            if ((position - TargetPosition).sqrMagnitude < SettleEpsilonSqr
                && Mathf.Abs(Mathf.DeltaAngle(rotation.eulerAngles.y, TargetYaw)) < SettleAngleEpsilon)
            {
                // Дошли: ставим ровно в цель и дальше не трогаем transform до следующего пакета.
                transform.SetPositionAndRotation(TargetPosition, targetRotation);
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
            return (transform.position - TargetPosition).sqrMagnitude < SettleEpsilonSqr
                   && Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.y, TargetYaw)) < SettleAngleEpsilon;
        }

        /// <summary>
        /// Скорость интерполяции из ModConfig (InterpolationSpeed) или 10 по умолчанию.
        /// </summary>
        /// <returns>Скорость интерполяции.</returns>
        private static float GetInterpolationSpeed()
        {
            ModConfig config = InternetCafeMPPlugin.ModSettings;
            return config != null ? Mathf.Max(0.01f, config.InterpolationSpeed.Value) : 10f;
        }

        /// <summary>
        /// Передаёт текущие флаги и скорость в Animator (только существующие параметры).
        /// </summary>
        private void PushAnimator()
        {
            if (Animator == null || _animatorParams == null || _animatorParams.Count == 0)
            {
                return;
            }

            // Пишем в Animator только изменившиеся параметры (обычно 0–1 вызов на пакет вместо 5 на кадр).
            if (SpeedMps != _lastAnimatorSpeed && _animatorParams.Contains(SpeedHash))
            {
                _lastAnimatorSpeed = SpeedMps;
                Animator.SetFloat(SpeedHash, SpeedMps);
            }

            if (IsWalking != _lastAnimatorWalking && _animatorParams.Contains(IsWalkingHash))
            {
                _lastAnimatorWalking = IsWalking;
                Animator.SetBool(IsWalkingHash, IsWalking);
            }

            if (IsRunning != _lastAnimatorRunning && _animatorParams.Contains(IsRunningHash))
            {
                _lastAnimatorRunning = IsRunning;
                Animator.SetBool(IsRunningHash, IsRunning);
            }

            if (IsCrouching != _lastAnimatorCrouching && _animatorParams.Contains(IsCrouchingHash))
            {
                _lastAnimatorCrouching = IsCrouching;
                Animator.SetBool(IsCrouchingHash, IsCrouching);
            }

            if (IsSitting != _lastAnimatorSitting && _animatorParams.Contains(IsSittingHash))
            {
                _lastAnimatorSitting = IsSitting;
                Animator.SetBool(IsSittingHash, IsSitting);
            }
        }

        /// <summary>
        /// Проверяет наличие параметра в Animator.
        /// </summary>
        /// <param name="hash">Хеш параметра.</param>
        /// <returns>true, если параметр существует.</returns>
        private bool HasAnimatorParam(int hash)
        {
            return Animator != null && _animatorParams != null && _animatorParams.Contains(hash);
        }

        /// <summary>
        /// Кэширует хеши параметров AnimatorController, чтобы не дёргать несуществующие параметры.
        /// </summary>
        private void CacheAnimatorParameters()
        {
            _animatorParams = new HashSet<int>();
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
        /// Сравнение тиков с учётом wraparound ushort: true, если tick новее last.
        /// </summary>
        /// <param name="tick">Новый тик.</param>
        /// <param name="last">Последний принятый тик.</param>
        /// <returns>true, если новый тик новее последнего принятого.</returns>
        private static bool IsNewerTick(ushort tick, ushort last)
        {
            return (short)(tick - last) > 0;
        }

        /// <summary>
        /// Отключает всё локальное управление клоном:
        /// компоненты ввода/камеры/контроллера (по имени типа) — enabled = false,
        /// Rigidbody → isKinematic, Animator.applyRootMotion = false,
        /// поле/свойство isLocal = false через рефлексию.
        /// Список имён — плейсхолдер. TODO: проверить в DnSpy реальные компоненты игрока.
        /// </summary>
        private void DisableLocalControl()
        {
            if (_localControlDisabled)
            {
                return;
            }

            _localControlDisabled = true;

            Component[] components = GetComponentsInChildren<Component>(true);
            foreach (Component component in components)
            {
                if (component == null || component == this || component is Transform)
                {
                    continue;
                }

                Rigidbody rigidbody = component as Rigidbody;
                if (rigidbody != null)
                {
                    rigidbody.isKinematic = true;
                    continue;
                }

                Behaviour behaviour = component as Behaviour;
                if (behaviour == null || behaviour is Animator)
                {
                    continue;
                }

                if (IsLocalControlType(behaviour.GetType().Name) || behaviour is Camera || behaviour is AudioListener)
                {
                    behaviour.enabled = false;
                }
            }

            foreach (Behaviour behaviour in GetComponentsInChildren<Behaviour>(true))
            {
                if (behaviour == null)
                {
                    continue;
                }

                Type type = behaviour.GetType();

                FieldInfo field = AccessTools.Field(type, "isLocal");
                if (field != null && field.FieldType == typeof(bool))
                {
                    field.SetValue(behaviour, false);
                    continue;
                }

                PropertyInfo property = AccessTools.Property(type, "isLocal");
                if (property != null && property.CanWrite && property.PropertyType == typeof(bool))
                {
                    property.SetValue(behaviour, false, null);
                }
            }

            if (Animator != null)
            {
                Animator.applyRootMotion = false;
            }
        }

        /// <summary>
        /// Эвристика: относится ли компонент к локальному управлению (ввод, камера, контроллер, движение).
        /// </summary>
        /// <param name="typeName">Имя типа компонента.</param>
        /// <returns>true, если компонент надо отключить.</returns>
        private static bool IsLocalControlType(string typeName)
        {
            return typeName.IndexOf("Input", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Camera", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Controller", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Movement", StringComparison.OrdinalIgnoreCase) >= 0
                   || typeName.IndexOf("Motor", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
