using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace WallVault {
    // All calls run on the transfer worker. The UI never exposes a command line for removal.
    internal sealed class SteamSession : IDisposable {
        internal static string Library { get; set; }
        readonly string libraryAtStart;
        // Valve-signed x64 Steam Client API 08.97.99.70. Check the ABI before adding any other build.
        const string KnownDll = "1ADD7F151FA644870A735AE86E68D1F019F296130D8E7C0A7ED3ECC7482DCCBC";
        const uint SearchSystem32 = 0x800;
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        static extern IntPtr LoadLibraryExW(string path, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint max);
        [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Ansi, SetLastError=true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll", ExactSpelling=true)]
        static extern bool FreeLibrary(IntPtr module);

        const CallingConvention C = CallingConvention.Cdecl;
        [UnmanagedFunctionPointer(C)] delegate int Init([Out]byte[] msg);
        [UnmanagedFunctionPointer(C)] delegate void Shutdown();
        [UnmanagedFunctionPointer(C)] delegate IntPtr Accessor();
        [UnmanagedFunctionPointer(C)] delegate byte LoggedOn(IntPtr user);
        [UnmanagedFunctionPointer(C)] delegate ulong SteamId(IntPtr user);
        [UnmanagedFunctionPointer(C)] delegate uint AppId(IntPtr utils);
        [UnmanagedFunctionPointer(C)] delegate uint ItemState(IntPtr ugc, ulong id);
        [UnmanagedFunctionPointer(C)] delegate byte InstallInfo(IntPtr ugc, ulong id, out ulong size, [Out]byte[] location, uint cap, out uint timestamp);
        [UnmanagedFunctionPointer(C)] delegate ulong Unsubscribe(IntPtr ugc, ulong id);
        [UnmanagedFunctionPointer(C)] delegate byte CallCompleted(IntPtr utils, ulong h, out byte failed);
        [StructLayout(LayoutKind.Sequential, Pack=8)] struct Reply { internal int Result; internal ulong File; }
        [UnmanagedFunctionPointer(C)] delegate byte CallResult(IntPtr utils, ulong h, out Reply reply, int length, int callback, out byte failed);

        Init init;
        Shutdown shutdown;
        Accessor getUgc, getUtils, getUser;
        LoggedOn loggedOn;
        SteamId getSteamId;
        AppId getAppId;
        ItemState itemState;
        InstallInfo installInfo;
        Unsubscribe unsubscribe;
        CallCompleted completed;
        CallResult result;

        static T Bind<T>(IntPtr handle, string name) where T:class {
            IntPtr address=GetProcAddress(handle,name);
            if(address==IntPtr.Zero) throw new IOException("Steam 接口缺少所需功能，请改用客户端退订。");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
        }

        void ResolveFunctions(IntPtr h) {
            init=Bind<Init>(h,"SteamAPI_InitFlat");
            shutdown=Bind<Shutdown>(h,"SteamAPI_Shutdown");
            getUgc=Bind<Accessor>(h,"SteamAPI_SteamUGC_v020");
            getUtils=Bind<Accessor>(h,"SteamAPI_SteamUtils_v010");
            getUser=Bind<Accessor>(h,"SteamAPI_SteamUser_v023");
            loggedOn=Bind<LoggedOn>(h,"SteamAPI_ISteamUser_BLoggedOn");
            getSteamId=Bind<SteamId>(h,"SteamAPI_ISteamUser_GetSteamID");
            getAppId=Bind<AppId>(h,"SteamAPI_ISteamUtils_GetAppID");
            itemState=Bind<ItemState>(h,"SteamAPI_ISteamUGC_GetItemState");
            installInfo=Bind<InstallInfo>(h,"SteamAPI_ISteamUGC_GetItemInstallInfo");
            unsubscribe=Bind<Unsubscribe>(h,"SteamAPI_ISteamUGC_UnsubscribeItem");
            completed=Bind<CallCompleted>(h,"SteamAPI_ISteamUtils_IsAPICallCompleted");
            result=Bind<CallResult>(h,"SteamAPI_ISteamUtils_GetAPICallResult");
        }

        static bool LocalAbsolute(string p) {
            return !String.IsNullOrWhiteSpace(p) && p.Length>=3 && Char.IsLetter(p[0]) &&
                p[1]==':' && (p[2]=='\\' || p[2]=='/') && p.IndexOf(':',2)<0;
        }

        // Never consult PATH, the working directory or a bare module name. Keep the approved
        // file read-locked across verification, loading and the complete session.
        void LoadApi() {
            if(!Environment.Is64BitProcess) throw new IOException("请使用 64 位版本，或在壁纸引擎中手动退订。");
            string error="无法找到壁纸引擎的 Steam 接口，请检查安装位置或手动退订。";
            List<string> paths=SteamLocator.FindApis();
            if(paths==null) throw new IOException(error);
            foreach(string raw in paths) {
                if(!LocalAbsolute(raw)) continue;
                FileStream candidate=null;
                IntPtr handle=IntPtr.Zero;
                try {
                    string path=Path.GetFullPath(raw);
                    if(!String.Equals(Path.GetFileName(path),"steam_api64.dll",StringComparison.OrdinalIgnoreCase)) continue;
                    DriveType drive=new DriveInfo(Path.GetPathRoot(path)).DriveType;
                    if(drive!=DriveType.Fixed && drive!=DriveType.Removable) continue;
                    if(!File.Exists(path)) continue;
                    for(string p=path;p!=null;p=Path.GetDirectoryName(p))
                        if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                            throw new IOException("Steam 接口路径包含链接，已停止加载。请改用客户端退订。");
                    candidate=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    using(var hash=SHA256.Create()) {
                        if(candidate.Length!=300392 || BitConverter.ToString(hash.ComputeHash(candidate)).Replace("-","")!=KnownDll)
                            throw new IOException("当前 Steam 接口版本尚未验证。可选择保留原壁纸进行转存，再到客户端退订。");
                    }
                    handle=LoadLibraryExW(path,IntPtr.Zero,SearchSystem32);
                    if(handle==IntPtr.Zero)
                        throw new IOException("无法加载 Steam 接口，Windows 错误码 "+Marshal.GetLastWin32Error()+"。请改用客户端退订。");
                    var actual=new StringBuilder(1024);
                    uint n=GetModuleFileNameW(handle,actual,(uint)actual.Capacity);
                    if(n==0 || n>=actual.Capacity || !String.Equals(path,actual.ToString(),StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Steam 接口实际加载路径与已验证路径不符，已停止操作。");
                    ResolveFunctions(handle);
                    apiFile=candidate;
                    module=handle;
                    candidate=null;
                    handle=IntPtr.Zero;
                    return;
                } catch(IOException ex) {error=ex.Message;}
                catch(UnauthorizedAccessException) {error="无法读取 Steam 接口文件，请检查访问权限或手动退订。";}
                catch(ArgumentException) {error="无法识别 Steam 接口路径或版本，请改用客户端退订。";}
                catch(NotSupportedException) {error="不支持当前 Steam 接口路径，请改用客户端退订。";}
                finally {
                    if(handle!=IntPtr.Zero) FreeLibrary(handle);
                    if(candidate!=null) candidate.Dispose();
                }
            }
            throw new IOException(error);
        }

        internal static uint Account {
            get {
                try {return unchecked((uint)(int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess","ActiveUser",0));}
                catch {return 0;}
            }
        }

        static int inUse;
        int disposed;
        bool initialized;
        IntPtr module;
        FileStream apiFile;
        IntPtr ugc,utils,user;
        readonly uint account;
        public SteamSession(uint expectedAccount) {
            account=expectedAccount;
            libraryAtStart=Library;
            if(account==0 || Account!=account) throw new IOException("请确认 Steam 已登录同一帐号。");
            if(Interlocked.CompareExchange(ref inUse,1,0)!=0) throw new IOException("已有 Steam 操作正在进行，请稍后重试。");
            try {
                LoadApi();
                string previous=Environment.GetEnvironmentVariable("SteamAppId");
                try {
                    Environment.SetEnvironmentVariable("SteamAppId","431960");
                    initialized=init(new byte[1024])==0;
                } finally { Environment.SetEnvironmentVariable("SteamAppId",previous); }
                if(!initialized) throw new IOException("无法连接 Steam，请确认客户端已在线。");
                ugc=getUgc(); utils=getUtils(); user=getUser();
                CheckLogin();
            } catch {Dispose(); throw;}
        }

        void CheckLogin() {
            if(!initialized || ugc==IntPtr.Zero || user==IntPtr.Zero || utils==IntPtr.Zero ||
                getAppId(utils)!=431960 || loggedOn(user)==0 ||
                Account!=account || unchecked((uint)getSteamId(user))!=account)
                throw new IOException("Steam 离线或帐号已切换，请检查后重新操作。");
        }
        internal uint State(ulong id) {
            CheckLogin();
            return itemState(ugc,id);
        }
        internal void CheckItem(ulong id,string source) {
            CheckLibrary();
            string dir=Path.Combine(Path.GetFullPath(libraryAtStart),id.ToString());
            if(id==0 || !String.Equals(Path.GetDirectoryName(Path.GetFullPath(source)),dir,StringComparison.OrdinalIgnoreCase))
                throw new IOException("来源与创意工坊编号不一致。");
            uint status=State(id);
            if((status&1)==0) throw new IOException("当前帐号未订阅此项。");
            if(status!=5) throw new IOException("壁纸未完整安装或有更新，请稍后重试。");
        }
        void CheckLibrary() {
            if(!LocalAbsolute(libraryAtStart) || !String.Equals(libraryAtStart,Library,StringComparison.OrdinalIgnoreCase))
                throw new IOException("壁纸库路径已改变或不可用，请刷新列表后重新选择。");
        }
        internal void UnsubscribeVerified(ulong id,string source,CancellationToken cancel) {
            CheckItem(id,source);
            byte[] buf=new byte[2048];
            ulong size; uint stamp;
            if(installInfo(ugc,id,out size,buf,(uint)buf.Length,out stamp)==0 ||
                !String.Equals(Encoding.UTF8.GetString(buf).TrimEnd('\0','\\','/').Replace('/','\\'), Path.GetDirectoryName(source), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Steam 安装位置不符，已跳过退订。");
            CheckLogin();
            CheckLibrary();
            cancel.ThrowIfCancellationRequested();
            ulong call=unsubscribe(ugc,id);
            if(call==0) throw new IOException("Steam 未接受退订请求。");
            // Do not retry an uncertain request. Wait for its result even if the user stopped the queue.
            Stopwatch timer=Stopwatch.StartNew();
            byte failed; Reply reply;
            while(timer.ElapsedMilliseconds<25000) {
                if(completed(utils,call,out failed)!=0){
                    if(failed!=0 || result(utils,call,out reply,Marshal.SizeOf(typeof(Reply)),1315,out failed)==0 ||
                        failed!=0 || reply.File!=id) break;
                    if(reply.Result!=1) throw new IOException("Steam 未确认退订，返回码 "+reply.Result+"，请在客户端核对。");
                    for(int i=0;i<30;i++){
                        try { if((State(id)&1)==0) return; }
                        catch(IOException){break;}
                        Thread.Sleep(150);
                    }
                    break;
                }
                Thread.Sleep(160);
            }
            throw new IOException("Steam 已收到请求或正在处理，结果待核对，请勿重复提交。");
        }
        public void Dispose() {
            if(Interlocked.Exchange(ref disposed,1)!=0) return;
            try {
                if(initialized){ initialized=false; shutdown(); }
            } finally {
                try {
                    if(module!=IntPtr.Zero){FreeLibrary(module); module=IntPtr.Zero;}
                    if(apiFile!=null){apiFile.Dispose(); apiFile=null;}
                } finally { Interlocked.Exchange(ref inUse,0); }
            }
        }
    }
}
