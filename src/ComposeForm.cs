using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Batool
{
    /// <summary>
    /// 组成：在选中项的公共父目录里新建文件夹，再把选中项移动进去。
    /// 执行前用本窗口说明“会发生什么”，并允许修改默认文件夹名。
    /// </summary>
    internal sealed class ComposeForm : Form
    {
        internal const string DefaultFolderName = "merge-flod";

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
        private string _parent;
        private string _fatal;
        private string _autoName;
        private string _note;

        internal ComposeForm(List<string> paths, string shotPath)
        {
            _shotPath = shotPath;

            Text = "组成新文件夹 - batool " + AppVersion.Display;
            Font = new Font("Microsoft YaHei UI", 9F);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(700, 520);
            MinimumSize = new Size(580, 400);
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
            nameLabel.Text = "文件夹名";
            nameLabel.SetBounds(14, 8, 60, 20);

            _name = new TextBox();
            _name.SetBounds(82, 5, 420, 24);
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

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.MultiSelect = false;
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.ShowItemToolTips = true;
            _list.Columns.Add("类型", 80);
            _list.Columns.Add("名称", 560);
            _list.Resize += delegate { FitColumns(); };

            Panel buttons = new Panel();
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 40;

            _ok = new Button();
            _ok.Text = "组成";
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

            _ok.Click += OnCompose;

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
            _list.BeginUpdate();
            for (int i = 0; i < paths.Count; i++)
            {
                string path = PathTools.CleanInput(paths[i]);
                if (path.Length == 0) continue;
                if (!_seen.Add(path)) continue;

                _items.Add(path);
                AddRow(path);
                added = true;
            }
            _list.EndUpdate();

            if (added && !silent) RefreshState();
        }

        private void AddRow(string path)
        {
            bool isDir = PathTools.DirectoryExists(path);
            bool isFile = !isDir && PathTools.FileExists(path);

            string kind;
            if (isDir) kind = "文件夹";
            else if (isFile) kind = ExtensionOf(path);
            else kind = "不可访问";

            ListViewItem row = new ListViewItem(kind);
            row.SubItems.Add(PathTools.LeafOf(path));
            row.ToolTipText = path;
            row.Tag = path;
            _list.Items.Add(row);
        }

        /// <summary>重算父目录、默认名、列表标题与状态行。</summary>
        private void RefreshState()
        {
            string fatal;
            string parent = PathTools.CommonParent(_items, out fatal);
            _parent = parent;
            _fatal = fatal;

            if (_parent != null)
            {
                _location.Text = "位置：" + _parent;

                string fallback = PathTools.UniqueName(_parent, DefaultFolderName);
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
                text = "无法组成：选中的项目不满足条件，原因见下方。";
            }
            else if (_items.Count == 0)
            {
                text = "未收到选中项。请从资源管理器选中文件或文件夹后，右键 batool → 组成新文件夹。";
            }
            else
            {
                text = "将新建 1 个文件夹，并把以下 " + _items.Count +
                       " 项移动进去；这些项目在原位置不再保留。";
            }
            if (!string.IsNullOrEmpty(_note)) text += "  " + _note;
            _head.Text = text;
        }

        private bool ValidateAll(out string error)
        {
            error = null;
            if (_fatal != null)
            {
                error = _fatal;
                return false;
            }
            if (_parent == null || _parent.Length == 0)
            {
                error = "无法确定新文件夹要建在哪里。";
                return false;
            }
            if (!PathTools.ValidateName(_name.Text, out error)) return false;

            string full = PathTools.Combine(_parent, _name.Text);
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
            if (ValidateAll(out error))
            {
                _status.ForeColor = Color.FromArgb(0, 95, 184);
                _status.Text = "将新建：" + PathTools.Combine(_parent, _name.Text);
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
            if (_list.Columns.Count < 2) return;
            int rest = _list.ClientSize.Width - _list.Columns[0].Width - 4;
            if (rest > 180 && rest != _list.Columns[1].Width) _list.Columns[1].Width = rest;
        }

        private void OnPoll(object sender, EventArgs e)
        {
            AddRange(Program.DrainPaths(Program.CmdCompose), false);
        }

        private void OnCompose(object sender, EventArgs e)
        {
            string error;
            if (!ValidateAll(out error))
            {
                UpdateStatus();
                _name.Focus();
                return;
            }

            string name = _name.Text;
            string dir = PathTools.Combine(_parent, name);

            List<string[]> moved = new List<string[]>();
            string failedItem = null;
            Exception failure = null;

            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                try
                {
                    PathTools.CreateDirectory(dir);

                    for (int i = 0; i < _items.Count; i++)
                    {
                        string source = _items[i];
                        string target = PathTools.Combine(dir, PathTools.LeafOf(source));
                        try
                        {
                            MoveOne(source, target);
                        }
                        catch (Exception ex)
                        {
                            failedItem = source;
                            failure = ex;
                            throw;
                        }
                        moved.Add(new string[] { source, target });
                    }
                }
                catch (Exception ex)
                {
                    int restored = Rollback(moved);
                    bool removed = TryRemoveEmpty(dir);

                    string detail = failure != null ? failure.Message : ex.Message;
                    string message = "组成失败：\r\n" + (failedItem == null ? dir : failedItem) +
                                     "\r\n\r\n" + detail +
                                     "\r\n\r\n已回滚 " + restored + "/" + moved.Count + " 项" +
                                     (removed ? "，并删除未完成的新文件夹。" : "。");

                    MessageBox.Show(this, message, "组成新文件夹", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    RefreshState();
                    return;
                }
            }
            finally
            {
                Cursor = previous;
            }

            MessageBox.Show(
                this,
                "已完成：新建文件夹并移入 " + moved.Count + " 项。\r\n\r\n" + dir +
                "\r\n\r\n这些项目已不在原位置。",
                "组成新文件夹",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            DialogResult = DialogResult.OK;
            Close();
        }

        private static void MoveOne(string source, string target)
        {
            PathTools.Move(source, target);
        }

        /// <summary>倒序把已移动的项移回原位；返回成功回滚数。</summary>
        private static int Rollback(List<string[]> moved)
        {
            int restored = 0;
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                try
                {
                    MoveOne(moved[i][1], moved[i][0]);
                    restored++;
                }
                catch
                {
                }
            }
            return restored;
        }

        private static bool TryRemoveEmpty(string dir)
        {
            return PathTools.DeleteEmptyDirectory(dir);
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
