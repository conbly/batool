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
    /// 合并文件夹：在公共父目录新建文件夹，把选中文件夹的一级子项平铺合并进去，随后删除原文件夹。
    /// 只拆一级、不递归；同名冲突按「原名 (源文件夹名)」自动重命名。执行前可改新文件夹名并预览结果。
    /// </summary>
    internal sealed class MergeForm : Form
    {
        internal const int PreviewLimit = 500;

        private readonly List<string> _items = new List<string>();
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly ListView _list;
        private readonly Label _head;
        private readonly Label _location;
        private readonly TextBox _name;
        private readonly Label _status;
        private readonly Button _ok;
        private readonly Timer _poll;
        private readonly string _shotPath;
        private Timer _shotTimer;
        private MergePlan _plan;
        private string _fatal;
        private string _autoName;
        private string _note;
        private int _folderCount;
        private int _entryCount;
        private int _renamedCount;
        private int _shownCount;

        internal MergeForm(List<string> paths, string shotPath)
        {
            _shotPath = shotPath;

            Text = "合并文件夹 - batool " + AppVersion.Display;
            Font = new Font("Microsoft YaHei UI", 9F);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(760, 560);
            MinimumSize = new Size(620, 420);
            MaximizeBox = false;
            ShowIcon = true;

            _head = new Label();
            _head.Dock = DockStyle.Top;
            _head.Height = 56;
            _head.Padding = new Padding(14, 0, 14, 0);
            _head.TextAlign = ContentAlignment.MiddleLeft;

            Panel namePanel = new Panel();
            namePanel.Dock = DockStyle.Top;
            namePanel.Height = 36;
            namePanel.Padding = new Padding(14, 0, 14, 0);

            Label nameLabel = new Label();
            nameLabel.Text = "新文件夹名";
            nameLabel.SetBounds(14, 8, 72, 20);

            _name = new TextBox();
            _name.SetBounds(90, 5, 440, 24);
            _name.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _name.TextChanged += delegate { UpdateStatus(); };

            namePanel.Controls.Add(nameLabel);
            namePanel.Controls.Add(_name);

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
            _list.Columns.Add("合并后名称", 280);
            _list.Resize += delegate { FitColumns(); };

            Panel buttons = new Panel();
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 40;

            _ok = new Button();
            _ok.Text = "合并";
            _ok.Width = 92;
            _ok.Height = 30;
            _ok.Dock = DockStyle.Right;
            _ok.Click += OnMerge;

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Width = 92;
            cancel.Height = 30;
            cancel.Dock = DockStyle.Right;
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Click += delegate { Close(); };

            buttons.Controls.Add(_ok);
            buttons.Controls.Add(cancel);

            _status = new Label();
            _status.Dock = DockStyle.Fill;
            _status.Padding = new Padding(14, 2, 14, 2);
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.AutoEllipsis = false;

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 112;
            bottom.Padding = new Padding(12, 2, 12, 8);
            bottom.Controls.Add(buttons);
            bottom.Controls.Add(_status);
            _status.BringToFront();

            Controls.Add(bottom);
            Controls.Add(_location);
            Controls.Add(namePanel);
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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!string.IsNullOrEmpty(_shotPath)) return;
            if (_name != null && _name.Enabled && _name.Visible)
            {
                _name.Focus();
                _name.SelectAll();
            }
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

        private void AddRow(MergeEntry entry)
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
            string root = _plan == null ? string.Empty : PathTools.Combine(_plan.Parent, "新文件夹");
            row.ToolTipText = entry.Source + "  →  " + PathTools.Combine(root, entry.TargetName);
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

        /// <summary>重新校验并生成只读预览：列表、位置、默认新文件夹名、标题和状态行一起刷新。</summary>
        private void RefreshState()
        {
            string error = null;
            MergePlan plan = null;
            if (_items.Count > 0) plan = MergeOp.BuildPlan(_items, out error);
            _plan = plan;
            _fatal = error;

            int total = 0;
            int renamed = 0;
            int shown = 0;

            _list.BeginUpdate();
            _list.Items.Clear();
            if (plan != null)
            {
                for (int i = 0; i < plan.Entries.Count; i++)
                {
                    MergeEntry entry = plan.Entries[i];
                    total++;
                    if (entry.Renamed) renamed++;
                    if (shown >= PreviewLimit) continue;
                    AddRow(entry);
                    shown++;
                }
            }
            else
            {
                for (int i = 0; i < _items.Count; i++) AddInvalidRow(_items[i]);
            }
            _list.EndUpdate();

            _folderCount = plan == null ? 0 : plan.Folders.Count;
            _entryCount = total;
            _renamedCount = renamed;
            _shownCount = shown;

            if (plan != null)
            {
                _location.Text = "位置：" + plan.Parent;
                string fallback = PathTools.UniqueName(plan.Parent, ComposeForm.DefaultFolderName);
                if (_name.Text.Length == 0 || (_autoName != null && _name.Text == _autoName))
                {
                    _autoName = fallback;
                    _name.Text = fallback;
                    _name.SelectAll();
                }
            }
            else
            {
                _location.Text = "位置：—";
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
                text = "无法合并：选中的项目不满足条件，原因见下方。";
            }
            else if (_items.Count == 0)
            {
                text = "未收到选中项。请从资源管理器选中文件夹后，右键 batool → 合并文件夹。";
            }
            else
            {
                text = "将新建 1 个文件夹，把 " + _folderCount + " 个文件夹里的 " + _entryCount + " 项平铺合并进去，随后删除原文件夹；只拆一级，不递归。";
            }
            if (!string.IsNullOrEmpty(_note)) text += "  " + _note;
            _head.Text = text;
        }

        private bool ValidateState(out string error)
        {
            error = null;
            if (_fatal != null)
            {
                error = _fatal;
                return false;
            }
            if (_items.Count == 0)
            {
                error = "没有选中任何文件夹。";
                return false;
            }
            if (_plan == null)
            {
                error = "无法生成合并预览。";
                return false;
            }
            if (!PathTools.ValidateName(_name.Text, out error)) return false;

            string full = PathTools.Combine(_plan.Parent, _name.Text);
            if (PathTools.Exists(full))
            {
                error = "该位置已存在同名文件或文件夹，请换一个名字。";
                return false;
            }
            return true;
        }

        private void UpdateStatus()
        {
            if (_status == null) return;

            string error;
            if (ValidateState(out error))
            {
                StringBuilder text = new StringBuilder();
                text.Append("将新建：").Append(PathTools.Combine(_plan.Parent, _name.Text));
                text.Append("\r\n将合并 ").Append(_entryCount).Append(" 项");
                if (_renamedCount > 0)
                {
                    text.Append("（其中 ").Append(_renamedCount).Append(" 项同名，按「原名 (文件夹名)」自动重命名）");
                }
                text.Append("，并删除 ").Append(_folderCount).Append(" 个原文件夹。");
                if (_entryCount > _shownCount)
                {
                    text.Append(" 列表仅预览前 ").Append(_shownCount).Append(" 项。");
                }
                _status.ForeColor = Color.FromArgb(0, 95, 184);
                _status.Text = text.ToString();
                _ok.Enabled = true;
            }
            else
            {
                _status.ForeColor = Color.Firebrick;
                _status.Text = error;
                _ok.Enabled = false;
            }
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
            AddRange(Program.DrainPaths(Program.CmdMerge), false);
        }

        private void OnMerge(object sender, EventArgs e)
        {
            string error;
            if (!ValidateState(out error))
            {
                UpdateStatus();
                _name.Focus();
                return;
            }

            string name = _name.Text;
            MergeOutcome outcome;

            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                outcome = MergeOp.Execute(new List<string>(_items), name);
            }
            finally
            {
                Cursor = previous;
            }

            if (outcome.Error != null)
            {
                StringBuilder message = new StringBuilder();
                message.Append("合并失败：");
                if (!string.IsNullOrEmpty(outcome.FailedPath)) message.Append("\r\n").Append(outcome.FailedPath);
                message.Append("\r\n\r\n").Append(outcome.Error);
                if (outcome.RollbackTotal > 0)
                {
                    message.Append("\r\n\r\n已回滚 ").Append(outcome.RolledBack).Append("/").Append(outcome.RollbackTotal).Append(" 项");
                    if (outcome.RolledBack == outcome.RollbackTotal)
                    {
                        message.Append("，原文件夹已恢复");
                        if (outcome.NewFolderRemoved)
                        {
                            message.Append("，新建的文件夹已删除。");
                        }
                        else
                        {
                            message.Append("；新建的文件夹未能删除，请手动检查：\r\n").Append(outcome.NewFolder);
                        }
                    }
                    else
                    {
                        message.Append("，以下项目未能移回原位：");
                        int limit = Math.Min(outcome.Unrestored.Count, 5);
                        for (int i = 0; i < limit; i++) message.Append("\r\n").Append(outcome.Unrestored[i]);
                        if (outcome.Unrestored.Count > limit) message.Append("\r\n…等共 ").Append(outcome.Unrestored.Count).Append(" 项");
                        message.Append("\r\n新建的文件夹：").Append(outcome.NewFolder);
                    }
                }
                else
                {
                    message.Append("\r\n\r\n未改动任何文件。");
                }

                MessageBox.Show(this, message.ToString(), "合并文件夹", MessageBoxButtons.OK, MessageBoxIcon.Error);
                RefreshState();
                return;
            }

            StringBuilder done = new StringBuilder();
            done.Append("已完成：新建文件夹并合并 ").Append(outcome.MovedCount).Append(" 项（来自 ").Append(outcome.FolderCount).Append(" 个文件夹）");
            if (outcome.RenamedCount > 0)
            {
                done.Append("，其中 ").Append(outcome.RenamedCount).Append(" 项因同名已自动重命名");
            }
            done.Append("。\r\n\r\n").Append(outcome.NewFolder);

            if (outcome.RenamedCount > 0)
            {
                done.Append("\r\n\r\n重命名明细：");
                int shown = 0;
                for (int i = 0; i < outcome.Moved.Count; i++)
                {
                    MergeEntry entry = outcome.Moved[i];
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

            MessageBox.Show(this, done.ToString(), "合并文件夹", MessageBoxButtons.OK, MessageBoxIcon.Information);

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
