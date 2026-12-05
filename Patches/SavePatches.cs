using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace InternetCafeMP
{
    /// <summary>
    /// Цели Harmony-патча сохранений: методы «сохранить игру» на singleton-классах игры
    /// (менеджер сохранений / экономики / кафе) и на любых типах, в имени которых есть «Save»/«GameManager»/«SaveSystem».
    /// Поиск идёт через <see cref="GameMemberLocator"/> (рефлексия по именам-кандидатам), без прямых ссылок на Assembly-CSharp.
    /// </summary>
    internal static class SavePatchTargets
    {
        /// <summary>Флаги поиска: instance/static, public/non-public, только объявленные в типе.</summary>
        private const BindingFlags DeclaredAll = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>Кандидаты имён типов, где живут методы сохранения. TODO: проверить в DnSpy.</summary>
        private static readonly string[] SaveManagerTypeNames =
        {
            "SaveSystem", "SaveManager", "SaveGameManager", "GameSaveManager", "SaveLoadManager", "SaveLoad", "SaveLoadSystem",
            "SaveSystem", "SaveManager", "SaveGameManager", "GameSaveManager", "SaveLoadManager", "SaveLoad", "SaveLoadSystem",
            "GameManager", "GameDataManager", "DataManager", "CafeManager", "EconomyManager", "MoneyManager",
            "CafeSimulationManager", "SimulationManager", "PersistenceManager", "SerializationManager", "PlayerDataManager",
            "InternetCafeGameManager", "InternetCafeSimulator", "InternetCafeSimulator2", "InternetCafeSimulatorGame"
        };

        /// <summary>Кандидаты имён методов сохранения (регистр важен; проверяются и в нижнем). TODO: проверить в DnSpy.</summary>
        private static readonly string[] SaveMethodNames =
        {
            "Save", "SaveGame", "SaveAll", "SaveData", "SaveState", "SaveWorld", "SaveProgress", "SaveCafe", "SavePlayerData", "SavePlayer",
            "SaveToSlot", "SaveSlot", "SaveFile", "SaveToFile", "WriteSave", "WriteSaveFile"
        };

        /// <summary>Результат поиска: цели патча (кэш).</summary>
        private static List<MethodBase> _targets;

        /// <summary>
        /// Все найденные методы сохранения (кэшируется). Если ничего не найдено — пустой список; патч не применяется ни к чему.
        /// </summary>
        /// <returns>Методы.</returns>
        public static List<MethodBase> GetTargets()
        {
            if (_targets != null)
            {
                return _targets;
            }

            List<MethodBase> result = new List<MethodBase>();
            try
            {
                Type type = GameMemberLocator.FindFirstType(SaveManagerTypeNames);
                if (type != null)
                {
                    CollectDeclaredMethods(type, result);
                }

                if (result.Count == 0)
                {
                    // Эвристика: любой тип игры с «Save» в имени и методами Save*
                    foreach (Type candidate in NpcGameBridge.FindGameTypesContaining("Save"))
                    {
                        List<MethodBase> found = new List<MethodBase>();
                        CollectDeclaredMethods(candidate, found);
                        if (found.Count > 0)
                        {
                            result.AddRange(found);
                        }
                    }
                }

                if (result.Count > 0)
                {
                    InternetCafeMPPlugin.Instance.Logger.LogInfo($"[SavePatches] Цели патча ({result.Count}):");
                    foreach (MethodBase method in result)
                    {
                        InternetCafeMPPlugin.Instance.Logger.LogInfo($"[SavePatches]   {method.DeclaringType?.FullName}.{method.Name}(...)");
                    }
                }
                else
                {
                    InternetCafeMPPlugin.Instance.Logger.LogInfo("[SavePatches] Методы сохранения не найдены — блокировка сохранений на клиенте не активна. TODO: DnSpy — найти класс/метод сохранения (например, SaveSystem.SaveGame) и добавить в SaveManagerTypeNames/SaveMethodNames.");
                }
            }
            catch (Exception ex)
            {
                InternetCafeMPPlugin.Instance.Logger.LogError($"[SavePatches] Поиск целей: {ex}");
                result.Clear();
            }

            _targets = result;
            return _targets;
        }

        /// <summary>
        /// Собирает в типе все объявленные перегрузки методов сохранения (кроме абстрактных и generic).
        /// </summary>
        /// <param name="type">Тип.</param>
        /// <param name="result">Куда добавить.</param>
        private static void CollectDeclaredMethods(Type type, List<MethodBase> result)
        {
            if (type == null)
            {
                return;
            }

            foreach (MethodInfo method in type.GetMethods(DeclaredAll))
            {
                if (method.IsAbstract || method.ContainsGenericParameters)
                {
                    continue;
                }

                string name = method.Name;
                bool isSave = false;
                foreach (string candidate in SaveMethodNames)
                {
                    if (string.Equals(name, candidate, StringComparison.Ordinal))
                    {
                        isSave = true;
                        break;
                    }
                }

                if (!isSave && name.StartsWith("Save", StringComparison.Ordinal))
                {
                    // Не блокируем «безопасные» перегрузки: чтение настроек/кэша, события.
                    string lower = name.ToLowerInvariant();
                    isSave = !lower.Contains("load") && !lower.Contains("path") && !lower.Contains("info") && !lower.Contains("settings");
                }

                if (isSave)
                {
                    result.Add(method);
                }
            }
        }
    }

    /// <summary>
    /// КЛИЕНТ: Prefix на методы сохранения → return false. На хосте и в одиночной игре — без изменений.
    /// Управляется конфигом Sync/BlockClientSaves (по умолчанию true).
    /// </summary>
    [HarmonyPatch]
    internal static class SaveClientBlockPatches
    {
        /// <summary>Уже показанные сообщения (по одному на метод).</summary>
        private static readonly HashSet<string> LoggedBlocked = new HashSet<string>();

        /// <summary>
        /// Цели: найденные методы сохранения (или ничего).
        /// </summary>
        /// <returns>Методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            return SavePatchTargets.GetTargets();
        }

        /// <summary>
        /// Prefix: на клиенте (Role == Client и BlockClientSaves) пропускает сохранение.
        /// </summary>
        /// <param name="__originalMethod">Патченный метод.</param>
        /// <returns>false — пропустить оригинал; true — выполнить.</returns>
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

                ModConfig config = InternetCafeMPPlugin.ModSettings;
                if (config == null || config.BlockClientSaves == null || !config.BlockClientSaves.Value)
                {
                    return true;
                }

                string signature = __originalMethod.DeclaringType != null
                    ? __originalMethod.DeclaringType.Name + "." + __originalMethod.Name
                    : __originalMethod.Name;

                if (LoggedBlocked.Add(signature))
                {
                    InternetCafeMPPlugin.Instance.Logger.LogInfo($"[SavePatches] Client: {signature} заблокирован — сохраняет только хост (Sync/BlockClientSaves=true).");
                }

                return false;
            }
            catch (Exception ex)
            {
                InternetCafeMPPlugin.Instance.Logger.LogError($"[SavePatches] Client block Prefix: {ex}");
                return true;
            }
        }
    }
}
