using System;
using BepInEx.Configuration;

namespace InternetCafeMP
{
    /// <summary>
    /// Конфигурация мода через BepInEx ConfigFile.
    /// Хранит сетевые настройки и параметры чата.
    /// </summary>
    public class ModConfig
    {
        /// <summary>
        /// Порт UDP для LiteNetLib (по умолчанию 7777).
        /// </summary>
        public ConfigEntry<int> DefaultPort { get; }

        /// <summary>
        /// Максимальное число игроков в сессии, включая хоста (по умолчанию 4).
        /// </summary>
        public ConfigEntry<int> MaxPlayers { get; }

        /// <summary>
        /// IP хоста для быстрого подключения (Radmin VPN, вид 26.x.x.x).
        /// Пустая строка — IP вводится вручную в UI.
        /// </summary>
        public ConfigEntry<string> AutoConnectIP { get; }

        /// <summary>
        /// Включён ли внутриигровой чат (по умолчанию true).
        /// </summary>
        public ConfigEntry<bool> ChatEnabled { get; }

        /// <summary>
        /// Скорость интерполяции удалённых игроков (Vector3.Lerp / Quaternion.Slerp).
        /// Больше — клон быстрее догоняет цель, меньше — плавнее, но сильнее отстаёт (по умолчанию 10).
        /// </summary>
        public ConfigEntry<float> InterpolationSpeed { get; }

        /// <summary>
        /// Частота отправки своей позиции/поворота, Гц (по умолчанию 20).
        /// </summary>
        public ConfigEntry<int> TransformSendRate { get; }

        /// <summary>
        /// Частота NPC-тиков хоста, Гц (по умолчанию 10 = каждые 100 мс).
        /// На каждом тике хост перебирает всех NPC; пакет уходит только если NPC двигается/изменился,
        /// для неподвижных — refresh раз в секунду (см. NpcSyncHandler).
        /// </summary>
        public ConfigEntry<int> NpcTransformSendRate { get; }

        /// <summary>
        /// Имя игрока в сети (по умолчанию пусто = брать из Steam).
        /// </summary>
        public ConfigEntry<string> PlayerName { get; }

        /// <summary>
        /// Блокировать ли на клиенте сохранение игры (по умолчанию true): клиент не пишет в слот, мир ведёт хост.
        /// </summary>
        public ConfigEntry<bool> BlockClientSaves { get; }

        /// <summary>
        /// Передавать ли клиентам мир хоста (его сохранения) при подключении: клиент делает копию своих
        /// сохранений и получает файлы хоста — так мир у всех одинаковый, а подключиться можно из главного меню.
        /// </summary>
        public ConfigEntry<bool> TransferHostSaves { get; }

        /// <summary>
        /// Задержка (с) перед включением коллайдеров клона мебели на клиенте после спавна (по умолчанию 0.5).
        /// Защита от физических багов, пока объект «не осел» после загрузки/снапшота. 0 — включать сразу.
        /// </summary>
        public ConfigEntry<float> FurnitureColliderEnableDelay { get; }

        /// <summary>
        /// Создаёт конфиг и привязывает записи к ConfigFile.
        /// </summary>
        /// <param name="configFile">Файл конфигурации BepInEx.</param>
        /// <exception cref="ArgumentNullException">Если configFile равен null.</exception>
        public ModConfig(ConfigFile configFile)
        {
            if (configFile == null)
            {
                throw new ArgumentNullException(nameof(configFile));
            }

            DefaultPort = configFile.Bind(
                "Network",
                "DefaultPort",
                7777,
                "Порт UDP для LiteNetLib.");

            MaxPlayers = configFile.Bind(
                "Network",
                "MaxPlayers",
                4,
                "Макс. игроков в сессии (1 хост + до 3 клиентов).");

            AutoConnectIP = configFile.Bind(
                "Network",
                "AutoConnectIP",
                string.Empty,
                "IP хоста для Radmin VPN (26.x.x.x). Пусто — вводить вручную в UI.");

            PlayerName = configFile.Bind(
                "Network",
                "PlayerName",
                string.Empty,
                "Имя игрока в сети. Пусто = брать имя из Steam.");

            BlockClientSaves = configFile.Bind(
                "Sync",
                "BlockClientSaves",
                true,
                "Блокировать на клиенте сохранение игры (мир ведёт хост). false — только если знаете, что делаете.");

            TransferHostSaves = configFile.Bind(
                "Sync",
                "TransferHostSaves",
                true,
                "Передавать клиентам сохранения хоста при подключении (мир у всех одинаковый, подключаться можно из главного меню). У клиента свои сохранения копируются в папку InternetCafeMP-Backup.");

            ChatEnabled = configFile.Bind(
                "Chat",
                "ChatEnabled",
                true,
                "Включён ли внутриигровой чат.");

            InterpolationSpeed = configFile.Bind(
                "Sync",
                "InterpolationSpeed",
                10f,
                new ConfigDescription(
                    "Скорость интерполяции (Lerp/Slerp) удалённых игроков. Больше = быстрее догоняет цель.",
                    new AcceptableValueRange<float>(1f, 50f)));

            TransformSendRate = configFile.Bind(
                "Sync",
                "TransformSendRate",
                20,
                new ConfigDescription(
                    "Частота отправки своей позиции/поворота хосту, Гц.",
                    new AcceptableValueRange<int>(1, 60)));

            NpcTransformSendRate = configFile.Bind(
                "Sync",
                "NpcTransformSendRate",
                10,
                new ConfigDescription(
                    "Частота NPC-тиков хоста, Гц (10 = каждые 100 мс).",
                    new AcceptableValueRange<int>(1, 30)));

            FurnitureColliderEnableDelay = configFile.Bind(
                "Sync",
                "FurnitureColliderEnableDelay",
                0.5f,
                new ConfigDescription(
                    "Задержка (с) перед включением коллайдеров клона мебели на клиенте. 0 — сразу.",
                    new AcceptableValueRange<float>(0f, 5f)));
        }
    }
}
