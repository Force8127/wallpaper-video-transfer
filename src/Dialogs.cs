using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace WallVault {
    internal partial class MainUI {
        const string Usage=@"壁纸库
启动时自动检测电脑上的 Steam 库，查找各库 steamapps\workshop\content\431960 下的视频壁纸。若有多个目录，可在上方下拉框切换。也可点“手动选择”，指定 Steam 库、Wallpaper Engine 安装目录或 431960 文件夹。“重新检测”会按当前 Steam 配置重新查找。切换目录或刷新时会清空壁纸勾选。

封面预览
默认显示项目 project.json 中 preview 指向的原封面。悬停播放 GIF，点击封面可放大，按左右键切换，按 Esc 返回。点击标题旁的复选框选中壁纸。可切换列表视图，或取消勾选“显示封面”隐藏图片。封面缺失时会显示提示。视频模式略过场景项目。勾选“转存完整壁纸”即可备份场景等项目，逐项保存为 ZIP，不会退订。

本地视频
可选择多个文件，也可把视频或文件夹拖进窗口。文件夹只读取第一层。清空列表不会删除文件。添加普通视频时会跳过 Steam 创意工坊文件。

转存到指定位置
勾选视频，选择目标文件夹，点击“开始转存”。下次启动会记住上次选择的路径。只处理当前列表中勾选的项目。搜索时会清除不在结果中的勾选。进度包含复制与逐字节复核，完成前请勿拔出磁盘。
原始编码、扩展名和画质不变。壁纸按“标题 [作品 ID]”命名。同名且内容一致的副本可以直接复用，其他同名视频会自动编号，无需覆盖已有文件。

可选移除原件
默认保留所有来源。勾选移除并确认清单后，才会逐项复制、验证和移除。壁纸通过本机 Steam 帐号取消对应作品的订阅，Steam 可能等到关闭壁纸浏览窗口才清理项目。转存的只是视频，不含项目设置。下架或私密作品可能无法重新订阅。
如项目目录还包含额外文件，程序会阻止退订，仍可单独转存视频。本地视频只尝试放入 Windows 回收站，限本机固定磁盘。不支持回收时会保留原件。遇到错误可点“查看结果”核对每项的状态。按停止后，已完成的项目和已经提交的退订不会回滚。

无法退订时
确认 Steam 已联网并登录。若出现限流，请暂缓重试，稍后正常退出并重新打开 Steam 和壁纸浏览窗口。若 Steam 接口版本已变，可在 Wallpaper Engine 的“已安装”中右键对应项目取消订阅。请勿手动删除创意工坊编号目录。";
        bool Dialog(string title,string subtitle,string body,string confirm,int count){
            var dialog=new Window {Owner=win,Title=title,Width=610,Height=510,MinWidth=480,MinHeight=365,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,FontFamily=win.FontFamily,
                FontSize=13,Background=Brushes.White,Foreground=win.Foreground,UseLayoutRounding=true};
            dialog.Resources=win.Resources;
            var panel=new DockPanel{Margin=new Thickness(22,18,22,18)};
            dialog.Content=panel;
            Action<UIElement,Dock> add=delegate(UIElement e,Dock d){DockPanel.SetDock(e,d);panel.Children.Add(e);};
            add(new TextBlock{Text=title,FontSize=20,FontWeight=FontWeights.Bold,Margin=new Thickness(0,0,0,10)},Dock.Top);
            if(!String.IsNullOrEmpty(subtitle))add(new TextBlock{Text=subtitle,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,13),LineHeight=22,
                Foreground=confirm!=null?Paint("#A34520"):Paint("#456277")},Dock.Top);
            var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,15,0,0)};
            var close=new Button{Content=confirm==null?"  知道了  ":"  取消  ",IsCancel=true,IsDefault=confirm==null};
            close.Click+=(s,e)=>dialog.DialogResult=false;
            row.Children.Add(close);
            if(confirm!=null) {
                var accept=new Button{Content=confirm,Background=Paint("#AD4525"),Foreground=Brushes.White,BorderBrush=Paint("#AD4525"),Margin=new Thickness(9,0,0,0)};
                accept.Click+=(s,e)=>dialog.DialogResult=true;
                row.Children.Add(accept);
                if(count>=10) {
                    var number=new TextBox{Width=68,Height=32,VerticalContentAlignment=VerticalAlignment.Center,MaxLength=7,Margin=new Thickness(7,0,18,0),Padding=new Thickness(4)};
                    var prompt=new TextBlock{Text="输入数量 "+count+" 确认",VerticalAlignment=VerticalAlignment.Center};
                    row.Children.Insert(0,number);row.Children.Insert(0,prompt);
                    accept.IsEnabled=false;number.TextChanged+=(s,e)=>accept.IsEnabled=number.Text==count.ToString();
                }
            }
            add(row,Dock.Bottom);
            var text=new TextBox{Text=body,IsReadOnly=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,TextWrapping=TextWrapping.Wrap,
             Padding=new Thickness(12),Background=Paint("#F6F8FA"),BorderBrush=Paint("#DBE4EA"),Foreground=Paint("#263D50"),IsReadOnlyCaretVisible=true};
            TextBlock.SetLineHeight(text,22);
            panel.Children.Add(text);
            return dialog.ShowDialog()==true;
        }
        bool Confirm(Entry[] selected,bool workshop) {
            var labels=String.Join("\r\n\r\n",selected.Select((v,i)=>(i+1)+"  "+v.Title+"\r\n     "+(workshop?"ID  "+v.Id:v.PathName)+"    ·    "+v.Size));
            return Dialog(workshop?"转存后取消这 "+selected.Length+" 项订阅？":"转存后将这 "+selected.Length+" 个原文件放入回收站？",
              workshop?"仅在视频副本校验通过后，用当前 Steam 帐号逐项退订。Steam 将移除整个原壁纸项目。副本只含视频，私密或已下架的项目可能无法重新订阅。":
              "视频副本校验通过后，原视频将逐项移入 Windows 回收站。无法安全回收时会保留原件。",
              "转存到  "+dest+"\r\n\r\n"+labels,workshop?"确认转存并退订":"确认转存并回收",selected.Length);
        }
    }
}

