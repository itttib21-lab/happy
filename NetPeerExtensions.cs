using LiteNetLib;
using LiteNetLib.Utils;

namespace InternetCafeMP
{
    /// <summary>
    /// Хелперы-расширения для LiteNetLib NetPeer (безопасные проверки, форматирование).
    /// </summary>
    public static class NetPeerExtensions
    {
        /// <summary>
        /// Проверяет, что пир не null и находится в состоянии Connected.
        /// </summary>
        /// <param name="peer">Пир для проверки.</param>
        /// <returns>true если пир подключён, иначе false.</returns>
        public static bool IsConnected(this NetPeer peer)
        {
            return peer != null && peer.ConnectionState == NetPeer.ConnectionState.Connected; // enum вложен в NetPeer
        }

        /// <summary>
        /// Возвращает Id пира или -1 если пир null.
        /// </summary>
        /// <param name="peer">Пир.</param>
        /// <returns>Id пира или -1.</returns>
        public static int GetPeerId(this NetPeer peer)
        {
            return peer != null ? peer.Id : -1;
        }

        /// <summary>
        /// Возвращает строковое представление адреса пира для логов (NetPeer наследуется от IPEndPoint, ToString() даёт «IP:Port»).
        /// </summary>
        /// <param name="peer">Пир.</param>
        /// <returns>Строка вида IP:Port или "null".</returns>
        public static string GetEndPointString(this NetPeer peer)
        {
            return peer != null ? peer.ToString() : "null";
        }

        /// <summary>
        /// Безопасная отправка пакета: проверяет подключение перед Send.
        /// </summary>
        /// <param name="peer">Пир-получатель.</param>
        /// <param name="writer">Заполненный writer с пакетом.</param>
        /// <param name="method">Метод доставки LiteNetLib.</param>
        /// <returns>true если пакет отправлен, иначе false.</returns>
        public static bool TrySend(this NetPeer peer, NetDataWriter writer, DeliveryMethod method)
        {
            if (!peer.IsConnected() || writer == null)
            {
                return false;
            }

            peer.Send(writer, method); // NetPeer.Send возвращает void
            return true;
        }
    }
}
