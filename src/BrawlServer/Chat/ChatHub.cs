using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BrawlServer.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BrawlServer.Chat
{
    public sealed class ChatHub
    {
        private sealed class Connection
        {
            public WebSocket Socket;
            public string PlayerId;
            public string PlayerName = "Player";
            public string Lang = "en";
            public int AvatarId;
            public int AvatarBrawler;
            public int Cups;
            public bool Joined;
            public DateTime ConnectedAt = DateTime.UtcNow;
            public Queue<DateTime> RecentSends = new Queue<DateTime>();
        }

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private readonly JsonStore _store;
        private readonly ChatOptions _options;
        private readonly ILogger<ChatHub> _logger;
        private readonly ConcurrentDictionary<int, Connection> _connections = new ConcurrentDictionary<int, Connection>();
        private readonly object _historyLock = new object();
        private readonly List<ServerChatMessage> _history = new List<ServerChatMessage>();
        private readonly HashSet<string> _bannedWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _nextId;
        private long _totalConnections;
        private long _totalMessages;
        private readonly Timer _historyFlush;

        public ChatHub(JsonStore store, ChatOptions options, ILogger<ChatHub> logger)
        {
            _store = store;
            _options = options;
            _logger = logger;

            foreach (var line in store.LoadLines("banned_words.txt", new[] { "дурак", "stupid", "idiot" }))
            {
                var word = line.Trim();
                if (word.Length > 0) _bannedWords.Add(word);
            }

            var persisted = store.Load<ChatHistoryFile>("chat_history.json", () => new ChatHistoryFile());
            lock (_historyLock)
            {
                _history.AddRange(persisted.Messages ?? new List<ServerChatMessage>());
                if (_history.Count > options.HistorySize)
                    _history.RemoveRange(0, _history.Count - options.HistorySize);
            }

            _historyFlush = new Timer(_ => FlushHistory(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        }

        public async Task AcceptAsync(HttpContext context)
        {
            string playerId = context.Request.Query["playerId"].ToString();
            if (string.IsNullOrWhiteSpace(playerId)) playerId = "anon-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            var socket = await context.WebSockets.AcceptWebSocketAsync();
            var connection = new Connection { Socket = socket, PlayerId = playerId };
            int key = Interlocked.Increment(ref _nextId);
            _connections[key] = connection;
            Interlocked.Increment(ref _totalConnections);
            _logger.LogInformation("Chat connect #{Key} player {PlayerId}; online={Online}", key, playerId, _connections.Count);

            try
            {
                await BroadcastOnlineCount();
                await ReceiveLoopAsync(key, connection);
            }
            catch (Exception e)
            {
                _logger.LogInformation("Chat #{Key} ended: {Message}", key, e.Message);
            }
            finally
            {
                _connections.TryRemove(key, out _);
            }

            if (connection.Joined)
                await BroadcastSystemMessage(connection.PlayerName + " left the chat");
            await BroadcastOnlineCount();
            _logger.LogInformation("Chat disconnect #{Key} player {PlayerId}; online={Online}", key, playerId, _connections.Count);
        }

        private async Task ReceiveLoopAsync(int key, Connection connection)
        {
            var buffer = new byte[32 * 1024];
            while (connection.Socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    result = await connection.Socket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text) continue;
                if (message.Length > 64 * 1024) continue;

                string text = Encoding.UTF8.GetString(message.ToArray());
                ClientEnvelope envelope;
                try { envelope = JsonSerializer.Deserialize<ClientEnvelope>(text, JsonOptions); }
                catch { continue; }
                if (envelope == null || string.IsNullOrEmpty(envelope.Type)) continue;

                if (string.Equals(envelope.Type, "join", StringComparison.OrdinalIgnoreCase))
                    await HandleJoin(connection, envelope);
                else if (string.Equals(envelope.Type, "message", StringComparison.OrdinalIgnoreCase))
                    await HandleMessage(connection, envelope);
            }
        }

        private async Task HandleJoin(Connection connection, ClientEnvelope envelope)
        {
            if (!string.IsNullOrWhiteSpace(envelope.PlayerName)) connection.PlayerName = ClampName(envelope.PlayerName);
            connection.Cups = Math.Max(0, envelope.Cups);
            connection.AvatarId = Math.Max(0, envelope.AvatarId);
            connection.AvatarBrawler = Math.Max(0, envelope.AvatarBrawler);
            if (!string.IsNullOrWhiteSpace(envelope.Lang)) connection.Lang = envelope.Lang.Substring(0, Math.Min(8, envelope.Lang.Length));
            connection.Joined = true;

            await SendAsync(connection, JsonSerializer.Serialize(new HistoryEnvelope
            {
                Messages = RecentHistory(_options.HistoryOnJoin),
            }, JsonOptions));

            await BroadcastSystemMessage(connection.PlayerName + " joined the chat");
            _logger.LogInformation("Chat join: {PlayerId} as {PlayerName} (cups={Cups})", connection.PlayerId, connection.PlayerName, connection.Cups);
        }

        private async Task HandleMessage(Connection connection, ClientEnvelope envelope)
        {
            if (!connection.Joined) return;

            string text = (envelope.Text ?? string.Empty).Trim();
            if (text.Length == 0) return;
            if (text.Length > _options.MaxMessageLength) text = text.Substring(0, _options.MaxMessageLength);
            text = FilterBannedWords(text);

            if (!AllowByRate(connection))
            {
                await SendSystemTo(connection, "You are sending messages too quickly.");
                return;
            }

            var chatMessage = new ServerChatMessage
            {
                PlayerId = connection.PlayerId,
                PlayerName = connection.PlayerName,
                Lang = connection.Lang,
                AvatarId = connection.AvatarId,
                AvatarBrawler = connection.AvatarBrawler,
                Cups = connection.Cups,
                Text = text,
                Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            AppendHistory(chatMessage);
            Interlocked.Increment(ref _totalMessages);
            await Broadcast(chatMessage);
        }

        private bool AllowByRate(Connection connection)
        {
            lock (connection.RecentSends)
            {
                var now = DateTime.UtcNow;
                while (connection.RecentSends.Count > 0 && (now - connection.RecentSends.Peek()).TotalSeconds > _options.RateLimitWindowSeconds)
                    connection.RecentSends.Dequeue();
                if (connection.RecentSends.Count >= _options.RateLimitMessages) return false;
                connection.RecentSends.Enqueue(now);
                return true;
            }
        }

        private void AppendHistory(ServerChatMessage message)
        {
            lock (_historyLock)
            {
                _history.Add(message);
                if (_history.Count > _options.HistorySize)
                    _history.RemoveRange(0, _history.Count - _options.HistorySize);
            }
        }

        private List<ServerChatMessage> RecentHistory(int count)
        {
            lock (_historyLock)
            {
                var snapshot = new List<ServerChatMessage>(_history);
                return snapshot.Count <= count ? snapshot : snapshot.GetRange(snapshot.Count - count, count);
            }
        }

        private void FlushHistory()
        {
            lock (_historyLock)
            {
                _store.Save("chat_history.json", new ChatHistoryFile { Messages = new List<ServerChatMessage>(_history) });
            }
        }

        private string ClampName(string name)
        {
            name = name.Trim();
            return name.Length <= 24 ? name : name.Substring(0, 24);
        }

        private string FilterBannedWords(string text)
        {
            if (_bannedWords.Count == 0) return text;
            foreach (var word in _bannedWords)
            {
                if (word.Length == 0) continue;
                int idx = 0;
                while ((idx = text.IndexOf(word, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    text = text.Substring(0, idx) + new string('*', word.Length) + text.Substring(idx + word.Length);
                    idx += word.Length;
                }
            }
            return text;
        }

        private Task Broadcast(ServerChatMessage message) => BroadcastFrame(JsonSerializer.Serialize(message, JsonOptions));

        private async Task BroadcastFrame(string json)
        {
            foreach (var connection in _connections.Values)
                await SendAsync(connection, json);
        }

        private Task BroadcastSystemMessage(string text) =>
            Broadcast(new ServerChatMessage
            {
                PlayerId = "system",
                PlayerName = "System",
                Text = text,
                Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            });

        private Task SendSystemTo(Connection connection, string text) =>
            SendAsync(connection, JsonSerializer.Serialize(new ServerChatMessage
            {
                PlayerId = "system",
                PlayerName = "System",
                Text = text,
                Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            }, JsonOptions));

        private Task BroadcastOnlineCount() =>
            BroadcastFrame(JsonSerializer.Serialize(new OnlineEnvelope { Count = _connections.Count }, JsonOptions));

        private static async Task SendAsync(Connection connection, string json)
        {
            if (connection.Socket.State != WebSocketState.Open) return;
            try
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await connection.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token);
            }
            catch (Exception)
            {
                // Socket died mid-broadcast; its receive loop will clean up.
            }
        }

        public string StatsJson()
        {
            return JsonSerializer.Serialize(new
            {
                online = _connections.Count,
                totalConnections = Interlocked.Read(ref _totalConnections),
                totalMessages = Interlocked.Read(ref _totalMessages),
                historySize = _history.Count,
                bannedWords = _bannedWords.Count,
            }, JsonOptions);
        }

        private sealed class ChatHistoryFile
        {
            public List<ServerChatMessage> Messages { get; set; }
        }
    }
}
