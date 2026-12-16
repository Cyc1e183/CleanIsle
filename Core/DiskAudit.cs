using System.Security.Cryptography;
namespace Jingyu;

public record CopySet(string[] Paths,long FileBytes,long Allocated,bool Linked,string Digest);
public record DiskAudit(CopySet[] Copies,int Paths,int PhysicalFiles,long Logical,long Allocated,long Eligible,int Skipped);

public sealed partial class Cleaner
{
    // Size is only a prefilter. Compare physical IDs before hashing and never promote a match to a deletion candidate.
    public DiskAudit Audit(ScanResult scan,CancellationToken token=default,IProgress<string>? progress=null)
    {
        var eligible=scan.Files.ToDictionary(f=>f.Path,Paths);
        var files=scan.AuditFiles.Concat(eligible.Keys).Concat(scan.Updates.Where(x=>!x.Metadata).Select(x=>x.Path)).Distinct(Paths);
        var storage=new Dictionary<(uint,ulong),(NativeFile.Stamp Id,List<string> Names,long Allocation,uint Links)>();
        long logical=0, allocated=0, selected=0; int count=0, skipped=0;
        foreach(string path in files)
        {
            token.ThrowIfCancellationRequested();
            if(Protected(path)) continue;
            using var h=NativeFile.Open(path);
            if(NativeFile.Measurement(h,path) is not {} data) { skipped++;continue; }
            var key=(data.Stamp.Volume,data.Stamp.Id);
            if(!storage.TryGetValue(key,out var entry))
            {
                entry=(data.Stamp,[],data.Allocated,data.Links);
                storage.Add(key,entry);allocated+=data.Allocated;
                if(data.Links==1 && eligible.TryGetValue(path,out var item) && item.Stamp==data.Stamp) selected+=entry.Allocation;
            }
            entry.Names.Add(path);logical+=data.Stamp.Size;count++;
            if(count%2048==0)progress?.Report($"正在核对磁盘分配  ·  {count:N0} 个路径");
        }
        var copies=storage.Values.Where(f=>f.Names.Count>1).Select(f=>new CopySet(f.Names.ToArray(),f.Id.Size,f.Allocation,true,"" )).ToList();
        var buffer=new byte[256*1024];
        foreach(var group in storage.Values.Where(f=>f.Id.Size>=1024*1024).GroupBy(f=>f.Id.Size).Where(g=>g.Count()>1))
        {
            var hashes=new Dictionary<string,List<(string Path,long Bytes)>>();
            foreach(var file in group)
            {
                token.ThrowIfCancellationRequested();
                string path=file.Names[0];
                try
                {
                    using var h=NativeFile.Open(path,read:true);
                    if(NativeFile.Measurement(h,path)?.Stamp!=file.Id){skipped++;continue;}
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long pos=0;
                    while(pos<file.Id.Size)
                    {
                        token.ThrowIfCancellationRequested();
                        int n=RandomAccess.Read(h,buffer.AsSpan(0,(int)Math.Min(file.Id.Size-pos,buffer.Length)),pos);
                        if(n==0)throw new EndOfStreamException();
                        pos+=n;hash.AppendData(buffer,0,n);
                    }
                    var digest=Convert.ToHexString(hash.GetHashAndReset());
                    if(!hashes.TryGetValue(digest,out var same)) hashes[digest]=same=[];
                    same.Add((path,file.Allocation));
                }
                catch(Exception ex) when(IoError(ex)) { skipped++; }
            }
            foreach(var (hash,duplicates) in hashes.Where(x=>x.Value.Count>1))
                copies.Add(new(duplicates.Select(f=>f.Path).ToArray(),group.Key,duplicates.Sum(f=>f.Bytes),false,hash));
        }
        return new(copies.OrderByDescending(c=>c.Allocated).ToArray(),count,storage.Count,logical,allocated,selected,skipped);
    }
}
