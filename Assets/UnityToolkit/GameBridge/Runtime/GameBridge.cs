using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace GameBridgeRuntime
{
    /// <summary>
    /// Lightweight local HTTP/JSON runtime bridge for Unity games.
    /// Protocol: game-bridge/1.1 (see Docs/GameBridge.md).
    ///
    /// The core is game-agnostic: it only knows providers, actions and the wire format.
    /// Project-specific code lives in adapters that implement
    /// <see cref="IGameBridgeProvider"/> and <see cref="IGameBridgeAction"/>.
    /// </summary>
    public static class GameBridge
    {
        private static readonly object Gate = new object();
        private static readonly List<IGameBridgeProvider> Providers = new List<IGameBridgeProvider>();
        private static readonly List<IGameBridgeAction> Actions = new List<IGameBridgeAction>();
        private static readonly Dictionary<string, IdempotencyRecord> IdempotencyRecords =
            new Dictionary<string, IdempotencyRecord>(StringComparer.Ordinal);
        private static readonly List<GameBridgeAuditEntry> AuditLog = new List<GameBridgeAuditEntry>();

        private static GameBridgeHttpServer _server;
        private static Func<bool> _readinessProbe;
        private static DateTime _startedUtc;
        private static long _auditSequence;
        private static bool _builtinsRegistered;

        #region Configuration

        /// <summary>Start the bridge automatically when the game enters Play Mode.</summary>
        public static bool AutoStart = false;

        /// <summary>Write the discovery file on start and delete it on stop.</summary>
        public static bool WriteDiscoveryFile = false;

        /// <summary>Highest permission level the bridge will execute. Defaults to Read.</summary>
        public static GameBridgePermission AllowedPermission = GameBridgePermission.Read;

        /// <summary>When true, every request must carry the shared token.</summary>
        public static bool RequireToken { get; internal set; } = true;

        /// <summary>Shared token value (generated on start when <see cref="RequireToken"/> is set).</summary>
        public static string Token { get; internal set; }

        /// <summary>Actual TCP port the bridge is listening on (0 when stopped).</summary>
        public static int Port { get; private set; }

        /// <summary>Absolute path of the discovery file, or null when none was written.</summary>
        public static string DiscoveryFilePath { get; private set; }

        // 关闭域重载时也从安全的会话初始状态开始。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetForPlay()
        {
            Stop();
            AutoStart = false;
            AllowedPermission = GameBridgePermission.Read;
            WriteDiscoveryFile = false;
            RequireToken = true;
            Providers.Clear();
            Actions.Clear();
            IdempotencyRecords.Clear();
            AuditLog.Clear();
            _builtinsRegistered = false;
            _readinessProbe = null;
            _auditSequence = 0;
        }

        public static bool IsRunning
        {
            get
            {
                lock (Gate)
                {
                    return _server != null && _server.IsRunning;
                }
            }
        }

        /// <summary>Number of requests currently waiting for the main thread.</summary>
        public static int PendingRequestCount
        {
            get
            {
                GameBridgeHttpServer server;
                lock (Gate)
                {
                    server = _server;
                }
                return server != null ? server.PendingCount : 0;
            }
        }

        #endregion

        #region Registration

        public static void RegisterProvider(IGameBridgeProvider provider)
        {
            if (provider == null)
            {
                throw new ArgumentNullException("provider");
            }

            var info = provider.Info;
            if (info == null || string.IsNullOrEmpty(info.Type))
            {
                throw new ArgumentException("Provider must expose Info.Type.", "provider");
            }

            lock (Gate)
            {
                for (int i = Providers.Count - 1; i >= 0; i--)
                {
                    var current = Providers[i].Info;
                    if (current != null &&
                        string.Equals(current.Type, info.Type, StringComparison.OrdinalIgnoreCase))
                    {
                        Providers.RemoveAt(i);
                    }
                }
                Providers.Add(provider);
            }
        }

        public static void RegisterAction(IGameBridgeAction action)
        {
            if (action == null)
            {
                throw new ArgumentNullException("action");
            }

            var info = action.Info;
            if (info == null || string.IsNullOrEmpty(info.Name))
            {
                throw new ArgumentException("Action must expose Info.Name.", "action");
            }

            lock (Gate)
            {
                for (int i = Actions.Count - 1; i >= 0; i--)
                {
                    var current = Actions[i].Info;
                    if (current != null &&
                        string.Equals(current.Name, info.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        Actions.RemoveAt(i);
                    }
                }
                Actions.Add(action);
            }
        }

        public static void SetReadinessProbe(Func<bool> probe)
        {
            _readinessProbe = probe;
        }

        /// <summary>True when the game reports itself ready (always true without a probe).</summary>
        public static bool IsGameReady()
        {
            var probe = _readinessProbe;
            if (probe == null)
            {
                return true;
            }

            try
            {
                return probe();
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region Lifecycle

        /// <summary>
        /// Starts the bridge. Probes the requested port, then the default range,
        /// and finally falls back to an OS-assigned port so two editors can run at once.
        /// </summary>
        public static bool Start(int port = 0)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (Environment.GetEnvironmentVariable(GameBridgeProtocol.DisableEnvVar) == "1") return false;
            if (!Application.isPlaying)
            {
                Debug.LogWarning("[GameBridge] Start ignored: the game is not in Play Mode.");
                return false;
            }

            lock (Gate)
            {
                if (_server != null && _server.IsRunning)
                {
                    return true;
                }

                EnsureBuiltins();

                if (RequireToken && string.IsNullOrEmpty(Token))
                {
                    Token = Environment.GetEnvironmentVariable(GameBridgeProtocol.TokenEnvVar);
                    if (string.IsNullOrWhiteSpace(Token)) Token = Guid.NewGuid().ToString("N");
                }

                var candidates = BuildPortCandidates(port);
                for (int i = 0; i < candidates.Count; i++)
                {
                    var candidate = candidates[i];
                    var gameObject = new GameObject("[GameBridge]");
                    gameObject.hideFlags = HideFlags.DontSave;
                    UnityEngine.Object.DontDestroyOnLoad(gameObject);

                    var server = gameObject.AddComponent<GameBridgeHttpServer>();
                    if (!server.Initialize(candidate))
                    {
                        UnityEngine.Object.Destroy(gameObject);
                        continue;
                    }

                    _server = server;
                    _startedUtc = DateTime.UtcNow;
                    Port = server.Port;
                    WriteDiscovery();

                    Debug.Log("[GameBridge] listening on http://" + GameBridgeProtocol.BindAddress + ":" + Port +
                              GameBridgeProtocol.ApiPrefix + " (" + GameBridgeProtocol.Version +
                              ", maxPermission=" + AllowedPermission + ", providers=" + Providers.Count +
                              ", actions=" + Actions.Count + ")");
                    if (DiscoveryFilePath != null)
                    {
                        Debug.Log("[GameBridge] discovery file: " + DiscoveryFilePath);
                    }
                    return true;
                }

                Debug.LogError("[GameBridge] Could not bind any candidate port.");
                return false;
            }
#else
            Debug.LogWarning("[GameBridge] Disabled outside Editor / Development Build.");
            return false;
#endif
        }

        public static void Stop()
        {
            GameBridgeHttpServer server;
            lock (Gate)
            {
                server = _server;
                _server = null;
                Port = 0;
            }

            DeleteDiscovery();
            Token = null;
            AllowedPermission = GameBridgePermission.Read;

            if (server != null)
            {
                server.Shutdown();
                UnityEngine.Object.Destroy(server.gameObject);
            }
        }

        internal static void NotifyServerDestroyed(GameBridgeHttpServer server)
        {
            lock (Gate)
            {
                if (ReferenceEquals(_server, server))
                {
                    _server = null;
                    Port = 0;
                    Token = null;
                    AllowedPermission = GameBridgePermission.Read;
                    DeleteDiscovery();
                }
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoStartOnLoad()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (!AutoStart || Application.isBatchMode)
            {
                return;
            }

            Start();
#endif
        }

        #endregion

        #region Routing

        internal static GameBridgeResponse Dispatch(GameBridgeRequest request)
        {
            if (request == null)
            {
                return GameBridgeResponse.Error(400, GameBridgeErrorCode.BadRequest, "Missing request.");
            }

            EnsureBuiltins();

            if (RequireToken && (string.IsNullOrEmpty(Token) || !string.Equals(request.Token, Token, StringComparison.Ordinal)))
            {
                return GameBridgeResponse.Error(
                    401,
                    GameBridgeErrorCode.Unauthorized,
                    "A valid X-Game-Bridge-Token header is required.",
                    new Dictionary<string, object> { { "header", "X-Game-Bridge-Token" } });
            }

            var segments = request.Segments ?? new string[0];
            if (segments.Length == 0)
            {
                return IsGet(request) ? Index() : MethodNotAllowed(request, "GET");
            }

            if (!string.Equals(segments[0], "v1", StringComparison.OrdinalIgnoreCase))
            {
                return GameBridgeResponse.Error(
                    404,
                    GameBridgeErrorCode.NotFound,
                    "Unknown endpoint: " + (request.Path ?? "/"));
            }

            if (segments.Length == 1)
            {
                return IsGet(request) ? Index() : MethodNotAllowed(request, "GET");
            }

            var resource = segments[1];

            if (string.Equals(resource, "health", StringComparison.OrdinalIgnoreCase))
            {
                return segments.Length != 2
                    ? UnknownEndpoint(request)
                    : (IsGet(request) ? Health() : MethodNotAllowed(request, "GET"));
            }

            if (string.Equals(resource, "capabilities", StringComparison.OrdinalIgnoreCase))
            {
                return segments.Length != 2
                    ? UnknownEndpoint(request)
                    : (IsGet(request) ? Capabilities() : MethodNotAllowed(request, "GET"));
            }

            if (string.Equals(resource, "audit", StringComparison.OrdinalIgnoreCase))
            {
                return segments.Length != 2
                    ? UnknownEndpoint(request)
                    : (IsGet(request) ? Audit(request) : MethodNotAllowed(request, "GET"));
            }

            if (string.Equals(resource, "objects", StringComparison.OrdinalIgnoreCase))
            {
                return DispatchObjects(request, segments);
            }

            if (string.Equals(resource, "actions", StringComparison.OrdinalIgnoreCase))
            {
                if (segments.Length == 2)
                {
                    return IsGet(request) ? ListActions() : MethodNotAllowed(request, "GET");
                }
                if (segments.Length == 3)
                {
                    return IsPost(request)
                        ? InvokeAction(request, segments[2])
                        : MethodNotAllowed(request, "POST");
                }
                return UnknownEndpoint(request);
            }

            return GameBridgeResponse.Error(
                404,
                GameBridgeErrorCode.NotFound,
                "Unknown endpoint: " + (request.Path ?? "/"));
        }

        private static GameBridgeResponse DispatchObjects(GameBridgeRequest request, string[] segments)
        {
            if (segments.Length < 3 || string.IsNullOrEmpty(segments[2]))
            {
                return GameBridgeResponse.Error(
                    400, GameBridgeErrorCode.BadRequest, "Object type is required.");
            }

            if (segments.Length > 4)
            {
                return UnknownEndpoint(request);
            }

            if (!IsGet(request))
            {
                return MethodNotAllowed(request, "GET");
            }

            var type = segments[2];
            var provider = FindProvider(type);
            if (provider == null)
            {
                return GameBridgeResponse.Error(
                    404,
                    GameBridgeErrorCode.ProviderNotFound,
                    "No provider for object type: " + type,
                    new Dictionary<string, object> { { "type", type }, { "available", ProviderTypes() } });
            }

            try
            {
                if (segments.Length == 4)
                {
                    var id = segments[3];
                    if (string.IsNullOrEmpty(id))
                    {
                        return GameBridgeResponse.Error(
                            400, GameBridgeErrorCode.BadRequest, "Object id is required.");
                    }

                    object value;
                    if (!provider.TryGet(id, out value))
                    {
                        return GameBridgeResponse.Error(
                            404,
                            GameBridgeErrorCode.ObjectNotFound,
                            "Object not found.",
                            new Dictionary<string, object> { { "type", type }, { "id", id } });
                    }

                    return GameBridgeResponse.Ok(new Dictionary<string, object>
                    {
                        { "type", provider.Info.Type },
                        { "id", id },
                        { "object", value }
                    });
                }

                return ListObjects(request, provider);
            }
            catch (GameBridgeNotReadyException ex)
            {
                return GameBridgeResponse.Error(503, GameBridgeErrorCode.GameNotReady, ex.Message);
            }
            catch (Exception ex)
            {
                Debug.LogError("[GameBridge] Provider '" + provider.Info.Type + "' failed: " + ex);
                return GameBridgeResponse.Error(
                    500,
                    GameBridgeErrorCode.ProviderError,
                    "Provider failed while handling the request.",
                    ex.Message);
            }
        }

        private static GameBridgeResponse ListObjects(GameBridgeRequest request, IGameBridgeProvider provider)
        {
            var limit = request.GetQueryInt("limit", GameBridgeProtocol.DefaultLimit);
            if (limit < 1)
            {
                limit = 1;
            }
            if (limit > GameBridgeProtocol.MaxLimit)
            {
                limit = GameBridgeProtocol.MaxLimit;
            }

            var offset = request.GetQueryInt("offset", 0);
            var cursor = request.GetQuery("cursor");
            if (!string.IsNullOrEmpty(cursor) &&
                !int.TryParse(cursor, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset))
            {
                return GameBridgeResponse.Error(
                    400, GameBridgeErrorCode.BadRequest, "Invalid cursor: " + cursor);
            }
            if (offset < 0)
            {
                offset = 0;
            }

            var query = new GameBridgeQuery(request.Query, limit, offset);
            var page = provider.List(query) ?? new GameBridgePage();
            if (page.Items == null)
            {
                page.Items = new List<object>();
            }

            var nextCursor = offset + page.Items.Count;
            object next = null;
            if (nextCursor < page.Total)
            {
                next = nextCursor.ToString(CultureInfo.InvariantCulture);
            }

            return GameBridgeResponse.Ok(new Dictionary<string, object>
            {
                { "type", provider.Info.Type },
                { "items", page.Items },
                { "total", page.Total },
                { "limit", limit },
                { "cursor", offset > 0 ? offset.ToString(CultureInfo.InvariantCulture) : null },
                { "nextCursor", next }
            });
        }

        #endregion

        #region Actions

        private static GameBridgeResponse InvokeAction(GameBridgeRequest request, string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return GameBridgeResponse.Error(
                    400, GameBridgeErrorCode.BadRequest, "Action name is required.");
            }

            var action = FindAction(name);
            if (action == null)
            {
                return GameBridgeResponse.Error(
                    404,
                    GameBridgeErrorCode.ActionNotFound,
                    "No action named: " + name,
                    new Dictionary<string, object> { { "name", name }, { "available", ActionNames() } });
            }

            var info = action.Info;
            if ((int)info.Permission > (int)AllowedPermission)
            {
                return GameBridgeResponse.Error(
                    403,
                    GameBridgeErrorCode.PermissionDenied,
                    "Action '" + info.Name + "' requires permission '" + info.Permission +
                    "' but the bridge allows at most '" + AllowedPermission + "'.",
                    new Dictionary<string, object>
                    {
                        { "action", info.Name },
                        { "required", info.Permission.ToString().ToLowerInvariant() },
                        { "allowed", AllowedPermission.ToString().ToLowerInvariant() }
                    });
            }

            string bodyError;
            var bodyObject = request.TryGetJsonBody(out bodyError);
            if (!string.IsNullOrEmpty(bodyError))
            {
                return GameBridgeResponse.Error(
                    400, GameBridgeErrorCode.BadRequest, bodyError);
            }

            Dictionary<string, object> body = null;
            if (bodyObject != null)
            {
                body = bodyObject as Dictionary<string, object>;
                if (body == null)
                {
                    return GameBridgeResponse.Error(
                        400,
                        GameBridgeErrorCode.InvalidArgument,
                        "The request body must be a JSON object.",
                        new Dictionary<string, object> { { "type", bodyObject.GetType().Name } });
                }
            }

            var dryRun = request.GetQueryBool("dryRun", false);
            var idempotencyKey = request.GetQuery("idempotencyKey");
            if (string.IsNullOrEmpty(idempotencyKey))
            {
                idempotencyKey = request.IdempotencyKeyHeader;
            }

            Dictionary<string, object> argsObject = null;
            if (body != null)
            {
                if (body.TryGetValue("dryRun", out var dryRunValue) && dryRunValue != null)
                {
                    dryRun = GameBridgeArgsToBool(dryRunValue, dryRun);
                }

                if (string.IsNullOrEmpty(idempotencyKey) &&
                    body.TryGetValue("idempotencyKey", out var keyValue) && keyValue != null)
                {
                    idempotencyKey = Convert.ToString(keyValue, CultureInfo.InvariantCulture);
                }

                object nestedArgs;
                if (body.TryGetValue("args", out nestedArgs))
                {
                    if (nestedArgs != null)
                    {
                        argsObject = nestedArgs as Dictionary<string, object>;
                        if (argsObject == null)
                        {
                            return GameBridgeResponse.Error(
                                400,
                                GameBridgeErrorCode.InvalidArgument,
                                "'args' must be a JSON object.",
                                new Dictionary<string, object> { { "type", nestedArgs.GetType().Name } });
                        }
                    }
                }
                else
                {
                    // Flat form: the body itself is the argument bag, minus reserved keys.
                    argsObject = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    foreach (var pair in body)
                    {
                        if (string.Equals(pair.Key, "dryRun", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(pair.Key, "idempotencyKey", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        argsObject[pair.Key] = pair.Value;
                    }
                }
            }

            if (!info.SupportsDryRun && dryRun)
            {
                return GameBridgeResponse.Error(
                    400,
                    GameBridgeErrorCode.InvalidArgument,
                    "Action '" + info.Name + "' does not support dryRun.",
                    new Dictionary<string, object> { { "action", info.Name } });
            }

            var args = new GameBridgeArgs(argsObject);

            // Validate the declared contract before anything can mutate the game.
            var argumentErrors = ValidateArguments(info, argsObject);
            if (argumentErrors.Count > 0)
            {
                RecordAudit(info, dryRun, false, GameBridgeErrorCode.InvalidArgument, DateTime.UtcNow, request, null);
                return GameBridgeResponse.Error(
                    400,
                    GameBridgeErrorCode.InvalidArgument,
                    "Invalid arguments for action '" + info.Name + "'.",
                    new Dictionary<string, object> { { "errors", argumentErrors } });
            }

            if (!string.IsNullOrEmpty(idempotencyKey) && !dryRun)
            {
                GameBridgeResponse replay;
                if (TryReplayIdempotent(info.Name, idempotencyKey, out replay))
                {
                    return replay;
                }
            }

            var context = new GameBridgeActionContext
            {
                Request = request,
                Args = args,
                DryRun = dryRun,
                IdempotencyKey = string.IsNullOrEmpty(idempotencyKey) ? null : idempotencyKey,
                Permission = info.Permission,
                RequestId = request.RequestId
            };

            var startedAt = DateTime.UtcNow;
            object data;
            try
            {
                data = action.Invoke(context);
            }
            catch (GameBridgeNotReadyException ex)
            {
                RecordAudit(info, dryRun, false, GameBridgeErrorCode.GameNotReady, startedAt, request, null);
                return GameBridgeResponse.Error(503, GameBridgeErrorCode.GameNotReady, ex.Message);
            }
            catch (GameBridgeActionException ex)
            {
                RecordAudit(info, dryRun, false, ex.Code, startedAt, request, null);
                return GameBridgeResponse.Error(ex.StatusCode, ex.Code, ex.Message, ex.Details);
            }
            catch (Exception ex)
            {
                Debug.LogError("[GameBridge] Action '" + info.Name + "' failed: " + ex);
                RecordAudit(info, dryRun, false, GameBridgeErrorCode.ActionError, startedAt, request, null);
                return GameBridgeResponse.Error(
                    500,
                    GameBridgeErrorCode.ActionError,
                    "Action failed while handling the request.",
                    ex.Message);
            }

            var durationMs = (DateTime.UtcNow - startedAt).TotalMilliseconds;

            RecordAudit(info, dryRun, true, null, startedAt, request, SummarizeArgs(args));

            var meta = new Dictionary<string, object>
            {
                { "action", info.Name },
                { "permission", info.Permission.ToString().ToLowerInvariant() },
                { "dryRun", dryRun },
                { "durationMs", durationMs }
            };

            if (!string.IsNullOrEmpty(idempotencyKey) && !dryRun)
            {
                StoreIdempotent(info.Name, idempotencyKey, data, meta);
            }

            return GameBridgeResponse.Ok(data, meta);
        }

        private static GameBridgeResponse ListActions()
        {
            var list = new List<object>();
            lock (Gate)
            {
                foreach (var action in Actions)
                {
                    if (action.Info != null)
                    {
                        list.Add(DescribeAction(action.Info));
                    }
                }
            }

            return GameBridgeResponse.Ok(new Dictionary<string, object>
            {
                { "actions", list },
                { "count", list.Count },
                { "maxPermission", AllowedPermission.ToString().ToLowerInvariant() }
            });
        }

        #endregion

        #region Idempotency

        private static bool TryReplayIdempotent(string action, string key, out GameBridgeResponse response)
        {
            response = null;
            lock (Gate)
            {
                IdempotencyRecord record;
                if (!IdempotencyRecords.TryGetValue(key, out record))
                {
                    return false;
                }

                if ((DateTime.UtcNow - record.CreatedUtc).TotalSeconds > GameBridgeProtocol.IdempotencyTtlSeconds)
                {
                    IdempotencyRecords.Remove(key);
                    return false;
                }

                if (!string.Equals(record.Action, action, StringComparison.OrdinalIgnoreCase))
                {
                    response = GameBridgeResponse.Error(
                        409,
                        GameBridgeErrorCode.IdempotencyConflict,
                        "The idempotency key was already used by action '" + record.Action + "'.",
                        new Dictionary<string, object>
                        {
                            { "key", key },
                            { "originalAction", record.Action },
                            { "requestedAction", action }
                        });
                    return true;
                }

                var meta = record.Meta != null
                    ? new Dictionary<string, object>(record.Meta)
                    : new Dictionary<string, object>();
                meta["idempotent"] = true;
                response = GameBridgeResponse.Ok(record.Data, meta);
                return true;
            }
        }

        private static void StoreIdempotent(string action, string key, object data, Dictionary<string, object> meta)
        {
            lock (Gate)
            {
                if (IdempotencyRecords.Count >= GameBridgeProtocol.IdempotencyCapacity)
                {
                    string oldestKey = null;
                    var oldest = DateTime.MaxValue;
                    foreach (var pair in IdempotencyRecords)
                    {
                        if (pair.Value.CreatedUtc < oldest)
                        {
                            oldest = pair.Value.CreatedUtc;
                            oldestKey = pair.Key;
                        }
                    }
                    if (oldestKey != null)
                    {
                        IdempotencyRecords.Remove(oldestKey);
                    }
                }

                IdempotencyRecords[key] = new IdempotencyRecord
                {
                    Action = action,
                    CreatedUtc = DateTime.UtcNow,
                    Data = data,
                    Meta = meta != null ? new Dictionary<string, object>(meta) : null
                };
            }
        }

        private sealed class IdempotencyRecord
        {
            public string Action;
            public DateTime CreatedUtc;
            public object Data;
            public Dictionary<string, object> Meta;
        }

        #endregion

        #region Audit

        private static void RecordAudit(
            GameBridgeActionInfo info,
            bool dryRun,
            bool ok,
            string errorCode,
            DateTime startedAt,
            GameBridgeRequest request,
            string summary)
        {
            var entry = new GameBridgeAuditEntry
            {
                TimeUtc = startedAt.ToString("o", CultureInfo.InvariantCulture),
                Action = info != null ? info.Name : "?",
                Permission = info != null ? info.Permission.ToString().ToLowerInvariant() : "?",
                DryRun = dryRun,
                Ok = ok,
                ErrorCode = errorCode,
                DurationMs = (DateTime.UtcNow - startedAt).TotalMilliseconds,
                RemoteEndPoint = request != null ? request.RemoteEndPoint : null,
                RequestId = request != null ? request.RequestId : null,
                Summary = summary
            };

            lock (Gate)
            {
                entry.Sequence = ++_auditSequence;
                AuditLog.Add(entry);
                while (AuditLog.Count > GameBridgeProtocol.AuditCapacity)
                {
                    AuditLog.RemoveAt(0);
                }
            }
        }

        private static GameBridgeResponse Audit(GameBridgeRequest request)
        {
            var limit = request.GetQueryInt("limit", 50);
            if (limit < 1)
            {
                limit = 1;
            }
            if (limit > GameBridgeProtocol.AuditCapacity)
            {
                limit = GameBridgeProtocol.AuditCapacity;
            }

            var actionFilter = request.GetQuery("action");
            var okFilter = request.GetQuery("ok");
            bool? okWanted = null;
            if (!string.IsNullOrEmpty(okFilter))
            {
                okWanted = GameBridgeRequest.ParseBool(okFilter, true);
            }

            var items = new List<object>();
            lock (Gate)
            {
                for (int i = AuditLog.Count - 1; i >= 0 && items.Count < limit; i--)
                {
                    var entry = AuditLog[i];
                    if (!string.IsNullOrEmpty(actionFilter) &&
                        !string.Equals(entry.Action, actionFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (okWanted.HasValue && entry.Ok != okWanted.Value)
                    {
                        continue;
                    }

                    items.Add(new Dictionary<string, object>
                    {
                        { "sequence", entry.Sequence },
                        { "timeUtc", entry.TimeUtc },
                        { "action", entry.Action },
                        { "permission", entry.Permission },
                        { "dryRun", entry.DryRun },
                        { "ok", entry.Ok },
                        { "errorCode", entry.ErrorCode },
                        { "durationMs", entry.DurationMs },
                        { "remoteEndPoint", entry.RemoteEndPoint },
                        { "requestId", entry.RequestId },
                        { "summary", entry.Summary }
                    });
                }
            }

            return GameBridgeResponse.Ok(new Dictionary<string, object>
            {
                { "items", items },
                { "count", items.Count },
                { "capacity", GameBridgeProtocol.AuditCapacity }
            });
        }

        private static string SummarizeArgs(GameBridgeArgs args)
        {
            if (args == null || args.Count == 0)
            {
                return null;
            }

            var builder = new StringBuilder();
            foreach (var key in args.Keys)
            {
                if (builder.Length > 0)
                {
                    builder.Append(", ");
                }
                object value;
                args.TryGet(key, out value);
                builder.Append(key).Append('=');
                var text = value as string;
                if (text != null)
                {
                    builder.Append('"').Append(text.Length > 48 ? text.Substring(0, 48) + "..." : text).Append('"');
                }
                else
                {
                    builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                }
                if (builder.Length > 280)
                {
                    builder.Append("...");
                    break;
                }
            }
            return builder.ToString();
        }

        #endregion

        #region Envelope

        internal static string BuildResponseBody(string requestId, GameBridgeResponse response)
        {
            if (response == null)
            {
                response = GameBridgeResponse.Error(
                    500, GameBridgeErrorCode.InternalError, "Empty response.");
            }

            var envelope = new Dictionary<string, object>
            {
                { "protocol", GameBridgeProtocol.Version },
                { "ok", response.IsSuccess },
                {
                    "requestId",
                    string.IsNullOrEmpty(requestId) ? Guid.NewGuid().ToString("N") : requestId
                },
                { "serverTimeUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) }
            };

            if (response.Meta != null)
            {
                foreach (var pair in response.Meta)
                {
                    envelope[pair.Key] = pair.Value;
                }
            }

            if (response.IsSuccess)
            {
                envelope["data"] = response.Data;
            }
            else
            {
                var error = new Dictionary<string, object>
                {
                    { "code", response.ErrorCode ?? GameBridgeErrorCode.InternalError },
                    { "message", response.ErrorMessage ?? string.Empty }
                };
                if (response.ErrorDetails != null)
                {
                    error["details"] = response.ErrorDetails;
                }
                envelope["error"] = error;
            }

            return GameBridgeJson.Serialize(envelope);
        }

        #endregion

        #region Endpoints

        private static GameBridgeResponse Index()
        {
            return GameBridgeResponse.Ok(new Dictionary<string, object>
            {
                { "name", GameBridgeProtocol.ServerName },
                { "version", GameBridgeProtocol.ServerVersion },
                { "protocol", GameBridgeProtocol.Version },
                { "readOnly", AllowedPermission == GameBridgePermission.Read },
                { "maxPermission", AllowedPermission.ToString().ToLowerInvariant() },
                { "endpoints", EndpointMap() },
                { "hint", "Start with " + GameBridgeProtocol.ApiPrefix +
                          "/health and " + GameBridgeProtocol.ApiPrefix + "/capabilities." }
            });
        }

        private static GameBridgeResponse Health()
        {
            var providers = ProviderTypes();
            var actions = ActionNames();

            var data = new Dictionary<string, object>
            {
                {
                    "server", new Dictionary<string, object>
                    {
                        { "name", GameBridgeProtocol.ServerName },
                        { "version", GameBridgeProtocol.ServerVersion },
                        { "protocol", GameBridgeProtocol.Version },
                        { "unityVersion", Application.unityVersion },
                        { "isEditor", Application.isEditor },
                        { "isPlaying", Application.isPlaying }
                    }
                },
                {
                    "transport", new Dictionary<string, object>
                    {
                        { "mode", "http" },
                        { "bind", GameBridgeProtocol.BindAddress },
                        { "port", Port },
                        { "readOnly", AllowedPermission == GameBridgePermission.Read },
                        { "maxPermission", AllowedPermission.ToString().ToLowerInvariant() },
                        { "requireToken", RequireToken },
                        { "pendingRequests", PendingRequestCount }
                    }
                },
                { "gameReady", IsGameReady() },
                {
                    "uptimeSeconds",
                    _startedUtc == default(DateTime) ? 0 : (DateTime.UtcNow - _startedUtc).TotalSeconds
                },
                { "providers", providers },
                { "providerCount", providers.Count },
                { "actions", actions },
                { "actionCount", actions.Count }
            };

            return GameBridgeResponse.Ok(data);
        }

        private static GameBridgeResponse Capabilities()
        {
            var providerList = new List<object>();
            lock (Gate)
            {
                foreach (var provider in Providers)
                {
                    var info = provider.Info;
                    if (info == null)
                    {
                        continue;
                    }

                    var fields = new List<object>();
                    foreach (var field in info.Fields)
                    {
                        var entry = new Dictionary<string, object>
                        {
                            { "name", field.Name },
                            { "type", field.Type }
                        };
                        if (!string.IsNullOrEmpty(field.Description))
                        {
                            entry["description"] = field.Description;
                        }
                        if (field.Values != null && field.Values.Length > 0)
                        {
                            entry["values"] = field.Values;
                        }
                        fields.Add(entry);
                    }

                    providerList.Add(new Dictionary<string, object>
                    {
                        { "type", info.Type },
                        { "title", info.Title },
                        { "description", info.Description },
                        { "idField", info.IdField },
                        { "queryFields", info.QueryFields ?? new List<string>() },
                        { "fields", fields },
                        { "features", info.Features ?? new List<string>() }
                    });
                }
            }

            var actionList = new List<object>();
            lock (Gate)
            {
                foreach (var action in Actions)
                {
                    if (action.Info != null)
                    {
                        actionList.Add(DescribeAction(action.Info));
                    }
                }
            }

            return GameBridgeResponse.Ok(new Dictionary<string, object>
            {
                { "protocol", GameBridgeProtocol.Version },
                {
                    "server", new Dictionary<string, object>
                    {
                        { "name", GameBridgeProtocol.ServerName },
                        { "version", GameBridgeProtocol.ServerVersion },
                        { "api", GameBridgeProtocol.ApiPrefix }
                    }
                },
                {
                    "features", new List<string>
                    {
                        "objects", "actions", "audit", "dryRun", "idempotency", "discovery", "tokenAuth"
                    }
                },
                {
                    "permissions", new Dictionary<string, object>
                    {
                        { "allowed", AllowedPermission.ToString().ToLowerInvariant() },
                        { "levels", new List<string> { "read", "write", "dangerous" } }
                    }
                },
                { "providers", providerList },
                { "actions", actionList },
                {
                    "limits", new Dictionary<string, object>
                    {
                        { "defaultLimit", GameBridgeProtocol.DefaultLimit },
                        { "maxLimit", GameBridgeProtocol.MaxLimit },
                        { "maxPendingRequests", GameBridgeProtocol.MaxPendingRequests },
                        { "mainThreadTimeoutMs", GameBridgeProtocol.MainThreadTimeoutMs },
                        { "maxBodyBytes", GameBridgeProtocol.MaxBodyBytes },
                        { "auditCapacity", GameBridgeProtocol.AuditCapacity }
                    }
                },
                { "errorCodes", GameBridgeErrorCode.All },
                { "endpoints", EndpointMap() }
            });
        }

        private static Dictionary<string, object> DescribeAction(GameBridgeActionInfo info)
        {
            var arguments = new List<object>();
            foreach (var argument in info.Arguments)
            {
                var entry = new Dictionary<string, object>
                {
                    { "name", argument.Name },
                    { "type", argument.Type },
                    { "required", argument.Required }
                };
                if (!string.IsNullOrEmpty(argument.Description))
                {
                    entry["description"] = argument.Description;
                }
                if (argument.Values != null && argument.Values.Length > 0)
                {
                    entry["values"] = argument.Values;
                }
                if (argument.DefaultValue != null)
                {
                    entry["default"] = argument.DefaultValue;
                }
                arguments.Add(entry);
            }

            return new Dictionary<string, object>
            {
                { "name", info.Name },
                { "title", info.Title },
                { "description", info.Description },
                { "permission", info.Permission.ToString().ToLowerInvariant() },
                { "supportsDryRun", info.SupportsDryRun },
                { "arguments", arguments },
                { "returns", info.Returns ?? new List<string>() }
            };
        }

        private static Dictionary<string, object> EndpointMap()
        {
            var prefix = GameBridgeProtocol.ApiPrefix;
            return new Dictionary<string, object>
            {
                { "health", prefix + "/health" },
                { "capabilities", prefix + "/capabilities" },
                { "listObjects", prefix + "/objects/{type}" },
                { "getObject", prefix + "/objects/{type}/{id}" },
                { "listActions", prefix + "/actions" },
                { "invokeAction", prefix + "/actions/{name}" },
                { "audit", prefix + "/audit" }
            };
        }

        private static GameBridgeResponse UnknownEndpoint(GameBridgeRequest request)
        {
            return GameBridgeResponse.Error(
                404,
                GameBridgeErrorCode.NotFound,
                "Unknown endpoint: " + (request != null ? request.Path : "?"));
        }

        private static GameBridgeResponse MethodNotAllowed(GameBridgeRequest request, string allow)
        {
            return GameBridgeResponse.Error(
                405,
                GameBridgeErrorCode.MethodNotAllowed,
                "Method " + (request != null ? request.Method : "?") + " is not allowed for this endpoint.",
                new Dictionary<string, object> { { "allow", allow } });
        }

        private static bool IsGet(GameBridgeRequest request)
        {
            return request != null && string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPost(GameBridgeRequest request)
        {
            return request != null && string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Lookups and helpers

        private static List<string> ProviderTypes()
        {
            var result = new List<string>();
            lock (Gate)
            {
                foreach (var provider in Providers)
                {
                    var info = provider.Info;
                    if (info != null)
                    {
                        result.Add(info.Type);
                    }
                }
            }
            return result;
        }

        private static List<string> ActionNames()
        {
            var result = new List<string>();
            lock (Gate)
            {
                foreach (var action in Actions)
                {
                    var info = action.Info;
                    if (info != null)
                    {
                        result.Add(info.Name);
                    }
                }
            }
            return result;
        }

        private static IGameBridgeProvider FindProvider(string type)
        {
            if (string.IsNullOrEmpty(type))
            {
                return null;
            }

            lock (Gate)
            {
                foreach (var provider in Providers)
                {
                    var info = provider.Info;
                    if (info != null &&
                        string.Equals(info.Type, type, StringComparison.OrdinalIgnoreCase))
                    {
                        return provider;
                    }
                }
            }
            return null;
        }

        private static IGameBridgeAction FindAction(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            lock (Gate)
            {
                foreach (var action in Actions)
                {
                    var info = action.Info;
                    if (info != null &&
                        string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return action;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Checks the request against the action's declared argument contract.
        /// Unknown keys are tolerated so adapters can evolve without breaking clients.
        /// </summary>
        private static List<string> ValidateArguments(
            GameBridgeActionInfo info, Dictionary<string, object> argsObject)
        {
            var errors = new List<string>();
            if (info == null || info.Arguments == null)
            {
                return errors;
            }

            foreach (var argument in info.Arguments)
            {
                object raw = null;
                var present = argsObject != null && argsObject.TryGetValue(argument.Name, out raw) && raw != null;

                if (!present)
                {
                    if (argument.Required)
                    {
                        errors.Add("Missing required argument '" + argument.Name + "' (" + argument.Type + ").");
                    }
                    continue;
                }

                switch (argument.Type)
                {
                    case GameBridgeFieldType.Int:
                    case GameBridgeFieldType.Long:
                        if (!IsLongLike(raw))
                        {
                            errors.Add("Argument '" + argument.Name + "' must be an integer.");
                        }
                        break;
                    case GameBridgeFieldType.Float:
                        if (!IsDoubleLike(raw))
                        {
                            errors.Add("Argument '" + argument.Name + "' must be a number.");
                        }
                        break;
                    case GameBridgeFieldType.Bool:
                        if (!(raw is bool) && !(raw is string))
                        {
                            errors.Add("Argument '" + argument.Name + "' must be a boolean.");
                        }
                        break;
                    case GameBridgeFieldType.Enum:
                        if (argument.Values != null && argument.Values.Length > 0)
                        {
                            var text = Convert.ToString(raw, CultureInfo.InvariantCulture);
                            var matched = false;
                            for (int i = 0; i < argument.Values.Length; i++)
                            {
                                if (string.Equals(argument.Values[i], text, StringComparison.OrdinalIgnoreCase))
                                {
                                    matched = true;
                                    break;
                                }
                            }
                            if (!matched)
                            {
                                errors.Add("Argument '" + argument.Name + "' must be one of: " +
                                           string.Join(", ", argument.Values) + ".");
                            }
                        }
                        break;
                }
            }

            return errors;
        }

        private static bool IsLongLike(object value)
        {
            if (value is long || value is int || value is short || value is byte ||
                value is uint || value is ulong || value is ushort || value is sbyte)
            {
                return true;
            }
            if (value is double || value is float || value is decimal)
            {
                return true;
            }
            var text = value as string;
            long parsed;
            return text != null && long.TryParse(text, NumberStyles.Integer,
                       CultureInfo.InvariantCulture, out parsed);
        }

        private static bool IsDoubleLike(object value)
        {
            if (value is long || value is int || value is short || value is byte ||
                value is uint || value is ulong || value is ushort || value is sbyte ||
                value is double || value is float || value is decimal)
            {
                return true;
            }
            var text = value as string;
            double parsed;
            return text != null && double.TryParse(text, NumberStyles.Float,
                       CultureInfo.InvariantCulture, out parsed);
        }

        private static bool GameBridgeArgsToBool(object value, bool fallback)
        {
            if (value is bool)
            {
                return (bool)value;
            }
            var text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(text))
            {
                return fallback;
            }
            return GameBridgeRequest.ParseBool(text, true);
        }

        private static bool TryParsePermission(string value, out GameBridgePermission permission)
        {
            permission = GameBridgePermission.Write;
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            switch (value.Trim().ToLowerInvariant())
            {
                case "read":
                case "readonly":
                    permission = GameBridgePermission.Read;
                    return true;
                case "write":
                    permission = GameBridgePermission.Write;
                    return true;
                case "dangerous":
                case "all":
                    permission = GameBridgePermission.Dangerous;
                    return true;
                default:
                    return false;
            }
        }

        private static void EnsureBuiltins()
        {
            if (_builtinsRegistered)
            {
                return;
            }
            _builtinsRegistered = true;
            GameBridgeBuiltins.RegisterAll();
        }

        #endregion

        #region Ports and discovery

        private static List<int> BuildPortCandidates(int requested)
        {
            var candidates = new List<int>();

            if (requested > 0 && requested <= 65535)
            {
                candidates.Add(requested);
            }
            else
            {
                var preferred = ResolvePreferredPort();
                candidates.Add(preferred);
            }

            if (candidates[0] != GameBridgeProtocol.DefaultPort)
            {
                candidates.Add(GameBridgeProtocol.DefaultPort);
            }
            for (int i = 1; i < GameBridgeProtocol.PortProbeCount; i++)
            {
                candidates.Add(GameBridgeProtocol.DefaultPort + i);
            }

            // 0 = let the OS assign a free port, so a second editor always gets one.
            candidates.Add(0);
            return candidates;
        }

        private static int ResolvePreferredPort()
        {
            var environmentPort = Environment.GetEnvironmentVariable(GameBridgeProtocol.PortEnvVar);
            int parsed;
            if (int.TryParse(environmentPort, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out parsed) && parsed > 0 && parsed <= 65535)
            {
                return parsed;
            }

            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                const string prefix = "--game-bridge-port=";
                if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(args[i].Substring(prefix.Length), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out parsed) && parsed > 0 && parsed <= 65535)
                    {
                        return parsed;
                    }
                }
                else if (string.Equals(args[i], "--game-bridge-port", StringComparison.OrdinalIgnoreCase) &&
                         i + 1 < args.Length)
                {
                    if (int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out parsed) && parsed > 0 && parsed <= 65535)
                    {
                        return parsed;
                    }
                }
            }

            return GameBridgeProtocol.DefaultPort;
        }

        private static void WriteDiscovery()
        {
            DiscoveryFilePath = null;
            if (!WriteDiscoveryFile)
            {
                return;
            }

            var payload = new Dictionary<string, object>
            {
                { "protocol", GameBridgeProtocol.Version },
                { "serverVersion", GameBridgeProtocol.ServerVersion },
                { "api", GameBridgeProtocol.ApiPrefix },
                { "port", Port },
                { "bind", GameBridgeProtocol.BindAddress },
                { "pid", System.Diagnostics.Process.GetCurrentProcess().Id },
                { "productName", SafeProductName() },
                { "companyName", Application.companyName },
                { "unityVersion", Application.unityVersion },
                { "isEditor", Application.isEditor },
                { "isPlaying", Application.isPlaying },
                { "maxPermission", AllowedPermission.ToString().ToLowerInvariant() },
                { "requireToken", RequireToken },
                { "startedUtc", _startedUtc.ToString("o", CultureInfo.InvariantCulture) },
                { "providers", ProviderTypes() },
                { "actions", ActionNames() },
                { "endpoints", EndpointMap() }
            };

            var json = GameBridgeJson.Serialize(payload);

            var paths = new List<string>();
            try
            {
                paths.Add(Path.Combine(Application.persistentDataPath, GameBridgeProtocol.DiscoveryFileName));
            }
            catch
            {
                // persistentDataPath can throw on some platforms; the Library copy still works.
            }

            var libraryPath = TryGetLibraryPath();
            if (libraryPath != null)
            {
                paths.Add(libraryPath);
            }

            string written = null;
            foreach (var path in paths)
            {
                try
                {
                    var directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    File.WriteAllText(path, json, new UTF8Encoding(false));
                    OwnedDiscovery.Add(path);
                    LastDiscovery = json;
                    if (written == null)
                    {
                        written = path;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[GameBridge] Could not write discovery file '" + path + "': " + ex.Message);
                }
            }

            DiscoveryFilePath = written;
        }

        private static string TryGetLibraryPath()
        {
#if UNITY_EDITOR
            try
            {
                var assets = Application.dataPath;
                var projectRoot = Directory.GetParent(assets);
                if (projectRoot == null)
                {
                    return null;
                }
                var library = Path.Combine(projectRoot.FullName, "Library");
                if (!Directory.Exists(library))
                {
                    return null;
                }
                return Path.Combine(library, "GameBridge.json");
            }
            catch
            {
                return null;
            }
#else
            return null;
#endif
        }

        private static void DeleteDiscovery()
        {
            // Never delete an unrelated discovery file on startup.
            foreach (var path in OwnedDiscovery)
            {
                try
                {
                    if (File.Exists(path) && File.ReadAllText(path) == LastDiscovery)
                        File.Delete(path);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            OwnedDiscovery.Clear();
            DiscoveryFilePath = null;
            LastDiscovery = null;
        }
        private static readonly List<string> OwnedDiscovery = new List<string>();
        private static string LastDiscovery;

        private static string SafeProductName()
        {
            try
            {
                return Application.productName;
            }
            catch
            {
                return null;
            }
        }

        #endregion
    }
}
