using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using LastBatch;
using static Checks;
using Activity=LastBatch.Activity;

static class Stress
{
    static int problems;
    static void Check(bool pass,string name)
    {
        if(pass)Expect(pass,name);
        else {problems++;Console.WriteLine("  FAIL  "+name);}
    }
    static bool Until(Func<bool> ready,int timeout=10000)
    {
        var sw=Stopwatch.StartNew();
        while(!ready() && sw.ElapsedMilliseconds<timeout) Thread.Sleep(60);
        return ready();
    }
    static void BulkDrop(string dir)
    {
        var files=Directory.GetFiles(dir).OrderBy(path=>path).Take(5001).ToArray();
        Desktop.Setup().ShutdownMode=System.Windows.ShutdownMode.OnExplicitShutdown;
        using(var ui=new App()){
            Render(ui.Window,"drop-test");
            var elapsed=Stopwatch.StartNew();
            long previous=0,worst=0;
            int ticks=0;
            var clock=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(16)};
            clock.Tick+=(s,e)=>{var now=elapsed.ElapsedMilliseconds;ticks++;worst=Math.Max(worst,now-previous);previous=now;};
            void Transfer(int count,bool cancel=false){
                Task request=null;
                ui.Window.Dispatcher.BeginInvoke(new Action(()=>{
                    request=ui.Drop(files.Take(count).ToArray());
                    if(cancel)Escape(ui.Window);
                }));
                var wait=Stopwatch.StartNew();
                while((request==null || !request.IsCompleted) && wait.ElapsedMilliseconds<30000)Pump(10);
                if(request==null || !request.IsCompleted)throw new TimeoutException("bulk drop timeout");
                request.GetAwaiter().GetResult();
            }
            Transfer(5000,true);
            Check(ui.Engine.Snapshot().Length==0 && ui.Window.AllowDrop,"cancel drop returns to idle without adding anything");
            Transfer(5001);
            Check(ui.Engine.Snapshot().Length==0 && ui.Window.AllowDrop && ui.Get<System.Windows.Controls.TextBlock>("Status").Text.Contains("5,000"),"5001-file drop rejected as a whole");
            clock.Start();elapsed.Restart();
            Transfer(5000);
            Pump(50);clock.Stop();
            Console.WriteLine("5000-file window drop: "+elapsed.ElapsedMilliseconds+" ms including 50ms settle, timer ticks="+ticks+", max gap="+worst+" ms");
            Check(!ui.Engine.Running && ui.Engine.Snapshot().Single().Count==5000 && ui.Window.AllowDrop,"5000-file drop supported without a watcher");
            Task<string[]> cancelling=null;
            ui.Window.Dispatcher.BeginInvoke(new Action(()=>{cancelling=ui.Prepare();Escape(ui.Window);}));
            for(int t=0;t<200 && (cancelling==null || !cancelling.IsCompleted);t++)Pump(10);
            Check(cancelling!=null && cancelling.IsCompleted && cancelling.Result.Length==0 && ui.Window.AllowDrop,"escape cancels outgoing validation with no payload");
            cancelling=null;
            ui.Window.Dispatcher.BeginInvoke(new Action(()=>{
                cancelling=ui.Prepare(forDrag:true);
                ui.Window.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=System.Windows.UIElement.PreviewMouseLeftButtonUpEvent});
            }));
            for(int t=0;t<200 && (cancelling==null || !cancelling.IsCompleted);t++)Pump(10);
            Check(cancelling!=null && cancelling.IsCompleted && cancelling.Result.Length==0 && ui.Window.AllowDrop,"early mouse release cancels pending drag without payload");
            previous=worst=ticks=0;clock.Start();elapsed.Restart();
            var outgoing=ui.Files();Pump(35);clock.Stop();
            Console.WriteLine("5000-file metadata recheck including 35ms settle: "+elapsed.ElapsedMilliseconds+" ms, timer ticks="+ticks+", max gap="+worst+" ms");
            Check(outgoing.Length==5000 && outgoing.Distinct().Count()==5000,"whole batch recheck matches 5000 distinct files");
            var query=ui.Get<System.Windows.Controls.TextBox>("Search");
            query.Text=Path.GetFileName(files[4999]);
            Check(ui.Files().SequenceEqual(new[]{files[4999]}),"filter after maximum drop returns only requested path");
            ui.Window.Close();
        }
    }
    public static int Run(string root)
    {
        var p=Process.GetCurrentProcess();
        string[] dirs=Enumerable.Range(0,16).Select(i=>Directory.CreateDirectory(Path.Combine(root,"接收_"+i)).FullName).ToArray();
        using(var engine=new Activity()){
            int updates=0;
            engine.Updated+=()=>Interlocked.Increment(ref updates);
            engine.Start(dirs,true);
            TimeSpan before=p.TotalProcessorTime;
            Thread.Sleep(2500);
            Console.WriteLine("Idle CPU (16 watchers, 2500ms): "+(p.TotalProcessorTime-before).TotalMilliseconds+"ms");
            Check(engine.Pending==0 && updates==0,"idle notification count");
            engine.SetSession(true);
            var sw=Stopwatch.StartNew();
            Parallel.For(0,16,new ParallelOptions{MaxDegreeOfParallelism=4},i=>{
                for(int j=0;j<100;j++) {
                    string path=Path.Combine(dirs[i],"文件📦_"+j+".png");
                    File.WriteAllText(path+".tmp","draft");
                    File.Move(path+".tmp",path);
                    if(j%5==0)File.Delete(path);
                    else if(j%7==0)File.WriteAllText(path,"changed");
                }
            });
            bool quiet=Until(()=>engine.Pending==0 && engine.Snapshot().Sum(g=>g.Count)>=1280,15000);
            engine.SetSession(false);
            var snap=engine.Snapshot();
            Console.WriteLine("16-folder burst: "+snap.Sum(g=>g.Count)+" in "+sw.ElapsedMilliseconds+"ms, "+updates+" refreshes. "+engine.Warning);
            Check(quiet && snap.Length==1 && snap[0].Count==1280 && snap[0].Files.All(Paths.Current),"16 roots with concurrent create, rename, rewrite and delete");
            engine.Clear();
            var locked=Path.Combine(dirs[0],"延迟关闭.dat");
            using(var stream=new FileStream(locked,FileMode.Create,FileAccess.Write,FileShare.Read)){
                stream.WriteByte(17);stream.Flush(true);
                Thread.Sleep(11000);
                Check(!engine.Snapshot().Any(),"no premature delivery while writer held for 11s");
            }
            Check(Until(()=>engine.Snapshot().Any(g=>g.Files.Any(x=>x.File==locked)),4500),"file delivered after long-held writer closes");
            engine.Clear();
            string moving=Directory.CreateDirectory(Path.Combine(root,"external")).FullName;
            for(int i=0;i<5300;i++)File.WriteAllText(Path.Combine(moving,"frame_"+i+".txt"),"x");
            string target=Path.Combine(dirs[1],"移入");
            Directory.Move(moving,target);
            Thread.Sleep(800);
            Until(()=>engine.Pending==0,25000);
            int total=engine.Snapshot().Sum(g=>g.Count);
            Console.WriteLine("Moved 5300, retained="+total+" / "+engine.Warning);
            Check(total==5000 && engine.Warning.Length>0,"bounded history with visible truncation");
            engine.Clear();
            engine.Stop();
            Directory.Move(target,moving);
            BulkDrop(moving);
            for(int i=5300;i<10080;i++)File.Create(Path.Combine(moving,"frame_"+i+".txt")).Dispose();
            engine.Start(new[]{dirs[1]},true);
            sw.Restart();
            Directory.Move(moving,target);
            bool alerted=Until(()=>engine.Warning.Length>0,8000);
            bool drained=Until(()=>engine.Pending==0,35000);
            Console.WriteLine("10080 injected; after "+sw.ElapsedMilliseconds+"ms, queued="+engine.Pending+"; warning="+engine.Warning);
            Check(alerted && drained && engine.Snapshot().Sum(g=>g.Count)<=5000 && engine.Warning.Contains("不完整"),"visible overflow, bounded memory and drain");
            engine.Clear();
            File.WriteAllText(Path.Combine(dirs[1],"after.txt"),"recovered");
            Check(Until(()=>engine.Snapshot().Any(bat=>bat.Files.Any(f=>f.Name=="after.txt"))),"first write after overload is delivered");
            engine.Stop();engine.Clear();
            engine.Start(dirs,true);
            string b=dirs[2],newDir=b+"-renamed";
            Directory.Move(b,newDir);
            File.WriteAllText(Path.Combine(newDir,"new-location.txt"),"written");
            Thread.Sleep(2800);
            Console.WriteLine("Root moved: "+engine.Warning);
            Check(engine.Warning.Length>0 || !engine.Running,"renamed watched root cannot silently claim healthy");
            engine.Stop();
            Directory.Move(newDir,b);
            engine.Clear();
            engine.Start(new[]{b},false);
            Directory.Move(b,newDir);
            Directory.CreateDirectory(b);
            Check(Until(()=>!engine.Running,4000) && engine.Warning.Length>0,"same path, different directory identity detected");
            engine.Clear();
            engine.Start(new[]{dirs[3]},true);
            for(int i=0;i<100;i++) File.WriteAllText(Path.Combine(dirs[3],"pending"+i+".txt"),"old");
            Thread.Sleep(80);
            engine.Stop();engine.Start(new[]{dirs[4]},false);
            File.WriteAllText(Path.Combine(dirs[4],"now.txt"),"new");
            Check(Until(()=>engine.Snapshot().Any()) && engine.Snapshot().Single().Files.Single().Name=="now.txt","stale callbacks cannot cross a restart");
            int handles=p.HandleCount;
            for(int i=0;i<80;i++){engine.Stop();engine.Start(new[]{dirs[5]},false);}
            Check(engine.Running && engine.Pending==0,"80 rapid restart cycles");
            Thread.Sleep(500);p.Refresh();
            Console.WriteLine("Restart handle count: "+handles+" -> "+p.HandleCount);
            Check(p.HandleCount<=handles+24,"no per-restart handle growth");
        }
        Console.WriteLine("Peak working set (test process) "+p.PeakWorkingSet64/1048576+" MiB; failures="+problems);
        return problems==0?0:1;
    }
}
