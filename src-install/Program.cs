using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace Batool.Setup
{
    /// <summary>
    /// 安装器：双击弹出确认窗口，选好文件夹后把程序装到「该文件夹 \ batool」，
    /// 释放 batool.exe + uninstall.exe 并注册右键菜单。
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool quiet = false;
            string dirArg = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--quiet", StringComparison.OrdinalIgnoreCase)) { quiet = true; continue; }
                if (a.Length > 2 && a[0] == '-' && a[1] == '-') continue;
                dirArg = a;
            }

            if (quiet) return SilentInstall(dirArg);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(dirArg));
            return 0;
        }

        private static int SilentInstall(string dirArg)
        {
            string dir;
            try
            {
                if (dirArg != null) dir = InstallLayout.ResolveInstallDir(dirArg);
                else dir = InstallLayout.RememberedDir() ?? InstallLayout.DefaultDir;
            }
            catch
            {
                return 2;
            }

            string error;
            string note;
            return SetupEngine.Install(dir, out error, out note) ? 0 : 1;
        }
    }

    /// <summary>
    /// 把内嵌的两个 exe 释放到目标目录，并写入右键菜单。
    /// 升级时会先关闭旧程序，再清理旧安装目录（只删本产品文件，保留用户文件）。
    /// </summary>
    internal static class SetupEngine
    {
        internal const string MainResource = "batool.bin";
        internal const string UninstallResource = "uninstall.bin";

        internal static bool Install(string dir, out string error, out string note)
        {
            error = null;
            note = null;
            string stage = null;
            try
            {
                string previous = InstallLayout.RememberedDir();

                int stopped = StopRunningMain();
                if (stopped > 0) note = "已关闭 " + stopped + " 个正在运行的旧版程序。";
                ClearRuntimeState();

                // 先把新文件解到临时目录，避免解包失败时破坏现有安装
                stage = Path.Combine(Path.GetTempPath(), "batool-install-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                string stagedMain = Path.Combine(stage, InstallLayout.MainExeName);
                string stagedUninstaller = Path.Combine(stage, InstallLayout.UninstallerName);
                Extract(MainResource, stagedMain);
                Extract(UninstallResource, stagedUninstaller);

                string main = Path.Combine(dir, InstallLayout.MainExeName);
                string uninstaller = Path.Combine(dir, InstallLayout.UninstallerName);

                Directory.CreateDirectory(dir);
                WriteFile(stagedMain, main);
                WriteFile(stagedUninstaller, uninstaller);

                ShellVerbs.Write(main);
                InstallLayout.SaveDir(dir);

                string cleanup = CleanupPrevious(previous, dir);
                if (!string.IsNullOrEmpty(cleanup)) note = JoinNotes(note, cleanup);
                return true;
            }
            catch (IOException ex)
            {
                error = "写入文件失败，目标目录里的程序可能正在运行，请稍后重试。\r\n\r\n" + ex.Message;
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                error = "没有写入权限，请换一个普通目录（例如 D:\\Tools）。\r\n\r\n" + ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try
                {
                    if (stage != null && Directory.Exists(stage)) Directory.Delete(stage, true);
                }
                catch
                {
                }
            }
        }

        /// <summary>关闭正在运行的旧版主程序（不关闭当前安装器）。</summary>
        private static int StopRunningMain()
        {
            int stopped = 0;
            Process current = Process.GetCurrentProcess();
            string name = Path.GetFileNameWithoutExtension(InstallLayout.MainExeName);

            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch { return 0; }

            for (int i = 0; i < processes.Length; i++)
            {
                Process p = processes[i];
                try
                {
                    if (p.Id == current.Id) continue;
                    p.Kill();
                    p.WaitForExit(2000);
                    stopped++;
                }
                catch
                {
                }
                finally
                {
                    p.Dispose();
                }
            }
            return stopped;
        }

        /// <summary>清掉旧版运行期队列，避免升级后误收到上一次未处理完的选中项。</summary>
        private static void ClearRuntimeState()
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "batool");
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 用同目录临时文件替换目标 exe：先把新文件复制成 .new，再用 File.Replace 原子替换；
        /// 失败时目标文件保持原样。
        /// </summary>
        private static void WriteFile(string source, string target)
        {
            string temp = target + ".new";
            string backup = target + ".bak";
            try
            {
                File.Copy(source, temp, true);
                if (File.Exists(target))
                {
                    try
                    {
                        DeleteFileQuiet(backup);
                        File.Replace(temp, target, backup, true);
                    }
                    catch (IOException)
                    {
                        // 个别网络盘/文件系统不支持 File.Replace，退回覆盖复制
                        File.Copy(temp, target, true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(temp, target, true);
                    }
                }
                else
                {
                    File.Move(temp, target);
                }
            }
            finally
            {
                DeleteFileQuiet(temp);
                DeleteFileQuiet(backup);
            }
        }

        /// <summary>删除旧安装目录里的本产品 exe；目录为空时一并删掉。</summary>
        private static string CleanupPrevious(string previous, string newDir)
        {
            if (string.IsNullOrEmpty(previous)) return null;

            string oldDir;
            try { oldDir = InstallLayout.NormalizePath(previous); }
            catch { return null; }

            if (SamePath(oldDir, newDir)) return null;
            if (InstallLayout.IsDriveRoot(oldDir)) return null;
            if (!string.Equals(Path.GetFileName(oldDir), InstallLayout.ProductFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (!Directory.Exists(oldDir)) return null;

            try
            {
                string main = Path.Combine(oldDir, InstallLayout.MainExeName);
                string uninstaller = Path.Combine(oldDir, InstallLayout.UninstallerName);
                if (File.Exists(main)) File.Delete(main);
                if (File.Exists(uninstaller)) File.Delete(uninstaller);

                if (Directory.GetFileSystemEntries(oldDir).Length == 0)
                {
                    Directory.Delete(oldDir);
                    return "已清理旧版本目录：" + oldDir;
                }
                return "旧版本目录里还有其他文件，已保留：" + oldDir;
            }
            catch (Exception ex)
            {
                return "旧版本目录未能完全清理：" + oldDir + "（" + ex.Message + "）";
            }
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                string x = Path.GetFullPath(a).TrimEnd('\\');
                string y = Path.GetFullPath(b).TrimEnd('\\');
                return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string JoinNotes(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b;
            if (string.IsNullOrEmpty(b)) return a;
            return a + "\r\n" + b;
        }

        private static void DeleteFileQuiet(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private static void Extract(string resourceName, string targetPath)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream source = assembly.GetManifestResourceStream(resourceName))
            {
                if (source == null) throw new InvalidOperationException("安装包缺少资源：" + resourceName);

                using (FileStream target = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[65536];
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        target.Write(buffer, 0, read);
                    }
                }
            }
        }
    }

    /// <summary>安装向导：选文件夹 → 提示实际安装到「文件夹 \ batool」→ 点「是」才动手。</summary>
    internal sealed class SetupForm : Form
    {
        private readonly TextBox _path;
        private readonly Label _preview;

        internal SetupForm(string initialDir)
        {
            Text = "batool 安装 " + AppVersion.Display;
            Font = new Font("Microsoft YaHei UI", 9F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(620, 300);
            ShowIcon = true;

            string suggested = initialDir;
            if (string.IsNullOrEmpty(suggested))
            {
                string remembered = InstallLayout.RememberedDir();
                suggested = remembered ?? InstallLayout.DefaultParentDir;
            }

            Label intro = new Label();
            intro.Text = "选择安装位置：程序会装到所选文件夹下的 batool 子目录里。";
            intro.SetBounds(18, 18, 580, 22);

            _path = new TextBox();
            _path.Text = suggested;
            _path.SetBounds(18, 44, 480, 26);
            _path.TextChanged += delegate { UpdatePreview(); };

            Button browse = new Button();
            browse.Text = "浏览...";
            browse.SetBounds(508, 42, 90, 28);
            browse.Click += OnBrowse;

            _preview = new Label();
            _preview.SetBounds(18, 76, 580, 21);
            _preview.Font = new Font(Font, FontStyle.Bold);

            Label info = new Label();
            info.Text =
                "安装内容：" + AppVersion.Display + " · batool.exe（主程序） + uninstall.exe（卸载程序）\r\n" +
                "卸载方式：运行安装目录里的 uninstall.exe\r\n" +
                "权限要求：只写当前用户，不需要管理员\r\n" +
                "升级方式：检测到旧版本会先关闭旧程序并清理旧安装目录\r\n" +
                "菜单形态：右键 → batool → 组成新文件夹 / 合并文件夹 / 解散文件夹\r\n" +
                "Windows 11：菜单在右键的「显示更多选项」中";
            info.SetBounds(18, 104, 580, 128);
            info.ForeColor = SystemColors.GrayText;

            Button yes = new Button();
            yes.Text = "是(Y)";
            yes.SetBounds(406, 248, 96, 32);
            yes.Click += OnYes;

            Button no = new Button();
            no.Text = "否(N)";
            no.SetBounds(510, 248, 96, 32);
            no.DialogResult = DialogResult.Cancel;

            Controls.Add(intro);
            Controls.Add(_path);
            Controls.Add(browse);
            Controls.Add(_preview);
            Controls.Add(info);
            Controls.Add(yes);
            Controls.Add(no);

            AcceptButton = yes;
            CancelButton = no;

            UpdatePreview();
        }

        /// <summary>实时显示最终会装到哪：A → A\batool。</summary>
        private void UpdatePreview()
        {
            string raw = _path.Text.Trim();
            if (raw.Length == 0)
            {
                _preview.Text = "将安装到：（请先填写或选择文件夹）";
                _preview.ForeColor = SystemColors.GrayText;
                return;
            }

            try
            {
                _preview.Text = "将安装到：" + InstallLayout.ResolveInstallDir(raw);
                _preview.ForeColor = Color.FromArgb(0, 95, 184);
            }
            catch
            {
                _preview.Text = "将安装到：（路径无效）";
                _preview.ForeColor = Color.Firebrick;
            }
        }

        private void OnBrowse(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择安装位置：程序会装到所选文件夹下的 batool 子目录里";
                dialog.ShowNewFolderButton = true;

                string current = _path.Text.Trim();
                if (current.Length > 0)
                {
                    try
                    {
                        dialog.SelectedPath = Directory.Exists(current)
                            ? current
                            : Path.GetDirectoryName(current);
                    }
                    catch
                    {
                    }
                }

                if (dialog.ShowDialog(this) == DialogResult.OK) _path.Text = dialog.SelectedPath;
            }
        }

        private void OnYes(object sender, EventArgs e)
        {
            string raw = _path.Text.Trim();
            if (raw.Length == 0)
            {
                Warn("请先填写或选择一个文件夹。");
                _path.Focus();
                return;
            }

            string dir;
            try
            {
                dir = InstallLayout.ResolveInstallDir(raw);
            }
            catch (Exception ex)
            {
                Warn("路径不正确：\r\n" + ex.Message);
                _path.Focus();
                return;
            }

            if (InstallLayout.IsLikelyProtected(dir))
            {
                DialogResult answer = MessageBox.Show(
                    this,
                    "这个目录通常需要管理员权限：\r\n" + dir +
                    "\r\n\r\n继续可能会失败。建议改选普通目录，例如 D:\\Tools。\r\n\r\n仍要继续吗？",
                    "batool 安装",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
            }

            string error;
            string note;
            bool ok;
            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try { ok = SetupEngine.Install(dir, out error, out note); }
            finally { Cursor = previous; }

            if (!ok)
            {
                MessageBox.Show(this, "安装失败：\r\n\r\n" + error, "batool 安装", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            MessageBox.Show(
                this,
                "安装完成。\r\n\r\n版本：" + AppVersion.Display +
                "\r\n程序：" + Path.Combine(dir, InstallLayout.MainExeName) +
                "\r\n卸载：" + Path.Combine(dir, InstallLayout.UninstallerName) +
                "\r\n菜单出现位置：文件 / 文件夹（支持多选）" +
                "\r\n菜单形态：右键 → batool 子菜单（组成新文件夹 / 合并文件夹 / 解散文件夹）" +
                (string.IsNullOrEmpty(note) ? string.Empty : "\r\n\r\n" + note) +
                OldVersionNote() +
                "\r\n\r\nWindows 11 请在右键菜单的「显示更多选项」中查看。",
                "batool 安装",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            Close();
        }

        private void Warn(string message)
        {
            MessageBox.Show(this, message, "batool 安装", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>旧版本（CtxList）的目录不会自动删，这里提示一下位置。</summary>
        private static string OldVersionNote()
        {
            try
            {
                string legacy = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CtxList");

                if (File.Exists(Path.Combine(legacy, "CtxList.exe")))
                {
                    return "\r\n\r\n检测到旧版（CtxList）目录，旧菜单项已清理；旧文件可手动删除：\r\n" + legacy;
                }
            }
            catch
            {
            }
            return string.Empty;
        }
    }
}
