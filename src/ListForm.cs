using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Batool
{
    /// <summary>仅展示用：列出选中的每一项（类型 / 名称 / 位置 / 大小）。</summary>
    internal sealed class ListForm : Form
    {
        private readonly ListView _list;
        private readonly Label _head;
        private readonly Timer _poll;
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly string _shotPath;
        private Timer _shotTimer;

        internal ListForm(string shotPath)
        {
            _shotPath = shotPath;

            Text = "选中项列表";
            Font = new Font("Microsoft YaHei UI", 9F);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(800, 480);
            MinimumSize = new Size(560, 340);

            _head = new Label();
            _head.Dock = DockStyle.Top;
            _head.Height = 44;
            _head.Padding = new Padding(14, 0, 14, 0);
            _head.TextAlign = ContentAlignment.MiddleLeft;
            _head.Text = "正在收集选中项…";

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.MultiSelect = true;
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.Columns.Add("类型", 70);
            _list.Columns.Add("名称", 290);
            _list.Columns.Add("位置", 300);
            _list.Columns.Add("大小", 86, HorizontalAlignment.Right);
            _list.Resize += delegate { FitColumns(); };

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 52;
            bottom.Padding = new Padding(12, 9, 12, 9);

            Button close = new Button();
            close.Text = "关闭";
            close.Width = 90;
            close.Height = 30;
            close.Dock = DockStyle.Right;
            close.DialogResult = DialogResult.OK;

            Button copy = new Button();
            copy.Text = "复制路径";
            copy.Width = 98;
            copy.Height = 30;
            copy.Dock = DockStyle.Left;
            copy.Click += OnCopy;

            bottom.Controls.Add(close);
            bottom.Controls.Add(copy);

            Controls.Add(bottom);
            Controls.Add(_head);
            Controls.Add(_list);
            _list.BringToFront();

            AcceptButton = close;

            _poll = new Timer();
            _poll.Interval = 250;
            _poll.Tick += OnPoll;
            _poll.Start();

            // 自检用：把窗口画到 PNG 后自动关闭
            if (!string.IsNullOrEmpty(_shotPath))
            {
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-32000, -32000);
                ShowInTaskbar = false;

                _shotTimer = new Timer();
                _shotTimer.Interval = 700;
                _shotTimer.Tick += OnShot;
                _shotTimer.Start();
            }

            UpdateHead();
            FitColumns();
        }

        internal void AddRange(List<string> paths)
        {
            if (paths == null || paths.Count == 0) return;
            _list.BeginUpdate();
            for (int i = 0; i < paths.Count; i++) AddOne(paths[i]);
            _list.EndUpdate();
            UpdateHead();
        }

        private void AddOne(string raw)
        {
            string path = (raw ?? string.Empty).Trim();
            if (path.Length == 0) return;
            if (!_seen.Add(path)) return;

            bool isDir = false;
            bool isFile = false;
            try { isDir = Directory.Exists(path); } catch { }
            if (!isDir)
            {
                try { isFile = File.Exists(path); } catch { }
            }

            string kind;
            string size;
            if (isDir)
            {
                kind = IsRoot(path) ? "驱动器" : "文件夹";
                size = "—";
            }
            else if (isFile)
            {
                kind = ExtensionOf(path);
                size = SizeOf(path);
            }
            else
            {
                kind = "不可访问";
                size = "—";
            }

            ListViewItem item = new ListViewItem(kind);
            item.SubItems.Add(NameOf(path));
            item.SubItems.Add(ParentOf(path));
            item.SubItems.Add(size);
            item.Tag = path;
            _list.Items.Add(item);
        }

        private void UpdateHead()
        {
            int n = _list.Items.Count;
            if (n == 0)
            {
                _head.Text = "未收到选中项。请从资源管理器右键菜单运行（Windows 11 在「显示更多选项」中）。";
            }
            else
            {
                _head.Text = "共 " + n + " 项";
            }
        }

        /// <summary>让"位置"列吸收窗口剩余宽度，避免右侧留白。</summary>
        private void FitColumns()
        {
            if (_list.Columns.Count < 4) return;
            int fixedWidth = _list.Columns[0].Width + _list.Columns[1].Width + _list.Columns[3].Width;
            int rest = _list.ClientSize.Width - fixedWidth - 4;
            if (rest > 140 && rest != _list.Columns[2].Width) _list.Columns[2].Width = rest;
        }

        private void OnPoll(object sender, EventArgs e)
        {
            AddRange(Program.Drain());
        }

        private void OnCopy(object sender, EventArgs e)
        {
            List<string> paths = new List<string>();
            for (int i = 0; i < _list.Items.Count; i++)
            {
                string p = _list.Items[i].Tag as string;
                if (!string.IsNullOrEmpty(p)) paths.Add(p);
            }
            if (paths.Count == 0) return;
            try
            {
                Clipboard.SetText(string.Join("\r\n", paths.ToArray()));
                _head.Text = "已复制 " + paths.Count + " 条路径到剪贴板";
            }
            catch
            {
            }
        }

        private void OnShot(object sender, EventArgs e)
        {
            if (_shotTimer != null) _shotTimer.Stop();
            try
            {
                using (Bitmap bmp = new Bitmap(Width, Height))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                    bmp.Save(_shotPath, ImageFormat.Png);
                }
            }
            catch
            {
            }
            Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_poll != null)
            {
                _poll.Stop();
                _poll.Dispose();
            }
            base.OnFormClosed(e);
        }

        // ---------- 路径展示辅助 ----------

        private static bool IsRoot(string path)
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

        private static string NameOf(string path)
        {
            if (IsRoot(path)) return path;
            try
            {
                string name = Path.GetFileName(path);
                return string.IsNullOrEmpty(name) ? path : name;
            }
            catch
            {
                return path;
            }
        }

        private static string ParentOf(string path)
        {
            if (IsRoot(path)) return "";
            try
            {
                string parent = Path.GetDirectoryName(path);
                return parent == null ? "" : parent;
            }
            catch
            {
                return "";
            }
        }

        private static string ExtensionOf(string path)
        {
            try
            {
                string ext = Path.GetExtension(path);
                if (string.IsNullOrEmpty(ext)) return "文件";
                return ext.ToLowerInvariant();
            }
            catch
            {
                return "文件";
            }
        }

        private static string SizeOf(string path)
        {
            try
            {
                long bytes = new FileInfo(path).Length;
                string[] units = new string[] { "B", "KB", "MB", "GB", "TB" };
                double value = bytes;
                int unit = 0;
                while (value >= 1024d && unit < units.Length - 1)
                {
                    value /= 1024d;
                    unit++;
                }
                string text = unit == 0
                    ? value.ToString("0")
                    : value.ToString("0.##");
                return text + " " + units[unit];
            }
            catch
            {
                return "—";
            }
        }
    }
}
