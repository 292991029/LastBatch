using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;

namespace LastBatch
{
    // Resolve explicit drops only. A file is never permission to watch its parent.
    internal sealed class DropInput
    {
        internal readonly List<string> Folders=new List<string>();
        internal readonly List<FileInfo> Files=new List<FileInfo>();

        internal static DropInput Read(string[] paths,CancellationToken token)
        {
            var result=new DropInput();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parents=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var raw in paths){
                token.ThrowIfCancellationRequested();
                string path=Paths.Normalize(raw);
                if(!seen.Add(path))continue;
                if(seen.Count>History.MaxItems)throw new IOException("一次最多拖入 5,000 个文件，请分批添加。");
                string root=Path.GetPathRoot(path);
                if(path.StartsWith(@"\\") || path.Length<=3 || (roots.Add(root) && new DriveInfo(root).DriveType==DriveType.Network))
                    throw new IOException("请拖入本地文件或文件夹，不支持网络共享或整个磁盘。");
                string parent=Path.GetDirectoryName(path);
                if(parent.Length>3 && parents.Add(parent))Paths.ValidateDirectory(parent);
                var attr=File.GetAttributes(path);
                if((attr&FileAttributes.Directory)!=0){
                    Paths.ValidateDirectory(path);
                    result.Folders.Add(path);
                    if(result.Folders.Count>16)throw new IOException("最多选择 16 个监听目录。");
                } else {
                    if(Paths.Skip(attr) || Paths.Ignore(path))
                        throw new IOException("请移除临时、隐藏、链接或离线文件后重试。");
                    var info=new FileInfo(path);
                    info.Refresh();
                    if(!info.Exists || Paths.Skip(info.Attributes))throw new IOException("文件不可用，请检查后重试。");
                    // A metadata snapshot alone can look stable during an exclusive write.
                    try {
                        using(var probe=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                            if(probe.Length!=info.Length)throw new IOException("文件还在变化，请等保存完成后重试。");
                        }
                    }catch(IOException ex) when((ex.HResult&0xffff)==32 || (ex.HResult&0xffff)==33) {
                        throw new IOException("有文件正在写入或被占用，请稍后重新拖入。",ex);
                    }
                    result.Files.Add(info);
                }
                if(result.Files.Count>0 && result.Folders.Count>0)
                    throw new IOException("请分开拖入。文件直接组成一批，文件夹用于设置监听。");
            }
            if(seen.Count==0)throw new IOException("请拖入本地文件或文件夹。");
            return result;
        }
    }
}
