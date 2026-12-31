using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace UnityToolkit
{
    public enum LogLevel { Debug, Info, Warning, Error, Off }

    public sealed class LogOptions
    {
        public LogLevel MinimumLevel = LogLevel.Info;
        public IEnumerable<string> AllowedTags;
        public bool WriteToConsole = true;
        // Explicit opt-in. A directory is owned by one logger. Existing toolkit*.log files rotate.
        public string DirectoryPath;
        public bool BackgroundWriter = true;
        public int QueueCapacity = 512;
        public int MaxFileBytes = 2 * 1024 * 1024;
        public int MaxFiles = 4;
        public int MaxMessageChars = 4096;
        public TimeSpan RepeatInterval = TimeSpan.FromSeconds(1);
        public bool CaptureUnity;
        // Called before both sinks. Must be thread-safe. Null result discards the message.
        public Func<string, string> Sanitize;
    }

    /// <summary>Construct and dispose on the main thread. Producers can write from other threads.</summary>
    public sealed class Loger : IDisposable
    {
        readonly object gate = new object();
        readonly LogLevel minimum;
        readonly HashSet<string> tags;
        readonly bool console, capture;
        readonly Func<string, string> sanitize;
        readonly long repeatTicks;
        readonly Dictionary<(LogLevel, string, string), long> recent = new Dictionary<(LogLevel, string, string), long>();
        readonly int capacity, maxFiles, maxBytes, maxChars;
        readonly string directory;
        readonly Queue<string> queue = new Queue<string>();
        readonly Thread writer;
        FileStream stream;
        bool stopped;
        long accepted, completed, dropped, suppressed, written;
        Exception lastError;
        [ThreadStatic] static bool forwarding;

        public long Dropped { get { lock (gate) return dropped; } }
        public long Suppressed { get { lock (gate) return suppressed; } }
        public long Written { get { lock (gate) return written; } }
        public Exception LastFileError { get { lock (gate) return lastError; } }
        public int Pending { get { lock (gate) return (int)(accepted - completed); } }

        public Loger(LogOptions options = null)
        {
            var o = options ?? new LogOptions();
            if (o.QueueCapacity < 1 || o.MaxFiles < 1 || o.MaxFiles > 100 ||
                o.MaxFileBytes < 256 || o.MaxMessageChars < 1 ||
                o.RepeatInterval < TimeSpan.Zero || o.RepeatInterval > TimeSpan.FromDays(365))
                throw new ArgumentOutOfRangeException(nameof(options), "Invalid log limits.");
            minimum = o.MinimumLevel;
            tags = o.AllowedTags == null ? null : new HashSet<string>(o.AllowedTags, StringComparer.Ordinal);
            console = o.WriteToConsole;
            sanitize = o.Sanitize;
            capture = o.CaptureUnity;
            maxFiles = o.MaxFiles;
            maxBytes = o.MaxFileBytes;
            maxChars = o.MaxMessageChars;
            capacity = o.QueueCapacity;
            repeatTicks = (long)(o.RepeatInterval.TotalSeconds * Stopwatch.Frequency);

            if (string.IsNullOrWhiteSpace(o.DirectoryPath))
            {
                if (capture) throw new ArgumentException("CaptureUnity requires an explicit log directory.");
                return;
            }

            directory = Path.GetFullPath(o.DirectoryPath);
            Directory.CreateDirectory(directory);
#if !UNITY_WEBGL || UNITY_EDITOR
            if (o.BackgroundWriter)
            {
                writer = new Thread(Consume) { IsBackground = true, Name = "UnityToolkit log writer" };
                writer.Start();
            }
#endif
            Application.quitting += Dispose;
            if (capture) Application.logMessageReceivedThreaded += ReceiveUnity;
        }

        public bool Log(string tag, string text) => Write(LogLevel.Info, tag, text);
        public bool Info(string tag, string text) => Write(LogLevel.Info, tag, text);
        public bool Warn(string tag, string text) => Write(LogLevel.Warning, tag, text);
        public bool Error(string tag, string text) => Write(LogLevel.Error, tag, text);
        public bool Write(LogLevel level, string tag, string text) => Publish(level, tag, text, false);

        void ReceiveUnity(string message, string stack, LogType type)
        {
            // Never collect the stack or send captured records back to Unity.
            if (forwarding) return;
            var level = type == LogType.Log ? LogLevel.Info :
                        type == LogType.Warning ? LogLevel.Warning : LogLevel.Error;
            Publish(level, "Unity", message, true);
        }

        static string Line(string value, int length)
        {
            if (value.Length > length) value = value.Substring(0, length);
            return value.Replace('\r', ' ').Replace('\n', ' ');
        }

        bool Publish(LogLevel level, string tag, string text, bool fromUnity)
        {
            if (level < minimum || level >= LogLevel.Off || text == null || forwarding) return false;
            tag = string.IsNullOrWhiteSpace(tag) ? "General" : tag;
            if (tags != null && !tags.Contains(tag)) return false;
            forwarding = true;
            try
            {
                if (sanitize != null)
                {
                    try { text = sanitize(text); }
                    catch (Exception) { text = null; } // Never fall back to unsanitized content.
                    if (text == null) { lock (gate) dropped++; return false; }
                }
                tag = Line(tag, 64);
                text = Line(text, maxChars);
                string body;
                bool success = true;
                lock (gate)
                {
                    if (stopped || (directory == null && !console)) return false;
                    if (repeatTicks > 0)
                    {
                        long now = Stopwatch.GetTimestamp();
                        var key = (level, tag, text);
                        if (recent.TryGetValue(key, out var previous) && now - previous < repeatTicks)
                        {
                            suppressed++;
                            return false;
                        }
                        if (recent.Count >= 512) recent.Clear();
                        recent[key] = now;
                    }
                    body = $"[{level}][{tag}] {text}";
                    if (directory != null)
                    {
                        if (writer != null && queue.Count >= capacity)
                        {
                            dropped++;
                            success = false;
                        }
                        else
                        {
                            string row = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " " + body + "\n";
                            accepted++;
                            if (writer == null) success = Append(row);
                            else
                            {
                                queue.Enqueue(row);
                                Monitor.PulseAll(gate);
                            }
                        }
                    }
                }

                if (console && !fromUnity)
                {
                    if (level == LogLevel.Error) Debug.LogError(body);
                    else if (level == LogLevel.Warning) Debug.LogWarning(body);
                    else Debug.Log(body);
                }
                return success;
            }
            finally { forwarding = false; }
        }

        void Consume()
        {
            while (true)
            {
                string row;
                lock (gate)
                {
                    while (!stopped && queue.Count == 0) Monitor.Wait(gate);
                    if (queue.Count == 0) return;
                    row = queue.Dequeue();
                }
                Append(row);
            }
        }

        string FileAt(int i) => Path.Combine(directory, i == 0 ? "toolkit.log" : $"toolkit.{i}.log");

        void Roll()
        {
            stream.Dispose();
            stream = null;
            var oldest = FileAt(maxFiles - 1);
            if (File.Exists(oldest)) File.Delete(oldest);
            for (int i = maxFiles - 2; i >= 0; i--)
            {
                var src = FileAt(i);
                if (File.Exists(src)) File.Move(src, FileAt(i + 1));
            }
        }

        // One writer per instance. Flush each line before signalling a completed write.
        bool Append(string row)
        {
            Exception failure = null;
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(row);
                if (bytes.Length > maxBytes)
                {
                    int end = maxBytes - 4;
                    while (end > 0 && (bytes[end] & 0xC0) == 0x80) end--;
                    Array.Resize(ref bytes, end + 4);
                    bytes[end] = bytes[end + 1] = bytes[end + 2] = (byte)'.';
                    bytes[end + 3] = (byte)'\n';
                }
                stream ??= new FileStream(FileAt(0), FileMode.Append, FileAccess.Write, FileShare.Read);
                if (stream.Length + bytes.Length > maxBytes)
                {
                    Roll();
                    stream = new FileStream(FileAt(0), FileMode.Append, FileAccess.Write, FileShare.Read);
                }
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
            catch (Exception ex)
            {
                failure = ex;
                try { stream?.Dispose(); } catch (Exception) { }
                stream = null;
            }
            lock (gate)
            {
                if (failure != null) { lastError = failure; dropped++; }
                else written++;
                completed++;
                Monitor.PulseAll(gate);
            }
            return failure == null;
        }

        /// <summary>Wait for all records accepted before this call. Check Dropped separately for queue overflow.</summary>
        public bool Flush(int timeoutMs = 5000)
        {
            if (timeoutMs < 0) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
            var clock = Stopwatch.StartNew();
            lock (gate)
            {
                long target = accepted;
                while (completed < target)
                {
                    long remaining = timeoutMs - clock.ElapsedMilliseconds;
                    if (remaining <= 0) return false;
                    Monitor.Wait(gate, (int)remaining);
                }
                return lastError == null;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (stopped) return;
                stopped = true;
                recent.Clear();
                Monitor.PulseAll(gate);
            }
            if (directory == null) return;
            if (capture) Application.logMessageReceivedThreaded -= ReceiveUnity;
            Application.quitting -= Dispose;
            writer?.Join();
            try { stream?.Dispose(); }
            catch (Exception e) { lock (gate) lastError = e; }
            stream = null;
        }
    }
}
