using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Batool
{
    /// <summary>
    /// 解散文件夹：先只读预览「每个子项平铺到父目录后的名字」，用户确认后才移动并删除空壳。
    /// 只拆一级、不递归；同名冲突按「原名 (文件夹名)」自动重命名。
    /// </summary>
    internal sealed class DissolveForm : Form
    {
        internal const int PreviewLimit = 500;

        private readonly List<string> _items = new List<string>();
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly ListView _list;
        private readonly Label _head;
        private readonly Label _location;
        private readonly Label _status;
        private readonly Button _ok;
        private readonly Timer _poll;
        private readonly string _shotPath;
        private Timer _shotTimer;
        private List<DissolveFolder> _plan;
        private string _fatal;
        private string _note;
        private int _folderCount;
        private int _entryCount;
        private int _renamedCount;
        private int _shownCount;

        internal DissolveForm(List<string> paths, string shotPath)
        {
            _shotPath = shotPath;

            Text = "解散文件夹 - batool " + AppVersion.Display;
            Font = new Font("Microsoft YaHei UI", 9F);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(760, 520);
            MinimumSize = new Size(620, 400);
            MaximizeBox = false;
            ShowIcon = true;

            _head = new Label();
            _head.Dock = DockStyle.Top;
            _head.Height = 56;
            _head.Padding = new Padding(14, 0, 14, 0);
            _head.TextAlign = ContentAlignment.MiddleLeft;

            _location = new Label();
            _location.Dock = DockStyle.Top;
            _location.Height = 26;
            _location.Padding = new Padding(14, 0, 14, 0);
            _location.TextAlign = ContentAlignment.MiddleLeft;
            _location.ForeColor = Color.FromArgb(0, 95, 184);
            _location.AutoEllipsis = true;

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.MultiSelect = false;
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.ShowItemToolTips = true;
            _list.Columns.Add("文件夹", 140);
            _list.Columns.Add("类型", 80);
            _list.Columns.Add("名称", 220);
            _list.Columns.Add("平铺后名称", 280);
            _list.Resize += delegate { FitColumns(); };

            Panel buttons = new Panel();
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 40;

            _ok = new Button();
            _ok.Text = "解散";
            _ok.Width = 92;
            _ok.Height = 30;
            _ok.Dock = DockStyle.Right;

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Width = 92;
            cancel.Height = 30;
            cancel.Dock = DockStyle.Right;
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Click += delegate { Close(); };

            _ok.Click += OnDissolve;

            buttons.Controls.Add(_ok);
            buttons.Controls.Add(cancel);

            _status = new Label();
            _status.Dock = DockStyle.Fill;
            _status.Padding = new Padding(14, 2, 14, 2);
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.AutoEllipsis = false;

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 104;
            bottom.Padding = new Padding(12, 2, 12, 8);
            bottom.Controls.Add(buttons);
            bottom.Controls.Add(_status);
            _status.BringToFront();

            Controls.Add(bottom);
            Controls.Add(_location);
            Controls.Add(_head);
            Controls.Add(_list);
            _list.BringToFront();

            AcceptButton = _ok;
            CancelButton = cancel;

            AddRange(paths, true);
            RefreshState();

            _poll = new Timer();
            _poll.Interval = 250;
            _poll.Tick += OnPoll;
            _poll.Start();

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
        }

        internal void SetNote(string note)
        {
            _note = note;
            UpdateHead();
        }

        private void AddRange(List<string> paths, bool silent)
        {
            if (paths == null) return;

            bool added = false;
            for (int i = 0; i < paths.Count; i++)
            {
                string path = PathTools.CleanInput(paths[i]);
                if (path.Length == 0) continue;
                if (!_seen.Add(path)) continue;
                _items.Add(path);
                added = true;
            }

            if (added && !silent) RefreshState();
        }

        private void AddRow(DissolveEntry entry)
        {
            ListViewItem row = new ListViewItem(entry.FolderName);
            row.SubItems.Add(entry.IsDirectory ? "文件夹" : ExtensionOf(entry.Name));
            row.SubItems.Add(entry.Name);
            if (entry.Renamed)
            {
                row.SubItems.Add(entry.TargetName + "  （同名，自动重命名）");
                row.ForeColor = Color.FromArgb(0, 95, 184);
            }
            else
            {
                row.SubItems.Add(entry.TargetName);
            }
            row.ToolTipText = entry.Source + "  →  " + entry.Target;
            row.Tag = entry;
            _list.Items.Add(row);
        }

        private void AddInvalidRow(string path)
        {
            bool isDir = PathTools.DirectoryExists(path);
            bool isFile = !isDir && PathTools.FileExists(path);

            string kind;
            if (PathTools.IsDriveRoot(path) || PathTools.IsUncShareRoot(path)) kind = "驱动器";
            else if (isDir) kind = "文件夹";
            else if (isFile) kind = ExtensionOf(path);
            else kind = "不可访问";

            ListViewItem row = new ListViewItem("—");
            row.SubItems.Add(kind);
            row.SubItems.Add(PathTools.LeafOf(path));
            row.SubItems.Add("—");
            row.ToolTipText = path;
            row.Tag = path;
            _list.Items.Add(row);
        }

        /// <summary>重新校验并生成只读预览：列表、位置、标题和状态行一起刷新。</summary>
        private void RefreshState()
        {
            string error = null;
            List<DissolveFolder> plan = null;
            if (_items.Count > 0) plan = DissolveOp.BuildPlan(_items, out error);
            _plan = plan;
            _fatal = error;

            int total = 0;
            int renamed = 0;
            int shown = 0;

            _list.BeginUpdate();
            _list.Items.Clear();
            if (plan != null)
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    DissolveFolder folder = plan[i];
                    for (int j = 0; j < folder.Entries.Count; j++)
                    {
                        DissolveEntry entry = folder.Entries[j];
                        total++;
                        if (entry.Renamed) renamed++;
                        if (shown >= PreviewLimit) continue;
                        AddRow(entry);
                        shown++;
                    }
                }
            }
            else
            {
                for (int i = 0; i < _items.Count; i++) AddInvalidRow(_items[i]);
            }
            _list.EndUpdate();

            _folderCount = plan == null ? 0 : plan.Count;
            _entryCount = total;
            _renamedCount = renamed;
            _shownCount = shown;

            if (plan != null && plan.Count > 0)
            {
                string first = plan[0].Parent;
                bool same = true;
                for (int i = 1; i < plan.Count; i++)
                {
                    if (!string.Equals(plan[i].Parent, first, StringComparison.OrdinalIgnoreCase))
                    {
                        same = false;
                        break;
                    }
                }
                _location.Text = same ? "平铺到：" + first : "平铺到：各文件夹所在目录";
            }
            else
            {
                _location.Text = "平铺到：—";
            }

            UpdateHead();
            UpdateStatus();
            FitColumns();
        }

        private void UpdateHead()
        {
            string text;
            if (_fatal != null)
            {
                text = "无法解散：选中的项目不满足条件，原因见下方。";
            }
            else if (_items.Count == 0)
            {
                text = "未收到选中项。请从资源管理器选中文件夹后，右键 batool → 解散文件夹。";
            }
            else if (_folderCount == 1)
            {
                text = "将解散「" + _plan[0].Name + "」：把其中 " + _entryCount + " 项平铺到所在目录，随后删除空文件夹；只拆一级，不递归。";
            }
            else
            {
                text = "将解散 " + _folderCount + " 个文件夹：把各自的一级子项平铺到所在目录，随后删除空文件夹；只拆一级，不递归。";
            }
            if (!string.IsNullOrEmpty(_note)) text += "  " + _note;
            _head.Text = text;
        }

        private void UpdateStatus()
        {
            if (_status == null) return;

            if (_fatal != null)
            {
                _status.ForeColor = Color.Firebrick;
                _status.Text = _fatal;
                _ok.Enabled = false;
                return;
            }
            if (_items.Count == 0)
            {
                _status.ForeColor = Color.Firebrick;
                _status.Text = "没有选中任何文件夹。";
                _ok.Enabled = false;
                return;
            }

            StringBuilder text = new StringBuilder();
            text.Append("将移动 ").Append(_entryCount).Append(" 项");
            if (_renamedCount > 0)
            {
                text.Append("（其中 ").Append(_renamedCount).Append(" 项同名，按「原名 (文件夹名)」自动重命名）");
            }
            text.Append("，并删除 ").Append(_folderCount).Append(" 个空文件夹。");
            if (_entryCount > _shownCount)
            {
                text.Append(" 列表仅预览前 ").Append(_shownCount).Append(" 项。");
            }

            _status.ForeColor = Color.FromArgb(0, 95, 184);
            _status.Text = text.ToString();
            _ok.Enabled = true;
        }

        private void FitColumns()
        {
            if (_list.Columns.Count < 4) return;
            int fixedWidth = 0;
            for (int i = 0; i < 3; i++) fixedWidth += _list.Columns[i].Width;
            int rest = _list.ClientSize.Width - fixedWidth - 4;
            if (rest > 200 && rest != _list.Columns[3].Width) _list.Columns[3].Width = rest;
        }

        private void OnPoll(object sender, EventArgs e)
        {
            AddRange(Program.DrainPaths(Program.CmdDissolve), false);
        }

        private void OnDissolve(object sender, EventArgs e)
        {
            if (_fatal != null || _items.Count == 0)
            {
                RefreshState();
                return;
            }

            List<string> targets = new List<string>(_items);
            DissolveOutcome outcome;

            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                outcome = DissolveOp.Execute(targets);
            }
            finally
            {
                Cursor = previous;
            }

            if (outcome.Error != null)
            {
                StringBuilder message = new StringBuilder();
                message.Append("解散失败：");
                if (!string.IsNullOrEmpty(outcome.FailedPath)) message.Append("\r\n").Append(outcome.FailedPath);
                message.Append("\r\n\r\n").Append(outcome.Error);
                if (outcome.RollbackTotal > 0)
                {
                    message.Append("\r\n\r\n已回滚 ").Append(outcome.RolledBack).Append("/").Append(outcome.RollbackTotal).Append(" 项");
                    if (outcome.RolledBack == outcome.RollbackTotal)
                    {
                        message.Append("，文件夹结构与操作前一致。");
                    }
                    else
                    {
                        message.Append("，以下项目未能移回原位：");
                        int limit = Math.Min(outcome.Unrestored.Count, 5);
                        for (int i = 0; i < limit; i++) message.Append("\r\n").Append(outcome.Unrestored[i]);
                        if (outcome.Unrestored.Count > limit) message.Append("\r\n…等共 ").Append(outcome.Unrestored.Count).Append(" 项");
                    }
                }
                else
                {
                    message.Append("\r\n\r\n未改动任何文件。");
                }

                MessageBox.Show(this, message.ToString(), "解散文件夹", MessageBoxButtons.OK, MessageBoxIcon.Error);
                RefreshState();
                return;
            }

            StringBuilder done = new StringBuilder();
            done.Append("已完成：解散 ").Append(outcome.FolderCount).Append(" 个文件夹，平铺 ").Append(outcome.MovedCount).Append(" 项");
            if (outcome.RenamedCount > 0)
            {
                done.Append("，其中 ").Append(outcome.RenamedCount).Append(" 项因同名已自动重命名");
            }
            done.Append("。");

            if (outcome.RenamedCount > 0)
            {
                done.Append("\r\n\r\n重命名明细：");
                int shown = 0;
                for (int i = 0; i < outcome.Moved.Count; i++)
                {
                    DissolveEntry entry = outcome.Moved[i];
                    if (!entry.Renamed) continue;
                    if (shown >= 20)
                    {
                        done.Append("\r\n…等共 ").Append(outcome.RenamedCount).Append(" 项");
                        break;
                    }
                    done.Append("\r\n").Append(entry.FolderName).Append("\\").Append(entry.Name)
                        .Append("  →  ").Append(entry.TargetName);
                    shown++;
                }
            }

            MessageBox.Show(this, done.ToString(), "解散文件夹", MessageBoxButtons.OK, MessageBoxIcon.Information);

            DialogResult = DialogResult.OK;
            Close();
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
    }
}
