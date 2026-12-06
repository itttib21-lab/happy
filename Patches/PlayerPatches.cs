using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Общие хелперы для Harmony-патчей игрока: поиск игровых типов/методов по плейсхолдер-именам,
    /// проверка активности мультиплеера и «локальности» экземпляра.
    /// Никаких прямых ссылок на Assembly-CSharp — только строки + AccessTools,
    /// поэтому файл компилируется без game-сборки и не падает, если имена не совпали.
    /// </summary>
    internal static class PlayerPatchTargets
    {
        /// <summary>
        /// Кандидаты типа игрока (в порядке приоритета).
        /// TODO: проверить в DnSpy — реальный класс игрока в Assembly-CSharp (например, PlayerController).
        /// </summary>
        public static readonly string[] PlayerTypeNames =
        {
            "PlayerController, Assembly-CSharp",
            "PlayerMovement, Assembly-CSharp",
            "PlayerManager, Assembly-CSharp",
            "Player, Assembly-CSharp",
            "PlayerController"
        };

        /// <summary>
        /// Находит тип игрока по списку кандидатов.
        /// </summary>
        /// <param name="log">Логгер.</param>
        /// <returns>Тип игрока или null, если не найден.</returns>
        public static Type FindPlayerType(ManualLogSource log)
        {
            foreach (string name in PlayerTypeNames)
            {
                Type type = NpcGameBridge.FindGameType(name);
                if (type != null)
                {
                    log.LogInfo($"[PlayerPatches] Найден тип игрока: {type.FullName}.");
                    return type;
                }
            }

            log.LogWarning("[PlayerPatches] Тип игрока не найден (кандидаты: " + string.Join(", ", PlayerTypeNames) + "). Патчи игрока не применены. TODO: проверить в DnSpy.");
            return null;
        }

        /// <summary>
        /// Находит объявленные в типе методы по списку имён (все перегрузки, instance/static, public/non-public).
        /// Только DeclaredOnly: базовый класс персонажа может быть общим с NPC — его не трогаем.
        /// </summary>
        /// <param name="type">Тип игрока.</param>
        /// <param name="names">Имена-кандидаты.</param>
        /// <param name="log">Логгер.</param>
        /// <returns>Список найденных методов.</returns>
        public static List<MethodBase> FindMethods(Type type, string[] names, ManualLogSource log)
        {
            List<MethodBase> result = new List<MethodBase>();
            if (type == null)
            {
                return result;
            }

            foreach (string name in names)
            {
                bool found = false;
                foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.Name != name || method.IsAbstract || method.ContainsGenericParameters)
                    {
                        continue;
                    }

                    result.Add(method);
                    found = true;
                    log.LogInfo($"[PlayerPatches] Цель патча: {type.FullName}.{name}.");
                }

                if (!found)
                {
                    log.LogDebug($"[PlayerPatches] Метод {type.FullName}.{name} не найден (пропускаю).");
                }
            }

            return result;
        }

        /// <summary>
        /// Активен ли мультиплеер (сеть запущена в роли Host или Client).
        /// </summary>
        public static bool IsMultiplayerActive
        {
            get
            {
                NetworkManager net = NetworkManager.Instance;
                return net != null && net.Role != NetworkRole.None;
            }
        }

        /// <summary>
        /// Является ли экземпляр локальным (реальным) игроком, а не клоном RemotePlayer.
        /// Сначала сравниваем с GameObjects.LocalPlayer, иначе читаем поле isLocal.
        /// Если определить не удалось — считаем локальным (безопаснее для патчей отправки).
        /// </summary>
        /// <param name="instance">Экземпляр из Harmony (__instance).</param>
        /// <returns>true, если экземпляр — локальный игрок.</returns>
        public static bool IsLocalPlayer(object instance)
        {
            Component component = instance as Component;
            if (component == null)
            {
                return true;
            }

            Transform local = GameObjects.LocalPlayer;
            if (local != null)
            {
                return component.transform == local || component.transform.IsChildOf(local);
            }

            FieldInfo field = AccessTools.Field(component.GetType(), "isLocal");
            if (field != null && field.FieldType == typeof(bool))
            {
                return (bool)field.GetValue(component);
            }

            return true;
        }
    }

    /// <summary>
    /// Postfix на методы прыжка/приседания игрока → мгновенная отправка PlayerAnimationPacket
    /// (на клиенте — хосту, на хосте — всем клиентам).
    /// Имена методов — плейсхолдеры. TODO: проверить в DnSpy.
    /// </summary>
    [HarmonyPatch]
    internal static class PlayerAnimationPatches
    {
        /// <summary>Кандидаты метода прыжка. TODO: проверить в DnSpy.</summary>
        private static readonly string[] JumpMethodNames = { "Jump", "DoJump", "TryJump", "OnJump" };

        /// <summary>Кандидаты метода приседания. TODO: проверить в DnSpy.</summary>
        private static readonly string[] CrouchMethodNames = { "Crouch", "ToggleCrouch", "SetCrouch", "SetCrouching", "StartCrouch", "StopCrouch", "OnCrouch" };

        /// <summary>
        /// Возвращает методы для патча (прыжок + приседание). Пустой список — Harmony ничего не патчит.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = PlayerSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                Type playerType = PlayerPatchTargets.FindPlayerType(log);
                methods.AddRange(PlayerPatchTargets.FindMethods(playerType, JumpMethodNames, log));
                methods.AddRange(PlayerPatchTargets.FindMethods(playerType, CrouchMethodNames, log));
                log.LogInfo($"[PlayerPatches] Animation: целевых методов — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[PlayerPatches] Animation TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Postfix: если мультиплеер активен и метод вызван на локальном игроке —
        /// немедленно отправляем текущее состояние анимации, не дожидаясь 5 Гц fallback.
        /// TODO: проверить в DnSpy — для приседания прочитать реальный флаг (isCrouching) и
        /// добавить его в PlayerAnimationPacket; для прыжка — trigger-флаг.
        /// </summary>
        /// <param name="__instance">Экземпляр игрока.</param>
        /// <param name="__originalMethod">Патченный метод.</param>
        [HarmonyPostfix]
        public static void Postfix(object __instance, MethodBase __originalMethod)
        {
            try
            {
                if (!PlayerPatchTargets.IsMultiplayerActive)
                {
                    return;
                }

                if (!PlayerPatchTargets.IsLocalPlayer(__instance))
                {
                    return;
                }

                PlayerSyncHandler handler = PlayerSyncHandler.Instance;
                if (handler == null)
                {
                    return;
                }

                handler.SendLocalAnimationNow();
                PlayerSyncHandler.Log.LogDebug($"[PlayerPatches] {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name} → PlayerAnimationPacket отправлен немедленно.");
            }
            catch (Exception ex)
            {
                PlayerSyncHandler.Log.LogError($"[PlayerPatches] Animation Postfix: {ex}");
            }
        }
    }

    /// <summary>
    /// Prefix на метод взаимодействия с объектом: в мультиплеере взаимодействие авторитетно на хосте,
    /// поэтому на клиенте локальный вызов блокируется и вместо него уходит PlayerStatePacket(Interact).
    /// На хосте и в соло метод работает как обычно. Имена — плейсхолдеры. TODO: проверить в DnSpy.
    /// </summary>
    [HarmonyPatch]
    internal static class PlayerInteractionPatches
    {
        /// <summary>Кандидаты метода взаимодействия. TODO: проверить в DnSpy.</summary>
        private static readonly string[] InteractMethodNames = { "Interact", "TryInteract", "DoInteract", "OnInteract", "InteractWithObject", "StartInteraction" };

        /// <summary>
        /// Возвращает методы взаимодействия для патча. Пустой список — Harmony ничего не патчит.
        /// </summary>
        /// <returns>Целевые методы.</returns>
        public static IEnumerable<MethodBase> TargetMethods()
        {
            ManualLogSource log = PlayerSyncHandler.Log;
            List<MethodBase> methods = new List<MethodBase>();
            try
            {
                Type playerType = PlayerPatchTargets.FindPlayerType(log);
                methods.AddRange(PlayerPatchTargets.FindMethods(playerType, InteractMethodNames, log));
                log.LogInfo($"[PlayerPatches] Interaction: целевых методов — {methods.Count}.");
            }
            catch (Exception ex)
            {
                log.LogError($"[PlayerPatches] Interaction TargetMethods: {ex}");
            }

            return methods;
        }

        /// <summary>
        /// Prefix: на клиенте блокирует локальное взаимодействие (return false) и шлёт запрос хосту.
        /// </summary>
        /// <param name="__instance">Экземпляр игрока.</param>
        /// <param name="__originalMethod">Патченный метод.</param>
        /// <returns>false — пропустить оригинальный метод (только для клиента); true — выполнить.</returns>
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

                if (!PlayerPatchTargets.IsLocalPlayer(__instance))
                {
                    return true;
                }

                PlayerSyncHandler handler = PlayerSyncHandler.Instance;
                if (handler == null)
                {
                    return true;
                }

                Transform local = GameObjects.LocalPlayer;
                Vector3 position = local != null ? local.position : Vector3.zero;

                // TODO: проверить в DnSpy — получить NetId/тип цели взаимодействия (сейчас 0).
                handler.SendInteractionRequest(0, position);
                PlayerSyncHandler.Log.LogDebug($"[PlayerPatches] {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name} заблокирован на клиенте — запрос отправлен хосту.");
                return false;
            }
            catch (Exception ex)
            {
                PlayerSyncHandler.Log.LogError($"[PlayerPatches] Interaction Prefix: {ex}");
                return true;
            }
        }
    }
}
