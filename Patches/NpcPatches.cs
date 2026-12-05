using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Поиск целей Harmony-патчей NPC по именам-кандидатам из NpcGameBridge.
    /// Берутся только методы, объявленные в самом классе (DeclaredOnly), со всеми перегрузками —
    /// чтобы не зацепить базовый класс персонажа, общий с игроком, и не промахнуться мимо
    /// методов с параметрами (AccessTools.DeclaredMethod без списка типов ищет только метод без аргументов).
    /// </summary>
    internal static class NpcPatchTargets
    {
        /// <summary>Флаги поиска: instance/static, public/non-public, только объявленные в типе.</summary>
        private const BindingFlags DeclaredAll = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>
        /// Методы, объявленные в классе NPC, по именам (все перегрузки).
        /// </summary>
        /// <param name="names">Имена-кандидаты (например, Unity-сообщения Start / OnEnable / OnDisable / OnDestroy).</param>
        /// <param name="log">Логгер.</param>
        /// <returns>Найденные методы.</returns>
        public static List<MethodBase> NpcDeclared(string[] names, ManualLogSource log)
        {
            List<MethodBase> result = new List<MethodBase>();
            Type npcType = NpcGameBridge.NpcType;
            if (npcType == null)
            {
                return result;
            }

            foreach (string name in names)
            {
                AddDeclared(npcType, name, result, log);
            }

            return result;
        }

        /// <summary>
        /// Методы спавна NPC на менеджерах/спавнерах (кандидаты NpcGameBridge.ManagerTypeNames)
        /// и статические фабрики на самом классе NPC.
        /// </summary>
        /// <param name="log">Логгер.</param>
        /// <returns>Найденные методы.</returns>
        public static List<MethodBase> ManagerSpawn(ManualLogSource log)
        {
            List<MethodBase> result = new List<MethodBase>();

            foreach (string typeName in NpcGameBridge.ManagerTypeNames)
            {
                Type type = NpcGameBridge.FindMonoBehaviourType(typeName);
                if (type == null)
                {
                    continue;
                }

                foreach (string methodName in NpcGameBridge.SpawnMethodNames)
                {
                    AddDeclared(type, methodName, result, log);
                }
            }

            Type npcType = NpcGameBridge.NpcType;
            if (npcType != null)
            {
                foreach (string methodName in NpcGameBridge.SpawnMethodNames)
                {
                    AddDeclared(npcType, methodName, result, log);
                }
            }

            return result;
        }

        /// <summary>
        /// Методы оплаты NPC, объявленные в классе NPC (кандидаты NpcGameBridge.PayMethodNames).
        /// </summary>
        /// <param name="log">Логгер.</param>
        /// <returns>Найденные методы.</returns>
        public static List<MethodBase> Pay(ManualLogSource log)
        {
            return NpcDeclared(NpcGameBridge.PayMethodNames, log);
        }

        /// <summary>
        /// Добавляет все перегрузки метода с данным именем, объявленные в типе (кроме абстрактных и generic).
        /// </summary>
        /// <param name="type">Тип.</param>
        /// <param name="name">Имя метода.</param>
        /// <param name="result">Список результатов.</param>
        /// <param name="log">Логгер.</param>
        private static void AddDeclared(Type type, string name, List<MethodBase> result, ManualLogSource log)
        {
            bool found = false;
            foreach (MethodInfo method in type.GetMethods(DeclaredAll))
            {
                if (method.Name != name || method.IsAbstract || method.ContainsGenericParameters)
                {
                    continue;
                }

                result.Add(method);
                found = true;
                log.LogInfo($"[NpcPatches] Цель патча: {type.FullName}.{method.Name}({DescribeParameters(method)}).");
            }

            if (!found)
            {
                log.LogDebug($"[NpcPatches] {type.FullName}.{name} не найден (пропускаю). TODO: проверить в DnSpy.");
            }
        }

        /// <summary>
        /// Строка параметров метода для лога.
        /// </summary>
        /// <param name="method">Метод.</param>
        /// <returns>Список типов параметров через запятую.</returns>
        private static string DescribeParameters(MethodInfo method)
        {
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length == 0)
            {
                return string.Empty;
            }

            string[] names = new string[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                names[i] = parameters[i].ParameterType.Name;
            }

            return string.Join(", ", names);
        }
    }

    /// <summary>
    /// КЛИЕНТ: Prefix на методы спавна NPC (менеджер/спавнер) и на Start компонента NPC.
    /// Локальный спавн блокируется (return false), чтобы не было дублей с клонами хоста.
    /// Если NPC всё же появился (непропатченный путь) — его GameObject уничтожается в Start.
    /// Клоны NpcSyncHandler и клоны игроков (RemotePlayer) не затрагиваются.
    /// В соло (Role.None) и на хосте метод работает как обычно. Имена — плейсхолдеры. TODO: проверить в DnSpy.
    /// </summary>
    [HarmonyPatch]
    internal static class NpcClientSpawnBlockPatches
    {
        /// <summary>Заблокированные методы, о которых уже написано в лог (одно сообщение на метод).</summary>
        private static readonly HashSet<string> LoggedBlocked = new HashSet<string>();

        /// <summary>
        /// Цели: Start класса NPC + методы спавна на менеджерах/спавнерах.
        /// Start — не OnEnable/Awake: они вызываются синхронно внутри Instantiate, когда клон ещё не помечен.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = NpcSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(NpcPatchTargets.NpcDeclared(new[] { "Start" }, log));
                methods.AddRange(NpcPatchTargets.ManagerSpawn(log));
                log.LogInfo($"[NpcPatches] Client spawn-block: целей — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[NpcPatches] Client spawn-block TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Prefix: на клиенте блокирует локальный спавн NPC.
        /// </summary>
        /// <param name="__instance">Экземпляр (NPC или менеджер).</param>
        /// <param name="__originalMethod">Патченный метод.</param>
        /// <returns>false — пропустить оригинал (только клиент); true — выполнить (соло/хост).</returns>
        [HarmonyPrefix]
        public static bool Prefix(object __instance, MethodBase __originalMethod)
        {
            try
            {
                NetworkManager net = NetworkManager.Instance;
                if (net == null || net.Role != NetworkRole.Client)
                {
                    return true;
                }

                Component component = __instance as Component;
                GameObject go = component != null ? component.gameObject : null;

                if (go != null && (NpcSyncHandler.IsRemoteClone(go) || component.GetComponentInParent<RemotePlayer>() != null))
                {
                    // Наш клон NPC или клон игрока: AI на нём и так отключён — Start пропускаем.
                    return false;
                }

                string signature = __originalMethod.DeclaringType != null
                    ? __originalMethod.DeclaringType.Name + "." + __originalMethod.Name
                    : __originalMethod.Name;

                bool npcLifecycle = component != null && NpcGameBridge.IsNpc(component) && !__originalMethod.IsStatic;
                if (npcLifecycle && go != null)
                {
                    if (LoggedBlocked.Add(signature))
                    {
                        NpcSyncHandler.Log.LogWarning($"[NpcPatches] Client: локально заспавненный NPC ({signature}) — объект уничтожен, дубли запрещены. TODO: добавить путь спавна в NpcGameBridge.SpawnMethodNames (DnSpy), чтобы блокировать до Instantiate.");
                    }

                    UnityEngine.Object.Destroy(go);
                }
                else if (LoggedBlocked.Add(signature))
                {
                    NpcSyncHandler.Log.LogInfo($"[NpcPatches] Client: вызов {signature} заблокирован — спавном NPC управляет только хост.");
                }

                return false;
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogError($"[NpcPatches] Client spawn-block Prefix: {ex}");
                return true;
            }
        }
    }

    /// <summary>
    /// ХОСТ: Postfix на методы спавна NPC (OnEnable / Start класса NPC, методы менеджера/спавнера).
    /// Регистрация NPC и отправка NpcSpawn выполняются сверкой со сценой в следующем кадре
    /// (NpcSyncHandler.NotifyNpcChanged) — к этому моменту клоны игроков уже помечены RemotePlayer
    /// и не будут приняты за NPC. На клиенте и в соло — без действий.
    /// </summary>
    [HarmonyPatch]
    internal static class NpcHostSpawnNotifyPatches
    {
        /// <summary>
        /// Цели: OnEnable и Start класса NPC + методы спавна на менеджерах/спавнерах.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = NpcSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(NpcPatchTargets.NpcDeclared(new[] { "OnEnable", "Start" }, log));
                methods.AddRange(NpcPatchTargets.ManagerSpawn(log));
                log.LogInfo($"[NpcPatches] Host spawn-notify: целей — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[NpcPatches] Host spawn-notify TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Postfix: хост просит сверку реестра NPC со сценой в следующем кадре.
        /// </summary>
        [HarmonyPostfix]
        public static void Postfix()
        {
            try
            {
                NetworkManager net = NetworkManager.Instance;
                if (net == null || net.Role != NetworkRole.Host)
                {
                    return;
                }

                NpcSyncHandler.NotifyNpcChanged();
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogError($"[NpcPatches] Host spawn-notify Postfix: {ex}");
            }
        }
    }

    /// <summary>
    /// ХОСТ: Postfix на OnDisable / OnDestroy класса NPC → NpcDespawn всем клиентам.
    /// OnDisable включён, чтобы корректно обработать пул объектов (SetActive(false) вместо Destroy):
    /// повторная активация того же объекта = новый NPC с новым NetId.
    /// Отключённые компоненты клонов игроков (RemotePlayer.DisableLocalControl) в реестре не значатся — no-op.
    /// </summary>
    [HarmonyPatch]
    internal static class NpcHostDespawnNotifyPatches
    {
        /// <summary>
        /// Цели: OnDisable и OnDestroy класса NPC.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = NpcSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(NpcPatchTargets.NpcDeclared(new[] { "OnDisable", "OnDestroy" }, log));
                log.LogInfo($"[NpcPatches] Host despawn-notify: целей — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[NpcPatches] Host despawn-notify TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Postfix: хост снимает NPC с регистрации и рассылает NpcDespawn.
        /// </summary>
        /// <param name="__instance">Экземпляр NPC (используется только Instance ID — объект может быть уже уничтожен).</param>
        [HarmonyPostfix]
        public static void Postfix(object __instance)
        {
            try
            {
                NetworkManager net = NetworkManager.Instance;
                if (net == null || net.Role != NetworkRole.Host)
                {
                    return;
                }

                NpcSyncHandler.NotifyNpcDisabled(__instance as Component);
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogError($"[NpcPatches] Host despawn-notify Postfix: {ex}");
            }
        }
    }

    /// <summary>
    /// Оплата NPC: деньги начисляются ТОЛЬКО на хосте (локальной игрой хоста).
    /// Клиент: Prefix блокирует локальный метод оплаты (return false) — на клиенте баланс не меняется никогда,
    ///         он приходит от EconomySyncHandler (Блок 7) через EconomyChange.
    /// Хост:  Postfix помечает факт оплаты (NpcSyncHandler.NotifyNpcPaid → событие NpcPaid для Блока 7).
    /// Клоны игроков оплату не выполняют. Имена методов — плейсхолдеры. TODO: проверить в DnSpy.
    /// </summary>
    [HarmonyPatch]
    internal static class NpcPaymentPatches
    {
        /// <summary>
        /// Цели: методы оплаты, объявленные в классе NPC.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = NpcSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(NpcPatchTargets.Pay(log));
                log.LogInfo($"[NpcPatches] Payment: целей — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[NpcPatches] Payment TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Prefix: на клиенте и для клонов игроков блокирует начисление денег.
        /// </summary>
        /// <param name="__instance">Экземпляр NPC.</param>
        /// <returns>false — пропустить оригинал (клиент / клон игрока); true — выполнить (хост, соло).</returns>
        [HarmonyPrefix]
        public static bool Prefix(object __instance)
        {
            try
            {
                NetworkManager net = NetworkManager.Instance;
                if (net == null || net.Role == NetworkRole.None)
                {
                    return true;
                }

                Component component = __instance as Component;
                if (component != null && component.GetComponentInParent<RemotePlayer>() != null)
                {
                    return false;
                }

                if (net.Role == NetworkRole.Client)
                {
                    NpcSyncHandler.Log.LogDebug("[NpcPatches] Client: локальная оплата NPC заблокирована — баланс синхронизирует EconomySyncHandler (Блок 7).");
                    return false;
                }
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogError($"[NpcPatches] Payment Prefix: {ex}");
            }

            return true;
        }

        /// <summary>
        /// Postfix: хост помечает оплату NPC (деньги уже начислены игрой хоста).
        /// </summary>
        /// <param name="__instance">Экземпляр NPC.</param>
        [HarmonyPostfix]
        public static void Postfix(object __instance)
        {
            try
            {
                NetworkManager net = NetworkManager.Instance;
                if (net == null || net.Role != NetworkRole.Host)
                {
                    return;
                }

                NpcSyncHandler.NotifyNpcPaid(__instance as Component);
            }
            catch (Exception ex)
            {
                NpcSyncHandler.Log.LogError($"[NpcPatches] Payment Postfix: {ex}");
            }
        }
    }
}
