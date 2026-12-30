using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WallVault {
    internal partial class MainUI {
        void Zoom(Entry initial){
            int index=shown.IndexOf(initial);
            if(index<0 || !workshop || !initial.ShowThumb)return;
            StopHover();
            var dialog=new Window {Owner=win,Title="壁纸封面",Width=Math.Min(700,SystemParameters.WorkArea.Width-36),
                Height=Math.Min(816,SystemParameters.WorkArea.Height-44),MinWidth=440,MinHeight=400,ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Brushes.White,
                Resources=win.Resources,FontFamily=win.FontFamily,FontSize=13,Foreground=win.Foreground,UseLayoutRounding=true};
            var panel=new DockPanel();
            var footer=new DockPanel{Margin=new Thickness(16,12,16,14)};
            var close=new Button{Content="关闭",IsCancel=true,MinWidth=67,IsDefault=false,Margin=new Thickness(10,0,0,0)};
            var previous=new Button{Content="上一张",ToolTip="←",Margin=new Thickness(0,0,7,0),IsEnabled=shown.Count>1};
            var next=new Button{Content="下一张",ToolTip="→",IsEnabled=shown.Count>1};
            var pick=new CheckBox{Style=(Style)win.Resources["Check"],Padding=new Thickness(5,6,9,6),Content=new TextBlock{Text="选中此视频",Margin=new Thickness(8,0,0,0)},VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(close,Dock.Right);footer.Children.Add(close);
            DockPanel.SetDock(pick,Dock.Right);footer.Children.Add(pick);
            footer.Children.Add(previous);footer.Children.Add(next);
            var position=new TextBlock{Foreground=Paint("#597083"),Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            footer.Children.Add(position);
            var heading=new StackPanel{Margin=new Thickness(17,13,16,13)};
            var name=new TextBlock{FontSize=16,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
            var desc=new TextBlock{FontSize=12,Foreground=Paint("#587185"),Margin=new Thickness(0,5,0,0),TextTrimming=TextTrimming.CharacterEllipsis};
            heading.Children.Add(name);heading.Children.Add(desc);
            DockPanel.SetDock(heading,Dock.Top);panel.Children.Add(heading);
            DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);
            var canvas=new Grid{ClipToBounds=true,Background=Paint("#15212C")};
            var still=new Image{Stretch=Stretch.Uniform};
            RenderOptions.SetBitmapScalingMode(still,BitmapScalingMode.HighQuality);
            var gif=new Image{Stretch=Stretch.Uniform};
            var hint=new TextBlock{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.White};
            canvas.Children.Add(hint);canvas.Children.Add(still);canvas.Children.Add(gif);
            panel.Children.Add(canvas);dialog.Content=panel;
            int request=0;
            GifPlayer play=null;
            Action display=async delegate{
                int generation=++request;
                if(play!=null){play.Dispose();play=null;}
                Entry entry=shown[index];
                gif.Source=null;
                still.Source=entry.Thumbnail;
                hint.Text=still.Source==null?"读取封面中…":"";
                position.Text=(index+1)+" / "+shown.Count;
                name.Text=entry.Title;name.ToolTip=entry.Title;
                desc.Text="ID  "+entry.Id+"    ·    "+entry.Ext+"    ·    "+entry.Size+"    ·    "+entry.Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                pick.IsEnabled=entry.Available;
                pick.SetBinding(CheckBox.IsCheckedProperty,new Binding("Chosen"){Source=entry,Mode=BindingMode.TwoWay});
                BitmapSource full=await Covers.Read(entry.Preview,1600);
                if(generation!=request)return;
                still.Source=full??entry.Thumbnail;
                hint.Text=still.Source==null?"此项目未提供可用的原封面":"";
                if(entry.HasGif && still.Source!=null)play=GifPlayer.Start(gif,entry.Preview);
            };
            Action<int> move=amount=>{index=(index+amount+shown.Count)%shown.Count;display();};
            previous.Click+=(s,e)=>move(-1);
            next.Click+=(s,e)=>move(1);
            dialog.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Right || e.Key==Key.Left){move(e.Key==Key.Left?-1:1);e.Handled=true;}
                if(e.Key==Key.Escape){dialog.Close();e.Handled=true;}
            };
            dialog.Loaded+=(s,e)=>display();
            dialog.Closed+=(s,e)=>{request++;if(play!=null)play.Dispose();};
            dialog.ShowDialog();
        }
    }
}
