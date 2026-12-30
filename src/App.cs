using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

[assembly: AssemblyTitle("wallpaper视频转存工具")]
[assembly: AssemblyProduct("wallpaper视频转存工具")]
[assembly: AssemblyDescription("将 Wallpaper Engine 视频壁纸和本地视频转存到指定目录")]
[assembly: AssemblyVersion("2.1.0.0")]

namespace WallVault {
    internal partial class MainUI {
        readonly Window win;
        T UI<T>(string name) where T:FrameworkElement {return (T)win.FindName(name);}
        Button B(string n){return UI<Button>(n);}
        TextBlock Text(string n){return UI<TextBlock>(n);}
        CheckBox Check(string n){return UI<CheckBox>(n);}
        void Show(string n,bool yes){UI<FrameworkElement>(n).Visibility=yes?Visibility.Visible:Visibility.Collapsed;}
        static SolidColorBrush Paint(string hex){return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);}
        static readonly string Settings=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"转存位置.txt");
        string dest="";
        bool workshop=true,busy,bulk,loading;
        int other,failed;
        int order=0;
        bool desc=true;
        List<Entry> library=new List<Entry>(),local=new List<Entry>(),shown=new List<Entry>();
        List<Entry> Current {get{return workshop?library:local;}}
        ListBox list;
        TextBox query;
        string details="";
        CancellationTokenSource stop;

        [STAThread] static void Main(string[] args) {
            var app=new Application();
            try {
                var m=new MainUI();
                m.win.ContentRendered+=delegate(object sender,EventArgs e){m.Initial(args);};
                app.Run(m.win);
            } catch(Exception e) {
                MessageBox.Show("启动或运行出现问题。\n"+e.GetBaseException().Message,"wallpaper视频转存工具",MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }
        bool first=true;
        void Initial(string[] args){
            if(!first)return; first=false;
            if(args.Length>0) Import(args);
            ScanAsync();
        }
        MainUI() {
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                win=(Window)XamlReader.Load(s);
            win.Height=Math.Min(win.Height,SystemParameters.WorkArea.Height-35);
            win.Width=Math.Min(win.Width,SystemParameters.WorkArea.Width-24);
            query=UI<TextBox>("Query");list=UI<ListBox>("Items");
            try {
                if(File.Exists(Settings) && new FileInfo(Settings).Length<2048){
                    string previous=File.ReadAllText(Settings,Encoding.UTF8).Trim();
                    if(previous.Length>=3 && previous[1]==':' && previous[2]=='\\' && Directory.Exists(previous) && !Transfer.IsManaged(previous))
                        dest=Path.GetFullPath(previous);
                }
            }catch{}
            SetPath();
            B("Wall").Click+=(s,e)=>Switch(true);
            B("Normal").Click+=(s,e)=>Switch(false);
            B("ByTitle").Click+=(s,e)=>Sort(1);
            B("ByDate").Click+=(s,e)=>Sort(0);
            B("BySize").Click+=(s,e)=>Sort(2);
            B("CardDate").Click+=(s,e)=>Sort(0);
            B("CardTitle").Click+=(s,e)=>Sort(1);
            B("CardSize").Click+=(s,e)=>Sort(2);
            SetupBrowser();Check("Whole").Click+=(s,e)=>ScanAsync();
            B("Reload").Click+=(s,e)=>ScanAsync();
            B("AddFiles").Click+=(s,e)=>AddFiles();
            B("AddFolder").Click+=(s,e)=>Pick(false);
            B("ClearLocal").Click+=(s,e)=>{local.Clear();Check("Remove").IsChecked=false;Filter();};
            B("ClearQuery").Click+=(s,e)=>query.Clear();
            B("Browse").Click+=(s,e)=>Pick(true);
            UI<Border>("PathBox").MouseLeftButtonUp+=(s,e)=>Pick(true);
            B("Open").Click+=(s,e)=>OpenFolder(dest,false);
            B("Help").Click+=(s,e)=>Dialog("使用说明","",""+Usage,null,0);
            B("Details").Click+=(s,e)=>Dialog("转存结果","可选中并复制下方的记录。",details,null,0);
            B("Go").Click+=(s,e)=>StartOrStop();
            Check("PreviewToggle").Click+=(s,e)=>{
                StopHover();
                foreach(var v in library)v.ShowThumb=Check("PreviewToggle").IsChecked==true;
                BindResults(true);
            };
            RoutedEventHandler pickAll=(s,e)=>{
                bool set=((CheckBox)s).IsChecked==true;
                bulk=true;foreach(var v in shown.Where(x=>x.Available))v.Chosen=set;bulk=false;
                Check("Remove").IsChecked=false;Stats();
            };
            Check("All").Click+=pickAll;Check("PickCards").Click+=pickAll;
            Check("Remove").Click+=(s,e)=>Stats();
            list.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var button=e.OriginalSource as Button;
                if(button==null)return;
                var v=button.DataContext as Entry;
                if(v==null)return;
                if((string)button.Tag=="Locate")OpenFolder(v.Output??v.PathName,true);
                else if((string)button.Tag=="Cover" && v.ShowThumb)Zoom(v);
            }));
            query.TextChanged+=(s,e)=>{if(!bulk)Filter();};
            win.PreviewDragOver+=(s,e)=>{ e.Effects=(!busy && e.Data.GetDataPresent(DataFormats.FileDrop))?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
            win.Drop+=(s,e)=>{if(!busy && e.Data.GetDataPresent(DataFormats.FileDrop)){Import((string[])e.Data.GetData(DataFormats.FileDrop));e.Handled=true;}};
            win.Closing+=(s,e)=>{if(busy){e.Cancel=true;if(!stop.IsCancellationRequested && MessageBox.Show(win,"停止后会保留已完成的项目，已经发出的退订请求无法撤回。确定停止？","任务正在进行",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)RequestStop();}};
            win.KeyDown+=(s,e)=>{if(!busy && e.Key==Key.F5 && workshop)ScanAsync();if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){query.Focus();query.SelectAll();}};
            Switch(true);
        }

        void Warn(string msg){MessageBox.Show(win,msg,"wallpaper视频转存工具",MessageBoxButton.OK,MessageBoxImage.Information);}
        void Picked(object sender,PropertyChangedEventArgs e){
            if(!bulk && !busy && e.PropertyName=="Chosen"){Check("Remove").IsChecked=false;Stats();}
        }
        void Switch(bool wall){
            workshop=wall;bulk=true;query.Clear();bulk=false;
            Check("Remove").IsChecked=false;
            B("Wall").Background=wall?Paint("#E0F4EF"):Brushes.Transparent;
            B("Normal").Background=!wall?Paint("#E0F4EF"):Brushes.Transparent;
            B("Wall").Foreground=Paint(wall?"#00665F":"#5A7182"); B("Normal").Foreground=Paint(!wall?"#00665F":"#5A7182");
            B("Wall").BorderBrush=B("Normal").BorderBrush=Brushes.Transparent;
            Show("Whole",wall);Show("SourceLine",wall);Show("Reload",wall);Show("PreviewToggle",wall);Show("AddFiles",!wall);Show("AddFolder",!wall);Show("ClearLocal",!wall);
            Text("Placeholder").Text=wall?"搜索标题或创意工坊 ID":"搜索文件名";
            Text("RemoveLabel").Text=wall?"转存后取消原壁纸订阅":"转存后将原视频移至回收站";
            Filter();
        }
        void Sort(int index){desc=(order==index)?!desc:(index!=1);order=index;Filter();}
        void Filter(){
            string term=query.Text.Trim();
            Show("Placeholder",query.Text.Length==0);Show("ClearQuery",query.Text.Length>0);
            var results=Current.Where(v=>term.Length==0 || v.Title.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 ||
                (v.Id!=0 && v.Id.ToString().Contains(term)) || Path.GetFileName(v.PathName).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0);
            if(order==1)results=desc?results.OrderByDescending(v=>v.Title):results.OrderBy(v=>v.Title);
            else if(order==2)results=desc?results.OrderByDescending(v=>v.Bytes):results.OrderBy(v=>v.Bytes);
            else results=desc?results.OrderByDescending(v=>v.Date):results.OrderBy(v=>v.Date);
            shown=results.ToList();
            var set=new HashSet<Entry>(shown);
            bulk=true;foreach(var v in Current.Where(v=>v.Chosen&&!set.Contains(v)))v.Chosen=false;bulk=false;
            Check("Remove").IsChecked=false;
            string[] keys={"ByDate","ByTitle","BySize"},labels={"修改时间","名称","大小"};
            for(int i=0;i<keys.Length;i++){
                B(keys[i]).Content=labels[i]+(order==i?(desc?" ↓":" ↑"):"");
                B(keys[i]).Foreground=Paint(order==i?"#006D66":"#597083");
            }
            string[] cards={"CardDate","CardTitle","CardSize"};
            for(int i=0;i<keys.Length;i++){B(cards[i]).Content=B(keys[i]).Content;B(cards[i]).Foreground=B(keys[i]).Foreground;}
            BindResults(false);
            Show("Blank",shown.Count==0);
            Text("EmptyTitle").Text=term.Length>0?"没有找到匹配的视频":workshop?(loading?"正在读取壁纸库…":"未找到可转存的壁纸"):"拖入视频或文件夹";
            Text("EmptyHint").Text=term.Length>0?"试试更短的关键词":workshop?(loading?"正在核对 Steam 库及项目文件":SteamSession.Library==null?"请点击“手动选择”，指定 Steam 库或 431960 文件夹。":"可切换目录，或等待 Steam 下载完成后刷新。"):"也可以点击上方的“添加视频”或“添加文件夹”";
            B("Wall").Content="壁纸库  "+library.Count;
            B("Normal").Content="本地视频"+(local.Count==0?"":"  "+local.Count);
            Text("Intro").Text=workshop?(loading?"正在扫描创意工坊…":"Wallpaper Engine   ·   "+library.Count+" 个视频   ·   "+other+" 个非视频项目已略过"+(failed>0?"   ·   "+failed+" 项读取失败":"")):
                "本地视频   ·   支持批量拖入，文件夹仅读取第一层";
            if(workshop && Check("Whole").IsChecked==true)Text("Intro").Text=loading?"正在扫描完整壁纸…":"完整壁纸 · "+library.Count+" 项 · 跳过 "+failed+" 项";Text("Intro").ToolTip=workshop?SteamSession.Library:"可将多个视频直接拖到程序窗口";
            Stats();
        }
        long Free(){
            try {return String.IsNullOrEmpty(dest)?-1:new DriveInfo(Path.GetPathRoot(dest)).AvailableFreeSpace;}catch{return -1;}
        }
        void Stats() {
            if(busy)return;
            int n=shown.Count(v=>v.Chosen),count=shown.Count(v=>v.Available);
            long bytes=shown.Where(v=>v.Chosen).Sum(v=>v.Bytes),free=Free();
            Check("All").IsEnabled=count>0;
            Check("All").IsChecked=n==0?(bool?)false:n==count?(bool?)true:null;
            Check("PickCards").IsEnabled=Check("All").IsEnabled;
            Check("PickCards").IsChecked=Check("All").IsChecked;
            Text("Selected").Text="已选 "+n+" / "+shown.Count+" 项     ·     "+Entry.Pretty(bytes);
            Text("Capacity").Text=free<0?(dest==""?"请先选择转存位置":"可用空间未知"):(free<bytes?"所选文件总量超过可用空间   ·   ":"")+Path.GetPathRoot(dest).TrimEnd('\\')+"   可用 "+Entry.Pretty(free);
            Text("Capacity").Foreground=Paint(free>=0&&bytes>free?"#B84725":"#597083");
            bool whole=workshop && Check("Whole").IsChecked==true; Show("Remove",!whole);Check("Remove").IsEnabled=n>0 && !whole;
            bool remove=Check("Remove").IsChecked==true;
            Text("Hint").Text=remove?(workshop?"将逐项校验并通过 Steam 退订，操作前会再次确认。":"仅在校验一致且可安全回收时移除原视频。"):
               (workshop?"默认保留原壁纸。视频按“标题 [作品 ID]”命名，同名文件不会被覆盖。":"默认保留原文件。已存在的相同副本会复用，其他重名文件自动编号。");
            Text("Hint").Foreground=Paint(remove?"#A74720":"#597083");
            B("Go").IsEnabled=n>0 && !(workshop&&loading);
            if(whole){Text("Hint").Text="每张壁纸单独保存为 ZIP，含项目配置和资源，保留原订阅。"; B("Go").Content="转存壁纸 ("+n+")";return;} B("Go").Content=(remove?(workshop?"转存并退订":"转存并回收"):"开始转存")+(n>0?"  ("+n+")":"");
        }
    }
}
