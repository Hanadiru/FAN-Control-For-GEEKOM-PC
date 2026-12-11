using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FanControl;

/// <summary>
/// File writes and deletes in folders a standard user can change (%APPDATA%), done safely from the
/// elevated process. A junction or symbolic link planted in such a path must not make the app write
/// or delete a file somewhere else: that would turn "an administrator writes a file in my folder" into
/// "overwrite / delete any file on the PC" (a well-known privilege-escalation trick).
/// Every handle is checked for where it really points before anything is written or deleted.
/// </summary>
internal static class SafeFile
{
    private const uint GenericWrite = 0x40000000, Delete = 0x00010000, ReadAttributes = 0x80;
    private const uint ShareAll = 0x7, OpenExisting = 3, OpenAlways = 4;
    private const uint FlagOpenReparsePoint = 0x00200000, FlagBackupSemantics = 0x02000000;
    private const int FileDispositionInfo = 4;

    // FILETIMEs are two DWORDs natively (4-byte aligned), hence Pack = 4 for the longs
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ByHandleFileInformation
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buffer, uint length, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle h, out ByHandleFileInformation info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, ref byte deleteFile, uint size);

    /// <summary>Creates <paramref name="dir"/> (inside <paramref name="baseDir"/>) one level at a time, refusing links.</summary>
    public static void CreateDirectory(string baseDir, string dir)
    {
        var rel = Relative(baseDir, dir);
        var cur = Path.GetFullPath(baseDir);
        foreach (var part in rel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            cur = Path.Combine(cur, part);
            if (!Directory.Exists(cur) && !File.Exists(cur)) Directory.CreateDirectory(cur);
            var a = File.GetAttributes(cur);
            if ((a & FileAttributes.ReparsePoint) != 0 || (a & FileAttributes.Directory) == 0)
                throw new IOException(Loc.F("リンクになっているため使用しません: {0}", cur));
        }
    }

    /// <summary>Opens a file for writing (created if missing) after checking it really is that file.</summary>
    /// <param name="truncate">true: replace the content; false: append at the end</param>
    public static FileStream OpenWrite(string baseDir, string path, bool truncate, int bufferSize = 4096, FileShare share = FileShare.Read)
    {
        CreateDirectory(baseDir, Path.GetDirectoryName(Path.GetFullPath(path))!);
        // OPEN_REPARSE_POINT: a symbolic link as the last part is opened itself (and refused below), never followed
        var h = CreateFileW(path, GenericWrite | ReadAttributes, (uint)share, IntPtr.Zero, OpenAlways, FlagOpenReparsePoint, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException(Loc.F("ファイルを開けません: {0}", path), Marshal.GetHRForLastWin32Error());
        try
        {
            if (!GetFileInformationByHandle(h, out var info)) throw new IOException(path);
            if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || info.Links > 1)
                throw new IOException(Loc.F("リンクになっているため使用しません: {0}", path));
            Verify(h, baseDir, path);
            var fs = new FileStream(h, FileAccess.Write, bufferSize);
            if (truncate) fs.SetLength(0);
            else fs.Seek(0, SeekOrigin.End);
            return fs;
        }
        catch
        {
            h.Dispose();
            throw;
        }
    }

    public static void WriteAllText(string baseDir, string path, string text)
    {
        using var fs = OpenWrite(baseDir, path, truncate: true);
        using var w = new StreamWriter(fs, new UTF8Encoding(false));
        w.Write(text);
    }

    /// <summary>Deletes the file (a link is deleted itself, never its target) if it is really inside <paramref name="baseDir"/>.</summary>
    public static void DeleteFile(string baseDir, string path)
    {
        using var h = CreateFileW(path, Delete | ReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint, IntPtr.Zero);
        if (h.IsInvalid) return;   // already gone or in use
        Verify(h, baseDir, path);
        byte yes = 1;
        SetFileInformationByHandle(h, FileDispositionInfo, ref yes, 1);
    }

    /// <summary>The handle must point exactly at baseDir\relative-path (no junction anywhere below baseDir).</summary>
    private static void Verify(SafeFileHandle h, string baseDir, string path)
    {
        using var b = CreateFileW(baseDir, ReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, FlagBackupSemantics, IntPtr.Zero);
        if (b.IsInvalid) throw new IOException(baseDir);
        var expected = Path.Combine(FinalPath(b), Relative(baseDir, path));
        var actual = FinalPath(h);
        if (!string.Equals(expected.TrimEnd('\\'), actual.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new IOException(Loc.F("リンクになっているため使用しません: {0}", path));
    }

    private static string FinalPath(SafeFileHandle h)
    {
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (n == 0 || n >= sb.Capacity) throw new IOException("GetFinalPathNameByHandle");
        var s = sb.ToString();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + s[8..];
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) return s[4..];
        return s;
    }

    private static string Relative(string baseDir, string path)
    {
        var rel = Path.GetRelativePath(Path.GetFullPath(baseDir), Path.GetFullPath(path));
        if (rel == ".") return "";
        if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
            throw new IOException(Loc.F("想定外の場所のため使用しません: {0}", path));
        return rel;
    }
}

/// <summary>
/// Whether the program folder can be changed by someone other than an administrator. Auto-start runs
/// the exe with administrator rights at every logon, so it is only allowed from a protected folder
/// (otherwise any program could replace FanControl.exe / inpoutx64.dll and get those rights).
/// </summary>
internal static class InstallLocation
{
    private const FileSystemRights DirWrite =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
    private const FileSystemRights FileWrite =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    /// <returns>null when only administrators can change the program; otherwise the path that others can change.</returns>
    public static string? Problem(string? folder = null)
    {
        try
        {
            var dir = new DirectoryInfo((folder ?? AppContext.BaseDirectory).TrimEnd('\\'));
            var others = NonAdminSids();
            if (Unsafe(dir.GetAccessControl(), others, DirWrite)) return dir.FullName;
            foreach (var f in dir.EnumerateFiles())
                if (Unsafe(f.GetAccessControl(), others, FileWrite)) return f.FullName;
            // the folder could be renamed away and replaced if its parent lets others delete children
            if (dir.Parent is { } parent && Unsafe(parent.GetAccessControl(), others, FileSystemRights.DeleteSubdirectoriesAndFiles, checkOwner: false))
                return parent.FullName;
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;   // cannot tell: treat as unsafe
        }
    }

    /// <summary>The current user and every group of theirs except the administrator / system ones.</summary>
    private static HashSet<SecurityIdentifier> NonAdminSids()
    {
        using var id = WindowsIdentity.GetCurrent();
        var set = new HashSet<SecurityIdentifier>
        {
            id.User!,
            new(WellKnownSidType.WorldSid, null),
            new(WellKnownSidType.AuthenticatedUserSid, null),
            new(WellKnownSidType.BuiltinUsersSid, null),
            new(WellKnownSidType.InteractiveSid, null),
        };
        foreach (var g in id.Groups?.OfType<SecurityIdentifier>() ?? Enumerable.Empty<SecurityIdentifier>())
            if (!g.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) && !g.IsWellKnown(WellKnownSidType.LocalSystemSid))
                set.Add(g);
        return set;
    }

    private static bool Unsafe(FileSystemSecurity sec, HashSet<SecurityIdentifier> others, FileSystemRights mask, bool checkOwner = true)
    {
        // the owner can always rewrite the permissions
        if (checkOwner && sec.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && others.Contains(owner)) return true;
        foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (r.AccessControlType != AccessControlType.Allow) continue;
            if ((r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;   // applies to children only
            if (r.IdentityReference is SecurityIdentifier sid && others.Contains(sid) && (r.FileSystemRights & mask) != 0) return true;
        }
        return false;
    }
}
