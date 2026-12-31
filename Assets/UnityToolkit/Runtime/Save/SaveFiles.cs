using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UnityToolkit
{
    // 每槽一份完整快照。保留已校验的上一代，索引只是可从正式目录重建的缓存。
    internal sealed class SaveFiles
    {
        internal sealed class Record
        {
            internal string Path;
            internal byte[] Bytes;
            internal int Version;
            internal bool FromBackup;
        }

        private const string Prefix = "slot-";
        private const string Pending = "pending.tmp";
        private const string Header = "UTK1";
        private const int HashSize = 32;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly SemaphoreSlim queue = new SemaphoreSlim(1, 1);
        private readonly int version;
        private readonly string codec;
        internal readonly string Root;
        internal string LastMaintenanceWarning { get; private set; }

        internal SaveFiles(string root, string codec, int version)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("A save directory is required.", nameof(root));
            if (string.IsNullOrWhiteSpace(codec) || codec.Length > 80 || codec.Contains("\n") || codec.Contains("\r"))
                throw new ArgumentException("Invalid codec ID.", nameof(codec));
            Root = Path.Combine(Path.GetFullPath(root), "UnityToolkitSave");
            this.codec = codec;
            this.version = version;
        }

        private static bool ValidName(string id) =>
            !string.IsNullOrEmpty(id) && id.Length <= 32 && id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-');

        internal static void CheckName(string id)
        {
            if (!ValidName(id))
                throw new ArgumentException("Use 1-32 letters, digits, underscores or hyphens as slot ID.", nameof(id));
        }

        // 按 UTF-8 编码目录名，Windows 下大小写不同的槽也不会共用一个目录。
        private static string EncodeName(string id) => Prefix + BitConverter.ToString(Utf8.GetBytes(id)).Replace("-", "");

        private static string DecodeName(string directory)
        {
            string name = Path.GetFileName(directory);
            if (!name.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            int n = name.Length - Prefix.Length;
            if (n < 2 || n > 192 || n % 2 != 0) return null;
            byte[] bytes = new byte[n / 2];
            for (int i = 0; i < bytes.Length; i++)
                if (!byte.TryParse(name.Substring(Prefix.Length + i * 2, 2), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out bytes[i])) return null;
            string id = Encoding.UTF8.GetString(bytes);
            return ValidName(id) && EncodeName(id) == name ? id : null;
        }

        private static string Checked(string path)
        {
            if ((Directory.Exists(path) || File.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked paths are not allowed inside the save store: " + path);
            return path;
        }

        private string Slot(string id) => Checked(Path.Combine(Root, EncodeName(id)));

        // 同一实例按调用顺序串行。同目录的另一实例或进程不能同时执行文件事务。
        private async Task<TResult> Run<TResult>(Func<TResult> work)
        {
            await queue.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() =>
                {
                    Directory.CreateDirectory(Checked(Root));
                    using var lease = new FileStream(Checked(Path.Combine(Root, "io.lock")),
                        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    return work();
                }).ConfigureAwait(false);
            }
            finally { queue.Release(); }
        }

        internal Task<string[]> ListAsync() => Run(RebuildIndex);

        internal Task<Record> ReadAsync(string id) => Run(() =>
        {
            var files = Generations(Slot(id));
            if (files.Length == 0) throw new FileNotFoundException("No saved data for slot " + id);
            var result = Latest(files, id, true);
            if (!File.Exists(Path.Combine(Root, "slots.index"))) RefreshIndex();
            return result;
        });

        internal Task WriteAsync(string id, byte[] snapshot, bool createOnly) => Run(() =>
        {
            string dir = Slot(id);
            Directory.CreateDirectory(dir);
            string[] files = Generations(dir);
            if (createOnly && files.Length != 0) throw new IOException("Slot already exists: " + id);

            // 上一代损坏时保留实际可恢复的那一代。两代均坏时拒绝直接覆盖。
            var old = files.Length > 0 ? Latest(files, id, false) : null;
            long next = files.Length == 0 ? 1 : checked(Generation(files[0]) + 1);
            string target = Path.Combine(dir, next.ToString("D19", CultureInfo.InvariantCulture) + ".sav");
            string temp = Checked(Path.Combine(dir, Pending));
            byte[] header = Utf8.GetBytes(string.Join("\n", Header, id, codec,
                version.ToString(CultureInfo.InvariantCulture), next.ToString(CultureInfo.InvariantCulture)));
            byte[] expected;
            using (var sha = SHA256.Create())
            {
                Feed(sha, header, header.Length);
                Feed(sha, snapshot, snapshot.Length);
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                expected = sha.Hash;
            }

            // 先持久化临时文件，再按原始快照的校验值复查。同目录改名是唯一提交点。
            File.Delete(temp);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Utf8, true))
            {
                writer.Write(header.Length);
                writer.Write(header);
                writer.Write(snapshot.Length);
                writer.Write(snapshot);
                writer.Write(expected);
                writer.Flush();
                stream.Flush(true);
            }
            ReadPacket(temp, id, next, false, expected);
            File.Move(temp, target);

            // 已经提交。索引或冗余代清理失败时保留成功的正式文件，不能回滚到旧数据。
            RefreshIndex();
            Cleanup(() =>
            {
                foreach (string path in files)
                    if (path != old?.Path) File.Delete(Checked(path));
            });
            return true;
        });

        internal Task<bool> DeleteAsync(string id) => Run(() =>
        {
            string dir = Slot(id);
            if (!Directory.Exists(dir)) return false;
            bool existed = Generations(dir).Length != 0;
            string tombstone = Path.Combine(Root, "deleted-" + Guid.NewGuid().ToString("N"));
            Directory.Move(dir, tombstone);
            RefreshIndex();
            Cleanup(() =>
            {
                // 仅清理本系统生成的平级文件，拒绝递归删除未知内容。
                foreach (string file in Generations(tombstone)) File.Delete(Checked(file));
                File.Delete(Checked(Path.Combine(tombstone, Pending)));
                Directory.Delete(tombstone);
            });
            return existed;
        });

        private static long Generation(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return name.Length == 19 && long.TryParse(name, NumberStyles.None,
                CultureInfo.InvariantCulture, out long id) && id > 0 ? id : 0;
        }

        private static string[] Generations(string dir) => !Directory.Exists(dir)
            ? Array.Empty<string>()
            : Directory.GetFiles(dir, "*.sav").Where(p => Generation(p) > 0)
                .OrderByDescending(Generation).ToArray();

        private Record Latest(string[] files, string id, bool load)
        {
            InvalidDataException last = null;
            foreach (string path in files)
            {
                try
                {
                    var record = ReadPacket(path, id, Generation(path), load);
                    record.FromBackup = path != files[0];
                    return record;
                }
                catch (InvalidDataException e) { last = e; }
            }
            throw new InvalidDataException("No intact generation for " + id + ". Files have been preserved.", last);
        }

        private static void Feed(HashAlgorithm sha, byte[] content, int count) =>
            sha.TransformBlock(content, 0, count, content, 0);

        private Record ReadPacket(string path, string id, long generation, bool load, byte[] expected = null)
        {
            using var stream = File.OpenRead(Checked(path));
            using var reader = new BinaryReader(stream, Utf8, true);
            if (stream.Length < 8 + HashSize) throw new InvalidDataException("Truncated header.");
            int size = reader.ReadInt32();
            if (size < 1 || size > 1024 || size > stream.Length - 8 - HashSize)
                throw new InvalidDataException("Invalid header size.");
            byte[] header = reader.ReadBytes(size);
            int length = reader.ReadInt32();
            if (length < 1 || length != stream.Length - stream.Position - HashSize)
                throw new InvalidDataException("Payload size mismatch.");

            using var sha = SHA256.Create();
            Feed(sha, header, header.Length);
            var bytes = new byte[load ? length : Math.Min(65536, length)];
            if (load)
            {
                ReadExactly(stream, bytes, length);
                Feed(sha, bytes, length);
            }
            else
            {
                while (length > 0)
                {
                    int n = Math.Min(bytes.Length, length);
                    ReadExactly(stream, bytes, n);
                    Feed(sha, bytes, n);
                    length -= n;
                }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            var digest = reader.ReadBytes(HashSize);
            if (!digest.SequenceEqual(sha.Hash) || (expected != null && !digest.SequenceEqual(expected)))
                throw new InvalidDataException("Snapshot checksum mismatch.");
            var fields = Utf8.GetString(header).Split('\n');
            if (fields.Length != 5 || fields[0] != Header || fields[1] != id ||
                fields[4] != generation.ToString(CultureInfo.InvariantCulture) ||
                !int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out int saved) || saved < 1)
                throw new InvalidDataException("Invalid slot or generation.");
            if (fields[2] != codec || saved > version)
                throw new NotSupportedException($"Incompatible save in {id}: codec {fields[2]}, version {saved}.");
            return new Record { Path = path, Bytes = load ? bytes : null, Version = saved };
        }

        private static void ReadExactly(Stream source, byte[] buffer, int length)
        {
            for (int offset = 0; offset < length;)
            {
                int n = source.Read(buffer, offset, length - offset);
                if (n == 0) throw new InvalidDataException("Truncated snapshot.");
                offset += n;
            }
        }

        private void RefreshIndex() => Cleanup(() => RebuildIndex());

        private void Cleanup(Action action)
        {
            try { action(); }
            catch (IOException ex) { LastMaintenanceWarning = ex.Message; }
            catch (UnauthorizedAccessException ex) { LastMaintenanceWarning = ex.Message; }
        }

        private string[] RebuildIndex()
        {
            string[] names = Directory.GetDirectories(Root, Prefix + "*")
                .Where(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0 && Generations(p).Length > 0)
                .Select(DecodeName).Where(s => s != null).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            // 文件长短或索引时间不能证明可读，读档时独立校验包体。损坏的槽仍显示，交给用户显式处理。
            string index = Path.Combine(Root, "slots.index");
            byte[] content = Utf8.GetBytes(string.Join("\n", names));
            Cleanup(() =>
            {
                string temp = Checked(index + ".tmp");
                Checked(index);
                if (File.Exists(index) && new FileInfo(index).Length == content.Length &&
                    File.ReadAllBytes(index).SequenceEqual(content)) return;
                File.Delete(temp);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(content, 0, content.Length);
                    stream.Flush(true);
                }
                File.Delete(index);
                File.Move(temp, index);
            });
            return names;
        }
    }
}
