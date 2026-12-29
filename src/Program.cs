using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Batool
{
    /// <summary>
    /// 右键菜单的实际执行体：把本进程收到的「命令 + 路径」落盘，再选出一个实例统一处理。
    /// 无任何第三方依赖，仅 mscorlib + System + System.Windows.Forms。
    /// </summary>
    internal static class Program
    {
        internal static readonly string DataDir = Path.Combine(Path.GetTempPath(), "batool");
        internal static readonly string QueueDir = Path.Combine(DataDir, "q");

        // 旧版「列出选中项」的命令值：只用于识别过期注册表/队列并提示升级。
        internal const string CmdLegacyShow = "show";
        internal const string CmdCompose = ShellVerbs.CmdCompose;
        internal const string CmdMerge = ShellVerbs.CmdMerge;
        internal const string CmdDissolve = ShellVerbs.CmdDissolve;
        internal const int MaxSelected = 100;

        internal sealed class QueuedItem
        {
            internal readonly string Command;
            internal readonly string Path;

            internal QueuedItem(string command, string path)
            {
                Command = command;
                Path = path;
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            bool noUi = false;
            bool showVersion = false;
            string shotPath = null;
            string command = string.Empty;
            List<string> items = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (Is(a, "--no-ui")) { noUi = true; continue; }
                if (Is(a, "--version")) { showVersion = true; continue; }
                if (Is(a, "--shot"))
                {
                    if (i + 1 < args.Length) shotPath = args[++i];
                    continue;
                }
                if (Is(a, "--cmd"))
                {
                    if (i + 1 < args.Length) command = NormalizeCommand(args[++i]);
                    continue;
                }
                if (a.Length > 2 && a[0] == '-' && a[1] == '-') continue;
                items.Add(a);
            }

            if (showVersion)
            {
                MessageBox.Show("batool " + AppVersion.Display, "batool", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            // 旧版注册表不带 --cmd，只有路径；识别出来给出“功能已移除”的提示
            if (command.Length == 0 && items.Count > 0) command = CmdLegacyShow;

            // 关键：先把本进程收到的路径落盘，再去抢"唯一弹窗者"的身份。
            for (int i = 0; i < items.Count; i++) Enqueue(command, items[i]);
            return RunCollector(noUi, shotPath);
        }

        private static bool Is(string value, string expect)
        {
            return string.Equals(value, expect, StringComparison.OrdinalIgnoreCase);
        }

        internal static string NormalizeCommand(string raw)
        {
            string value = (raw == null ? string.Empty : raw).Trim().ToLowerInvariant();
            if (value == CmdMerge || value == CmdCompose || value == CmdDissolve) return value;
            if (value == CmdLegacyShow) return CmdLegacyShow;
            return string.Empty;
        }

        // ---------- 收集队列：一个路径一个文件，避免并发写同一文件 ----------

        private static void Enqueue(string command, string raw)
        {
            try
            {
                string path = Clean(raw);
                if (path.Length == 0) return;
                Directory.CreateDirectory(QueueDir);
                string file = Path.Combine(QueueDir, Guid.NewGuid().ToString("N") + ".item");
                File.WriteAllText(file, command + "\n" + path, new UTF8Encoding(false));
            }
            catch
            {
                // 队列写失败不应阻断其它实例
            }
        }

        /// <summary>读出全部排队项；兼容旧格式（纯路径 = show）。</summary>
        internal static List<QueuedItem> Drain()
        {
            List<QueuedItem> result = new List<QueuedItem>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(QueueDir)) return result;
                string[] files = Directory.GetFiles(QueueDir, "*.item");
                for (int i = 0; i < files.Length; i++)
                {
                    string text = null;
                    for (int attempt = 0; attempt < 3 && text == null; attempt++)
                    {
                        try { text = File.ReadAllText(files[i], new UTF8Encoding(false)); }
                        catch { Thread.Sleep(20); }
                    }
                    if (text == null) continue;
                    try { File.Delete(files[i]); } catch { }
                    text = Clean(text);
                    if (text.Length == 0) continue;

                    string command = string.Empty;
                    string path = text;
                    int split = text.IndexOf('\n');
                    if (split > 0)
                    {
                        string head = text.Substring(0, split).Trim().ToLowerInvariant();
                        if (IsKnownCommand(head))
                        {
                            command = head;
                            path = Clean(text.Substring(split + 1));
                        }
                    }
                    if (path.Length == 0) continue;

                    string key = command + "\0" + path;
                    if (!seen.Add(key)) continue;
                    result.Add(new QueuedItem(command, path));
                }
            }
            catch
            {
            }
            return result;
        }

        /// <summary>只取某一命令的路径；其余命令的排队项按“混合命令”忽略。</summary>
        internal static List<string> DrainPaths(string command)
        {
            List<QueuedItem> all = Drain();
            List<string> paths = new List<string>();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Command == command) paths.Add(all[i].Path);
            }
            return paths;
        }

        /// <summary>超量中断后清掉排队文件，避免下一次启动误处理。</summary>
        internal static void DiscardQueue()
        {
            try
            {
                if (!Directory.Exists(QueueDir)) return;
                string[] files = Directory.GetFiles(QueueDir, "*.item");
                for (int i = 0; i < files.Length; i++)
                {
                    try { File.Delete(files[i]); } catch { }
                }
            }
            catch
            {
            }
        }

        private static bool IsKnownCommand(string command)
        {
            return command == CmdLegacyShow || command == CmdCompose || command == CmdMerge || command == CmdDissolve;
        }

        private static int CountQueue()
        {
            try { return Directory.Exists(QueueDir) ? Directory.GetFiles(QueueDir, "*.item").Length : 0; }
            catch { return -1; }
        }

        /// <summary>等本批次的兄弟进程落盘：数量稳定后再开窗，最多 maxMs。</summary>
        private static void WaitForBatch(int maxMs)
        {
            int last = -1;
            int stable = 0;
            int waited = 0;
            while (waited < maxMs)
            {
                Thread.Sleep(50);
                waited += 50;
                int now = CountQueue();
                if (now == last && now >= 0)
                {
                    stable += 50;
                    if (now > 0 && stable >= 100) return;
                }
                else
                {
                    stable = 0;
                    last = now;
                }
            }
        }

        private static int RunCollector(bool noUi, string shotPath)
        {
            bool created;
            // Local\ 前缀：同一登录会话内唯一，不需要管理员权限
            Mutex mutex = new Mutex(true, @"Local\batool.Collector", out created);
            if (!created)
            {
                // 已有实例负责弹窗，本实例写完队列即退出
                mutex.Dispose();
                return 0;
            }

            try
            {
                if (noUi)
                {
                    // 自检模式：不弹窗，把聚合结果写到文件，供自动化验证
                    Thread.Sleep(700);
                    List<QueuedItem> selfTest = Drain();
                    List<string> paths = new List<string>();
                    for (int i = 0; i < selfTest.Count; i++) paths.Add(selfTest[i].Path);
                    Directory.CreateDirectory(DataDir);
                    File.WriteAllLines(Path.Combine(DataDir, "selftest.txt"), paths.ToArray(), new UTF8Encoding(false));
                    return 0;
                }

                WaitForBatch(600);
                List<QueuedItem> batch = Drain();

                string primary = string.Empty;
                if (batch.Count > 0) primary = batch[0].Command;

                List<string> batchPaths = new List<string>();
                int ignored = 0;
                for (int i = 0; i < batch.Count; i++)
                {
                    if (batch[i].Command == primary) batchPaths.Add(batch[i].Path);
                    else ignored++;
                }
                if (primary.Length == 0 && batchPaths.Count > 0) primary = CmdLegacyShow;

                // 静态动词超过 Player 的 100 项上限时，Shell 只传右键的那一项。
                // 只在本次只收到 1 个路径时反查 Explorer 选中数，超限直接提示并终止。
                if (primary == CmdCompose || primary == CmdMerge || primary == CmdDissolve)
                {
                    int selected = -1;
                    if (batch.Count > MaxSelected)
                    {
                        selected = batch.Count;
                    }
                    else if (batchPaths.Count == 1)
                    {
                        selected = SelectionProbe.CountSelected(batchPaths[0]);
                    }

                    if (selected > MaxSelected)
                    {
                        DiscardQueue();
                        MessageBox.Show(
                            "一次最多操作 " + MaxSelected + " 个选项。\r\n\r\n" +
                            "当前选中 " + selected + " 项。\r\n\r\n" +
                            "已中断，未做任何修改。请减少选择后重试。",
                            "batool",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return 0;
                    }
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                if (primary == CmdCompose)
                {
                    ComposeForm compose = new ComposeForm(batchPaths, shotPath);
                    if (ignored > 0)
                    {
                        compose.SetNote("检测到混合命令，已按「组成新文件夹」处理，忽略 " + ignored + " 项其他命令。");
                    }
                    Application.Run(compose);
                    return 0;
                }

                if (primary == CmdDissolve)
                {
                    DissolveForm dissolve = new DissolveForm(batchPaths, shotPath);
                    if (ignored > 0)
                    {
                        dissolve.SetNote("检测到混合命令，已按「解散文件夹」处理，忽略 " + ignored + " 项其他命令。");
                    }
                    Application.Run(dissolve);
                    return 0;
                }

                if (primary == CmdMerge)
                {
                    MergeForm merge = new MergeForm(batchPaths, shotPath);
                    if (ignored > 0)
                    {
                        merge.SetNote("检测到混合命令，已按「合并文件夹」处理，忽略 " + ignored + " 项其他命令。");
                    }
                    Application.Run(merge);
                    return 0;
                }

                if (primary == CmdLegacyShow)
                {
                    MessageBox.Show(
                        "「列出选中项」已移除。\r\n\r\n" +
                        "请重新运行安装程序（batool-install.exe），以更新右键菜单。",
                        "batool",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                MessageBox.Show(
                    "请从资源管理器右键菜单使用 batool：\r\n组成新文件夹 / 合并文件夹 / 解散文件夹。",
                    "batool",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return 0;
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
                mutex.Dispose();
            }
        }

        /// <summary>去掉 explorer 可能带上的引号和 \\?\ 前缀；保留命令行的换行分隔。</summary>
        private static string Clean(string raw)
        {
            if (raw == null) return string.Empty;
            string s = raw.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"') s = s.Substring(1, s.Length - 2);
            if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s.Substring(8);
            else if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s.Substring(4);
            return s.Trim();
        }
    }
}
