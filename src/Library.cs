using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WallVault {
    [DataContract] internal class Project {
        [DataMember(Name="file")] public string File {get;set;}
        [DataMember(Name="title")] public string Title {get;set;}
        [DataMember(Name="type")] public string Kind {get;set;}
        [DataMember(Name="preview")] public string Preview {get;set;}
    }

    internal sealed class Entry : INotifyPropertyChanged {
        public bool Whole {get;set;} public string PathName {get;set;}
        public string Output {get;set;}
        public string Title {get;set;}
        public string Preview {get;set;}
        public DateTime Date {get;set;}
        public long Bytes {get;set;}
        public ulong Id {get;set;}
        public string Size { get {return Pretty(Bytes);} }
        public string Sub { get {return Id==0 ? Path.GetDirectoryName(PathName) : "ID  "+Id+"     ·     "+Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm");} }
        public string Ext { get{return Path.GetExtension(PathName).Trim('.').ToUpperInvariant();} }
        public string Stem { get {return Id==0? Path.GetFileNameWithoutExtension(PathName) : Title+" ["+Id+"]";} }
        bool chosen;
        string status="待转存";
        string info="";
        bool removed;
        public bool Chosen {get{return chosen;} set{if(value!=chosen){chosen=value; Notify("Chosen");}}}
        public bool Available {get{return !removed;} }
        public string State {get{return status;} set{status=value; Notify("State");}}
        public string Info {get{return info;} set{info=value; Notify("Info");}}
        public void Done() {removed=true; Chosen=false; Notify("Available");}
        public event PropertyChangedEventHandler PropertyChanged;
        void Notify(string key){if(PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs(key));}
        public static string Pretty(long b){
            if(b<1024)return b+" B";
            string[] units={"KiB","MiB","GiB","TiB"};double n=b/1024d;int k=0;
            while(n>=1024 && k<units.Length-1){k++;n/=1024d;}
            return n.ToString(n<10?"0.##":"0.#",CultureInfo.InvariantCulture)+" "+units[k];
        }
        WeakReference thumb;
        bool reading,broken;
        bool previewMode;
        public bool ShowThumb { get{return previewMode;} set{if(previewMode!=value){previewMode=value;Notify("ShowThumb");Notify("Thumbnail");Notify("HasGif");Notify("Placeholder");}} }
        public bool HasGif {get{return ShowThumb && !broken && Preview!=null && Preview.EndsWith(".gif",StringComparison.OrdinalIgnoreCase);}}
        public string Placeholder {get{return !ShowThumb?Ext:Preview==null?"暂无封面":broken?"封面不可用":"加载中…";}}
        public BitmapSource Thumbnail {get{
            if(!ShowThumb || Preview==null || broken)return null;
            BitmapSource value=thumb==null?null:thumb.Target as BitmapSource;
            if(value==null && !reading)ReadThumb();
            return value;
        }}
        async void ReadThumb(){
            reading=true;
            var value=await Covers.Read(Preview,320);
            if(value!=null){
                thumb=new WeakReference(value);
                Covers.Keep(value);
            }else broken=true;
            reading=false;
            Notify("Placeholder");Notify("HasGif");Notify("Thumbnail");
        }
        public void Validate(bool strict) {
            var f=new FileInfo(PathName);
            if(!f.Exists || f.Length!=Bytes || f.LastWriteTimeUtc!=Date || (f.Attributes & FileAttributes.ReparsePoint)!=0)
                throw new IOException("源文件已变动，请刷新列表后重试。");
            if(Id==0){
                if(Transfer.IsManaged(PathName) || !Transfer.IsVideo(PathName))throw new IOException("普通文件模式不能处理创意工坊文件。");
                return;
            }
            if(!strict)return;
            var dir=new DirectoryInfo(Path.Combine(SteamSession.Library,Id.ToString()));
            Entry now=Library.Parse(dir);
            if(now==null || !String.Equals(PathName,now.PathName,StringComparison.OrdinalIgnoreCase) || now.Title!=Title ||
                !String.Equals(Preview,now.Preview,StringComparison.OrdinalIgnoreCase))
                throw new IOException("壁纸项目结构异常或已更改，已阻止退订。");
            var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase){PathName,Path.Combine(dir.FullName,"project.json")};
            if(!String.IsNullOrWhiteSpace(Preview))known.Add(Preview);
            if(dir.EnumerateFileSystemInfos().Any(e=>!known.Contains(e.FullName) ||
                (e.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0))
                throw new IOException("壁纸文件夹含额外文件或目录，已阻止退订。可取消勾选退订并仅转存视频。");
        }
    }

    internal static class Library {
        internal static Entry Parse(DirectoryInfo dir,bool whole=false) {
            ulong id;
            if(!ulong.TryParse(dir.Name,out id) || id==0 || id.ToString()!=dir.Name ||
                (dir.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("无效的项目目录。");
            FileInfo jf=new FileInfo(Path.Combine(dir.FullName,"project.json"));
            if(!jf.Exists || (jf.Attributes&FileAttributes.ReparsePoint)!=0 || jf.Length>4194304)throw new IOException("项目说明不完整。");
            Project p;
            using(var s=jf.OpenRead()){
                p=(Project)new DataContractJsonSerializer(typeof(Project)).ReadObject(s);
            }
            if(whole && p!=null)return new Entry{Whole=true,Id=id,Title=String.IsNullOrWhiteSpace(p.Title)?dir.Name:p.Title,Preview=Covers.Resolve(dir.FullName,p.Preview),Date=jf.LastWriteTimeUtc,Bytes=Backup.Snapshot(dir.FullName).Sum(f=>f.Length),PathName=jf.FullName}; if(p==null || !String.Equals(p.Kind,"video",StringComparison.OrdinalIgnoreCase))return null;
            if(!Transfer.IsVideo(p.File) || Path.GetFileName(p.File)!=p.File || p.File.Contains(":"))
                throw new IOException("不支持此视频路径。");
            FileInfo video=new FileInfo(Path.Combine(dir.FullName,p.File));
            if(!video.Exists || (video.Attributes&FileAttributes.ReparsePoint)!=0 || video.Length==0)
                throw new IOException("视频未完整下载。");
            string title=Regex.Replace(p.Title??"", @"[\p{C}\s]+"," ").Trim();
            if(title.Length==0)title=Path.GetFileNameWithoutExtension(video.Name);
            string preview=Covers.Resolve(dir.FullName,p.Preview);
            return new Entry{Id=id,Title=title,Bytes=video.Length,Date=video.LastWriteTimeUtc,Preview=preview,PathName=video.FullName};
        }
        internal static List<Entry> Scan(string path,out int other,out int failed,bool whole=false) {
            other=failed=0;
            var results=new List<Entry>();
            if(String.IsNullOrWhiteSpace(path))return results;
            foreach(DirectoryInfo d in new DirectoryInfo(path).EnumerateDirectories()){
                try {var video=Parse(d,whole); if(video!=null)results.Add(video);else other++;}
                catch(Exception){failed++;}
            }
            return results;
        }
        internal static Entry Local(string path) {
            var f=new FileInfo(path);
            if(Transfer.IsManaged(f.FullName) || !Transfer.IsVideo(f.Name) || !f.Exists || f.Length==0 ||
                (f.Attributes&FileAttributes.ReparsePoint)!=0) return null;
            return new Entry{PathName=f.FullName,Title=f.Name,Bytes=f.Length,Date=f.LastWriteTimeUtc};
        }
    }
}
