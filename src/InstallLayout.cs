using System;
using System.IO;
using Microsoft.Win32;

namespace Batool
{
    /// <summary>
    /// 安装位置约定：程序总是放在「所选文件夹 \ batool」里。
    /// 安装器、卸载器、主程序共用这一份规则。
    /// </summary>
    internal static class InstallLayout
    {
        internal const string MainExeName = "batool.exe";
        internal const string UninstallerName = "uninstall.exe";
        internal const string ProductFolderName = "batool";

        private const string SettingsKey = @"Software\batool";
        private const string InstallDirValue = "InstallDir";

        /// <summary>默认父目录：用户没选时，程序建在它下面的 batool 子目录里。</summary>
        internal static string DefaultParentDir
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
        }

        /// <summary>默认安装目录：%LOCALAPPDATA%\batool。</summary>
        internal static string DefaultDir
        {
            get { return Path.Combine(DefaultParentDir, ProductFolderName); }
        }

        /// <summary>上次安装的目录，没有记录返回 null。</summary>
        internal static string RememberedDir()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKey))
                {
                    if (key == null) return null;
                    string value = key.GetValue(InstallDirValue) as string;
                    return string.IsNullOrEmpty(value) ? null : value;
                }
            }
            catch
            {
                return null;
            }
        }

        internal static void SaveDir(string dir)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKey))
            {
                if (key == null) throw new InvalidOperationException("无法写入安装记录：" + SettingsKey);
                key.SetValue(InstallDirValue, dir, RegistryValueKind.String);
            }
        }

        internal static void ClearDir()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(SettingsKey, false); }
            catch { }
        }

        /// <summary>规范化：去引号、转绝对路径、去尾部分隔符；盘符根保持原样（D:\）。</summary>
        internal static string NormalizePath(string input)
        {
            string trimmed = (input == null ? string.Empty : input).Trim().Trim('"');
            if (trimmed.Length == 0) throw new ArgumentException("路径不能为空。");

            string full = Path.GetFullPath(trimmed);
            if (IsDriveRoot(full)) return full;

            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Length == 0) throw new ArgumentException("路径无效。");
            return full;
        }

        /// <summary>
        /// 由用户选的文件夹推导最终安装目录：
        /// 选 A → A\batool；已经是 A\batool → 不重复叠加；选 D:\ → D:\batool。
        /// </summary>
        internal static string ResolveInstallDir(string input)
        {
            string full = NormalizePath(input);
            if (IsDriveRoot(full)) return Path.Combine(full, ProductFolderName);

            string leaf = Path.GetFileName(full);
            if (string.Equals(leaf, ProductFolderName, StringComparison.OrdinalIgnoreCase)) return full;

            return Path.Combine(full, ProductFolderName);
        }

        internal static bool IsDriveRoot(string path)
        {
            try
            {
                string root = Path.GetPathRoot(path);
                return !string.IsNullOrEmpty(root) && string.Equals(path, root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>是否落在 Program Files / Windows 这类通常需要提权的目录。</summary>
        internal static bool IsLikelyProtected(string dir)
        {
            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System)
            };

            for (int i = 0; i < roots.Length; i++)
            {
                string root = roots[i];
                if (string.IsNullOrEmpty(root)) continue;
                if (dir.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
