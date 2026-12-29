using System;
using System.IO;

namespace Batool
{
    /// <summary>
    /// 静态动词在选中项超过 Player 上限时会被 Shell 降级成只传右键的那一项。
    /// 这里只读查询资源管理器当前选中项数量，用来在真正执行前拦截超量操作。
    /// 查询失败返回 -1，不阻断正常流程。
    /// </summary>
    internal static class SelectionProbe
    {
        internal static int CountSelected(string clickedPath)
        {
            try
            {
                string target = PathTools.CleanInput(clickedPath);
                if (target.Length == 0) return -1;

                Type shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return -1;

                dynamic shell = Activator.CreateInstance(shellType);
                dynamic windows = shell.Windows();
                int windowCount = windows.Count;
                int best = -1;

                for (int i = 0; i < windowCount; i++)
                {
                    try
                    {
                        dynamic window = windows.Item(i);
                        dynamic document = window.Document;
                        dynamic selected = document.SelectedItems();
                        int selectedCount = selected.Count;
                        if (selectedCount <= best) continue;

                        bool contains = false;
                        for (int j = 0; j < selectedCount; j++)
                        {
                            dynamic item = selected.Item(j);
                            string path = item.Path as string;
                            if (path != null && SamePath(path, target))
                            {
                                contains = true;
                                break;
                            }
                        }
                        if (contains) best = selectedCount;
                    }
                    catch
                    {
                        // 某个窗口不是文件列表或已关闭，跳过
                    }
                }
                return best;
            }
            catch
            {
                return -1;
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
    }
}
