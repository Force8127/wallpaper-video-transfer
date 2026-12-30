using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Diagnostics;
using System.Collections.Generic;
using Microsoft.Win32;

namespace WallVault {
    internal partial class MainUI {
        void SetPath(){
            Text("Dest").Text=dest==""?"请选择目标文件夹，首次选择后会记住路径":dest;
            Text("Dest").ToolTip=dest;
            B("Open").IsEnabled=dest!="";
        }
        bool Pick(bool target){
            try{
                string start=target && Directory.Exists(dest)?dest:Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                string chosen=FolderPicker.Pick(new WindowInteropHelper(win).Handle,start,target?"选择视频转存位置":"选择要添加的文件夹");
                if(String.IsNullOrEmpty(chosen))return false;
                if(Transfer.IsManaged(chosen)){Warn("请使用创意工坊和壁纸工程以外的普通文件夹。");return false;}
                if(!target){Import(new[]{chosen});return true;}
                dest=Path.GetFullPath(chosen);
                SetPath();Stats();
                try{
                    if(File.Exists(Settings) && (File.GetAttributes(Settings)&FileAttributes.ReparsePoint)!=0)throw new IOException();
                    string temp=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"."+Guid.NewGuid().ToString("N")+".tmp");
                    using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var writer=new StreamWriter(f,new UTF8Encoding(false)))writer.Write(dest);
                    if(File.Exists(Settings))File.Replace(temp,Settings,null);
                    else File.Move(temp,Settings);
                }catch{Warn("当前目录无法保存偏好，本次选择仍然有效。");}
                return true;
            }catch(Exception ex){Warn(ex.Message);return false;}
        }
        void OpenFolder(string path,bool select){
            try{
                if(String.IsNullOrEmpty(path) || path.Contains("\"") || !(select?File.Exists(path):Directory.Exists(path)))throw new IOException("文件或文件夹已不存在，请刷新或重新选择。");
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                    (select?"/select,":"")+"\""+path+"\""){UseShellExecute=false});
            }catch(Exception e){Warn(e.Message);}
        }
        void AddFiles(){
            var dlg=new OpenFileDialog{Title="添加本地视频",Multiselect=true,CheckFileExists=true,
             Filter="常用视频|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.m4v;*.ts;*.m2ts;*.flv;*.wmv;*.mpg;*.mpeg;*.3gp;*.rmvb;*.vob;*.mts;*.ogv|所有文件|*.*"};
            if(dlg.ShowDialog(win)==true) Import(dlg.FileNames);
        }
        void Import(string[] paths) {
            if(busy || paths==null)return;
            int skipped=0,added=0;
            var existing=local.Where(v=>v.Available).ToDictionary(v=>v.PathName,StringComparer.OrdinalIgnoreCase);
            bulk=true;
            foreach(string path in paths) {
                try{
                    if(Transfer.IsManaged(Path.GetFullPath(path))){skipped++;continue;}
                    bool folder=Directory.Exists(path);
                    if(folder && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0){skipped++;continue;}
                    string[] files=folder?Directory.EnumerateFiles(path).Where(Transfer.IsVideo).ToArray():new[]{path};
                    foreach(var f in files){
                        try{
                            var v=Library.Local(f);
                            if(v==null){skipped++;continue;}
                            Entry old;
                            if(existing.TryGetValue(v.PathName,out old)){old.Chosen=true;added++;continue;}
                            v.Chosen=true;v.PropertyChanged+=Picked;
                            local.Add(v);existing[v.PathName]=v;added++;
                        }catch{skipped++;}
                    }
                }catch{skipped++;}
            }
            bulk=false;
            if(added>0)Switch(false);
            if(skipped>0 || added==0)Warn((added==0?"没有添加可用的视频。":"已跳过 "+skipped+" 个不可用的条目。")+"\n请选择已下载完成的普通视频。创意工坊中的文件请在“壁纸库”中转存。");
        }
    }
}
