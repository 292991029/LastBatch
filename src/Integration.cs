using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Forms=System.Windows.Forms;

namespace LastBatch
{
    internal sealed class Preferences
    {
        public string[] Roots=Array.Empty<string>();
        public bool Recursive=true,Remember;
        public static string Location=>Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LastBatch.settings");
        const string Magic="#LastBatch-local-v1";
        public static Preferences Load(string path)
        {
            if(!File.Exists(path)) return new Preferences();
            if(new FileInfo(path).Length>65536 || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("未读取异常的设置文件");
            var lines=File.ReadAllLines(path,Encoding.UTF8);
            if(lines.Length<2 || lines[0]!=Magic || !(lines[1]=="tree" || lines[1]=="flat"))
                throw new IOException("设置格式无法识别，未启用监听。");
            var roots=lines.Skip(2).Where(x=>x.Length>0).Take(16).ToArray();
            return new Preferences { Roots=roots,Recursive=lines[1]=="tree",Remember=roots.Length>0 };
        }
        public void Save(string path)
        {
            bool prior=File.Exists(path);
            if(prior) Load(path); // do not replace a foreign file
            if(!Remember && !prior) return;
            var lines=new List<string>{Magic,Recursive?"tree":"flat"};
            if(Remember) lines.AddRange(Roots);
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool created=false;
            try {
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write)) {
                    created=true;
                    using(var writer=new StreamWriter(stream,new UTF8Encoding(false))) foreach(string line in lines) writer.WriteLine(line);
                }
                if(prior)File.Replace(tmp,path,null);else File.Move(tmp,path);
                created=false;
            } finally {if(created) try { File.Delete(tmp); } catch { } }
        }
    }

    internal sealed class Integration : IDisposable
    {
        [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(IntPtr hwnd,int id,uint mod,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id,uint flags,IntPtr token,out IntPtr path);
        public static string Downloads()
        {
            Guid id=new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if(SHGetKnownFolderPath(ref id,0x4000,IntPtr.Zero,out var p)!=0)return null;
            try{return Marshal.PtrToStringUni(p);}finally{Marshal.FreeCoTaskMem(p);}
        }
        public static DataObject Payload(IEnumerable<string> files)
        {
            var data=new DataObject();
            data.SetData(DataFormats.FileDrop,files.ToArray(),true);
            data.SetData("Preferred DropEffect",new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)));
            return data;
        }
        const int Id=0x6061;
        readonly IntPtr handle;
        readonly HwndSource source;
        readonly Action toggle;
        readonly Forms.NotifyIcon tray;
        readonly Icon icon;
        readonly bool registered;
        public readonly string Key;
        public readonly int KeyError;
        public Integration(Window w,Action toggle,Action open,Action close)
        {
            this.toggle=toggle;
            try {
                handle=new WindowInteropHelper(w).Handle;
                source=HwndSource.FromHwnd(handle);
                source.AddHook(Message);
                if(RegisterHotKey(handle,Id,0x4001,0x51)) {Key="Alt + Q";registered=true;}
                else if(RegisterHotKey(handle,Id,0x4003,0x4A)) {Key="Ctrl + Alt + J";registered=true;}
                else {KeyError=Marshal.GetLastWin32Error(); Key=KeyError==1409 ? "热键被占用" : "热键不可用";}
                using(var input=Desktop.Resource("app.ico")) icon=new Icon(input,32,32);
                tray=new Forms.NotifyIcon {Icon=icon,Text="LastBatch  ·  "+Key};
                var menu=new Forms.ContextMenuStrip();
                menu.Items.Add("打开 LastBatch",null,(s,e)=>w.Dispatcher.BeginInvoke(open));
                menu.Items.Add("退出并停止监听",null,(s,e)=>w.Dispatcher.BeginInvoke(close));
                tray.ContextMenuStrip=menu;
                tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)w.Dispatcher.BeginInvoke(open);};
                tray.Visible=true;
            } catch {
                Dispose();
                throw;
            }
        }
        IntPtr Message(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled)
        {
            if(msg==0x312 && wp.ToInt32()==Id) {
                handled=true;toggle();
            }
            return IntPtr.Zero;
        }
        public void Dispose()
        {
            if(registered)UnregisterHotKey(handle,Id);
            source?.RemoveHook(Message);
            if(tray!=null) {
                tray.Visible=false;
                tray.ContextMenuStrip?.Dispose();
                tray.Dispose();
            }
            icon?.Dispose();
        }
    }
}
