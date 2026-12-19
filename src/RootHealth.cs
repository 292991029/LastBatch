using System;
using System.IO;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace LastBatch
{
    // A watcher can remain attached to a renamed directory even after another
    // directory takes its old name. Probe only the configured root identities.
    internal sealed class RootHealth
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Ident {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
            FileMode creation,uint flags, IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h,out Ident info);
        public readonly string Path;
        readonly Ident original;
        public RootHealth(string path)
        {
            Path=path;original=Read();
        }
        Ident Read()
        {
            // Directory metadata only. FILE_FLAG_BACKUP_SEMANTICS | OPEN_REPARSE_POINT.
            using(var h=CreateFile(Path,0,FileShare.ReadWrite|FileShare.Delete,IntPtr.Zero,FileMode.Open,0x02200000,IntPtr.Zero)) {
                if(h.IsInvalid || !GetFileInformationByHandle(h,out var id))
                    throw new IOException("无法确认监听目录："+Path,new Win32Exception(Marshal.GetLastWin32Error()));
                if((id.Attributes & (uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))!=(uint)FileAttributes.Directory)
                    throw new IOException("目录已被替换："+Path);
                return id;
            }
        }
        public bool Valid()
        {
            try{
                Ident now=Read();
                return now.Volume==original.Volume && now.IndexHigh==original.IndexHigh && now.IndexLow==original.IndexLow;
            } catch(IOException){return false;}
        }
    }
}
