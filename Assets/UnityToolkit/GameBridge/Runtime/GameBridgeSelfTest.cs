#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GameBridgeRuntime
{
    /// <summary>
    /// Protocol conformance self-test. Runs entirely through the dispatcher, so it
    /// needs no Play Mode, no sockets and no game state. Call it from the editor:
    ///
    ///   Debug.Log(GameBridgeRuntime.GameBridgeSelfTest.Run());
    ///
    /// The result is a human-readable report plus a machine-readable summary line.
    /// </summary>
    public static class GameBridgeSelfTest
    {
        private static readonly List<string> Lines = new List<string>();
        private static int _passed;
        private static int _failed;

        public static string Run()
        {
            if (GameBridge.IsRunning || UnityEngine.Application.isPlaying)
                throw new InvalidOperationException("Stop play mode before running the bridge protocol tests.");
            var before = GameBridge.AllowedPermission;
            var require = GameBridge.RequireToken;
            try
            {
                // Offline direct dispatcher only. No listening socket during self-test.
                GameBridge.RequireToken = false;
                GameBridge.AllowedPermission = GameBridgePermission.Write;
                return RunOffline();
            }
            finally
            {
                GameBridge.AllowedPermission = before;
                GameBridge.RequireToken = require;
            }
        }

        static string RunOffline()
        {
            Lines.Clear();
            _passed = 0;
            _failed = 0;

            Lines.Add("GameBridge self-test - protocol " + GameBridgeProtocol.Version);

            TestRouting();
            TestProviderErrors();
            TestActions();
            TestArgumentValidation();
            TestPermissionGate();
            TestIdempotency();
            TestTokenAuth();
            TestAudit();
            TestJson();

            Lines.Add(string.Empty);
            Lines.Add("RESULT: " + _passed + " passed, " + _failed + " failed");

            var builder = new StringBuilder();
            foreach (var line in Lines)
            {
                builder.AppendLine(line);
            }
            return builder.ToString();
        }

        #region Test groups

        private static void TestRouting()
        {
            var index = Dispatch("GET", "/");
            Expect("index 200", index.StatusCode == 200, "got " + index.StatusCode);

            var health = Dispatch("GET", "/v1/health");
            var healthData = AsDictionary(health.Data);
            Expect("health 200", health.StatusCode == 200, "got " + health.StatusCode);
            Expect("health reports protocol",
                healthData != null &&
                string.Equals(Convert.ToString(Get(healthData, "server") == null
                        ? null
                        : Get(AsDictionary(Get(healthData, "server")), "protocol")),
                    GameBridgeProtocol.Version, StringComparison.Ordinal),
                "protocol mismatch");

            var capabilities = Dispatch("GET", "/v1/capabilities");
            var capsData = AsDictionary(capabilities.Data);
            Expect("capabilities 200", capabilities.StatusCode == 200, "got " + capabilities.StatusCode);
            Expect("capabilities lists error codes",
                capsData != null && Get(capsData, "errorCodes") is Array &&
                ((Array)Get(capsData, "errorCodes")).Length > 0,
                "errorCodes missing");
            Expect("capabilities lists actions",
                capsData != null && Get(capsData, "actions") is List<object> &&
                ((List<object>)Get(capsData, "actions")).Count > 0,
                "no actions advertised");

            var actionsList = Dispatch("GET", "/v1/actions");
            Expect("actions list 200", actionsList.StatusCode == 200, "got " + actionsList.StatusCode);

            var wrongMethod = Dispatch("POST", "/v1/health");
            Expect("health rejects POST with 405",
                wrongMethod.StatusCode == 405 &&
                wrongMethod.ErrorCode == GameBridgeErrorCode.MethodNotAllowed,
                "got " + wrongMethod.StatusCode + "/" + wrongMethod.ErrorCode);

            var unknown = Dispatch("GET", "/v1/nope");
            Expect("unknown endpoint 404",
                unknown.StatusCode == 404 && unknown.ErrorCode == GameBridgeErrorCode.NotFound,
                "got " + unknown.StatusCode + "/" + unknown.ErrorCode);
        }

        private static void TestProviderErrors()
        {
            var missingProvider = Dispatch("GET", "/v1/objects/definitely-not-a-type");
            Expect("unknown provider 404",
                missingProvider.StatusCode == 404 &&
                missingProvider.ErrorCode == GameBridgeErrorCode.ProviderNotFound,
                "got " + missingProvider.StatusCode + "/" + missingProvider.ErrorCode);

            // Provider presence depends on whether the game adapters registered,
            // which only happens in Play Mode. Accept either outcome.
            var byId = Dispatch("GET", "/v1/objects/role/123");
            var ok = byId.StatusCode == 404 || byId.StatusCode == 503 || byId.StatusCode == 200;
            Expect("object lookup answers deterministically", ok, "got " + byId.StatusCode);
        }

        private static void TestActions()
        {
            var echo = Dispatch("POST", "/v1/actions/bridge.echo",
                "{\"args\":{\"alpha\":1,\"beta\":\"two\"}}");
            var echoData = AsDictionary(echo.Data);
            Expect("echo 200", echo.StatusCode == 200, "got " + echo.StatusCode);
            var echoed = echoData != null ? AsDictionary(Get(echoData, "echo")) : null;
            Expect("echo returns arguments",
                echoed != null && Convert.ToInt64(Get(echoed, "alpha"), CultureInfo.InvariantCulture) == 1,
                "alpha missing");

            var dryRun = Dispatch("POST", "/v1/actions/bridge.echo?dryRun=1", "{\"args\":{}}");
            Expect("dryRun flag surfaces in meta",
                dryRun.StatusCode == 200 && dryRun.Meta != null &&
                dryRun.Meta.ContainsKey("dryRun") && (bool)dryRun.Meta["dryRun"],
                "dryRun meta missing");

            var missingAction = Dispatch("POST", "/v1/actions/not.an.action", "{}");
            Expect("unknown action 404",
                missingAction.StatusCode == 404 &&
                missingAction.ErrorCode == GameBridgeErrorCode.ActionNotFound,
                "got " + missingAction.StatusCode + "/" + missingAction.ErrorCode);

            var getOnAction = Dispatch("GET", "/v1/actions/bridge.echo");
            Expect("action endpoint requires POST",
                getOnAction.StatusCode == 405,
                "got " + getOnAction.StatusCode);

            // time.setScale mutates a global, so restore it afterwards.
            var previousScale = UnityEngine.Time.timeScale;
            try
            {
                var setScale = Dispatch("POST", "/v1/actions/time.setScale", "{\"args\":{\"scale\":2}}");
                Expect("time.setScale 200", setScale.StatusCode == 200, "got " + setScale.StatusCode);
                Expect("time.setScale applied",
                    Math.Abs(UnityEngine.Time.timeScale - 2f) < 0.001f,
                    "timeScale is " + UnityEngine.Time.timeScale);

                var dryRunScale = Dispatch("POST", "/v1/actions/time.setScale",
                    "{\"args\":{\"scale\":3},\"dryRun\":true}");
                Expect("time.setScale dryRun does not mutate",
                    dryRunScale.StatusCode == 200 &&
                    Math.Abs(UnityEngine.Time.timeScale - 2f) < 0.001f,
                    "timeScale changed to " + UnityEngine.Time.timeScale);
            }
            finally
            {
                UnityEngine.Time.timeScale = previousScale;
            }
        }

        private static void TestArgumentValidation()
        {
            var missing = Dispatch("POST", "/v1/actions/time.setScale", "{\"args\":{}}");
            Expect("missing required argument is rejected",
                missing.StatusCode == 400 &&
                missing.ErrorCode == GameBridgeErrorCode.InvalidArgument,
                "got " + missing.StatusCode + "/" + missing.ErrorCode);

            var outOfRange = Dispatch("POST", "/v1/actions/time.setScale", "{\"args\":{\"scale\":5000}}");
            Expect("out-of-range argument is rejected",
                outOfRange.StatusCode == 400 &&
                outOfRange.ErrorCode == GameBridgeErrorCode.InvalidArgument,
                "got " + outOfRange.StatusCode + "/" + outOfRange.ErrorCode);

            var wrongType = Dispatch("POST", "/v1/actions/time.setScale", "{\"args\":{\"scale\":\"abc\"}}");
            Expect("wrong argument type is rejected",
                wrongType.StatusCode == 400 &&
                wrongType.ErrorCode == GameBridgeErrorCode.InvalidArgument,
                "got " + wrongType.StatusCode + "/" + wrongType.ErrorCode);

            var badJson = Dispatch("POST", "/v1/actions/bridge.echo", "{\"args\":");
            Expect("malformed JSON is rejected",
                badJson.StatusCode == 400 &&
                badJson.ErrorCode == GameBridgeErrorCode.BadRequest,
                "got " + badJson.StatusCode + "/" + badJson.ErrorCode);
        }

        private static void TestPermissionGate()
        {
            var previous = GameBridge.AllowedPermission;
            try
            {
                GameBridge.AllowedPermission = GameBridgePermission.Read;

                var denied = Dispatch("POST", "/v1/actions/time.setScale", "{\"args\":{\"scale\":1}}");
                Expect("write action denied when ceiling is read",
                    denied.StatusCode == 403 &&
                    denied.ErrorCode == GameBridgeErrorCode.PermissionDenied,
                    "got " + denied.StatusCode + "/" + denied.ErrorCode);

                var allowed = Dispatch("POST", "/v1/actions/bridge.echo", "{\"args\":{}}");
                Expect("read action allowed when ceiling is read",
                    allowed.StatusCode == 200, "got " + allowed.StatusCode);
            }
            finally
            {
                GameBridge.AllowedPermission = previous;
            }
        }

        private static void TestIdempotency()
        {
            var key = "selftest-" + Guid.NewGuid().ToString("N");
            var body = "{\"args\":{\"n\":1},\"idempotencyKey\":\"" + key + "\"}";

            var first = Dispatch("POST", "/v1/actions/bridge.echo", body);
            Expect("idempotent first call succeeds", first.StatusCode == 200, "got " + first.StatusCode);

            var second = Dispatch("POST", "/v1/actions/bridge.echo", body);
            var replayed = second.Meta != null && second.Meta.ContainsKey("idempotent") &&
                           (bool)second.Meta["idempotent"];
            Expect("duplicate key replays instead of re-running",
                second.StatusCode == 200 && replayed,
                "idempotent meta missing");

            var conflict = Dispatch("POST", "/v1/actions/time.setScale",
                "{\"args\":{\"scale\":1},\"idempotencyKey\":\"" + key + "\"}");
            Expect("key reuse by another action is a 409",
                conflict.StatusCode == 409 &&
                conflict.ErrorCode == GameBridgeErrorCode.IdempotencyConflict,
                "got " + conflict.StatusCode + "/" + conflict.ErrorCode);
        }

        private static void TestTokenAuth()
        {
            var previousRequire = GameBridge.RequireToken;
            var previousToken = GameBridge.Token;
            try
            {
                GameBridge.RequireToken = true;
                GameBridge.Token = Guid.NewGuid().ToString("N");

                var withoutToken = Dispatch("GET", "/v1/health");
                Expect("missing token is 401",
                    withoutToken.StatusCode == 401 &&
                    withoutToken.ErrorCode == GameBridgeErrorCode.Unauthorized,
                    "got " + withoutToken.StatusCode + "/" + withoutToken.ErrorCode);

                var withToken = Dispatch("GET", "/v1/health", null, GameBridge.Token);
                Expect("valid token is accepted", withToken.StatusCode == 200, "got " + withToken.StatusCode);
            }
            finally
            {
                GameBridge.RequireToken = previousRequire;
                GameBridge.Token = previousToken;
            }
        }

        private static void TestAudit()
        {
            var audit = Dispatch("GET", "/v1/audit?limit=20");
            var data = AsDictionary(audit.Data);
            Expect("audit 200", audit.StatusCode == 200, "got " + audit.StatusCode);
            var items = data != null ? Get(data, "items") as List<object> : null;
            Expect("audit recorded the actions above",
                items != null && items.Count > 0,
                "audit log is empty");
        }

        private static void TestJson()
        {
            const string text = "{\"a\":[1,2.5,true,null,\"s\\\"q\"],\"b\":{\"c\":-3}}";
            try
            {
                var parsed = AsDictionary(GameBridgeJson.Parse(text));
                var list = parsed != null ? Get(parsed, "a") as List<object> : null;
                Expect("json parses arrays", list != null && list.Count == 5, "array shape wrong");
                if (list != null && list.Count == 5)
                {
                    Expect("json parses integers as long", list[0] is long && (long)list[0] == 1, "int wrong");
                    Expect("json parses floats as double",
                        list[1] is double && Math.Abs((double)list[1] - 2.5) < 1e-9, "float wrong");
                    Expect("json parses bool", list[2] is bool && (bool)list[2], "bool wrong");
                    Expect("json parses null", list[3] == null, "null wrong");
                    Expect("json decodes escapes",
                        list[4] as string == "s\"q", "escape wrong: " + list[4]);
                }

                var nested = parsed != null ? AsDictionary(Get(parsed, "b")) : null;
                Expect("json parses nested objects",
                    nested != null && Convert.ToInt64(Get(nested, "c"), CultureInfo.InvariantCulture) == -3,
                    "nested value wrong");
            }
            catch (Exception ex)
            {
                Expect("json parses sample document", false, ex.Message);
            }
        }

        #endregion

        #region Helpers

        private static GameBridgeResponse Dispatch(string method, string path, string body = null, string token = null)
        {
            var queryIndex = path.IndexOf('?');
            var rawPath = queryIndex >= 0 ? path.Substring(0, queryIndex) : path;
            var query = queryIndex >= 0 ? path.Substring(queryIndex + 1) : string.Empty;

            var request = new GameBridgeRequest
            {
                Method = method,
                Path = rawPath,
                Segments = SplitSegments(rawPath),
                QueryString = query,
                Body = body ?? string.Empty,
                RemoteEndPoint = "selftest",
                RequestId = Guid.NewGuid().ToString("N"),
                Token = token,
                IdempotencyKeyHeader = null
            };

            return GameBridge.Dispatch(request);
        }

        private static string[] SplitSegments(string rawPath)
        {
            if (string.IsNullOrEmpty(rawPath) || rawPath == "/")
            {
                return new string[0];
            }

            var parts = rawPath.Split('/');
            var segments = new List<string>(parts.Length);
            foreach (var part in parts)
            {
                if (part.Length == 0)
                {
                    continue;
                }
                segments.Add(Uri.UnescapeDataString(part));
            }
            return segments.ToArray();
        }

        private static Dictionary<string, object> AsDictionary(object value)
        {
            return value as Dictionary<string, object>;
        }

        private static object Get(Dictionary<string, object> dictionary, string key)
        {
            if (dictionary == null)
            {
                return null;
            }
            object value;
            return dictionary.TryGetValue(key, out value) ? value : null;
        }

        private static void Expect(string name, bool condition, string detail)
        {
            if (condition)
            {
                _passed++;
                Lines.Add("  PASS  " + name);
            }
            else
            {
                _failed++;
                Lines.Add("  FAIL  " + name + "  -> " + detail);
            }
        }

        #endregion
    }
}

#endif
