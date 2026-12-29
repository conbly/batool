using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace Batool.Unsetup
{
    /// <summary>卸载器：双击确认后移除右键菜单，再自动删除自己所在的安装目录。</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool quiet = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--quiet", StringComparison.OrdinalIgnoreCase)) quiet = true;
            }

            string dir = ResolveDir();

            if (!quiet)
            {
                Application.EnableVisualStyles();

                string target = string.IsNullOrEmpty(dir) ? "（未找到安装目录）" : dir;
                DialogResult answer = MessageBox.Show(
                    "将从系统中移除右键菜单「列出选中项」，并删除安装目录：\r\n\r\n" + target +
                    "\r\n\r\n确定卸载吗？",
                    "batool 卸载",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (answer != DialogResult.Yes) return 0;
            }

            int removed = ShellVerbs.Remove();
            // 记录在进程内直接清掉，不依赖后台 cmd 的条件判断
            InstallLayout.ClearDir();

            if (!quiet)
            {
                string detail = removed > 0
                    ? "已移除 " + removed + " 个右键菜单注册项：\r\n" +
                      "  · 文件上（*）\r\n" +
                      "  · 文件夹上（Directory）\r\n" +
                      "  · 文件夹空白处（Directory\\Background）\r\n" +
                      "  · 驱动器根（Drive）\r\n\r\n" +
                      "平时在菜单里只会看到一条「列出选中项」，这是四类对象各自的注册位置。"
                    : "右键菜单里没有找到 batool 的注册项，可能已被手动清理。";

                MessageBox.Show(
                    detail +
                    (string.IsNullOrEmpty(dir) ? string.Empty : "\r\n\r\n安装目录将自动删除：\r\n" + dir),
                    "batool 卸载",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            ScheduleCleanup(dir);
            return 0;
        }

        /// <summary>优先用安装记录，其次用自己所在目录。</summary>
        private static string ResolveDir()
        {
            string recorded = InstallLayout.RememberedDir();
            if (!string.IsNullOrEmpty(recorded) && Directory.Exists(recorded)) return recorded;

            try
            {
                return Path.GetDirectoryName(Application.ExecutablePath);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 自己正在运行，删不掉自己：交给一个隐藏的 cmd，等 2 秒后删目录并清掉安装记录。
        /// 目录被占用导致删除失败时保留记录，方便重跑卸载。
        /// </summary>
        private static void ScheduleCleanup(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            if (InstallLayout.IsDriveRoot(dir)) return;

            if (!Directory.Exists(dir))
            {
                return;
            }

            // 关键：先 cd 到 %TEMP%。资源管理器双击时本进程的工作目录就是安装目录，
            // 若子命令的 CWD 仍停在里面，rmdir 会因"目录正在使用"而失败。
            string command =
                "/c cd /d \"%TEMP%\" & ping -n 3 127.0.0.1 >nul & " +
                "rmdir /s /q \"" + dir + "\" 2>nul & " +
                "if exist \"" + dir + "\" (ping -n 4 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\" 2>nul)";

            ProcessStartInfo info = new ProcessStartInfo("cmd.exe", command);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            info.WorkingDirectory = Path.GetTempPath();

            try { Process.Start(info); }
            catch
            {
                // 清理失败不影响已完成的卸载
            }
        }
    }
}
