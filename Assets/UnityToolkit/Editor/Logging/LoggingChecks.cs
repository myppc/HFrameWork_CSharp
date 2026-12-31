using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace UnityToolkit.Editor
{
    public static class LoggingChecks
    {
        static void Assert(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("Logging check failed: " + what);
        }

        public static void Run(string disposableRoot)
        {
            if (string.IsNullOrWhiteSpace(disposableRoot))
                throw new ArgumentException("Provide a disposable test directory.", nameof(disposableRoot));
            string root = Path.Combine(disposableRoot, "logging-" + Guid.NewGuid().ToString("N"));
            string basic = Path.Combine(root, "filter");
            var options = new LogOptions
            {
                DirectoryPath = basic,
                WriteToConsole = false,
                MinimumLevel = LogLevel.Warning,
                AllowedTags = new[] { "UI", "Save" },
                RepeatInterval = TimeSpan.FromSeconds(30),
                Sanitize = line => line == "reject" ? null : line.Replace("test-secret", "***")
            };
            using (var logs = new Loger(options))
            {
                Assert(!logs.Info("UI", "wrong-level"), "level");
                Assert(!logs.Warn("Other", "wrong-tag"), "tag");
                Assert(!logs.Warn("UI", "reject"), "sanitizer");
                Assert(logs.Warn("UI", "test-secret\nend"), "accepted warning");
                Assert(!logs.Warn("UI", "test-secret\nend"), "duplicate warning");
                Assert(logs.Warn("Save", "test-secret\nend"), "different tag");
                Assert(logs.Error("UI", "test-secret\nend"), "different level");
                Assert(logs.Flush() && logs.Pending == 0 && logs.Written == 3, "background flush");
                Assert(logs.Suppressed == 1 && logs.Dropped == 1, "suppressed and discarded counters");
            }
            string[] lines = File.ReadAllLines(Path.Combine(basic, "toolkit.log"));
            Assert(lines.Length == 3 && lines.All(s => s.EndsWith("*** end", StringComparison.Ordinal)), "sanitizer and newlines");

            var syncDir = Path.Combine(root, "rotation");
            using (var logs = new Loger(new LogOptions
            {
                WriteToConsole = false, DirectoryPath = syncDir, MaxFileBytes = 256, MaxFiles = 3,
                RepeatInterval = TimeSpan.Zero, BackgroundWriter = false
            }))
            {
                for (int i = 0; i < 6; i++) Assert(logs.Info("Disk", i + new string('字', 100)), "write oversized");
                Assert(logs.Written == 6 && logs.LastFileError == null, "rotation success");
            }
            var files = Directory.GetFiles(syncDir, "*.log");
            Assert(files.Length == 3, "retention");
            var strict = new UTF8Encoding(false, true);
            for (int i = 0; i < files.Length; ++i)
            {
                var path = Path.Combine(syncDir, i == 0 ? "toolkit.log" : $"toolkit.{i}.log");
                Assert(new FileInfo(path).Length <= 256, "size limit");
                Assert(File.ReadAllText(path, strict).Contains("[Disk] " + (5 - i)), "rotation order");
            }

            // A small queue deliberately exercises either outcome of a writer/producer race.
            string drainDir = Path.Combine(root, "drain");
            var active = new Loger(new LogOptions
            {
                WriteToConsole = false, DirectoryPath = drainDir, RepeatInterval = TimeSpan.Zero, QueueCapacity = 3
            });
            try
            {
                const int count = 120;
                int sent = 0;
                Action produce = () =>
                {
                    for (int i = 0; i < count; i++)
                        if (active.Info("Producer", "line " + i)) System.Threading.Interlocked.Increment(ref sent);
                };
                var worker = Task.Run(produce);
                produce();
                worker.GetAwaiter().GetResult();
                active.Dispose();
                Assert(sent >= 1 && active.Written == sent && active.Dropped + sent == count * 2 &&
                       active.Pending == 0 && active.LastFileError == null, "multiple producers and drain on shutdown");
                Assert(!active.Info("Producer", "after disposal"), "post-dispose");
                Assert(File.ReadAllLines(Path.Combine(drainDir, "toolkit.log")).Length == sent, "persisted count");
            }
            finally { active.Dispose(); }

            string captureDir = Path.Combine(root, "capture");
            const string sample = "[UnityToolkit] Capture check";
            using (var listener = new Loger(new LogOptions
            {
                DirectoryPath = captureDir, CaptureUnity = true, WriteToConsole = true,
                BackgroundWriter = false, RepeatInterval = TimeSpan.Zero,
                Sanitize = line => line == sample || line.Contains("capture-probe-token") ? line : null
            }))
            {
                Debug.Log(sample);
                listener.Info("Self", "capture-probe-token");
            }
            var capture = File.ReadAllLines(Path.Combine(captureDir, "toolkit.log"));
            Assert(capture.Length == 2 && capture.Any(s => s.Contains("[Unity] " + sample)) &&
                   capture.Any(s => s.Contains("[Self] capture-probe-token")), "Unity forwarding and recursion guard");
            Debug.Log("[UnityToolkit] Logging checks passed");
        }
    }
}
