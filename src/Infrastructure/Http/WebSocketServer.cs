using System.Collections.Concurrent;
using System.Text;
using System.Threading;
using WebSocketSharp;
using WebSocketSharp.Server;
using ThisDLL.Infrastructure.Handlers;
using AppLogger = ThisDLL.Core.Services.Logger;
using WsErrorEventArgs = WebSocketSharp.ErrorEventArgs;

namespace ThisDLL.Infrastructure.Http
{
    public class DetectionWebSocketService : WebSocketBehavior
    {
        #region Constants

        private const int BroadcastIntervalMs = 1000;
        private const int HeartbeatIntervalMs = 30000;
        private const int MaxClients = 100;
        private const int MaxMessageSize = 1024 * 1024;
        private const string PingMessage = "ping";
        private const string PongMessage = "pong";

        #endregion

        #region Static Fields

        private static readonly ConcurrentDictionary<string, DetectionWebSocketService> Clients = new();
        private static Timer _broadcastTimer;
        private static Timer _heartbeatTimer;
        private static ICameraHandler _cameraHandler;
        private static AppLogger _logger;
        private static long _totalMessagesSent;
        private static long _totalErrors;
        private static DateTime _startTime;
        private static readonly object _statsLock = new object();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
        };

        private static readonly byte[] PingBytes = Encoding.UTF8.GetBytes(PingMessage);
        private static readonly byte[] PongBytes = Encoding.UTF8.GetBytes(PongMessage);

        #endregion

        #region Static Methods

        public static void Initialize(ICameraHandler cameraHandler, AppLogger logger)
        {
            _cameraHandler = cameraHandler ?? throw new ArgumentNullException(nameof(cameraHandler));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _startTime = DateTime.Now;

            _broadcastTimer = new Timer(BroadcastDetectionResults, null,
                BroadcastIntervalMs, BroadcastIntervalMs);

            _heartbeatTimer = new Timer(SendHeartbeat, null,
                HeartbeatIntervalMs, HeartbeatIntervalMs);
        }

        public static void Stop()
        {
            _broadcastTimer?.Dispose();
            _broadcastTimer = null;

            _heartbeatTimer?.Dispose();
            _heartbeatTimer = null;

            CloseAllClients();
        }

        public static WebSocketStatistics GetStatistics()
        {
            lock (_statsLock)
            {
                return new WebSocketStatistics
                {
                    StartTime = _startTime,
                    Uptime = DateTime.Now - _startTime,
                    ConnectedClients = Clients.Count,
                    TotalMessagesSent = Interlocked.Read(ref _totalMessagesSent),
                    TotalErrors = Interlocked.Read(ref _totalErrors)
                };
            }
        }

        public static int GetClientCount() => Clients.Count;

        private static void CloseAllClients()
        {
            foreach (var kvp in Clients)
            {
                SafeCloseClient(kvp.Value);
            }
            Clients.Clear();
        }

        private static void SafeCloseClient(DetectionWebSocketService client)
        {
            try
            {
                client.Context.WebSocket?.Close();
            }
            catch { }
        }

        private static void BroadcastDetectionResults(object state)
        {
            if (_cameraHandler == null) return;
            
            if (Clients.IsEmpty) return;

            try
            {
                var allResults = _cameraHandler.GetAllDetectionResults();
                var message = CreateDetectionMessage(allResults);
                var messageBytes = Encoding.UTF8.GetBytes(message);

                BroadcastToClients(messageBytes);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _totalErrors);
                _logger?.Error("[WebSocket] Broadcast error", ex);
            }
        }

        private static string CreateDetectionMessage(Dictionary<string, DetectionResult> results)
        {
            return JsonSerializer.Serialize(new
            {
                type = "detection",
                timestamp = DateTime.Now,
                data = results
            }, JsonOptions);
        }

        private static void BroadcastToClients(byte[] message)
        {
            var clientsToRemove = new List<string>();
            var sentCount = 0;

            foreach (var kvp in Clients)
            {
                try
                {
                    var socket = kvp.Value.Context.WebSocket;
                    if (socket?.ReadyState == WebSocketState.Open)
                    {
                        socket.Send(message);
                        sentCount++;
                    }
                    else
                    {
                        clientsToRemove.Add(kvp.Key);
                    }
                }
                catch
                {
                    clientsToRemove.Add(kvp.Key);
                }
            }

            Interlocked.Add(ref _totalMessagesSent, sentCount);

            foreach (var id in clientsToRemove)
            {
                Clients.TryRemove(id, out _);
            }
        }

        private static void SendHeartbeat(object state)
        {
            if (Clients.IsEmpty) return;

            var clientsToRemove = new List<string>();

            foreach (var kvp in Clients)
            {
                try
                {
                    var socket = kvp.Value.Context.WebSocket;
                    if (socket?.ReadyState == WebSocketState.Open)
                    {
                        socket.Send(PingBytes);
                    }
                    else
                    {
                        clientsToRemove.Add(kvp.Key);
                    }
                }
                catch
                {
                    clientsToRemove.Add(kvp.Key);
                }
            }

            foreach (var id in clientsToRemove)
            {
                Clients.TryRemove(id, out _);
            }
        }

        #endregion

        #region Instance Fields

        private string _clientId;
        private DateTime _connectedTime;

        #endregion

        #region Instance Methods

        protected override void OnOpen()
        {
            _clientId = Context?.UserEndPoint?.ToString() ?? Guid.NewGuid().ToString();
            _connectedTime = DateTime.Now;

            if (Clients.Count >= MaxClients)
            {
                Context.WebSocket.Close(1013, "Maximum clients reached");
                _logger?.Warning($"[WebSocket] Rejected client, max clients ({MaxClients}) reached");
                return;
            }

            Clients[_clientId] = this;
            _logger?.Info($"[WebSocket] Client connected: {_clientId}, total: {Clients.Count}");

            SendWelcomeMessage();
        }

        protected override void OnClose(CloseEventArgs e)
        {
            if (!string.IsNullOrEmpty(_clientId))
            {
                Clients.TryRemove(_clientId, out _);
            }
            _logger?.Info($"[WebSocket] Client disconnected: {_clientId} (Code: {e.Code}, Reason: {e.Reason}), total: {Clients.Count}");
        }

        protected override void OnError(WsErrorEventArgs e)
        {
            Interlocked.Increment(ref _totalErrors);
            _logger?.Error($"[WebSocket] Error for client {_clientId}: {e.Message}");
        }

        protected override void OnMessage(MessageEventArgs e)
        {
            if (e.RawData?.Length > MaxMessageSize)
            {
                _logger?.Warning($"[WebSocket] Message too large from {_clientId}");
                return;
            }

            if (e.Data == PingMessage)
            {
                Send(PongBytes);
            }
            else if (e.Data == PongMessage)
            {
                // Heartbeat response received
            }
            else if (!string.IsNullOrEmpty(e.Data))
            {
                HandleCustomMessage(e.Data);
            }
        }

        private void SendWelcomeMessage()
        {
            try
            {
                var welcome = JsonSerializer.Serialize(new
                {
                    type = "connected",
                    timestamp = DateTime.Now,
                    clientId = _clientId,
                    message = "Successfully connected to detection stream"
                }, JsonOptions);

                Send(welcome);
            }
            catch (Exception ex)
            {
                // 欢迎消息发不出去通常意味着客户端刚连上就断了；留 Debug 便于区分「无客户端」与「发送失败」
                _logger?.Debug($"[WebSocket] 发送欢迎消息失败：{ex.Message}");
            }
        }

        private void HandleCustomMessage(string data)
        {
            // 收到客户端命令统一输出日志，便于排查指令下发链路
            _logger?.Info($"[WebSocket] Received command from {_clientId}: {data}");

            try
            {
                var request = JsonSerializer.Deserialize<WebSocketRequest>(data, JsonOptions);
                if (request == null) return;

                switch (request.Action?.ToLowerInvariant())
                {
                    case "subscribe":
                        HandleSubscribe(request);
                        break;
                    case "unsubscribe":
                        HandleUnsubscribe(request);
                        break;
                    case "ping":
                        Send(PongBytes);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger?.Debug($"[WebSocket] Invalid message from {_clientId}: {ex.Message}");
            }
        }

        private void HandleSubscribe(WebSocketRequest request)
        {
            if (!string.IsNullOrEmpty(request.DeviceId))
            {
                _logger?.Debug($"[WebSocket] Client {_clientId} subscribed to device {request.DeviceId}");
            }
        }

        private void HandleUnsubscribe(WebSocketRequest request)
        {
            if (!string.IsNullOrEmpty(request.DeviceId))
            {
                _logger?.Debug($"[WebSocket] Client {_clientId} unsubscribed from device {request.DeviceId}");
            }
        }

        #endregion

        #region Request Model

        private class WebSocketRequest
        {
            public string Action { get; set; }
            public string DeviceId { get; set; }
        }

        #endregion
    }

    public class WebSocketServer : IDisposable
    {
        #region Constants

        private const int PortOffset = 1;

        #endregion

        #region Fields

        private WebSocketSharp.Server.WebSocketServer _server;
        private readonly AppLogger _logger;
        private readonly int _port;
        private bool _disposed;
        private bool _isRunning;
        private DateTime _startTime;

        #endregion

        #region Constructor

        public WebSocketServer(int httpPort, AppLogger logger, ICameraHandler cameraHandler)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _port = httpPort + PortOffset;

            Initialize(cameraHandler);
        }

        private void Initialize(ICameraHandler cameraHandler)
        {
            DetectionWebSocketService.Initialize(cameraHandler, _logger);

            _server = new WebSocketSharp.Server.WebSocketServer(_port);
            _server.AddWebSocketService<DetectionWebSocketService>("/detection");
        }

        #endregion

        #region Server Control

        public void Start()
        {
            if (_isRunning) return;

            try
            {
                _server.Start();
                _isRunning = true;
                _startTime = DateTime.Now;
                _logger.Info($"[WebSocket] Server started on port {_port}");
            }
            catch (Exception ex)
            {
                _logger.Error("[WebSocket] Failed to start", ex);
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;

            try
            {
                DetectionWebSocketService.Stop();
                _server?.Stop();
                _isRunning = false;
                _logger.Info("[WebSocket] Server stopped");
            }
            catch (Exception ex)
            {
                _logger.Error("[WebSocket] Error stopping server", ex);
            }
        }

        #endregion

        #region Properties

        public int Port => _port;
        public bool IsRunning => _isRunning;
        public int ClientCount => DetectionWebSocketService.GetClientCount();
        public WebSocketStatistics Statistics => DetectionWebSocketService.GetStatistics();

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Stop();
            _server = null;
        }

        #endregion
    }

    public class WebSocketStatistics
    {
        public DateTime StartTime { get; set; }
        public TimeSpan Uptime { get; set; }
        public int ConnectedClients { get; set; }
        public long TotalMessagesSent { get; set; }
        public long TotalErrors { get; set; }

        public double MessagesPerSecond => Uptime.TotalSeconds > 0 
            ? TotalMessagesSent / Uptime.TotalSeconds 
            : 0;
    }
}
