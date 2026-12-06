using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace InternetCafeMP
{
    /// <summary>
    /// Поиск целей для Harmony-патчей экономики и мебели (Блок 7).
    /// Берутся только методы, объявленные в самом типе (DeclaredOnly), со всеми перегрузками,
    /// кроме абстрактных и generic — чтобы не зацепить базовые классы и не промахнуться мимо методов с параметрами.
    /// </summary>
    internal static class PatchTargetFinder
    {
        /// <summary>Флаги поиска: instance/static, public/non-public, только объявленные в типе.</summary>
        private const BindingFlags DeclaredAll = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>
        /// Все перегрузки с указанными именами, объявленные в типе.
        /// </summary>
        /// <param name="type">Тип.</param>
        /// <param name="names">Имена-кандидаты.</param>
        /// <param name="log">Логгер.</param>
        /// <param name="tag">Префикс лога.</param>
        /// <returns>Найденные методы.</returns>
        public static List<MethodBase> DeclaredMethods(Type type, string[] names, ManualLogSource log, string tag)
        {
            List<MethodBase> result = new List<MethodBase>();
            if (type == null)
            {
                return result;
            }

            try
            {
                MethodInfo[] methods = type.GetMethods(DeclaredAll);
                foreach (string name in names)
                {
                    bool found = false;
                    foreach (MethodInfo method in methods)
                    {
                        if (method.Name != name || method.IsAbstract || method.ContainsGenericParameters)
                        {
                            continue;
                        }

                        result.Add(method);
                        found = true;
                        log.LogInfo($"[{tag}] Цель патча: {type.FullName}.{method.Name}({DescribeParameters(method)}).");
                    }

                    if (!found)
                    {
                        log.LogDebug($"[{tag}] {type.FullName}.{name} не найден (пропускаю). TODO: проверить в DnSpy.");
                    }
                }
            }
            catch (Exception ex)
            {
                log.LogError($"[{tag}] Поиск методов в {type.FullName}: {ex}");
            }

            return result;
        }

        /// <summary>
        /// Ищет методы по списку типов-кандидатов (любые классы или только MonoBehaviour).
        /// </summary>
        /// <param name="typeNames">Кандидаты типов.</param>
        /// <param name="monoBehaviourOnly">Ограничить поиск наследниками MonoBehaviour.</param>
        /// <param name="methodNames">Кандидаты имён методов.</param>
        /// <param name="log">Логгер.</param>
        /// <param name="tag">Префикс лога.</param>
        /// <returns>Найденные методы (без дублей).</returns>
        public static List<MethodBase> MethodsOnTypes(string[] typeNames, bool monoBehaviourOnly, string[] methodNames, ManualLogSource log, string tag)
        {
            List<MethodBase> result = new List<MethodBase>();
            HashSet<MethodBase> unique = new HashSet<MethodBase>();
            foreach (string typeName in typeNames)
            {
                Type type = monoBehaviourOnly ? NpcGameBridge.FindMonoBehaviourType(typeName) : NpcGameBridge.FindGameType(typeName);
                if (type == null)
                {
                    continue;
                }

                foreach (MethodBase method in DeclaredMethods(type, methodNames, log, tag))
                {
                    if (unique.Add(method))
                    {
                        result.Add(method);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Строка параметров метода для лога.
        /// </summary>
        /// <param name="method">Метод.</param>
        /// <returns>Типы параметров через запятую.</returns>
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
    /// Кандидаты целей для патчей экономики. Все имена — ПЛЕЙСХОЛДЕРЫ: без изучения реальных классов экономики
    /// в DnSpy (Money / PlayerMoney / Shop / PlayerStats) точные имена методов неизвестны.
    /// </summary>
    internal static class EconomyPatchTargets
    {
        /// <summary>Кандидаты классов с методами изменения денег. TODO: проверить в DnSpy.</summary>
        public static readonly string[] MoneyTypeNames =
        {
            "MoneyManager", "PlayerMoney", "Money", "EconomyManager", "CashManager", "Wallet", "Bank", "BankAccount",
            "FinanceManager", "PlayerStats", "StatsManager", "ShopManager", "PurchaseManager", "StoreManager", "Shop", "GameManager"
        };

        /// <summary>Кандидаты имён методов изменения денег (доход, трата, установка). TODO: проверить в DnSpy.</summary>
        public static readonly string[] ChangeMethodNames =
        {
            "AddMoney", "AddCash", "AddFunds", "AddBalance", "RemoveMoney", "RemoveCash", "RemoveFunds",
            "SpendMoney", "SpendCash", "SubtractMoney", "SubtractBalance", "DeductMoney", "Deduct",
            "SetMoney", "SetBalance", "SetCash", "SetMoneyAmount", "SetCurrentMoney", "SetPlayerMoney", "SetFunds",
            "ChangeMoney", "UpdateMoney", "Pay", "PayMoney", "Buy", "BuyItem", "Purchase", "PurchaseItem",
            "BuyFurniture", "BuyPc", "Spend", "AddIncome", "AddRevenue", "Earn", "EarnMoney", "Charge", "Fine", "PayFine",
            "Deposit", "Withdraw"
        };

        /// <summary>Кэш результата: поиск выполняется один раз (его вызывают и Prefix-, и Postfix-класс патчей).</summary>
        private static List<MethodBase> _cache;

        /// <summary>
        /// Все найденные методы изменения денег (кэшируется).
        /// </summary>
        /// <param name="log">Логгер.</param>
        /// <returns>Методы.</returns>
        public static List<MethodBase> MoneyChangeMethods(ManualLogSource log)
        {
            return _cache ?? (_cache = PatchTargetFinder.MethodsOnTypes(MoneyTypeNames, false, ChangeMethodNames, log, "EconomyPatches"));
        }
    }

    /// <summary>
    /// КЛИЕНТ: Prefix на все методы «потратить деньги / купить / изменить деньги» → return false.
    /// Хост — единственный, кто меняет баланс; клиент только отображает.
    /// Исключение: EconomySyncHandler.IsApplyingAuthoritative — хендлер сам записывает авторитетное значение
    /// (EconomyBridge.TrySetBalance может вызывать тот же SetMoney), тогда вызов пропускается к оригиналу.
    /// В соло (Role.None) и на хосте — без изменений.
    /// </summary>
    [HarmonyPatch]
    internal static class EconomyClientBlockPatches
    {
        /// <summary>Заблокированные методы, о которых уже написано в лог (одно сообщение на метод).</summary>
        private static readonly HashSet<string> LoggedBlocked = new HashSet<string>();

        /// <summary>
        /// Цели: методы изменения денег на классах-кандидатах.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = EconomySyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(EconomyPatchTargets.MoneyChangeMethods(log));
                log.LogInfo($"[EconomyPatches] Client block: целей — {methods.Count} (имена — плейсхолдеры; TODO: DnSpy).");
            }
            catch (Exception ex)
            {
                log.LogError($"[EconomyPatches] Client block TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Prefix: на клиенте блокирует локальное изменение денег.
        /// </summary>
        /// <param name="__originalMethod">Патченный метод.</param>
        /// <returns>false — пропустить оригинал (клиент, не авторитетная запись); true — выполнить.</returns>
        [HarmonyPrefix]
        public static bool Prefix(MethodBase __originalMethod)
        {
            try
            {
                NetworkManager net = NetworkManager.Instance;
                if (net == null || net.Role != NetworkRole.Client)
                {
                    return true;
                }

                if (EconomySyncHandler.IsApplyingAuthoritative)
                {
                    return true;
                }

                string signature = __originalMethod.DeclaringType != null
                    ? __originalMethod.DeclaringType.Name + "." + __originalMethod.Name
                    : __originalMethod.Name;

                if (LoggedBlocked.Add(signature))
                {
                    EconomySyncHandler.Log.LogInfo($"[EconomyPatches] Client: {signature} заблокирован — баланс меняет только хост (клиент отображает).");
                }

                return false;
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogError($"[EconomyPatches] Client block Prefix: {ex}");
                return true;
            }
        }
    }

    /// <summary>
    /// ХОСТ: Postfix на те же методы → EconomySyncHandler.NotifyMoneyChanged → чтение нового баланса → EconomyChange всем.
    /// На клиенте и в соло — без действий.
    /// </summary>
    [HarmonyPatch]
    internal static class EconomyHostNotifyPatches
    {
        /// <summary>
        /// Цели: методы изменения денег на классах-кандидатах.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = EconomySyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(EconomyPatchTargets.MoneyChangeMethods(log));
                log.LogInfo($"[EconomyPatches] Host notify: целей — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[EconomyPatches] Host notify TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Postfix: хост читает баланс и рассылает EconomyChange.
        /// </summary>
        /// <param name="__instance">Экземпляр (не используется — баланс читается через EconomyBridge).</param>
        /// <param name="__originalMethod">Патченный метод (для вывода причины по имени).</param>
        [HarmonyPostfix]
        public static void Postfix(object __instance, MethodBase __originalMethod)
        {
            try
            {
                NetworkManager net = NetworkManager.Instance;
                if (net == null || net.Role != NetworkRole.Host)
                {
                    return;
                }

                EconomySyncHandler.NotifyMoneyChanged(__instance, __originalMethod);
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogError($"[EconomyPatches] Host notify Postfix: {ex}");
            }
        }
    }
}
