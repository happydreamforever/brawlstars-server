using System.Collections.Generic;

namespace BrawlServer.Chat
{
    public sealed class ChatOptions
    {
        public int HistorySize { get; set; } = 100;
        public int HistoryOnJoin { get; set; } = 50;
        public int MaxMessageLength { get; set; } = 500;
        public int RateLimitMessages { get; set; } = 5;
        public int RateLimitWindowSeconds { get; set; } = 10;
    }

    /// <summary>Inbound client frame. "join" carries the player profile the shipped
    /// socket URL could not provide; "message" is a chat line.</summary>
    public sealed class ClientEnvelope
    {
        public string Type { get; set; }
        public string Text { get; set; }
        public string PlayerName { get; set; }
        public string Lang { get; set; }
        public int AvatarId { get; set; }
        public int AvatarBrawler { get; set; }
        public int Cups { get; set; }
    }

    /// <summary>Shipped chat line format recovered from Game.Chat.ServerChatMessage
    /// (client deserializes this exact flat shape with JsonUtility).</summary>
    public sealed class ServerChatMessage
    {
        public string Id { get; set; } = System.Guid.NewGuid().ToString("N");
        public string PlayerId { get; set; }
        public string PlayerName { get; set; }
        public string Lang { get; set; } = "en";
        public int AvatarId { get; set; }
        public int AvatarBrawler { get; set; }
        public int Cups { get; set; }
        public string Text { get; set; }
        public long Ts { get; set; }

        public bool IsSystem => PlayerId == "system";
    }

    /// <summary>Presence envelope: {"type":"online","count":N}</summary>
    public sealed class OnlineEnvelope
    {
        public string Type { get; set; } = "online";
        public int Count { get; set; }
    }

    /// <summary>History envelope: {"type":"history","messages":[...]}</summary>
    public sealed class HistoryEnvelope
    {
        public string Type { get; set; } = "history";
        public List<ServerChatMessage> Messages { get; set; } = new List<ServerChatMessage>();
    }
}
