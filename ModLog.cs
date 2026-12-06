using System;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace InternetCafeMP
{
    /// <summary>
    /// Оптимизация логирования: определяет один раз, выведет ли хоть один слушатель BepInEx сообщение уровня Debug,
    /// чтобы «горячие» места (лог на каждый пакет/тик) не строили строку, когда Debug всё равно выключен.
    /// По умолчанию (BepInEx.cfg → [Logging.Disk] LogLevels = Fatal, Error, Warning, Message, Info) Debug выключен,
    /// и в PacketRouter/NetworkManager на каждый пакет создавалась бы строка-мусор.
    /// Учитываются: DiskLogListener (DisplayedLogLevel), ConsoleLogListener (Logging.Console/LogLevels, приватное поле),
    /// UnityLogListener и сторонние слушатели (считаются «Debug включён», чтобы не терять сообщения).
    /// </summary>
    internal static class ModLog
    {
        private static bool? _debugEnabled;

        /// <summary>Кэш приватного поля ConsoleLogListener.ConfigConsoleDisplayedLevel (ConfigEntry&lt;LogLevel&gt;).</summary>
        private static FieldInfo _consoleLevelField;

        /// <summary>
        /// true, если Debug-сообщения попадут хоть в один лог. Вычисляется при первом обращении и дальше не пересчитывается
        /// (изменение BepInEx.cfg требует перезапуска игры).
        /// </summary>
        public static bool DebugEnabled
        {
            get
            {
                if (_debugEnabled.HasValue)
                {
                    return _debugEnabled.Value;
                }

                bool enabled = ComputeDebugEnabled();
                _debugEnabled = enabled;
                return enabled;
            }
        }

        /// <summary>
        /// Обходит слушателей BepInEx и решает, нужен ли Debug.
        /// </summary>
        /// <returns>true, если Debug где-то выводится (или неизвестный слушатель — на всякий случай true).</returns>
        private static bool ComputeDebugEnabled()
        {
            try
            {
                bool anyListener = false;
                bool enabled = false;
                foreach (ILogListener listener in Logger.Listeners)
                {
                    anyListener = true;
                    if (listener == null)
                    {
                        continue;
                    }

                    DiskLogListener disk = listener as DiskLogListener;
                    if (disk != null)
                    {
                        if ((disk.DisplayedLogLevel & LogLevel.Debug) != 0)
                        {
                            enabled = true;
                        }

                        continue;
                    }

                    ConsoleLogListener console = listener as ConsoleLogListener;
                    if (console != null)
                    {
                        if (IsConsoleDebugEnabled())
                        {
                            enabled = true;
                        }

                        continue;
                    }

                    // UnityLogListener пишет всё в Debug.Log Unity; сторонние слушатели модов — не знаем, считаем включённым.
                    return true;
                }

                if (!anyListener)
                {
                    return true; // слушателей нет (ранняя стадия загрузки) — лучше не терять сообщения
                }

                return enabled;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// Читает Logging.Console/LogLevels из приватного поля ConsoleLogListener (CoreConfig недоступен — internal).
        /// </summary>
        /// <returns>true, если в консоль выводится Debug; при любой ошибке — true (безопаснее).</returns>
        private static bool IsConsoleDebugEnabled()
        {
            try
            {
                if (_consoleLevelField == null)
                {
                    _consoleLevelField = typeof(ConsoleLogListener).GetField(
                        "ConfigConsoleDisplayedLevel",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                }

                ConfigEntry<LogLevel> entry = _consoleLevelField != null
                    ? _consoleLevelField.GetValue(null) as ConfigEntry<LogLevel>
                    : null;
                if (entry == null)
                {
                    return true;
                }

                return (entry.Value & LogLevel.Debug) != 0;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
