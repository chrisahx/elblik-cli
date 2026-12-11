using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Elblik.Cli.Storage;

// Keep directory handles alive throughout each operation. Unix opens are relative to the
// verified parent, with O_NOFOLLOW; Windows handles deny rename/delete while in use.
internal sealed class PrivateKeyTree : IDisposable
{
    private readonly List<SafeFileHandle> _directories = new();
    private readonly string _path;
    private SafeFileHandle Parent => _directories[^1];

    internal PrivateKeyTree(string root, string application, bool create)
    {
        _path = Path.Combine(root, application, "keys");
        try
        {
            if (OperatingSystem.IsWindows())
                OpenWindowsTree(root, application, create);
            else
                OpenUnixTree(root, application, create);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OpenUnixTree(string root, string application, bool create)
    {
        var first = OpenDirectoryAt(-100, "/");
        _directories.Add(first);
        var parts = root.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Concat([application, "keys"])
            .ToArray();
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (create)
                CreateUnixDirectory(part);
            var handle = OpenDirectoryAt(Parent, part);
            _directories.Add(handle);
            if (index >= parts.Length - 2)
                ValidateUnix(handle, 0x41C0);
        }
    }

    private void CreateUnixDirectory(string part)
    {
        if (MkdirAt(Parent, part, 448) != 0 && Marshal.GetLastPInvokeError() != 17)
            throw Failure();
    }

    private static int NoFollow => OperatingSystem.IsMacOS() ? 0x100 : 0x20000;
    private static int CloseOnExec => OperatingSystem.IsMacOS() ? 0x1000000 : 0x80000;
    private static int DirectoryFlags =>
        NoFollow | CloseOnExec | (OperatingSystem.IsMacOS() ? 0x100000 : 0x10000);

    internal FileStream? OpenKey(string id, bool create)
    {
        var name = Name(id);
        return OperatingSystem.IsWindows()
            ? OpenWindowsKey(name, create)
            : OpenUnixKey(name, create);
    }

    private static int KeyFlags(bool create)
    {
        var flags = NoFollow | CloseOnExec | (OperatingSystem.IsMacOS() ? 4 : 0x800);
        return create ? flags | (OperatingSystem.IsMacOS() ? 0xA01 : 0xC1) : flags;
    }

    private FileStream? OpenUnixKey(string name, bool create)
    {
        // O_NONBLOCK prevents a malicious FIFO from blocking before fstat rejects it.
        var fd = OpenKeyAt(name, create);
        if (fd < 0)
        {
            if (!create && Marshal.GetLastPInvokeError() == 2)
                return null;
            throw Failure();
        }
        var handle = new SafeFileHandle(fd, true);
        try
        {
            ValidateUnix(handle, 0x8180);
            ValidateSingleLink(handle);
            return new FileStream(handle, create ? FileAccess.Write : FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private int OpenKeyAt(string name, bool create)
    {
        var flags = KeyFlags(create);
        if (
            OperatingSystem.IsMacOS()
            && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
        )
        {
            // Darwin ARM64 puts variadic arguments on the stack. Reserve x3-x7
            // so openat's optional mode is passed on the stack, not in x3.
            return OpenAtMacArm64(Parent, name, flags, 0, 0, 0, 0, 0, 384);
        }
        return OpenAtRaw(Parent, name, flags, 384);
    }

    internal void DeleteKey(string id)
    {
        using var stream = OpenKey(id, false);
        if (stream is null)
            return;
        if (OperatingSystem.IsWindows())
            DeleteWindowsKey(stream.SafeFileHandle);
        else if (UnlinkAt(Parent, Name(id), 0) != 0 && Marshal.GetLastPInvokeError() != 2)
            throw Failure();
    }

    private static void DeleteWindowsKey(SafeFileHandle handle)
    {
        // Delete via the verified handle, not a second pathname lookup.
        var disposition = BitConverter.GetBytes(1);
        if (!SetFileInformationByHandle(handle, 4, disposition, 4))
            throw Failure();
    }

    private static string Name(string id)
    {
        if (id.Length != 64 || id.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new KeyStorageException("Invalid store key identifier.");
        return id + ".key";
    }

    private static void ValidateUnix(SafeFileHandle handle, int expectedMode)
    {
        var status = OperatingSystem.IsMacOS() ? MacMetadata(handle) : LinuxMetadata(handle);
        if (status.Mode != expectedMode || status.Uid != GetEuid())
            throw Unsafe();
        if (OperatingSystem.IsMacOS())
            RejectMacAcl(handle);
    }

    private static (int Mode, uint Uid) LinuxMetadata(SafeFileHandle handle)
    {
        var status = new byte[256]; // statx's fixed, architecture-independent ABI
        if (
            StatX(handle, "", 0x1000, 0xB, status) != 0
            || (BitConverter.ToUInt32(status) & 0xB) != 0xB
        )
            throw Failure();
        return (BitConverter.ToUInt16(status, 28), BitConverter.ToUInt32(status, 20));
    }

    private static (int Mode, uint Uid) MacMetadata(SafeFileHandle handle)
    {
        // OBJTYPE, OWNERID, ACCESSMASK, in attribute bitmap order.
        var attributes = new AttributeList { BitmapCount = 5, CommonAttributes = 0x28008 };
        var status = new byte[16];
        if (GetAttributes(handle, ref attributes, status, (nuint)status.Length, 0) != 0)
            throw Failure();
        var kind = BitConverter.ToUInt32(status, 4) switch
        {
            1 => 0x8000,
            2 => 0x4000,
            _ => 0,
        };
        return (
            kind | (BitConverter.ToInt32(status, 12) & 0xFFF),
            BitConverter.ToUInt32(status, 8)
        );
    }

    private static void RejectMacAcl(SafeFileHandle handle)
    {
        var acl = AclGetFd(handle, 0x100); // ACL_TYPE_EXTENDED
        if (acl == IntPtr.Zero)
        {
            // Darwin reports ENOENT when this open file has no extended ACL.
            // Other lookup failures must still fail closed.
            if (Marshal.GetLastPInvokeError() == 2)
                return;
            throw Unsafe();
        }
        try
        {
            // Darwin returns zero for an entry, and EINVAL at the end of the ACL.
            if (AclGetEntry(acl, 0, out _) == 0 || Marshal.GetLastPInvokeError() != 22)
                throw Unsafe();
        }
        finally
        {
            AclFree(acl);
        }
    }

    [DllImport("libc", EntryPoint = "acl_get_fd_np", SetLastError = true)]
    private static extern IntPtr AclGetFd(SafeFileHandle handle, int type);

    [DllImport("libc", EntryPoint = "acl_get_entry", SetLastError = true)]
    private static extern int AclGetEntry(IntPtr acl, int entryId, out IntPtr entry);

    [DllImport("libc", EntryPoint = "acl_free")]
    private static extern int AclFree(IntPtr acl);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void OpenWindowsTree(string root, string application, bool create)
    {
        var full = Path.Combine(root, application, "keys");
        var volume = Path.GetPathRoot(full)!;
        var current = volume;
        foreach (
            var part in full[volume.Length..]
                .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
        )
        {
            current = Path.Combine(current, part);
            var dedicated = current == Path.Combine(root, application) || current == full;
            if (create)
                EnsureWindowsDirectory(current, dedicated);
            var handle = WindowsHandle(current, true);
            _directories.Add(handle);
            if (dedicated)
                ValidateWindows(new DirectoryInfo(current).GetAccessControl());
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void EnsureWindowsDirectory(string path, bool dedicated)
    {
        if (Directory.Exists(path))
            return;
        if (dedicated)
            CreateWindowsDirectory(path);
        else
            Directory.CreateDirectory(path);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CreateWindowsDirectory(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw Unsafe();
        var security = new DirectorySecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(
            new FileSystemAccessRule(
                user,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow
            )
        );
        var descriptor = GCHandle.Alloc(
            security.GetSecurityDescriptorBinaryForm(),
            GCHandleType.Pinned
        );
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                Descriptor = descriptor.AddrOfPinnedObject(),
            };
            if (!CreateDirectory(path, ref attributes) && Marshal.GetLastPInvokeError() != 183)
                throw Failure();
        }
        finally
        {
            descriptor.Free();
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private FileStream? OpenWindowsKey(string name, bool create)
    {
        var path = Path.Combine(_path, name);
        if (create)
            return PrivateFiles.CreateNew(path);
        var handle = WindowsHandle(path, false, allowMissing: true);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        var stream = new FileStream(handle, FileAccess.Read);
        try
        {
            ValidateWindows(stream.GetAccessControl());
            ValidateSingleLink(handle);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static SafeFileHandle WindowsHandle(
        string path,
        bool directory,
        bool allowMissing = false
    )
    {
        var handle = CreateFile(
            path,
            directory ? 0x80020000u : 0x80030000u,
            1,
            IntPtr.Zero,
            3,
            0x02200000,
            IntPtr.Zero
        );
        if (handle.IsInvalid)
            return WindowsOpenFailure(handle, allowMissing);
        try
        {
            ValidateWindowsHandle(handle, directory);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle WindowsOpenFailure(SafeFileHandle handle, bool allowMissing)
    {
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        if (allowMissing && error == 2)
            return new SafeFileHandle(new IntPtr(-1), true);
        if (error is 2 or 3)
            throw new DirectoryNotFoundException("Original key directory is missing.");
        throw new KeyStorageException(
            "Cannot safely open the original private key location. Check ownership, permissions and reparse points."
        );
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ValidateWindowsHandle(SafeFileHandle handle, bool directory)
    {
        if (
            !GetFileInformationByHandleEx(
                handle,
                9,
                out var info,
                (uint)Marshal.SizeOf<AttributeInfo>()
            )
        )
            throw Unsafe();
        if (
            (info.Attributes & 0x400) != 0
            || ((info.Attributes & 0x10) != 0) != directory
            || GetFileType(handle) != 1
        )
            throw Unsafe();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ValidateWindows(FileSystemSecurity security)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (
            !security.AreAccessRulesProtected
            || !Equals(security.GetOwner(typeof(SecurityIdentifier)), identity.User)
        )
            throw Unsafe();
        var rules = security
            .GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToArray();
        if (
            rules.Length != 1
            || !Equals(rules[0].IdentityReference, identity.User)
            || rules[0].AccessControlType != AccessControlType.Allow
            || rules[0].FileSystemRights != FileSystemRights.FullControl
        )
            throw Unsafe();
    }

    internal static void ValidateSingleLink(SafeFileHandle handle)
    {
        var links = OperatingSystem.IsWindows() ? WindowsLinkCount(handle) : UnixLinkCount(handle);
        if (links != 1)
            throw Unsafe();
    }

    private static uint WindowsLinkCount(SafeFileHandle handle)
    {
        var buffer = new byte[24]; // FILE_STANDARD_INFO
        if (!GetStandardInfo(handle, 1, buffer, (uint)buffer.Length))
            throw Unsafe();
        return BitConverter.ToUInt32(buffer, 16);
    }

    private static uint UnixLinkCount(SafeFileHandle handle)
    {
        if (OperatingSystem.IsMacOS())
        {
            var attributes = new AttributeList { BitmapCount = 5, FileAttributes = 1 }; // ATTR_FILE_LINKCOUNT
            var buffer = new byte[8];
            if (GetAttributes(handle, ref attributes, buffer, (nuint)buffer.Length, 0) != 0)
                throw Unsafe();
            return BitConverter.ToUInt32(buffer, 4);
        }
        var status = new byte[256]; // Linux statx; AT_EMPTY_PATH, STATX_NLINK
        if (StatX(handle, "", 0x1000, 4, status) != 0 || (BitConverter.ToUInt32(status) & 4) == 0)
            throw Unsafe();
        return BitConverter.ToUInt32(status, 16);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeList
    {
        public ushort BitmapCount,
            Reserved;
        public uint CommonAttributes,
            VolumeAttributes,
            DirectoryAttributes,
            FileAttributes,
            ForkAttributes;
    }

    [DllImport("libc", EntryPoint = "fgetattrlist", SetLastError = true)]
    private static extern int GetAttributes(
        SafeFileHandle handle,
        ref AttributeList attributes,
        [Out] byte[] buffer,
        nuint size,
        uint options
    );

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatX(
        SafeFileHandle handle,
        string path,
        int flags,
        uint mask,
        [Out] byte[] status
    );

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool GetStandardInfo(
        SafeFileHandle handle,
        int kind,
        [Out] byte[] info,
        uint size
    );

    private static KeyStorageException Unsafe() =>
        new(
            "Unsafe key path, type, owner or permissions. Restore private user-owned key directories (0700) and regular key files (0600), or explicitly remove an unreferenced orphan; Elblik will not repair or overwrite it."
        );

    private static IOException Failure()
    {
        var error = Marshal.GetLastPInvokeError();
        if (error == 2)
            return new DirectoryNotFoundException("Original key directory is missing.");
        return new KeyStorageException(
            "Cannot safely access the private key tree. Check its ownership, permissions and links; restore the original key or explicitly clean up an orphan."
        );
    }

    public void Dispose()
    {
        foreach (var handle in _directories.AsEnumerable().Reverse())
            handle.Dispose();
    }

    private static SafeFileHandle OpenDirectoryAt(int parent, string name)
    {
        var fd = OpenAtInt(parent, name, DirectoryFlags, 0);
        if (fd < 0)
            throw Failure();
        return new SafeFileHandle(fd, true);
    }

    private static SafeFileHandle OpenDirectoryAt(SafeFileHandle parent, string name)
    {
        var fd = OpenAtRaw(parent, name, DirectoryFlags, 0);
        if (fd < 0)
            throw Failure();
        return new SafeFileHandle(fd, true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int Inherit;
    }

    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateDirectoryW",
        CharSet = CharSet.Unicode,
        SetLastError = true
    )]
    private static extern bool CreateDirectory(string path, ref SecurityAttributes attributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeInfo
    {
        public uint Attributes,
            ReparseTag;
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAtRaw(SafeFileHandle parent, string path, int flags, int mode);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAtInt(int parent, string path, int flags, int mode);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAtMacArm64(
        SafeFileHandle parent,
        string path,
        int flags,
        nint padding3,
        nint padding4,
        nint padding5,
        nint padding6,
        nint padding7,
        int mode
    );

    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAt(SafeFileHandle parent, string path, int mode);

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAt(SafeFileHandle parent, string path, int flags);

    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateFileW",
        CharSet = CharSet.Unicode,
        SetLastError = true
    )]
    private static extern SafeFileHandle CreateFile(
        string path,
        uint access,
        uint share,
        IntPtr security,
        uint creation,
        uint flags,
        IntPtr template
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle,
        int kind,
        out AttributeInfo info,
        uint size
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle handle,
        int kind,
        byte[] info,
        uint size
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(SafeFileHandle handle);
}
