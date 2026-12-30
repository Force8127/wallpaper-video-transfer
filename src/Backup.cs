using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
namespace WallVault {
 internal static class Backup {
  static void Guard(string path){
   for(string p=path;p!=null;p=Path.GetDirectoryName(p))
    if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("跳过链接目录或文件。");
  }
  static IEnumerable<FileInfo> Files(DirectoryInfo dir){
   foreach(var f in dir.EnumerateFileSystemInfos()){
    if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("壁纸含链接，已跳过。");
    if(f is DirectoryInfo){foreach(var child in Files((DirectoryInfo)f))yield return child;}
    else yield return (FileInfo)f;
   }
  }
  internal static FileInfo[] Snapshot(string root){
   Guard(root);
   return Files(new DirectoryInfo(root)).OrderBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase).ToArray();
  }
  internal static string Save(Entry item,string dest,CancellationToken token,Action<long,long> report){
   string root=Path.GetDirectoryName(item.PathName);
   dest=Path.GetFullPath(dest);
   Guard(dest);
   if(Transfer.IsManaged(dest)|| (dest.TrimEnd('\\')+"\\").StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))
     throw new IOException("请将壁纸保存到创意工坊之外。");
   var files=Snapshot(root);
   long total=files.Sum(x=>x.Length),done=0;
   if(total<=0||total!=item.Bytes||!files.Any(f=>f.Name=="project.json"))throw new IOException("项目发生变化，请刷新。");
   string part=Path.Combine(dest,Guid.NewGuid().ToString("N")+".part");
   bool mine=false;
   try{
    byte[] buf=new byte[262144],check=new byte[buf.Length];
    using(var output=new FileStream(part,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
     mine=true;
     using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true)){
      foreach(var file in files){
       token.ThrowIfCancellationRequested();
       Guard(file.FullName);
       string name=item.Id+"/"+file.FullName.Substring(root.Length+1).Replace('\\','/');
       using(var src=file.OpenRead())
       using(var dst=zip.CreateEntry(name,CompressionLevel.NoCompression).Open()){
        int n;while((n=src.Read(buf,0,buf.Length))>0){token.ThrowIfCancellationRequested();dst.Write(buf,0,n);done+=n;report(done,total*2);}
       }
      }
     }
     output.Flush(true);output.Position=0;
     using(var zip=new ZipArchive(output,ZipArchiveMode.Read,true)){
      for(int i=0;i<files.Length;i++){
       var f=files[i];Guard(f.FullName);
       using(var src=f.OpenRead())
       using(var dst=zip.Entries[i].Open()){
        int n;while((n=src.Read(buf,0,buf.Length))>0){
         token.ThrowIfCancellationRequested();
         for(int j=0;j<n;){int r=dst.Read(check,j,n-j);if(r==0)throw new IOException("备份不完整");j+=r;}
         for(int j=0;j<n;j++)if(buf[j]!=check[j])throw new IOException("内容校验失败");
         done+=n;report(done,total*2);
        }
        if(dst.ReadByte()!=-1)throw new IOException("长度校验失败");
       }
      }
     }
    }
    if(!files.Select(f=>f.FullName+":"+f.Length+":"+f.LastWriteTimeUtc.Ticks).SequenceEqual(Snapshot(root).Select(f=>f.FullName+":"+f.Length+":"+f.LastWriteTimeUtc.Ticks)))throw new IOException("项目已变动，请重新备份。");
    token.ThrowIfCancellationRequested();
    string prefix=Path.Combine(dest,"Wallpaper-"+item.Id);
    string final=prefix+".zip";
    for(int i=2;File.Exists(final)||Directory.Exists(final);i++)final=prefix+" ("+i+").zip";
    File.Move(part,final);mine=false;return final;
   }finally{if(mine)File.Delete(part);}
  }
 }
}
