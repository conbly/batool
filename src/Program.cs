using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Batool
{
    /// <summary>
    /// 右键菜单的实际执行体：把本进程收到的路径落盘，再选出一个实例统一弹窗。
    /// 无任何第三方依赖，仅 mscorlib + System + System.Windows.Forms。
    /// </summary>
    internal static class Program
    {
        internal static readonly string DataDir = Path.Combine(Path.GetTempPath(), "batool");
        internal static readonly string QueueDir = Path.Combine(DataDir, "q");

        [STAThread]
        private static int Main(string[] args)
        {
            bool noUi = false;
            string shotPath = null;
            List<string> items = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (Is(a, "--no-ui")) { noUi = true; continue; }
                if (Is(a, "--shot"))
                {
                    if (i + 1 < args.Length) shotPath = args[++i];
                    continue;
                }
                if (a.Length > 2 && a[0] == '-' && a[1] == '-') continue;
                items.Add(a);
            }

            // 关键：先把本进程收到的路径落盘，再去抢"唯一弹窗者"的身份。
            for (int i = 0; i < items.Count; i++) Enqueue(items[i]);
            return RunCollector(noUi, shotPath);
        }

        private static bool Is(string value, string expect)
        {
            return string.Equals(value, expect, StringComparison.OrdinalIgnoreCase);
        }

        // ---------- 收集队列：一个路径一个文件，避免并发写同一文件 ----------

        private static void Enqueue(string raw)
        {
            try
            {
                string path = Clean(raw);
                if (path.Length == 0) return;
                Directory.CreateDirectory(QueueDir);
                string file = Path.Combine(QueueDir, Guid.NewGuid().ToString("N") + ".item");
                File.WriteAllText(file, path, new UTF8Encoding(false));
            }
            catch
            {
                // 队列写失败不应阻断其它实例
            }
        }

        internal static List<string> Drain()
        {
            List<string> result = new List<string>();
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
                    if (text.Length > 0 && !result.Contains(text)) result.Add(text);
                }
            }
            catch
            {
            }
            return result;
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
                    List<string> all = Drain();
                    Directory.CreateDirectory(DataDir);
                    File.WriteAllLines(Path.Combine(DataDir, "selftest.txt"), all.ToArray(), new UTF8Encoding(false));
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                ListForm form = new ListForm(shotPath);
                WaitForBatch(600);
                form.AddRange(Drain());
                Application.Run(form);
                return 0;
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
                mutex.Dispose();
            }
        }

        /// <summary>去掉 explorer 可能带上的引号和 \\?\ 前缀。</summary>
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
