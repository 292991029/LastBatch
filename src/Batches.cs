using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace LastBatch
{
    internal enum Change { Written, Arrived, Renamed, Removed, Dropped }

    internal sealed class Recent
    {
        public readonly string File;
        public readonly long Bytes;
        public readonly DateTime Stamp,Time;
        public readonly Change Action;
        public readonly int Session;
        public string Name => Path.GetFileName(File);
        public string Folder => Path.GetDirectoryName(File);
        public string Ext => Path.GetExtension(File).TrimStart('.').ToUpperInvariant();
        public string Family { get; private set; }
        public string Sequence { get; private set; }
        public string Size => Desktop.Size(Bytes);
        public string Clock => Time.ToLocalTime().ToString("HH:mm:ss");
        public string Label => Action==Change.Dropped?"拖入":Action==Change.Arrived?"新增":Action==Change.Renamed?"改名移入":"写入";
        public string Type => Look.TypeOf(Ext);
        public string Badge => Ext.Length==0 ? "FILE" : Ext.Length>5 ? Ext.Substring(0,5) : Ext;
        internal Recent(string file,long bytes,DateTime stamp,DateTime at,Change change,int session)
        {
            File=file;Bytes=bytes;Time=at;Stamp=stamp;Action=change;Session=session;
            Family=Classify(Ext);
            string stem=Path.GetFileNameWithoutExtension(file);
            int i=stem.Length;
            while(i>0 && Char.IsDigit(stem[i-1])) i--;
            Sequence=i<stem.Length ? stem.Substring(0,i)+"|"+Ext : null;
        }
        static string Classify(string extension)
        {
            switch(extension) {
                case "PNG": case "JPG": case "JPEG": case "HEIC": case "BMP": case "WEBP": case "GIF": case "TIFF": case "TIF": case "SVG": case "PSD": case "EXR": case "AVIF": case "RAW": return "图片";
                case "PDF": case "DOC": case "DOCX": case "XLS": case "XLSX": case "PPT": case "PPTX": case "ODT": case "RTF": case "WPS": case "MD": case "TXT": case "CSV": return "文档";
                case "MP3": case "WAV": case "MP4": case "MOV": case "WEBM": case "M4A": case "MKV": case "FLAC": case "AVI": case "OGG": return "媒体";
                case "ZIP": case "7Z": case "TAR": case "GZ": case "RAR": return "压缩包";
                default: return extension=="" ? "文件" : extension+" 文件";
            }
        }
    }
    internal sealed class Batch
    {
        public int Id,Session;
        public List<Recent> Files;
        public DateTime Last;
        public int Count=>Files.Count;
        public int OriginalCount;
        // Return a view of each batch so the list, selection, drag and clipboard agree.
        public static Batch[] Matching(Batch[] source,string query)
        {
            if(query.Length==0)return source;
            var matches=new List<Batch>();
            foreach(var g in source) {
                var files=g.Files.FindAll(f=>f.File.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
                if(files.Count>0)matches.Add(new Batch{Id=g.Id,Session=g.Session,Files=files,
                    OriginalCount=g.Count,Last=files[files.Count-1].Time});
            }
            return matches.OrderByDescending(g=>g.Last).ToArray();
        }
        public string Mark => Session!=0 ? "session" : Files[0].Type;
        public string Title => Session<0?"手动拖入":Session>0 ? "手动记录 "+Session : Files[0].Family;
        public string Caption => Title+"  ·  "+Count.ToString("N0")+" 项";
        public string Subtitle => Session<0?"临时批次":Session>0 ? "指定时间段" : Path.GetFileName(Files[0].Folder) is string s && s.Length>0 ? s : Files[0].Folder;
        public string Clock => Last.ToLocalTime().ToString(Last.ToLocalTime().Date==DateTime.Today?"HH:mm:ss":"MM-dd HH:mm");
        public string Size => Desktop.Size(Files.Sum(x=>x.Bytes));
        public string Location => Files.Select(x=>x.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1 ? Files[0].Folder : "来自多个文件夹";
        public string Times => Files[0].Time.ToLocalTime().ToString("HH:mm:ss")+" – "+Clock;
    }
    // Only current paths are retained: an overwritten path is not an old version.
    internal sealed class History
    {
        internal const int MaxItems=5000, MaxBatches=60;
        sealed class Group
        {
            public int Id,Session;
            public string Dir,Family,Sequence;
            public DateTime Last;
            public Dictionary<string,Recent> Items=new Dictionary<string,Recent>(StringComparer.OrdinalIgnoreCase);
        }
        readonly Dictionary<string,Group> byPath=new Dictionary<string,Group>(StringComparer.OrdinalIgnoreCase);
        readonly List<Group> groups=new List<Group>();
        readonly SortedSet<Recent> oldestFirst=new SortedSet<Recent>(Comparer<Recent>.Create((a,b)=>{
            int order=a.Time.CompareTo(b.Time);
            return order!=0?order:StringComparer.OrdinalIgnoreCase.Compare(a.File,b.File);
        }));
        int serial;
        public bool Trimmed {get; private set;}
        public int Revision {get; private set;}
        public void Clear(){groups.Clear();byPath.Clear();oldestFirst.Clear();Revision++;Trimmed=false;}
        public void Forget(string path,bool subtree=false)
        {
            if(byPath.TryGetValue(path,out var g)) {
                var removed=g.Items[path];
                oldestFirst.Remove(removed);byPath.Remove(path);g.Items.Remove(path);
                if(g.Items.Count==0) groups.Remove(g);
                else if(removed.Time==g.Last) g.Last=g.Items.Values.Max(x=>x.Time);
                Revision++;
            } else if(subtree) {
                string prefix=path.TrimEnd('\\')+"\\";
                foreach(string file in byPath.Keys.Where(f=>f.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray()) Forget(file);
            }
        }
        static bool Match(Group g,Recent f)
        {
            if(f.Session!=0 || g.Session!=0) return f.Session==g.Session;
            if(!string.Equals(g.Dir,f.Folder,StringComparison.OrdinalIgnoreCase) || g.Family!=f.Family) return false;
            bool numbered=f.Sequence!=null && string.Equals(g.Sequence,f.Sequence,StringComparison.OrdinalIgnoreCase);
            return Math.Abs((f.Time-g.Last).TotalSeconds)<=(numbered?90:5);
        }
        public void Add(Recent f)
        {
            var group=groups.Where(x=>Match(x,f)).OrderByDescending(x=>x.Last).FirstOrDefault();
            if(byPath.TryGetValue(f.File,out var old) && old!=group) Forget(f.File);
            if(group==null) {
                group=new Group{Id=++serial,Session=f.Session,Dir=f.Folder,Family=f.Family,Sequence=f.Sequence,Last=f.Time};
                groups.Add(group);
            }
            if(f.Time>=group.Last) {group.Last=f.Time;if(f.Sequence!=null)group.Sequence=f.Sequence;}
            if(group.Items.TryGetValue(f.File,out var prior)) oldestFirst.Remove(prior);
            oldestFirst.Add(f);
            byPath[f.File]=group;group.Items[f.File]=f;Revision++;
            if(groups.Count>MaxBatches) {
                var expired=groups.OrderBy(x=>x.Last).First();
                foreach(var item in expired.Items.Values) {byPath.Remove(item.File);oldestFirst.Remove(item);}
                groups.Remove(expired);Trimmed=true;
            }
            if(byPath.Count>MaxItems) {
                Forget(oldestFirst.Min.File);
                Trimmed=true;
            }
        }
        public static Batch[] Example()
        {
            var h=new History();
            var time=DateTime.Today.AddHours(14).AddMinutes(35).ToUniversalTime();
            void Add(string file,int seconds,long size) {
                var at=time.AddSeconds(seconds);
                h.Add(new Recent(@"示例\"+file,size,at,at,Change.Arrived,0));
            }
            Add(@"下载\海报素材.zip",-210,13457000);
            Add(@"文档\项目说明.pdf",-80,370590);
            Add(@"截图\屏幕截图 01.png",-35,194562);
            Add(@"截图\屏幕截图 02.png",-34,216546);
            for(int i=1;i<=12;i++) Add(@"导出\海报切片_"+i.ToString("00")+".png",i/3,100000+i*32015);
            return h.Snapshot();
        }
        public Batch[] Snapshot() => groups.Select(g=>{
            var files=g.Items.Values.OrderBy(x=>x.Time).ThenBy(x=>x.File,StringComparer.OrdinalIgnoreCase).ToList();
            return new Batch{Id=g.Id,Session=g.Session,Files=files,Last=files.Last().Time};
        }).OrderByDescending(g=>g.Last).ThenByDescending(g=>g.Id).ToArray();
    }
}
