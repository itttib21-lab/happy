using System;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace InternetCafeMP
{
    /// <summary>
    /// Тип сетевого пакета. Первый байт каждого пакета.
    /// Значения фиксированы для совместимости версий.
    /// </summary>
    public enum PacketType : byte
    {
        /// <summary>C→S, 1 раз при подключении, ReliableOrdered.</summary>
        HandshakeRequest = 0,

        /// <summary>S→C, 1 раз в ответ, ReliableOrdered.</summary>
        HandshakeResponse = 1,

        /// <summary>S→C broadcast, по событию (join), ReliableOrdered.</summary>
        PlayerSpawn = 2,

        /// <summary>S→C broadcast, по событию (leave), ReliableOrdered.</summary>
        PlayerDespawn = 3,

        /// <summary>C→S→C, 10–20 Гц, UnreliableSequenced.</summary>
        PlayerTransform = 4,

        /// <summary>C→S→C, по изменению + 5 Гц, UnreliableSequenced.</summary>
        PlayerAnimation = 5,

        /// <summary>C→S→C, по событию (sit/interact), ReliableOrdered.</summary>
        PlayerState = 6,

        /// <summary>S→C, по событию (Host спавнит), ReliableOrdered.</summary>
        NpcSpawn = 7,

        /// <summary>S→C, 5–10 Гц если движется, UnreliableSequenced.</summary>
        NpcTransform = 8,

        /// <summary>S→C, по событию, ReliableOrdered.</summary>
        NpcStateChange = 9,

        /// <summary>S→C, по событию, ReliableOrdered.</summary>
        NpcDespawn = 10,

        /// <summary>S→C, по событию (продажа/покупка), ReliableOrdered.</summary>
        EconomyChange = 11,

        /// <summary>C→S, по событию (запрос покупки), ReliableOrdered.</summary>
        EconomyRequest = 12,

        /// <summary>S→C unicast, 1 раз при join, ReliableOrdered.</summary>
        EconomySnapshot = 13,

        /// <summary>S→C, по событию (подтверждено Host), ReliableOrdered.</summary>
        FurniturePlace = 14,

        /// <summary>S→C, по событию, ReliableOrdered.</summary>
        FurnitureRemove = 15,

        /// <summary>S→C, по событию, ReliableOrdered.</summary>
        PcStateChange = 16,

        /// <summary>S→C unicast, 1 раз при join чанками, ReliableOrdered.</summary>
        WorldSnapshot = 17,

        /// <summary>S→C, 1 Гц, UnreliableSequenced.</summary>
        TimeSync = 18,

        /// <summary>C→S→C, по отправке, ReliableOrdered.</summary>
        ChatMessage = 19,

        /// <summary>Оба, 1 Гц, Unreliable.</summary>
        Ping = 20,

        /// <summary>Оба (ответ на Ping), 1 Гц, Unreliable.</summary>
        Pong = 21,

        /// <summary>Оба, по событию, ReliableOrdered.</summary>
        Disconnect = 22,

        /// <summary>S→C, редко, ReliableOrdered (v2, задел).</summary>
        HostMigration = 23,

        /// <summary>S→C unicast, ответ хоста на EconomyRequest (подтвердил/отклонил), ReliableOrdered (Блок 7).</summary>
        EconomyResponse = 24,

        /// <summary>S→C, по изменению уровня/репутации кафе, ReliableOrdered (Блок 7).</summary>
        CafeProgress = 25,

        /// <summary>C→S, после успешного Handshake: «пришли мне свой мир (сохранения)». ReliableOrdered.</summary>
        SaveSyncRequest = 26,

        /// <summary>S→C: хост начинает передавать файл (индекс, относительный путь, размер). ReliableOrdered.</summary>
        SaveSyncFileBegin = 27,

        /// <summary>S→C: чанк файла мира (индекс файла, смещение, данные). ReliableOrdered.</summary>
        SaveSyncChunk = 28,

        /// <summary>S→C: все файлы мира переданы. ReliableOrdered.</summary>
        SaveSyncDone = 29,

        /// <summary>S→C: передать мир не удалось (текст причины). ReliableOrdered.</summary>
        SaveSyncError = 30,

        /// <summary>C→S: клиент просит свежий снимок мира + экономики (после загрузки сохранения хоста; периодически — для самовосстановления). ReliableOrdered.</summary>
        WorldRefreshRequest = 31
    }

    /// <summary>
    /// Хелпер квантования для компактной сериализации (Vector3 → 3×short, Yaw → ushort).
    /// </summary>
    internal static class PacketQuantize
    {
        /// <summary>Записывает Vector3 как 3×short (точность 0.1 м).</summary>
        /// <param name="writer">Writer.</param>
        /// <param name="value">Позиция.</param>
        public static void WriteVector3(NetDataWriter writer, Vector3 value)
        {
            writer.Put((short)(value.x * 10f));
            writer.Put((short)(value.y * 10f));
            writer.Put((short)(value.z * 10f));
        }

        /// <summary>Читает Vector3 из 3×short.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Позиция.</returns>
        public static Vector3 ReadVector3(NetDataReader reader)
        {
            return new Vector3(reader.GetShort() / 10f, reader.GetShort() / 10f, reader.GetShort() / 10f);
        }

        /// <summary>Записывает Yaw (0–360°) как ushort (yaw×10).</summary>
        /// <param name="writer">Writer.</param>
        /// <param name="yaw">Угол в градусах.</param>
        public static void WriteYaw(NetDataWriter writer, float yaw)
        {
            float n = ((yaw % 360f) + 360f) % 360f;
            writer.Put((ushort)(n * 10f));
        }

        /// <summary>Читает Yaw из ushort.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Угол в градусах.</returns>
        public static float ReadYaw(NetDataReader reader)
        {
            return reader.GetUShort() / 10f;
        }
    }

    /// <summary>
    /// Handshake-запрос. C→S, 1 раз при подключении, ReliableOrdered.
    /// Отправляет: клиент. Принимает: хост.
    /// </summary>
    public readonly struct HandshakeRequestPacket
    {
        /// <summary>Версия протокола.</summary>
        public readonly byte ProtocolVersion;

        /// <summary>Имя игрока.</summary>
        public readonly string PlayerName;

        /// <summary>Версия мода.</summary>
        public readonly string ModVersion;

        /// <summary>Создаёт пакет handshake-запроса.</summary>
        /// <param name="protocolVersion">Версия протокола.</param>
        /// <param name="playerName">Имя игрока.</param>
        /// <param name="modVersion">Версия мода.</param>
        public HandshakeRequestPacket(byte protocolVersion, string playerName, string modVersion)
        {
            ProtocolVersion = protocolVersion;
            PlayerName = playerName ?? string.Empty;
            ModVersion = modVersion ?? string.Empty;
        }

        /// <summary>Сериализует пакет (PacketType + payload).</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.HandshakeRequest);
            writer.Put(ProtocolVersion);
            writer.Put(PlayerName);
            writer.Put(ModVersion);
        }

        /// <summary>Десериализует payload (PacketType уже прочитан роутером).</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static HandshakeRequestPacket Deserialize(NetDataReader reader)
        {
            byte protocolVersion = reader.GetByte();
            string playerName = reader.GetString();
            string modVersion = reader.GetString();
            return new HandshakeRequestPacket(protocolVersion, playerName, modVersion);
        }
    }

    /// <summary>
    /// Handshake-ответ. S→C, 1 раз в ответ, ReliableOrdered.
    /// Отправляет: хост. Принимает: клиент.
    /// </summary>
    public readonly struct HandshakeResponsePacket
    {
        /// <summary>Результат: 0=OK, 1=VersionMismatch, 2=Full.</summary>
        public readonly byte Result;

        /// <summary>Имя сервера.</summary>
        public readonly string ServerName;

        /// <summary>Макс. игроков.</summary>
        public readonly byte MaxPlayers;

        /// <summary>Id хоста.</summary>
        public readonly ushort HostPlayerId;

        /// <summary>PlayerId, назначенный хостом этому клиенту (0 = хост; клиентские id = peerId + 1).</summary>
        public readonly ushort AssignedPlayerId;

        /// <summary>Время сервера (ms).</summary>
        public readonly uint ServerTime;

        /// <summary>Создаёт пакет handshake-ответа.</summary>
        /// <param name="result">Результат.</param>
        /// <param name="serverName">Имя сервера.</param>
        /// <param name="maxPlayers">Макс. игроков.</param>
        /// <param name="hostPlayerId">Id хоста.</param>
        /// <param name="assignedPlayerId">PlayerId, назначенный клиенту.</param>
        /// <param name="serverTime">Время сервера.</param>
        public HandshakeResponsePacket(byte result, string serverName, byte maxPlayers, ushort hostPlayerId, ushort assignedPlayerId, uint serverTime)
        {
            Result = result;
            ServerName = serverName ?? string.Empty;
            MaxPlayers = maxPlayers;
            HostPlayerId = hostPlayerId;
            AssignedPlayerId = assignedPlayerId;
            ServerTime = serverTime;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.HandshakeResponse);
            writer.Put(Result);
            writer.Put(ServerName);
            writer.Put(MaxPlayers);
            writer.Put(HostPlayerId);
            writer.Put(AssignedPlayerId);
            writer.Put(ServerTime);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static HandshakeResponsePacket Deserialize(NetDataReader reader)
        {
            byte result = reader.GetByte();
            string serverName = reader.GetString();
            byte maxPlayers = reader.GetByte();
            ushort hostPlayerId = reader.GetUShort();
            ushort assignedPlayerId = reader.GetUShort();
            uint serverTime = reader.GetUInt();
            return new HandshakeResponsePacket(result, serverName, maxPlayers, hostPlayerId, assignedPlayerId, serverTime);
        }
    }

    /// <summary>
    /// Спавн игрока. S→C broadcast, по событию (join), ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct PlayerSpawnPacket
    {
        /// <summary>Id игрока (выдаёт Host).</summary>
        public readonly ushort PlayerId;

        /// <summary>Имя игрока.</summary>
        public readonly string PlayerName;

        /// <summary>Позиция спавна.</summary>
        public readonly Vector3 Position;

        /// <summary>Yaw спавна (градусы).</summary>
        public readonly float Yaw;

        /// <summary>Является ли хостом.</summary>
        public readonly bool IsHost;

        /// <summary>Создаёт пакет спавна игрока.</summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="playerName">Имя игрока.</param>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        /// <param name="isHost">IsHost.</param>
        public PlayerSpawnPacket(ushort playerId, string playerName, Vector3 position, float yaw, bool isHost)
        {
            PlayerId = playerId;
            PlayerName = playerName ?? string.Empty;
            Position = position;
            Yaw = yaw;
            IsHost = isHost;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.PlayerSpawn);
            writer.Put(PlayerId);
            writer.Put(PlayerName);
            PacketQuantize.WriteVector3(writer, Position);
            PacketQuantize.WriteYaw(writer, Yaw);
            writer.Put(IsHost);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PlayerSpawnPacket Deserialize(NetDataReader reader)
        {
            ushort playerId = reader.GetUShort();
            string playerName = reader.GetString();
            Vector3 position = PacketQuantize.ReadVector3(reader);
            float yaw = PacketQuantize.ReadYaw(reader);
            bool isHost = reader.GetBool();
            return new PlayerSpawnPacket(playerId, playerName, position, yaw, isHost);
        }
    }

    /// <summary>
    /// Деспавн игрока. S→C broadcast, по событию (leave), ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct PlayerDespawnPacket
    {
        /// <summary>Id игрока.</summary>
        public readonly ushort PlayerId;

        /// <summary>Причина: 0=Leave, 1=Kick, 2=Timeout.</summary>
        public readonly byte Reason;

        /// <summary>Создаёт пакет деспавна игрока.</summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="reason">Причина.</param>
        public PlayerDespawnPacket(ushort playerId, byte reason)
        {
            PlayerId = playerId;
            Reason = reason;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.PlayerDespawn);
            writer.Put(PlayerId);
            writer.Put(Reason);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PlayerDespawnPacket Deserialize(NetDataReader reader)
        {
            ushort playerId = reader.GetUShort();
            byte reason = reader.GetByte();
            return new PlayerDespawnPacket(playerId, reason);
        }
    }

    /// <summary>
    /// Трансформация игрока. C→S→C, 10–20 Гц, UnreliableSequenced.
    /// Отправляет: клиент. Ретранслирует: хост. Принимают: остальные клиенты.
    /// </summary>
    public readonly struct PlayerTransformPacket
    {
        /// <summary>Id игрока.</summary>
        public readonly ushort PlayerId;

        /// <summary>Позиция.</summary>
        public readonly Vector3 Position;

        /// <summary>Yaw (градусы).</summary>
        public readonly float Yaw;

        /// <summary>Тик для sequenced.</summary>
        public readonly ushort Tick;

        /// <summary>Создаёт пакет трансформации.</summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        /// <param name="tick">Тик.</param>
        public PlayerTransformPacket(ushort playerId, Vector3 position, float yaw, ushort tick)
        {
            PlayerId = playerId;
            Position = position;
            Yaw = yaw;
            Tick = tick;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.PlayerTransform);
            writer.Put(PlayerId);
            PacketQuantize.WriteVector3(writer, Position);
            PacketQuantize.WriteYaw(writer, Yaw);
            writer.Put(Tick);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PlayerTransformPacket Deserialize(NetDataReader reader)
        {
            ushort playerId = reader.GetUShort();
            Vector3 position = PacketQuantize.ReadVector3(reader);
            float yaw = PacketQuantize.ReadYaw(reader);
            ushort tick = reader.GetUShort();
            return new PlayerTransformPacket(playerId, position, yaw, tick);
        }
    }

    /// <summary>
    /// Анимация игрока. C→S→C, по изменению + 5 Гц, UnreliableSequenced.
    /// Отправляет: клиент. Принимают: остальные клиенты.
    /// </summary>
    public readonly struct PlayerAnimationPacket
    {
        /// <summary>Id игрока.</summary>
        public readonly ushort PlayerId;

        /// <summary>Состояние: 0=Idle, 1=Walk, 2=Run, 3=Sit, 4=UsePc.</summary>
        public readonly byte AnimState;

        /// <summary>Скорость 0–255.</summary>
        public readonly byte Speed;

        /// <summary>Сидит ли.</summary>
        public readonly bool IsSitting;

        /// <summary>Id ПК если сидит (0=нет).</summary>
        public readonly ushort SittingPcId;

        /// <summary>Создаёт пакет анимации.</summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="animState">Состояние.</param>
        /// <param name="speed">Скорость.</param>
        /// <param name="isSitting">IsSitting.</param>
        /// <param name="sittingPcId">Id ПК.</param>
        public PlayerAnimationPacket(ushort playerId, byte animState, byte speed, bool isSitting, ushort sittingPcId)
        {
            PlayerId = playerId;
            AnimState = animState;
            Speed = speed;
            IsSitting = isSitting;
            SittingPcId = sittingPcId;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.PlayerAnimation);
            writer.Put(PlayerId);
            writer.Put(AnimState);
            writer.Put(Speed);
            writer.Put(IsSitting);
            writer.Put(SittingPcId);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PlayerAnimationPacket Deserialize(NetDataReader reader)
        {
            ushort playerId = reader.GetUShort();
            byte animState = reader.GetByte();
            byte speed = reader.GetByte();
            bool isSitting = reader.GetBool();
            ushort sittingPcId = reader.GetUShort();
            return new PlayerAnimationPacket(playerId, animState, speed, isSitting, sittingPcId);
        }
    }

    /// <summary>
    /// Состояние/действие игрока. C→S→C, по событию, ReliableOrdered.
    /// Отправляет: клиент. Принимают: хост и остальные.
    /// </summary>
    public readonly struct PlayerStatePacket
    {
        /// <summary>Id игрока.</summary>
        public readonly ushort PlayerId;

        /// <summary>Тип: 0=SitPc, 1=Stand, 2=Interact, 3=UseFurniture.</summary>
        public readonly byte ActionType;

        /// <summary>NetId цели.</summary>
        public readonly ushort TargetNetId;

        /// <summary>Позиция цели.</summary>
        public readonly Vector3 TargetPos;

        /// <summary>Создаёт пакет состояния игрока.</summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="actionType">Тип действия.</param>
        /// <param name="targetNetId">NetId цели.</param>
        /// <param name="targetPos">Позиция цели.</param>
        public PlayerStatePacket(ushort playerId, byte actionType, ushort targetNetId, Vector3 targetPos)
        {
            PlayerId = playerId;
            ActionType = actionType;
            TargetNetId = targetNetId;
            TargetPos = targetPos;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.PlayerState);
            writer.Put(PlayerId);
            writer.Put(ActionType);
            writer.Put(TargetNetId);
            PacketQuantize.WriteVector3(writer, TargetPos);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PlayerStatePacket Deserialize(NetDataReader reader)
        {
            ushort playerId = reader.GetUShort();
            byte actionType = reader.GetByte();
            ushort targetNetId = reader.GetUShort();
            Vector3 targetPos = PacketQuantize.ReadVector3(reader);
            return new PlayerStatePacket(playerId, actionType, targetNetId, targetPos);
        }
    }

    /// <summary>
    /// Спавн NPC. S→C, по событию, ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct NpcSpawnPacket
    {
        /// <summary>NetId NPC (выдаёт Host).</summary>
        public readonly uint NpcNetId;

        /// <summary>Тип: 0=Client, 1=Worker, 2=Visitor.</summary>
        public readonly byte NpcType;

        /// <summary>Позиция спавна.</summary>
        public readonly Vector3 Position;

        /// <summary>Yaw спавна.</summary>
        public readonly float Yaw;

        /// <summary>Id скина.</summary>
        public readonly byte SkinId;

        /// <summary>Начальное состояние.</summary>
        public readonly byte InitialState;

        /// <summary>Создаёт пакет спавна NPC.</summary>
        /// <param name="npcNetId">NetId.</param>
        /// <param name="npcType">Тип.</param>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        /// <param name="skinId">SkinId.</param>
        /// <param name="initialState">Начальное состояние.</param>
        public NpcSpawnPacket(uint npcNetId, byte npcType, Vector3 position, float yaw, byte skinId, byte initialState)
        {
            NpcNetId = npcNetId;
            NpcType = npcType;
            Position = position;
            Yaw = yaw;
            SkinId = skinId;
            InitialState = initialState;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.NpcSpawn);
            writer.Put(NpcNetId);
            writer.Put(NpcType);
            PacketQuantize.WriteVector3(writer, Position);
            PacketQuantize.WriteYaw(writer, Yaw);
            writer.Put(SkinId);
            writer.Put(InitialState);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static NpcSpawnPacket Deserialize(NetDataReader reader)
        {
            uint npcNetId = reader.GetUInt();
            byte npcType = reader.GetByte();
            Vector3 position = PacketQuantize.ReadVector3(reader);
            float yaw = PacketQuantize.ReadYaw(reader);
            byte skinId = reader.GetByte();
            byte initialState = reader.GetByte();
            return new NpcSpawnPacket(npcNetId, npcType, position, yaw, skinId, initialState);
        }
    }

    /// <summary>
    /// Трансформация NPC. S→C, тик 100 мс (10 Гц) при движении/изменении, для неподвижных — refresh 1 Гц, UnreliableSequenced.
    /// Отправляет: хост. Принимают: все клиенты.
    /// Несёт позицию, целевую точку (куда идёт / где сидит) и state-id — клиент может восстановить
    /// состояние NPC даже без отдельного NpcStateChange (потерян при join — догонит следующий тик).
    /// </summary>
    public readonly struct NpcTransformPacket
    {
        /// <summary>NetId NPC.</summary>
        public readonly uint NpcNetId;

        /// <summary>Позиция.</summary>
        public readonly Vector3 Position;

        /// <summary>Yaw.</summary>
        public readonly float Yaw;

        /// <summary>Скорость 0–255 (десятые м/с).</summary>
        public readonly byte Speed;

        /// <summary>Текущее состояние NPC (см. NpcSyncHandler.NpcState): 0=Enter, 1=Order, 2=Play(сидит за ПК), 3=Pay, 4=Leave, 5=Queue, 255=Unknown.</summary>
        public readonly byte State;

        /// <summary>Целевая точка: назначение NavMeshAgent, место за ПК или текущая позиция, если NPC стоит.</summary>
        public readonly Vector3 TargetPos;

        /// <summary>Тик.</summary>
        public readonly ushort Tick;

        /// <summary>Создаёт пакет трансформации NPC.</summary>
        /// <param name="npcNetId">NetId.</param>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        /// <param name="speed">Скорость, десятые м/с.</param>
        /// <param name="state">Состояние NPC.</param>
        /// <param name="targetPos">Целевая точка.</param>
        /// <param name="tick">Тик.</param>
        public NpcTransformPacket(uint npcNetId, Vector3 position, float yaw, byte speed, byte state, Vector3 targetPos, ushort tick)
        {
            NpcNetId = npcNetId;
            Position = position;
            Yaw = yaw;
            Speed = speed;
            State = state;
            TargetPos = targetPos;
            Tick = tick;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.NpcTransform);
            writer.Put(NpcNetId);
            PacketQuantize.WriteVector3(writer, Position);
            PacketQuantize.WriteYaw(writer, Yaw);
            writer.Put(Speed);
            writer.Put(State);
            PacketQuantize.WriteVector3(writer, TargetPos);
            writer.Put(Tick);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static NpcTransformPacket Deserialize(NetDataReader reader)
        {
            uint npcNetId = reader.GetUInt();
            Vector3 position = PacketQuantize.ReadVector3(reader);
            float yaw = PacketQuantize.ReadYaw(reader);
            byte speed = reader.GetByte();
            byte state = reader.GetByte();
            Vector3 targetPos = PacketQuantize.ReadVector3(reader);
            ushort tick = reader.GetUShort();
            return new NpcTransformPacket(npcNetId, position, yaw, speed, state, targetPos, tick);
        }
    }

    /// <summary>
    /// Смена состояния NPC. S→C, по событию, ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct NpcStateChangePacket
    {
        /// <summary>NetId NPC.</summary>
        public readonly uint NpcNetId;

        /// <summary>Новое состояние: 0=Enter, 1=Order, 2=Play, 3=Pay, 4=Leave, 5=Queue.</summary>
        public readonly byte NewState;

        /// <summary>Id ПК-цели.</summary>
        public readonly ushort TargetPcId;

        /// <summary>Позиция цели.</summary>
        public readonly Vector3 TargetPos;

        /// <summary>Создаёт пакет смены состояния NPC.</summary>
        /// <param name="npcNetId">NetId.</param>
        /// <param name="newState">Новое состояние.</param>
        /// <param name="targetPcId">Id ПК.</param>
        /// <param name="targetPos">Позиция цели.</param>
        public NpcStateChangePacket(uint npcNetId, byte newState, ushort targetPcId, Vector3 targetPos)
        {
            NpcNetId = npcNetId;
            NewState = newState;
            TargetPcId = targetPcId;
            TargetPos = targetPos;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.NpcStateChange);
            writer.Put(NpcNetId);
            writer.Put(NewState);
            writer.Put(TargetPcId);
            PacketQuantize.WriteVector3(writer, TargetPos);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static NpcStateChangePacket Deserialize(NetDataReader reader)
        {
            uint npcNetId = reader.GetUInt();
            byte newState = reader.GetByte();
            ushort targetPcId = reader.GetUShort();
            Vector3 targetPos = PacketQuantize.ReadVector3(reader);
            return new NpcStateChangePacket(npcNetId, newState, targetPcId, targetPos);
        }
    }

    /// <summary>
    /// Деспавн NPC. S→C, по событию, ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct NpcDespawnPacket
    {
        /// <summary>NetId NPC.</summary>
        public readonly uint NpcNetId;

        /// <summary>Причина.</summary>
        public readonly byte Reason;

        /// <summary>Создаёт пакет деспавна NPC.</summary>
        /// <param name="npcNetId">NetId.</param>
        /// <param name="reason">Причина.</param>
        public NpcDespawnPacket(uint npcNetId, byte reason)
        {
            NpcNetId = npcNetId;
            Reason = reason;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.NpcDespawn);
            writer.Put(NpcNetId);
            writer.Put(Reason);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static NpcDespawnPacket Deserialize(NetDataReader reader)
        {
            uint npcNetId = reader.GetUInt();
            byte reason = reader.GetByte();
            return new NpcDespawnPacket(npcNetId, reason);
        }
    }

    /// <summary>
    /// Изменение экономики. S→C, по событию, ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct EconomyChangePacket
    {
        /// <summary>Новый баланс.</summary>
        public readonly int NewBalance;

        /// <summary>Дельта.</summary>
        public readonly int Delta;

        /// <summary>Причина: 0=Sale/Income, 1=Purchase, 2=Service, 3=Fine, 4=Correction (сверка хоста, см. EconomySyncHandler).</summary>
        public readonly byte Reason;

        /// <summary>Id игрока (0=система).</summary>
        public readonly ushort PlayerId;

        /// <summary>Id транзакции.</summary>
        public readonly uint TransactionId;

        /// <summary>Создаёт пакет изменения экономики.</summary>
        /// <param name="newBalance">Новый баланс.</param>
        /// <param name="delta">Дельта.</param>
        /// <param name="reason">Причина.</param>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="transactionId">Id транзакции.</param>
        public EconomyChangePacket(int newBalance, int delta, byte reason, ushort playerId, uint transactionId)
        {
            NewBalance = newBalance;
            Delta = delta;
            Reason = reason;
            PlayerId = playerId;
            TransactionId = transactionId;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.EconomyChange);
            writer.Put(NewBalance);
            writer.Put(Delta);
            writer.Put(Reason);
            writer.Put(PlayerId);
            writer.Put(TransactionId);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static EconomyChangePacket Deserialize(NetDataReader reader)
        {
            int newBalance = reader.GetInt();
            int delta = reader.GetInt();
            byte reason = reader.GetByte();
            ushort playerId = reader.GetUShort();
            uint transactionId = reader.GetUInt();
            return new EconomyChangePacket(newBalance, delta, reason, playerId, transactionId);
        }
    }

    /// <summary>
    /// Запрос экономики (покупка; в ТЗ Блока 7 — «PurchaseRequest», RPC C→S).
    /// C→S, по событию, ReliableOrdered. Отправляет: клиент. Принимает: хост (валидирует баланс,
    /// выполняет покупку и отвечает EconomyResponse с тем же RequestId).
    /// </summary>
    public readonly struct EconomyRequestPacket
    {
        /// <summary>Id запроса (генерирует клиент; хост повторяет его в EconomyResponse).</summary>
        public readonly uint RequestId;

        /// <summary>Тип: 0=BuyFurniture, 1=BuyPc, 2=PayService.</summary>
        public readonly byte RequestType;

        /// <summary>Id предмета.</summary>
        public readonly ushort ItemId;

        /// <summary>Позиция установки.</summary>
        public readonly Vector3 TargetPos;

        /// <summary>Yaw установки.</summary>
        public readonly float Yaw;

        /// <summary>Создаёт пакет запроса экономики.</summary>
        /// <param name="requestId">Id запроса.</param>
        /// <param name="requestType">Тип запроса.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="targetPos">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        public EconomyRequestPacket(uint requestId, byte requestType, ushort itemId, Vector3 targetPos, float yaw)
        {
            RequestId = requestId;
            RequestType = requestType;
            ItemId = itemId;
            TargetPos = targetPos;
            Yaw = yaw;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.EconomyRequest);
            writer.Put(RequestId);
            writer.Put(RequestType);
            writer.Put(ItemId);
            PacketQuantize.WriteVector3(writer, TargetPos);
            PacketQuantize.WriteYaw(writer, Yaw);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static EconomyRequestPacket Deserialize(NetDataReader reader)
        {
            uint requestId = reader.GetUInt();
            byte requestType = reader.GetByte();
            ushort itemId = reader.GetUShort();
            Vector3 targetPos = PacketQuantize.ReadVector3(reader);
            float yaw = PacketQuantize.ReadYaw(reader);
            return new EconomyRequestPacket(requestId, requestType, itemId, targetPos, yaw);
        }
    }

    /// <summary>
    /// Снапшот экономики. S→C unicast, 1 раз при join, ReliableOrdered.
    /// Отправляет: хост. Принимает: подключившийся клиент.
    /// </summary>
    public readonly struct EconomySnapshotPacket
    {
        /// <summary>Баланс.</summary>
        public readonly int Balance;

        /// <summary>День.</summary>
        public readonly ushort Day;

        /// <summary>Всего заработано.</summary>
        public readonly int TotalEarned;

        /// <summary>Создаёт пакет снапшота экономики.</summary>
        /// <param name="balance">Баланс.</param>
        /// <param name="day">День.</param>
        /// <param name="totalEarned">Всего заработано.</param>
        public EconomySnapshotPacket(int balance, ushort day, int totalEarned)
        {
            Balance = balance;
            Day = day;
            TotalEarned = totalEarned;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.EconomySnapshot);
            writer.Put(Balance);
            writer.Put(Day);
            writer.Put(TotalEarned);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static EconomySnapshotPacket Deserialize(NetDataReader reader)
        {
            int balance = reader.GetInt();
            ushort day = reader.GetUShort();
            int totalEarned = reader.GetInt();
            return new EconomySnapshotPacket(balance, day, totalEarned);
        }
    }

    /// <summary>
    /// Установка мебели (авторитетно). S→C, по событию, ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct FurniturePlacePacket
    {
        /// <summary>NetId мебели.</summary>
        public readonly uint FurnitureNetId;

        /// <summary>Id предмета.</summary>
        public readonly ushort ItemId;

        /// <summary>Позиция.</summary>
        public readonly Vector3 Position;

        /// <summary>Yaw.</summary>
        public readonly float Yaw;

        /// <summary>Id игрока, установившего.</summary>
        public readonly ushort PlacedByPlayerId;

        /// <summary>NetId ПК (ushort, ключ PcStateChange); 0 = это не ПК. Заполняет хост (WorldSyncHandler).</summary>
        public readonly ushort PcNetId;

        /// <summary>
        /// Ключ шаблона: полное имя типа компонента мебели в игре (например, «Furniture»).
        /// Клиент ищет у себя объект того же класса и строит из него скрытый шаблон для клонов (без DnSpy/префабов).
        /// </summary>
        public readonly string TemplateKey;

        /// <summary>Создаёт пакет установки мебели.</summary>
        /// <param name="furnitureNetId">NetId.</param>
        /// <param name="itemId">Id предмета.</param>
        /// <param name="position">Позиция.</param>
        /// <param name="yaw">Yaw.</param>
        /// <param name="placedByPlayerId">Id игрока.</param>
        /// <param name="pcNetId">NetId ПК (0 = не ПК).</param>
        /// <param name="templateKey">Полное имя типа компонента мебели (или null).</param>
        public FurniturePlacePacket(uint furnitureNetId, ushort itemId, Vector3 position, float yaw, ushort placedByPlayerId, ushort pcNetId, string templateKey)
        {
            FurnitureNetId = furnitureNetId;
            ItemId = itemId;
            Position = position;
            Yaw = yaw;
            PlacedByPlayerId = placedByPlayerId;
            PcNetId = pcNetId;
            TemplateKey = templateKey ?? string.Empty;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.FurniturePlace);
            writer.Put(FurnitureNetId);
            writer.Put(ItemId);
            PacketQuantize.WriteVector3(writer, Position);
            PacketQuantize.WriteYaw(writer, Yaw);
            writer.Put(PlacedByPlayerId);
            writer.Put(PcNetId);
            writer.Put(TemplateKey ?? string.Empty);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static FurniturePlacePacket Deserialize(NetDataReader reader)
        {
            uint furnitureNetId = reader.GetUInt();
            ushort itemId = reader.GetUShort();
            Vector3 position = PacketQuantize.ReadVector3(reader);
            float yaw = PacketQuantize.ReadYaw(reader);
            ushort placedByPlayerId = reader.GetUShort();
            ushort pcNetId = reader.GetUShort();
            string templateKey = reader.GetString();
            return new FurniturePlacePacket(furnitureNetId, itemId, position, yaw, placedByPlayerId, pcNetId, templateKey);
        }
    }

    /// <summary>
    /// Удаление мебели. S→C, по событию, ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct FurnitureRemovePacket
    {
        /// <summary>NetId мебели.</summary>
        public readonly uint FurnitureNetId;

        /// <summary>Id игрока, удалившего.</summary>
        public readonly ushort RemovedByPlayerId;

        /// <summary>Создаёт пакет удаления мебели.</summary>
        /// <param name="furnitureNetId">NetId.</param>
        /// <param name="removedByPlayerId">Id игрока.</param>
        public FurnitureRemovePacket(uint furnitureNetId, ushort removedByPlayerId)
        {
            FurnitureNetId = furnitureNetId;
            RemovedByPlayerId = removedByPlayerId;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.FurnitureRemove);
            writer.Put(FurnitureNetId);
            writer.Put(RemovedByPlayerId);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static FurnitureRemovePacket Deserialize(NetDataReader reader)
        {
            uint furnitureNetId = reader.GetUInt();
            ushort removedByPlayerId = reader.GetUShort();
            return new FurnitureRemovePacket(furnitureNetId, removedByPlayerId);
        }
    }

    /// <summary>
    /// Состояние ПК. S→C, по событию, ReliableOrdered.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct PcStateChangePacket
    {
        /// <summary>NetId ПК.</summary>
        public readonly ushort PcNetId;

        /// <summary>Включён ли.</summary>
        public readonly bool IsOn;

        /// <summary>NetId NPC если занят (0=свободен).</summary>
        public readonly uint OccupiedByNpcId;

        /// <summary>Id игрока если занят (0=нет).</summary>
        public readonly ushort OccupiedByPlayerId;

        /// <summary>Цена сессии.</summary>
        public readonly int SessionPrice;

        /// <summary>Создаёт пакет состояния ПК.</summary>
        /// <param name="pcNetId">NetId ПК.</param>
        /// <param name="isOn">IsOn.</param>
        /// <param name="occupiedByNpcId">NetId NPC.</param>
        /// <param name="occupiedByPlayerId">Id игрока.</param>
        /// <param name="sessionPrice">Цена сессии.</param>
        public PcStateChangePacket(ushort pcNetId, bool isOn, uint occupiedByNpcId, ushort occupiedByPlayerId, int sessionPrice)
        {
            PcNetId = pcNetId;
            IsOn = isOn;
            OccupiedByNpcId = occupiedByNpcId;
            OccupiedByPlayerId = occupiedByPlayerId;
            SessionPrice = sessionPrice;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.PcStateChange);
            writer.Put(PcNetId);
            writer.Put(IsOn);
            writer.Put(OccupiedByNpcId);
            writer.Put(OccupiedByPlayerId);
            writer.Put(SessionPrice);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PcStateChangePacket Deserialize(NetDataReader reader)
        {
            ushort pcNetId = reader.GetUShort();
            bool isOn = reader.GetBool();
            uint occupiedByNpcId = reader.GetUInt();
            ushort occupiedByPlayerId = reader.GetUShort();
            int sessionPrice = reader.GetInt();
            return new PcStateChangePacket(pcNetId, isOn, occupiedByNpcId, occupiedByPlayerId, sessionPrice);
        }
    }

    /// <summary>
    /// Снапшот мира (чанк). S→C unicast, 1 раз при join чанками, ReliableOrdered.
    /// Отправляет: хост. Принимает: подключившийся клиент.
    /// Payload — непрозрачный чанк для WorldSync.
    /// </summary>
    public readonly struct WorldSnapshotPacket
    {
        /// <summary>Индекс чанка.</summary>
        public readonly byte ChunkIndex;

        /// <summary>Всего чанков.</summary>
        public readonly byte TotalChunks;

        /// <summary>День.</summary>
        public readonly ushort Day;

        /// <summary>Время суток 0–24.</summary>
        public readonly float TimeOfDay;

        /// <summary>Данные чанка.</summary>
        public readonly byte[] Payload;

        /// <summary>Создаёт пакет снапшота мира.</summary>
        /// <param name="chunkIndex">Индекс чанка.</param>
        /// <param name="totalChunks">Всего чанков.</param>
        /// <param name="day">День.</param>
        /// <param name="timeOfDay">Время суток.</param>
        /// <param name="payload">Данные чанка.</param>
        public WorldSnapshotPacket(byte chunkIndex, byte totalChunks, ushort day, float timeOfDay, byte[] payload)
        {
            ChunkIndex = chunkIndex;
            TotalChunks = totalChunks;
            Day = day;
            TimeOfDay = timeOfDay;
            Payload = payload ?? Array.Empty<byte>();
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.WorldSnapshot);
            writer.Put(ChunkIndex);
            writer.Put(TotalChunks);
            writer.Put(Day);
            writer.Put(TimeOfDay);
            writer.Put(Payload.Length);
            writer.Put(Payload, 0, Payload.Length);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static WorldSnapshotPacket Deserialize(NetDataReader reader)
        {
            byte chunkIndex = reader.GetByte();
            byte totalChunks = reader.GetByte();
            ushort day = reader.GetUShort();
            float timeOfDay = reader.GetFloat();
            int len = reader.GetInt();
            byte[] payload = new byte[Mathf.Clamp(len, 0, reader.AvailableBytes)]; // защита от мусора: не больше, чем осталось в пакете
            reader.GetBytes(payload, payload.Length);
            return new WorldSnapshotPacket(chunkIndex, totalChunks, day, timeOfDay, payload);
        }
    }

    /// <summary>
    /// Синхронизация времени. S→C, 1 Гц, UnreliableSequenced.
    /// Отправляет: хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct TimeSyncPacket
    {
        /// <summary>День.</summary>
        public readonly ushort Day;

        /// <summary>Время суток 0–24.</summary>
        public readonly float TimeOfDay;

        /// <summary>Масштаб времени.</summary>
        public readonly float TimeScale;

        /// <summary>Создаёт пакет синхронизации времени.</summary>
        /// <param name="day">День.</param>
        /// <param name="timeOfDay">Время суток.</param>
        /// <param name="timeScale">Масштаб времени.</param>
        public TimeSyncPacket(ushort day, float timeOfDay, float timeScale)
        {
            Day = day;
            TimeOfDay = timeOfDay;
            TimeScale = timeScale;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.TimeSync);
            writer.Put(Day);
            writer.Put(TimeOfDay);
            writer.Put(TimeScale);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static TimeSyncPacket Deserialize(NetDataReader reader)
        {
            ushort day = reader.GetUShort();
            float timeOfDay = reader.GetFloat();
            float timeScale = reader.GetFloat();
            return new TimeSyncPacket(day, timeOfDay, timeScale);
        }
    }

    /// <summary>
    /// Сообщение чата. C→S→C, по отправке, ReliableOrdered.
    /// Отправляет: клиент. Ретранслирует: хост. Принимают: остальные.
    /// </summary>
    public readonly struct ChatMessagePacket
    {
        /// <summary>Id отправителя.</summary>
        public readonly ushort SenderPlayerId;

        /// <summary>Имя отправителя.</summary>
        public readonly string SenderName;

        /// <summary>Текст (max 120 символов).</summary>
        public readonly string Text;

        /// <summary>Метка времени (ms).</summary>
        public readonly uint Timestamp;

        /// <summary>Создаёт пакет сообщения чата.</summary>
        /// <param name="senderPlayerId">Id отправителя.</param>
        /// <param name="senderName">Имя отправителя.</param>
        /// <param name="text">Текст.</param>
        /// <param name="timestamp">Метка времени.</param>
        public ChatMessagePacket(ushort senderPlayerId, string senderName, string text, uint timestamp)
        {
            SenderPlayerId = senderPlayerId;
            SenderName = senderName ?? string.Empty;
            Text = text ?? string.Empty;
            Timestamp = timestamp;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.ChatMessage);
            writer.Put(SenderPlayerId);
            writer.Put(SenderName);
            writer.Put(Text);
            writer.Put(Timestamp);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static ChatMessagePacket Deserialize(NetDataReader reader)
        {
            ushort senderPlayerId = reader.GetUShort();
            string senderName = reader.GetString();
            string text = reader.GetString();
            uint timestamp = reader.GetUInt();
            return new ChatMessagePacket(senderPlayerId, senderName, text, timestamp);
        }
    }

    /// <summary>
    /// Ping. Оба, 1 Гц, Unreliable.
    /// Отправляет: клиент→хост и хост→клиенты. Принимают: противоположная сторона.
    /// </summary>
    public readonly struct PingPacket
    {
        /// <summary>Id отправителя.</summary>
        public readonly ushort SenderPlayerId;

        /// <summary>Время отправки (ms).</summary>
        public readonly uint SendTime;

        /// <summary>Номер последовательности.</summary>
        public readonly ushort Sequence;

        /// <summary>Создаёт пакет ping.</summary>
        /// <param name="senderPlayerId">Id отправителя.</param>
        /// <param name="sendTime">Время отправки.</param>
        /// <param name="sequence">Sequence.</param>
        public PingPacket(ushort senderPlayerId, uint sendTime, ushort sequence)
        {
            SenderPlayerId = senderPlayerId;
            SendTime = sendTime;
            Sequence = sequence;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.Ping);
            writer.Put(SenderPlayerId);
            writer.Put(SendTime);
            writer.Put(Sequence);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PingPacket Deserialize(NetDataReader reader)
        {
            ushort senderPlayerId = reader.GetUShort();
            uint sendTime = reader.GetUInt();
            ushort sequence = reader.GetUShort();
            return new PingPacket(senderPlayerId, sendTime, sequence);
        }
    }

    /// <summary>
    /// Pong (ответ на Ping). Оба, 1 Гц, Unreliable.
    /// Отправляет: получатель Ping. Принимает: отправитель Ping.
    /// </summary>
    public readonly struct PongPacket
    {
        /// <summary>Эхо sequence.</summary>
        public readonly ushort EchoSequence;

        /// <summary>Эхо времени отправки.</summary>
        public readonly uint EchoSendTime;

        /// <summary>Время приёма.</summary>
        public readonly uint ReceiveTime;

        /// <summary>Создаёт пакет pong.</summary>
        /// <param name="echoSequence">Эхо sequence.</param>
        /// <param name="echoSendTime">Эхо времени.</param>
        /// <param name="receiveTime">Время приёма.</param>
        public PongPacket(ushort echoSequence, uint echoSendTime, uint receiveTime)
        {
            EchoSequence = echoSequence;
            EchoSendTime = echoSendTime;
            ReceiveTime = receiveTime;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.Pong);
            writer.Put(EchoSequence);
            writer.Put(EchoSendTime);
            writer.Put(ReceiveTime);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static PongPacket Deserialize(NetDataReader reader)
        {
            ushort echoSequence = reader.GetUShort();
            uint echoSendTime = reader.GetUInt();
            uint receiveTime = reader.GetUInt();
            return new PongPacket(echoSequence, echoSendTime, receiveTime);
        }
    }

    /// <summary>
    /// Отключение. Оба, по событию, ReliableOrdered.
    /// Отправляет: уходящий пир. Принимают: хост/клиенты.
    /// </summary>
    public readonly struct DisconnectPacket
    {
        /// <summary>Id игрока.</summary>
        public readonly ushort PlayerId;

        /// <summary>Причина отключения.</summary>
        public readonly string Reason;

        /// <summary>Создаёт пакет отключения.</summary>
        /// <param name="playerId">Id игрока.</param>
        /// <param name="reason">Причина.</param>
        public DisconnectPacket(ushort playerId, string reason)
        {
            PlayerId = playerId;
            Reason = reason ?? string.Empty;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.Disconnect);
            writer.Put(PlayerId);
            writer.Put(Reason);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static DisconnectPacket Deserialize(NetDataReader reader)
        {
            ushort playerId = reader.GetUShort();
            string reason = reader.GetString();
            return new DisconnectPacket(playerId, reason);
        }
    }

    /// <summary>
    /// Миграция хоста (v2, задел). S→C, редко, ReliableOrdered.
    /// Отправляет: старый хост. Принимают: все клиенты.
    /// </summary>
    public readonly struct HostMigrationPacket
    {
        /// <summary>Id нового хоста.</summary>
        public readonly ushort NewHostPlayerId;

        /// <summary>Адрес нового хоста (IP:Port).</summary>
        public readonly string NewHostAddress;

        /// <summary>Создаёт пакет миграции хоста.</summary>
        /// <param name="newHostPlayerId">Id нового хоста.</param>
        /// <param name="newHostAddress">Адрес нового хоста.</param>
        public HostMigrationPacket(ushort newHostPlayerId, string newHostAddress)
        {
            NewHostPlayerId = newHostPlayerId;
            NewHostAddress = newHostAddress ?? string.Empty;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.HostMigration);
            writer.Put(NewHostPlayerId);
            writer.Put(NewHostAddress);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static HostMigrationPacket Deserialize(NetDataReader reader)
        {
            ushort newHostPlayerId = reader.GetUShort();
            string newHostAddress = reader.GetString();
            return new HostMigrationPacket(newHostPlayerId, newHostAddress);
        }
    }

    /// <summary>
    /// Ответ хоста на EconomyRequest (подтвердил/отклонил покупку). S→C unicast, ReliableOrdered.
    /// Отправляет: хост. Принимает: клиент, пославший запрос (сверяет RequestId).
    /// </summary>
    public readonly struct EconomyResponsePacket
    {
        /// <summary>Эхо RequestId из EconomyRequestPacket.</summary>
        public readonly uint RequestId;

        /// <summary>Результат: 0=Accepted, 1=Rejected, 2=InsufficientFunds, 3=InvalidItem, 4=Unavailable (см. EconomySyncHandler).</summary>
        public readonly byte Result;

        /// <summary>Текущий канонический баланс хоста после решения.</summary>
        public readonly int Balance;

        /// <summary>Id транзакции (если Accepted), иначе 0.</summary>
        public readonly uint TransactionId;

        /// <summary>Создаёт пакет ответа на запрос экономики.</summary>
        /// <param name="requestId">Эхо RequestId.</param>
        /// <param name="result">Результат.</param>
        /// <param name="balance">Баланс.</param>
        /// <param name="transactionId">Id транзакции.</param>
        public EconomyResponsePacket(uint requestId, byte result, int balance, uint transactionId)
        {
            RequestId = requestId;
            Result = result;
            Balance = balance;
            TransactionId = transactionId;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.EconomyResponse);
            writer.Put(RequestId);
            writer.Put(Result);
            writer.Put(Balance);
            writer.Put(TransactionId);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static EconomyResponsePacket Deserialize(NetDataReader reader)
        {
            uint requestId = reader.GetUInt();
            byte result = reader.GetByte();
            int balance = reader.GetInt();
            uint transactionId = reader.GetUInt();
            return new EconomyResponsePacket(requestId, result, balance, transactionId);
        }
    }

    /// <summary>
    /// Прогресс кафе: уровень и репутация. S→C, по изменению, ReliableOrdered (Блок 7).
    /// Отправляет: хост. Принимают: все клиенты. Время суток синхронизируется отдельно (TimeSync).
    /// </summary>
    public readonly struct CafeProgressPacket
    {
        /// <summary>Уровень кафе.</summary>
        public readonly byte CafeLevel;

        /// <summary>Репутация кафе.</summary>
        public readonly int Reputation;

        /// <summary>Создаёт пакет прогресса кафе.</summary>
        /// <param name="cafeLevel">Уровень кафе.</param>
        /// <param name="reputation">Репутация.</param>
        public CafeProgressPacket(byte cafeLevel, int reputation)
        {
            CafeLevel = cafeLevel;
            Reputation = reputation;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.CafeProgress);
            writer.Put(CafeLevel);
            writer.Put(Reputation);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static CafeProgressPacket Deserialize(NetDataReader reader)
        {
            byte cafeLevel = reader.GetByte();
            int reputation = reader.GetInt();
            return new CafeProgressPacket(cafeLevel, reputation);
        }
    }

    /// <summary>
    /// Запрос мира у хоста. C→S, ReliableOrdered. Отправляет: клиент (после HandshakeResponse).
    /// Принимает: хост. Payload пуст.
    /// </summary>
    public readonly struct SaveSyncRequestPacket
    {
        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.SaveSyncRequest);
        }

        /// <summary>Десериализует payload (пустой).</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static SaveSyncRequestPacket Deserialize(NetDataReader reader)
        {
            return new SaveSyncRequestPacket();
        }
    }

    /// <summary>
    /// Хост начал передавать файл мира. S→C, ReliableOrdered.
    /// </summary>
    public readonly struct SaveSyncFileBeginPacket
    {
        /// <summary>Индекс файла в передаче (0…N-1).</summary>
        public readonly int FileIndex;

        /// <summary>Относительный путь внутри папки сохранений (через '/').</summary>
        public readonly string RelativePath;

        /// <summary>Размер файла, байт.</summary>
        public readonly int Size;

        /// <summary>Создаёт пакет начала файла.</summary>
        /// <param name="fileIndex">Индекс файла.</param>
        /// <param name="relativePath">Относительный путь.</param>
        /// <param name="size">Размер, байт.</param>
        public SaveSyncFileBeginPacket(int fileIndex, string relativePath, int size)
        {
            FileIndex = fileIndex;
            RelativePath = relativePath ?? string.Empty;
            Size = size;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.SaveSyncFileBegin);
            writer.Put(FileIndex);
            writer.Put(RelativePath);
            writer.Put(Size);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static SaveSyncFileBeginPacket Deserialize(NetDataReader reader)
        {
            int fileIndex = reader.GetInt();
            string relativePath = reader.GetString();
            int size = reader.GetInt();
            return new SaveSyncFileBeginPacket(fileIndex, relativePath, size);
        }
    }

    /// <summary>
    /// Чанк файла мира. S→C, ReliableOrdered.
    /// </summary>
    public readonly struct SaveSyncChunkPacket
    {
        /// <summary>Индекс файла (тот же, что в SaveSyncFileBegin).</summary>
        public readonly int FileIndex;

        /// <summary>Смещение чанка внутри файла, байт.</summary>
        public readonly int Offset;

        /// <summary>Данные чанка.</summary>
        public readonly byte[] Data;

        /// <summary>Создаёт пакет чанка.</summary>
        /// <param name="fileIndex">Индекс файла.</param>
        /// <param name="offset">Смещение в файле.</param>
        /// <param name="data">Данные.</param>
        public SaveSyncChunkPacket(int fileIndex, int offset, byte[] data)
        {
            FileIndex = fileIndex;
            Offset = offset;
            Data = data ?? Array.Empty<byte>();
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.SaveSyncChunk);
            writer.Put(FileIndex);
            writer.Put(Offset);
            writer.Put(Data.Length);
            writer.Put(Data, 0, Data.Length);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static SaveSyncChunkPacket Deserialize(NetDataReader reader)
        {
            int fileIndex = reader.GetInt();
            int offset = reader.GetInt();
            int length = reader.GetInt();
            byte[] data = new byte[Mathf.Clamp(length, 0, reader.AvailableBytes)]; // защита от мусора
            reader.GetBytes(data, data.Length);
            return new SaveSyncChunkPacket(fileIndex, offset, data);
        }
    }

    /// <summary>
    /// Передача мира завершена. S→C, ReliableOrdered.
    /// </summary>
    public readonly struct SaveSyncDonePacket
    {
        /// <summary>Сколько файлов передано.</summary>
        public readonly int TotalFiles;

        /// <summary>Сколько байт передано.</summary>
        public readonly long TotalBytes;

        /// <summary>Создаёт пакет завершения.</summary>
        /// <param name="totalFiles">Всего файлов.</param>
        /// <param name="totalBytes">Всего байт.</param>
        public SaveSyncDonePacket(int totalFiles, long totalBytes)
        {
            TotalFiles = totalFiles;
            TotalBytes = totalBytes;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.SaveSyncDone);
            writer.Put(TotalFiles);
            writer.Put(TotalBytes);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static SaveSyncDonePacket Deserialize(NetDataReader reader)
        {
            int totalFiles = reader.GetInt();
            long totalBytes = reader.GetLong();
            return new SaveSyncDonePacket(totalFiles, totalBytes);
        }
    }

    /// <summary>
    /// Передать мир не удалось. S→C, ReliableOrdered.
    /// </summary>
    public readonly struct SaveSyncErrorPacket
    {
        /// <summary>Текст причины.</summary>
        public readonly string Message;

        /// <summary>Создаёт пакет ошибки.</summary>
        /// <param name="message">Текст причины.</param>
        public SaveSyncErrorPacket(string message)
        {
            Message = message ?? string.Empty;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.SaveSyncError);
            writer.Put(Message);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static SaveSyncErrorPacket Deserialize(NetDataReader reader)
        {
            return new SaveSyncErrorPacket(reader.GetString());
        }
    }

    /// <summary>
    /// Запрос свежего снимка мира и экономики. C→S, ReliableOrdered. Хост отвечает тем же набором, что новому клиенту
    /// (EconomySnapshot + WorldSnapshot). Причина — только для логов хоста.
    /// </summary>
    public readonly struct WorldRefreshRequestPacket
    {
        /// <summary>У клиента только что загрузился мир (был в главном меню → нажал «Продолжить»/«Загрузить»).</summary>
        public const byte ReasonWorldLoaded = 1;

        /// <summary>Периодический запрос: снимок устарел/потерян — восстановить мир (самовосстановление).</summary>
        public const byte ReasonPeriodic = 2;

        /// <summary>Причина запроса (см. Reason*).</summary>
        public readonly byte Reason;

        /// <summary>Создаёт пакет запроса снимка.</summary>
        /// <param name="reason">Причина (Reason*).</param>
        public WorldRefreshRequestPacket(byte reason)
        {
            Reason = reason;
        }

        /// <summary>Сериализует пакет.</summary>
        /// <param name="writer">Writer.</param>
        public void Serialize(NetDataWriter writer)
        {
            writer.Put((byte)PacketType.WorldRefreshRequest);
            writer.Put(Reason);
        }

        /// <summary>Десериализует payload.</summary>
        /// <param name="reader">Reader.</param>
        /// <returns>Пакет.</returns>
        public static WorldRefreshRequestPacket Deserialize(NetDataReader reader)
        {
            return new WorldRefreshRequestPacket(reader.AvailableBytes >= 1 ? reader.GetByte() : (byte)0);
        }
    }

}
