using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace InternetCafeMP
{
    /// <summary>
    /// Кандидаты целей для патчей мебели. Все имена — ПЛЕЙСХОЛДЕРЫ (TODO: проверить в DnSpy —
    /// Furniture / FurnitureManager / BuildManager / PlacementManager; см. WorldBridge remarks).
    /// </summary>
    internal static class FurniturePatchTargets
    {
        /// <summary>Кандидаты класса самой мебели (MonoBehaviour на объекте). TODO: проверить в DnSpy.</summary>
        public static readonly string[] ComponentTypeNames =
        {
            "Furniture", "FurnitureObject", "FurnitureItem", "FurniturePiece", "Placeable", "PlaceableObject",
            "InteractableFurniture", "FurnitureController", "PlaceableFurniture"
        };

        /// <summary>Кандидаты менеджера/системы размещения. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ManagerTypeNames =
        {
            "FurnitureManager", "FurniturePlacer", "PlacementManager", "BuildManager", "BuildingManager", "BuildModeManager",
            "ConstructionManager", "ObjectPlacer", "PlacementController", "GridPlacement", "GridBuildingSystem",
            "BuildingSystem", "PlacementSystem", "BuildController", "ShopManager"
        };

        /// <summary>Кандидаты метода размещения на менеджере (включая короткие имена — только для менеджеров). TODO: проверить в DnSpy.</summary>
        public static readonly string[] ManagerPlaceNames =
        {
            "PlaceFurniture", "PlaceFurnitureAt", "PlaceObject", "PlaceItem", "Place", "ConfirmPlacement", "ConfirmPlace",
            "SpawnFurniture", "CreateFurniture", "BuyFurniture", "BuyAndPlace", "PlacePc", "InstallPc", "TryPlace", "PlaceAt"
        };

        /// <summary>Кандидаты метода удаления на менеджере. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ManagerRemoveNames =
        {
            "RemoveFurniture", "SellFurniture", "DeleteFurniture", "DestroyFurniture", "Remove", "Sell", "Uninstall",
            "PickUp", "RemoveObject", "DeleteObject", "DespawnFurniture", "SellObject", "RemoveAt", "Delete"
        };

        /// <summary>Кандидаты метода размещения на самом компоненте мебели. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ComponentPlaceNames =
        {
            "Place", "ConfirmPlacement", "ConfirmPlace", "Install", "OnPlaced", "SetPlaced", "PlaceSelf"
        };

        /// <summary>Кандидаты метода удаления на самом компоненте мебели. TODO: проверить в DnSpy.</summary>
        public static readonly string[] ComponentRemoveNames =
        {
            "Remove", "Sell", "Uninstall", "PickUp", "DestroySelf", "Delete", "RemoveSelf"
        };

        /// <summary>Кэш результата: поиск выполняется один раз (его вызывают и Prefix-, и Postfix-класс патчей).</summary>
        private static List<MethodBase> _cache;

        /// <summary>
        /// Все методы размещения/удаления мебели (менеджеры + компоненты). Кэшируется.
        /// </summary>
        /// <param name="log">Логгер.</param>
        /// <returns>Методы (без дублей).</returns>
        public static List<MethodBase> All(ManualLogSource log)
        {
            if (_cache != null)
            {
                return _cache;
            }

            List<MethodBase> result = new List<MethodBase>();
            HashSet<MethodBase> unique = new HashSet<MethodBase>();

            string[] managerNames = Concat(ManagerPlaceNames, ManagerRemoveNames);
            foreach (MethodBase method in PatchTargetFinder.MethodsOnTypes(ManagerTypeNames, false, managerNames, log, "FurniturePatches"))
            {
                if (unique.Add(method))
                {
                    result.Add(method);
                }
            }

            string[] componentNames = Concat(ComponentPlaceNames, ComponentRemoveNames);
            foreach (MethodBase method in PatchTargetFinder.MethodsOnTypes(ComponentTypeNames, true, componentNames, log, "FurniturePatches"))
            {
                if (unique.Add(method))
                {
                    result.Add(method);
                }
            }

            _cache = result;
            return result;
        }

        /// <summary>
        /// Относится ли имя метода к удалению (для выбора уведомления хоста).
        /// </summary>
        /// <param name="name">Имя метода.</param>
        /// <returns>true, если это метод удаления.</returns>
        public static bool IsRemoveName(string name)
        {
            return Array.IndexOf(ManagerRemoveNames, name) >= 0 || Array.IndexOf(ComponentRemoveNames, name) >= 0;
        }

        /// <summary>
        /// Объединяет два массива.
        /// </summary>
        private static string[] Concat(string[] first, string[] second)
        {
            string[] result = new string[first.Length + second.Length];
            Array.Copy(first, 0, result, 0, first.Length);
            Array.Copy(second, 0, result, first.Length, second.Length);
            return result;
        }
    }

    /// <summary>
    /// КЛИЕНТ: Prefix на методы размещения/удаления мебели (ПК, столы и т.п.) → return false.
    /// Мебель размещает и удаляет только хост (локальной игрой хоста); клиент получает FurniturePlace/FurnitureRemove.
    /// В соло (Role.None) и на хосте — без изменений. Имена — плейсхолдеры. TODO: проверить в DnSpy.
    /// </summary>
    [HarmonyPatch]
    internal static class FurnitureClientBlockPatches
    {
        /// <summary>Заблокированные методы, о которых уже написано в лог (одно сообщение на метод).</summary>
        private static readonly HashSet<string> LoggedBlocked = new HashSet<string>();

        /// <summary>
        /// Цели: методы размещения/удаления мебели.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = WorldSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(FurniturePatchTargets.All(log));
                log.LogInfo($"[FurniturePatches] Client block: целей — {methods.Count} (имена — плейсхолдеры; TODO: DnSpy).");
            }
            catch (Exception ex)
            {
                log.LogError($"[FurniturePatches] Client block TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Prefix: на клиенте блокирует локальное размещение/удаление мебели.
        /// </summary>
        /// <param name="__originalMethod">Патченный метод.</param>
        /// <returns>false — пропустить оригинал (клиент); true — выполнить (соло/хост).</returns>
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

                string signature = __originalMethod.DeclaringType != null
                    ? __originalMethod.DeclaringType.Name + "." + __originalMethod.Name
                    : __originalMethod.Name;

                if (LoggedBlocked.Add(signature))
                {
                    WorldSyncHandler.Log.LogInfo($"[FurniturePatches] Client: {signature} заблокирован — мебель размещает/удаляет только хост.");
                }

                return false;
            }
            catch (Exception ex)
            {
                WorldSyncHandler.Log.LogError($"[FurniturePatches] Client block Prefix: {ex}");
                return true;
            }
        }
    }

    /// <summary>
    /// ХОСТ: Postfix на методы размещения → WorldSyncHandler.NotifyFurnitureChanged (сверка → FurniturePlace),
    /// на методы удаления → NotifyFurnitureRemoved (FurnitureRemove). На клиенте и в соло — без действий.
    /// </summary>
    [HarmonyPatch]
    internal static class FurnitureHostNotifyPatches
    {
        /// <summary>
        /// Цели: методы размещения/удаления мебели.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = WorldSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                methods.AddRange(FurniturePatchTargets.All(log));
                log.LogInfo($"[FurniturePatches] Host notify: целей — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[FurniturePatches] Host notify TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Postfix: хост уведомляет WorldSyncHandler.
        /// </summary>
        /// <param name="__instance">Экземпляр (компонент мебели или менеджер).</param>
        /// <param name="__originalMethod">Патченный метод.</param>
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

                if (__originalMethod != null && FurniturePatchTargets.IsRemoveName(__originalMethod.Name))
                {
                    WorldSyncHandler.NotifyFurnitureRemoved(__instance);
                }
                else
                {
                    WorldSyncHandler.NotifyFurnitureChanged();
                }
            }
            catch (Exception ex)
            {
                WorldSyncHandler.Log.LogError($"[FurniturePatches] Host notify Postfix: {ex}");
            }
        }
    }
}
