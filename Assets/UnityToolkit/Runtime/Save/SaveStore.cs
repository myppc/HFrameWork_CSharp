using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace UnityToolkit
{
    /// <summary>编解码都在调用方线程执行。Encode 交付本次快照独占的字节，不得复用缓冲。</summary>
    public interface ISaveCodec<T> where T : class
    {
        string Id { get; }
        byte[] Encode(T value);
        T Decode(byte[] bytes);
    }

    public sealed class JsonSaveCodec<T> : ISaveCodec<T> where T : class
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        public string Id => "unity-json";

        public byte[] Encode(T value)
        {
            string json = JsonUtility.ToJson(value);
            if (string.IsNullOrEmpty(json) || json == "{}" || json == "null")
                throw new InvalidDataException("No serializable JSON fields. Use a [Serializable] class with fields.");
            return Utf8.GetBytes(json);
        }

        public T Decode(byte[] bytes) => JsonUtility.FromJson<T>(Utf8.GetString(bytes));
    }

    /// <summary>
    /// 每个存档根目录共用一个实例。在 Unity 主线程创建和调用，读写均请 await。
    /// 默认格式为 Unity JsonUtility。版本升级只在读取时作用于内存，下次保存才更新磁盘。
    /// </summary>
    public sealed class SaveStore<T> where T : class
    {
        public const string QuickSlot = "quick";
        public const string AutoSlot = "auto";

        private readonly int owner = Thread.CurrentThread.ManagedThreadId;
        private readonly SaveFiles files;
        private readonly ISaveCodec<T> codec;
        private readonly Func<int, byte[], byte[]> migrate;
        private readonly Func<T, bool> validate;
        private bool loading;

        public int DataVersion { get; }
        public string DirectoryPath => files.Root;
        public bool LastLoadUsedBackup { get; private set; }
        public string LastMaintenanceWarning => files.LastMaintenanceWarning;

        /// <param name="rootDirectory">存档根目录。只在其 UnityToolkitSave 子目录内读写。</param>
        /// <param name="dataVersion">独立于应用版本的数据版本，从 1 开始。</param>
        /// <param name="codec">可传入自定义 Protobuf 等编解码器。</param>
        /// <param name="migrate">旧版本号和字节传入，返回下一版本的字节。可逐版迁移。</param>
        /// <param name="validate">可选的业务完整性检查，读取和保存时都执行。</param>
        public SaveStore(string rootDirectory, int dataVersion = 1, ISaveCodec<T> codec = null,
            Func<int, byte[], byte[]> migrate = null, Func<T, bool> validate = null)
        {
            if (dataVersion < 1) throw new ArgumentOutOfRangeException(nameof(dataVersion));
            DataVersion = dataVersion;
            this.codec = codec ?? new JsonSaveCodec<T>();
            this.migrate = migrate;
            this.validate = validate;
            files = new SaveFiles(rootDirectory, this.codec.Id, dataVersion);
        }

        public Task SaveAsync(string slot, T data) => Capture(slot, data, false);

        /// <summary>仅写入新槽。目标已存在时抛 IOException，不覆盖。</summary>
        public Task SaveAsAsync(string slot, T data) => Capture(slot, data, true);
        public Task AutoSaveAsync(T data) => SaveAsync(AutoSlot, data);
        public Task QuickSaveAsync(T data) => SaveAsync(QuickSlot, data);
        public Task<T> QuickLoadAsync() => LoadAsync(QuickSlot);
        public Task<T> LoadAutoAsync() => LoadAsync(AutoSlot);

        private Task Capture(string slot, T data, bool createOnly)
        {
            CheckTransition();
            SaveFiles.CheckName(slot);
            CheckData(data);
            // 不在快照之前 await，避免同一批数据跨帧。后台只收到不可再修改的独占字节。
            byte[] snapshot = codec.Encode(data);
            CheckBytes(snapshot);
            return files.WriteAsync(slot, snapshot, createOnly);
        }

        public async Task<T> LoadAsync(string slot)
        {
            CheckTransition();
            SaveFiles.CheckName(slot);
            loading = true;
            LastLoadUsedBackup = false;
            try
            {
                // 在没有同步上下文的测试宿主中，仍在入口线程执行迁移与反序列化。
                var pending = files.ReadAsync(slot);
                var record = SynchronizationContext.Current == null
                    ? pending.GetAwaiter().GetResult() : await pending;
                CheckThread();
                byte[] bytes = record.Bytes;
                if (record.Version < DataVersion && migrate == null)
                    throw new InvalidDataException($"Missing migration from version {record.Version} to {DataVersion}.");
                for (int version = record.Version; version < DataVersion; version++)
                {
                    bytes = migrate(version, bytes);
                    CheckBytes(bytes);
                }
                T value = codec.Decode(bytes);
                CheckData(value);
                LastLoadUsedBackup = record.FromBackup;
                return value;
            }
            finally { loading = false; }
        }

        public Task<bool> DeleteAsync(string slot)
        {
            CheckTransition();
            SaveFiles.CheckName(slot);
            return files.DeleteAsync(slot);
        }

        public Task<string[]> ListSlotsAsync()
        {
            CheckThread();
            return files.ListAsync();
        }

        private void CheckThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != owner)
                throw new InvalidOperationException("Call SaveStore on its creating thread.");
        }

        private void CheckTransition()
        {
            CheckThread();
            if (loading) throw new InvalidOperationException("Await the current load before switching or writing a slot.");
        }

        private void CheckData(T value)
        {
            if (value == null || (validate != null && !validate(value)))
                throw new InvalidDataException("Save data failed validation.");
        }

        private static void CheckBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new InvalidDataException("The encoded snapshot is empty.");
        }
    }
}
