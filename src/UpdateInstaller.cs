// 文件名：UpdateInstaller.cs
// 文件功能：在旧进程退出后替换应用文件并启动新版。
// 文件用途：更新时只处理发布包中的程序文件，应用数据留在原目录。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MacroPad
{
    internal static class UpdateInstaller
    {
        private sealed class Replacement
        {
            internal string Target;
            internal string Pending;
            internal string Backup;
            internal bool Added;
        }

        // 从临时副本运行，等待旧程序退出并阻止替换期间另一个实例启动。
        internal static void Run(string[] args)
        {
            try
            {
                string staging = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
                int oldProcess;
                if (args.Length != 3 || !int.TryParse(args[1], out oldProcess) || oldProcess <= 0 || !AppUpdate.IsStagingDirectory(staging))
                    throw new IOException("更新安装参数无效。");
                string target = Path.GetFullPath(args[2]);
                if (!File.Exists(Path.Combine(target, AppUpdate.ExecutableName)))
                    throw new IOException("原应用目录不存在或程序文件已被移动。");
                WaitForExit(oldProcess);
                using (var mutex = new Mutex(false, Program.InstanceMutex))
                {
                    bool acquired;
                    try { acquired = mutex.WaitOne(30000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                        throw new IOException("应用仍在运行，无法安装更新。");
                    try { ReplaceFiles(staging, target); }
                    finally { mutex.ReleaseMutex(); }
                }
                using (Process current = Process.GetCurrentProcess())
                    Process.Start(new ProcessStartInfo(Path.Combine(target, AppUpdate.ExecutableName),
                        "--cleanup-update " + current.Id + " " + AppUpdate.QuotePath(staging)) { UseShellExecute = false, WorkingDirectory = target });
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "更新安装失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // 先拷贝所有候选文件，再依次替换。可执行文件最后替换，出错时逆序回滚。
        internal static void ReplaceFiles(string staging, string target)
        {
            string suffix = ".keymouse-update-" + Guid.NewGuid().ToString("N");
            var changes = new List<Replacement>();
            try
            {
                foreach (string file in AppUpdate.Files)
                {
                    string destination = Path.Combine(target, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    var change = new Replacement { Target = destination, Pending = destination + suffix + ".tmp", Backup = destination + suffix + ".bak" };
                    changes.Add(change);
                    // 复制内容并继承目标目录权限，避免把临时目录的加密属性带入安装目录。
                    using (FileStream source = File.OpenRead(Path.Combine(staging, file)))
                    using (var output = new FileStream(change.Pending, FileMode.CreateNew))
                    {
                        source.CopyTo(output);
                        output.Flush(true);
                    }
                }
                foreach (Replacement change in changes)
                {
                    if (File.Exists(change.Target))
                        File.Replace(change.Pending, change.Target, change.Backup);
                    else
                    {
                        File.Move(change.Pending, change.Target);
                        change.Added = true;
                    }
                }
            }
            catch (Exception error)
            {
                string recoveryError = RollBack(changes);
                if (recoveryError != null)
                    throw new IOException("更新失败，部分程序文件未能恢复。备份文件仍在安装目录。" + Environment.NewLine + recoveryError, error);
                throw;
            }
            finally
            {
                foreach (Replacement change in changes)
                    TryDelete(change.Pending);
            }
            foreach (Replacement change in changes)
                TryDelete(change.Backup);
        }

        // 恢复替换前的备份，并移除本次新增的程序文件，回滚失败时保留备份。
        private static string RollBack(List<Replacement> changes)
        {
            string failure = null;
            for (int index = changes.Count - 1; index >= 0; index--)
            {
                Replacement change = changes[index];
                try
                {
                    if (File.Exists(change.Backup))
                    {
                        if (File.Exists(change.Target)) File.Replace(change.Backup, change.Target, null);
                        else File.Move(change.Backup, change.Target);
                    }
                    else if (change.Added)
                        File.Delete(change.Target);
                }
                catch (IOException error) { failure = error.Message; }
                catch (UnauthorizedAccessException error) { failure = error.Message; }
            }
            return failure;
        }

        // 等待指定进程退出，避免覆盖仍在使用的程序文件。
        internal static void WaitForExit(int processId)
        {
            try
            {
                using (Process process = Process.GetProcessById(processId))
                    if (!process.WaitForExit(30000))
                        throw new IOException("等待原进程退出超时。");
            }
            catch (ArgumentException) { }
        }

        // 清理本次生成的临时文件，个别文件无法删除时不影响已安装版本。
        private static void TryDelete(string file)
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
