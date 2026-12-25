using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;

namespace PSychic;

internal static class LocalVolume
{
    // Only accept physical local volume names. In particular do not follow SUBST or redirectors.
    internal static string? Device(string drive)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const string prefix = @"\Device\HarddiskVolume";
        // A volume number is a DWORD. QueryDosDevice terminates the result list with two NULs.
        var target = new char[prefix.Length + uint.MaxValue.ToString().Length + 2];
        uint n = QueryDosDeviceW(drive, target, (uint)target.Length);
        if (n == 0) return null;
        var name = new string(target, 0, (int)n).TrimEnd('\0');
        return name.StartsWith(prefix, StringComparison.Ordinal) &&
            uint.TryParse(name.AsSpan(prefix.Length), out _) && new DriveInfo(drive).DriveType == DriveType.Fixed
            ? name : null;
    }

    // NtOpenFile cannot create files. OBJ_DONT_REPARSE applies to the entire path, including
    // ancestors that could have changed since the last check. FILE_OPEN_NO_RECALL prevents recall.
    internal static SafeFileHandle? Open(string name, bool data, out bool missing, bool control = false)
    {
        const uint caseInsensitive = 0x40, dontReparse = 0x1000;
        const uint synchronize = 0x100000, readAttributes = 0x80, readControl = 0x20000, readDataOrList = 1;
        const uint synchronous = 0x20, openReparsePoint = 0x200000, noRecall = 0x400000;
        missing = false;
        if (name.Length >= ushort.MaxValue / sizeof(char)) return null;
        var text = new UnicodeString
        {
            Length = (ushort)(name.Length * sizeof(char)),
            MaximumLength = (ushort)((name.Length + 1) * sizeof(char)),
            Buffer = Marshal.StringToHGlobalUni(name)
        };
        try
        {
            var attributes = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                Attributes = caseInsensitive | dontReparse,
                ObjectName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>())
            };
            try
            {
                Marshal.StructureToPtr(text, attributes.ObjectName, false);
                uint status = NtOpenFile(out var handle,
                    synchronize | readAttributes | (data ? readDataOrList : 0) | (control ? readControl : 0),
                    ref attributes, out _, FileShare.Read | FileShare.Write | FileShare.Delete,
                    synchronous | openReparsePoint | noRecall);
                if (status == 0) return handle;
                missing = status == 0xC0000034; // STATUS_OBJECT_NAME_NOT_FOUND, not access denied.
                handle.Dispose();
                return null;
            }
            finally { Marshal.FreeHGlobal(attributes.ObjectName); }
        }
        finally { Marshal.FreeHGlobal(text.Buffer); }
    }

    internal static (string Owner, string Permissions)? Acl(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const uint owner = 0x1, dacl = 0x4;
        int status = GetSecurityInfo(handle, 1, owner | dacl, out _, out _, out _, out _, out nint descriptor);
        if (status != 0 || descriptor == 0) return null;
        try
        {
            int length = GetSecurityDescriptorLength(descriptor);
            if (length <= 0) return null;
            var bytes = new byte[length];
            Marshal.Copy(descriptor, bytes, 0, length);
            var security = new RawSecurityDescriptor(bytes, 0);
            string ownerSid = security.Owner?.Value ?? "";
            var permissions = new List<string>();
            if (security.DiscretionaryAcl is not { } acl) return (ownerSid, "Null DACL");
            foreach (GenericAce ace in acl)
            {
                if (ace is not KnownAce known) return null;
                string rights = known.AccessMask == 0 ? "None" : ((FileSystemRights)known.AccessMask).ToString();
                permissions.Add($"{known.SecurityIdentifier.Value}:{known.AceType}:{rights}");
            }
            return (ownerSid, permissions.Count == 0 ? "Empty DACL" : string.Join("; ", permissions));
        }
        finally { LocalFree(descriptor); }
    }

    internal static string? JunctionTarget(SafeFileHandle handle)
    {
        // FSCTL_GET_REPARSE_POINT on the no-follow handle, never a path-based link lookup.
        const uint getReparsePoint = 0x900A8;
        var data = new byte[16 * 1024]; // MAXIMUM_REPARSE_DATA_BUFFER_SIZE
        return DeviceIoControl(handle, getReparsePoint, 0, 0, data, (uint)data.Length, out uint bytes, 0)
            ? ParseJunction(data.AsSpan(0, (int)bytes)) : null;
    }

    internal static string? ParseJunction(ReadOnlySpan<byte> data)
    {
        const uint mountPoint = 0xA0000003;
        if (data.Length < 16 || BitConverter.ToUInt32(data) != mountPoint ||
            BitConverter.ToUInt16(data[4..]) + 8 != data.Length) return null;

        // MountPointReparseBuffer stores byte offsets relative to PathBuffer. The print name
        // is optional and may differ from the substitute name Windows actually uses.
        int start = 16 + BitConverter.ToUInt16(data[8..]);
        int length = BitConverter.ToUInt16(data[10..]);
        if (start % 2 != 0 || length % 2 != 0 || start + length > data.Length) return null;
        var name = MemoryMarshal.Cast<byte, char>(data.Slice(start, length));
        return name.StartsWith(@"\??\", StringComparison.Ordinal) &&
            name.Length >= 7 && char.IsAsciiLetter(name[4]) && name[5] == ':' && name[6] == '\\'
            ? new string(name[4..]) : null;
    }

    internal static IEnumerable<(string Name, FileAttributes Attributes, long Bytes, long LastWrite)> Entries(SafeFileHandle handle)
    {
        // FILE_FULL_DIR_INFO: fixed 68-byte header plus a Windows component (up to 255 UTF-16 units).
        // One page holds several records and always fits the longest component.
        var buffer = new byte[Environment.SystemPageSize];
        while (GetFileInformationByHandleEx(handle, 14, buffer, (uint)buffer.Length))
        {
            int at = 0;
            while (true)
            {
                int next = BitConverter.ToInt32(buffer, at);
                int length = BitConverter.ToInt32(buffer, at + 60);
                var name = Encoding.Unicode.GetString(buffer, at + 68, length);
                if (name is not ("." or ".."))
                    yield return (name, (FileAttributes)BitConverter.ToUInt32(buffer, at + 56),
                        BitConverter.ToInt64(buffer, at + 40), BitConverter.ToInt64(buffer, at + 24));
                if (next == 0) break;
                at += next;
            }
        }
        if (Marshal.GetLastPInvokeError() is not (18 or 2)) throw new IOException("Directory enumeration failed.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        internal ushort Length, MaximumLength;
        internal nint Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        internal int Length;
        internal nint RootDirectory, ObjectName;
        internal uint Attributes;
        internal nint SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus
    {
        internal nint Status, Information;
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtOpenFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes,
        out IoStatus status, FileShare share, uint options);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string drive, [Out] char[] target, uint length);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, nint input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind,
        [Out] byte[] buffer, uint length);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int GetSecurityInfo(SafeFileHandle handle, uint objectType, uint securityInformation,
        out nint owner, out nint group, out nint discretionaryAcl, out nint systemAcl, out nint securityDescriptor);

    [DllImport("advapi32.dll")]
    private static extern int GetSecurityDescriptorLength(nint securityDescriptor);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
