using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WallVault
{
    internal static class Transfer
    {
        private const int Chunk = 1024 * 1024;
        private static readonly Regex Device = new Regex(
            @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|CLOCK\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Video = new Regex(
            @"\.(?:mp4|m4v|webm|mov|mkv|avi|wmv|flv|f4v|mpeg|mpg|mpv|3gp|3g2|ts|m2ts|mts|m2v|ogv|vob|asf|rm|rmvb|divx|mxf|qt|mod|tod|mpe|mjp[e]?g|y4m|av1|hevc|h264|h265)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsVideo(string path) { return path != null && Video.IsMatch(path); }
        internal static bool IsManaged(string path)
        {
            string p = "\\" + (path ?? "").Replace('/', '\\').ToLowerInvariant() + "\\";
            return p.Contains(@"\steamapps\workshop\") || p.Contains(@"\workshop\content\") ||
                p.Contains(@"\workshop\downloads\") || p.Contains(@"\wallpaper_engine\projects\");
        }

        private static string Clean(string value)
        {
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (char c in value.Normalize())
            {
                if (Char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) continue;
                sb.Append(Array.IndexOf(bad, c) < 0 ? c : '_');
            }
            var s = sb.ToString().Trim().TrimEnd(' ', '.');
            if (s.Length == 0) return "视频";
            return Device.IsMatch(s) ? "_" + s : s;
        }

        private static string Full(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new IOException("请选择有效的文件或文件夹。");
            string p = Path.GetFullPath(path);
            if (p.StartsWith(@"\\?\") || p.StartsWith(@"\\.\") || p.IndexOf(':', 2) >= 0 ||
                p.IndexOfAny(new char[] { '*', '?' }) >= 0) throw new IOException("不支持此路径。");
            if (p.Length > Path.GetPathRoot(p).Length) p = p.TrimEnd('\\');
            return p;
        }

        // Fail closed on junctions/symlinks, including reparse points in any parent directory.
        private static void NoLinks(string path, bool allowMissing)
        {
            for (string p = path; p != null; p = Path.GetDirectoryName(p))
            {
                FileAttributes a;
                try { a = File.GetAttributes(p); }
                catch (FileNotFoundException) { if (!allowMissing) throw; continue; }
                catch (DirectoryNotFoundException) { if (!allowMissing) throw; continue; }
                if ((a & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("路径含链接或重解析点，请改用实际文件夹。");
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            public uint Attributes, CreatedLo, CreatedHi, AccessLo, AccessHi, WrittenLo, WrittenHi;
            public uint Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo;
            public bool Same(Info other)
            {
                return Volume == other.Volume && IndexLo == other.IndexLo && IndexHi == other.IndexHi;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info s);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint length, uint flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sec,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle h, int op, byte[] info, uint length);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetDiskFreeSpaceEx(string path, out ulong available, out ulong total, out ulong free);
        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int memcmp(byte[] a, byte[] b, UIntPtr n);

        private static IOException NativeError()
        {
            int e = Marshal.GetLastWin32Error();
            return new IOException(new Win32Exception(e).Message, unchecked((int)0x80070000) | e);
        }

        private static string RealPath(SafeFileHandle h)
        {
            var s = new StringBuilder(1024);
            uint len = GetFinalPathNameByHandle(h, s, (uint)s.Capacity, 0);
            if (len == 0 || len >= s.Capacity) throw new IOException("无法核实文件的实际路径，操作已停止。");
            return s.ToString();
        }

        private static Info Inspect(FileStream f, bool managedAllowed)
        {
            Info s;
            if (!GetFileInformationByHandle(f.SafeFileHandle, out s)) throw NativeError();
            if (s.Links != 1 || (s.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("为保护原文件，已跳过硬链接、目录或重解析点。");
            if (!managedAllowed && IsManaged(RealPath(f.SafeFileHandle)))
                throw new IOException("请使用创意工坊外的普通文件夹。");
            return s;
        }

        private static FileStream Open(string path, bool allowRename)
        {
            NoLinks(path, false);
            return new FileStream(path, FileMode.Open, FileAccess.Read,
                allowRename ? (FileShare.Read | FileShare.Delete) : FileShare.Read, 65536, FileOptions.SequentialScan);
        }

        private sealed class Meter
        {
            private readonly Action<long, long> handler;
            private readonly Stopwatch timer = Stopwatch.StartNew();
            private readonly long max;
            private long last = -1;
            public Meter(long n, Action<long, long> progress)
            {
                if (n <= 0) throw new IOException("视频文件为空，请先完成下载。");
                max = n;
                handler = progress;
                Show(0);
            }
            public void Show(long n)
            {
                if (handler == null || n <= last || (n > 0 && n < max && timer.ElapsedMilliseconds < 100)) return;
                handler(n, max);
                last = n;
                timer.Restart();
            }
        }

        private static bool EqualBytes(FileStream a, FileStream b, CancellationToken token, Meter meter, long start)
        {
            if (a.Length != b.Length) return false;
            var first = new byte[Chunk];
            var second = new byte[Chunk];
            a.Position = b.Position = 0;
            long total = a.Length;
            long done = 0;
            while (done < total)
            {
                token.ThrowIfCancellationRequested();
                int n = a.Read(first, 0, first.Length);
                if (n == 0) throw new EndOfStreamException("原文件读取不完整。");
                for (int i = 0; i < n; )
                {
                    int got = b.Read(second, i, n - i);
                    if (got == 0) return false;
                    i += got;
                }
                if (memcmp(first, second, (UIntPtr)(uint)n) != 0) return false;
                done += n;
                meter.Show(start + done);
            }
            token.ThrowIfCancellationRequested();
            return true;
        }

        internal static string CopyVerified(string source, string destinationDirectory, string fileStem,
            CancellationToken token, Action<long, long> progress, out bool reused)
        {
            reused = false;
            token.ThrowIfCancellationRequested();
            string input = Full(source), dest = Full(destinationDirectory);
            if (IsManaged(dest)) throw new IOException("请把副本保存到创意工坊以外的文件夹。");
            if (String.Equals(Path.GetDirectoryName(input), dest, StringComparison.OrdinalIgnoreCase))
                throw new IOException("目标文件夹与原文件夹相同，请选择其他位置。");
            string stem = Clean(String.IsNullOrWhiteSpace(fileStem) ? Path.GetFileNameWithoutExtension(input) : fileStem);
            string ext = Path.GetExtension(input);
            int maxStem = Math.Min(190, 248 - dest.Length - ext.Length - 8);
            if (maxStem < 8 || dest.Length > 216) throw new IOException("目标路径过长，请选择层级较浅的文件夹。");
            if (stem.Length > maxStem)
            {
                if (Char.IsHighSurrogate(stem[maxStem - 1])) maxStem--;
                stem = Clean(stem.Substring(0, maxStem));
            }
            using (var src = Open(input, false))
            {
                Info original = Inspect(src, true);
                long len = src.Length;
                var meter = new Meter(checked(len * 2), progress);
                token.ThrowIfCancellationRequested();
                NoLinks(dest, true);
                Directory.CreateDirectory(dest);
                NoLinks(dest, false);
                // Open a directory handle without FILE_SHARE_DELETE so the destination stays in place.
                using (SafeFileHandle dir = CreateFile(dest, 0, 3, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
                {
                    if (dir.IsInvalid) throw NativeError();
                    string actual = RealPath(dir);
                    if (IsManaged(actual)) throw new IOException("不支持将副本存入创意工坊。");
                    if (String.Equals(Path.GetDirectoryName(RealPath(src.SafeFileHandle).Substring(4)).TrimEnd('\\'),
                        actual.Substring(4).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("目标和源文件在同一文件夹。");
                    for (int i = 1; i <= 9999; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        string name = stem + (i == 1 ? "" : " (" + i + ")") + ext;
                        string output = Path.Combine(dest, name);
                        if (Directory.Exists(output)) continue;
                        if (File.Exists(output))
                        {
                            using (var existing = Open(output, false))
                            {
                                if (original.Same(Inspect(existing, false))) throw new IOException("目标与原文件相同。");
                                if (!EqualBytes(src, existing, token, meter, 0)) continue;
                                meter.Show(len * 2);
                                token.ThrowIfCancellationRequested();
                                reused = true;
                                return output;
                            }
                        }
                        try { WriteChecked(src, dest, output, len, token, meter); }
                        catch (IOException ex)
                        {
                            int code = ex.HResult & 65535;
                            if (code == 112 || code == 39) throw new IOException("目标磁盘空间不足，原文件已保留。", ex);
                            if (code == 80 || code == 183) continue;
                            throw;
                        }
                        return output;
                    }
                    throw new IOException("重名文件过多，请选择其他文件夹。");
                }
            }
        }

        private static void WriteChecked(FileStream src, string directory, string output, long length,
            CancellationToken token, Meter meter)
        {
            ulong free, disk, total;
            if (GetDiskFreeSpaceEx(directory, out free, out disk, out total) && free < (ulong)length)
                throw new IOException(String.Format("目标空间不足，需要 {0:N1} MB，当前可用 {1:N1} MB。",
                    length / 1048576d, free / 1048576d));
            string part = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".part");
            // GENERIC_READ | GENERIC_WRITE | DELETE, CREATE_NEW. All disposition and rename
            // operations use this same handle so a different file can never be removed by name.
            using (var h = CreateFile(part, 0xc0010000, 0, IntPtr.Zero, 1, 0x08000000, IntPtr.Zero))
            {
                if (h.IsInvalid) throw NativeError();
                using (var temp = new FileStream(h, FileAccess.ReadWrite, 65536))
                {
                    bool published = false;
                    try
                    {
                        Inspect(temp, false);
                        var buf = new byte[Chunk];
                        long copied = 0;
                        src.Position = 0;
                        while (copied < length)
                        {
                            token.ThrowIfCancellationRequested();
                            int n = src.Read(buf, 0, buf.Length);
                            if (n == 0) throw new EndOfStreamException("原文件读取不完整。");
                            temp.Write(buf, 0, n);
                            copied += n;
                            meter.Show(copied);
                        }
                        token.ThrowIfCancellationRequested();
                        temp.Flush(true);
                        if (copied != length || !EqualBytes(src, temp, token, meter, length))
                            throw new IOException("副本与原文件不一致，已停止操作。");
                        NoLinks(directory, false);
                        token.ThrowIfCancellationRequested();
                        // FILE_RENAME_INFO, ReplaceIfExists = FALSE, RootDirectory = NULL.
                        byte[] name = Encoding.Unicode.GetBytes(output);
                        int offset = 2 * IntPtr.Size;
                        byte[] info = new byte[offset + 4 + name.Length + 2];
                        Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, info, offset, 4);
                        Buffer.BlockCopy(name, 0, info, offset + 4, name.Length);
                        if (!SetFileInformationByHandle(h, 3, info, (uint)info.Length)) throw NativeError();
                        published = true;
                    }
                    finally
                    {
                        if (!published && !SetFileInformationByHandle(h, 4, new byte[] { 1 }, 1))
                            throw new IOException("原文件已保留。未能清理本次临时文件 " + part, NativeError());
                    }
                }
            }
        }

        private static FileStream CheckCopy(FileStream src, string target, bool managedAllowed,
            CancellationToken token, Action<long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            Info original = Inspect(src, managedAllowed);
            if (IsManaged(target)) throw new IOException("副本位于创意工坊，无法安全移除来源。");
            var copy = Open(target, false);
            try
            {
                if (original.Same(Inspect(copy, false))) throw new IOException("不能把原文件当作副本。");
                if (!EqualBytes(src, copy, token, new Meter(src.Length, progress), 0))
                    throw new IOException("副本与来源不同，已保留原文件。");
                return copy;
            }
            catch { copy.Dispose(); throw; }
        }

        // The returned read lock keeps the verified copy stable until the caller disposes it.
        internal static IDisposable LockVerified(string source, string target, CancellationToken token,
            Action<long, long> progress)
        {
            using (var src = Open(Full(source), false))
                return CheckCopy(src, Full(target), true, token, progress);
        }

        internal static void RecycleVerified(string source, string target)
        {
            RecycleVerified(source, target, CancellationToken.None, null);
        }

        internal static void RecycleVerified(string source, string target, CancellationToken token,
            Action<long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            string path = Full(source), dest = Full(target);
            if (IsManaged(path) || !IsVideo(path) ||
                !String.Equals(Path.GetExtension(path), Path.GetExtension(dest), StringComparison.OrdinalIgnoreCase))
                throw new IOException("仅可将已转存的普通视频放入回收站。创意工坊项目请通过 Steam 退订。");
            if (path.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed)
                throw new IOException("仅支持将本机固定磁盘上的视频放入回收站。");
            using (var src = Open(path, true))
            using (var copy = CheckCopy(src, dest, false, token, progress))
            {
                token.ThrowIfCancellationRequested();
                Info identity = Inspect(src, false);
                Exception failure = null;
                Thread thread = new Thread(delegate()
                {
                    try { SendToBin(path, identity, token); }
                    catch (Exception ex) { failure = ex; }
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();
                thread.Join();
                if (failure != null) throw failure;
            }
        }

        [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOperation
        {
            void Advise(IntPtr sink, out uint cookie);
            void Unadvise(uint cookie);
            void SetOperationFlags(uint flags);
            void SetProgressMessage(IntPtr p);
            void SetProgressDialog(IntPtr p);
            void SetProperties(IntPtr p);
            void SetOwnerWindow(IntPtr p);
            void ApplyPropertiesToItem(IntPtr p);
            void ApplyPropertiesToItems(IntPtr p);
            void RenameItem(IntPtr p, IntPtr name, IntPtr sink);
            void RenameItems(IntPtr p, IntPtr name);
            void MoveItem(IntPtr p, IntPtr dir, IntPtr name, IntPtr sink);
            void MoveItems(IntPtr p, IntPtr dir);
            void CopyItem(IntPtr p, IntPtr dir, IntPtr name, IntPtr sink);
            void CopyItems(IntPtr p, IntPtr dir);
            void DeleteItem(IntPtr p, [MarshalAs(UnmanagedType.Interface)] IProgressSink sink);
            void DeleteItems(IntPtr p);
            void NewItem(IntPtr p, uint attr, IntPtr name, IntPtr template, IntPtr sink);
            void PerformOperations();
            void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IntPtr item);

        [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IProgressSink
        {
            [PreserveSig] int StartOperations();
            [PreserveSig] int FinishOperations(int hr);
            [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr name);
            [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr name, int hr, IntPtr result);
            [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr dir, IntPtr name);
            [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr dir, IntPtr name, int hr, IntPtr result);
            [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr dir, IntPtr name);
            [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr dir, IntPtr name, int hr, IntPtr result);
            [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
            [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr result);
            [PreserveSig] int PreNewItem(uint flags, IntPtr dir, IntPtr name);
            [PreserveSig] int PostNewItem(uint flags, IntPtr dir, IntPtr name, IntPtr template, uint attr, int hr, IntPtr result);
            [PreserveSig] int UpdateProgress(uint total, uint done);
            [PreserveSig] int ResetTimer();
            [PreserveSig] int PauseTimer();
            [PreserveSig] int ResumeTimer();
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        private sealed class RecycleOnly : IProgressSink
        {
            private const int Abort = unchecked((int)0x80004004);
            private const uint Recycle = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
            private readonly string path;
            private readonly Info original;
            private readonly CancellationToken token;
            private bool approved;
            internal bool InBin;
            internal RecycleOnly(string path, Info info, CancellationToken token)
            {
                this.path = path;
                this.original = info;
                this.token = token;
            }
            public int PreDeleteItem(uint flags, IntPtr item)
            {
                if (approved || token.IsCancellationRequested || (flags & Recycle) == 0) return Abort;
                try
                {
                    using (var f = Open(path, true))
                        if (!original.Same(Inspect(f, false))) return Abort;
                    approved = true;
                    return 0;
                }
                catch { return Abort; }
            }
            public int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr result)
            {
                // Shell also returns successful, non-zero COPYENGINE_S_* statuses.
                InBin = approved && hr >= 0 && result != IntPtr.Zero;
                return 0;
            }
            public int StartOperations() { return 0; }
            public int FinishOperations(int hr) { return 0; }
            public int PreRenameItem(uint flags, IntPtr item, IntPtr name) { return Abort; }
            public int PostRenameItem(uint flags, IntPtr item, IntPtr name, int hr, IntPtr result) { return 0; }
            public int PreMoveItem(uint flags, IntPtr item, IntPtr dir, IntPtr name) { return Abort; }
            public int PostMoveItem(uint flags, IntPtr item, IntPtr dir, IntPtr name, int hr, IntPtr result) { return 0; }
            public int PreCopyItem(uint flags, IntPtr item, IntPtr dir, IntPtr name) { return Abort; }
            public int PostCopyItem(uint flags, IntPtr item, IntPtr dir, IntPtr name, int hr, IntPtr result) { return 0; }
            public int PreNewItem(uint flags, IntPtr dir, IntPtr name) { return Abort; }
            public int PostNewItem(uint flags, IntPtr dir, IntPtr name, IntPtr template, uint attr, int hr, IntPtr result) { return 0; }
            public int UpdateProgress(uint total, uint done) { return 0; }
            public int ResetTimer() { return 0; }
            public int PauseTimer() { return 0; }
            public int ResumeTimer() { return 0; }
        }

        private static void SendToBin(string path, Info original, CancellationToken token)
        {
            var clsid = new Guid("3AD05575-8857-4850-9277-11B85BDB8E09");
            var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            IFileOperation op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid));
            var guard = new RecycleOnly(path, original, token);
            IntPtr item = IntPtr.Zero;
            try
            {
                // RECYCLEONDELETE | EARLYFAILURE | NOERRORUI | SILENT | ALLOWUNDO.
                // Never set NOCONFIRMATION or substitute a permanent delete.
                op.SetOperationFlags(0x80000 | 0x100000 | 0x400 | 0x4 | 0x40);
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
                op.DeleteItem(item, guard);
                token.ThrowIfCancellationRequested();
                op.PerformOperations();
                bool aborted;
                op.GetAnyOperationsAborted(out aborted);
                if (aborted || !guard.InBin)
                {
                    token.ThrowIfCancellationRequested();
                    throw new IOException("未能确认原文件已进入回收站，请检查原目录和回收站。副本已保留。");
                }
            }
            catch (COMException ex)
            {
                token.ThrowIfCancellationRequested();
                throw new IOException("Windows 未能完成回收操作，已保留副本。" + ex.Message, ex);
            }
            finally
            {
                if (item != IntPtr.Zero) Marshal.Release(item);
                Marshal.ReleaseComObject(op);
                GC.KeepAlive(guard);
            }
        }
    }
}
