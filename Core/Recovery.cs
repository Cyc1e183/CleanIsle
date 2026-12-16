using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Jingyu;

public sealed record RecoveryBatch(string Id, DateTime Time, int Count, long Original, long Stored, string Summary);
public sealed record BackupResult(CleanResult Result, RecoveryBatch? Batch);

public sealed partial class Cleaner
{
    public string DataFolder => Path.Combine(locations.Local, "Jingyu");
    private string Vault => Path.Combine(DataFolder, "Recovery");
    private record SavedFile(string Path, long Size, long Modified, string Hash);
    private record Index(RecoveryBatch Batch, string Digest);
    private string Part(string id, string suffix)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("无效的恢复记录");
        return Path.Combine(Vault, id + suffix);
    }
    private static void EnsureLocal(string path)
    {
        var dir = new DirectoryInfo(path);
        var missing = new Stack<string>();
        while (!dir.Exists)
        {
            missing.Push(dir.FullName);
            dir = dir.Parent ?? throw new IOException("目标磁盘不可用");
        }
        if (!SafeDirectory(dir.FullName)) throw new IOException("目标目录包含链接或不在本地磁盘");
        while (missing.TryPop(out var next))
        {
            Directory.CreateDirectory(next);
            if (!SafeDirectory(next)) throw new IOException("目录已重定向");
        }
    }
    private Index ReadIndex(string id)
    {
        string path = Part(id, ".json");
        if (!SafeDirectory(Vault) || (File.GetAttributes(path) & NativeFile.Unsafe) != 0 || new FileInfo(path).Length > 1048576)
            throw new InvalidDataException("恢复记录异常");
        var index = JsonSerializer.Deserialize<Index>(File.ReadAllBytes(path));
        if (index?.Batch?.Id != id) throw new InvalidDataException("恢复记录不匹配");
        return index;
    }
    public RecoveryBatch[] Backups()
    {
        if (!Directory.Exists(Vault) || !SafeDirectory(Vault)) return [];
        var items = new List<RecoveryBatch>();
        foreach (var file in Directory.EnumerateFiles(Vault, "*.json"))
        {
            try { items.Add(ReadIndex(Path.GetFileNameWithoutExtension(file)).Batch); }
            catch (Exception e) when (IoError(e) || e is JsonException or InvalidDataException) { }
        }
        return items.OrderByDescending(b => b.Time).ToArray();
    }

    // Archive and read back every stream before allowing the first deletion. No permanent fallback.
    public BackupResult BackupAndClean(ScanResult scan, IEnumerable<Candidate> selected, IProgress<int>? progress = null, bool includeSensitive = false, CleanupTrace? trace=null,CancellationToken cancel=default)
    {
        var files = selected.Distinct().ToArray();
        if (files.Length == 0 || !files.ToHashSet().IsSubsetOf(scan.Files)) throw new ArgumentException("无效清单");
        int requested=files.Length;
        if (!includeSensitive)
        {
            foreach(var skipped in files.Where(f=>f.NeedsConsent)) trace?.Skip(skipped,"未单独确认");
            files=files.Where(f=>!f.NeedsConsent).ToArray();
        }
        cancel.ThrowIfCancellationRequested();
        if (files.Length==0) return new(new(0,0,requested),null);
        EnsureLocal(Vault);
        string id = Guid.NewGuid().ToString("N"), zip = Part(id, ".zip"), index = Part(id, ".json");
        var saved = new List<SavedFile>();
        var verified = new List<Candidate>();
        bool committed = false;
        long required=files.Sum(f=>f.Size)+files.Length*512L;
        if (new DriveInfo(Path.GetPathRoot(Vault)!).AvailableFreeSpace<required+16*1024*1024)
            throw new IOException("本机备份盘剩余空间不足，请减少本次文件数量。未执行清理。");
        using var archiveFile = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using (var archive = new ZipArchive(archiveFile, ZipArchiveMode.Create, true))
            {
                var buffer = new byte[81920];
                foreach (var file in files)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Protected(file.Path)) { trace?.Skip(file,"路径受保护"); continue; }
                    using var h = NativeFile.Open(file.Path, read: true);
                    if (h.IsInvalid) { trace?.Skip(file,CleanupTrace.OpenFailure()); continue; }
                    if (NativeFile.Inspect(h, file.Path) != file.Stamp) { trace?.Skip(file,"备份前文件复核未通过"); continue; }
                    using var output = archive.CreateEntry($"files/{saved.Count}", CompressionLevel.Fastest).Open();
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long position = 0;
                    while (position < file.Size)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int n = RandomAccess.Read(h, buffer.AsSpan(0, (int)Math.Min(file.Size - position, buffer.Length)), position);
                        if (n == 0) throw new IOException("备份期间文件发生变化");
                        hash.AppendData(buffer, 0, n); output.Write(buffer, 0, n); position += n;
                    }
                    saved.Add(new(file.Path, file.Size, file.Stamp.Modified, Convert.ToHexString(hash.GetHashAndReset())));
                    verified.Add(file);
                    if (saved.Count % 128 == 0) progress?.Report(-saved.Count);
                }
                using var metadata = archive.CreateEntry("manifest.json").Open();
                JsonSerializer.Serialize(metadata, saved);
            }
            if (verified.Count == 0) return new(new(0,0,requested), null);
            archiveFile.Flush(true);
            archiveFile.Position = 0;
            using (var check = new ZipArchive(archiveFile, ZipArchiveMode.Read, true))
            {
                using var meta = check.GetEntry("manifest.json")!.Open();
                if (!saved.SequenceEqual(JsonSerializer.Deserialize<SavedFile[]>(meta)!)) throw new IOException("清单校验失败");
                for (int i = 0; i < saved.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    using var input = check.GetEntry($"files/{i}")!.Open();
                    if (Convert.ToHexString(SHA256.HashData(input)) != saved[i].Hash) throw new IOException("备份校验失败");
                }
            }
            archiveFile.Position = 0;
            var batch = new RecoveryBatch(id, DateTime.Now, saved.Count, saved.Sum(f=>f.Size), archiveFile.Length,
                string.Join("、", verified.Select(f => f.Name).Distinct().Take(5)));
            var record = new Index(batch, Convert.ToHexString(SHA256.HashData(archiveFile)));
            cancel.ThrowIfCancellationRequested();
            using (var stream = new FileStream(index, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, record); stream.Flush(true);
            }
            committed = true;
            var hashes=verified.Select((f,i)=>(file:f,hash:saved[i].Hash)).ToDictionary(x=>x.file,x=>x.hash);
            var result = CleanCore(scan, verified, progress,hashes,includeSensitive,trace,cancel);
            return new(result with { Skipped = requested - result.Removed }, batch);
        }
        finally
        {
            if (!committed)
            {
                archiveFile.Dispose();
                File.Delete(zip);
            }
        }
    }
    public record PreviewItem(string Path,long Size,DateTime Modified);
    public PreviewItem[] Preview(string id)
    {
        var index=ReadIndex(id);
        using var source=OpenVerified(index);
        using var archive=new ZipArchive(source,ZipArchiveMode.Read);
        using var metadata=archive.GetEntry("manifest.json")!.Open();
        var files=JsonSerializer.Deserialize<SavedFile[]>(metadata)!;
        return files.Select(f=>new PreviewItem(f.Path,f.Size,DateTime.FromFileTime(f.Modified))).ToArray();
    }
    private FileStream OpenVerified(Index index)
    {
        string zip=Part(index.Batch.Id,".zip");
        if ((File.GetAttributes(zip) & NativeFile.Unsafe) != 0) throw new IOException("恢复包路径异常");
        var source=new FileStream(zip,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if (Convert.ToHexString(SHA256.HashData(source))!=index.Digest) throw new InvalidDataException("校验失败，恢复包已更改");
            source.Position=0;
            return source;
        }
        catch { source.Dispose(); throw; }
    }
    public CleanResult Restore(string id)
    {
        var index = ReadIndex(id);
        using var source=OpenVerified(index);
        using var archive = new ZipArchive(source, ZipArchiveMode.Read);
        using var metadata = archive.GetEntry("manifest.json")!.Open();
        var saved = JsonSerializer.Deserialize<SavedFile[]>(metadata)!;
        int restored = 0; long bytes = 0;
        for (int i = 0; i < saved.Length; i++)
        {
            var file = saved[i];
            try
            {
                if (Protected(file.Path) || !Path.IsPathFullyQualified(file.Path) || Path.GetFullPath(file.Path) != file.Path || file.Path[2..].Contains(':') || File.Exists(file.Path)) continue;
                var parent = Path.GetDirectoryName(file.Path)!;
                EnsureLocal(parent);
                string temp = Path.Combine(parent, $".jingyu-{Guid.NewGuid():N}.tmp");
                using var input = archive.GetEntry($"files/{i}")!.Open();
                using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    input.CopyTo(output); output.Flush(); output.Position = 0;
                    if (output.Length != file.Size || Convert.ToHexString(SHA256.HashData(output)) != file.Hash) throw new InvalidDataException("文件校验失败");
                    File.SetLastWriteTimeUtc(output.SafeFileHandle, DateTime.FromFileTimeUtc(file.Modified));
                    output.Dispose();
                    File.Move(temp, file.Path, false);
                    restored++; bytes += file.Size;
                }
                finally { output.Dispose(); if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (Exception e) when (IoError(e)) { }
        }
        return new(restored, bytes, saved.Length - restored);
    }
    public void Purge(string id)
    {
        var index = ReadIndex(id);
        foreach (var suffix in new[]{".zip", ".json"})
        {
            var path = Part(index.Batch.Id, suffix);
            using var h = NativeFile.Open(path, delete: true);
            if (NativeFile.Inspect(h, path) == null || !NativeFile.Erase(h)) throw new IOException("无法移除恢复包，文件被占用或已更改");
        }
    }
}
