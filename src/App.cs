using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LastBatch
{
    internal sealed class App:IDisposable
    {
        [STAThread] static void Main(string[] args)
        {
            using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\LastBatch.Wake.2ABE3B92",out bool first)) {
                if(!first){wake.Set();return;}
                var runtime=Desktop.Setup();
                using(var ui=new App(true)) {
                    var handler=ThreadPool.RegisterWaitForSingleObject(wake,(state,timed)=>ui.Window.Dispatcher.BeginInvoke(new Action(ui.Reveal)),null,-1,false);
                    ui.Window.ContentRendered+=(s,e)=>ui.Initialize(args);
                    runtime.Run(ui.Window);
                    handler.Unregister(null);
                }
            }
        }
        public readonly Window Window=Desktop.Load();
        internal readonly Activity Engine=new Activity();
        readonly List<string> draft=new List<string>();
        Preferences prefs=new Preferences();
        Integration shell;
        bool initialized,refreshing,disposed,dragging,example;
        Batch[] recent=Array.Empty<Batch>();
        CancellationTokenSource loading;
        bool HasHistory=>prefs.Roots.Length!=0 || recent.Length!=0;
        readonly string setupHint;
        TextBox Search=>Get<TextBox>("Search");
        bool Filtering=>!string.IsNullOrWhiteSpace(Search.Text);
        string Tip=>Txt("Hotkey").Text.Contains("+")?setupHint.Replace("Alt + Q",Txt("Hotkey").Text):
            "一次导出多张图后，从托盘唤出窗口，整批拖到聊天窗口或文件夹。";
        Point? start;
        int updateQueued;
        bool deferred,refreshScheduled;
        void FlushDeferred()
        {
            if(!deferred || refreshScheduled || disposed || dragging || loading!=null || Items.SelectedItems.Count!=0) return;
            refreshScheduled=true;
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                refreshScheduled=false;
                if(deferred && !disposed && !dragging && loading==null && Items.SelectedItems.Count==0 && !start.HasValue) {
                    deferred=false;Update(Engine.Snapshot());
                }
            }));
        }
        void UpdateLive()
        {
            if(!Engine.Running)State();
            if(dragging || loading!=null || start.HasValue || Items.SelectedItems.Count!=0) {
                // Rebinding SelectedItems can silently widen a copy to the whole batch.
                deferred=true;
                Buttons();Notices();
                return;
            }
            deferred=false;
            Update(Engine.Snapshot());
        }
        readonly DispatcherTimer messageTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        internal T Get<T>(string name) where T:FrameworkElement => (T)Window.FindName(name);
        Button Btn(string name)=>Get<Button>(name);
        TextBlock Txt(string name)=>Get<TextBlock>(name);
        ListBox Groups=>Get<ListBox>("Groups");
        ListBox Items=>Get<ListBox>("Items");
        CheckBox Recursive=>Get<CheckBox>("Recursive");
        CheckBox Remember=>Get<CheckBox>("Remember");
        Batch Selected=>Groups.SelectedItem as Batch;
        bool Configuring=>Get<FrameworkElement>("Setup").Visibility==Visibility.Visible;
        void Show(string name,bool show)=>Get<FrameworkElement>(name).Visibility=show?Visibility.Visible:Visibility.Collapsed;
        public App(bool native=false)
        {
            setupHint=Txt("SetupHint").Text;
            if(native) {
                Window.SourceInitialized+=(s,e)=>{
                    try {
                        shell=new Integration(Window,()=>{if(Window.IsVisible && Window.IsActive) Hide();else Reveal();},Reveal,Window.Close);
                        Txt("Hotkey").Text=shell.Key;
                        if(shell.KeyError!=0) Txt("Hotkey").ToolTip="Windows "+shell.KeyError+" · "+new System.ComponentModel.Win32Exception(shell.KeyError).Message;
                        Txt("SetupHint").Text=Tip;
                    } catch(Exception err){ Txt("Hotkey").Text="热键不可用";Txt("SetupHint").Text=Tip;Inform(err.Message);Btn("Tray").IsEnabled=false; }
                };
                Window.Closing+=(s,e)=>Dispose();
            }
            messageTimer.Tick+=(s,e)=>{messageTimer.Stop();State();};
            Shortcut("桌面",Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolderOption.DoNotVerify));
            Shortcut("下载",Integration.Downloads());
            Shortcut("图片",Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,Environment.SpecialFolderOption.DoNotVerify));
            Btn("Browse").Click+=(s,e)=>{
                try{var dir=Desktop.Folder(Window,"选择要监听的本地文件夹");if(dir!=null)AddDirectories(new[]{dir});}catch(Exception ex){Inform(ex.Message);}
            };
            Get<ListBox>("Roots").MouseLeftButtonUp+=(s,e)=>{
                if(draft.Count==0 && !e.Handled) Btn("Browse").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Get<ListBox>("Roots").AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                if(e.OriginalSource is Button b && b.Tag is string path){draft.Remove(path);DrawRoots();}
            }));
            Btn("Settings").Click+=(s,e)=>Settings();
            Btn("Example").Click+=(s,e)=>Example(true);
            Btn("ExitExample").Click+=(s,e)=>Example(false);
            Btn("SampleQuery").Click+=(s,e)=>{
                Search.Text=Filtering?"":"切片_1";
                Search.Focus();Search.SelectAll();
            };
            Get<Border>("SearchBar").PreviewMouseLeftButtonDown+=(s,e)=>Search.Focus();
            foreach(var button in new[]{"ClearSearch","EmptyReset"})
                Btn(button).Click+=(s,e)=>{Search.Clear();Search.Focus();};
            Search.TextChanged+=(s,e)=> {
                Show("Placeholder",Search.Text.Length==0);Show("ClearSearch",Search.Text.Length!=0);
                // A new query starts a new selection, including any updates held during a selection.
                if(deferred){recent=Engine.Snapshot();deferred=false;}
                RenderGroups(true);
            };
            Btn("Go").Click+=(s,e)=>Apply(native);
            Btn("Back").Click+=(s,e)=>Home();
            Btn("OpenRoot").Click+=(s,e)=>{ if(prefs.Roots.Length>0)Open(prefs.Roots[0],false); };
            Btn("Pause").Click+=(s,e)=>Pause();
            Btn("Record").Click+=(s,e)=>ToggleRecording();
            Btn("Clear").Click+=(s,e)=>{
                Engine.Clear();Search.Clear();Update(Engine.Snapshot());
                if(prefs.Roots.Length==0)Settings();
                Inform("已清空活动列表，磁盘上的文件没有变化。");
            };
            Btn("Copy").Click+=(s,e)=>Copy(false);
            Btn("CopyPaths").Click+=(s,e)=>Copy(true);
            Btn("Unselect").Click+=(s,e)=>Items.UnselectAll();
            Btn("Tray").Click+=(s,e)=>Hide();
            Btn("Locate").Click+=(s,e)=>Locate();
            Btn("Help").Click+=(s,e)=>Desktop.Details(Window,"LastBatch   /   使用说明",
                "拖入文件直接组成临时批次，不会监听所在目录。拖入文件夹并点「开始监听」，之后新增或修改的文件会自动分批。收进托盘后用标题栏快捷键唤出。关闭窗口会退出。\n\n"+
                "自动分批   同一目录、同一类型，间隔约 5 秒以内的文件合并。相同前缀和扩展名的数字序列最多允许间隔 90 秒。结果是推测，不能识别具体程序。\n\n"+
                "手动记一批   开始前按 Ctrl + R，完成后再按一次。多个目录同期发生的其他写入也会进来，建议核对。文件稳定后才会出现。\n\n"+
                "快速查找   Ctrl + F 搜索最近所有批次的文件名、扩展名或路径。Esc 清空搜索。筛选时只拖出或复制当前批中匹配的文件。\n\n"+
                "选取文件   Ctrl 或 Shift 多选，双击定位。未选择时拖出整批。Ctrl + C 复制文件，Ctrl + Shift + C 复制路径。复制的是当前文件引用，不是备份。\n\n"+
                "限制   仅保留每个路径的最近活动，最多 60 批、5,000 项。会忽略临时文件、链接、隐藏和离线文件。大量变化、长路径或持续占用可能导致漏记。无法恢复被覆盖的内容。");
            Groups.SelectionChanged+=(s,e)=>{if(!refreshing)ShowGroup();};
            Items.SelectionChanged+=(s,e)=>{Buttons();FlushDeferred();};
            Items.MouseDoubleClick+=(s,e)=>{if(ItemsControl.ContainerFromElement(Items,e.OriginalSource as DependencyObject) is ListBoxItem)Locate();};
            var handle=Get<Border>("DragHandle");
            handle.PreviewMouseLeftButtonDown+=(s,e)=>{start=e.GetPosition(Window);};
            Items.PreviewMouseLeftButtonDown+=(s,e)=>{
                start=ItemsControl.ContainerFromElement(Items,e.OriginalSource as DependencyObject) is ListBoxItem ? (Point?)e.GetPosition(Window):null;
            };
            Window.PreviewMouseLeftButtonUp+=(s,e)=>{start=null;FlushDeferred();};
            Window.Deactivated+=(s,e)=>{start=null;if(dragging)loading?.Cancel();FlushDeferred();};
            Window.PreviewMouseMove+=Move;
            Window.PreviewKeyDown+=KeyDown;
            Window.PreviewDragOver+=(s,e)=>{e.Handled=true;e.Effects=!dragging && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;};
            Window.PreviewDrop+=async (s,e)=>{
                e.Handled=true;e.Effects=DragDropEffects.None;
                try {
                    if(dragging || loading!=null || !(e.Data.GetData(DataFormats.FileDrop) is string[] paths))return;
                    e.Effects=DragDropEffects.Copy;
                    await Drop(paths);
                }catch(Exception){Inform("无法读取拖入的项目。请从资源管理器拖入本地文件或文件夹。");}
            };
            Engine.Updated+=QueueUpdate;
            DrawRoots();
        }
        CancellationToken BeginCheck(string label)
        {
            loading=new CancellationTokenSource();
            messageTimer.Stop();Txt("Status").Text=label+"  ·  Esc 取消";
            Window.AllowDrop=false;
            foreach(string part in new[]{"Setup","Main","Actions","ExitExample"})Get<FrameworkElement>(part).IsEnabled=false;
            return loading.Token;
        }
        void EndCheck()
        {
            loading.Dispose();loading=null;
            if(disposed)return;
            Window.AllowDrop=!dragging;
            foreach(string part in new[]{"Setup","Main","Actions","ExitExample"})Get<FrameworkElement>(part).IsEnabled=true;
            FlushDeferred();
        }
        internal async Task Drop(string[] paths)
        {
            if(loading!=null || dragging || disposed)return;
            var token=BeginCheck("正在检查拖入的项目…");
            try {
                var input=await Task.Run(()=>DropInput.Read(paths,token),token);
                if(disposed)return;
                token.ThrowIfCancellationRequested();
                if(example)Example(false);
                if(input.Folders.Count!=0) {
                    if(!Configuring)Settings();
                    State();AddDirectories(input.Folders);
                    return;
                }
                int id=Engine.AddFiles(input.Files);
                Search.Clear();Items.UnselectAll();Home();
                var added=recent.FirstOrDefault(b=>b.Session==id);
                if(added!=null){Groups.SelectedItem=added;Groups.ScrollIntoView(added);}
                Inform("已将 "+input.Files.Count.ToString("N0")+" 个文件组成一批，未添加监听目录。");
            }catch(OperationCanceledException){if(!disposed)Inform("已取消添加。");}
            catch(Exception ex){if(!disposed)Inform("未添加。"+ex.Message);}
            finally {EndCheck();}
        }
        void Initialize(string[] args)
        {
            if(initialized)return;initialized=true;
            try {
                prefs=Preferences.Load(Preferences.Location);Settings();
                if(args.Length>0)_=Drop(args);
                else if(prefs.Remember) Apply(false);
            } catch(Exception ex){Inform(ex.Message);}
        }
        void Hide()
        {
            if(shell!=null)Window.Hide();else Window.WindowState=WindowState.Minimized;
        }
        void Reveal()
        {
            if(disposed)return;
            if(!Window.IsVisible)Window.Show();
            if(Window.WindowState==WindowState.Minimized)Window.WindowState=WindowState.Normal;
            Window.Activate();
            if(loading!=null || dragging)return;
            if(!Configuring) {
                if(deferred && !example) {deferred=false;recent=Engine.Snapshot();}
                if(Search.Text.Length>0)Search.Clear();
                else RenderGroups(true);
                if(Groups.Items.Count>0) {Groups.SelectedIndex=0;Items.UnselectAll();Groups.ScrollIntoView(Selected);}
            }
        }
        void KeyDown(object sender,KeyEventArgs e)
        {
            if(loading!=null){if(e.Key==Key.Escape)loading.Cancel(); e.Handled=true;return;}
            if(dragging)return;
            if(e.Key==Key.Escape){
                if(!Configuring && Search.Text.Length>0)Search.Clear();
                else if(!Configuring && Items.SelectedItems.Count>0)Items.UnselectAll();
                else if(example)Example(false);
                else if(Configuring && HasHistory)Home();
                else Hide();
                e.Handled=true;return;
            }
            if(Configuring)return;
            if(e.Key==Key.Enter && Items.IsKeyboardFocusWithin){Locate();e.Handled=true;}
            if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) {
                if(e.Key==Key.F){Search.Focus();Search.SelectAll();e.Handled=true;return;}
                if(e.Key==Key.C && !Search.IsKeyboardFocusWithin){Copy(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));e.Handled=true;}
                if(e.Key==Key.R && !e.IsRepeat){ToggleRecording();e.Handled=true;}
            }
        }
        void Shortcut(string label,string path)
        {
            var b=Btn(label=="桌面"?"DesktopPick":label=="图片"?"PicPick":"DownPick");
            if(string.IsNullOrEmpty(path)){b.IsEnabled=false;return;}
            b.ToolTip=path;
            b.Click+=(s,e)=>AddDirectories(new[]{path});
        }
        void Example(bool active)
        {
            if(active && (HasHistory || !Configuring))return;
            example=active;
            Show("Setup",!active);Show("Main",active);Show("ExitExample",active);Show("SampleBar",active);
            Show("Actions",false);
            Btn("Copy").IsEnabled=Btn("CopyPaths").IsEnabled=Btn("Locate").IsEnabled=!active;
            var handle=Get<Border>("DragHandle");
            handle.Opacity=active?0.55:1;handle.Cursor=active?Cursors.Arrow:Cursors.Hand;
            handle.ToolTip=active?"示例文件只用于预览":"按住鼠标左键，拖到目标窗口";
            Search.Clear();
            Update(active?History.Example():Array.Empty<Batch>());
            State();
            if(!active)Btn("Example").Focus();
        }
        void Settings()
        {
            if(prefs.Roots.Length!=0 || draft.Count==0){
                draft.Clear();draft.AddRange(prefs.Roots);
                Recursive.IsChecked=prefs.Recursive;Remember.IsChecked=prefs.Remember;
            }
            Show("Setup",true);Show("Main",false);Show("Actions",false);
            bool setup=prefs.Roots.Length==0;
            Show("Back",HasHistory);Show("Example",!HasHistory);
            Txt("SetupTitle").Text=setup?"选择要监听的文件夹":"监听目录";
            Txt("SetupHint").Text=setup?Tip:"应用设置后将重新开始监听并清空当前批次。文件本身不会改变。";
            Btn("Go").Content=setup?"开始监听":"应用并监听";
            DrawRoots();
        }
        internal void AddDirectories(IEnumerable<string> input)
        {
            foreach(var path in input) {
                try {
                    var full=Paths.Normalize(path);
                    if(draft.Contains(full,StringComparer.OrdinalIgnoreCase)) {Inform("已经添加了这个文件夹。");continue;}
                    if(draft.Count>=16){Inform("最多选择 16 个监听目录。");break;}
                    Paths.ValidateDirectory(full); draft.Add(full);
                } catch(Exception ex){Inform(ex.Message);}
            }
            DrawRoots();
        }
        void DrawRoots()
        {
            Get<ListBox>("Roots").ItemsSource=draft.ToArray();
            Show("DropHint",draft.Count==0);Btn("Go").IsEnabled=draft.Count>0;
            Txt("SetupNote").Text=draft.Count>0?"已选 "+draft.Count+" 个目录。只记录开始监听后新增或修改的文件。":"只记录开始监听后新增或修改的文件，不扫描旧文件。";
        }
        internal void Apply(bool save)
        {
            var next=new Preferences { Roots=draft.ToArray(),Recursive=Recursive.IsChecked==true,Remember=Remember.IsChecked==true };
            if(next.Roots.Length==0)return;
            try {
                Activity.Validate(next.Roots,next.Recursive);
                Engine.Start(next.Roots,next.Recursive,prefs.Roots.Length!=0);prefs=next;
                Search.Clear(); Home();
                if(save) {
                    try {prefs.Save(Preferences.Location);}
                    catch(Exception e){Inform("监听已启动，但设置未更新。"+e.Message);}
                }
            }catch(Exception e){Inform("无法监听："+e.Message);}
        }
        void Home()
        {
            Show("Setup",false);Show("Main",true);Show("Actions",true);
            Show("Pause",prefs.Roots.Length>0);Show("Record",prefs.Roots.Length>0);
            Btn("Settings").Content=prefs.Roots.Length>0?"监听目录":"设置监听";
            Update(Engine.Snapshot());State();
        }
        void Pause()
        {
            if(Engine.Running)Engine.Stop();
            else try {Engine.Start(prefs.Roots,prefs.Recursive);}catch(Exception e){Inform(e.Message);return;}
            State();
        }
        void ToggleRecording()
        {
            if(!Engine.Running)return;
            Engine.SetSession(Engine.Session==0);State();
        }
        void EmptyState()
        {
            bool running=Engine.Running,manual=Engine.Session!=0,searching=Filtering,noRoots=prefs.Roots.Length==0;
            Txt("EmptyTitle").Text=searching?"没有匹配的文件":noRoots?"暂无文件活动":!running?"已暂停监听":manual?"正在记录这一批":"正在等下一批文件";
            Txt("EmptyHint").Text=searching?"只搜索最近批次中的文件名和路径。试试别的关键词，或清空搜索。":
                noRoots?"拖入文件立即成批，或点击「设置监听」选择目录。":
                !running?"点「继续」后只接收新的文件变化。":"在监听目录中保存、导出或解压文件，等写入稳定后就会出现在这里。";
            Txt("NoBatches").Text=searching?"没有符合条件的批次":"暂无文件活动";
            Show("OpenRoot",!searching && !example && !noRoots);Show("EmptyReset",searching);
        }
        void State()
        {
            messageTimer.Stop();
            bool running=Engine.Running,manual=Engine.Session!=0;
            Btn("Pause").Content=running?"暂停":"继续";
            Btn("Record").IsEnabled=running;
            Btn("Record").Content=manual?"■  结束记录":"●  记一批";
            Btn("Record").SetResourceReference(Control.BackgroundProperty,manual?"PrimaryFill":"Tint");
            if(manual)Btn("Record").Foreground=Brushes.White;else Btn("Record").SetResourceReference(Control.ForegroundProperty,"Accent");
            EmptyState();
            if(example){
                Txt("Status").Text="示例模式  ·  未启动监听，示例文件仅供预览";
                Txt("Status").ToolTip=null;
                return;
            }
            Get<System.Windows.Shapes.Ellipse>("Dot").SetResourceReference(System.Windows.Shapes.Shape.FillProperty,running?"Good":"Faint");
            string msg=running?(manual?"手动记录中  ·  点击「结束记录」完成":"正在监听 "+prefs.Roots.Length+" 个目录  ·  自动分批为推测"):prefs.Roots.Length==0?(recent.Length>0?"临时批次  ·  未监听目录，拖入更多文件可再建一批":"尚未开始监听"):"已暂停，期间变化不会补录";
            Txt("Status").Text=msg;Txt("Status").ToolTip=string.Join("\n",prefs.Roots);
            Notices();
        }
        void Notices()
        {
            if(example){
                Show("Notice",false);
                Btn("SampleQuery").Content=Filtering?"清空搜索":"试搜「切片_1」";
                Txt("SampleTip").Text=Filtering?"示例预览  ·  搜索后，只会拖出当前批次中匹配的文件。":"示例预览  ·  一次导出的 12 张图已自动归为一批。";
                return;
            }
            var warning=Engine.Warning;
            var text=(Engine.Session>0?"记录中  ·  多个目录中的同期变化都会归入手动记录 "+Engine.Session+"。  ":"")+warning;
            Show("Notice",text.Length>0);Txt("NoticeText").Text=text;Txt("NoticeText").ToolTip=text;
        }
        void Inform(string msg)
        {
            Txt("Status").Text=msg;Txt("Status").ToolTip=msg;messageTimer.Stop();messageTimer.Start();
        }
        void QueueUpdate()
        {
            if(disposed || Interlocked.Exchange(ref updateQueued,1)!=0)return;
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                Interlocked.Exchange(ref updateQueued,0);
                if(!disposed)UpdateLive();
            }));
        }
        internal void Update(Batch[] groups)
        {
            deferred=false;recent=groups;
            RenderGroups(false);
        }
        void RenderGroups(bool reset)
        {
            string query=Search.Text.Trim().Replace('/','\\');
            if(query.Length>2 && query[0]=='"' && query[query.Length-1]=='"')query=query.Substring(1,query.Length-2);
            var groups=Batch.Matching(recent,query);
            bool search=query.Length>0;
            Txt("GroupTitle").Text=search?"匹配 "+groups.Length+" 批 · "+groups.Sum(x=>x.Count).ToString("N0")+" 项":"最近批次";
            Show("Clear",!example && !search);
            bool temporary=!example && prefs.Roots.Length==0;
            Txt("GroupingTip").Text=search?"仅操作当前批次的匹配项":temporary?"临时批次":"自动分组依据";
            Txt("GroupingHint").Text=search?"按 Esc 清空搜索，恢复所有批次":temporary?"每次拖入的文件会单独成批":"同一目录、同类型、写入时间接近";
            var old=reset?null:Selected;bool follow=reset || (!search && Groups.SelectedIndex<=0 && Items.SelectedItems.Count==0);
            var next=old==null || follow ? null : groups.FirstOrDefault(g=>g.Id==old.Id);
            refreshing=true;
            Groups.ItemsSource=groups;Groups.SelectedItem=next??groups.FirstOrDefault();
            refreshing=false;
            if(Selected!=null && follow) Groups.ScrollIntoView(Selected);
            ShowGroup(old!=null && Selected!=null && old.Id==Selected.Id);
            Notices();
        }
        void ShowGroup(bool preserve=false)
        {
            var g=Selected;
            Show("NoBatches",g==null);Show("Empty",g==null);Show("FilesPane",g!=null);
            var before=preserve ? Items.SelectedItems.Cast<Recent>().ToArray():Array.Empty<Recent>();
            Items.ItemsSource=g?.Files;
            if(g==null){EmptyState();return;}
            foreach(var f in before)if(g.Files.Contains(f))Items.SelectedItems.Add(f);
            Txt("Title").Text=g.Caption+"   /   "+g.Size;
            Txt("Details").Text=g.Times+"    ·    "+(Filtering?"本批匹配 "+g.Count+" / "+g.OriginalCount+" 项":g.Session<0?"一次拖入":g.Session>0?"指定时间段":"自动分组");
            Txt("Folder").Text=g.Location;Txt("Folder").ToolTip=g.Location;
            Buttons();
        }
        void Buttons()
        {
            int n=Items.SelectedItems.Count;
            Btn("Unselect").Content=deferred?"取消选择并刷新":"取消选择";
            Show("MultiHint",n==0);Show("Unselect",n>0);
            int visible=Selected?.Count??0;
            Txt("DragText").Text=n>0?"拖出 "+n+" 项":Filtering?"拖出 "+visible+" 项":"拖出整批";
            Btn("Copy").Content=n>0?"复制所选 ("+n+")":Filtering?"复制 "+visible+" 项":"复制整批";
            Btn("CopyPaths").ToolTip=n>0?"复制所选文件路径":Filtering?"复制本批匹配文件的路径":"复制整批文件路径";
        }
        internal async Task<string[]> Prepare(bool all=false,bool forDrag=false)
        {
            if(example || disposed || loading!=null || Selected==null)return Array.Empty<string>();
            // Freeze the exact visible subset before any asynchronous checks.
            var files=(all || Items.SelectedItems.Count==0 ? Selected.Files : Items.SelectedItems.Cast<Recent>()).ToArray();
            bool Validate(CancellationToken token) {
                foreach(var item in files) {
                    token.ThrowIfCancellationRequested();
                    if(!Paths.Current(item))return false;
                }
                return true;
            }
            bool valid;
            if(files.Length<=32) valid=Validate(default);
            else {
                var token=BeginCheck("正在核对 "+files.Length.ToString("N0")+" 个文件…");
                void Released(object sender,MouseButtonEventArgs e)=>loading?.Cancel();
                if(forDrag)Window.PreviewMouseLeftButtonUp+=Released;
                try {
                    valid=await Task.Run(()=>Validate(token),token);
                    token.ThrowIfCancellationRequested();
                    if(disposed)return Array.Empty<string>();
                    State();
                }catch(OperationCanceledException){
                    if(!disposed)Inform("已取消操作，未发送文件。");
                    return Array.Empty<string>();
                }finally {
                    if(forDrag)Window.PreviewMouseLeftButtonUp-=Released;
                    EndCheck();
                }
            }
            if(!valid) {
                Inform("文件已变化或不可用。请核对后重新选择，未发送任何文件。");
                return Array.Empty<string>();
            }
            return files.Select(f=>f.File).ToArray();
        }
        async void Copy(bool paths)
        {
            if(dragging)return;
            try {
                var files=await Prepare();if(files.Length==0)return;
                if(paths)Clipboard.SetText(string.Join(Environment.NewLine,files));
                else Clipboard.SetDataObject(Integration.Payload(files),true);
                Inform("已复制 "+files.Length+(paths?" 条路径":" 个文件，可粘贴到目标位置"));
            }catch(Exception ex){Inform("无法使用剪贴板："+ex.Message);}
        }
        async void Move(object s,MouseEventArgs e)
        {
            if(!start.HasValue || dragging || loading!=null || example)return;
            if(e.LeftButton!=MouseButtonState.Pressed){start=null;FlushDeferred();return;}
            var d=e.GetPosition(Window)-start.Value;
            if(Math.Abs(d.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            start=null;dragging=true;
            try {
                // Keep receiving a release even if the pointer leaves the window during a large recheck.
                if(Selected?.Count>32 && !Window.CaptureMouse())return;
                var files=await Prepare(forDrag:true);
                if(Window.IsMouseCaptured)Window.ReleaseMouseCapture();
                if(files.Length==0 || disposed || Mouse.LeftButton!=MouseButtonState.Pressed)return;
                Window.AllowDrop=false;
                DragDrop.DoDragDrop(Window,Integration.Payload(files),DragDropEffects.Copy);
            }catch(Exception ex){if(!disposed)Inform(ex.Message);}
            finally {
                dragging=false;
                if(Window.IsMouseCaptured)Window.ReleaseMouseCapture();
                if(!disposed){Window.AllowDrop=true;Show("Highlight",false);FlushDeferred();}
            }
        }
        void Locate()
        {
            if(example || Selected==null)return;
            var f=(Items.SelectedItem as Recent)??Selected.Files[0];
            Open(f.File,true);
        }
        void Open(string path,bool select)
        {
            try{if(select?!File.Exists(path):!Directory.Exists(path))throw new IOException("这个位置已不可用");Desktop.ShowPath(path,select);}
            catch(Exception ex){Inform(ex.Message);}
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;loading?.Cancel();messageTimer.Stop();Engine.Updated-=QueueUpdate;Engine.Dispose();shell?.Dispose();
        }
    }
}

