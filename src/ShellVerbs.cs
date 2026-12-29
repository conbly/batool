using System;
using Microsoft.Win32;

namespace Batool
{
    /// <summary>
    /// 右键菜单的注册与移除，安装器和主程序共用同一份定义。
    /// 菜单形态：右键 → batool 子菜单 → 组成新文件夹 / 合并文件夹 / 解散文件夹。
    /// </summary>
    internal static class ShellVerbs
    {
        internal const string MenuKeyName = "batool.Menu";
        internal const string ComposeKeyName = "batool.Compose";
        internal const string MergeKeyName = "batool.Merge";
        internal const string DissolveKeyName = "batool.Dissolve";
        internal const string MenuDisplayName = "batool";
        internal const string ComposeDisplayName = "组成新文件夹…";
        internal const string MergeDisplayName = "合并文件夹…";
        internal const string DissolveDisplayName = "解散文件夹…";

        // 命令行参数由安装器/卸载器与主程序共用（安装器不编译 Program.cs）
        internal const string CmdCompose = "compose";
        internal const string CmdMerge = "merge";
        internal const string CmdDissolve = "dissolve";

        // 第一列 = 类型键前缀；第二列 = 传给 exe 的占位符；第三列 = 可用命令（逗号分隔）
        // 新版只在文件和文件夹上挂菜单；Background / Drive 保留空命令行，仅用于升级时清理旧键。
        // 合并 / 解散只对文件夹有意义：* 是纯文件，Build 只挂组成。
        private static readonly string[][] Targets = new string[][]
        {
            new string[] { @"Software\Classes\*\shell\", "%1", "compose" },
            new string[] { @"Software\Classes\Directory\shell\", "%1", "compose,merge,dissolve" },
            new string[] { @"Software\Classes\Directory\Background\shell\", "%V", string.Empty },
            new string[] { @"Software\Classes\Drive\shell\", "%1", string.Empty }
        };

        // 旧版本留下的平铺菜单项，安装/卸载时一并清掉
        private static readonly string[] LegacySuffixes = new string[]
        {
            "batool.ListSelected",
            "CtxList.ListSelected"
        };

        /// <summary>把 4 个位置写成 batool 子菜单，子项指向指定 exe。</summary>
        internal static void Write(string exePath)
        {
            RemoveLegacy();
            DeleteMenuTrees();

            for (int i = 0; i < Targets.Length; i++)
            {
                string keyPath = Targets[i][0] + MenuKeyName;
                string token = Targets[i][1];
                if (Targets[i][2].Length == 0) continue;
                string commands = "," + Targets[i][2] + ",";

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(keyPath))
                {
                    if (key == null) throw new InvalidOperationException("无法创建注册表项：" + keyPath);

                    // SubCommands 为空串：告诉 shell 用子键里的命令，而不是直接执行本键
                    key.SetValue("MUIVerb", MenuDisplayName);
                    key.SetValue("SubCommands", string.Empty, RegistryValueKind.String);
                    key.SetValue("Icon", "\"" + exePath + "\",0");
                    // 默认 Document 模型超过 15 项会被资源管理器隐藏；Player 允许最多 100 项
                    key.SetValue("MultiSelectModel", "Player", RegistryValueKind.String);

                    if (commands.IndexOf(",compose,", StringComparison.Ordinal) >= 0)
                    {
                        WriteChild(key, ComposeKeyName, ComposeDisplayName, CmdCompose, exePath, token);
                    }
                    if (commands.IndexOf(",dissolve,", StringComparison.Ordinal) >= 0)
                    {
                        WriteChild(key, DissolveKeyName, DissolveDisplayName, CmdDissolve, exePath, token);
                    }
                    if (commands.IndexOf(",merge,", StringComparison.Ordinal) >= 0)
                    {
                        WriteChild(key, MergeKeyName, MergeDisplayName, CmdMerge, exePath, token);
                    }
                }
            }
            Native.NotifyShell();
        }

        /// <summary>先删掉旧的 batool.Menu 整棵树，避免旧版本多出来的子命令残留。</summary>
        private static void DeleteMenuTrees()
        {
            for (int i = 0; i < Targets.Length; i++)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(Targets[i][0] + MenuKeyName, false); }
                catch { }
            }
        }

        private static void WriteChild(RegistryKey parent, string keyName, string display, string command, string exePath, string token)
        {
            using (RegistryKey child = parent.CreateSubKey(@"shell\" + keyName))
            {
                if (child == null) throw new InvalidOperationException("无法创建子菜单项：" + keyName);
                child.SetValue(null, display);
                child.SetValue("Icon", "\"" + exePath + "\",0");
                child.SetValue("MultiSelectModel", "Player", RegistryValueKind.String);

                using (RegistryKey cmd = child.CreateSubKey("command"))
                {
                    if (cmd == null) throw new InvalidOperationException("无法创建 command 项：" + keyName);
                    cmd.SetValue(null, "\"" + exePath + "\" --cmd " + command + " \"" + token + "\"");
                }
            }
        }

        /// <summary>删掉 4 个菜单树，返回实际存在的菜单根个数。</summary>
        internal static int Remove()
        {
            int removed = 0;
            RemoveLegacy();

            for (int i = 0; i < Targets.Length; i++)
            {
                string keyPath = Targets[i][0] + MenuKeyName;
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath))
                    {
                        if (key != null) removed++;
                    }
                    Registry.CurrentUser.DeleteSubKeyTree(keyPath, false);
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
            for (int i = 0; i < Targets.Length; i++)
            {
                for (int j = 0; j < LegacySuffixes.Length; j++)
                {
                    try { Registry.CurrentUser.DeleteSubKeyTree(Targets[i][0] + LegacySuffixes[j], false); }
                    catch { }
                }
            }
        }
    }
}
