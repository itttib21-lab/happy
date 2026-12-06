using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using BepInEx.Logging;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Общий поиск игровых типов и членов (полей/свойств) по именам-кандидатам.
    /// Используется EconomyBridge и WorldBridge: находит член либо статический на типе-кандидате,
    /// либо экземплярный — на синглтоне (static Instance) или объекте сцены (FindObjectOfType).
    /// Всё через рефлексию, поэтому мод компилируется без Assembly-CSharp.
    /// Все имена — плейсхолдеры. TODO: проверить в DnSpy.
    /// </summary>
    internal static class GameMemberLocator
    {
        /// <summary>Кандидаты имени статического синглтона.</summary>
        private static readonly string[] SingletonNames = { "Instance", "instance", "_instance", "Inst", "inst", "_inst", "Singleton", "singleton" };

        /// <summary>Числовые типы, допустимые для читаемых членов (деньги, время, уровень и т.п.).</summary>
        public static readonly Type[] NumberTypes =
        {
            typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double)
        };

        /// <summary>
        /// Ищет игровой класс по простому имени (любой, не только MonoBehaviour).
        /// </summary>
        /// <param name="name">Простое имя класса.</param>
        /// <returns>Тип или null.</returns>
        public static Type FindType(string name)
        {
            return NpcGameBridge.FindGameType(name);
        }

        /// <summary>
        /// Ищет игровой класс по списку простых имён (первый найденный).
        /// </summary>
        /// <param name="names">Простые имена классов.</param>
        /// <returns>Тип или null.</returns>
        public static Type FindFirstType(string[] names)
        {
            if (names == null)
            {
                return null;
            }

            foreach (string name in names)
           {
                Type type = FindType(name);
                if (type != null)
                {
                    return type;
                }
            }

            return null;
        }

        /// <summary>
        /// Возвращает экземпляр синглтона типа: static Instance/instance (свойство или поле),
        /// иначе — объект сцены (FindObjectOfType) для MonoBehaviour.
        /// </summary>
        /// <param name="type">Тип.</param>
        /// <returns>Экземпляр или null.</returns>
        public static object TryGetSingleton(Type type)
        {
            if (type == null)
            {
                return null;
            }

            try
            {
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                foreach (string name in SingletonNames)
                {
                    PropertyInfo property = type.GetProperty(name, flags);
                    if (property != null && property.GetMethod != null && property.GetMethod.IsStatic)
                    {
                        return property.GetValue(null, null);
                    }

                    FieldInfo field = type.GetField(name, flags);
                    if (field != null && field.IsStatic)
                    {
                        return field.GetValue(null);
                    }
                }

                if (typeof(MonoBehaviour).IsAssignableFrom(type))
                {
                    return UnityEngine.Object.FindObjectOfType(type);
                }
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[GameMemberLocator] TryGetSingleton({type.Name}): {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Ищет поле или свойство по списку имён (точное совпадение, затем регистронезависимое) с допустимыми типами.
        /// </summary>
        /// <param name="type">Тип, с которого начинать поиск (далее — по цепочке базовых классов до UnityEngine.Object).</param>
        /// <param name="names">Имена-кандидаты.</param>
        /// <param name="statik">Искать статический член (иначе экземплярный).</param>
        /// <param name="allowedTypes">Допустимые типы члена (или базовые типы для них); enum допустим, если в списке есть int.</param>
        /// <returns>FieldInfo / PropertyInfo или null.</returns>
        public static MemberInfo FindMember(Type type, string[] names, bool statik, Type[] allowedTypes)
        {
            if (type == null)
            {
                return null;
            }

            try
            {
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly | (statik ? BindingFlags.Static : BindingFlags.Instance);

                // Идём по цепочке наследования, пока не упрёмся в UnityEngine.Object/object (там наших имён нет).
                for (Type current = type; current != null && current != typeof(UnityEngine.Object) && current != typeof(object); current = current.BaseType)
                {
                    MemberInfo member = FindDeclaredMember(current, names, flags, allowedTypes);
                    if (member != null)
                    {
                        return member;
                    }
                }
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[GameMemberLocator] FindMember({type.Name}): {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Ищет член среди объявленных в одном типе: точное имя, затем регистронезависимое.
        /// </summary>
        /// <param name="type">Тип.</param>
        /// <param name="names">Имена-кандидаты.</param>
        /// <param name="flags">Флаги рефлексии (уже содержат DeclaredOnly и Static/Instance).</param>
        /// <param name="allowedTypes">Допустимые типы члена.</param>
        /// <returns>FieldInfo / PropertyInfo или null.</returns>
        private static MemberInfo FindDeclaredMember(Type type, string[] names, BindingFlags flags, Type[] allowedTypes)
        {
            foreach (string name in names)
            {
                FieldInfo field = type.GetField(name, flags);
                if (field != null && IsAllowed(field.FieldType, allowedTypes))
                {
                    return field;
                }

                PropertyInfo property = type.GetProperty(name, flags);
                if (property != null && IsAllowed(property.PropertyType, allowedTypes))
                {
                    return property;
                }
            }

            FieldInfo[] fields = type.GetFields(flags);
            PropertyInfo[] properties = type.GetProperties(flags);
            foreach (string name in names)
            {
                foreach (FieldInfo field in fields)
                {
                    if (string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase) && IsAllowed(field.FieldType, allowedTypes))
                    {
                        return field;
                    }
                }

                foreach (PropertyInfo property in properties)
                {
                    if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && IsAllowed(property.PropertyType, allowedTypes))
                    {
                        return property;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Ищет член по кандидатам типов: сначала static-член на самом типе, затем экземплярный на синглтоне типа.
        /// </summary>
        /// <param name="typeNames">Кандидаты типов (по порядку приоритета).</param>
        /// <param name="memberNames">Кандидаты имени члена.</param>
        /// <param name="allowedTypes">Допустимые типы члена.</param>
        /// <param name="target">Целевой объект (null для static-члена).</param>
        /// <param name="declaringType">Тип, на котором найден член.</param>
        /// <returns>FieldInfo / PropertyInfo или null.</returns>
        public static MemberInfo FindMemberOnTypeOrSingleton(string[] typeNames, string[] memberNames, Type[] allowedTypes, out object target, out Type declaringType)
        {
            target = null;
            declaringType = null;

            foreach (string typeName in typeNames)
            {
                Type type = FindType(typeName);
                if (type == null)
                {
                    continue;
                }

                MemberInfo member = FindMember(type, memberNames, true, allowedTypes);
                if (member != null)
                {
                    declaringType = type;
                    return member;
                }

                object instance = TryGetSingleton(type);
                if (instance != null)
                {
                    member = FindMember(type, memberNames, false, allowedTypes);
                    if (member != null)
                    {
                        target = instance;
                        declaringType = type;
                        return member;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Годится ли тип члена: входит в допустимые (или наследует их); enum допустим, если среди допустимых есть int.
        /// </summary>
        /// <param name="memberType">Тип члена.</param>
        /// <param name="allowedTypes">Допустимые типы.</param>
        /// <returns>true, если подходит.</returns>
        private static bool IsAllowed(Type memberType, Type[] allowedTypes)
        {
            if (memberType == null || allowedTypes == null)
            {
                return false;
            }

            bool allowEnums = false;
            foreach (Type allowed in allowedTypes)
            {
                if (allowed.IsAssignableFrom(memberType))
                {
                    return true;
                }

                if (allowed == typeof(int))
                {
                    allowEnums = true;
                }
            }

            return allowEnums && memberType.IsEnum;
        }

        /// <summary>
        /// Тип члена (поле или свойство).
        /// </summary>
        /// <param name="member">FieldInfo / PropertyInfo.</param>
        /// <returns>Тип.</returns>
        public static Type GetMemberType(MemberInfo member)
        {
            FieldInfo field = member as FieldInfo;
            return field != null ? field.FieldType : ((PropertyInfo)member).PropertyType;
        }

        /// <summary>
        /// Доступен ли член для записи.
        /// </summary>
        /// <param name="member">FieldInfo / PropertyInfo.</param>
        /// <returns>true, если записывать можно.</returns>
        public static bool CanWrite(MemberInfo member)
        {
            FieldInfo field = member as FieldInfo;
            if (field != null)
            {
                return !field.IsInitOnly && !field.IsLiteral;
            }

            PropertyInfo property = (PropertyInfo)member;
            return property.CanWrite && property.SetMethod != null;
        }

        /// <summary>
        /// Читает член как число (double). enum → базовый тип.
        /// </summary>
        /// <param name="member">FieldInfo / PropertyInfo.</param>
        /// <param name="target">Объект (null для static).</param>
        /// <returns>Значение или 0 при ошибке.</returns>
        public static double ReadNumber(MemberInfo member, object target)
        {
            try
            {
                object value = ReadRaw(member, target);
                if (value == null)
                {
                    return 0;
                }

                if (value.GetType().IsEnum)
                {
                    value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
                }

                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[GameMemberLocator] ReadNumber({member.Name}): {ex.Message}");
                return 0;
            }
        }

        /// <summary>
        /// Читает член как bool.
        /// </summary>
        /// <param name="member">FieldInfo / PropertyInfo.</param>
        /// <param name="target">Объект (null для static).</param>
        /// <returns>Значение или false при ошибке.</returns>
        public static bool ReadBool(MemberInfo member, object target)
        {
            try
            {
                object value = ReadRaw(member, target);
                return value is bool && (bool)value;
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[GameMemberLocator] ReadBool({member.Name}): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Записывает число в член (с приведением к типу члена, включая enum).
        /// </summary>
        /// <param name="member">FieldInfo / PropertyInfo.</param>
        /// <param name="target">Объект (null для static).</param>
        /// <param name="value">Значение.</param>
        /// <returns>true, если записано.</returns>
        public static bool TryWriteNumber(MemberInfo member, object target, double value)
        {
            try
            {
                if (!CanWrite(member))
                {
                    return false;
                }

                Type memberType = GetMemberType(member);
                object converted;
                if (memberType.IsEnum)
                {
                    object underlying = Convert.ChangeType(value, Enum.GetUnderlyingType(memberType), CultureInfo.InvariantCulture);
                    converted = Enum.ToObject(memberType, underlying);
                }
                else
                {
                    converted = Convert.ChangeType(value, memberType, CultureInfo.InvariantCulture);
                }

                FieldInfo field = member as FieldInfo;
                if (field != null)
                {
                    field.SetValue(target, converted);
                }
                else
                {
                    ((PropertyInfo)member).SetValue(target, converted, null);
                }

                return true;
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[GameMemberLocator] TryWriteNumber({member.Name}): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Сырое значение члена.
        /// </summary>
        /// <param name="member">FieldInfo / PropertyInfo.</param>
        /// <param name="target">Объект (null для static).</param>
        /// <returns>Значение.</returns>
        public static object ReadRaw(MemberInfo member, object target)
        {
            FieldInfo field = member as FieldInfo;
            return field != null ? field.GetValue(target) : ((PropertyInfo)member).GetValue(target, null);
        }

        /// <summary>
        /// Описание члена для логов: "Type.Instance.member" / "Type.member".
        /// </summary>
        /// <param name="declaringType">Тип.</param>
        /// <param name="member">Член.</param>
        /// <returns>Строка описания.</returns>
        public static string Describe(Type declaringType, MemberInfo member)
        {
            if (member == null)
            {
                return "null";
            }

            Type owner = declaringType ?? member.DeclaringType;
            string prefix = owner != null ? owner.FullName : "?";
            FieldInfo field = member as FieldInfo;
            bool statik = field != null ? field.IsStatic : ((PropertyInfo)member).GetMethod != null && ((PropertyInfo)member).GetMethod.IsStatic;
            return prefix + (statik ? "." : ".Instance.") + member.Name;
        }
    }

    /// <summary>
    /// Плейсхолдер-мост к классу денег игры (Assembly-CSharp). Все имена — кандидаты. TODO: проверить в DnSpy.
    ///
    /// <remarks>
    /// Стратегия поиска в DnSpy (классы экономики):
    /// 1. Открой Assembly-CSharp.dll. В поиске вводи по очереди: Money, PlayerMoney, Cash, Bank, Wallet, Shop, PlayerStats, Stats, Economy, Finance.
    /// 2. Иди от UI: найди текст баланса в игре (иерархия сцены, объект вида "MoneyText"), в dnSpy найди скрипт, который его обновляет
    ///    (Search → "money" в строках/полях). Поле/свойство, которое он читает, и есть баланс; его класс — MoneyTypeNames, имя — BalanceNames.
    /// 3. Иди от изменения: у поля баланса в dnSpy правый клик → Analyze → "Writes" покажет все методы, которые его меняют
    ///    (AddMoney / SpendMoney / SetMoney ...). Это цели для EconomyPatches (ChangeMethodNames) и метод для отображения (SetMethodNames).
    /// 4. Магазин: ищи классы Shop/Store/Catalog с таблицей предметов (id, цена, префаб) — это источники GetPrice/TryPurchase и WorldBridge.GetPrefab.
    /// 5. Запусти игру с модом: "[EconomySync] Money: ..." показывает, что сработало; "не найден" — впиши реальные имена.
    /// Хост — единственный, кто меняет баланс (локальной игрой); клиент только отображает значение из пакетов.
    /// </remarks>
    /// </summary>
    internal static class EconomyBridge
    {
        /// <summary>Кандидаты класса денег/экономики. TODO: проверить в DnSpy.</summary>
        public static readonly string[] MoneyTypeNames =
        {
            "MoneyManager", "PlayerMoney", "Money", "EconomyManager", "CashManager", "Wallet", "Bank", "BankAccount",
            "FinanceManager", "PlayerStats", "StatsManager", "ShopManager", "PurchaseManager", "StoreManager", "Shop", "GameManager"
        };

        /// <summary>Кандидаты имени члена баланса (int/float). TODO: проверить в DnSpy.</summary>
        public static readonly string[] BalanceNames =
        {
            "money", "Money", "balance", "Balance", "cash", "Cash", "currentMoney", "CurrentMoney", "moneyAmount", "MoneyAmount",
            "currentBalance", "CurrentBalance", "_money", "_balance", "_cash", "funds", "Funds", "playerMoney", "PlayerMoney"
        };

        /// <summary>Кандидаты имени члена «всего заработано» (для EconomySnapshot). TODO: проверить в DnSpy.</summary>
        public static readonly string[] TotalEarnedNames =
        {
            "totalEarned", "TotalEarned", "totalMoney", "TotalMoney", "totalIncome", "TotalIncome", "totalRevenue", "TotalRevenue",
            "lifetimeEarnings", "LifetimeEarnings", "earned", "Earned", "totalEarnedMoney"
        };

        /// <summary>Кандидаты метода установки баланса (1 числовой параметр) — отображение на клиенте. TODO: проверить в DnSpy.</summary>
        public static readonly string[] SetMethodNames =
        {
            "SetMoney", "SetBalance", "SetCash", "SetMoneyAmount", "SetCurrentMoney", "SetPlayerMoney", "UpdateMoney", "ChangeMoney", "SetFunds"
        };

        private static bool _resolved;
        private static MemberInfo _balanceMember;
        private static object _balanceTarget;
        private static Type _balanceType;
        private static MemberInfo _totalMember;
        private static object _totalTarget;
        private static MethodInfo _setMethod;
        private static object _setTarget;

        /// <summary>
        /// Найден ли класс денег и член баланса в игре.
        /// </summary>
        public static bool IsAvailable
        {
            get
            {
                Resolve();
                return _balanceMember != null;
            }
        }

        /// <summary>
        /// Найден ли член «всего заработано».
        /// </summary>
        public static bool HasTotalEarned
        {
            get
            {
                Resolve();
                return _totalMember != null;
            }
        }

        /// <summary>
        /// Описание найденного члена баланса (для логов).
        /// </summary>
        public static string Description
        {
            get
            {
                Resolve();
                return _balanceMember != null ? GameMemberLocator.Describe(_balanceType, _balanceMember) : "не найден";
            }
        }

        /// <summary>
        /// Текущий баланс (хост: канонический; клиент: локальное отображение). 0, если мост не найден.
        /// </summary>
        /// <returns>Баланс.</returns>
        public static int GetBalance()
        {
            Resolve();
            if (_balanceMember == null)
            {
                return 0;
            }

            return (int)Math.Round(GameMemberLocator.ReadNumber(_balanceMember, _balanceTarget));
        }

        /// <summary>
        /// Всего заработано (или 0, если член не найден).
        /// </summary>
        /// <returns>Сумма.</returns>
        public static int GetTotalEarned()
        {
            Resolve();
            if (_totalMember == null)
            {
                return 0;
            }

            return (int)Math.Round(GameMemberLocator.ReadNumber(_totalMember, _totalTarget));
        }

        /// <summary>
        /// Записывает баланс в игру (только клиент, только под флагом EconomySyncHandler.IsApplyingAuthoritative,
        /// иначе EconomyPatches заблокируют вызов как локальное действие с деньгами).
        /// Предпочитает метод Set*(int), иначе пишет в поле/свойство.
        /// </summary>
        /// <param name="value">Новое значение.</param>
        /// <returns>true, если значение записано.</returns>
        public static bool TrySetBalance(int value)
        {
            Resolve();
            if (_balanceMember == null)
            {
                return false;
            }

            try
            {
                if (_setMethod != null)
                {
                    ParameterInfo[] parameters = _setMethod.GetParameters();
                    object argument = Convert.ChangeType(value, parameters[0].ParameterType, CultureInfo.InvariantCulture);
                    _setMethod.Invoke(_setTarget, new[] { argument });
                    return true;
                }

                return GameMemberLocator.CanWrite(_balanceMember) && GameMemberLocator.TryWriteNumber(_balanceMember, _balanceTarget, value);
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[EconomySync] TrySetBalance({value}): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Цена предмета по Id (через ShopBridge: GetPrice-метод / геттер элемента каталога / список элементов).
        /// </summary>
        /// <param name="itemId">Id предмета.</param>
        /// <returns>Цена или -1, если не найдена.</returns>
        public static int GetPrice(ushort itemId)
        {
            return ShopBridge.GetPrice(itemId);
        }

        /// <summary>
        /// Выполняет покупку на хосте через игру (ShopBridge: кандидаты Buy*/Place*/Pay* по сигнатуре).
        /// Деньги списывает сама игра → EconomyPatches рассылают EconomyChange. TODO: проверить в DnSpy.
        /// </summary>
        /// <param name="requestType">0=BuyFurniture, 1=BuyPc, 2=PayService.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="targetPos">Позиция установки.</param>
        /// <param name="yaw">Yaw установки.</param>
        /// <param name="error">Описание ошибки/причины отказа.</param>
        /// <returns>true, если покупка выполнена игрой.</returns>
        public static bool TryPurchase(byte requestType, ushort itemId, Vector3 targetPos, float yaw, out string error)
        {
            return ShopBridge.TryPurchase(requestType, itemId, targetPos, yaw, out error);
        }

        /// <summary>
        /// Однократный поиск класса денег и членов.
        /// </summary>
        private static void Resolve()
        {
            if (_resolved)
            {
                return;
            }

            _resolved = true;

            Type declaringType;
            _balanceMember = GameMemberLocator.FindMemberOnTypeOrSingleton(MoneyTypeNames, BalanceNames, GameMemberLocator.NumberTypes, out _balanceTarget, out declaringType);
            if (_balanceMember == null)
            {
                EconomySyncHandler.Log.LogWarning("[EconomySync] Класс денег не найден по кандидатам (" + string.Join(", ", MoneyTypeNames) + "). Хост не сможет читать баланс и отвечать на покупки. TODO: найти в DnSpy (Money/PlayerMoney/Shop/PlayerStats).");
                return;
            }

            _balanceType = declaringType;
            EconomySyncHandler.Log.LogInfo($"[EconomySync] Баланс: {GameMemberLocator.Describe(_balanceType, _balanceMember)} (кандидат-плейсхолдер; TODO: проверить в DnSpy).");

            _totalMember = GameMemberLocator.FindMemberOnTypeOrSingleton(MoneyTypeNames, TotalEarnedNames, GameMemberLocator.NumberTypes, out _totalTarget, out declaringType);

            _setMethod = FindSetMethod(_balanceType, _balanceTarget != null);
            _setTarget = _balanceTarget;
            if (_setMethod == null && !GameMemberLocator.CanWrite(_balanceMember))
            {
                EconomySyncHandler.Log.LogWarning("[EconomySync] Метод установки баланса не найден — клиент будет получать баланс только через событие EconomySyncHandler.BalanceChanged (для UI).");
            }
        }

        /// <summary>
        /// Ищет метод Set*(число) на типе денег (static или instance).
        /// </summary>
        /// <param name="type">Тип.</param>
        /// <param name="instance">Искать экземплярный метод (иначе static).</param>
        /// <returns>MethodInfo или null.</returns>
        private static MethodInfo FindSetMethod(Type type, bool instance)
        {
            if (type == null)
            {
                return null;
            }

            try
            {
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly | (instance ? BindingFlags.Instance : BindingFlags.Static);
                MethodInfo[] methods = type.GetMethods(flags);
                foreach (string name in SetMethodNames)
                {
                    foreach (MethodInfo method in methods)
                    {
                        if (method.Name != name || method.ContainsGenericParameters)
                        {
                            continue;
                        }

                        ParameterInfo[] parameters = method.GetParameters();
                        if (parameters.Length == 1 && Array.IndexOf(GameMemberLocator.NumberTypes, parameters[0].ParameterType) >= 0)
                        {
                            return method;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[EconomySync] FindSetMethod({type.Name}): {ex.Message}");
            }

            return null;
        }
    }

    /// <summary>
    /// Мост к магазину/каталогу игры: цена предмета и выполнение покупки на хосте — через рефлексию по кандидатам.
    /// Работает без DnSpy: методы ищутся по именам и сигнатурам (первый числовой параметр = itemId, далее Vector3/Quaternion,
    /// второй числовой (float) = yaw). Деньги списывает сама игра. TODO: проверить в DnSpy — реальные имена; после проверки сократить списки.
    ///
    /// <remarks>
    /// Стратегия поиска в DnSpy: окно магазина → кнопка «Купить» → её обработчик (OnClick) → метод менеджера с itemId и позицией
    /// (обычно ShopManager/BuyFurniture(int, Vector3) или FurnitureManager.Place(...)). Цена — поле price у элемента каталога
    /// (ScriptableObject) или GetPrice(int). Имена вписать в *Names ниже.
    /// </remarks>
    /// </summary>
    internal static class ShopBridge
    {
        /// <summary>Кандидаты класса магазина/каталога/менеджера размещения. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ShopTypeNames =
        {
            "Shop", "ShopManager", "Store", "StoreManager", "PurchaseManager", "FurnitureManager", "FurniturePlacer", "PlacementManager",
            "BuildManager", "BuildingManager", "BuildModeManager", "ConstructionManager", "Catalog", "ItemCatalog", "FurnitureCatalog",
            "FurnitureData", "ItemDatabase", "InternetCafeManager", "GameManager"
        };

        /// <summary>Кандидаты метода цены (1 числовой параметр → число). TODO: проверить в DnSpy.</summary>
        public static readonly string[] PriceMethodNames =
        {
            "GetPrice", "GetItemPrice", "GetFurniturePrice", "GetCost", "GetItemCost", "GetBuyPrice", "GetPurchasePrice", "Price", "Cost"
        };

        /// <summary>Кандидаты геттера элемента каталога (1 числовой параметр → объект с полем цены). TODO: проверить в DnSpy.</summary>
        public static readonly string[] ItemGetterNames =
        {
            "GetItem", "GetFurniture", "GetItemData", "GetFurnitureData", "GetData", "GetInfo", "GetItemInfo", "Get", "Find", "FindById",
            "GetById", "GetItemById", "GetFurnitureById", "GetItemDataById", "Lookup"
        };

        /// <summary>Кандидаты члена-коллекции элементов каталога (массив/список/словарь). TODO: проверить в DnSpy.</summary>
        public static readonly string[] ItemListNames =
        {
            "items", "Items", "furniture", "Furniture", "catalog", "Catalog", "itemList", "ItemList", "furnitureList", "FurnitureList",
            "allItems", "AllItems", "allFurniture", "AllFurniture", "itemData", "ItemData", "furnitureData", "FurnitureData", "data", "Data", "entries", "Entries"
        };

        /// <summary>Кандидаты имени члена «id предмета» у элемента каталога. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ItemIdNames =
        {
            "itemId", "ItemId", "itemID", "ItemID", "furnitureId", "FurnitureId", "id", "Id", "ID", "typeId", "TypeId", "catalogId", "CatalogId", "index", "Index"
        };

        /// <summary>Кандидаты имени члена «цена» у элемента каталога. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ItemPriceNames =
        {
            "price", "Price", "cost", "Cost", "buyPrice", "BuyPrice", "purchasePrice", "PurchasePrice", "moneyCost", "MoneyCost", "itemPrice", "ItemPrice", "value", "Value"
        };

        /// <summary>Кандидаты метода покупки/размещения мебели (RequestType 0). TODO: проверить в DnSpy.</summary>
        public static readonly string[] BuyFurnitureMethodNames =
        {
            "BuyFurniture", "BuyAndPlaceFurniture", "PurchaseFurniture", "PlaceFurniture", "PlaceFurnitureAt", "BuyItem", "PurchaseItem", "Buy", "Purchase",
            "Place", "PlaceObject", "PlaceItem", "PlaceAt", "TryPlace", "ConfirmPlacement", "ConfirmPlace", "SpawnFurniture", "CreateFurniture", "BuyAndPlace"
        };

        /// <summary>Кандидаты метода покупки/установки ПК (RequestType 1). TODO: проверить в DnSpy.</summary>
        public static readonly string[] BuyPcMethodNames =
        {
            "BuyPc", "BuyPC", "PurchasePc", "PurchasePC", "BuyComputer", "PurchaseComputer", "InstallPc", "InstallPC", "PlacePc", "PlacePC",
            "SetupPc", "SetupPC", "BuyWorkstation", "InstallComputer", "PlaceComputer"
        };

        /// <summary>Кандидаты метода оплаты услуг (RequestType 2). TODO: проверить в DnSpy.</summary>
        public static readonly string[] PayServiceMethodNames =
        {
            "PayService", "PayForService", "PayServiceBill", "PayServiceProvider", "PayBill", "PayBills", "PayUtility", "PayUtilities", "PayRent", "PayInternet", "PayElectricity"
        };

        private static bool _priceResolved;
        private static MethodInfo _priceMethod;
        private static object _priceTarget;
        private static MethodInfo _itemGetter;
        private static object _itemGetterTarget;
        private static MemberInfo _itemListMember;
        private static object _itemListTarget;

        private static bool _purchaseResolved;
        private static readonly List<MethodInfo> PurchaseMethods = new List<MethodInfo>();
        private static readonly Dictionary<MethodInfo, object> PurchaseTargets = new Dictionary<MethodInfo, object>();
        private static readonly Dictionary<Type, MemberInfo> IdMemberCache = new Dictionary<Type, MemberInfo>();
        private static readonly Dictionary<Type, MemberInfo> PriceMemberCache = new Dictionary<Type, MemberInfo>();
        private static string _lastPurchaseDescription = string.Empty;

        /// <summary>Описание последней успешной покупки (для логов): «ShopManager.BuyFurniture(Int32, Vector3)».</summary>
        public static string LastPurchaseDescription
        {
            get { return _lastPurchaseDescription; }
        }

        /// <summary>
        /// Цена предмета: GetPrice-метод → геттер элемента каталога → обход коллекции элементов. -1, если не найдена.
        /// </summary>
        /// <param name="itemId">Id предмета.</param>
        /// <returns>Цена или -1.</returns>
        public static int GetPrice(ushort itemId)
        {
            if (!_priceResolved)
            {
                ResolvePrice();
            }

            try
            {
                if (_priceMethod != null)
                {
                    object[] arguments = BuildArguments(_priceMethod, itemId, Vector3.zero, 0f, false);
                    if (arguments != null)
                    {
                        double value = ToDouble(_priceMethod.Invoke(_priceTarget, arguments));
                        if (value >= 0)
                        {
                            return (int)Math.Round(value);
                        }
                    }
                }

                if (_itemGetter != null)
                {
                    object[] arguments = BuildArguments(_itemGetter, itemId, Vector3.zero, 0f, false);
                    if (arguments != null)
                    {
                        object item = _itemGetter.Invoke(_itemGetterTarget, arguments);
                        int price = ReadItemPrice(item);
                        if (price >= 0)
                        {
                            return price;
                        }
                    }
                }

                if (_itemListMember != null)
                {
                    object collection = GameMemberLocator.ReadRaw(_itemListMember, _itemListTarget);
                    int price = ScanCollectionForPrice(collection, itemId);
                    if (price >= 0)
                    {
                        return price;
                    }
                }
            }
            catch (Exception ex)
            {
                EconomySyncHandler.Log.LogDebug($"[ShopBridge] GetPrice({itemId}): {ex.Message}");
            }

            return -1;
        }

        /// <summary>
        /// Выполняет покупку на хосте: перебирает методы-кандидаты по типу запроса, подбирает аргументы (itemId, позиция, yaw) и вызывает первый подходящий.
        /// </summary>
        /// <param name="requestType">0=BuyFurniture, 1=BuyPc, 2=PayService.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="targetPos">Позиция установки.</param>
        /// <param name="yaw">Yaw установки.</param>
        /// <param name="error">Описание причины отказа.</param>
        /// <returns>true, если игра выполнила покупку (метод вернул не false и без исключения).</returns>
        public static bool TryPurchase(byte requestType, ushort itemId, Vector3 targetPos, float yaw, out string error)
        {
            if (!_purchaseResolved)
            {
                ResolvePurchase();
            }

            string[] names = NamesFor(requestType);
            List<MethodInfo> candidates = new List<MethodInfo>();
            foreach (MethodInfo method in PurchaseMethods)
            {
                if (Array.IndexOf(names, method.Name) >= 0)
                {
                    candidates.Add(method);
                }
            }

            if (candidates.Count == 0)
            {
                error = "методы покупки не найдены по кандидатам (" + string.Join(", ", names) + "); TODO: DnSpy";
                return false;
            }

            foreach (MethodInfo method in candidates)
            {
                object target;
                PurchaseTargets.TryGetValue(method, out target);
                if (!method.IsStatic && target == null)
                {
                    continue;
                }

                object[] arguments = BuildArguments(method, itemId, targetPos, yaw, true);
                if (arguments == null)
                {
                    continue;
                }

                try
                {
                    object result = method.Invoke(target, arguments);
                    if (result is bool && !(bool)result)
                    {
                        continue;
                    }

                    _lastPurchaseDescription = Describe(method);
                    error = null;
                    return true;
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    EconomySyncHandler.Log.LogDebug($"[ShopBridge] {Describe(method)} бросил исключение: {inner.Message}");
                }
            }

            error = "ни один из методов покупки не принял аргументы (itemId=" + itemId + ", позиция, yaw): " + string.Join(", ", DescribeAll(candidates));
            return false;
        }

        // ------------------------------------------------------------------
        // Разрешение кандидатов
        // ------------------------------------------------------------------

        /// <summary>Однократный поиск способа получить цену.</summary>
        private static void ResolvePrice()
        {
            if (_priceResolved)
            {
                return;
            }

            _priceResolved = true;
            foreach (string typeName in ShopTypeNames)
            {
                Type type = NpcGameBridge.FindGameType(typeName);
                if (type == null)
                {
                    continue;
                }

                object instance = GameMemberLocator.TryGetSingleton(type);
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(flags);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (MethodInfo method in methods)
                {
                    if (method.ContainsGenericParameters)
                    {
                        continue;
                    }

                    bool isStatic = method.IsStatic;
                    object target = isStatic ? null : instance;
                    if (!isStatic && target == null)
                    {
                        continue;
                    }

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 1 || !IsNumeric(parameters[0].ParameterType))
                    {
                        continue;
                    }

                    if (_priceMethod == null && IsNumeric(method.ReturnType) && Array.IndexOf(PriceMethodNames, method.Name) >= 0)
                    {
                        _priceMethod = method;
                        _priceTarget = target;
                        EconomySyncHandler.Log.LogInfo($"[ShopBridge] Цена: метод {Describe(method)} (кандидат; TODO: DnSpy).");
                    }
                    else if (_itemGetter == null && !IsNumeric(method.ReturnType) && method.ReturnType != typeof(void) && method.ReturnType != typeof(string) && Array.IndexOf(ItemGetterNames, method.Name) >= 0)
                    {
                        _itemGetter = method;
                        _itemGetterTarget = target;
                        EconomySyncHandler.Log.LogInfo($"[ShopBridge] Каталог: геттер {Describe(method)} (кандидат; TODO: DnSpy).");
                    }
                }

                if (_itemListMember == null)
                {
                    MemberInfo list = GameMemberLocator.FindMember(type, ItemListNames, instance == null, new[] { typeof(IEnumerable) });
                    if (list != null)
                    {
                        _itemListMember = list;
                        _itemListTarget = instance;
                        EconomySyncHandler.Log.LogInfo($"[ShopBridge] Каталог: коллекция {GameMemberLocator.Describe(type, list)} (кандидат; TODO: DnSpy).");
                    }
                }
            }

            if (_priceMethod == null && _itemGetter == null && _itemListMember == null)
            {
                EconomySyncHandler.Log.LogWarning("[ShopBridge] Способ получить цену не найден (" + string.Join(", ", ShopTypeNames) + "). Хост не сможет проверить баланс при покупке клиента. TODO: DnSpy — Shop/Catalog.GetPrice.");
            }
        }

        /// <summary>Однократный сбор методов покупки по всем типам-кандидатам (порядок = приоритет).</summary>
        private static void ResolvePurchase()
        {
            if (_purchaseResolved)
            {
                return;
            }

            _purchaseResolved = true;
            string[] allNames = new string[BuyFurnitureMethodNames.Length + BuyPcMethodNames.Length + PayServiceMethodNames.Length];
            Array.Copy(BuyFurnitureMethodNames, 0, allNames, 0, BuyFurnitureMethodNames.Length);
            Array.Copy(BuyPcMethodNames, 0, allNames, BuyFurnitureMethodNames.Length, BuyPcMethodNames.Length);
            Array.Copy(PayServiceMethodNames, 0, allNames, BuyFurnitureMethodNames.Length + BuyPcMethodNames.Length, PayServiceMethodNames.Length);

            foreach (string typeName in ShopTypeNames)
            {
                Type type = NpcGameBridge.FindGameType(typeName);
                if (type == null)
                {
                    continue;
                }

                object instance = GameMemberLocator.TryGetSingleton(type);
                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(flags);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (string name in allNames)
                {
                    foreach (MethodInfo method in methods)
                    {
                        if (method.Name != name || method.ContainsGenericParameters || PurchaseMethods.Contains(method))
                        {
                            continue;
                        }

                        ParameterInfo[] parameters = method.GetParameters();
                        if (parameters.Length == 0 || parameters.Length > 4)
                        {
                            continue;
                        }

                        if (!method.IsStatic && instance == null)
                        {
                            continue;
                        }

                        PurchaseMethods.Add(method);
                        PurchaseTargets[method] = method.IsStatic ? null : instance;
                    }
                }
            }

            if (PurchaseMethods.Count > 0)
            {
                EconomySyncHandler.Log.LogInfo($"[ShopBridge] Методов покупки-кандидатов: {PurchaseMethods.Count} (первый: {Describe(PurchaseMethods[0])}); TODO: DnSpy.");
            }
            else
            {
                EconomySyncHandler.Log.LogWarning("[ShopBridge] Методы покупки не найдены (" + string.Join(", ", ShopTypeNames) + "). Запросы покупки клиентов будут отклонены. TODO: DnSpy — Shop.Buy/FurnitureManager.Place.");
            }
        }

        /// <summary>
        /// Подбирает аргументы вызова: первый числовой параметр → itemId; Vector3/Vector2 → позиция; Quaternion → yaw;
        /// второй числовой (float/double) → yaw (если allowYaw). Неподдерживаемый параметр → null.
        /// </summary>
        private static object[] BuildArguments(MethodInfo method, ushort itemId, Vector3 targetPos, float yaw, bool allowYaw)
        {
            ParameterInfo[] parameters = method.GetParameters();
            object[] arguments = new object[parameters.Length];
            int numericIndex = 0;
            for (int i = 0; i < parameters.Length; i++)
            {
                Type parameterType = parameters[i].ParameterType;
                if (IsNumeric(parameterType))
                {
                    if (numericIndex == 0)
                    {
                        arguments[i] = ConvertNumeric(itemId, parameterType);
                    }
                    else if (allowYaw && numericIndex == 1 && (parameterType == typeof(float) || parameterType == typeof(double)))
                    {
                        arguments[i] = parameterType == typeof(float) ? (object)yaw : yaw;
                    }
                    else
                    {
                        return null;
                    }

                    numericIndex++;
                }
                else if (parameterType == typeof(Vector3))
                {
                    arguments[i] = targetPos;
                }
                else if (parameterType == typeof(Vector2))
                {
                    arguments[i] = new Vector2(targetPos.x, targetPos.z);
                }
                else if (parameterType == typeof(Quaternion))
                {
                    arguments[i] = Quaternion.Euler(0f, yaw, 0f);
                }
                else if (!parameters[i].IsOptional)
                {
                    return null;
                }
                else
                {
                    arguments[i] = parameters[i].DefaultValue;
                }
            }

            return arguments;
        }

        /// <summary>
        /// Числовое значение в тип параметра (включая enum).
        /// </summary>
        private static object ConvertNumeric(int value, Type targetType)
        {
            if (targetType.IsEnum)
            {
                return Enum.ToObject(targetType, value);
            }

            return Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Читает цену элемента каталога по члену price/cost. -1, если не найдено.
        /// </summary>
        private static int ReadItemPrice(object item)
        {
            if (item == null)
            {
                return -1;
            }

            MemberInfo priceMember = CachedMember(PriceMemberCache, item.GetType(), ItemPriceNames);
            if (priceMember == null)
            {
                return -1;
            }

            double value = GameMemberLocator.ReadNumber(priceMember, item);
            return value < 0 ? -1 : (int)Math.Round(value);
        }

        /// <summary>
        /// Обходит коллекцию (массив/список/словарь — по Values) и ищет элемент с id == itemId.
        /// </summary>
        private static int ScanCollectionForPrice(object collection, ushort itemId)
        {
            if (collection == null)
            {
                return -1;
            }

            IEnumerable enumerable = collection as IEnumerable;
            if (enumerable == null)
            {
                return -1;
            }

            IDictionary dictionary = collection as IDictionary;
            if (dictionary != null)
            {
                enumerable = dictionary.Values;
            }

            foreach (object element in enumerable)
            {
                if (element == null)
                {
                    continue;
                }

                MemberInfo idMember = CachedMember(IdMemberCache, element.GetType(), ItemIdNames);
                if (idMember == null || (int)Math.Round(GameMemberLocator.ReadNumber(idMember, element)) != itemId)
                {
                    continue;
                }

                int price = ReadItemPrice(element);
                if (price >= 0)
                {
                    return price;
                }
            }

            return -1;
        }

        /// <summary>
        /// Член (поле/свойство) по списку имён с кэшем по типу.
        /// </summary>
        private static MemberInfo CachedMember(Dictionary<Type, MemberInfo> cache, Type type, string[] names)
        {
            MemberInfo member;
            if (cache.TryGetValue(type, out member))
            {
                return member;
            }

            member = GameMemberLocator.FindMember(type, names, false, GameMemberLocator.NumberTypes);
            cache[type] = member;
            return member;
        }

        /// <summary>
        /// Подходит ли тип под числовой параметр (число или enum).
        /// </summary>
        private static bool IsNumeric(Type type)
        {
            if (type == null)
            {
                return false;
            }

            return type.IsEnum || Array.IndexOf(GameMemberLocator.NumberTypes, type) >= 0;
        }

        /// <summary>
        /// Значение как double (enum → базовый тип); null/не число → -1.
        /// </summary>
        private static double ToDouble(object value)
        {
            if (value == null)
            {
                return -1;
            }

            try
            {
                Type type = value.GetType();
                if (type.IsEnum)
                {
                    value = Convert.ChangeType(value, Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture);
                }

                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return -1;
            }
        }

        /// <summary>
        /// Список имён методов по типу запроса.
        /// </summary>
        private static string[] NamesFor(byte requestType)
        {
            switch (requestType)
            {
                case EconomySyncHandler.RequestBuyPc:
                    return BuyPcMethodNames;
                case EconomySyncHandler.RequestPayService:
                    return PayServiceMethodNames;
                default:
                    return BuyFurnitureMethodNames;
            }
        }

        /// <summary>
        /// Строка «Type.Method(параметры)».
        /// </summary>
        private static string Describe(MethodInfo method)
        {
            ParameterInfo[] parameters = method.GetParameters();
            string[] names = new string[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                names[i] = parameters[i].ParameterType.Name;
            }

            string owner = method.DeclaringType != null ? method.DeclaringType.Name : "?";
            return owner + "." + method.Name + "(" + string.Join(", ", names) + ")";
        }

        /// <summary>
        /// Описание списка методов через «; ».
        /// </summary>
        private static string DescribeAll(List<MethodInfo> methods)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < methods.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append("; ");
                }

                builder.Append(Describe(methods[i]));
            }

            return builder.ToString();
        }
    }

    /// <summary>
    /// Синхронизация экономики (деньги кафе). Хост — единственный, кто меняет баланс (локальной игрой хоста);
    /// клиент только отображает значение из пакетов и может запросить покупку.
    ///
    /// Хост:
    ///  - канонический баланс = значение в игре хоста (читается через EconomyBridge);
    ///  - Harmony Postfix на методах изменения денег (EconomyPatches) → NotifyMoneyChanged → EconomyChange всем (ReliableOrdered);
    ///  - сверка раз в 1 с ловит изменения из непропатченных путей (EconomyChange с причиной Correction);
    ///  - оплата NPC (NpcSyncHandler.NpcPaid, Блок 6) → EconomyChange с причиной Income;
    ///  - EconomyRequest от клиента (покупка) → проверка баланса → покупка через игру → EconomyResponse (Accepted/Rejected/...) тому же клиенту;
    ///    деньги списывает сама игра хоста → EconomyChange уходит через патч;
    ///  - новому клиенту — EconomySnapshot (unicast) из процедуры входа (PlayerSyncHandler.HandleHandshakeRequest).
    ///
    /// Клиент:
    ///  - локальные методы изменения денег заблокированы EconomyPatches (Prefix → false),
    ///    кроме вызовов из этого хендлера под флагом IsApplyingAuthoritative (отображение значения);
    ///  - EconomyChange/EconomySnapshot/EconomyResponse → обновление отображаемого баланса (EconomyBridge.TrySetBalance) + события для UI;
    ///  - RequestPurchase() шлёт EconomyRequest и ждёт EconomyResponse (таймаут 5 с → PurchaseTimedOut).
    /// </summary>
    public class EconomySyncHandler : MonoBehaviour
    {
        /// <summary>Причина EconomyChange: доход/продажа.</summary>
        public const byte ReasonIncome = 0;

        /// <summary>Причина EconomyChange: покупка/расход.</summary>
        public const byte ReasonPurchase = 1;

        /// <summary>Причина EconomyChange: услуга (зарплата, аренда, электричество).</summary>
        public const byte ReasonService = 2;

        /// <summary>Причина EconomyChange: штраф.</summary>
        public const byte ReasonFine = 3;

        /// <summary>Причина EconomyChange: корректировка сверкой хоста (изменение из непропатченного пути).</summary>
        public const byte ReasonCorrection = 4;

        /// <summary>Результат EconomyResponse: покупка выполнена.</summary>
        public const byte ResultAccepted = 0;

        /// <summary>Результат EconomyResponse: хост отклонил (игра отказала / запрос некорректен).</summary>
        public const byte ResultRejected = 1;

        /// <summary>Результат EconomyResponse: недостаточно денег.</summary>
        public const byte ResultInsufficientFunds = 2;

        /// <summary>Результат EconomyResponse: неизвестный предмет.</summary>
        public const byte ResultInvalidItem = 3;

        /// <summary>Результат EconomyResponse: экономика хоста недоступна (EconomyBridge не найден).</summary>
        public const byte ResultUnavailable = 4;

        /// <summary>Тип запроса: купить мебель.</summary>
        public const byte RequestBuyFurniture = 0;

        /// <summary>Тип запроса: купить ПК.</summary>
        public const byte RequestBuyPc = 1;

        /// <summary>Тип запроса: оплатить услугу.</summary>
        public const byte RequestPayService = 2;

        /// <summary>Интервал сверки баланса на хосте (с).</summary>
        public const float ReconcileIntervalSeconds = 1f;

        /// <summary>Таймаут ожидания ответа на запрос покупки (с).</summary>
        public const float RequestTimeoutSeconds = 5f;

        /// <summary>Сколько последних RequestId помнит хост (защита от повторов).</summary>
        private const int MaxProcessedRequests = 64;

        private static EconomySyncHandler _instance;
        private static ManualLogSource _log;

        /// <summary>
        /// Экземпляр обработчика (singleton). При первом обращении создаёт скрытый GameObject с DontDestroyOnLoad.
        /// </summary>
        public static EconomySyncHandler Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("InternetCafeMP.EconomySyncHandler");
                    go.hideFlags = HideFlags.HideAndDontSave;
                    DontDestroyOnLoad(go);
                    _instance = go.AddComponent<EconomySyncHandler>();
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
                Log.LogWarning("[EconomySync] Не удалось создать EconomySyncHandler.");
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
                    _log = BepInEx.Logging.Logger.CreateLogSource("InternetCafeMP.EconomySync");
                }

                return _log;
            }
        }

        /// <summary>
        /// Баланс изменился (обе роли): новый канонический баланс. Для UI (Блок 8).
        /// </summary>
        public static event Action<int> BalanceChanged;

        /// <summary>
        /// Клиент: получен EconomyChange от хоста (для истории транзакций в UI).
        /// </summary>
        public static event Action<EconomyChangePacket> ChangeReceived;

        /// <summary>
        /// Клиент: получен EconomySnapshot при входе.
        /// </summary>
        public static event Action<EconomySnapshotPacket> SnapshotReceived;

        /// <summary>
        /// Клиент: ответ хоста на запрос покупки.
        /// </summary>
        public static event Action<EconomyResponsePacket> PurchaseResponse;

        /// <summary>
        /// Клиент: ответ на запрос не пришёл за RequestTimeoutSeconds (аргумент — RequestId).
        /// </summary>
        public static event Action<uint> PurchaseTimedOut;

        /// <summary>
        /// Последний известный баланс (у хоста — из игры, у клиента — из пакетов).
        /// </summary>
        public static int Balance
        {
            get { return _instance != null ? _instance._balance : 0; }
        }

        /// <summary>
        /// Всего заработано (снапшот + сумма положительных дельт).
        /// </summary>
        public static int TotalEarned
        {
            get { return _instance != null ? _instance._totalEarned : 0; }
        }

        /// <summary>
        /// Клиент: RequestId запроса, ожидающего ответа (null — ничего не ждём).
        /// </summary>
        public static uint? PendingRequestId
        {
            get { return _instance != null ? _instance._pendingRequestId : null; }
        }

        /// <summary>
        /// Хендлер сам записывает авторитетное значение в игру клиента — EconomyPatches пропускают такой вызов.
        /// </summary>
        internal static bool IsApplyingAuthoritative
        {
            get { return _instance != null && _instance._applyingAuthoritative; }
        }

        // ------------------------------------------------------------------
        // Точки входа из PacketRouter (static → Instance)
        // ------------------------------------------------------------------

        /// <summary>EconomyChange (S→C): хост изменил баланс.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnChange(NetPeer sender, EconomyChangePacket packet)
        {
            Instance.HandleChange(sender, packet);
        }

        /// <summary>EconomyRequest (C→S): клиент просит покупку.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnRequest(NetPeer sender, EconomyRequestPacket packet)
        {
            Instance.HandleRequest(sender, packet);
        }

        /// <summary>EconomySnapshot (S→C unicast): баланс при входе.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnSnapshot(NetPeer sender, EconomySnapshotPacket packet)
        {
            Instance.HandleSnapshot(sender, packet);
        }

        /// <summary>EconomyResponse (S→C unicast): ответ на запрос покупки.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        public static void OnResponse(NetPeer sender, EconomyResponsePacket packet)
        {
            Instance.HandleResponse(sender, packet);
        }

        // ------------------------------------------------------------------
        // Точки входа из патчей и других хендлеров
        // ------------------------------------------------------------------

        /// <summary>
        /// Хост: игра изменила деньги (Postfix EconomyPatches на методе изменения) → EconomyChange всем.
        /// Причина выводится из имени метода и знака дельты.
        /// </summary>
        /// <param name="instance">Экземпляр, на котором вызван метод (не используется — баланс читается из моста).</param>
        /// <param name="method">Патченный метод (для имени).</param>
        public static void NotifyMoneyChanged(object instance, MethodBase method)
        {
            if (_instance != null)
            {
                _instance.HandleGameMoneyChanged(method != null ? method.Name : null);
            }
        }

        /// <summary>
        /// Хост: отправить новому клиенту EconomySnapshot (вызывается из процедуры входа).
        /// </summary>
        /// <param name="peer">Пир клиента.</param>
        public static void SendSnapshotTo(NetPeer peer)
        {
            if (_instance != null)
            {
                _instance.SendSnapshot(peer);
            }
        }

        /// <summary>
        /// Клиент: запросить покупку у хоста (EconomyRequest, ReliableOrdered). Один ожидающий запрос за раз.
        /// Ответ придёт через PurchaseResponse / PurchaseTimedOut.
        /// </summary>
        /// <param name="requestType">0=BuyFurniture, 1=BuyPc, 2=PayService.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="targetPos">Позиция установки.</param>
        /// <param name="yaw">Yaw установки.</param>
        /// <returns>true, если запрос отправлен.</returns>
        public static bool RequestPurchase(byte requestType, ushort itemId, Vector3 targetPos, float yaw)
        {
            return _instance != null && _instance.SendPurchaseRequest(requestType, itemId, targetPos, yaw);
        }

        // ------------------------------------------------------------------
        // Состояние
        // ------------------------------------------------------------------

        private readonly NetDataWriter _writer = new NetDataWriter();

        /// <summary>Хост: последние обработанные RequestId (дедупликация повторов).</summary>
        private readonly Queue<uint> _processedRequests = new Queue<uint>();

        private bool _networkSubscribed;
        private int _balance;
        private bool _hasBalance;
        private int _totalEarned;
        private uint _nextTransactionId = 1;
        private uint _lastTransactionId;
        private uint _nextRequestId = 1;
        private uint? _pendingRequestId;
        private float _pendingSentAt;
        private float _reconcileAccumulator;
        private bool _applyingAuthoritative;
        private bool _bridgeWarned;

        /// <summary>Пир клиента, чья покупка выполняется прямо сейчас (атрибуция EconomyChange.PlayerId).</summary>
        private NetPeer _purchasePeer;

        // ------------------------------------------------------------------
        // Unity lifecycle
        // ------------------------------------------------------------------

        /// <summary>
        /// Регистрирует singleton, подписывается на оплату NPC и события сети.
        /// </summary>
        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Log.LogWarning("[EconomySync] Обнаружен дубликат EconomySyncHandler, удаляю компонент.");
                Destroy(this);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);
            NpcSyncHandler.NpcPaid += HandleNpcPaid;
            SubscribeNetwork(NetworkManager.Instance);
        }

        /// <summary>
        /// Снимает подписки.
        /// </summary>
        private void OnDestroy()
        {
            NpcSyncHandler.NpcPaid -= HandleNpcPaid;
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
        /// Каждый кадр: хост — сверка баланса; клиент — таймаут запроса покупки.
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
                _reconcileAccumulator = 0f;
                _pendingRequestId = null;
                _hasBalance = false;
                return;
            }

            if (role == NetworkRole.Host)
            {
                _reconcileAccumulator += Time.deltaTime;
                if (_reconcileAccumulator >= ReconcileIntervalSeconds)
                {
                    _reconcileAccumulator = 0f;
                    ReconcileBalance(net);
                }

                return;
            }

            if (_pendingRequestId.HasValue && Time.realtimeSinceStartup - _pendingSentAt > RequestTimeoutSeconds)
            {
                uint requestId = _pendingRequestId.Value;
                _pendingRequestId = null;
                Log.LogWarning($"[EconomySync] Client: ответ на запрос покупки request={requestId} не пришёл за {RequestTimeoutSeconds} с.");
                PurchaseTimedOut?.Invoke(requestId);
            }
        }

        // ------------------------------------------------------------------
        // Хост
        // ------------------------------------------------------------------

        /// <summary>
        /// Хост: сверка баланса с игрой — ловит изменения из непропатченных путей.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        private void ReconcileBalance(NetworkManager net)
        {
            if (!EconomyBridge.IsAvailable)
            {
                WarnBridgeOnce();
                return;
            }

            int current = EconomyBridge.GetBalance();
            if (!_hasBalance)
            {
                _balance = current;
                _hasBalance = true;
                return;
            }

            if (current != _balance)
            {
                BroadcastChange(net, current, current - _balance, ReasonCorrection, 0, "reconcile");
            }
        }

        /// <summary>
        /// Хост: игра изменила деньги (из патча) → рассчитать дельту и разослать.
        /// </summary>
        /// <param name="methodName">Имя патченного метода (для причины).</param>
        private void HandleGameMoneyChanged(string methodName)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host)
            {
                return;
            }

            if (!EconomyBridge.IsAvailable)
            {
                WarnBridgeOnce();
                return;
            }

            int current = EconomyBridge.GetBalance();
            if (!_hasBalance)
            {
                _balance = current;
                _hasBalance = true;
                Log.LogDebug($"[EconomySync] Host: первый отсчёт баланса {current} ({methodName}).");
                return;
            }

            int delta = current - _balance;
            if (delta == 0)
            {
                return;
            }

            ushort playerId = PlayerSyncHandler.GetPlayerIdForPeer(_purchasePeer);
            _purchasePeer = null;
            BroadcastChange(net, current, delta, InferReason(methodName, delta), playerId, methodName ?? "money");
        }

        /// <summary>
        /// Хост: оплата NPC (Блок 6) — деньги уже начислены игрой хоста; рассылаем клиентам, если патч ещё не сделал этого.
        /// </summary>
        /// <param name="netId">NetId NPC.</param>
        /// <param name="amount">Сумма (0 = не прочитана).</param>
        /// <param name="npc">Компонент NPC.</param>
        private void HandleNpcPaid(uint netId, int amount, Component npc)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host)
            {
                return;
            }

            if (!EconomyBridge.IsAvailable)
            {
                Log.LogInfo($"[EconomySync] Host: NPC netId={netId} оплатил {amount}, но баланс игры недоступен (EconomyBridge) — разослать нечего. TODO: DnSpy.");
                return;
            }

            int current = EconomyBridge.GetBalance();
            int delta = _hasBalance ? current - _balance : 0;
            if (delta != 0 || !_hasBalance)
            {
                BroadcastChange(net, current, delta, ReasonIncome, 0, "npc-payment");
            }
            else
            {
                Log.LogDebug($"[EconomySync] Host: NPC netId={netId} оплатил {amount}; изменение уже разослано патчем денег.");
            }
        }

        /// <summary>
        /// Хост: разошлать EconomyChange всем и поднять BalanceChanged.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        /// <param name="newBalance">Новый баланс.</param>
        /// <param name="delta">Дельта.</param>
        /// <param name="reason">Причина (Reason*).</param>
        /// <param name="playerId">PlayerId инициатора (0 = хост/система).</param>
        /// <param name="source">Источник (для лога).</param>
        private void BroadcastChange(NetworkManager net, int newBalance, int delta, byte reason, ushort playerId, string source)
        {
            _balance = newBalance;
            _hasBalance = true;

            if (EconomyBridge.HasTotalEarned)
            {
                _totalEarned = EconomyBridge.GetTotalEarned();
            }
            else if (delta > 0)
            {
                _totalEarned += delta;
            }

            _lastTransactionId = _nextTransactionId++;
            _writer.Reset();
            new EconomyChangePacket(newBalance, delta, reason, playerId, _lastTransactionId).Serialize(_writer);
            net.SendToAll(_writer, DeliveryMethod.ReliableOrdered);

            Log.LogInfo($"[EconomySync] Host: баланс {newBalance} ({delta:+#;-#;0}, reason={reason}, player={playerId}, tx={_lastTransactionId}, source={source}) → клиентам.");
            BalanceChanged?.Invoke(newBalance);
        }

        /// <summary>
        /// Выводит причину изменения по имени метода и знаку дельты.
        /// </summary>
        /// <param name="methodName">Имя метода игры.</param>
        /// <param name="delta">Дельта.</param>
        /// <returns>Код причины.</returns>
        private static byte InferReason(string methodName, int delta)
        {
            if (string.IsNullOrEmpty(methodName))
            {
                return delta > 0 ? ReasonIncome : delta < 0 ? ReasonPurchase : ReasonCorrection;
            }

            if (methodName.IndexOf("Fine", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Penalty", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ReasonFine;
            }

            if (methodName.IndexOf("Sell", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Sale", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Earn", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Income", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Revenue", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Profit", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Reward", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Add", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Deposit", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ReasonIncome;
            }

            if (methodName.IndexOf("Buy", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Purchase", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Spend", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Remove", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Subtract", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Deduct", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Withdraw", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Furniture", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Item", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Cost", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ReasonPurchase;
            }

            if (methodName.IndexOf("Pay", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Salary", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Wage", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Bill", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Rent", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Fee", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Service", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Electric", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Tax", StringComparison.OrdinalIgnoreCase) >= 0
                || methodName.IndexOf("Charge", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ReasonService;
            }

            return delta > 0 ? ReasonIncome : delta < 0 ? ReasonPurchase : ReasonCorrection;
        }

        /// <summary>
        /// Хост: запрос покупки от клиента. Проверка баланса → покупка через игру → EconomyResponse.
        /// </summary>
        /// <param name="sender">Пир клиента.</param>
        /// <param name="packet">Пакет запроса.</param>
        private void HandleRequest(NetPeer sender, EconomyRequestPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || sender == null)
            {
                return;
            }

            ushort playerId = PlayerSyncHandler.GetPlayerIdForPeer(sender);
            Log.LogInfo($"[EconomySync] Host: запрос покупки от {sender.GetEndPointString()} (player={playerId}): request={packet.RequestId} type={packet.RequestType} item={packet.ItemId}.");

            if (IsDuplicateRequest(packet.RequestId))
            {
                Log.LogDebug($"[EconomySync] Host: повторный request={packet.RequestId} — игнорирую.");
                return;
            }

            if (!EconomyBridge.IsAvailable)
            {
                WarnBridgeOnce();
                Respond(net, sender, packet.RequestId, ResultUnavailable, 0);
                return;
            }

            if (packet.RequestType != RequestBuyFurniture && packet.RequestType != RequestBuyPc && packet.RequestType != RequestPayService)
            {
                Log.LogWarning($"[EconomySync] Host: неизвестный тип запроса {packet.RequestType} — отказ.");
                Respond(net, sender, packet.RequestId, ResultRejected, 0);
                return;
            }

            int balance = EconomyBridge.GetBalance();
            int price = EconomyBridge.GetPrice(packet.ItemId);
            if (price < 0)
            {
                Log.LogWarning($"[EconomySync] Host: цена item={packet.ItemId} не найдена (ни метода цены, ни каталога) — проверку баланса пропускаю, игру пусть решает. TODO: DnSpy — как игра получает цену по itemId.");
            }
            else if (price > balance)
            {
                Log.LogInfo($"[EconomySync] Host: отказ player={playerId} — недостаточно денег ({balance} < {price}).");
                Respond(net, sender, packet.RequestId, ResultInsufficientFunds, 0);
                return;
            }

            // Подсказки для атрибуции: кто покупает (EconomyChange.PlayerId) и кто разместил (FurniturePlace.PlacedByPlayerId).
            _purchasePeer = sender;
            WorldSyncHandler.SetPlacementPlayerHint(playerId);

            string error;
            bool purchased = EconomyBridge.TryPurchase(packet.RequestType, packet.ItemId, packet.TargetPos, packet.Yaw, out error);

            // Если игра не вызвала изменение денег (или мост не смог), подсказки снимаем.
            _purchasePeer = null;
            WorldSyncHandler.SetPlacementPlayerHint(0);

            if (!purchased)
            {
                Log.LogWarning($"[EconomySync] Host: покупка player={playerId} item={packet.ItemId} не выполнена: {error}");
                Respond(net, sender, packet.RequestId, ResultRejected, 0);
                return;
            }

            int newBalance = EconomyBridge.GetBalance();
            if (_hasBalance && newBalance != _balance)
            {
                // Патч на метод денег не сработал (непропатченный путь) — рассылаем изменение сами.
                BroadcastChange(net, newBalance, newBalance - _balance, ReasonPurchase, playerId, "purchase-request");
            }
            else if (!_hasBalance)
            {
                _balance = newBalance;
                _hasBalance = true;
            }

            Respond(net, sender, packet.RequestId, ResultAccepted, _lastTransactionId);
        }

        /// <summary>
        /// Хост: проверка повтора RequestId (последние MaxProcessedRequests).
        /// </summary>
        /// <param name="requestId">Id запроса.</param>
        /// <returns>true, если запрос уже обрабатывался.</returns>
        private bool IsDuplicateRequest(uint requestId)
        {
            foreach (uint processed in _processedRequests)
            {
                if (processed == requestId)
                {
                    return true;
                }
            }

            _processedRequests.Enqueue(requestId);
            while (_processedRequests.Count > MaxProcessedRequests)
            {
                _processedRequests.Dequeue();
            }

            return false;
        }

        /// <summary>
        /// Хост: отправить EconomyResponse клиенту.
        /// </summary>
        /// <param name="net">Менеджер сети.</param>
        /// <param name="peer">Пир клиента.</param>
        /// <param name="requestId">Эхо RequestId.</param>
        /// <param name="result">Результат (Result*).</param>
        /// <param name="transactionId">Id транзакции (0, если нет).</param>
        private void Respond(NetworkManager net, NetPeer peer, uint requestId, byte result, uint transactionId)
        {
            int balance = EconomyBridge.IsAvailable ? EconomyBridge.GetBalance() : _balance;
            _writer.Reset();
            new EconomyResponsePacket(requestId, result, balance, transactionId).Serialize(_writer);
            net.SendToPeer(peer, _writer, DeliveryMethod.ReliableOrdered);
            Log.LogInfo($"[EconomySync] Host: ответ на request={requestId}: result={result}, balance={balance}.");
        }

        /// <summary>
        /// Хост: EconomySnapshot новому клиенту.
        /// </summary>
        /// <param name="peer">Пир клиента.</param>
        private void SendSnapshot(NetPeer peer)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || peer == null)
            {
                return;
            }

            if (EconomyBridge.IsAvailable)
            {
                int current = EconomyBridge.GetBalance();
                _balance = current;
                _hasBalance = true;
                if (EconomyBridge.HasTotalEarned)
                {
                    _totalEarned = EconomyBridge.GetTotalEarned();
                }
            }

            _writer.Reset();
            new EconomySnapshotPacket(_balance, WorldSyncHandler.CurrentDay, _totalEarned).Serialize(_writer);
            net.SendToPeer(peer, _writer, DeliveryMethod.ReliableOrdered);
            Log.LogInfo($"[EconomySync] Host: EconomySnapshot → {peer.GetEndPointString()} (balance={_balance}, totalEarned={_totalEarned}, day={WorldSyncHandler.CurrentDay}).");
        }

        /// <summary>
        /// Однократное предупреждение о недоступном мосте экономики.
        /// </summary>
        private void WarnBridgeOnce()
        {
            if (_bridgeWarned)
            {
                return;
            }

            _bridgeWarned = true;
            Log.LogWarning("[EconomySync] Экономика игры недоступна (EconomyBridge не нашёл класс денег) — баланс не читается/не рассылается. TODO: найти класс в DnSpy (Money/PlayerMoney/Shop/PlayerStats).");
        }

        // ------------------------------------------------------------------
        // Клиент
        // ------------------------------------------------------------------

        /// <summary>
        /// Клиент: EconomyChange → обновить отображаемый баланс.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandleChange(NetPeer sender, EconomyChangePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client)
            {
                if (net != null && net.Role == NetworkRole.Host)
                {
                    Log.LogWarning("[EconomySync] EconomyChange получен хостом — игнорирую (хост сам источник баланса).");
                }

                return;
            }

            if (sender != net.ServerPeer)
            {
                Log.LogWarning($"[EconomySync] EconomyChange от {sender.GetEndPointString()} — не сервер, игнорирую.");
                return;
            }

            if (packet.Delta > 0)
            {
                _totalEarned += packet.Delta;
            }

            ApplyAuthoritativeBalance(packet.NewBalance);
            Log.LogInfo($"[EconomySync] Client: баланс {packet.NewBalance} ({packet.Delta:+#;-#;0}, reason={packet.Reason}, player={packet.PlayerId}, tx={packet.TransactionId}).");
            ChangeReceived?.Invoke(packet);
        }

        /// <summary>
        /// Клиент: EconomySnapshot при входе.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandleSnapshot(NetPeer sender, EconomySnapshotPacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            _totalEarned = packet.TotalEarned;
            ApplyAuthoritativeBalance(packet.Balance);
            Log.LogInfo($"[EconomySync] Client: EconomySnapshot применён (balance={packet.Balance}, totalEarned={packet.TotalEarned}, day={packet.Day}).");
            SnapshotReceived?.Invoke(packet);
        }

        /// <summary>
        /// Клиент: EconomyResponse на запрос покупки.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="packet">Пакет.</param>
        private void HandleResponse(NetPeer sender, EconomyResponsePacket packet)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || sender != net.ServerPeer)
            {
                return;
            }

            if (_pendingRequestId.HasValue && _pendingRequestId.Value == packet.RequestId)
            {
                _pendingRequestId = null;
                Log.LogInfo($"[EconomySync] Client: ответ на покупку request={packet.RequestId}: result={packet.Result} (0=Accepted,1=Rejected,2=InsufficientFunds,3=InvalidItem,4=Unavailable), balance={packet.Balance}.");
            }
            else
            {
                Log.LogDebug($"[EconomySync] Client: EconomyResponse request={packet.RequestId} без ожидающего запроса.");
            }

            ApplyAuthoritativeBalance(packet.Balance);
            PurchaseResponse?.Invoke(packet);
        }

        /// <summary>
        /// Клиент: отправить EconomyRequest (один ожидающий запрос за раз).
        /// </summary>
        /// <param name="requestType">Тип запроса.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="targetPos">Позиция установки.</param>
        /// <param name="yaw">Yaw.</param>
        /// <returns>true, если запрос отправлен.</returns>
        private bool SendPurchaseRequest(byte requestType, ushort itemId, Vector3 targetPos, float yaw)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || net.ServerPeer == null || !net.ServerPeer.IsConnected())
            {
                Log.LogWarning("[EconomySync] RequestPurchase: нет подключения к хосту.");
                return false;
            }

            if (_pendingRequestId.HasValue)
            {
                Log.LogWarning($"[EconomySync] RequestPurchase: уже ждём ответа на request={_pendingRequestId.Value} — запрос отклонён локально.");
                return false;
            }

            uint requestId = _nextRequestId++;
            _pendingRequestId = requestId;
            _pendingSentAt = Time.realtimeSinceStartup;

            _writer.Reset();
            new EconomyRequestPacket(requestId, requestType, itemId, targetPos, yaw).Serialize(_writer);
            bool sent = net.SendToServer(_writer, DeliveryMethod.ReliableOrdered);
            Log.LogInfo($"[EconomySync] Client: запрос покупки request={requestId} type={requestType} item={itemId} → хосту (sent={sent}).");
            if (!sent)
            {
                _pendingRequestId = null;
            }

            return sent;
        }

        /// <summary>
        /// Клиент: записать авторитетный баланс в отображение игры (под флагом) и поднять событие.
        /// </summary>
        /// <param name="value">Баланс.</param>
        private void ApplyAuthoritativeBalance(int value)
        {
            _balance = value;
            _hasBalance = true;

            _applyingAuthoritative = true;
            try
            {
                EconomyBridge.TrySetBalance(value);
            }
            finally
            {
                _applyingAuthoritative = false;
            }

            BalanceChanged?.Invoke(value);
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
        /// Клиент: потеря хоста — сбросить ожидающий запрос.
        /// </summary>
        private void HandleDisconnectedFromServer()
        {
            _pendingRequestId = null;
        }
    }
}
