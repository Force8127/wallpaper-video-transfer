using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace WallVault {
    // The local path comes exclusively from the author's preview property.
    internal static class Covers {
        static readonly SemaphoreSlim readers=new SemaphoreSlim(3,3);
        static readonly Queue<BitmapSource> recent=new Queue<BitmapSource>();
        internal static string Resolve(string project,string raw) {
            if(String.IsNullOrWhiteSpace(raw))return null;
            try {
                string name=raw.Replace('/','\\');
                if(Path.IsPathRooted(name) || name.IndexOf(':')!=-1 ||
                   !Regex.IsMatch(name,@"[.](jpe?g|jfif|gif|png|bmp|webp)$",RegexOptions.IgnoreCase))return null;
                string result=project;
                foreach(string part in name.Split('\\')){
                    if(part==".")continue;
                    if(String.IsNullOrWhiteSpace(part) || part==".." || part.EndsWith(".") || part.EndsWith(" ") ||
                       part.IndexOfAny(Path.GetInvalidFileNameChars())!=-1)return null;
                    result=Path.Combine(result,part);
                    if((File.GetAttributes(result)&FileAttributes.ReparsePoint)!=0)return null;
                }
                return File.Exists(result)?result:null;
            }catch{return null;}
        }
        internal static void Keep(BitmapSource bmp){
            lock(recent){recent.Enqueue(bmp);while(recent.Count>72)recent.Dequeue();}
        }
        internal static async Task<BitmapSource> Read(string path,int bound) {
            if(String.IsNullOrEmpty(path))return null;
            await readers.WaitAsync().ConfigureAwait(false);
            try {return await Task.Run(()=>Decode(path,bound)).ConfigureAwait(false);}
            catch{return null;}
            finally {readers.Release();}
        }
        static BitmapSource Decode(string path,int bound) {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return null;
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
                if(file.Length==0 || file.Length>32L*1024*1024)return null;
                var frame=BitmapFrame.Create(file,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
                int w=frame.PixelWidth,h=frame.PixelHeight;
                if(w<1 || h<1 || w>16384 || h>16384 || (long)w*h>48000000)return null;
                file.Position=0;
                var image=new BitmapImage();
                image.BeginInit();
                image.CacheOption=BitmapCacheOption.OnLoad;
                image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource=file;
                if(Math.Max(w,h)>bound){
                    if(w>=h)image.DecodePixelWidth=bound;else image.DecodePixelHeight=bound;
                }
                image.EndInit();image.Freeze();
                return image;
            }
        }
    }
}
