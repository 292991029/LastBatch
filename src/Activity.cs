using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace LastBatch
{
    internal static class Paths
    {
        internal static string Normalize(string path)
        {
            string full=Path.GetFullPath(path);
            return full.Length>3 ? full.TrimEnd('\\') : full;
        }
        public static bool Inside(string path,string root)
        {
            return path.Equals(root,StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        }
        public static bool Ignore(string file)
        {
            string n=Path.GetFileName(file);
            if(n.StartsWith("~",StringComparison.Ordinal) || n.StartsWith(".~",StringComparison.Ordinal))return true;
            switch(n.ToLowerInvariant()) {
                case "desktop.ini":case "thumbs.db":case ".ds_store":case "lastbatch.settings":return true;
            }
            switch(Path.GetExtension(n).ToLowerInvariant()) {
                case ".tmp":case ".part":case ".crdownload":case ".download":case ".partial":case ".temp":case ".swp":case ".lock":case ".lck":return true;
            }
            foreach(var p in file.Split('\\')) {
                if(p.Equals(".git",StringComparison.OrdinalIgnoreCase) || p.Equals("node_modules",StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("$RECYCLE.BIN",StringComparison.OrdinalIgnoreCase) || p.Equals("System Volume Information",StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        public static bool Skip(FileAttributes a) => (a&(FileAttributes.Offline|FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden|(FileAttributes)0x40000|(FileAttributes)0x400000))!=0;
        public static void ValidateDirectory(string root)
        {
            if(root.StartsWith(@"\\") || root.Length<=3 || new DriveInfo(Path.GetPathRoot(root)).DriveType==DriveType.Network)
                throw new IOException("请选择本地子文件夹，不支持整个磁盘或网络共享。");
            if(!Directory.Exists(root)) throw new IOException("找不到目录或没有读取权限。");
            for(string p=root;p!=null && p.Length>3;p=Path.GetDirectoryName(p)) {
                if((File.GetAttributes(p)&(FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x40000|(FileAttributes)0x400000))!=0)
                    throw new IOException("此目录包含链接或离线占位符，请直接选择本地目录。");
            }
        }
        public static bool Current(Recent f)
        {
            try {
                var info=new FileInfo(f.File);
                return info.Exists && !Skip(info.Attributes) && info.Length==f.Bytes && info.LastWriteTimeUtc==f.Stamp;
            } catch {return false;}
        }
    }

    // Native folder notifications are hints, never unique operation identifiers.
    // No directory enumeration at subscription time. Probe only after a quiet
    // interval and wait for two matching observations before offering a file.
    internal sealed class Activity: IDisposable
    {
        sealed class Dirty
        {
            public string Path;
            public Change Change;
            public DateTime Time,Due,LastWrite;
            public int Session,Attempts;
            public long Length=-1;
        }
        const int QueueLimit=10000;
        readonly object gate=new object();
        readonly Dictionary<string,Dirty> queue=new Dictionary<string,Dirty>(StringComparer.OrdinalIgnoreCase);
        readonly History recent=new History();
        readonly List<FileSystemWatcher> watches=new List<FileSystemWatcher>();
        readonly Timer worker,health;
        readonly object lifecycle=new object();
        RootHealth[] roots=Array.Empty<RootHealth>();
        int inspecting;
        bool running,disposed,scheduled;
        int session,serial,epoch,dropSerial;
        string warning="";
        public event Action Updated;
        public string Warning {get{lock(gate) return warning+(recent.Trimmed?"  仅保留近期批次，早期记录已截断。":"");}}
        public int Session {get{lock(gate)return session;}}
        public bool Running {get{lock(gate)return running;}}
        public int Pending {get{lock(gate)return queue.Count;}}
        internal Batch[] Snapshot(){lock(gate)return recent.Snapshot();}
        public Activity() {
            worker=new Timer(Process,null,Timeout.Infinite,Timeout.Infinite);
            health=new Timer(CheckRoots,null,Timeout.Infinite,Timeout.Infinite);
        }
        void CheckRoots(object unused)
        {
            if(Interlocked.Exchange(ref inspecting,1)!=0)return;
            try {
                RootHealth[] probe;int generation;
                lock(gate){ if(!running || disposed)return;probe=roots; generation=epoch; }
                foreach(var item in probe) if(!item.Valid()) {
                    Invalidate(generation,"目录不可用或已被替换，监听已暂停。请检查 "+item.Path);
                    break;
                }
            } finally {Volatile.Write(ref inspecting,0);}
        }
        void Invalidate(int generation,string reason)
        {
            lock(lifecycle) {
                lock(gate) {
                    if(disposed || !running || generation!=epoch)return;
                    warning=reason;
                }
                StopCore();
            }
            Updated?.Invoke();
        }
        internal int AddFiles(List<FileInfo> files)
        {
            lock(gate) {
                if(disposed)throw new ObjectDisposedException(nameof(Activity));
                // Negative ids separate drag gestures from positive Ctrl+R sessions.
                int id=--dropSerial;
                var time=DateTime.UtcNow;
                foreach(var file in files)
                    recent.Add(new Recent(file.FullName,file.Length,file.LastWriteTimeUtc,time,Change.Dropped,id));
                return id;
            }
        }
        public void SetSession(bool start)
        {
            lock(gate){if(start && running){if(session==0)session=++serial;}else session=0;}
        }
        public void Clear()
        {
            lock(gate){queue.Clear();recent.Clear();warning="";session=0;}
            Updated?.Invoke();
        }
        public static void Validate(string[] paths,bool recursive)
        {
            var seen=new List<string>();
            foreach(var raw in paths) {
                string folder=Paths.Normalize(raw);
                Paths.ValidateDirectory(folder);
                if(seen.Any(p=>p.Equals(folder,StringComparison.OrdinalIgnoreCase) ||
                      recursive && (Paths.Inside(p,folder)||Paths.Inside(folder,p))))
                    throw new IOException("目录重复或相互包含，请只保留一个。");
                seen.Add(folder);
            }
        }
        public void Start(string[] paths,bool recursive,bool clearHistory=false)
        {
            lock(lifecycle) StartCore(paths,recursive,clearHistory);
        }
        void StartCore(string[] paths,bool recursive,bool clearHistory=false)
        {
            Validate(paths,recursive);
            var normalized=paths.Select(Paths.Normalize).ToArray();
            var identities=normalized.Select(p=>new RootHealth(p)).ToArray();
            var created=new List<FileSystemWatcher>(normalized.Length);
            try {
                foreach(var folder in normalized) {
                    created.Add(new FileSystemWatcher(folder,"*") {
                        IncludeSubdirectories=recursive, InternalBufferSize=32768,
                        NotifyFilter=NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                    });
                }
            } catch {
                foreach(var w in created) w.Dispose();
                throw;
            }
            StopCore();
            int generation;
            lock(gate) {
                if(disposed) {
                    foreach(var w in created) w.Dispose();
                    throw new ObjectDisposedException(nameof(Activity));
                }
                if(clearHistory) recent.Clear();
                roots=identities;
                running=normalized.Length>0;generation=epoch;recursiveMode=recursive;
                warning="";
            }
            try {
                for(int i=0;i<created.Count;i++) {
                    string folder=normalized[i];
                    var watcher=created[i];
                    watches.Add(watcher);
                    watcher.Created+=(s,e)=>Enqueue(generation,e.FullPath,Change.Arrived);
                    watcher.Changed+=(s,e)=>Enqueue(generation,e.FullPath,Change.Written);
                    watcher.Deleted+=(s,e)=>Enqueue(generation,e.FullPath,Change.Removed);
                    watcher.Renamed+=(s,e)=>{
                        Enqueue(generation,e.OldFullPath,Change.Removed);
                        Enqueue(generation,e.FullPath,Change.Renamed);
                    };
                    watcher.Error+=(s,e)=>{
                        if(e.GetException() is InternalBufferOverflowException)
                            Warn(generation,"变化太密集，可能漏记文件。请到原目录核对。");
                        else ThreadPool.QueueUserWorkItem(_=>Invalidate(generation,"监听已中断并暂停，请检查 "+folder));
                    };
                    watcher.EnableRaisingEvents=true;
                }
                if(running)health.Change(1500,1500);
            } catch {
                foreach(var w in created) if(!watches.Contains(w)) w.Dispose();
                StopCore();
                throw;
            }
        }
        public void Stop(){lock(lifecycle)StopCore();}
        void StopCore()
        {
            lock(gate){
                if(disposed)return;
                health.Change(Timeout.Infinite,Timeout.Infinite);
                epoch++;running=false;queue.Clear();session=0;
            }
            foreach(var w in watches)w.Dispose();
            watches.Clear();
        }
        public void Dispose()
        {
            lock(lifecycle){
                StopCore();
                lock(gate){disposed=true;worker.Dispose();health.Dispose();}
            }
        }
        void Warn(int generation,string text)
        {
            bool notify;
            lock(gate){
                notify=running && generation==epoch && warning!=text;
                if(notify)warning=text;
            }
            if(notify)Updated?.Invoke();
        }
        void Enqueue(int generation,string path,Change change,Dirty parent=null)
        {
            if(string.IsNullOrEmpty(path) || Paths.Ignore(path))return;
            var now=DateTime.UtcNow;
            bool overflow=false;
            lock(gate) {
                if(!running || generation!=epoch || (parent!=null && !IsCurrent(generation,parent)))return;
                queue.TryGetValue(path,out var old);
                if(old!=null && parent!=null) return;
                if(old==null && queue.Count>=QueueLimit) overflow=true;
                else {
                    int captured=parent?.Session??session;
                    if(change==Change.Written && captured==0 && old!=null && old.Change!=Change.Removed) captured=old.Session;
                    if(change==Change.Written && old!=null && (old.Change==Change.Arrived || old.Change==Change.Renamed)) change=old.Change;
                    queue[path]=new Dirty{Path=path,Time=parent?.Time??now,Session=captured,Change=change,Due=change==Change.Removed?now:now.AddMilliseconds(350)};
                    if(!scheduled){scheduled=true;worker.Change(150,Timeout.Infinite);}
                }
            }
            if(overflow)Warn(generation,"队列已满，记录不完整。请到原目录核对。");
        }
        void Process(object state)
        {
            Dirty[] work;
            int generation,revision;
            lock(gate) {
                if(disposed)return;
                generation=epoch;revision=recent.Revision;
                var now=DateTime.UtcNow;
                work=queue.Values.Where(e=>e.Due<=now).Take(384).ToArray();
            }
            try {
                foreach(var e in work) {
                    lock(gate) if(!IsCurrent(generation,e)) continue;
                    try { Probe(generation,e); }
                    catch(Exception ex) {
                        if(ex is FileNotFoundException || ex is DirectoryNotFoundException) {Finish(generation,e,null); continue;}
                        // Retry sharing/lock violations even if a writer closes without
                        // issuing a new Changed event. Do not spin on permission errors.
                        int code=ex.HResult & 0xffff;
                        if(ex is IOException && (code==32 || code==33) &&
                            (DateTime.UtcNow-e.Time).TotalMinutes<5) {
                            e.Due=DateTime.UtcNow.AddMilliseconds(Math.Min(3000,500+250*e.Attempts++));
                            continue;
                        }
                        Finish(generation,e,null);
                        Warn(generation,"有文件无法访问或持续占用，已跳过。请核对原目录。");
                    }
                }
            } finally {
                bool notify;
                lock(gate){
                    notify=running && epoch==generation && recent.Revision!=revision;
                    scheduled=running && !disposed && queue.Count>0;
                    if(scheduled)worker.Change(queue.Count>384?45:180,Timeout.Infinite);
                }
                if(notify)Updated?.Invoke();
            }
        }
        bool IsCurrent(int generation,Dirty e) => running && generation==epoch && queue.TryGetValue(e.Path,out var current) && current==e;
        void Finish(int generation,Dirty e,Recent result)
        {
            lock(gate) {
                if(!IsCurrent(generation,e))return;
                queue.Remove(e.Path);
                if(result!=null) recent.Add(result);else recent.Forget(e.Path,e.Change==Change.Removed);
            }
        }
        void Probe(int generation,Dirty e)
        {
            if(e.Change==Change.Removed){Finish(generation,e,null);return;}
            var attr=File.GetAttributes(e.Path);
            if(Paths.Skip(attr)){Finish(generation,e,null);return;}
            if((attr&FileAttributes.Directory)!=0) {
                if(e.Change!=Change.Written && RecursiveEnabled(generation,e)) {
                    // Renaming/moving a directory may raise only one event.
                    int count=0;
                    foreach(string path in Directory.EnumerateFileSystemEntries(e.Path)) {
                        if(++count>QueueLimit){Warn(generation,"移入目录较大，记录可能不完整。");break;}
                        lock(gate) if(!IsCurrent(generation,e))return;
                        Enqueue(generation,path,Change.Arrived,e);
                    }
                }
                Finish(generation,e,null);return;
            }
            var info=new FileInfo(e.Path);
            long size=info.Length;DateTime stamp=info.LastWriteTimeUtc;
            if(e.Length!=size || e.LastWrite!=stamp) {
                e.Length=size;e.LastWrite=stamp;e.Due=DateTime.UtcNow.AddMilliseconds(320);return;
            }
            // Check for an active writer without reading or executing the file.
            using(var probe=new FileStream(e.Path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                if(probe.Length!=size) {e.Length=-1;e.Due=DateTime.UtcNow.AddMilliseconds(320);return;}
            }
            Finish(generation,e,new Recent(e.Path,size,stamp,e.Time,e.Change,e.Session));
        }
        bool recursiveMode;
        bool RecursiveEnabled(int generation,Dirty e) {lock(gate)return IsCurrent(generation,e) && recursiveMode;}
    }
}
