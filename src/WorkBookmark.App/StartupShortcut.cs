using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WorkBookmark.App;

// Shared with the MSI helper, which runs even when the installed application files are unavailable.
internal static class StartupShortcut
{
    private const string Marker = "WorkBookmark per-user startup shortcut v1";
    internal enum LinkState { Missing, Owned, Foreign }
    internal static string PathForUser
    {
        get
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathRooted(folder)) throw new IOException("Windows 시작프로그램 폴더를 찾을 수 없습니다.");
            return Path.Combine(folder, "WorkBookmark.lnk");
        }
    }

    internal static bool Configure(string path, string executable, bool enabled)
    {
        var state = Inspect(path, executable);
        if (state == LinkState.Foreign) return false;
        if (!enabled)
        {
            // Verify ownership again on the handle used for deletion.
            return state == LinkState.Missing || Inspect(path, executable, removeOwned: true) != LinkState.Foreign;
        }
        if (state == LinkState.Owned) return true;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, CreateShortcut(executable));
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { return Inspect(path, executable) == LinkState.Owned; }
            return true;
        }
        finally { File.Delete(temporary); }
    }

    internal static LinkState Inspect(string path, string executable, bool removeOwned = false)
    {
        const uint read = 0x80000000, delete = 0x10000, openExisting = 3, openReparsePoint = 0x00200000;
        using var handle = CreateFileW(path, read | (removeOwned ? delete : 0), FileShare.Read, IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 2 || error == 3) return LinkState.Missing;
            throw new Win32Exception(error);
        }
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return LinkState.Foreign;
        using var file = new FileStream(handle, FileAccess.Read);
        if (file.Length < 76 || file.Length > 1024 * 1024) return LinkState.Foreign;
        using var reader = new BinaryReader(file);
        byte[] bytes = reader.ReadBytes((int)file.Length);
        if (!HasExpectedTarget(bytes, executable)) return LinkState.Foreign;
        if (removeOwned)
        {
            // FILE_DISPOSITION_INFO.DeleteFile is a one-byte BOOLEAN. The handle denies writes
            // and renames until the verified shortcut is deleted when the handle closes.
            byte disposition = 1;
            if (!SetFileInformationByHandle(handle, 4, ref disposition, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        return LinkState.Owned;
    }

    private static bool HasExpectedTarget(byte[] bytes, string executable)
    {
        var stream = SHCreateMemStream(bytes, (uint)bytes.Length);
        object shell = NewShellLink();
        try
        {
            ((IPersistStream)shell).Load(stream);
            var link = (IShellLinkW)shell;
            var description = new StringBuilder(1024);
            link.GetDescription(description, description.Capacity);
            if (description.ToString() != Marker) return false;
            var target = new StringBuilder(32768);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH, never Resolve.
            if (!String.Equals(target.ToString(), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase)) return false;
            var arguments = new StringBuilder(32768);
            link.GetArguments(arguments, arguments.Capacity);
            return arguments.Length == 0;
        }
        catch (COMException) { return false; } // Invalid/unrecognized links belong to the user.
        finally { Marshal.FinalReleaseComObject(shell); Marshal.FinalReleaseComObject(stream); }
    }

    private static object NewShellLink() =>
        Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref byte disposition, uint size);
    [DllImport("shlwapi.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern IStream SHCreateMemStream(byte[] bytes, uint length);
    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistStream
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.Interface)] IStream stream);
    }

    internal static byte[] CreateShortcut(string executable)
    {
        string temporary = Path.Combine(Path.GetTempPath(), "WorkBookmark-startup-" + Guid.NewGuid().ToString("N") + ".lnk");
        object shell = NewShellLink();
        try
        {
            var link = (IShellLinkW)shell;
            link.SetPath(executable); link.SetWorkingDirectory(Path.GetDirectoryName(executable)!);
            link.SetDescription(Marker); link.SetShowCmd(1);
            ((IPersistFile)shell).Save(temporary, true);
            return File.ReadAllBytes(temporary);
        }
        finally { Marshal.FinalReleaseComObject(shell); if (File.Exists(temporary)) File.Delete(temporary); }
    }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list); void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int count);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder working, int count);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string working);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int count);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short hotkey); void SetHotkey(short hotkey);
        void GetShowCmd(out int command); void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icon, int count, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr owner, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
