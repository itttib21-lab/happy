using System;
using System.Collections.Generic;
using BepInEx.Logging;
using LiteNetLib;
using LiteNetLib.Utils;

namespace InternetCafeMP
{
    /// <summary>
    /// Маршрутизатор пакетов: читает PacketType и вызывает соответствующий handler.
    /// Никакой логики синхронизации — только десериализация и проброс в SyncHandler.
    /// </summary>
    public sealed class PacketRouter
    {
        /// <summary>
        /// Словарь обработчиков по типу пакета.
        /// </summary>
        private readonly Dictionary<PacketType, Action<NetPeer, NetDataReader>> _handlers;

        /// <summary>
        /// Логгер BepInEx.
        /// </summary>
        private readonly ManualLogSource _logger;

        /// <summary>
        /// Создаёт роутер и регистрирует handlers.
        /// </summary>
        /// <param name="logger">Логгер BepInEx.</param>
        /// <exception cref="ArgumentNullException">Если logger равен null.</exception>
        public PacketRouter(ManualLogSource logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            _handlers = new Dictionary<PacketType, Action<NetPeer, NetDataReader>>
            {
                [PacketType.HandshakeRequest] = HandleHandshakeRequest,
                [PacketType.HandshakeResponse] = HandleHandshakeResponse,
                [PacketType.PlayerSpawn] = HandlePlayerSpawn,
                [PacketType.PlayerDespawn] = HandlePlayerDespawn,
                [PacketType.PlayerTransform] = HandlePlayerTransform,
                [PacketType.PlayerAnimation] = HandlePlayerAnimation,
                [PacketType.PlayerState] = HandlePlayerState,
                [PacketType.NpcSpawn] = HandleNpcSpawn,
                [PacketType.NpcTransform] = HandleNpcTransform,
                [PacketType.NpcStateChange] = HandleNpcStateChange,
                [PacketType.NpcDespawn] = HandleNpcDespawn,
                [PacketType.EconomyChange] = HandleEconomyChange,
                [PacketType.EconomyRequest] = HandleEconomyRequest,
                [PacketType.EconomySnapshot] = HandleEconomySnapshot,
                [PacketType.FurniturePlace] = HandleFurniturePlace,
                [PacketType.FurnitureRemove] = HandleFurnitureRemove,
                [PacketType.PcStateChange] = HandlePcStateChange,
                [PacketType.WorldSnapshot] = HandleWorldSnapshot,
                [PacketType.TimeSync] = HandleTimeSync,
                [PacketType.ChatMessage] = HandleChatMessage,
                [PacketType.Ping] = HandlePing,
                [PacketType.Pong] = HandlePong,
                [PacketType.Disconnect] = HandleDisconnect,
                [PacketType.HostMigration] = HandleHostMigration,
                [PacketType.EconomyResponse] = HandleEconomyResponse,
                [PacketType.CafeProgress] = HandleCafeProgress,
                [PacketType.SaveSyncRequest] = HandleSaveSyncRequest,
                [PacketType.SaveSyncFileBegin] = HandleSaveSyncFileBegin,
                [PacketType.SaveSyncChunk] = HandleSaveSyncChunk,
                [PacketType.SaveSyncDone] = HandleSaveSyncDone,
                [PacketType.SaveSyncError] = HandleSaveSyncError,
                [PacketType.WorldRefreshRequest] = HandleWorldRefreshRequest
            };
        }

        /// <summary>
        /// Маршрутизирует входящий пакет по первому байту (PacketType).
        /// Обёрнуто в try-catch, чтобы битый пакет не убил сессию.
        /// </summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Читатель пакета (позиция на PacketType).</param>
        public void Route(NetPeer sender, NetDataReader reader)
        {
            try
            {
                if (sender == null || reader == null)
                {
                    _logger.LogWarning("[PacketRouter] Route: sender или reader null.");
                    return;
                }

                if (reader.AvailableBytes < 1)
                {
                    _logger.LogWarning($"[PacketRouter] Пустой пакет от {sender.GetEndPointString()}.");
                    return;
                }

                PacketType type = (PacketType)reader.GetByte();

                if (_handlers.TryGetValue(type, out Action<NetPeer, NetDataReader> handler))
                {
                    handler(sender, reader);
                }
                else
                {
                    _logger.LogWarning($"[PacketRouter] Неизвестный PacketType={(byte)type} от {sender.GetEndPointString()}.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"[PacketRouter] Ошибка обработки пакета: {ex}");
            }
        }

        /// <summary>Handler HandshakeRequest: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleHandshakeRequest(NetPeer sender, NetDataReader reader)
        {
            HandshakeRequestPacket packet = HandshakeRequestPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] HandshakeRequest от {sender.GetEndPointString()} name={packet.PlayerName}.");
            PlayerSyncHandler.OnHandshakeRequest(sender, packet);
        }

        /// <summary>Handler HandshakeResponse: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleHandshakeResponse(NetPeer sender, NetDataReader reader)
        {
            HandshakeResponsePacket packet = HandshakeResponsePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] HandshakeResponse result={packet.Result}.");
            PlayerSyncHandler.OnHandshakeResponse(sender, packet);
        }

        /// <summary>Handler PlayerSpawn: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePlayerSpawn(NetPeer sender, NetDataReader reader)
        {
            PlayerSpawnPacket packet = PlayerSpawnPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] PlayerSpawn id={packet.PlayerId} name={packet.PlayerName}.");
            PlayerSyncHandler.OnSpawn(sender, packet);
        }

        /// <summary>Handler PlayerDespawn: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePlayerDespawn(NetPeer sender, NetDataReader reader)
        {
            PlayerDespawnPacket packet = PlayerDespawnPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] PlayerDespawn id={packet.PlayerId}.");
            PlayerSyncHandler.OnDespawn(sender, packet);
        }

        /// <summary>Handler PlayerTransform: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePlayerTransform(NetPeer sender, NetDataReader reader)
        {
            PlayerTransformPacket packet = PlayerTransformPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] PlayerTransform id={packet.PlayerId} tick={packet.Tick}.");
            PlayerSyncHandler.OnTransform(sender, packet);
        }

        /// <summary>Handler PlayerAnimation: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePlayerAnimation(NetPeer sender, NetDataReader reader)
        {
            PlayerAnimationPacket packet = PlayerAnimationPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] PlayerAnimation id={packet.PlayerId} state={packet.AnimState}.");
            PlayerSyncHandler.OnAnimation(sender, packet);
        }

        /// <summary>Handler PlayerState: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePlayerState(NetPeer sender, NetDataReader reader)
        {
            PlayerStatePacket packet = PlayerStatePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] PlayerState id={packet.PlayerId} action={packet.ActionType}.");
            PlayerSyncHandler.OnState(sender, packet);
        }

        /// <summary>Handler NpcSpawn: десериализация + проброс в NpcSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleNpcSpawn(NetPeer sender, NetDataReader reader)
        {
            NpcSpawnPacket packet = NpcSpawnPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] NpcSpawn netId={packet.NpcNetId}.");
            NpcSyncHandler.OnSpawn(sender, packet);
        }

        /// <summary>Handler NpcTransform: десериализация + проброс в NpcSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleNpcTransform(NetPeer sender, NetDataReader reader)
        {
            NpcTransformPacket packet = NpcTransformPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] NpcTransform netId={packet.NpcNetId} tick={packet.Tick}.");
            NpcSyncHandler.OnTransform(sender, packet);
        }

        /// <summary>Handler NpcStateChange: десериализация + проброс в NpcSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleNpcStateChange(NetPeer sender, NetDataReader reader)
        {
            NpcStateChangePacket packet = NpcStateChangePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] NpcStateChange netId={packet.NpcNetId} state={packet.NewState}.");
            NpcSyncHandler.OnStateChange(sender, packet);
        }

        /// <summary>Handler NpcDespawn: десериализация + проброс в NpcSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleNpcDespawn(NetPeer sender, NetDataReader reader)
        {
            NpcDespawnPacket packet = NpcDespawnPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] NpcDespawn netId={packet.NpcNetId}.");
            NpcSyncHandler.OnDespawn(sender, packet);
        }

        /// <summary>Handler EconomyChange: десериализация + проброс в EconomySyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleEconomyChange(NetPeer sender, NetDataReader reader)
        {
            EconomyChangePacket packet = EconomyChangePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] EconomyChange balance={packet.NewBalance} delta={packet.Delta}.");
            EconomySyncHandler.OnChange(sender, packet);
        }

        /// <summary>Handler EconomyRequest: десериализация + проброс в EconomySyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleEconomyRequest(NetPeer sender, NetDataReader reader)
        {
            EconomyRequestPacket packet = EconomyRequestPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] EconomyRequest request={packet.RequestId} type={packet.RequestType} item={packet.ItemId}.");
            EconomySyncHandler.OnRequest(sender, packet);
        }

        /// <summary>Handler EconomySnapshot: десериализация + проброс в EconomySyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleEconomySnapshot(NetPeer sender, NetDataReader reader)
        {
            EconomySnapshotPacket packet = EconomySnapshotPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] EconomySnapshot balance={packet.Balance}.");
            EconomySyncHandler.OnSnapshot(sender, packet);
        }

        /// <summary>Handler FurniturePlace: десериализация + проброс в WorldSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleFurniturePlace(NetPeer sender, NetDataReader reader)
        {
            FurniturePlacePacket packet = FurniturePlacePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] FurniturePlace netId={packet.FurnitureNetId}.");
            WorldSyncHandler.OnFurniturePlace(sender, packet);
        }

        /// <summary>Handler FurnitureRemove: десериализация + проброс в WorldSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleFurnitureRemove(NetPeer sender, NetDataReader reader)
        {
            FurnitureRemovePacket packet = FurnitureRemovePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] FurnitureRemove netId={packet.FurnitureNetId}.");
            WorldSyncHandler.OnFurnitureRemove(sender, packet);
        }

        /// <summary>Handler PcStateChange: десериализация + проброс в WorldSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePcStateChange(NetPeer sender, NetDataReader reader)
        {
            PcStateChangePacket packet = PcStateChangePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] PcStateChange pc={packet.PcNetId} on={packet.IsOn}.");
            WorldSyncHandler.OnPcStateChange(sender, packet);
        }

        /// <summary>Handler WorldSnapshot: десериализация + проброс в WorldSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleWorldSnapshot(NetPeer sender, NetDataReader reader)
        {
            WorldSnapshotPacket packet = WorldSnapshotPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] WorldSnapshot chunk={packet.ChunkIndex}/{packet.TotalChunks}.");
            WorldSyncHandler.OnSnapshot(sender, packet);
        }

        /// <summary>Handler TimeSync: десериализация + проброс в WorldSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleTimeSync(NetPeer sender, NetDataReader reader)
        {
            TimeSyncPacket packet = TimeSyncPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] TimeSync day={packet.Day} time={packet.TimeOfDay}.");
            WorldSyncHandler.OnTimeSync(sender, packet);
        }

        /// <summary>Handler ChatMessage: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleChatMessage(NetPeer sender, NetDataReader reader)
        {
            ChatMessagePacket packet = ChatMessagePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] ChatMessage from={packet.SenderName}.");
            PlayerSyncHandler.OnChatMessage(sender, packet);
        }

        /// <summary>Handler Ping: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePing(NetPeer sender, NetDataReader reader)
        {
            PingPacket packet = PingPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] Ping seq={packet.Sequence}.");
            PlayerSyncHandler.OnPing(sender, packet);
        }

        /// <summary>Handler Pong: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandlePong(NetPeer sender, NetDataReader reader)
        {
            PongPacket packet = PongPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] Pong seq={packet.EchoSequence}.");
            PlayerSyncHandler.OnPong(sender, packet);
        }

        /// <summary>Handler Disconnect: десериализация + проброс в PlayerSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleDisconnect(NetPeer sender, NetDataReader reader)
        {
            DisconnectPacket packet = DisconnectPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] Disconnect id={packet.PlayerId} reason={packet.Reason}.");
            PlayerSyncHandler.OnDisconnect(sender, packet);
        }

        /// <summary>Handler EconomyResponse (ответ хоста на запрос покупки): десериализация + проброс в EconomySyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleEconomyResponse(NetPeer sender, NetDataReader reader)
        {
            EconomyResponsePacket packet = EconomyResponsePacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] EconomyResponse request={packet.RequestId} result={packet.Result} balance={packet.Balance}.");
            EconomySyncHandler.OnResponse(sender, packet);
        }

        /// <summary>Handler CafeProgress (уровень/репутация кафе): десериализация + проброс в WorldSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleCafeProgress(NetPeer sender, NetDataReader reader)
        {
            CafeProgressPacket packet = CafeProgressPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] CafeProgress level={packet.CafeLevel} reputation={packet.Reputation}.");
            WorldSyncHandler.OnCafeProgress(sender, packet);
        }

        /// <summary>Handler HostMigration: десериализация + проброс в WorldSyncHandler.</summary>
        /// <param name="sender">Пир-отправитель.</param>
        /// <param name="reader">Reader.</param>
        private void HandleHostMigration(NetPeer sender, NetDataReader reader)
        {
            HostMigrationPacket packet = HostMigrationPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] HostMigration newHost={packet.NewHostPlayerId}.");
            WorldSyncHandler.OnHostMigration(sender, packet);
        }

        /// <summary>Handler SaveSyncRequest: клиент просит мир (сохранения) хоста.</summary>
        private void HandleSaveSyncRequest(NetPeer sender, NetDataReader reader)
        {
            SaveSyncRequestPacket.Deserialize(reader);
            if (ModLog.DebugEnabled) _logger.LogDebug($"[PacketRouter] SaveSyncRequest from={sender.GetEndPointString()}.");
            SaveSyncHandler.HandleRequest(sender);
        }

        /// <summary>Handler SaveSyncFileBegin: хост начал передавать файл мира.</summary>
        private void HandleSaveSyncFileBegin(NetPeer sender, NetDataReader reader)
        {
            SaveSyncHandler.HandleFileBegin(sender, SaveSyncFileBeginPacket.Deserialize(reader));
        }

        /// <summary>Handler SaveSyncChunk: очередной чанк файла мира.</summary>
        private void HandleSaveSyncChunk(NetPeer sender, NetDataReader reader)
        {
            SaveSyncHandler.HandleChunk(sender, SaveSyncChunkPacket.Deserialize(reader));
        }

        /// <summary>Handler SaveSyncDone: мир передан целиком.</summary>
        private void HandleSaveSyncDone(NetPeer sender, NetDataReader reader)
        {
            SaveSyncHandler.HandleDone(sender, SaveSyncDonePacket.Deserialize(reader));
        }

        /// <summary>Handler SaveSyncError: хост не смог передать мир.</summary>
        private void HandleSaveSyncError(NetPeer sender, NetDataReader reader)
        {
            SaveSyncHandler.HandleError(sender, SaveSyncErrorPacket.Deserialize(reader));
        }

        /// <summary>Handler WorldRefreshRequest: клиент просит свежий снимок мира и экономики.</summary>
        private void HandleWorldRefreshRequest(NetPeer sender, NetDataReader reader)
        {
            WorldRefreshRequestPacket packet = WorldRefreshRequestPacket.Deserialize(reader);
            PlayerSyncHandler.OnWorldRefreshRequest(sender, packet);
        }
    }
}
