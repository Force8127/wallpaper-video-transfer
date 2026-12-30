using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WallVault {
    // Both roots are empty, test-owned directories. Never use machine-wide discovery here.
    internal static class Checks {
        static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        internal static void Require(bool ok, string label) {
            if (!ok) throw new Exception(label);
        }
        static void Reject(Action operation, string label) {
            try { operation(); }
            catch (IOException) { return; }
            throw new Exception(label);
        }
        static string Folder(string parent, string name) {
            return Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        }
        static string Project(string library, int id, string preview) {
            string dir = Folder(library, id.ToString());
            File.WriteAllText(Path.Combine(dir,"project.json"),
                "{\"type\":\"video\",\"file\":\"video.mp4\",\"title\":\"片段 " + id +
                "\",\"preview\":\"" + preview + "\"}", Utf8);
            File.WriteAllBytes(Path.Combine(dir,"video.mp4"), Enumerable.Repeat((byte)id, 8192).ToArray());
            return dir;
        }
        static string VdfPath(string path) {
            return "\"" + path.Replace("\\","\\\\") + "\"";
        }

        static Entry[] Workshop(string other) {
            string client = Folder(Root, "Steam [test]");
            string apps = Folder(client, "steamapps");
            string empty = Folder(apps, @"workshop\content\431960");
            string api = Path.Combine(Folder(apps, @"common\引擎 1\bin"), "steam_api64.dll");
            File.WriteAllText(api, "not a library", Utf8);
            File.WriteAllText(Path.Combine(apps, "appmanifest_431960.acf"),
                "\"AppState\" { \"appid\" \"431960\" \"installdir\" \"引擎 1\" }", Utf8);
            string media = Folder(other, "素材 [A] & #1");
            string library = Folder(media, @"steamapps\workshop\content\431960");
            SteamSession.Library = library;
            Project(library, 1, "cover.png");
            Project(library, 2, "missing.gif");
            Project(library, 3, "../external.png");
            Project(library, 4, "");
            File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"),
                "\"libraryfolders\" {\n// primary, alternate and duplicate legacy entry\n" +
                "\"0\" { \"path\" " + VdfPath(client) + " }\n" +
                "\"1\" { \"path\" " + VdfPath(media) + " }\n" +
                "\"2\" " + VdfPath(media) + "\n}", Utf8);

            var roots = new[] {client};
            Require(SteamLocator.FindLibraries(roots).SequenceEqual(new[] {library,empty}), "VDF ranking or duplicate");
            Require(SteamLocator.FindApis(roots).SequenceEqual(new[] {api}), "custom installation directory");
            Console.WriteLine("PASS  VDF discovery, custom install, Unicode and punctuation ({0})",
                String.Equals(Path.GetPathRoot(client),Path.GetPathRoot(media),StringComparison.OrdinalIgnoreCase)
                    ? "two roots on one drive" : "two drives");

            // Generate a tiny valid PNG. The untrusted preview points to a real file outside its project.
            string cover = Path.Combine(library, @"1\cover.png");
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4,2,96,96,PixelFormats.Bgra32,null,new byte[32],16)));
            using (var f = File.Open(cover,FileMode.CreateNew,FileAccess.Write)) png.Save(f);
            File.Copy(cover,Path.Combine(library,"external.png"));
            int otherCount, failed;
            Entry[] items = Library.Scan(library,out otherCount,out failed).OrderBy(e=>e.Id).ToArray();
            Require(items.Length==4 && otherCount==0 && failed==0, "workshop scan");
            Require(items[0].Preview==cover && items.Skip(1).All(e=>e.Preview==null), "preview containment");
            var image = Covers.Read(cover,2).GetAwaiter().GetResult();
            Require(image!=null && image.PixelWidth==2 && image.PixelHeight==1 && image.IsFrozen, "image decoding");
            Require(Covers.Resolve(Path.Combine(library,"1"),cover)==null, "absolute preview path");
            Require(Library.Local(items[0].PathName)==null, "workshop accepted as ordinary video");
            Console.WriteLine("PASS  PNG association and decoding, missing and out-of-project previews");
            return items;
        }

        static void TransferChecks(string other) {
            string src = Path.Combine(Folder(other, "输入"), "测试 [01].mp4");
            string dest = Folder(Root, "输出");
            var data = new byte[1024*1024 + 19];
            new Random(41).NextBytes(data);
            File.WriteAllBytes(src,data);
            bool reused;
            var ct = CancellationToken.None;
            string copy = Transfer.CopyVerified(src,dest,"NUL",ct,null,out reused);
            Require(!reused && File.ReadAllBytes(copy).SequenceEqual(data), "copy bytes");
            string again = Transfer.CopyVerified(src,dest,"NUL",ct,null,out reused);
            Require(reused && again==copy, "reuse");
            var changed = (byte[])data.Clone();
            changed[changed.Length-1] ^= 1;
            File.WriteAllBytes(copy,changed);
            Reject(()=>{using(Transfer.LockVerified(src,copy,ct,null)){}}, "stale copy verified");
            string numbered = Transfer.CopyVerified(src,dest,"NUL",ct,null,out reused);
            Require(!reused && numbered!=copy && File.ReadAllBytes(numbered).SequenceEqual(data)
                    && File.ReadAllBytes(copy).SequenceEqual(changed), "existing file overwritten");
            Reject(()=>Transfer.CopyVerified(src,SteamSession.Library,null,ct,null,out reused), "workshop destination");
            Reject(()=>Transfer.CopyVerified(src,Path.GetDirectoryName(src),null,ct,null,out reused), "same directory");
            using (var stop = new CancellationTokenSource()) {
                try {
                    // Cancel on the final verification tick, just before publication.
                    Transfer.CopyVerified(src,dest,"cancel",stop.Token,(n,max)=>{if(n==max)stop.Cancel();},out reused);
                    throw new Exception("cancel ignored");
                } catch (OperationCanceledException) { Require(stop.IsCancellationRequested, "unexpected cancellation"); }
            }
            Require(Directory.GetFiles(dest).Length==2 && File.ReadAllBytes(src).SequenceEqual(data), "cancel cleanup");
            Console.WriteLine("PASS  byte checks, name collision, reuse, cancellation and folder guards");
        }

        [STAThread] static int Main(string[] args) {
            try {
                Require(args.Length==1 && Path.GetFileName(args[0])==new DirectoryInfo(Root).Name,
                    "Launch through tests/run.ps1 to create isolated scratch folders.");
                var items = Workshop(args[0]);
                var root=Folder(Root,"scene");
                var scene=Folder(root,"4321");
                var nested=Folder(scene,"materials");
                File.WriteAllText(Path.Combine(scene,"project.json"),"{\"type\":\"scene\",\"title\":\"Demo\"}");
                File.WriteAllText(Path.Combine(nested,"resource.txt"),"example");
                int a,b;
                var project=Library.Scan(root,out a,out b,true).Single();
                var dest=Folder(Root,"archive");
                var token=System.Threading.CancellationToken.None;
                var z=Backup.Save(project,dest,token,(p,m)=>{});
                using(var s=File.OpenRead(z))
                using(var zip=new System.IO.Compression.ZipArchive(s,System.IO.Compression.ZipArchiveMode.Read))
                using(var r=new StreamReader(zip.GetEntry("4321/materials/resource.txt").Open()))
                    Require(zip.Entries.Count==2 && r.ReadToEnd()=="example","nested scene backup");
                Require(z!=Backup.Save(project,dest,token,(p,m)=>{}),"conflict");
                try{Backup.Save(project,dest,new System.Threading.CancellationToken(true),(p,m)=>{});throw new Exception("cancel");}catch(OperationCanceledException){}
                Require(Directory.GetFiles(dest).Length==2,"cancel cleanup");
                Console.WriteLine("PASS  complete scene archive, nested assets, conflicts and cancellation");
                TransferChecks(args[0]);
                MainUI.CheckQueue(items, Folder(Root,"export"));
                return 0;
            } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }

    // This fake replaces SteamSession.cs at compile time. No requests, deletions or account lookups.
    internal sealed class SteamSession : IDisposable {
        internal static string Library, Export;
        internal const uint Account = 1;
        internal static readonly List<ulong> Requests = new List<ulong>();
        internal SteamSession(uint account) { Checks.Require(account==Account, "account mismatch"); }
        public void Dispose() {}
        internal void CheckItem(ulong id, string source) {
            Checks.Require(Path.GetDirectoryName(source)==Path.Combine(Library,id.ToString()), "item mismatch");
        }
        internal void UnsubscribeVerified(ulong id, string source, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            CheckItem(id,source);
            string copy = Directory.GetFiles(Export).Single(p=>Path.GetFileName(p).Contains("["+id+"]"));
            Checks.Require(File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(copy)), "unverified export");
            bool locked = false;
            try { using (File.Open(copy,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)) {} }
            catch (IOException) { locked=true; }
            Checks.Require(locked, "export unlocked while submitting");
            Requests.Add(id);
            if (id==2) throw new IOException("Simulated disconnect after submission");
        }
    }

    internal partial class MainUI {
        // Only load the embedded UI used by Jobs.Run. Skip app startup and all system discovery.
        MainUI(string export) {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                win = (Window)XamlReader.Load(s);
            dest = SteamSession.Export = export;
        }
        Totals Batch(bool remove, params Entry[] items) {
            var totals = new Totals();
            Run(items,true,remove,SteamSession.Account,items.Sum(e=>e.Bytes),totals,CancellationToken.None);
            return totals;
        }
        internal static void CheckQueue(Entry[] items, string dest) {
            var ui = new MainUI(dest);
            var requests = SteamSession.Requests;
            var first = ui.Batch(false,items[0]);
            Checks.Require(first.Copied==1 && first.Errors==0 && requests.Count==0, "copy-only submitted request");
            var reused = ui.Batch(true,items[0]);
            Checks.Require(reused.Reused==1 && reused.Removed==1 && requests.SequenceEqual(new ulong[] {1}),
                "verified reuse before simulated request\n"+reused.Log);
            var lost = ui.Batch(true,items.Skip(1).ToArray());
            Checks.Require(lost.Errors==1 && lost.Removed==0 && lost.Processed==1 && File.Exists(items[1].Output)
                && items[2].Output==null && items[3].Output==null && requests.SequenceEqual(new ulong[] {1,2}),
                "uncertain request retried or queue continued\n"+lost.Log);
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(items[3].PathName),"another.mp4"),new byte[]{1});
            var extra = ui.Batch(true,items[3]);
            Checks.Require(extra.Errors==1 && items[3].Output==null && requests.Count==2
                && items.All(e=>File.Exists(e.PathName)), "unexpected request or removal");
            Console.WriteLine("PASS  copy-only, locked export, simulated disconnect, stop queue and extra-file guard");
        }
    }
}

