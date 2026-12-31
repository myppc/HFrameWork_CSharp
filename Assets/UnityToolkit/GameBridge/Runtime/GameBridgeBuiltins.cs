using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace GameBridgeRuntime
{
    /// <summary>
    /// Actions that ship with the core and work in any Unity project.
    /// Project-specific actions live in adapters; these exist so an agent can
    /// verify connectivity and basic control without writing any adapter code.
    /// </summary>
    internal static class GameBridgeBuiltins
    {
        public static void RegisterAll()
        {
            GameBridge.RegisterAction(new EchoAction());
            GameBridge.RegisterAction(new SetTimeScaleAction());
            GameBridge.RegisterAction(new CaptureScreenshotAction());
        }

        /// <summary>Echoes the arguments back. Cheapest possible connectivity check.</summary>
        private sealed class EchoAction : IGameBridgeAction
        {
            private static readonly GameBridgeActionInfo ActionInfo = new GameBridgeActionInfo(
                "bridge.echo",
                "Echo",
                GameBridgePermission.Read,
                "Returns the arguments unchanged plus basic server facts. Use it to verify wiring.")
            {
                SupportsDryRun = true
            };

            public GameBridgeActionInfo Info
            {
                get { return ActionInfo; }
            }

            public object Invoke(GameBridgeActionContext context)
            {
                var echoed = new Dictionary<string, object>();
                foreach (var key in context.Args.Keys)
                {
                    object value;
                    context.Args.TryGet(key, out value);
                    echoed[key] = value;
                }

                return new Dictionary<string, object>
                {
                    { "echo", echoed },
                    { "requestId", context.RequestId },
                    { "protocol", GameBridgeProtocol.Version },
                    { "isPlaying", Application.isPlaying },
                    { "runningTime", Time.realtimeSinceStartup }
                };
            }
        }

        /// <summary>Sets <see cref="Time.timeScale"/>. Scale 0 pauses the game.</summary>
        private sealed class SetTimeScaleAction : IGameBridgeAction
        {
            private static readonly GameBridgeActionInfo ActionInfo = BuildInfo();

            private static GameBridgeActionInfo BuildInfo()
            {
                var info = new GameBridgeActionInfo(
                    "time.setScale",
                    "Set time scale",
                    GameBridgePermission.Write,
                    "Sets Time.timeScale for the whole process. 0 pauses, 1 is normal speed.");
                info.Arg("scale", GameBridgeFieldType.Float, true, "Target time scale, 0..100.");
                info.Returns_Field("previousScale");
                info.Returns_Field("scale");
                info.Returns_Field("dryRun");
                return info;
            }

            public GameBridgeActionInfo Info
            {
                get { return ActionInfo; }
            }

            public object Invoke(GameBridgeActionContext context)
            {
                var scale = context.Args.RequireFloat("scale");
                if (context.Args.HasErrors)
                {
                    throw GameBridgeActionException.InvalidArgument(
                        "Missing required argument 'scale'.");
                }

                if (float.IsNaN(scale) || scale < 0f || scale > 100f)
                {
                    throw GameBridgeActionException.InvalidArgument(
                        "'scale' must be between 0 and 100.",
                        new Dictionary<string, object> { { "scale", scale } });
                }

                var previous = Time.timeScale;
                if (!context.DryRun)
                {
                    Time.timeScale = scale;
                }

                return new Dictionary<string, object>
                {
                    { "previousScale", previous },
                    { "scale", scale },
                    { "dryRun", context.DryRun }
                };
            }
        }

        /// <summary>Captures a PNG screenshot into persistentDataPath/GameBridgeShots.</summary>
        private sealed class CaptureScreenshotAction : IGameBridgeAction
        {
            private static readonly GameBridgeActionInfo ActionInfo = BuildInfo();

            private static GameBridgeActionInfo BuildInfo()
            {
                var info = new GameBridgeActionInfo(
                    "screenshot.capture",
                    "Capture screenshot",
                    GameBridgePermission.Write,
                    "Writes a PNG of the current frame to persistentDataPath/GameBridgeShots. " +
                    "The file appears at the end of the frame.");
                info.Arg("label", GameBridgeFieldType.String, false,
                    "Optional label appended to the file name.");
                info.Returns_Field("path");
                info.Returns_Field("width");
                info.Returns_Field("height");
                info.Returns_Field("dryRun");
                return info;
            }

            public GameBridgeActionInfo Info
            {
                get { return ActionInfo; }
            }

            public object Invoke(GameBridgeActionContext context)
            {
                var label = context.Args.GetString("label");
                if (!string.IsNullOrEmpty(label))
                {
                    var builder = new System.Text.StringBuilder();
                    foreach (var character in label)
                    {
                        builder.Append(char.IsLetterOrDigit(character) ? character : '_');
                    }
                    label = builder.ToString();
                    if (label.Length > 40)
                    {
                        label = label.Substring(0, 40);
                    }
                }

                var directory = Path.Combine(Application.persistentDataPath, "GameBridgeShots");
                var fileName = "shot_" +
                               DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) +
                               (string.IsNullOrEmpty(label) ? string.Empty : "_" + label) + ".png";
                var path = Path.Combine(directory, fileName);

                if (!context.DryRun)
                {
                    Directory.CreateDirectory(directory);
                    ScreenCapture.CaptureScreenshot(path);
                }

                return new Dictionary<string, object>
                {
                    { "path", path },
                    { "width", Screen.width },
                    { "height", Screen.height },
                    { "dryRun", context.DryRun }
                };
            }
        }
    }
}
