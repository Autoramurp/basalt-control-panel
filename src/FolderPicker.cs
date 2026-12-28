using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Opens the modern Explorer-style Windows folder picker via COM
    /// IFileOpenDialog, falling back to FolderBrowserDialog on any COM error.
    /// </summary>
    internal static class FolderPicker
    {
        private const uint FosPickFolders = 0x00000020;
        private const uint FosForceFileSystem = 0x00000040;
        private const uint FosPathMustExist = 0x00000800;
        private const uint SigdnFileSysPath = 0x80058000;
        private const int HrCanceled = unchecked((int)0x800704C7);

        internal static string PickFolder(IWin32Window owner, string title, string initialPath)
        {
            string normalizedInitial = NormalizeInitialDirectory(initialPath);
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                bool canceled;
                string modern = TryPickModern(owner, title, normalizedInitial, out canceled);
                if (canceled || modern != null)
                {
                    return modern;
                }
            }

            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = title ?? "";
                dialog.ShowNewFolderButton = true;
                if (!string.IsNullOrWhiteSpace(normalizedInitial))
                {
                    dialog.SelectedPath = normalizedInitial;
                }
                return dialog.ShowDialog(UiPrompt.TopOwner(owner)) == DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        private static string NormalizeInitialDirectory(string initialPath)
        {
            if (string.IsNullOrWhiteSpace(initialPath))
            {
                return "";
            }
            try
            {
                string trimmed = initialPath.Trim().Trim('"');
                if (File.Exists(trimmed))
                {
                    trimmed = Path.GetDirectoryName(trimmed);
                }
                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    return "";
                }
                string full = Path.GetFullPath(trimmed);
                return Directory.Exists(full) ? full : "";
            }
            catch
            {
                return "";
            }
        }

        private static string TryPickModern(IWin32Window owner, string title,
            string initialDirectory, out bool canceled)
        {
            canceled = false;
            IFileOpenDialog dialog = null;
            IShellItem initialItem = null;
            IShellItem resultItem = null;
            try
            {
                dialog = (IFileOpenDialog)new FileOpenDialogRCW();
                uint options;
                int hr = dialog.GetOptions(out options);
                if (hr < 0) return null;
                options |= FosPickFolders | FosForceFileSystem | FosPathMustExist;
                hr = dialog.SetOptions(options);
                if (hr < 0) return null;

                if (!string.IsNullOrWhiteSpace(title))
                {
                    dialog.SetTitle(title);
                }
                if (!string.IsNullOrWhiteSpace(initialDirectory))
                {
                    Guid shellItemIid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(initialDirectory, IntPtr.Zero,
                            ref shellItemIid, out initialItem) == 0 &&
                        initialItem != null)
                    {
                        dialog.SetFolder(initialItem);
                    }
                }

                IntPtr hwnd = owner != null ? owner.Handle : IntPtr.Zero;
                hr = dialog.Show(hwnd);
                if (hr == HrCanceled)
                {
                    canceled = true;
                    return null;
                }
                if (hr < 0)
                {
                    return null;
                }

                hr = dialog.GetResult(out resultItem);
                if (hr < 0 || resultItem == null)
                {
                    return null;
                }
                string path;
                hr = resultItem.GetDisplayName(SigdnFileSysPath, out path);
                if (hr < 0 || string.IsNullOrWhiteSpace(path))
                {
                    return null;
                }
                return path;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (resultItem != null) Marshal.ReleaseComObject(resultItem);
                if (initialItem != null) Marshal.ReleaseComObject(initialItem);
                if (dialog != null) Marshal.ReleaseComObject(dialog);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            string pszPath,
            IntPtr pbc,
            ref Guid riid,
            out IShellItem ppv);

        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogRCW
        {
        }

        [ComImport]
        [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr hwndOwner);
            [PreserveSig] int SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            [PreserveSig] int SetFileTypeIndex(uint iFileType);
            [PreserveSig] int GetFileTypeIndex(out uint piFileType);
            [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
            [PreserveSig] int Unadvise(uint dwCookie);
            [PreserveSig] int SetOptions(uint fos);
            [PreserveSig] int GetOptions(out uint pfos);
            [PreserveSig] int SetDefaultFolder(IShellItem psi);
            [PreserveSig] int SetFolder(IShellItem psi);
            [PreserveSig] int GetFolder(out IShellItem ppsi);
            [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
            [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            [PreserveSig] int GetResult(out IShellItem ppsi);
            [PreserveSig] int AddPlace(IShellItem psi, int fdap);
            [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            [PreserveSig] int Close(int hr);
            [PreserveSig] int SetClientGuid(ref Guid guid);
            [PreserveSig] int ClearClientData();
            [PreserveSig] int SetFilter(IntPtr pFilter);
            [PreserveSig] int GetResults(out IntPtr ppenum);
            [PreserveSig] int GetSelectedItems(out IntPtr ppsai);
        }

        [ComImport]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }
    }
}
