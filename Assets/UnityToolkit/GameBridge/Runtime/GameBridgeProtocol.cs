using System;
using System.Collections.Generic;
using System.Globalization;

namespace GameBridgeRuntime
{
    /// <summary>
    /// Wire-protocol constants for GameBridge.
    /// The version string is reported in every response envelope; see
    /// Docs/GameBridge.md for the compatibility rules.
    /// </summary>
    public static class GameBridgeProtocol
    {
        /// <summary>Full protocol identifier, reported in every response.</summary>
        public const string Version = "game-bridge/1.1";

        /// <summary>URL prefix. A major protocol change gets a new prefix.</summary>
        public const string ApiPrefix = "/v1";

        public const string ServerName = "GameBridge";
        public const string ServerVersion = "1.1.0";

        /// <summary>The bridge only ever binds to loopback.</summary>
        public const string BindAddress = "127.0.0.1";

        public const int DefaultPort = 17890;

        /// <summary>How many consecutive ports to probe before falling back to an ephemeral one.</summary>
        public const int PortProbeCount = 10;

        public const int DefaultLimit = 50;
        public const int MaxLimit = 500;

        /// <summary>Upper bound on requests waiting for the main thread. Excess is rejected with 503.</summary>
        public const int MaxPendingRequests = 128;

        /// <summary>How long a connection waits for the main thread before it gets a 503.</summary>
        public const int MainThreadTimeoutMs = 5000;

        /// <summary>How many requests the main thread drains per frame.</summary>
        public const int RequestsPerFrame = 16;

        /// <summary>Concurrent HTTP connections handled at once (the rest queue in the OS backlog).</summary>
        public const int MaxConcurrentConnections = 8;

        public const int MaxHeaderBytes = 16 * 1024;
        public const int MaxBodyBytes = 256 * 1024;

        public const int IdempotencyCapacity = 256;
        public const double IdempotencyTtlSeconds = 600;

        public const int AuditCapacity = 200;

        /// <summary>Name of the discovery file written next to the player data.</summary>
        public const string DiscoveryFileName = "gamebridge.json";

        /// <summary>Environment variable that disables the bridge entirely when set to "1".</summary>
        public const string DisableEnvVar = "GAME_BRIDGE_DISABLE";

        /// <summary>Environment variable that overrides the port.</summary>
        public const string PortEnvVar = "GAME_BRIDGE_PORT";

        /// <summary>Optional preset token. If unset, a session token is generated on start.</summary>
        public const string TokenEnvVar = "GAME_BRIDGE_TOKEN";
    }

    /// <summary>
    /// Operation risk level. The bridge refuses anything above the configured ceiling,
    /// so an agent cannot silently do damage it was not allowed to do.
    /// </summary>
    public enum GameBridgePermission
    {
        /// <summary>Reads state only. Always allowed.</summary>
        Read = 0,

        /// <summary>Mutates runtime state, normally recoverable (move a role, set time scale).</summary>
        Write = 1,

        /// <summary>Can destroy progress (save/load, wipe, end battles). Requires explicit opt-in.</summary>
        Dangerous = 2
    }

    /// <summary>
    /// Canonical error codes. Clients should branch on these, never on the message text.
    /// </summary>
    public static class GameBridgeErrorCode
    {
        public const string BadRequest = "bad_request";
        public const string InvalidArgument = "invalid_argument";
        public const string NotFound = "not_found";
        public const string ProviderNotFound = "provider_not_found";
        public const string ObjectNotFound = "object_not_found";
        public const string ActionNotFound = "action_not_found";
        public const string MethodNotAllowed = "method_not_allowed";
        public const string PermissionDenied = "permission_denied";
        public const string Unauthorized = "unauthorized";
        public const string IdempotencyConflict = "idempotency_conflict";
        public const string GameNotReady = "game_not_ready";
        public const string ProviderError = "provider_error";
        public const string ActionError = "action_error";
        public const string MainThreadTimeout = "main_thread_timeout";
        public const string ServerBusy = "server_busy";
        public const string PayloadTooLarge = "payload_too_large";
        public const string InternalError = "internal_error";

        /// <summary>Every code above, for /v1/capabilities. Keep in sync when adding one.</summary>
        public static readonly string[] All =
        {
            BadRequest, InvalidArgument, NotFound, ProviderNotFound, ObjectNotFound,
            ActionNotFound, MethodNotAllowed, PermissionDenied, Unauthorized,
            IdempotencyConflict, GameNotReady, ProviderError, ActionError,
            MainThreadTimeout, ServerBusy, PayloadTooLarge, InternalError
        };
    }

    /// <summary>
    /// Field type names used by provider schemas. Deliberately a small, fixed set so
    /// an agent can reason about them without a JSON-Schema implementation.
    /// </summary>
    public static class GameBridgeFieldType
    {
        public const string String = "string";
        public const string Int = "int";
        public const string Long = "long";
        public const string Float = "float";
        public const string Bool = "bool";
        public const string Enum = "enum";
        public const string Vector3 = "vector3";
        public const string Object = "object";
        public const string Array = "array";
        public const string Null = "null";
    }

    /// <summary>
    /// Thrown by a provider or action when the game has not finished loading.
    /// Mapped to HTTP 503 with code <see cref="GameBridgeErrorCode.GameNotReady"/>.
    /// </summary>
    public sealed class GameBridgeNotReadyException : Exception
    {
        public GameBridgeNotReadyException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Raised by an action to reject a request with a specific status/code,
    /// e.g. permission or validation problems that the core cannot know about.
    /// </summary>
    public sealed class GameBridgeActionException : Exception
    {
        public int StatusCode { get; private set; }
        public string Code { get; private set; }
        public object Details { get; private set; }

        public GameBridgeActionException(int statusCode, string code, string message, object details = null)
            : base(message)
        {
            StatusCode = statusCode;
            Code = code;
            Details = details;
        }

        public static GameBridgeActionException InvalidArgument(string message, object details = null)
        {
            return new GameBridgeActionException(400, GameBridgeErrorCode.InvalidArgument, message, details);
        }

        public static GameBridgeActionException Denied(string message)
        {
            return new GameBridgeActionException(403, GameBridgeErrorCode.PermissionDenied, message);
        }
    }

    /// <summary>
    /// A decoded protocol request.
    /// </summary>
    public sealed class GameBridgeRequest
    {
        public string Method { get; internal set; }
        public string Path { get; internal set; }
        public string QueryString { get; internal set; }
        public string Body { get; internal set; }
        public string RemoteEndPoint { get; internal set; }
        public string RequestId { get; internal set; }

        /// <summary>Parsed <c>X-Game-Bridge-Token</c> header, when present.</summary>
        public string Token { get; internal set; }

        /// <summary>Parsed <c>X-Idempotency-Key</c> header, when present.</summary>
        public string IdempotencyKeyHeader { get; internal set; }

        /// <summary>
        /// Unescaped path segments. The server decodes each segment separately so an
        /// encoded slash (%2F) inside an id can never be mistaken for a separator.
        /// </summary>
        public string[] Segments { get; internal set; }

        private Dictionary<string, string> _query;
        private object _parsedBody;
        private bool _bodyParsed;
        private string _bodyError;

        public Dictionary<string, string> Query
        {
            get
            {
                if (_query == null)
                {
                    _query = ParseQuery(QueryString);
                }
                return _query;
            }
        }

        /// <summary>
        /// Parses the request body as JSON. Returns null when the body is empty;
        /// sets <paramref name="error"/> when the body is present but malformed.
        /// </summary>
        public object TryGetJsonBody(out string error)
        {
            if (!_bodyParsed)
            {
                _bodyParsed = true;
                if (string.IsNullOrEmpty(Body))
                {
                    _parsedBody = null;
                    _bodyError = null;
                }
                else
                {
                    try
                    {
                        _parsedBody = GameBridgeJson.Parse(Body);
                        _bodyError = null;
                    }
                    catch (Exception ex)
                    {
                        _parsedBody = null;
                        _bodyError = "Malformed JSON body: " + ex.Message;
                    }
                }
            }

            error = _bodyError;
            return _parsedBody;
        }

        public bool TryGetQuery(string key, out string value)
        {
            return Query.TryGetValue(key, out value);
        }

        public string GetQuery(string key, string fallback = null)
        {
            string value;
            return Query.TryGetValue(key, out value) ? value : fallback;
        }

        public int GetQueryInt(string key, int fallback)
        {
            string value;
            int result;
            if (Query.TryGetValue(key, out value) &&
                int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return fallback;
        }

        public long GetQueryLong(string key, long fallback)
        {
            string value;
            long result;
            if (Query.TryGetValue(key, out value) &&
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return fallback;
        }

        public bool GetQueryBool(string key, bool fallback)
        {
            string value;
            if (!Query.TryGetValue(key, out value))
            {
                return fallback;
            }
            return ParseBool(value, true);
        }

        internal static bool ParseBool(string value, bool emptyMeansTrue)
        {
            if (value == null)
            {
                return false;
            }
            if (value.Length == 0)
            {
                return emptyMeansTrue;
            }

            value = value.Trim().ToLowerInvariant();
            return value == "1" || value == "true" || value == "yes" || value == "on";
        }

        internal static Dictionary<string, string> ParseQuery(string queryString)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(queryString))
            {
                return result;
            }

            var parts = queryString.Split('&');
            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part))
                {
                    continue;
                }

                var separator = part.IndexOf('=');
                var rawKey = separator >= 0 ? part.Substring(0, separator) : part;
                var rawValue = separator >= 0 ? part.Substring(separator + 1) : string.Empty;
                var key = Decode(rawKey);
                var value = Decode(rawValue);
                if (!string.IsNullOrEmpty(key))
                {
                    result[key] = value;
                }
            }
            return result;
        }

        private static string Decode(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            try
            {
                return Uri.UnescapeDataString(value.Replace("+", " "));
            }
            catch
            {
                return value;
            }
        }
    }

    /// <summary>
    /// A protocol response before the standard envelope is applied.
    /// </summary>
    public sealed class GameBridgeResponse
    {
        public int StatusCode { get; private set; }
        public object Data { get; private set; }
        public string ErrorCode { get; private set; }
        public string ErrorMessage { get; private set; }
        public object ErrorDetails { get; private set; }

        /// <summary>Extra top-level envelope keys (e.g. <c>dryRun</c>, <c>idempotent</c>).</summary>
        public Dictionary<string, object> Meta { get; private set; }

        public bool IsSuccess
        {
            get { return StatusCode < 400; }
        }

        private GameBridgeResponse(int statusCode, object data, string errorCode, string errorMessage, object errorDetails)
        {
            StatusCode = statusCode;
            Data = data;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
            ErrorDetails = errorDetails;
        }

        public static GameBridgeResponse Ok(object data)
        {
            return new GameBridgeResponse(200, data, null, null, null);
        }

        public static GameBridgeResponse Ok(object data, Dictionary<string, object> meta)
        {
            var response = new GameBridgeResponse(200, data, null, null, null);
            response.Meta = meta;
            return response;
        }

        public static GameBridgeResponse Error(int statusCode, string code, string message, object details = null)
        {
            return new GameBridgeResponse(statusCode, null, code, message, details);
        }
    }

    /// <summary>
    /// One field of a provider object, as advertised by /v1/capabilities.
    /// </summary>
    public sealed class GameBridgeFieldInfo
    {
        public string Name = string.Empty;
        public string Type = GameBridgeFieldType.String;
        public string Description;
        public string[] Values;

        public GameBridgeFieldInfo()
        {
        }

        public GameBridgeFieldInfo(string name, string type, string description = null)
        {
            Name = name;
            Type = type;
            Description = description;
        }

        public GameBridgeFieldInfo WithValues(IEnumerable<string> values)
        {
            if (values == null)
            {
                Values = null;
            }
            else
            {
                var list = new List<string>();
                foreach (var value in values)
                {
                    list.Add(value);
                }
                Values = list.ToArray();
            }
            if (Values != null && Values.Length > 0)
            {
                Type = GameBridgeFieldType.Enum;
            }
            return this;
        }
    }

    /// <summary>
    /// Adapter metadata, surfaced by /v1/capabilities.
    /// </summary>
    public sealed class GameBridgeProviderInfo
    {
        public string Type = string.Empty;
        public string Title = string.Empty;
        public string Description = string.Empty;
        public string IdField = "id";
        public List<string> QueryFields = new List<string>();
        public List<GameBridgeFieldInfo> Fields = new List<GameBridgeFieldInfo>();
        public List<string> Features = new List<string> { "list", "get" };

        /// <summary>Convenience for adapters; the field type defaults to string.</summary>
        public GameBridgeProviderInfo Field(string name, string type = GameBridgeFieldType.String, string description = null)
        {
            Fields.Add(new GameBridgeFieldInfo(name, type, description));
            return this;
        }

        /// <summary>Declares an enum field together with its legal values.</summary>
        public GameBridgeProviderInfo EnumField(string name, IEnumerable<string> values, string description = null)
        {
            Fields.Add(new GameBridgeFieldInfo(name, GameBridgeFieldType.Enum, description).WithValues(values));
            return this;
        }
    }

    /// <summary>
    /// Provider query values plus the protocol's common pagination fields.
    /// Unknown query keys are preserved for the provider.
    /// </summary>
    public sealed class GameBridgeQuery
    {
        private readonly Dictionary<string, string> _values;

        public int Limit { get; private set; }
        public int Offset { get; private set; }

        public GameBridgeQuery(Dictionary<string, string> values, int limit, int offset)
        {
            _values = values ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Limit = limit;
            Offset = offset;
        }

        public bool TryGet(string key, out string value)
        {
            return _values.TryGetValue(key, out value);
        }

        public string Get(string key, string fallback = null)
        {
            string value;
            return _values.TryGetValue(key, out value) ? value : fallback;
        }

        public int GetInt(string key, int fallback)
        {
            string value;
            int result;
            if (_values.TryGetValue(key, out value) &&
                int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return fallback;
        }

        public long GetLong(string key, long fallback)
        {
            string value;
            long result;
            if (_values.TryGetValue(key, out value) &&
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return fallback;
        }

        public bool GetBool(string key, bool fallback)
        {
            string value;
            if (!_values.TryGetValue(key, out value))
            {
                return fallback;
            }
            return GameBridgeRequest.ParseBool(value, true);
        }
    }

    /// <summary>
    /// Flat, typed argument bag for actions. Values come from a JSON object body
    /// and are validated here so adapters never need to parse strings themselves.
    /// </summary>
    public sealed class GameBridgeArgs
    {
        private readonly Dictionary<string, object> _values;
        private readonly List<string> _errors = new List<string>();

        public GameBridgeArgs(Dictionary<string, object> values)
        {
            _values = values ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        public static readonly GameBridgeArgs Empty =
            new GameBridgeArgs(new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase));

        /// <summary>Validation errors accumulated while reading required arguments.</summary>
        public IList<string> Errors
        {
            get { return _errors; }
        }

        public bool HasErrors
        {
            get { return _errors.Count > 0; }
        }

        public int Count
        {
            get { return _values.Count; }
        }

        public IEnumerable<string> Keys
        {
            get { return _values.Keys; }
        }

        public bool Has(string key)
        {
            object value;
            return _values.TryGetValue(key, out value) && value != null;
        }

        public bool TryGet(string key, out object value)
        {
            return _values.TryGetValue(key, out value);
        }

        public string GetString(string key, string fallback = null)
        {
            object value;
            if (!_values.TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }
            var text = value as string;
            return text ?? Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        public string RequireString(string key)
        {
            var value = GetString(key);
            if (string.IsNullOrEmpty(value))
            {
                _errors.Add("Missing required string argument '" + key + "'.");
            }
            return value;
        }

        public int GetInt(string key, int fallback)
        {
            long parsed;
            return TryGetLong(key, out parsed) ? (int)parsed : fallback;
        }

        public int RequireInt(string key)
        {
            long parsed;
            if (!TryGetLong(key, out parsed))
            {
                _errors.Add("Missing required integer argument '" + key + "'.");
                return 0;
            }
            return (int)parsed;
        }

        public long GetLong(string key, long fallback)
        {
            long parsed;
            return TryGetLong(key, out parsed) ? parsed : fallback;
        }

        public long RequireLong(string key)
        {
            long parsed;
            if (!TryGetLong(key, out parsed))
            {
                _errors.Add("Missing required integer argument '" + key + "'.");
                return 0;
            }
            return parsed;
        }

        public float GetFloat(string key, float fallback)
        {
            double parsed;
            return TryGetDouble(key, out parsed) ? (float)parsed : fallback;
        }

        public float RequireFloat(string key)
        {
            double parsed;
            if (!TryGetDouble(key, out parsed))
            {
                _errors.Add("Missing required number argument '" + key + "'.");
                return 0f;
            }
            return (float)parsed;
        }

        public bool GetBool(string key, bool fallback)
        {
            object value;
            if (!_values.TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }
            if (value is bool)
            {
                return (bool)value;
            }
            return GameBridgeRequest.ParseBool(GetString(key), true);
        }

        public bool RequireBool(string key)
        {
            object value;
            if (!_values.TryGetValue(key, out value) || value == null)
            {
                _errors.Add("Missing required boolean argument '" + key + "'.");
                return false;
            }
            return GetBool(key, false);
        }

        private bool TryGetLong(string key, out long result)
        {
            result = 0;
            object value;
            if (!_values.TryGetValue(key, out value) || value == null)
            {
                return false;
            }

            switch (Type.GetTypeCode(value.GetType()))
            {
                case TypeCode.Int64:
                    result = (long)value;
                    return true;
                case TypeCode.Int32:
                    result = (int)value;
                    return true;
                case TypeCode.Double:
                case TypeCode.Single:
                case TypeCode.Decimal:
                    result = (long)Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    return true;
                case TypeCode.String:
                    return long.TryParse((string)value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out result);
                default:
                    return false;
            }
        }

        private bool TryGetDouble(string key, out double result)
        {
            result = 0;
            object value;
            if (!_values.TryGetValue(key, out value) || value == null)
            {
                return false;
            }

            switch (Type.GetTypeCode(value.GetType()))
            {
                case TypeCode.Double:
                    result = (double)value;
                    return true;
                case TypeCode.Int64:
                    result = (long)value;
                    return true;
                case TypeCode.Int32:
                    result = (int)value;
                    return true;
                case TypeCode.Single:
                case TypeCode.Decimal:
                    result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    return true;
                case TypeCode.String:
                    return double.TryParse((string)value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out result);
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// One page of provider objects.
    /// </summary>
    public sealed class GameBridgePage
    {
        public List<object> Items = new List<object>();
        public int Total;
    }

    /// <summary>
    /// Implement this in a project-specific adapter. The core has no game-type references.
    /// </summary>
    public interface IGameBridgeProvider
    {
        GameBridgeProviderInfo Info { get; }
        bool TryGet(string id, out object value);
        GameBridgePage List(GameBridgeQuery query);
    }

    /// <summary>
    /// Declares one argument of an action.
    /// </summary>
    public sealed class GameBridgeActionArgument
    {
        public string Name = string.Empty;
        public string Type = GameBridgeFieldType.String;
        public bool Required;
        public string Description;
        public object DefaultValue;
        public string[] Values;

        public GameBridgeActionArgument()
        {
        }

        public GameBridgeActionArgument(string name, string type, bool required, string description = null)
        {
            Name = name;
            Type = type;
            Required = required;
            Description = description;
        }

        public GameBridgeActionArgument WithValues(IEnumerable<string> values)
        {
            var list = new List<string>();
            if (values != null)
            {
                foreach (var value in values)
                {
                    list.Add(value);
                }
            }
            Values = list.ToArray();
            if (Values.Length > 0)
            {
                Type = GameBridgeFieldType.Enum;
            }
            return this;
        }
    }

    /// <summary>
    /// Adapter metadata for one action, surfaced by /v1/capabilities and GET /v1/actions.
    /// </summary>
    public sealed class GameBridgeActionInfo
    {
        public string Name = string.Empty;
        public string Title = string.Empty;
        public string Description = string.Empty;
        public GameBridgePermission Permission = GameBridgePermission.Write;

        /// <summary>True when the action can report what it would do without doing it.</summary>
        public bool SupportsDryRun = true;

        public List<GameBridgeActionArgument> Arguments = new List<GameBridgeActionArgument>();

        /// <summary>Field names of the returned data object, for documentation.</summary>
        public List<string> Returns = new List<string>();

        public GameBridgeActionInfo()
        {
        }

        public GameBridgeActionInfo(string name, string title, GameBridgePermission permission, string description = null)
        {
            Name = name;
            Title = title;
            Permission = permission;
            Description = description;
        }

        public GameBridgeActionInfo Arg(string name, string type, bool required, string description = null)
        {
            Arguments.Add(new GameBridgeActionArgument(name, type, required, description));
            return this;
        }

        public GameBridgeActionInfo Returns_Field(string name)
        {
            Returns.Add(name);
            return this;
        }
    }

    /// <summary>
    /// Everything an action needs to run. Created by the core, never by the adapter.
    /// </summary>
    public sealed class GameBridgeActionContext
    {
        public GameBridgeRequest Request { get; internal set; }
        public GameBridgeArgs Args { get; internal set; }
        public bool DryRun { get; internal set; }
        public string IdempotencyKey { get; internal set; }
        public GameBridgePermission Permission { get; internal set; }
        public string RequestId { get; internal set; }
    }

    /// <summary>
    /// Implement this in a project-specific adapter to expose a write operation.
    /// </summary>
    public interface IGameBridgeAction
    {
        GameBridgeActionInfo Info { get; }

        /// <summary>
        /// Performs the operation and returns the data object for the response.
        /// When <see cref="GameBridgeActionContext.DryRun"/> is set, the action must
        /// NOT mutate anything and should return what it would have done.
        /// Throw <see cref="GameBridgeActionException"/> to reject the request.
        /// </summary>
        object Invoke(GameBridgeActionContext context);
    }

    /// <summary>
    /// One entry of the in-memory audit log exposed by /v1/audit.
    /// </summary>
    public sealed class GameBridgeAuditEntry
    {
        public long Sequence;
        public string TimeUtc;
        public string Action;
        public string Permission;
        public bool DryRun;
        public bool Ok;
        public string ErrorCode;
        public double DurationMs;
        public string RemoteEndPoint;
        public string RequestId;
        public string Summary;
    }
}
