using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace WallVault {
    internal partial class MainUI {
        DataTemplate rows,tiles;
        bool gallery=true;
        bool Gallery {get{return gallery && workshop && Check("PreviewToggle").IsChecked==true;}}
        int Columns {get{return Math.Max(2,Math.Min(16,(int)((list.ActualWidth-32)/166)));}}
        List<string> roots=new List<string>();
        string preferred;
        GifPlayer hover;
        Button hovered;
        Entry active;
        int previousColumns;
        ComboBox sourceBox;

        void SetupBrowser(){
            rows=list.ItemTemplate;tiles=(DataTemplate)win.FindResource("CardRow");
            sourceBox=UI<ComboBox>("Sources");
            B("SwitchView").Click+=(s,e)=>{gallery=!gallery;BindResults(true);};
            B("Detect").Click+=(s,e)=>ScanAsync(true);
            B("ChooseSource").Click+=(s,e)=>{
                if(loading || busy)return;
                try{
                    string folder=FolderPicker.Pick(new WindowInteropHelper(win).Handle,SteamSession.Library,"选择 Steam 库、Wallpaper Engine 安装目录或 431960 壁纸目录");
                    if(!String.IsNullOrEmpty(folder))ScanAsync(false,folder);
                }catch(Exception ex){Warn(ex.Message);}
            };
            sourceBox.SelectionChanged+=(s,e)=>{
                string chosen=sourceBox.SelectedItem as string;
                if(!loading && !busy && chosen!=null && !String.Equals(chosen,SteamSession.Library,StringComparison.OrdinalIgnoreCase))
                    ScanAsync(false,chosen);
            };
            list.SizeChanged+=(s,e)=>{
                if(Gallery && e.WidthChanged && Columns!=previousColumns)BindResults(true);
            };
            list.PreviewMouseMove+=(s,e)=>{
                if(busy || !workshop || Check("PreviewToggle").IsChecked!=true){StopHover();return;}
                var el=e.OriginalSource as DependencyObject;
                while(el!=null && el!=list && !(el is Button)){
                    if(!(el is Visual)){el=null;break;}
                    el=VisualTreeHelper.GetParent(el);
                }
                var b=el as Button;var item=b==null?null:b.DataContext as Entry;
                if(hovered==b && item==active)return;
                StopHover();
                if(b==null || (string)b.Tag!="Cover" || item==null || !item.HasGif)return;
                var layer=b.Template.FindName("Motion",b) as Image;
                if(layer==null)return;
                hovered=b;active=item;hover=GifPlayer.Start(layer,item.Preview);
            };
            list.MouseLeave+=(s,e)=>StopHover();
            list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((s,e)=>{
                if(e.VerticalChange!=0 || e.HorizontalChange!=0)StopHover();
            }));
            win.Deactivated+=(s,e)=>StopHover();
            win.Closed+=(s,e)=>StopHover();
        }
        void StopHover(){
            if(hover!=null){hover.Dispose();hover=null;}
            hovered=null;active=null;
        }
        void BindResults(bool keepPosition){
            StopHover();
            bool cards=Gallery;
            Entry anchor=null;
            if(keepPosition){
                for(int i=0;i<list.Items.Count;i++){
                    var row=list.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                    if(row==null || !row.IsVisible || !row.IsArrangeValid || !row.IsDescendantOf(list))continue;
                    var pt=row.TranslatePoint(new Point(),list);
                    if(pt.Y+row.ActualHeight<=1 || pt.Y>list.ActualHeight)continue;
                    var batch=row.DataContext as List<Entry>;
                    anchor=batch==null?row.DataContext as Entry:batch.FirstOrDefault();
                    if(anchor!=null)break;
                }
            }
            previousColumns=Columns;
            Show("SwitchView",workshop && Check("PreviewToggle").IsChecked==true);
            B("SwitchView").Content=cards?"列表视图":"封面视图";
            Show("ListHead",!cards);Show("GalleryHead",cards);
            list.ItemsSource=null;
            list.ItemTemplate=cards?tiles:rows;
            int k=anchor==null?0:Math.Max(0,shown.IndexOf(anchor));
            if(cards){
                int width=previousColumns;
                list.Tag=width;
                var batches=new List<List<Entry>>();
                for(int j=0;j<shown.Count;j+=width)batches.Add(shown.GetRange(j,Math.Min(width,shown.Count-j)));
                list.ItemsSource=batches;
                if(batches.Count>0)list.ScrollIntoView(batches[k/width]);
            }else{
                list.ItemsSource=shown;
                if(shown.Count>0)list.ScrollIntoView(shown[k]);
            }
        }
        async void ScanAsync(bool reset=false,string manual=null){
            if(busy || loading)return;
            bool whole=Check("Whole").IsChecked==true;Check("Whole").IsEnabled=false;loading=true;StopHover();B("Reload").IsEnabled=false;
            UI<Grid>("SourceLine").IsEnabled=false;Check("Remove").IsChecked=false;
            var old=SteamSession.Library;
            string request=reset?null:manual??preferred;
            if(workshop)Filter();
            try{
                var options=await Task.Run(()=>SteamLocator.FindLibraries());
                string path=null;
                if(!String.IsNullOrEmpty(request)){
                    path=await Task.Run(()=>SteamLocator.ResolveSelection(request));
                    if(path==null && manual!=null){
                        Warn("此位置没有找到 Wallpaper Engine 创意工坊目录。请选择 Steam 库或已下载壁纸的 431960 文件夹。");
                        sourceBox.SelectedItem=old;return;
                    }
                }
                preferred=path;
                if(path!=null && !options.Contains(path,StringComparer.OrdinalIgnoreCase))options.Insert(0,path);
                if(path==null)path=options.FirstOrDefault();
                int skipped=0,unreadable=0;
                var result=await Task.Run(()=>Library.Scan(path,out skipped,out unreadable,whole));
                foreach(var v in result){v.PropertyChanged+=Picked;v.ShowThumb=Check("PreviewToggle").IsChecked==true;}
                roots=options;SteamSession.Library=path;library=result;
                other=skipped;failed=unreadable;
                sourceBox.ItemsSource=roots;
                sourceBox.SelectedIndex=roots.FindIndex(x=>String.Equals(x,path,StringComparison.OrdinalIgnoreCase));
                Show("Sources",roots.Count>1); Show("SourcePath",roots.Count<2);
                Text("SourcePath").Text=path??"未检测到壁纸目录，可手动指定";
                Text("SourcePath").ToolTip=path;
                Text("DetectState").Text=path==null?"未找到":preferred!=null?"已选择":roots.Count>1?"检测到 "+roots.Count+" 个目录":"自动识别";
                if(!String.Equals(path,old,StringComparison.OrdinalIgnoreCase) && workshop)query.Clear();
            }catch(Exception e){
                preferred=old;sourceBox.SelectedItem=old;
                Text("SourcePath").Text=old??"检测失败，可手动选择壁纸目录";
                Warn("壁纸库未能更新，请检查目录后重试。\n"+e.Message);
            }finally{
                Check("Whole").IsEnabled=true;loading=false;B("Reload").IsEnabled=true;UI<Grid>("SourceLine").IsEnabled=true;
                if(workshop)Filter();else B("Wall").Content="壁纸库  "+library.Count;
            }
        }
    }
}
