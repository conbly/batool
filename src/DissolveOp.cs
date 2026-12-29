using System;
using System.Collections.Generic;
using System.IO;

namespace Batool
{
    /// <summary>解散预览/结果里的一项：某个子项从源文件夹平铺到父目录后的名称。</summary>
    internal sealed class DissolveEntry
    {
        internal string Folder;
        internal string FolderName;
        internal string Source;
        internal string Name;
        internal bool IsDirectory;
        internal string TargetName;
        internal string Target;

        internal bool Renamed
        {
            get { return !string.Equals(Name, TargetName, StringComparison.Ordinal); }
        }
    }

    /// <summary>一个待解散的文件夹及其一级子项。</summary>
    internal sealed class DissolveFolder
    {
        internal string Path;
        internal string Name;
        internal string Parent;
        internal readonly List<DissolveEntry> Entries = new List<DissolveEntry>();
    }

    /// <summary>解散执行结果：成功时 Error 为 null；失败时带回回滚情况。</summary>
    internal sealed class DissolveOutcome
    {
        internal int FolderCount;
        internal int MovedCount;
        internal int RenamedCount;
        internal readonly List<DissolveEntry> Moved = new List<DissolveEntry>();
        internal string Error;
        internal string FailedPath;
        internal int RollbackTotal;
        internal int RolledBack;
        internal readonly List<string> Unrestored = new List<string>();
    }

    /// <summary>
    /// 解散文件夹：把选中文件夹的一级子项移动到其父目录（平铺），然后删除空壳。
    /// 只拆一级、不递归；目标位置已有同名项时自动重命名为「原名 (文件夹名)」，
    /// 仍冲突则继续追加 (2)、(3)…。移动中途失败会倒序回滚到操作前。
    /// 本类不依赖 WinForms，便于单独编译做功能验证。
    /// </summary>
    internal static class DissolveOp
    {
        /// <summary>校验选中项并整理为去重后的文件夹路径列表；不满足条件返回 null 并给出原因。</summary>
        internal static List<string> Validate(List<string> rawPaths, out string error)
        {
            error = null;
            List<string> folders = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rawPaths != null)
            {
                for (int i = 0; i < rawPaths.Count; i++)
                {
                    string p = PathTools.CleanInput(rawPaths[i]);
                    if (p.Length == 0) continue;
                    if (seen.Add(p)) folders.Add(p);
                }
            }
            if (folders.Count == 0)
            {
                error = "没有选中任何文件夹。";
                return null;
            }

            for (int i = 0; i < folders.Count; i++)
            {
                string p = folders[i];
                if (PathTools.IsDriveRoot(p))
                {
                    error = "不能解散驱动器根目录：\r\n" + p;
                    return null;
                }
                if (PathTools.IsUncShareRoot(p))
                {
                    error = "不能解散网络共享根目录：\r\n" + p;
                    return null;
                }
                if (PathTools.FileExists(p))
                {
                    error = "只能解散文件夹，选中项里有文件：\r\n" + p;
                    return null;
                }
                if (!PathTools.DirectoryExists(p))
                {
                    error = "选中的文件夹已不存在或无法访问：\r\n" + p;
                    return null;
                }
                if (PathTools.IsReparseLink(p))
                {
                    error = "不能解散符号链接或目录联接点：\r\n" + p;
                    return null;
                }
                if (PathTools.ParentOf(p).Length == 0)
                {
                    error = "无法确定文件夹所在的位置：\r\n" + p;
                    return null;
                }
            }

            for (int i = 0; i < folders.Count; i++)
            {
                for (int j = i + 1; j < folders.Count; j++)
                {
                    if (IsInside(folders[i], folders[j]) || IsInside(folders[j], folders[i]))
                    {
                        error = "选中的文件夹存在嵌套关系，无法同时解散：\r\n" + folders[i] + "\r\n" + folders[j];
                        return null;
                    }
                }
            }
            return folders;
        }

        /// <summary>只读预览：按执行顺序模拟同名冲突，得到每一项平铺后的名称（不修改磁盘）。</summary>
        internal static List<DissolveFolder> BuildPlan(List<string> rawPaths, out string error)
        {
            List<string> folders = Validate(rawPaths, out error);
            if (folders == null) return null;

            List<DissolveFolder> plan = new List<DissolveFolder>();
            HashSet<string> claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < folders.Count; i++)
            {
                string path = folders[i];
                DissolveFolder folder = new DissolveFolder();
                folder.Path = path;
                folder.Name = PathTools.LeafOf(path);
                folder.Parent = PathTools.ParentOf(path);

                List<PathEntry> children;
                try
                {
                    children = PathTools.ListChildren(path);
                }
                catch (Exception ex)
                {
                    error = "无法读取文件夹内容：\r\n" + path + "\r\n\r\n" + ex.Message;
                    return null;
                }
                SortEntries(children);

                for (int j = 0; j < children.Count; j++)
                {
                    PathEntry child = children[j];
                    DissolveEntry entry = new DissolveEntry();
                    entry.Folder = path;
                    entry.FolderName = folder.Name;
                    entry.Name = child.Name;
                    entry.Source = PathTools.Combine(path, child.Name);
                    entry.IsDirectory = child.IsDirectory;
                    entry.TargetName = PathTools.UniqueDissolveName(folder.Parent, child.Name, child.IsDirectory, folder.Name, claimed);
                    entry.Target = PathTools.Combine(folder.Parent, entry.TargetName);
                    claimed.Add(entry.Target);
                    folder.Entries.Add(entry);
                }
                plan.Add(folder);
            }
            return plan;
        }

        /// <summary>执行解散：逐项同卷移动，全部移出后删除空文件夹；中途失败则回滚。</summary>
        internal static DissolveOutcome Execute(List<string> rawPaths)
        {
            DissolveOutcome outcome = new DissolveOutcome();

            string error;
            List<DissolveFolder> plan = BuildPlan(rawPaths, out error);
            if (plan == null)
            {
                outcome.Error = error;
                return outcome;
            }
            outcome.FolderCount = plan.Count;

            List<string[]> moved = new List<string[]>();   // [源路径, 目标路径]
            List<string> removedFolders = new List<string>();
            string current = null;

            try
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    DissolveFolder folder = plan[i];

                    for (int j = 0; j < folder.Entries.Count; j++)
                    {
                        DissolveEntry entry = folder.Entries[j];
                        current = entry.Source;
                        PathTools.Move(entry.Source, entry.Target);
                        RecordMoved(moved, outcome, entry, folder.Path);
                    }

                    // 移动期间若又有新子项落入该文件夹，补做，避免把非空目录当空壳删掉
                    for (int pass = 0; pass < 20; pass++)
                    {
                        List<PathEntry> rest = PathTools.ListChildren(folder.Path);
                        if (rest.Count == 0) break;
                        SortEntries(rest);
                        for (int j = 0; j < rest.Count; j++)
                        {
                            PathEntry child = rest[j];
                            DissolveEntry entry = new DissolveEntry();
                            entry.Folder = folder.Path;
                            entry.FolderName = folder.Name;
                            entry.Name = child.Name;
                            entry.Source = PathTools.Combine(folder.Path, child.Name);
                            entry.IsDirectory = child.IsDirectory;
                            entry.TargetName = PathTools.UniqueDissolveName(folder.Parent, child.Name, child.IsDirectory, folder.Name, null);
                            entry.Target = PathTools.Combine(folder.Parent, entry.TargetName);

                            current = entry.Source;
                            PathTools.Move(entry.Source, entry.Target);
                            RecordMoved(moved, outcome, entry, folder.Path);
                        }
                    }

                    current = folder.Path;
                    if (!PathTools.DeleteEmptyDirectory(folder.Path))
                    {
                        throw new IOException("文件夹未能删除（可能被占用或仍有内容）。");
                    }
                    removedFolders.Add(folder.Path);
                }
            }
            catch (Exception ex)
            {
                outcome.Error = ex.Message;
                outcome.FailedPath = current;
                outcome.RollbackTotal = moved.Count;
                outcome.RolledBack = Rollback(moved, removedFolders, outcome.Unrestored);
                return outcome;
            }

            outcome.MovedCount = moved.Count;
            return outcome;
        }

        private static void RecordMoved(List<string[]> moved, DissolveOutcome outcome, DissolveEntry entry, string folderPath)
        {
            moved.Add(new string[] { entry.Source, entry.Target, folderPath });
            outcome.Moved.Add(entry);
            if (entry.Renamed) outcome.RenamedCount++;
        }

        /// <summary>倒序回滚：先重建被删掉的空壳目录，再把移出的项倒序移回原位。</summary>
        private static int Rollback(List<string[]> moved, List<string> removedFolders, List<string> unrestored)
        {
            for (int i = removedFolders.Count - 1; i >= 0; i--)
            {
                try { PathTools.CreateDirectory(removedFolders[i]); }
                catch { }
            }

            int restored = 0;
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                string source = moved[i][0];
                string target = moved[i][1];
                try
                {
                    string folder = moved[i].Length > 2 ? moved[i][2] : PathTools.ParentOf(source);
                    if (!PathTools.DirectoryExists(folder)) PathTools.CreateDirectory(folder);
                    PathTools.Move(target, source);
                    restored++;
                }
                catch
                {
                    unrestored.Add(target);
                }
            }
            return restored;
        }

        private static bool IsInside(string parent, string child)
        {
            string prefix = parent.TrimEnd('\\') + "\\";
            return child.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static void SortEntries(List<PathEntry> entries)
        {
            entries.Sort(delegate(PathEntry a, PathEntry b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                if (c != 0) return c;
                return StringComparer.Ordinal.Compare(a.Name, b.Name);
            });
        }
    }
}
