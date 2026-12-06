using System;
using System.Collections.Generic;
using System.IO;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Передача мира хоста клиенту: хост пересылает свои сохранения (папка <see cref="Application.persistentDataPath"/>),
    /// клиент делает резервную копию своих и записывает полученные.
    ///
    /// <para>Зачем это нужно: Internet Cafe Simulator 2 — одиночная игра, у каждого игрока своё сохранение, поэтому
    /// «одинаковый мир» по-настоящему получается только если все грузят одни и те же данные. После передачи клиенту
    /// достаточно нажать «Продолжить»/«Загрузить» (работает и из главного меню) — и его мир побайтово совпадает с миром
    /// хоста: та же мебель, те же ПК, тот же баланс и прогресс. Дальше изменения синхронизируются пакетами
    /// (экономика, мебель, игроки, NPC), как и раньше.</para>
    ///
    /// <para>Протокол (надёжный канал, ReliableOrdered): <c>SaveSyncRequest</c> (C→S) → хост шлёт
    /// <c>SaveSyncFileBegin</c> (путь + размер), затем <c>SaveSyncChunk</c> по <see cref="ChunkSize"/> байт,
    /// в конце <c>SaveSyncDone</c>. Ошибка — <c>SaveSyncError</c> с текстом. Отправка чанков размазана по кадрам
    /// (<see cref="Update"/>), чтобы не переполнить очередь надёжного канала.</para>
    /// </summary>
    internal static class SaveSyncHandler
    {
        /// <summary>Размер чанка файла, байт.</summary>
        public const int ChunkSize = 16 * 1024;

        /// <summary>Сколько чанков одному клиенту за кадр (чтобы не заливать канал).</summary>
        private const int MaxChunksPerTick = 2;

        /// <summary>Один файл больше этого размера не передаётся (логи, кэши и пр.).</summary>
        private const long MaxFileBytes = 8L * 1024 * 1024;

        /// <summary>Предел на весь набор сохранений.</summary>
        private const long MaxTotalBytes = 32L * 1024 * 1024;

        /// <summary>Предел числа файлов.</summary>
        private const int MaxFiles = 512;

        /// <summary>Папка с резервными копиями сохранений клиента (внутри папки сохранений).</summary>
        public const string BackupFolderName = "InternetCafeMP-Backup";

        /// <summary>Сообщение для журнала мода (прогресс, ошибки, подсказки).</summary>
        public static event Action<string> Progress;

        /// <summary>Клиент сейчас принимает мир от хоста.</summary>
        public static bool IsReceiving { get; private set; }

        /// <summary>Клиент: мир хоста получен целиком (SaveSyncDone) — можно загружать сохранение.</summary>
        public static bool WorldReceived { get; private set; }

        /// <summary>Корень сохранений игры (у хоста — источник, у клиента — назначение).</summary>
        public static string SaveRoot => Application.persistentDataPath;

        /// <summary>Текст последней ошибки передачи (для журнала).</summary>
        public static string LastError { get; private set; }

        /// <summary>Хост: активные передачи (ключ — peerId клиента).</summary>
        private static readonly Dictionary<int, Transfer> Transfers = new Dictionary<int, Transfer>();

        /// <summary>Клиент: принимаемые файлы (ключ — индекс файла в сессии передачи).</summary>
        private static readonly Dictionary<int, IncomingFile> Incoming = new Dictionary<int, IncomingFile>();

        /// <summary>Клиент: резервная копия своих сохранений уже сделана в этой сессии.</summary>
        private static bool _backupDone;

        /// <summary>Клиент: сколько файлов записано.</summary>
        private static int _filesWritten;

        /// <summary>Клиент: сколько байт записано.</summary>
        private static long _bytesWritten;

        /// <summary>Хост: предупреждение о превышении общего размера уже выведено.</summary>
        private static bool _sizeWarned;

        /// <summary>
        /// Сбрасывает состояние (вызывается при остановке сети и перед новой передачей).
        /// </summary>
        public static void Reset()
        {
            Transfers.Clear();
            Incoming.Clear();
            _backupDone = false;
            _filesWritten = 0;
            _bytesWritten = 0;
            _sizeWarned = false;
            IsReceiving = false;
            WorldReceived = false;
            LastError = null;
        }

        /// <summary>
        /// Каждый кадр (из NetworkManager.PollEvents): хост докидывает чанки клиентам.
        /// </summary>
        public static void Update()
        {
            if (Transfers.Count == 0)
            {
                return;
            }

            List<int> finished = null;
            foreach (KeyValuePair<int, Transfer> pair in Transfers)
            {
                Transfer transfer = pair.Value;
                if (transfer.Peer == null || !transfer.Peer.IsConnected())
                {
                    (finished ?? (finished = new List<int>())).Add(pair.Key);
                    continue;
                }

                int sent = 0;
                while (sent < MaxChunksPerTick && transfer.Index >= 0)
                {
                    SendNextChunk(transfer);
                    sent++;

                    if (transfer.Index >= 0 && transfer.Offset >= transfer.Data.Length)
                    {
                        MoveToNextFile(transfer);
                    }
                }

                if (transfer.Index < 0)
                {
                    (finished ?? (finished = new List<int>())).Add(pair.Key);
                }
            }

            if (finished != null)
            {
                foreach (int key in finished)
                {
                    Transfers.Remove(key);
                }
            }
        }

        // =====================================================================
        // Клиент
        // =====================================================================

        /// <summary>
        /// Клиент: просит у хоста его мир (сохранения). Вызывается после успешного Handshake.
        /// </summary>
        public static void RequestWorld()
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Client || net.ServerPeer == null)
            {
                return;
            }

            Reset();
            IsReceiving = true;

            NetDataWriter writer = new NetDataWriter();
            new SaveSyncRequestPacket().Serialize(writer);
            net.SendToServer(writer, DeliveryMethod.ReliableOrdered);
            Report("Запрашиваю у хоста его мир (сохранения)…");
        }

        /// <summary>
        /// Клиент: хост начал передавать файл.
        /// </summary>
        /// <param name="sender">Пир-отправитель (должен быть сервером).</param>
        /// <param name="packet">Пакет с путём и размером файла.</param>
        public static void HandleFileBegin(NetPeer sender, SaveSyncFileBeginPacket packet)
        {
            if (!IsFromServer(sender))
            {
                return;
            }

            if (packet.Size < 0 || packet.Size > MaxFileBytes)
            {
                Report($"Файл '{packet.RelativePath}' слишком большой ({packet.Size} б) — пропускаю.");
                return;
            }

            Incoming[packet.FileIndex] = new IncomingFile
            {
                RelativePath = packet.RelativePath ?? string.Empty,
                Data = new byte[packet.Size],
                Received = 0
            };

            if (packet.Size == 0)
            {
                // Пустой файл: хост не шлёт для него чанков — записываем сразу.
                Incoming.Remove(packet.FileIndex);
                WriteFile(packet.RelativePath ?? string.Empty, new byte[0]);
            }
        }

        /// <summary>
        /// Клиент: очередной чанк файла.
        /// </summary>
        /// <param name="sender">Пир-отправитель (должен быть сервером).</param>
        /// <param name="packet">Пакет с данными чанка.</param>
        public static void HandleChunk(NetPeer sender, SaveSyncChunkPacket packet)
        {
            if (!IsFromServer(sender))
            {
                return;
            }

            IncomingFile file;
            if (!Incoming.TryGetValue(packet.FileIndex, out file) || file.Data == null || packet.Data == null)
            {
                return;
            }

            if (packet.Offset < 0 || packet.Offset + packet.Data.Length > file.Data.Length)
            {
                Report($"Чанк вне файла '{file.RelativePath}' (offset={packet.Offset}, {packet.Data.Length} б) — пропускаю.");
                return;
            }

            Buffer.BlockCopy(packet.Data, 0, file.Data, packet.Offset, packet.Data.Length);
            file.Received += packet.Data.Length;

            if (file.Received < file.Data.Length)
            {
                return;
            }

            Incoming.Remove(packet.FileIndex);
            WriteFile(file.RelativePath, file.Data);
        }

        /// <summary>
        /// Клиент: хост передал всё.
        /// </summary>
        /// <param name="sender">Пир-отправитель (должен быть сервером).</param>
        /// <param name="packet">Пакет завершения.</param>
        public static void HandleDone(NetPeer sender, SaveSyncDonePacket packet)
        {
            if (!IsFromServer(sender))
            {
                return;
            }

            IsReceiving = false;
            WorldReceived = _filesWritten > 0;
            Report($"Мир хоста получен: {_filesWritten} файлов, {_bytesWritten / 1024} КБ. " +
                   "Если вы в главном меню — нажмите «Продолжить»/«Загрузить»: мир будет ровно как у хоста. " +
                   $"Свои прежние сохранения лежат в папке {BackupFolderName}.");
        }

        /// <summary>
        /// Клиент: хост не смог передать мир.
        /// </summary>
        /// <param name="sender">Пир-отправитель (должен быть сервером).</param>
        /// <param name="packet">Пакет с текстом ошибки.</param>
        public static void HandleError(NetPeer sender, SaveSyncErrorPacket packet)
        {
            if (!IsFromServer(sender))
            {
                return;
            }

            IsReceiving = false;
            LastError = packet.Message;
            Report("Хост не передал мир: " + packet.Message + " — играем с тем миром, что есть.");
        }

        // =====================================================================
        // Хост
        // =====================================================================

        /// <summary>
        /// Хост: клиент попросил мир. Собирает список файлов сохранений и начинает передачу.
        /// </summary>
        /// <param name="client">Пир клиента.</param>
        public static void HandleRequest(NetPeer client)
        {
            NetworkManager net = NetworkManager.Instance;
            if (net == null || net.Role != NetworkRole.Host || client == null)
            {
                return;
            }

            ModConfig settings = InternetCafeMPPlugin.ModSettings;
            if (settings == null || !settings.TransferHostSaves.Value)
            {
                SendError(client, "передача мира отключена в конфиге хоста (Sync/TransferHostSaves = false)");
                return;
            }

            Transfer transfer = new Transfer { Peer = client };
            string error;
            long totalBytes;
            if (!CollectSaveFiles(transfer.Paths, transfer.Sizes, out totalBytes, out error))
            {
                SendError(client, error);
                return;
            }

            if (transfer.Paths.Count == 0)
            {
                SendError(client, "у хоста папка сохранений пуста (мир ещё не сохранён?)");
                return;
            }

            Transfers[client.GetPeerId()] = transfer;
            InternetCafeMPPlugin.Log?.LogInfo(
                $"[SaveSync] Передаю мир клиенту {client.GetEndPointString()}: {transfer.Paths.Count} файлов, {totalBytes / 1024} КБ.");

            MoveToNextFile(transfer);
        }

        /// <summary>
        /// Собирает файлы сохранений хоста (относительные пути и размеры).
        /// </summary>
        /// <param name="paths">Сюда складываются относительные пути (через '/').</param>
        /// <param name="sizes">Сюда складываются размеры в байтах.</param>
        /// <param name="totalBytes">Суммарный размер.</param>
        /// <param name="error">Текст ошибки, если вернуть false.</param>
        /// <returns>true, если список собран.</returns>
        private static bool CollectSaveFiles(List<string> paths, List<long> sizes, out long totalBytes, out string error)
        {
            paths.Clear();
            sizes.Clear();
            totalBytes = 0;
            error = null;
            _sizeWarned = false;

            string root = SaveRoot;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                error = "папка сохранений не найдена: " + (root ?? "<null>");
                return false;
            }

            List<string> files = new List<string>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    files.Add(file);
                }
            }
            catch (Exception ex)
            {
                // Часть файлов могли не перечислиться (заняты/нет доступа) — передаём то, что собрали.
                InternetCafeMPPlugin.Log?.LogWarning("[SaveSync] Не удалось перечислить часть сохранений: " + ex.Message);
            }

            files.Sort(StringComparer.OrdinalIgnoreCase); // стабильный порядок — одинаковый у всех клиентов
            foreach (string file in files)
            {
                string relative = ToRelativePath(root, file);
                if (string.IsNullOrEmpty(relative))
                {
                    continue;
                }

                // Свои бэкапы и логи не передаём: клиенту нужен мир, а не история копий.
                if (relative.StartsWith(BackupFolderName + "/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string extension = Path.GetExtension(file);
                if (string.Equals(extension, ".log", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long size;
                try
                {
                    size = new FileInfo(file).Length;
                }
                catch (Exception)
                {
                    continue;
                }

                if (size > MaxFileBytes)
                {
                    InternetCafeMPPlugin.Log?.LogDebug($"[SaveSync] Файл не передан (больше {MaxFileBytes / 1024 / 1024} МБ): {relative}");
                    continue;
                }

                if (totalBytes + size > MaxTotalBytes || paths.Count >= MaxFiles)
                {
                    if (!_sizeWarned)
                    {
                        _sizeWarned = true;
                        InternetCafeMPPlugin.Log?.LogWarning(
                            $"[SaveSync] Сохранения не влезли в лимит ({MaxTotalBytes / 1024 / 1024} МБ / {MaxFiles} файлов) — передана часть мира.");
                    }

                    break;
                }

                paths.Add(relative);
                sizes.Add(size);
                totalBytes += size;
            }

            return true;
        }

        /// <summary>
        /// Хост: переходит к следующему файлу (или завершает передачу).
        /// </summary>
        /// <param name="transfer">Текущая передача.</param>
        private static void MoveToNextFile(Transfer transfer)
        {
            int next = transfer.Index + 1;
            while (next < transfer.Paths.Count)
            {
                byte[] data;
                try
                {
                    data = File.ReadAllBytes(Path.Combine(SaveRoot, transfer.Paths[next].Replace('/', Path.DirectorySeparatorChar)));
                }
                catch (Exception ex)
                {
                    InternetCafeMPPlugin.Log?.LogDebug($"[SaveSync] Не удалось прочитать {transfer.Paths[next]}: {ex.Message}");
                    next++;
                    continue;
                }

                transfer.Index = next;
                transfer.Data = data;
                transfer.Offset = 0;

                NetDataWriter writer = new NetDataWriter();
                new SaveSyncFileBeginPacket(transfer.Index, transfer.Paths[next], data.Length).Serialize(writer);
                if (!transfer.Peer.TrySend(writer, DeliveryMethod.ReliableOrdered))
                {
                    transfer.Index = -1; // пир отвалился — Update() приберёт передачу
                }

                return;
            }

            // Файлы кончились — сообщаем клиенту, что мир передан целиком.
            transfer.Index = -1;
            long totalBytes = 0;
            for (int i = 0; i < transfer.Sizes.Count; i++)
            {
                totalBytes += transfer.Sizes[i];
            }

            NetDataWriter done = new NetDataWriter();
            new SaveSyncDonePacket(transfer.Paths.Count, totalBytes).Serialize(done);
            transfer.Peer.TrySend(done, DeliveryMethod.ReliableOrdered);
            InternetCafeMPPlugin.Log?.LogInfo(
                $"[SaveSync] Мир передан клиенту {transfer.Peer.GetEndPointString()}: {transfer.Paths.Count} файлов, {totalBytes / 1024} КБ.");
        }

        /// <summary>
        /// Хост: отправляет следующий чанк текущего файла.
        /// </summary>
        /// <param name="transfer">Текущая передача.</param>
        private static void SendNextChunk(Transfer transfer)
        {
            if (transfer.Index < 0 || transfer.Data == null || transfer.Offset >= transfer.Data.Length)
            {
                return;
            }

            int length = Mathf.Min(ChunkSize, transfer.Data.Length - transfer.Offset);
            byte[] chunk = new byte[length];
            Buffer.BlockCopy(transfer.Data, transfer.Offset, chunk, 0, length);

            NetDataWriter writer = new NetDataWriter();
            new SaveSyncChunkPacket(transfer.Index, transfer.Offset, chunk).Serialize(writer);
            transfer.Offset += length;

            if (!transfer.Peer.TrySend(writer, DeliveryMethod.ReliableOrdered))
            {
                transfer.Index = -1;
            }
        }

        /// <summary>
        /// Хост: сообщает клиенту об ошибке передачи.
        /// </summary>
        /// <param name="client">Пир клиента.</param>
        /// <param name="message">Текст ошибки.</param>
        private static void SendError(NetPeer client, string message)
        {
            NetDataWriter writer = new NetDataWriter();
            new SaveSyncErrorPacket(message ?? string.Empty).Serialize(writer);
            client.TrySend(writer, DeliveryMethod.ReliableOrdered);
            InternetCafeMPPlugin.Log?.LogWarning($"[SaveSync] Клиенту {client.GetEndPointString()} мир не передан: {message}");
        }

        // =====================================================================
        // Клиент: запись файлов
        // =====================================================================

        /// <summary>
        /// Клиент: записывает принятый файл (перед первым файлом делает резервную копию своих сохранений).
        /// </summary>
        /// <param name="relativePath">Относительный путь (через '/').</param>
        /// <param name="data">Данные файла.</param>
        private static void WriteFile(string relativePath, byte[] data)
        {
            string fullPath = ResolveSafePath(relativePath);
            if (fullPath == null)
            {
                Report($"Недопустимый путь файла мира: '{relativePath}' — пропускаю.");
                return;
            }

            EnsureBackup();

            try
            {
                string directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllBytes(fullPath, data);
                _filesWritten++;
                _bytesWritten += data != null ? data.Length : 0;
                InternetCafeMPPlugin.Log?.LogDebug($"[SaveSync] Записан файл мира: {relativePath} ({(data != null ? data.Length : 0)} б).");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Report($"Не удалось записать файл мира '{relativePath}': {ex.Message}");
            }
        }

        /// <summary>
        /// Преобразует относительный путь в абсолютный внутри папки сохранений, отсекая попытки выйти за её пределы.
        /// </summary>
        /// <param name="relativePath">Относительный путь от хоста.</param>
        /// <returns>Абсолютный путь или null, если путь недопустим.</returns>
        private static string ResolveSafePath(string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
            {
                return null;
            }

            string normalized = relativePath.Replace('\\', '/').TrimStart('/');
            string[] parts = normalized.Split('/');
            foreach (string part in parts)
            {
                if (part == ".." || part == "." || part.IndexOf(':') >= 0)
                {
                    return null;
                }
            }

            string root = SaveRoot;
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            string combined = Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar));
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullPath = Path.GetFullPath(combined);
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
                || fullPath.Length <= fullRoot.Length
                || fullPath[fullRoot.Length] != Path.DirectorySeparatorChar)
            {
                return null; // путь вне папки сохранений (или её «родственник» вроде …\SavesX)
            }

            return fullPath;
        }

        /// <summary>
        /// Клиент: копирует свои сохранения в папку <see cref="BackupFolderName"/> (один раз за сессию).
        /// </summary>
        private static void EnsureBackup()
        {
            if (_backupDone)
            {
                return;
            }

            _backupDone = true;

            try
            {
                string root = SaveRoot;
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                {
                    return;
                }

                string backupRoot = Path.Combine(root, BackupFolderName);
                string destination = Path.Combine(backupRoot, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
                Directory.CreateDirectory(destination);
                CopyDirectory(root, destination, backupRoot);
                InternetCafeMPPlugin.Log?.LogInfo($"[SaveSync] Резервная копия сохранений клиента: {destination}");
            }
            catch (Exception ex)
            {
                Report("Не удалось сделать резервную копию своих сохранений: " + ex.Message);
            }
        }

        /// <summary>
        /// Рекурсивно копирует папку, пропуская указанную подпапку (иначе бэкап начал бы копировать сам себя).
        /// </summary>
        /// <param name="source">Источник.</param>
        /// <param name="destination">Назначение.</param>
        /// <param name="skip">Абсолютный путь папки, которую не копируем.</param>
        private static void CopyDirectory(string source, string destination, string skip)
        {
            Directory.CreateDirectory(destination);

            foreach (string file in Directory.EnumerateFiles(source))
            {
                try
                {
                    File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
                }
                catch (Exception)
                {
                    // файл может быть занят игрой — не страшно, копируем остальное
                }
            }

            foreach (string directory in Directory.EnumerateDirectories(source))
            {
                if (string.Equals(directory, skip, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)), skip);
            }
        }

        // =====================================================================
        // Вспомогательное
        // =====================================================================

        /// <summary>
        /// Проверяет, что пакет пришёл от сервера и мы клиент.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <returns>true, если это ответ хоста.</returns>
        private static bool IsFromServer(NetPeer sender)
        {
            NetworkManager net = NetworkManager.Instance;
            return net != null && net.Role == NetworkRole.Client && sender != null && net.ServerPeer == sender;
        }

        /// <summary>
        /// Относительный путь файла внутри корня сохранений (через '/'), без ведущего разделителя.
        /// </summary>
        /// <param name="root">Корень сохранений.</param>
        /// <param name="fullPath">Полный путь файла.</param>
        /// <returns>Относительный путь или пустая строка.</returns>
        private static string ToRelativePath(string root, string fullPath)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(fullPath))
            {
                return string.Empty;
            }

            string normalizedRoot = root.Replace('\\', '/').TrimEnd('/');
            string normalizedPath = fullPath.Replace('\\', '/');
            if (!normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return normalizedPath.Substring(normalizedRoot.Length).TrimStart('/');
        }

        /// <summary>
        /// Пишет сообщение в журнал мода (событие <see cref="Progress"/>) и в лог BepInEx.
        /// </summary>
        /// <param name="message">Текст сообщения.</param>
        private static void Report(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            InternetCafeMPPlugin.Log?.LogInfo("[SaveSync] " + message);
            Progress?.Invoke(message);
        }

        /// <summary>
        /// Состояние передачи одного файла хостом одному клиенту.
        /// </summary>
        private sealed class Transfer
        {
            /// <summary>Пир клиента.</summary>
            public NetPeer Peer;

            /// <summary>Относительные пути файлов (через '/').</summary>
            public readonly List<string> Paths = new List<string>();

            /// <summary>Размеры файлов, байт (индекс соответствует <see cref="Paths"/>).</summary>
            public readonly List<long> Sizes = new List<long>();

            /// <summary>Индекс текущего файла (-1 — передача завершена).</summary>
            public int Index = -1;

            /// <summary>Данные текущего файла.</summary>
            public byte[] Data;

            /// <summary>Сколько байт текущего файла уже отправлено.</summary>
            public int Offset;
        }

        /// <summary>
        /// Принимаемый клиентом файл.
        /// </summary>
        private sealed class IncomingFile
        {
            /// <summary>Относительный путь (через '/').</summary>
            public string RelativePath;

            /// <summary>Буфер под файл целиком.</summary>
            public byte[] Data;

            /// <summary>Сколько байт уже принято.</summary>
            public int Received;
        }
    }
}
