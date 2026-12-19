using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using LastBatch;
using static Checks;
using Activity=LastBatch.Activity;

class Tests
{
    static readonly DateTime T=DateTime.Today.AddHours(14).AddMinutes(35).ToUniversalTime();
    static Recent FileAt(string path,int seconds, int session=0,long size=305238)
        =>new Recent(path,size,T.AddSeconds(seconds),T.AddSeconds(seconds),Change.Arrived,session);
    static bool Wait(Func<bool> check,int ms=7000)
    {
        var watch=Stopwatch.StartNew();
        while(!check() && watch.ElapsedMilliseconds<ms) Thread.Sleep(50);
        return check();
    }
    [STAThread] static int Main(string[] args)
    {
        string tmp=Temp();
        try {
            if(args.Contains("stress"))return Stress.Run(tmp);
            if(!args.Contains("native")) Logic();
            if(args.Contains("native")) {Desktop.Setup().ShutdownMode=ShutdownMode.OnExplicitShutdown;Native(tmp);return 0;}
            Live(tmp);
            if(args.Contains("preview")) Windows(tmp);
            Console.WriteLine("PASS "+Count);
            return 0;
        } catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{Clean(tmp);}
    }
    static void Logic()
    {
        var h=new History();
        h.Add(FileAt(@"C:\test\photo001.jpg",0));h.Add(FileAt(@"C:\test\photo002.jpg",80));
        Expect(h.Snapshot().Length==1 && h.Snapshot()[0].Count==2,"numbered files joined across a long render");
        h.Add(FileAt(@"C:\test\photo003.jpg",190));
        h.Add(FileAt(@"C:\test\report.pdf",190));
        h.Add(FileAt(@"C:\other\photo004.jpg",190));
        Expect(h.Snapshot().Length==4,"time, file type and parent path split");
        h.Add(FileAt(@"C:\test\photo003.jpg",200));
        Expect(h.Snapshot().Sum(b=>b.Count)==5,"repeated write tracked once");
        h.Add(FileAt(@"C:\test\report.pdf",210,1));
        h.Add(FileAt(@"C:\other\photo004.jpg",240,1));
        Expect(h.Snapshot()[0].Session==1 && h.Snapshot()[0].Count==2,"manual batch crosses folder and file type");
        h.Forget(@"C:\test",true);
        Expect(h.Snapshot().Length==1 && h.Snapshot()[0].Count==1,"subtree removal");
        for(int i=0;i<80;i++)h.Add(FileAt(@"C:\test\"+i+".png",300+i,2+i));
        Expect(h.Snapshot().Length==60 && h.Trimmed,"bounded batch history");
        h.Clear();
        for(int i=0;i<5002;i++) h.Add(FileAt(@"C:\test\"+i+".png",i));
        Expect(h.Snapshot().Sum(x=>x.Count)<=5000 && h.Trimmed,"bounded file history");
        Expect(Paths.Ignore(@"C:\temp\a.crdownload") && Paths.Ignore(@"C:\temp\~$test.docx") && !Paths.Ignore(@"C:\temp\final.docx"),"temporary file filter");
        var h2=new History();
        h2.Add(FileAt(@"C:\test\a.png",0));h2.Add(FileAt(@"C:\test\b.png",4));
        h2.Forget(@"C:\test\b.png");
        h2.Add(FileAt(@"C:\test\c.png",7));
        Expect(h2.Snapshot().Length==2,"deleting latest item recalculates batch timestamp");
        var h3=new History();
        h3.Add(FileAt(@"C:\test\render_001.png",0));h3.Add(FileAt(@"C:\test\preview.png",2));h3.Add(FileAt(@"C:\test\render_002.png",20));
        Expect(h3.Snapshot().Length==1 && h3.Snapshot()[0].Count==3,"unnumbered file preserves active numbered sequence");
        var middle=new MiddleName();
        string longName="very-long-export-filename-2026.png";
        Expect((string)middle.Convert(new object[]{longName,double.NaN,new System.Windows.Media.FontFamily("Segoe UI"),System.Windows.FontWeights.Normal,14d},typeof(string),null,System.Globalization.CultureInfo.CurrentCulture)==longName,"MiddleName handles NaN width without collapsing");
        var payload=Integration.Payload(new[]{@"C:\test\first.png",@"C:\test\second.jpg"});
        Expect(((string[])payload.GetData(DataFormats.FileDrop)).Length==2 && ((MemoryStream)payload.GetData("Preferred DropEffect")).ReadByte()==1,"Windows file transfer data, copy effect");
    }
    static void Live(string tmp)
    {
        string a=Directory.CreateDirectory(Path.Combine(tmp,"图片")).FullName;
        string b=Directory.CreateDirectory(Path.Combine(tmp,"导出")).FullName;
        string old=Path.Combine(a,"old.png");
        File.WriteAllText(old,"original");
        string file=Path.Combine(tmp,"options");
        var p=new Preferences { Roots=new[]{a,b},Remember=true,Recursive=false };
        p.Save(file);
        var read=Preferences.Load(file);
        Expect(read.Remember && !read.Recursive && read.Roots.SequenceEqual(p.Roots),"explicit settings round trip");
        p.Remember=false;p.Save(file);
        Expect(Preferences.Load(file).Roots.Length==0 && !File.ReadAllText(file).Contains(a),"forget persisted roots");
        File.WriteAllText(file,"#LastBatch-local-v1\r\ntree\r\n\r\n");
        var blank=Preferences.Load(file);
        Expect(!blank.Remember && blank.Roots.Length==0,"blank trailing lines do not enable Remember");
        using(var svc=new Activity()) {
            bool overlap=false;
            try {svc.Start(new[]{tmp,a},true);}catch(IOException){overlap=true;}
            Expect(overlap && !svc.Running,"overlapping watches rejected");
            svc.Start(new[]{a,b},true);
            Expect(svc.Snapshot().Length==0,"no scan of pre-existing files");
            for(int i=0;i<16;i++) File.WriteAllText(Path.Combine(a,"图_"+i+".png"),"sample");
            var part=Path.Combine(b,"summary.pdf.crdownload");
            File.WriteAllText(part,"temporary");
            File.Move(part,Path.Combine(b,"summary.pdf"));
            File.WriteAllText(Path.Combine(b,"unused.tmp"),"incomplete");
            Expect(Wait(()=>svc.Snapshot().Sum(x=>x.Count)>=17),"real filesystem notifications arrive");
            var groups=svc.Snapshot();
            Expect(groups.Length==2 && groups.Any(g=>g.Count==16) && groups.Any(g=>g.Count==1 && g.Files[0].Ext=="PDF"),"16 images and one completed download, no temp noise");
            var moved=Path.Combine(a,"finished.png");
            File.Move(Path.Combine(a,"图_0.png"),moved);
            File.Delete(Path.Combine(a,"图_1.png"));
            File.WriteAllText(old,"replacement");
            Expect(Wait(()=>{var f=svc.Snapshot().SelectMany(x=>x.Files).ToList();return f.Count==17 && f.Any(x=>x.File==moved) && f.Any(x=>x.File==old) && f.All(x=>Paths.Current(x));}),"rename, deletion, overwrite, and current paths");
            var locked=Path.Combine(b,"open.bin");
            using(var output=new FileStream(locked,FileMode.Create,FileAccess.Write,FileShare.Read)) {
                output.WriteByte(1);output.Flush();
                Thread.Sleep(1250);
                Expect(!svc.Snapshot().Any(g=>g.Files.Any(f=>f.File==locked)),"no early presentation while writer open");
            }
            Expect(Wait(()=>svc.Snapshot().Any(g=>g.Files.Any(f=>f.File==locked))),"file becomes available after writer closes");
            svc.SetSession(true);
            string x1=Path.Combine(a,"manual.txt"),x2=Path.Combine(b,"manual.mp3");
            File.WriteAllText(x1,"1");File.WriteAllText(x2,"2");
            Expect(Wait(()=>svc.Pending>=2),"manual session notifications queued");
            svc.SetSession(false);
            Expect(Wait(()=>svc.Snapshot().Any(g=>g.Session==1 && g.Count==2)),"received-before-stop session preserved through debounce");
            var folder=Directory.CreateDirectory(Path.Combine(tmp,"嵌套")).FullName;
            string nested=Directory.CreateDirectory(Path.Combine(folder,"内层")).FullName;
            File.WriteAllText(Path.Combine(nested,"moved.jpeg"),"example");
            Directory.Move(folder,Path.Combine(a,"移入"));
            Expect(Wait(()=>svc.Snapshot().Any(g=>g.Files.Any(f=>f.Name=="moved.jpeg"))),"directory moved into watched tree");
            svc.Stop();svc.Clear();
            File.WriteAllText(Path.Combine(a,"paused.txt"),"untracked");
            Thread.Sleep(900);
            Expect(svc.Snapshot().Length==0 && svc.Pending==0,"pause stops monitoring");
            svc.Start(new[]{a},false);
            File.WriteAllText(Path.Combine(a,@"移入\内层\ignored.txt"),"foo");
            for(int i=0;i<1000;i++)File.WriteAllText(Path.Combine(a,"load"+i+".png"),"s");
            bool complete=Wait(()=>svc.Snapshot().Sum(g=>g.Count)==1000,15000);
            Console.WriteLine("burst count = "+svc.Snapshot().Sum(g=>g.Count)+"  "+svc.Warning);
            Expect(complete || svc.Warning.Length>0,"1000-file burst accounted for or incomplete warning");
            Expect(!svc.Snapshot().SelectMany(g=>g.Files).Any(f=>f.Name=="ignored.txt"),"non-recursive setting");
            svc.Clear();
            Expect(svc.Snapshot().Length==0 && File.Exists(moved),"clear preserves original files");
            File.WriteAllText(Path.Combine(a,"keep.txt"),"stay");
            Expect(Wait(()=>svc.Snapshot().Sum(g=>g.Count)>=1),"re-record before failed restart");
            int beforeCount=svc.Snapshot().Sum(g=>g.Count);
            bool badStart=false;
            try {svc.Start(new[]{Path.Combine(tmp,"nonexistent-dir")},true,true);}catch(IOException){badStart=true;}
            Expect(badStart && svc.Running && svc.Snapshot().Sum(g=>g.Count)==beforeCount,"failed Start preserves running session and history");
        }
    }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr w,IntPtr l);
    static void Windows(string tmp)
    {
        Desktop.Setup().ShutdownMode=ShutdownMode.OnExplicitShutdown;
        using(var ui=new App()) {
            Render(ui.Window,"setup");HitTest(ui.Window);
            void Click(string name)=>ui.Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Drop(params string[] paths) {
                System.Threading.Tasks.Task pending=null;
                ui.Window.Dispatcher.BeginInvoke(new Action(()=>pending=ui.Drop(paths)));
                for(int i=0;i<300 && (pending==null || !pending.IsCompleted);i++)Pump(10);
                if(pending==null || !pending.IsCompleted)throw new TimeoutException("Drop took too long");
                pending.GetAwaiter().GetResult();
            }
            string dir=Path.Combine(tmp,"导出"),manual=Directory.CreateDirectory(Path.Combine(tmp,"手动")).FullName;
            var image=Path.Combine(manual,"切片_01.png");
            var sheet=Path.Combine(tmp,"报表.xlsx");
            var second=Path.Combine(manual,"成品图.png");
            foreach(var f in new[]{image,sheet,second})File.WriteAllText(f,"first");
            var query=ui.Get<TextBox>("Search");
            var folders=ui.Get<ListBox>("Roots");
            var groups=ui.Get<ListBox>("Groups");
            var items=ui.Get<ListBox>("Items");
            using(var writing=new FileStream(image,FileMode.Open,FileAccess.Write,FileShare.Read)) {
                Drop(sheet,image);
                Expect(ui.Engine.Snapshot().Length==0 && ui.Get<TextBlock>("Status").Text.Contains("占用"),"locked dropped file prevents incomplete batch");
            }
            Drop(dir,image);
            Expect(!ui.Engine.Running && folders.Items.Count==0 && ui.Engine.Snapshot().Length==0 && ui.Get<TextBlock>("Status").Text.Contains("分开拖入"),"mixed drop has no side effects");
            Render(ui.Window,"empty-small",828,554);
            ui.Window.Width=972;ui.Window.Height=648;
            ui.Window.Dispatcher.BeginInvoke(new Action(()=>Expect(RoutedDrop(ui.Window,folders,dir),"folder drop across WPF selection surface")));
            for(int t=0;t<150 && folders.Items.Count==0;t++)Pump(10);
            Expect(folders.Items.Count==1 && !ui.Engine.Running,"folder drop waits for explicit start");
            Click("Example");
            Expect(!ui.Engine.Running && groups.Items.Count==4 && items.Items.Count==12 && ui.Files().Length==0 && !ui.Get<Button>("Locate").IsEnabled,"safe preview separated from actual files");
            Render(ui.Window,"example");
            Click("SampleQuery");
            Expect(query.Text=="切片_1" && !ui.Get<Border>("Notice").IsVisible,"sample search in one click without a warning");
            Expect(items.Items.Count==3 && ui.Get<TextBlock>("DragText").Text=="拖出 3 项" && !ui.Get<Button>("Copy").IsEnabled,"example subset uses visible count only");
            Render(ui.Window,"example-search");
            Click("SampleQuery");
            Expect(items.Items.Count==12 && query.Text=="","repeat example action restores all twelve files");
            query.Text=" .PNG ";
            Expect(groups.Items.Count==2 && items.Items.Count==12 && ui.Get<TextBlock>("GroupTitle").Text.Contains("14 项"),"extension search spans recent batches but preserves grouping");
            query.Text="无此文件";
            Expect(groups.Items.Count==0 && items.Items.Count==0 && ui.Get<Button>("EmptyReset").IsVisible && !ui.Get<Button>("OpenRoot").IsVisible,"no-match state cannot launch folder");
            Click("EmptyReset");Expect(items.Items.Count==12,"empty reset restores sample");
            query.Text="示例/截图";
            Expect(items.Items.Count==2 && ui.Files().Length==0,"slash query in sample never returns real files");
            Escape(ui.Window);
            Expect(query.Text=="" && items.Items.Count==12,"escape clears search before exiting sample");
            Escape(ui.Window);
            Expect(folders.Items.Count==1 && !ui.Engine.Running && ui.Get<Grid>("Setup").IsVisible,"draft retained on leaving preview");
            ui.Window.Dispatcher.BeginInvoke(new Action(()=>Expect(RoutedDrop(ui.Window,folders,image,sheet,image),"file drop across WPF selection surface")));
            for(int t=0;t<150 && groups.Items.Count==0;t++)Pump(10);
            Expect(!ui.Engine.Running && ui.Files().Length==2 && ui.Files().Contains(sheet) && groups.Items.Count==1 && ui.Get<Button>("Copy").IsEnabled,"mixed file types form one deduplicated batch without watching");
            query.Text="\""+sheet+"\"";
            Expect(ui.Files().SequenceEqual(new[]{sheet}),"Explorer quoted absolute path restricts outgoing selection");
            Drop(second);
            Expect(groups.Items.Count==2 && ui.Files().SequenceEqual(new[]{second}),"each drag creates a separate batch");
            query.Text=".PNG";
            Expect(groups.Items.Count==2 && ui.Files().SequenceEqual(new[]{second}),"search keeps different gestures separate");
            groups.SelectedIndex=1;
            var actual=(string[])Integration.Payload(ui.Files()).GetData(DataFormats.FileDrop);
            Expect(actual.SequenceEqual(new[]{image}) && !actual.Contains(sheet) && ui.Get<Button>("Copy").Content.ToString()=="复制 1 项","filtered transfer payload contains only current matching file");
            File.AppendAllText(image,"changed");
            Expect(ui.Files().Length==0,"changed dropped file blocks transfer");
            Drop(sheet,Path.Combine(manual,"missing.png"));
            Expect(ui.Engine.Snapshot().Length==2 && query.Text==".PNG","rejected drops leave batches and search intact");
            Click("ClearSearch");
            Click("Clear");Pump(60);
            Expect(!ui.Engine.Running && ui.Engine.Snapshot().Length==0 && File.Exists(image) && folders.Items.Count==1,"clear transient history returns to setup and preserves original files");
            Render(ui.Window,"setup-small",828,554);
            ui.Window.Width=972;ui.Window.Height=648;
            ui.Apply(false);Render(ui.Window,"waiting");
            for(int i=1;i<=6;i++) File.WriteAllText(Path.Combine(tmp,"导出","导出图_"+i.ToString("00")+".png"),"data");
            for(int i=0;i<80 && ui.Files(true).Length!=6;i++)Pump(50);
            Expect(ui.Files().Length==6,"UI receives real batch");
            query.Text="导出图_03.PNG";
            Expect(ui.Files().Length==1 && ui.Files()[0].EndsWith("导出图_03.png") && ui.Files(true).Length==1,"live filtered files are the entire transfer scope");
            query.Text="unmatched";
            Expect(ui.Files().Length==0 && !ui.Get<DockPanel>("FilesPane").IsVisible,"no stale payload for unmatched search");
            Click("ClearSearch");
            Expect(ui.Files().Length==6 && groups.Items.Count==1,"reset live search restores six actual files");
            ui.Get<ListBox>("Items").SelectedIndex=1;
            Expect(ui.Files().Length==1 && ui.Files(true).Length==6 && ui.Get<TextBlock>("DragText").Text=="拖出 1 项","selection vs entire batch");
            string chosen=ui.Files()[0];
            File.WriteAllText(Path.Combine(tmp,"导出","后来新增的文件.png"),"late");
            for(int i=0;i<70 && ui.Engine.Snapshot().Sum(g=>g.Count)!=7;i++)Pump(50);
            Pump(120);
            Expect(ui.Engine.Snapshot().Sum(g=>g.Count)==7 && ui.Files().SequenceEqual(new[]{chosen}),"incoming activity never widens selection");
            File.Delete(chosen);
            Pump(680);
            Expect(ui.Files().Length==0,"stale selection blocked");
            ui.Get<Button>("Unselect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump(120);
            Expect(ui.Files(true).Length==6 && !ui.Files().Contains(chosen),"explicit deselect refreshes frozen batch");
            ui.Get<Button>("Clear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump(200);
            ui.Get<Button>("Pause").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ui.Get<Button>("Pause").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var history=new History();
            history.Add(FileAt(@"D:\下载\参考资料.zip",-210,0,13457000));
            history.Add(FileAt(@"D:\文档\讲义.pdf",-80));
            history.Add(FileAt(@"D:\截图\屏幕截图 01.png",-35));
            history.Add(FileAt(@"D:\截图\屏幕截图 02.png",-34));
            for(int i=1;i<=12;i++) history.Add(FileAt(@"D:\作品\十二月海报\导出\海报切片_"+i.ToString("00")+".png",i/3,0,100000+i*32015));
            ui.Update(history.Snapshot());ui.Get<ListBox>("Groups").SelectedIndex=0;Render(ui.Window,"batches");
            query.Text="切片_1";
            Render(ui.Window,"search");
            var current=((Batch)groups.SelectedItem).Id;
            history.Add(FileAt(@"D:\临时\切片_1.png",88));
            ui.Update(history.Snapshot());
            Expect(groups.Items.Count==2 && ((Batch)groups.SelectedItem).Id==current && items.Items.Count==3,"search pins current batch when a new matching batch arrives");
            history.Forget(@"D:\临时\切片_1.png");ui.Update(history.Snapshot());
            Click("ClearSearch");
            ui.Get<ListBox>("Items").SelectedIndex=0;
            Render(ui.Window,"small",828,554);
            ui.Get<Button>("Mode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Render(ui.Window,"light");
            history.Clear();
            for(int i=0;i<5000;i++)history.Add(FileAt(@"D:\长路径\样片\"+new string('图',110)+i+".png",i/100));
            ui.Update(history.Snapshot());Pump(100);
            Expect(ui.Get<ListBox>("Items").Items.Count==5000,"render 5000 very long file names");
            Render(ui.Window,"long");
            var sw=Stopwatch.StartNew();
            query.Text="图";query.Text="图499";query.Text="图4999.PNG";
            Console.WriteLine("5000-path live filtering, three queries: "+sw.ElapsedMilliseconds+" ms");
            Expect(items.Items.Count==1 && ((Recent)items.Items[0]).Name.EndsWith("4999.png"),"5000-path rapid search reaches final file");
            query.Clear();Pump(150);
            ui.Get<ListBox>("Items").ScrollIntoView(ui.Get<ListBox>("Items").Items[4999]);Pump(180);
            Expect(ui.Get<ListBox>("Items").ItemContainerGenerator.ContainerFromIndex(4999)!=null,"last virtualized item reachable");
            ui.Window.Close();
        }
    }
    static void Native(string tmp)
    {
        var owner=Desktop.Load();
        owner.ShowActivated=false;owner.ShowInTaskbar=false;
        owner.WindowStartupLocation=WindowStartupLocation.Manual;
        owner.Left=-20000;owner.Top=-20000;owner.Show();
        bool toggled=false;
        var handle=new WindowInteropHelper(owner).Handle;
        using(var native=new Integration(owner,()=>toggled=true,()=>{},()=>{})) {
            Console.WriteLine("hotkey: "+native.Key+" / Win32="+native.KeyError);
            Expect(native.KeyError==0,"global shortcut registration");
            if(native.Key=="Alt + Q") {
                var secondary=Desktop.Load();
                secondary.ShowActivated=false;secondary.ShowInTaskbar=false;
                secondary.WindowStartupLocation=WindowStartupLocation.Manual;
                secondary.Left=-20000;secondary.Top=-20000;secondary.Show();
                using(var fallback=new Integration(secondary,()=>{},()=>{},()=>{}))
                    Expect(fallback.Key=="Ctrl + Alt + J","fallback shortcut on conflict");
                secondary.Close();
            }
            SendMessage(handle,0x312,new IntPtr(0x6061),IntPtr.Zero);
            Expect(toggled,"window hotkey routing with native tray");
        }
        toggled=false;
        SendMessage(handle,0x312,new IntPtr(0x6061),IntPtr.Zero);
        Expect(!toggled,"unregister hook on exit");
        owner.Close();
        using(var ui=new App(true)) {
            ui.Window.ShowActivated=false;ui.Window.ShowInTaskbar=false;
            ui.Window.WindowStartupLocation=WindowStartupLocation.Manual;
            ui.Window.Left=-20000;ui.Window.Top=-20000;ui.Window.Show();
            ui.AddDirectories(new[]{tmp});ui.Apply(false);
            Expect(ui.Engine.Running,"native window starts monitoring");
            ui.Window.Close();
            Expect(!ui.Engine.Running,"window close stops watcher");
        }
    }
}
