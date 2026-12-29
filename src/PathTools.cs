using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Batool
{
    /// <summary>文件夹的一个直接子项（名称 + 是否目录）。</summary>
    internal sealed class PathEntry
    {
        internal readonly string Name;
        internal readonly bool IsDirectory;

        internal PathEntry(string name, bool isDirectory)
        {
            Name = name;
            IsDirectory = isDirectory;
        }
    }

    /// <summary>
    /// 组成流程用的路径工具：公共父目录、长路径前缀、文件夹名校验。
    /// 只用字符串取父目录/叶子名，避免 .NET Framework 在超长路径上抛异常。
    /// </summary>
    internal static class PathTools
    {
        private const uint FileAttributeDirectory = 0x10;
        private const uint FileAttributeReadOnly = 0x01;
        private const uint FileAttributeReparsePoint = 0x400;
        private const uint InvalidFileAttributes = 0xFFFFFFFF;
        private const uint ReparseTagMountPoint = 0xA0000003;
        private const uint ReparseTagSymlink = 0xA000000C;
        private const int ErrorAlreadyExists = 183;
        private const int ErrorFileNotFound = 2;
        private const int ErrorNoMoreFiles = 18;

        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATAW
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        // .NET Framework 4.8 的旧路径处理会拒绝 \\?\，这里直接用 Win32 API 处理长路径。
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributesW(string fileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectoryW(string pathName, IntPtr securityAttributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileExW(string existingFileName, string newFileName, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool RemoveDirectoryW(string pathName);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint SetFileAttributesW(string fileName, uint fileAttributes);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string fileName, out WIN32_FIND_DATAW findFileData);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FindNextFileW(IntPtr findFileHandle, out WIN32_FIND_DATAW findFileData);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FindClose(IntPtr findFileHandle);

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        /// <summary>去引号、去 \\?\ 前缀、统一反斜杠、去掉尾部（盘符根/共享根除外）的分隔符。</summary>
        internal static string CleanInput(string raw)
        {
            if (raw == null) return string.Empty;
            string s = raw.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"') s = s.Substring(1, s.Length - 2).Trim();
            if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s.Substring(8);
            else if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s.Substring(4);
            s = s.Replace('/', '\\');
            if (s.Length > 3) s = s.TrimEnd('\\');
            return s;
        }

        internal static bool IsDriveRoot(string path)
        {
            string p = CleanInput(path);
            return p.Length == 3 && p[1] == ':' && p[2] == '\\';
        }

        /// <summary>\\server\share 这种网络共享根不能作为被移动项。</summary>
        internal static bool IsUncShareRoot(string path)
        {
            string p = CleanInput(path);
            if (!p.StartsWith(@"\\", StringComparison.Ordinal)) return false;

            string[] parts = p.Substring(2).Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length <= 2;
        }

        /// <summary>字符串级取父目录：D:\a → D:\；\\srv\share\a → \\srv\share。</summary>
        internal static string ParentOf(string path)
        {
            string p = CleanInput(path);
            if (p.Length == 0) return string.Empty;

            p = p.TrimEnd('\\');
            if (p.Length == 0) return "\\";

            int index = p.LastIndexOf('\\');
            if (index < 0) return string.Empty;
            if (index == 0) return "\\";
            if (index == 2 && p.Length > 2 && p[1] == ':') return p.Substring(0, 3);
            return p.Substring(0, index);
        }

        internal static string LeafOf(string path)
        {
            string p = CleanInput(path).TrimEnd('\\');
            int index = p.LastIndexOf('\\');
            return index < 0 ? p : p.Substring(index + 1);
        }

        internal static string Combine(string parent, string name)
        {
            string p = CleanInput(parent);
            if (p.Length == 3 && p[1] == ':' && p[2] == '\\') return p + name;
            return p.TrimEnd('\\') + "\\" + name;
        }

        /// <summary>给 Win32 文件 API 加 \\?\（或 \\?\UNC\）前缀，突破 260 字符限制。</summary>
        internal static string Extended(string path)
        {
            string p = CleanInput(path);
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }

        internal static bool DirectoryExists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            uint attributes = Attributes(path);
            return attributes != InvalidFileAttributes && (attributes & FileAttributeDirectory) != 0;
        }

        internal static bool FileExists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            uint attributes = Attributes(path);
            return attributes != InvalidFileAttributes && (attributes & FileAttributeDirectory) == 0;
        }

        internal static bool Exists(string path)
        {
            return DirectoryExists(path) || FileExists(path);
        }

        private static uint Attributes(string path)
        {
            try { return GetFileAttributesW(Extended(path)); }
            catch { return InvalidFileAttributes; }
        }

        /// <summary>新建文件夹；已存在同名文件夹时视为成功。</summary>
        internal static void CreateDirectory(string path)
        {
            string extended = Extended(path);
            if (CreateDirectoryW(extended, IntPtr.Zero)) return;

            int error = Marshal.GetLastWin32Error();
            if (error == ErrorAlreadyExists && DirectoryExists(path)) return;
            throw new Win32Exception(error);
        }

        /// <summary>同卷移动文件、文件夹或链接本身；目标已存在时抛出。</summary>
        internal static void Move(string source, string target)
        {
            if (!MoveFileExW(Extended(source), Extended(target), 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        /// <summary>只删空目录；非空或失败返回 false。</summary>
        internal static bool DeleteEmptyDirectory(string path)
        {
            if (!DirectoryExists(path)) return false;
            try
            {
                if (RemoveDirectoryW(Extended(path))) return true;
                // 个别文件系统会因只读属性拒绝删除；去掉只读位后重试一次（其余属性保持不变）
                uint attributes = Attributes(path);
                if (attributes != InvalidFileAttributes && (attributes & FileAttributeReadOnly) != 0)
                {
                    SetFileAttributesW(Extended(path), attributes & ~FileAttributeReadOnly);
                    return RemoveDirectoryW(Extended(path));
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>列出文件夹的直接子项（不含 . 和 ..），支持长路径。</summary>
        internal static List<PathEntry> ListChildren(string folder)
        {
            List<PathEntry> result = new List<PathEntry>();
            string pattern = Extended(folder).TrimEnd('\\') + "\\*";
            WIN32_FIND_DATAW data;
            IntPtr handle = FindFirstFileW(pattern, out data);
            if (handle == InvalidHandleValue)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == ErrorFileNotFound || error == ErrorNoMoreFiles) return result;
                throw new Win32Exception(error);
            }

            try
            {
                do
                {
                    string name = data.cFileName;
                    if (name == "." || name == "..") continue;
                    bool isDirectory = (data.dwFileAttributes & FileAttributeDirectory) != 0;
                    result.Add(new PathEntry(name, isDirectory));
                }
                while (FindNextFileW(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
            return result;
        }

        /// <summary>是否为符号链接或目录联接点（只应移动链接本身，不能拆开当普通文件夹）。</summary>
        internal static bool IsReparseLink(string path)
        {
            uint attributes = Attributes(path);
            if (attributes == InvalidFileAttributes || (attributes & FileAttributeReparsePoint) == 0) return false;

            WIN32_FIND_DATAW data;
            IntPtr handle = FindFirstFileW(Extended(path), out data);
            if (handle == InvalidHandleValue) return false;
            try
            {
                return data.dwReserved0 == ReparseTagMountPoint || data.dwReserved0 == ReparseTagSymlink;
            }
            finally
            {
                FindClose(handle);
            }
        }

        /// <summary>
        /// 解散时的同名冲突命名：name (文件夹名).ext；仍冲突则 name (文件夹名) (2).ext，以此类推。
        /// 文件夹不拆扩展名（v1.2 → v1.2 (文件夹名)）。reserved 是预览时模拟已占用的完整路径，可为 null。
        /// </summary>
        internal static string UniqueDissolveName(string parent, string leaf, bool isDirectory, string folderName, HashSet<string> reserved)
        {
            return MakeUniqueName(leaf, isDirectory, folderName, delegate(string name)
            {
                return IsTaken(parent, name, reserved);
            });
        }

        /// <summary>
        /// 合并时的同名冲突命名：规则同解散，但只看传入的已占用名称集合
        /// （新文件夹还没创建时用它做预览，不访问磁盘）。
        /// </summary>
        internal static string UniqueNameInSet(string leaf, bool isDirectory, string folderName, HashSet<string> taken)
        {
            return MakeUniqueName(leaf, isDirectory, folderName, delegate(string name)
            {
                return taken != null && taken.Contains(name);
            });
        }

        private static string MakeUniqueName(string leaf, bool isDirectory, string folderName, Predicate<string> isTaken)
        {
            if (!isTaken(leaf)) return leaf;

            string stem = leaf;
            string extension = string.Empty;
            if (!isDirectory)
            {
                int dot = leaf.LastIndexOf('.');
                if (dot > 0)
                {
                    stem = leaf.Substring(0, dot);
                    extension = leaf.Substring(dot);
                }
            }

            string tag = " (" + folderName + ")";
            for (int n = 1; n < 10000; n++)
            {
                string tail = n == 1 ? tag : tag + " (" + n + ")";
                string candidate = ComposeLimited(stem, tail, extension);
                if (!isTaken(candidate)) return candidate;
            }
            return ComposeLimited(stem, tag, extension);
        }

        private static bool IsTaken(string parent, string name, HashSet<string> reserved)
        {
            string full = Combine(parent, name);
            if (Exists(full)) return true;
            return reserved != null && reserved.Contains(full);
        }

        /// <summary>拼出完整名称；超过 255 个字符时只截短原名部分，保留后缀和扩展名。</summary>
        private static string ComposeLimited(string stem, string tail, string extension)
        {
            int room = 255 - tail.Length - extension.Length;
            if (room < 1)
            {
                string whole = stem + tail + extension;
                return whole.Length > 255 ? whole.Substring(0, 255) : whole;
            }
            string head = stem;
            if (head.Length > room)
            {
                head = head.Substring(0, room).TrimEnd(' ', '.');
            }
            return head + tail + extension;
        }

        /// <summary>所有选中项必须同属一个父目录；否则无法“就地新建文件夹装进去”。</summary>
        internal static string CommonParent(List<string> paths, out string error)
        {
            error = null;
            if (paths == null || paths.Count == 0)
            {
                error = "没有选中任何项目。";
                return null;
            }

            string parent = null;
            for (int i = 0; i < paths.Count; i++)
            {
                string p = CleanInput(paths[i]);
                if (p.Length == 0) continue;

                if (IsDriveRoot(p))
                {
                    error = "不能把驱动器根目录移入新文件夹：\r\n" + p;
                    return null;
                }
                if (IsUncShareRoot(p))
                {
                    error = "不能把网络共享根目录移入新文件夹：\r\n" + p;
                    return null;
                }
                if (!DirectoryExists(p) && !FileExists(p))
                {
                    error = "选中项已不存在或无法访问：\r\n" + p;
                    return null;
                }

                string par = ParentOf(p);
                if (par.Length == 0)
                {
                    error = "无法确定选中项所在的文件夹：\r\n" + p;
                    return null;
                }

                if (parent == null)
                {
                    parent = par;
                }
                else if (!string.Equals(parent, par, StringComparison.OrdinalIgnoreCase))
                {
                    error = "选中的项目不在同一个文件夹里，无法组成：\r\n" + parent + "\r\n" + par;
                    return null;
                }
            }

            if (parent == null)
            {
                error = "没有选中任何项目。";
                return null;
            }
            return parent;
        }

        /// <summary>在父目录里找一个不存在的名字：base、base (2)、base (3)…</summary>
        internal static string UniqueName(string parent, string baseName)
        {
            for (int n = 1; n < 10000; n++)
            {
                string candidate = n == 1 ? baseName : baseName + " (" + n + ")";
                if (!Exists(Combine(parent, candidate))) return candidate;
            }
            return baseName;
        }

        /// <summary>文件夹名校验；返回 false 时 error 是可直接显示在弹窗里的中文原因。</summary>
        internal static bool ValidateName(string name, out string error)
        {
            error = null;
            if (name == null || name.Length == 0)
            {
                error = "请输入文件夹名。";
                return false;
            }
            if (name != name.Trim())
            {
                error = "名称首尾不能有空格。";
                return false;
            }
            if (name == "." || name == "..")
            {
                error = "名称不能是 . 或 ..";
                return false;
            }
            if (name.Length > 255)
            {
                error = "名称过长，最多 255 个字符。";
                return false;
            }
            if (name[name.Length - 1] == '.')
            {
                error = "名称不能以句点结尾。";
                return false;
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < name.Length; i++)
            {
                if (Array.IndexOf(invalid, name[i]) >= 0)
                {
                    error = "名称不能包含下列字符：\\ / : * ? \" < > |";
                    return false;
                }
            }

            string stem = name;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem.Substring(0, dot);
            if (ReservedNames.Contains(stem))
            {
                error = "“" + stem + "”是 Windows 保留名称，请换一个。";
                return false;
            }

            return true;
        }
    }
}
