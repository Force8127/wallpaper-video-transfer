using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace WallVault {
    internal partial class MainUI {
        sealed class Totals {
            public int Copied,Reused,Removed,Errors,Processed;
            public string Failure;
            public bool Cancelled;
            public StringBuilder Log=new StringBuilder();
        }
        void RequestStop(){
            if(stop==null)return;
            stop.Cancel();B("Go").IsEnabled=false;B("Go").Content="停止中…";
            Text("Summary").Text="正在停止，等待当前文件关闭或已提交的请求返回。";
        }
        void SetBusy(bool state){
            busy=state;
            UI<Grid>("Browser").IsEnabled=UI<StackPanel>("Options").IsEnabled=UI<Grid>("PickRow").IsEnabled=!state;
            Check("Whole").IsEnabled=!state && !loading;Check("PreviewToggle").IsEnabled=!state;
            B("Details").IsEnabled=!state;
            Show("Report",true);Show("Details",!state);
            if(state){B("Go").Content="停止转存";B("Go").IsEnabled=true;UI<ProgressBar>("Progress").Value=0;Text("Summary").Text="准备转存…";}
            else{Check("Remove").IsChecked=false;Stats();}
        }
        async void StartOrStop(){
            if(busy){RequestStop();return;}
            Entry[] chosen=shown.Where(v=>v.Chosen && v.Available).ToArray();
            if(chosen.Any(v=>v.Whole!=(workshop && Check("Whole").IsChecked==true))){Warn("请刷新壁纸库后重试。");return;} if(chosen.Length==0 || (workshop && loading))return;
            if((dest=="" || !Directory.Exists(dest)) && !Pick(true))return;
            long bytes=chosen.Sum(v=>v.Bytes),space=Free();
            bool remove=Check("Remove").IsChecked==true;
            bool wall=workshop;
            if(space>=0 && bytes>space &&
               MessageBox.Show(win,"已选视频共 "+Entry.Pretty(bytes)+"，目标盘可用 "+Entry.Pretty(space)+"。\n如果没有足够的已有副本可复用，任务将中途停止。已完成的项目不会回滚。\n是否继续？",
                   "目标盘可能放不下全部视频",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            uint account=0;
            if(remove && wall){
                account=SteamSession.Account;
                if(account==0){Warn("请先登录 Steam，或取消勾选退订选项并只复制视频。");return;}
            }
            if(remove && !Confirm(chosen,wall))return;
            stop=new CancellationTokenSource();
            SetBusy(true);
            var outcome=new Totals();
            outcome.Log.AppendLine("转存到  "+dest).AppendLine();
            try{
                await Task.Run(()=>Run(chosen,wall,remove,account,bytes,outcome,stop.Token));
            }catch(OperationCanceledException){outcome.Cancelled=true;}
             catch(Exception e){outcome.Failure=e.GetBaseException().Message;outcome.Log.AppendLine("任务中止  "+outcome.Failure);}
            finally{
                stop.Dispose();stop=null;
                bool partial=outcome.Processed!=chosen.Length || outcome.Failure!=null;
                string summary=(outcome.Cancelled?"已停止":partial?"任务中止":"已完成")+"   ·   新转存 "+outcome.Copied+"   ·   复用 "+outcome.Reused+
                   (remove?(wall?"   ·   已退订 ":"   ·   已回收 ")+outcome.Removed:"")+(outcome.Errors>0?"   ·   需核对 "+outcome.Errors:"")+
                   (outcome.Processed<chosen.Length?"   ·   未完成 "+(chosen.Length-outcome.Processed):"");
                if(!partial) UI<ProgressBar>("Progress").Value=1000;
                Text("Summary").Text=summary;Text("Summary").ToolTip=summary;
                if(remove&&wall)outcome.Log.AppendLine("已确认退订的项目由 Steam 清理，必要时请关闭壁纸浏览窗口。");
                details=summary+"\r\n"+outcome.Log.ToString();
                SetBusy(false);
                if(outcome.Failure!=null || outcome.Errors>0)
                    Dialog("有项目需要核对","已保留成功转存的副本。请按下方记录核对各项状态。",details,null,0);
            }
        }

        void Run(Entry[] chosen,bool wall,bool remove,uint account,long total,Totals result,CancellationToken token) {
            long finished=0;
            SteamSession steam=null;
            try {
                if(remove && wall) steam=new SteamSession(account);
                for(int index=0;index<chosen.Length;index++) {
                    token.ThrowIfCancellationRequested();
                    Entry item=chosen[index];
                    bool saved=false,sent=false;
                    string output=null;
                    result.Log.AppendLine((index+1)+"  "+item.Title+(wall?"  ["+item.Id+"]":"")).AppendLine("    原件    "+item.PathName);
                    string prefix=(index+1)+" / "+chosen.Length;
                    Action<string,double> update=delegate(string phase,double rate){
                        double ratio=(finished+rate*item.Bytes)/Math.Max(1d,total);
                        win.Dispatcher.Invoke(new Action(()=>{
                            if(!token.IsCancellationRequested){
                                item.State=phase;
                                UI<ProgressBar>("Progress").Value=Math.Min(999,ratio*1000);
                                Text("Summary").Text=prefix+"    ·    "+(ratio*100).ToString("0.0")+"%    ·    "+phase+"    "+item.Title;
                            }
                        }));
                    };
                    try {
                        if(item.Whole){if(remove)throw new IOException("备份不允许移除来源");output=Backup.Save(item,dest,token,(p,m)=>update(p<m/2?"正在打包":"正在校验",(double)p/m));saved=true;result.Copied++;result.Log.AppendLine("    已转存    "+output);win.Dispatcher.Invoke(new Action(()=>{item.Output=output;item.Info=output;item.State="已转存";item.Chosen=false;}));result.Processed++;finished+=item.Bytes;continue;} item.Validate(remove);
                        if(steam!=null)steam.CheckItem(item.Id,item.PathName);
                        bool reuse;
                        output=Transfer.CopyVerified(item.PathName,dest,item.Stem,token,(p,m)=>update(p<m/2?"正在复制":"正在校验",(remove?0.66:1.0)*p/m),out reuse);
                        saved=true;
                        if(reuse)result.Reused++;else result.Copied++;
                        result.Log.AppendLine((reuse?"    已有副本    ":"    已转存    ")+output);
                        win.Dispatcher.Invoke(new Action(()=>{item.Output=output;item.Info=output;}));
                        string final=reuse?"已有副本":"已转存";
                        if(remove) {
                            token.ThrowIfCancellationRequested();
                            item.Validate(true);
                            Action<long,long> verify=(p,m)=>update("正在复核",0.66+0.33*p/m);
                            if(wall) {
                                using(Transfer.LockVerified(item.PathName,output,token,verify)){
                                    item.Validate(true);
                                    update("等待 Steam",0.99);
                                    token.ThrowIfCancellationRequested();
                                    sent=true;
                                    steam.UnsubscribeVerified(item.Id,item.PathName,token);
                                    final="已退订";
                                }
                            }else{
                                Transfer.RecycleVerified(item.PathName,output,token,verify);
                                final="已移至回收站";
                            }
                            result.Removed++;result.Log.AppendLine("    "+final);
                        }
                        win.Dispatcher.Invoke(new Action(()=>{item.State=final;item.Chosen=false;if(remove)item.Done();}));
                    } catch(OperationCanceledException){
                        string note=saved?"转存完成，已停止后续操作。":"已停止，原文件保留。";
                        result.Log.AppendLine("    "+note);
                        win.Dispatcher.Invoke(new Action(()=>{item.State=saved?"已转存":"已停止";item.Info=note;}));
                        throw;
                    } catch(Exception e) {
                        string note=e.Message;
                        if(sent)note+=" 请核对 Steam 的订阅列表，切勿重复提交。";
                        result.Errors++;
                        result.Log.AppendLine("    "+(saved?"副本已保留。":"未完成复制。")+note);
                        win.Dispatcher.Invoke(new Action(()=>{item.State=saved?"请核对":"未转存";item.Info=note;if(sent)item.Chosen=false;}));
                        if(remove || note.Contains("空间不足") || !Directory.Exists(dest)){
                            result.Failure=note;result.Processed++;result.Log.AppendLine("后续项目已停止。");break;
                        }
                    }
                    result.Processed++;finished+=item.Bytes;result.Log.AppendLine();
                }
            }finally{if(steam!=null)steam.Dispose();}
        }
    }
}
