using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace GameBridgeRuntime
{
    /// <summary>
    /// Owns the TCP/HTTP server and the main-thread request pump.
    /// All provider and action execution happens in Update(), on the Unity main thread.
    ///
    /// Threading model:
    ///   accept thread  -> hands each connection to the thread pool (bounded)
    ///   worker thread  -> parses HTTP, enqueues a PendingCall, waits with a timeout
    ///   main thread    -> drains the queue in Update(), runs the dispatcher
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GameBridgeHttpServer : MonoBehaviour
    {
        private readonly ConcurrentQueue<PendingCall> _pending = new ConcurrentQueue<PendingCall>();
        private readonly SemaphoreSlim _connectionSlots =
            new SemaphoreSlim(GameBridgeProtocol.MaxConcurrentConnections, GameBridgeProtocol.MaxConcurrentConnections);

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;

        public int Port { get; private set; }

        public bool IsRunning
        {
            get { return _running; }
        }

        /// <summary>Requests currently waiting for the main thread.</summary>
        public int PendingCount
        {
            get { return _pending.Count; }
        }

        internal bool Initialize(int port)
        {
            if (_running)
            {
                return true;
            }

            try
            {
                _listener = new TcpListener(IPAddress.Loopback, port);

                // Deliberately NOT setting ReuseAddress: on Windows it lets a second process
                // bind the same port, and connections are then delivered to either one at random.
                // Exclusive binding makes the second instance fail cleanly so Start() can fall
                // back to another port or to an OS-assigned one.
                try
                {
                    _listener.Server.ExclusiveAddressUse = true;
                }
                catch
                {
                    // Not supported everywhere; the bind below is what actually matters.
                }

                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _running = true;

                _acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "GameBridge.Http"
                };
                _acceptThread.Start();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[GameBridge] Port " + port + " unavailable: " + ex.Message);
                Shutdown();
                return false;
            }
        }

        public void Shutdown()
        {
            _running = false;

            try
            {
                if (_listener != null)
                {
                    _listener.Stop();
                }
            }
            catch
            {
            }
            _listener = null;

            var thread = _acceptThread;
            _acceptThread = null;
            if (thread != null && thread.IsAlive && Thread.CurrentThread != thread)
            {
                try
                {
                    thread.Join(300);
                }
                catch
                {
                }
            }
        }

        private void Update()
        {
            // Keep the main thread bounded even if an external client sends a burst.
            var budget = GameBridgeProtocol.RequestsPerFrame;
            while (budget-- > 0)
            {
                PendingCall call;
                if (!_pending.TryDequeue(out call))
                {
                    break;
                }

                try
                {
                    call.Response = GameBridge.Dispatch(call.Request);
                }
                catch (Exception ex)
                {
                    Debug.LogError("[GameBridge] Unhandled request error: " + ex);
                    call.Response = GameBridgeResponse.Error(
                        500, GameBridgeErrorCode.InternalError, "Unhandled server error.");
                }

                call.Done.Set();
            }
        }

        private void OnDestroy()
        {
            Shutdown();
            GameBridge.NotifyServerDestroyed(this);
        }

        private void OnApplicationQuit()
        {
            Shutdown();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (!_running)
                    {
                        break;
                    }
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_running)
                    {
                        Debug.LogWarning("[GameBridge] Accept failed: " + ex.Message);
                    }
                    continue;
                }

                if (client == null)
                {
                    continue;
                }

                // Blocks the accept loop when saturated: that is the intended backpressure.
                _connectionSlots.Wait();
                var captured = client;
                ThreadPool.QueueUserWorkItem(HandleClientWorker, captured);
            }
        }

        private void HandleClientWorker(object state)
        {
            var client = (TcpClient)state;
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 3000;
                client.SendTimeout = GameBridgeProtocol.MainThreadTimeoutMs + 2000;

                using (client)
                using (var stream = client.GetStream())
                {
                    HandleClient(stream, client);
                }
            }
            catch (Exception ex)
            {
                if (_running)
                {
                    Debug.LogWarning("[GameBridge] Client connection failed: " + ex.Message);
                }
            }
            finally
            {
                _connectionSlots.Release();
            }
        }

        private void HandleClient(NetworkStream stream, TcpClient client)
        {
            string remote;
            try
            {
                remote = client.Client.RemoteEndPoint != null
                    ? client.Client.RemoteEndPoint.ToString()
                    : string.Empty;
            }
            catch
            {
                remote = string.Empty;
            }

            GameBridgeRequest request;
            try
            {
                request = ReadRequest(stream, remote);
            }
            catch (HttpError error)
            {
                WriteError(stream, null, error.Status, error.Code, error.Message);
                return;
            }
            catch (Exception ex)
            {
                WriteError(stream, null, 400, GameBridgeErrorCode.BadRequest,
                    "Could not parse the HTTP request: " + ex.Message);
                return;
            }

            if (string.Equals(request.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                WriteRaw(stream, 204, request.RequestId, string.Empty);
                return;
            }

            if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                WriteError(stream, request.RequestId, 405, GameBridgeErrorCode.MethodNotAllowed,
                    "Only GET, POST and OPTIONS are supported.");
                return;
            }

            if (_pending.Count >= GameBridgeProtocol.MaxPendingRequests)
            {
                WriteError(stream, request.RequestId, 503, GameBridgeErrorCode.ServerBusy,
                    "Too many requests waiting for the main thread (" +
                    GameBridgeProtocol.MaxPendingRequests + "). Lower your request rate.");
                return;
            }

            var call = new PendingCall(request);
            _pending.Enqueue(call);
            if (!call.Done.Wait(GameBridgeProtocol.MainThreadTimeoutMs))
            {
                // Best effort: mark the call as abandoned so the main thread skips the write.
                call.Abandoned = true;
                WriteError(
                    stream,
                    request.RequestId,
                    503,
                    GameBridgeErrorCode.MainThreadTimeout,
                    "The game did not process the request within " +
                    GameBridgeProtocol.MainThreadTimeoutMs + " ms. " +
                    "This is normal while the Editor is paused or loading.");
                return;
            }

            WriteResponse(stream, request.RequestId, call.Response);
        }

        private static GameBridgeRequest ReadRequest(NetworkStream stream, string remote)
        {
            var headerBytes = new MemoryStream();
            var buffer = new byte[4096];
            var headerEnd = -1;
            var total = 0;

            while (headerEnd < 0)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    throw new HttpError(400, GameBridgeErrorCode.BadRequest,
                        "The connection closed before the request was complete.");
                }

                headerBytes.Write(buffer, 0, read);
                total += read;
                if (total > GameBridgeProtocol.MaxHeaderBytes)
                {
                    throw new HttpError(413, GameBridgeErrorCode.PayloadTooLarge,
                        "Request headers exceed " + GameBridgeProtocol.MaxHeaderBytes + " bytes.");
                }

                headerEnd = FindHeaderEnd(headerBytes.GetBuffer(), (int)headerBytes.Length);
            }

            var all = headerBytes.ToArray();
            var headerText = Encoding.UTF8.GetString(all, 0, headerEnd);
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0)
            {
                throw new HttpError(400, GameBridgeErrorCode.BadRequest, "Empty request.");
            }

            var requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2)
            {
                throw new HttpError(400, GameBridgeErrorCode.BadRequest, "Malformed request line.");
            }

            string contentLengthText = null;
            string requestId = null;
            string token = null;
            string idempotencyKey = null;

            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                var colon = line.IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                var name = line.Substring(0, colon).Trim();
                var value = line.Substring(colon + 1).Trim();

                if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    contentLengthText = value;
                }
                else if (string.Equals(name, "X-Request-Id", StringComparison.OrdinalIgnoreCase))
                {
                    requestId = value;
                }
                else if (string.Equals(name, "X-Game-Bridge-Token", StringComparison.OrdinalIgnoreCase))
                {
                    token = value;
                }
                else if (string.Equals(name, "X-Idempotency-Key", StringComparison.OrdinalIgnoreCase))
                {
                    idempotencyKey = value;
                }
            }

            var contentLength = 0;
            if (!string.IsNullOrEmpty(contentLengthText) &&
                !int.TryParse(contentLengthText, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out contentLength))
            {
                throw new HttpError(400, GameBridgeErrorCode.BadRequest, "Invalid Content-Length.");
            }

            if (contentLength < 0)
            {
                throw new HttpError(400, GameBridgeErrorCode.BadRequest, "Negative Content-Length.");
            }

            if (contentLength > GameBridgeProtocol.MaxBodyBytes)
            {
                throw new HttpError(413, GameBridgeErrorCode.PayloadTooLarge,
                    "Request body exceeds " + GameBridgeProtocol.MaxBodyBytes + " bytes.");
            }

            var bodyStart = headerEnd + 4;
            var alreadyInBuffer = all.Length - bodyStart;
            if (alreadyInBuffer < 0)
            {
                alreadyInBuffer = 0;
            }

            var bodyBytes = new byte[contentLength];
            var copied = Math.Min(alreadyInBuffer, contentLength);
            if (copied > 0)
            {
                Array.Copy(all, bodyStart, bodyBytes, 0, copied);
            }

            var remaining = contentLength - copied;
            while (remaining > 0)
            {
                var read = stream.Read(bodyBytes, copied, remaining);
                if (read <= 0)
                {
                    throw new HttpError(400, GameBridgeErrorCode.BadRequest,
                        "The connection closed while the body was being read.");
                }
                copied += read;
                remaining -= read;
            }

            var method = requestLine[0].ToUpperInvariant();
            var target = requestLine[1];
            string rawPath;
            string query;

            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (!Uri.TryCreate(target, UriKind.Absolute, out uri))
                {
                    throw new HttpError(400, GameBridgeErrorCode.BadRequest, "Malformed absolute URI.");
                }
                rawPath = uri.AbsolutePath;
                query = uri.Query.StartsWith("?", StringComparison.Ordinal) ? uri.Query.Substring(1) : uri.Query;
            }
            else
            {
                var queryIndex = target.IndexOf('?');
                rawPath = queryIndex >= 0 ? target.Substring(0, queryIndex) : target;
                query = queryIndex >= 0 ? target.Substring(queryIndex + 1) : string.Empty;
            }

            if (string.IsNullOrEmpty(rawPath))
            {
                rawPath = "/";
            }
            if (rawPath[0] != '/')
            {
                rawPath = "/" + rawPath;
            }
            if (rawPath.Length > 2048)
            {
                throw new HttpError(400, GameBridgeErrorCode.BadRequest, "Path is too long.");
            }
            if (rawPath.Length > 1)
            {
                rawPath = rawPath.TrimEnd('/');
            }

            // Decode per segment: an encoded slash inside an id must not become a separator.
            var segments = SplitSegments(rawPath);

            if (string.IsNullOrEmpty(requestId) || requestId.Length > 64)
            {
                requestId = Guid.NewGuid().ToString("N");
            }

            return new GameBridgeRequest
            {
                Method = method,
                Path = rawPath,
                Segments = segments,
                QueryString = query,
                Body = contentLength > 0 ? Encoding.UTF8.GetString(bodyBytes) : string.Empty,
                RemoteEndPoint = remote,
                RequestId = requestId,
                Token = token,
                IdempotencyKeyHeader = idempotencyKey
            };
        }

        private static string[] SplitSegments(string rawPath)
        {
            if (string.IsNullOrEmpty(rawPath) || rawPath == "/")
            {
                return new string[0];
            }

            var parts = rawPath.Split('/');
            var segments = new System.Collections.Generic.List<string>(parts.Length);
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0)
                {
                    continue;
                }

                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(parts[i]);
                }
                catch
                {
                    throw new HttpError(400, GameBridgeErrorCode.BadRequest,
                        "Malformed percent-encoding in path segment: " + parts[i]);
                }
                segments.Add(decoded);
            }

            return segments.ToArray();
        }

        private static int FindHeaderEnd(byte[] bytes, int length)
        {
            if (bytes == null || length < 4)
            {
                return -1;
            }

            for (var i = 0; i <= length - 4; i++)
            {
                if (bytes[i] == (byte)'\r' &&
                    bytes[i + 1] == (byte)'\n' &&
                    bytes[i + 2] == (byte)'\r' &&
                    bytes[i + 3] == (byte)'\n')
                {
                    return i;
                }
            }
            return -1;
        }

        private static void WriteResponse(NetworkStream stream, string requestId, GameBridgeResponse response)
        {
            if (response == null)
            {
                WriteError(stream, requestId, 500, GameBridgeErrorCode.InternalError, "Empty response.");
                return;
            }

            var body = GameBridge.BuildResponseBody(requestId, response);
            WriteRaw(stream, response.StatusCode, requestId, body);
        }

        private static void WriteError(NetworkStream stream, string requestId, int status, string code, string message)
        {
            var body = GameBridge.BuildResponseBody(
                requestId,
                GameBridgeResponse.Error(status, code, message));
            WriteRaw(stream, status, requestId, body);
        }

        private static void WriteRaw(NetworkStream stream, int status, string requestId, string body)
        {
            try
            {
                var bodyBytes = string.IsNullOrEmpty(body) ? new byte[0] : Encoding.UTF8.GetBytes(body);
                var header = new StringBuilder(320);
                header.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
                header.Append("Content-Type: application/json; charset=utf-8\r\n");
                header.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
                header.Append("Connection: close\r\n");
                header.Append("Cache-Control: no-store\r\n");
                header.Append("X-Game-Bridge: ").Append(GameBridgeProtocol.Version).Append("\r\n");
                if (!string.IsNullOrEmpty(requestId))
                {
                    header.Append("X-Request-Id: ").Append(requestId).Append("\r\n");
                }
                header.Append("\r\n");

                var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
                stream.Write(headerBytes, 0, headerBytes.Length);
                if (bodyBytes.Length > 0)
                {
                    stream.Write(bodyBytes, 0, bodyBytes.Length);
                }
                stream.Flush();
            }
            catch
            {
                // The client may have disconnected; there is nothing useful to do here.
            }
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 409: return "Conflict";
                case 413: return "Payload Too Large";
                case 429: return "Too Many Requests";
                case 500: return "Internal Server Error";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }

        /// <summary>Carries an HTTP-level failure out of the request parser.</summary>
        private sealed class HttpError : Exception
        {
            public readonly int Status;
            public readonly string Code;

            public HttpError(int status, string code, string message) : base(message)
            {
                Status = status;
                Code = code;
            }
        }

        private sealed class PendingCall
        {
            public readonly GameBridgeRequest Request;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public GameBridgeResponse Response;

            /// <summary>Set when the client timed out; the main thread still runs the call.</summary>
            public volatile bool Abandoned;

            public PendingCall(GameBridgeRequest request)
            {
                Request = request;
            }
        }
    }
}
