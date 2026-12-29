using System;
using System.Collections.Generic;
using System.IO;

namespace Batool
{
    /// <summary>合并预览/结果里的一项：某个源文件夹的一级子项并入新文件夹后的名称。</summary>
    internal sealed class MergeEntry
    {
        internal string Folder;
        internal string FolderName;
        internal string Source;
        internal string Name;
        internal bool IsDirectory;
        internal string TargetName;

        internal bool Renamed
        {
            get { return !string.Equals(Name, TargetName, StringComparison.Ordinal); }
        }
    }

    /// <summary>一个参与合并的源文件夹及其一级子项。</summary>
    internal sealed class MergeFolder
    {
        internal string Path;
        internal string Name;
        internal readonly List<MergeEntry> Entries = new List<MergeEntry>();
    }

    /// <summary>合并预览：公共父目录 + 每个源文件夹的条目（目标名已按冲突规则算好）。</summary>
    internal sealed class MergePlan
    {
        internal string Parent;
        internal readonly List<MergeFolder> Folders = new List<MergeFolder>();
        internal readonly List<MergeEntry> Entries = new List<MergeEntry>();
    }

    /// <summary>合并执行结果：成功时 Error 为 null；失败时带回回滚情况。</summary>
    internal sealed class MergeOutcome
    {
        internal string NewFolder;
        internal int FolderCount;
        internal int MovedCount;
        internal int RenamedCount;
        internal readonly List<MergeEntry> Moved = new List<MergeEntry>();
        internal string Error;
        internal string FailedPath;
        internal int RollbackTotal;
        internal int RolledBack;
        internal readonly List<string> Unrestored = new List<string>();
        internal bool NewFolderRemoved;
    }

    /// <summary>
    /// 合并文件夹：在选中文件夹的公共父目录里新建文件夹，把各源文件夹的一级子项平铺合并进去，
    /// 然后删除变空的源文件夹。只拆一级、不递归；同名冲突按「原名 (源文件夹名)」自动重命名，
    /// 仍冲突追加 (2)、(3)…。中途失败会倒序回滚：重建源文件夹、把条目移回、删掉新文件夹。
    /// 本类不依赖 WinForms，便于单独编译做功能验证。
    /// </summary>
    internal static class MergeOp
    {
        /// <summary>校验选中项：必须是同一父目录下的文件夹，且互不嵌套；不满足返回 null 并给出原因。</summary>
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
                    error = "不能合并驱动器根目录：\r\n" + p;
                    return null;
                }
                if (PathTools.IsUncShareRoot(p))
                {
                    error = "不能合并网络共享根目录：\r\n" + p;
                    return null;
                }
                if (PathTools.FileExists(p))
                {
                    error = "只能合并文件夹，选中项里有文件：\r\n" + p;
                    return null;
                }
                if (!PathTools.DirectoryExists(p))
                {
                    error = "选中的文件夹已不存在或无法访问：\r\n" + p;
                    return null;
                }
                if (PathTools.IsReparseLink(p))
                {
                    error = "不能合并符号链接或目录联接点：\r\n" + p;
                    return null;
                }
                string par = PathTools.ParentOf(p);
                if (par.Length == 0)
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
                        error = "选中的文件夹存在嵌套关系，无法同时合并：\r\n" + folders[i] + "\r\n" + folders[j];
                        return null;
                    }
                }
            }

            string parent = PathTools.ParentOf(folders[0]);
            for (int i = 1; i < folders.Count; i++)
            {
                string par = PathTools.ParentOf(folders[i]);
                if (!string.Equals(parent, par, StringComparison.OrdinalIgnoreCase))
                {
                    error = "选中的文件夹不在同一个文件夹里，无法合并到同一个新文件夹：\r\n" + parent + "\r\n" + par;
                    return null;
                }
            }
            return folders;
        }

        /// <summary>只读预览：列出各源文件夹的一级子项，并按执行顺序模拟同名冲突得到目标名称。</summary>
        internal static MergePlan BuildPlan(List<string> rawPaths, out string error)
        {
            List<string> folders = Validate(rawPaths, out error);
            if (folders == null) return null;

            MergePlan plan = new MergePlan();
            plan.Parent = PathTools.ParentOf(folders[0]);
            HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < folders.Count; i++)
            {
                string path = folders[i];
                MergeFolder folder = new MergeFolder();
                folder.Path = path;
                folder.Name = PathTools.LeafOf(path);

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
                    MergeEntry entry = new MergeEntry();
                    entry.Folder = path;
                    entry.FolderName = folder.Name;
                    entry.Name = child.Name;
                    entry.Source = PathTools.Combine(path, child.Name);
                    entry.IsDirectory = child.IsDirectory;
                    entry.TargetName = PathTools.UniqueNameInSet(child.Name, child.IsDirectory, folder.Name, taken);
                    taken.Add(entry.TargetName);
                    folder.Entries.Add(entry);
                    plan.Entries.Add(entry);
                }
                plan.Folders.Add(folder);
            }
            return plan;
        }

        /// <summary>执行合并：新建文件夹，把各源文件夹的一级子项移入，删掉空源文件夹；失败回滚。</summary>
        internal static MergeOutcome Execute(List<string> rawPaths, string newFolderName)
        {
            MergeOutcome outcome = new MergeOutcome();

            string error;
            MergePlan plan = BuildPlan(rawPaths, out error);
            if (plan == null)
            {
                outcome.Error = error;
                return outcome;
            }
            if (!PathTools.ValidateName(newFolderName, out error))
            {
                outcome.Error = error;
                return outcome;
            }

            string newFolder = PathTools.Combine(plan.Parent, newFolderName);
            if (PathTools.Exists(newFolder))
            {
                outcome.Error = "该位置已存在同名文件或文件夹：" + newFolder;
                return outcome;
            }

            outcome.NewFolder = newFolder;
            outcome.FolderCount = plan.Folders.Count;

            List<string[]> moved = new List<string[]>();   // [源路径, 目标路径, 源文件夹]
            List<string> removedFolders = new List<string>();
            bool created = false;
            string current = null;

            try
            {
                current = newFolder;
                PathTools.CreateDirectory(newFolder);
                created = true;

                for (int i = 0; i < plan.Folders.Count; i++)
                {
                    MergeFolder folder = plan.Folders[i];

                    for (int j = 0; j < folder.Entries.Count; j++)
                    {
                        MergeEntry entry = folder.Entries[j];
                        string target = PathTools.Combine(newFolder, entry.TargetName);
                        current = entry.Source;
                        PathTools.Move(entry.Source, target);
                        RecordMoved(moved, outcome, entry, folder.Path, target);
                    }

                    // 移动期间若又有新子项落入源文件夹，补做，避免把非空目录当空壳删掉
                    for (int pass = 0; pass < 20; pass++)
                    {
                        List<PathEntry> rest = PathTools.ListChildren(folder.Path);
                        if (rest.Count == 0) break;
                        SortEntries(rest);
                        for (int j = 0; j < rest.Count; j++)
                        {
                            PathEntry child = rest[j];
                            MergeEntry entry = new MergeEntry();
                            entry.Folder = folder.Path;
                            entry.FolderName = folder.Name;
                            entry.Name = child.Name;
                            entry.Source = PathTools.Combine(folder.Path, child.Name);
                            entry.IsDirectory = child.IsDirectory;
                            entry.TargetName = PathTools.UniqueDissolveName(newFolder, child.Name, child.IsDirectory, folder.Name, null);
                            string target = PathTools.Combine(newFolder, entry.TargetName);
                            current = entry.Source;
                            PathTools.Move(entry.Source, target);
                            RecordMoved(moved, outcome, entry, folder.Path, target);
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
                if (created) outcome.NewFolderRemoved = PathTools.DeleteEmptyDirectory(newFolder);
                return outcome;
            }

            outcome.MovedCount = moved.Count;
            return outcome;
        }

        private static void RecordMoved(List<string[]> moved, MergeOutcome outcome, MergeEntry entry, string folderPath, string target)
        {
            moved.Add(new string[] { entry.Source, target, folderPath });
            outcome.Moved.Add(entry);
            if (entry.Renamed) outcome.RenamedCount++;
        }

        /// <summary>倒序回滚：先重建被删掉的源文件夹，再把移出的项倒序移回各自源文件夹。</summary>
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
