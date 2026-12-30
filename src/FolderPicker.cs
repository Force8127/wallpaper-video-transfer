using System;
using System.IO;
using System.Runtime.InteropServices;

namespace WallVault
{
    internal static class FolderPicker
    {
        private const int Cancelled = unchecked((int)0x800704C7);
        private const uint PickFolders = 0x20, ForceFileSystem = 0x40, NoChangeDir = 0x8,
            PathMustExist = 0x800, AllowMultiSelect = 0x200, FileMustExist = 0x1000;
        private const uint FileSystemPath = 0x80058000; // SIGDN_FILESYSPATH

        // Call on the STA UI thread. A cancelled dialog leaves the caller's selection intact.
        internal static string Pick(IntPtr owner, string initial, string title)
        {
            IFileOpenDialog dialog = (IFileOpenDialog)new FileOpenDialog();
            IShellItem start = null, result = null;
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions((options & ~(AllowMultiSelect | FileMustExist)) |
                    PickFolders | ForceFileSystem | PathMustExist | NoChangeDir);
                dialog.SetTitle(string.IsNullOrWhiteSpace(title) ? "选择文件夹" : title);
                dialog.SetOkButtonLabel("选择文件夹");
                if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                {
                    Guid iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(Path.GetFullPath(initial), IntPtr.Zero,
                        ref iid, out start) >= 0 && start != null)
                    {
                        // An initial location may disappear before the dialog opens.
                        dialog.SetFolder(start);
                    }
                }

                int hr = dialog.Show(owner);
                if (hr == Cancelled) return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out result);
                IntPtr path;
                result.GetDisplayName(FileSystemPath, out path);
                try { return Marshal.PtrToStringUni(path); }
                finally { Marshal.FreeCoTaskMem(path); }
            }
            finally
            {
                if (result != null) Marshal.ReleaseComObject(result);
                if (start != null) Marshal.ReleaseComObject(start);
                Marshal.ReleaseComObject(dialog);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context,
            ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }

        // IModalWindow and IFileDialog methods in native vtable order through GetResult.
        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr listener, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            [PreserveSig] int SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem item);
            void GetDisplayName(uint format, out IntPtr name);
        }
    }
}
