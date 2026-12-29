using System;
using Microsoft.Win32;

namespace Batool
{
    /// <summary>右键菜单的注册与移除，安装器和主程序共用同一份定义。</summary>
    internal static class ShellVerbs
    {
        internal const string VerbKeyName = "batool.ListSelected";
        internal const string DisplayName = "列出选中项";

        // 第一列 = 注册表键路径；第二列 = 传给 exe 的占位符
        private static readonly string[][] Targets = new string[][]
        {
            new string[] { @"Software\Classes\*\shell\" + VerbKeyName, "%1" },
            new string[] { @"Software\Classes\Directory\shell\" + VerbKeyName, "%1" },
            new string[] { @"Software\Classes\Directory\Background\shell\" + VerbKeyName, "%V" },
            new string[] { @"Software\Classes\Drive\shell\" + VerbKeyName, "%1" }
        };

        // 旧版本（程序名 CtxList）留下的菜单项，安装/卸载时一并清掉，避免出现两个「列出选中项」
        private static readonly string[] LegacyKeys = new string[]
        {
            @"Software\Classes\*\shell\CtxList.ListSelected",
            @"Software\Classes\Directory\shell\CtxList.ListSelected",
            @"Software\Classes\Directory\Background\shell\CtxList.ListSelected",
            @"Software\Classes\Drive\shell\CtxList.ListSelected"
        };

        /// <summary>把 4 个菜单项全部指向指定 exe。</summary>
        internal static void Write(string exePath)
        {
            RemoveLegacy();

            for (int i = 0; i < Targets.Length; i++)
            {
                string keyPath = Targets[i][0];
                string token = Targets[i][1];

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(keyPath))
                {
                    if (key == null) throw new InvalidOperationException("无法创建注册表项：" + keyPath);
                    key.SetValue(null, DisplayName);
                    key.SetValue("Icon", "\"" + exePath + "\",0");

                    using (RegistryKey cmd = key.CreateSubKey("command"))
                    {
                        if (cmd == null) throw new InvalidOperationException("无法创建 command 项：" + keyPath);
                        cmd.SetValue(null, "\"" + exePath + "\" \"" + token + "\"");
                    }
                }
            }
            Native.NotifyShell();
        }

        /// <summary>删掉 4 个菜单项，返回实际删掉的个数。</summary>
        internal static int Remove()
        {
            int removed = 0;
            RemoveLegacy();

            for (int i = 0; i < Targets.Length; i++)
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Targets[i][0]))
                    {
                        if (key != null) removed++;
                    }
                    Registry.CurrentUser.DeleteSubKeyTree(Targets[i][0], false);
                }
                catch
                {
                    // 单个键失败不影响其余
                }
            }
            Native.NotifyShell();
            return removed;
        }

        private static void RemoveLegacy()
        {
            for (int i = 0; i < LegacyKeys.Length; i++)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(LegacyKeys[i], false); }
                catch { }
            }
        }
    }
}
