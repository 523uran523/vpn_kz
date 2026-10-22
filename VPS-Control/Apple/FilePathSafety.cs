using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KzVpn
{
    // Public release files only. Private configuration must keep its stricter
    // all-reparse-point rejection and ACL checks in VkRuntime.RequirePrivate.
    // A cloud placeholder is not a name-surrogate junction/symlink. Accept only
    // the documented Cloud Files tag family, never all Microsoft reparse tags.
    // This is a read-only path check, NOT a lifetime lock: callers must retain
    // their pinned file/hash handles while a privileged component is in use.
    // Microsoft MS-FSCC 2.1.2.1 and FILE_ATTRIBUTE_TAG_INFO are the tag sources.
    internal static class FilePathSafety
    {
        private const uint DirectoryAttribute = 0x10, ReparseAttribute = 0x400;
        private const uint CloudTag = 0x9000001A, CloudVariantMask = 0x0000F000;
        private const uint NameSurrogate = 0x20000000;
        private const uint MetadataOnly = 0, ShareAll = 7, OpenExisting = 3;
        private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
        private const int FileAttributeTagInfo = 9;

        internal static void RequireRegular(string path)
        {
            path = PathRules.Normalize(path);
            if (path.Length == 0 || !File.Exists(path)) Fail("file-unavailable", 0);
            var parts = new List<string>();
            for (string part = path; !String.IsNullOrEmpty(part); part = Path.GetDirectoryName(part)) parts.Add(part);
            // Check parents before opening a descendant, never intentionally follow
            // a known surrogate. A subsequent image hash/lock remains mandatory.
            for (int i = parts.Count - 1; i >= 0; --i)
            {
                uint attributes = (uint)File.GetAttributes(parts[i]);
                bool directory = (attributes & DirectoryAttribute) != 0;
                if (directory != (i != 0)) Fail("path-type", 0);
                if ((attributes & ReparseAttribute) != 0)
                {
                    TagInfo info = ReadTag(parts[i]);
                    // If the attribute changed while opening the handle, require a
                    // retry rather than guessing about the now-different object.
                    if ((info.Attributes & ReparseAttribute) == 0 ||
                        ((info.Attributes & DirectoryAttribute) != 0) != directory) Fail("path-changed", 0);
                    if (!Allowed(info.Attributes, info.Tag)) Fail("path-reparse", 0);
                }
            }
        }

        private static bool Allowed(uint attributes, uint tag)
        {
            // ReparseTag is undefined/ignored when the attribute bit is absent.
            if ((attributes & ReparseAttribute) == 0) return true;
            return (tag & NameSurrogate) == 0 && (tag & ~CloudVariantMask) == CloudTag;
        }

        private static TagInfo ReadTag(string path)
        {
            // OPEN_REPARSE_POINT inspects the object itself, rather than its target.
            // BACKUP_SEMANTICS is required to open directory handles; no backup
            // privilege or write/delete access is requested. Zero desired access
            // is sufficient for metadata queries even where data read is denied.
            // Metadata-only handles
            // do not read or hydrate a placeholder's payload.
            using (SafeFileHandle handle = CreateFileW(path, MetadataOnly, ShareAll, IntPtr.Zero,
                OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero))
            {
                if (handle.IsInvalid) Fail("path-open", Marshal.GetLastWin32Error());
                TagInfo info;
                if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out info, (uint)Marshal.SizeOf(typeof(TagInfo))))
                    Fail("path-attributes", Marshal.GetLastWin32Error());
                return info;
            }
        }

        private static void Fail(string code, int native)
        { throw new InvalidOperationException("Public file path: " + code + " (" + native.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")."); }

        // Pure logic/layout checks: no filesystem, handles, payload reads or WFP.
        internal static int CheckOffline()
        {
            int count = 0;
            Check(Marshal.SizeOf(typeof(TagInfo)) == 8, ref count);
            Check(Allowed(0, 0), ref count);
            Check(Allowed(DirectoryAttribute, 0xA0000003), ref count);
            for (uint variant = 0; variant < 16; ++variant)
            {
                uint tag = CloudTag | (variant << 12);
                Check(Allowed(ReparseAttribute, tag), ref count);
                Check(Allowed(ReparseAttribute | DirectoryAttribute, tag), ref count);
                Check(!Allowed(ReparseAttribute, tag | NameSurrogate), ref count);
            }
            // Junction, symlink, WSL symlink, AppExeclink, old/unused OneDrive,
            // legacy placeholder, ProjFS, WCI, WOF and unknown tags stay rejected.
            foreach (uint tag in new uint[] { 0, 0xA0000003, 0xA000000C, 0xA000001D,
                0x8000001B, 0x80000021, 0x80000015, 0x9000001C, 0x90001018,
                0x80000017, 0x9001001A, 0x9000001B, 0x1000001A, 0x90000000 })
                Check(!Allowed(ReparseAttribute, tag), ref count);
            return count;
        }

        private static void Check(bool value, ref int count)
        { if (!value) Fail("offline-case-" + count, 0); ++count; }

        [StructLayout(LayoutKind.Sequential)] private struct TagInfo { internal uint Attributes, Tag; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint desiredAccess, uint shareMode,
            IntPtr security, uint creationDisposition, uint flagsAndAttributes, IntPtr template);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
            out TagInfo information, uint bufferSize);
    }
}
