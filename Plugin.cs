using System;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Точка входа мультиплеерного мода Internet Cafe Simulator 2.
    /// Инициализирует конфигурацию, сетевой менеджер, UI и Harmony-патчи.
    /// </summary>
    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    public class InternetCafeMPPlugin : BaseUnityPlugin
    {
        /// <summary>
        /// Уникальный идентификатор плагина для BepInEx.
        /// </summary>
        public const string PluginGUID = "com.internetcafemp.mod";

        /// <summary>
        /// Отображаемое имя плагина.
        /// </summary>
        public const string PluginName = "Internet Cafe MP";

        /// <summary>
        /// Версия плагина.
        /// </summary>
        public const string PluginVersion = "0.1.3";

        /// <summary>
        /// Экземпляр плагина (singleton) для доступа из других модулей.
        /// </summary>
        public static InternetCafeMPPlugin Instance { get; private set; }

        /// <summary>
        /// Лог мода для остальных классов. В <see cref="BaseUnityPlugin"/> свойство <c>Logger</c> объявлено
        /// protected, поэтому напрямую (<c>Instance.Logger</c>) к нему обращаться нельзя.
        /// </summary>
        public static BepInEx.Logging.ManualLogSource Log => Instance != null ? Instance.Logger : null;

        /// <summary>
        /// Конфигурация мода (порт, лимит игроков, IP, чат).
        /// </summary>
        public static ModConfig ModSettings { get; private set; }

        /// <summary>
        /// Менеджер сети (Host / Client режимы, LiteNetLib).
        /// </summary>
        public NetworkManager Network { get; private set; }

        /// <summary>
        /// Менеджер UI (лобби, HUD подключения, чат на IMGUI).
        /// </summary>
        public UIManager UI { get; private set; }

        /// <summary>
        /// Экземпляр Harmony для регистрации и снятия патчей.
        /// </summary>
        private Harmony _harmony;

        /// <summary>
        /// Инициализация плагина: конфиг, сеть, UI, патчи.
        /// Обёрнуто в try-catch, чтобы не крашить игру при ошибке мода.
        /// </summary>
        private void Awake()
        {
            try
            {
                Logger.LogInfo($"[{PluginName}] Запуск v{PluginVersion}...");

                if (Instance != null && Instance != this)
                {
                    Logger.LogWarning($"[{PluginName}] Обнаружен второй экземпляр, уничтожаю дубликат.");
                    DestroyImmediate(gameObject);
                    return;
                }

                Instance = this;
                DontDestroyOnLoad(gameObject);

                ModSettings = new ModConfig(Config);

                Network = new NetworkManager(ModSettings, Logger);

                // Блок 5 — обработчик синхронизации игроков (скрытый GameObject, DontDestroyOnLoad).
                // Создаём сразу, чтобы он подписался на события NetworkManager до первого подключения.
                PlayerSyncHandler.EnsureCreated();

                // Блок 6 — обработчик синхронизации NPC кафе. Создаём до PatchAll():
                // NpcPatches при поиске целей используют NpcSyncHandler.Log и NpcGameBridge.
                NpcSyncHandler.EnsureCreated();

                // Блок 7 — экономика и мир (мебель/ПК/прогресс/время). Тоже до PatchAll():
                // EconomyPatches проверяют EconomySyncHandler.IsApplyingAuthoritative, FurniturePatches — WorldSyncHandler.
                EconomySyncHandler.EnsureCreated();
                WorldSyncHandler.EnsureCreated();

                // Блок 8 — менеджер UI (лобби на F10, HUD, неймплейты). Plain-класс: Update()/OnGUI() пробрасываются ниже.
                UI = new UIManager(Network, ModSettings, Logger);

                _harmony = new Harmony(PluginGUID);
                _harmony.PatchAll();

                Logger.LogInfo($"[{PluginName}] Успешно загружен. Порт: {ModSettings.DefaultPort.Value}, Макс. игроков: {ModSettings.MaxPlayers.Value}");
            }
            catch (Exception ex)
            {
                Logger.LogError($"[{PluginName}] Критическая ошибка в Awake: {ex}");
            }
        }

        /// <summary>
        /// Опрос сетевых событий LiteNetLib каждый кадр, затем UI (F10, курсор, журнал, таймаут подключения).
        /// </summary>
        private void Update()
        {
            if (Network != null)
            {
                Network.PollEvents();
            }

            if (UI != null)
            {
                UI.Update();
            }
        }

        /// <summary>
        /// Отрисовка IMGUI мода (HUD, неймплейты, окно лобби).
        /// </summary>
        private void OnGUI()
        {
            if (UI != null)
            {
                UI.OnGUI();
            }
        }

        /// <summary>
        /// Корректное завершение: отключение сети и снятие Harmony-патчей.
        /// </summary>
        private void OnDestroy()
        {
            try
            {
                Logger.LogInfo($"[{PluginName}] Выгрузка плагина...");

                if (UI != null)
                {
                    UI.Dispose();
                }

                if (Network != null)
                {
                    Network.Disconnect();
                }

                if (_harmony != null)
                {
                    _harmony.UnpatchAll(PluginGUID);
                }

                Logger.LogInfo($"[{PluginName}] Выгрузка завершена.");
            }
            catch (Exception ex)
            {
                Logger.LogError($"[{PluginName}] Ошибка в OnDestroy: {ex}");
            }
        }
    }
}
