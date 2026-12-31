using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace UnityToolkit.Editor
{
    /// <summary>独立文件回归测试。仅在指定目录下新建的随机子目录中操作。</summary>
    public static class SaveChecks
    {
        [Serializable]
        public class Sample
        {
            public int score;
            public string note;
        }

        private sealed class NumberCodec : ISaveCodec<Sample>
        {
            private readonly int thread = Thread.CurrentThread.ManagedThreadId;
            public string Id => "score-int";
            public byte[] Encode(Sample value)
            {
                Require(thread == Thread.CurrentThread.ManagedThreadId, "capture thread");
                return BitConverter.GetBytes(value.score);
            }
            public Sample Decode(byte[] bytes)
            {
                Require(thread == Thread.CurrentThread.ManagedThreadId, "read thread");
                return new Sample { score = BitConverter.ToInt32(bytes, 0) };
            }
        }

        private static void Require(bool ok, string test)
        {
            if (!ok) throw new InvalidOperationException("Save check failed: " + test);
        }

        private static void Reject<TError>(Action action, string test) where TError : Exception
        {
            try { action(); }
            catch (TError) { return; }
            throw new InvalidOperationException("Expected " + typeof(TError).Name + ": " + test);
        }

        private static void Wait(Task operation) => operation.GetAwaiter().GetResult();
        private static T Read<T>(Task<T> operation) => operation.GetAwaiter().GetResult();
        private static Sample Value(int score) => new Sample { score = score, note = "测试" + score };

        public static void Run(string disposableRoot)
        {
            if (string.IsNullOrWhiteSpace(disposableRoot)) throw new ArgumentException(nameof(disposableRoot));
            var folder = Path.Combine(Path.GetFullPath(disposableRoot), "save-check-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException(folder);
            Directory.CreateDirectory(folder);
            var previous = SynchronizationContext.Current;
            try
            {
                // 同步批处理入口不等待编辑器消息泵。编解码依然在调用者线程执行。
                SynchronizationContext.SetSynchronizationContext(null);
                CheckLifecycle(folder);
                CheckRecovery(Path.Combine(folder, "recovery"));
                CheckUpgrade(Path.Combine(folder, "versions"));
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            // 仅成功时清理本轮独占目录，失败时保留文件供排查。
            Directory.Delete(folder, true);
            Debug.Log("UnityToolkit: SaveChecks PASS");
        }

        private static void CheckLifecycle(string root)
        {
            var store = new SaveStore<Sample>(root, validate: x => x.score >= 0);
            var state = Value(10);
            var pending = store.SaveAsync("手动_A", state);
            state.score = 99;
            state.note = "changed";
            var loaded = Read(store.LoadAsync("手动_A"));
            Wait(pending);
            Require(loaded.score == 10 && loaded.note == "测试10", "snapshot isolation, queued load");
            Reject<IOException>(() => Wait(store.SaveAsAsync("手动_A", state)), "create-only");
            Reject<InvalidDataException>(() => Wait(store.SaveAsync("手动_A", Value(-1))), "invalid data");
            Reject<InvalidDataException>(() => Wait(store.SaveAsync("手动_A", null)), "null");
            Reject<ArgumentException>(() => Wait(store.SaveAsync("../Bad", state)), "slot path traversal");

            Wait(store.SaveAsAsync("手动_B", Value(42)));
            var one = store.QuickSaveAsync(Value(20));
            var two = store.QuickSaveAsync(Value(21));
            Wait(Task.WhenAll(one, two));
            Wait(store.AutoSaveAsync(Value(30)));
            Require(Read(store.QuickLoadAsync()).score == 21 && Read(store.LoadAutoAsync()).score == 30, "separate slots");
            Require(Read(store.LoadAsync("手动_A")).score == 10, "failed overwrite preserves original");

            string index = Path.Combine(store.DirectoryPath, "slots.index");
            File.Delete(index);
            var reopened = new SaveStore<Sample>(root);
            var names = Read(reopened.ListSlotsAsync());
            Require(names.Length == 4 && names.Contains("手动_A") && File.Exists(index), "missing index");
            File.WriteAllText(index, "bad index");
            Require(Read(reopened.ListSlotsAsync()).Length == 4 &&
                File.ReadAllText(index).Contains("手动_B"), "bad index");
            Require(Read(reopened.DeleteAsync("手动_A")) && !Read(reopened.DeleteAsync("手动_A")), "delete twice");
            File.Delete(index);
            Require(!Read(new SaveStore<Sample>(root).ListSlotsAsync()).Contains("手动_A"), "deleted slot stayed deleted");
            Reject<FileNotFoundException>(() => Read(reopened.LoadAsync("手动_A")), "load deleted");
            Require(Read(reopened.LoadAsync("手动_B")).score == 42, "other slot untouched");
        }

        private static void CheckRecovery(string root)
        {
            var store = new SaveStore<Sample>(root);
            Wait(store.SaveAsync("A", Value(1)));
            string dir = Directory.GetDirectories(store.DirectoryPath, "slot-*").Single();
            string temp = Path.Combine(dir, "pending.tmp");
            File.WriteAllText(temp, "simulated interrupted staging");
            Require(Read(new SaveStore<Sample>(root).LoadAsync("A")).score == 1, "ignore temporary file");
            Wait(store.SaveAsync("A", Value(2)));
            Directory.CreateDirectory(temp);
            try
            {
                bool rejected = false;
                try { Wait(store.SaveAsync("A", Value(99))); }
                catch (UnauthorizedAccessException) { rejected = true; }
                catch (IOException) { rejected = true; }
                Require(rejected && Read(store.LoadAsync("A")).score == 2, "failed write preserves committed data");
            }
            finally { Directory.Delete(temp); }

            var generations = Directory.GetFiles(dir, "*.sav").OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Require(generations.Length == 2, "two generations");
            var bytes = File.ReadAllBytes(generations[1]);
            bytes[bytes.Length - 1] ^= 0x20;
            File.WriteAllBytes(generations[1], bytes);
            var reopened = new SaveStore<Sample>(root);
            Require(Read(reopened.LoadAsync("A")).score == 1 && reopened.LastLoadUsedBackup, "checksum fallback");
            Wait(reopened.SaveAsync("A", Value(3)));
            Require(Read(reopened.LoadAsync("A")).score == 3 && !reopened.LastLoadUsedBackup, "save after fallback");
            foreach (string f in Directory.GetFiles(dir, "*.sav")) File.WriteAllBytes(f, new byte[] { 1 });
            Reject<InvalidDataException>(() => Read(reopened.LoadAsync("A")), "both damaged");
            Reject<InvalidDataException>(() => Wait(reopened.SaveAsync("A", Value(4))), "preserve damaged files");

            Directory.Move(dir, Path.Combine(store.DirectoryPath, "deleted-" + Guid.NewGuid().ToString("N")));
            Require(Read(store.ListSlotsAsync()).Length == 0, "interrupted delete");
        }

        private static void CheckUpgrade(string root)
        {
            var v1 = new SaveStore<Sample>(root);
            Wait(v1.SaveAsync("legacy", Value(4)));
            var missing = new SaveStore<Sample>(root, dataVersion: 2);
            Reject<InvalidDataException>(() => Read(missing.LoadAsync("legacy")), "missing migration");
            int calls = 0;
            SaveStore<Sample> newer = null;
            newer = new SaveStore<Sample>(root, dataVersion: 3, migrate: (from, bytes) =>
            {
                Require(from == ++calls, "migration order");
                Reject<InvalidOperationException>(() => Wait(newer.SaveAsync("legacy", Value(99))), "write during load");
                var state = JsonUtility.FromJson<Sample>(Encoding.UTF8.GetString(bytes));
                state.score++;
                return Encoding.UTF8.GetBytes(JsonUtility.ToJson(state));
            });
            var upgraded = Read(newer.LoadAsync("legacy"));
            Require(upgraded.score == 6 && calls == 2, "two migration steps");
            Require(Read(v1.LoadAsync("legacy")).score == 4, "load did not change original");
            Wait(newer.SaveAsync("legacy", upgraded));
            Require(Read(newer.LoadAsync("legacy")).score == 6 && calls == 2, "no migration when current");
            Reject<NotSupportedException>(() => Read(v1.LoadAsync("legacy")), "no downgrade");
            Reject<NotSupportedException>(() => Wait(v1.SaveAsync("legacy", Value(1))), "no downgrade write");
            var binary = new SaveStore<Sample>(root, codec: new NumberCodec());
            Wait(binary.SaveAsync("binary", Value(321)));
            Require(Read(binary.LoadAsync("binary")).score == 321, "custom codec");
            Reject<NotSupportedException>(() => Read(v1.LoadAsync("binary")), "codec mismatch");
        }
    }
}
