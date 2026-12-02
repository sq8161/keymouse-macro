// 文件名：AppSettings.cs
// 文件功能：读写应用设置并准备录制目录。
// 文件用途：让录制库随应用保存，兼顾旧版数据和已有目标目录。
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using System.Xml.Serialization;
using MacroPad.Core;

namespace MacroPad
{
    public sealed class AppSettings
    {
        public string RecordDirectory { get; set; }
        public int StopKey { get; set; }

        // 空目录设置表示相对于当前应用的record目录，移动应用后仍可使用默认路径。
        public AppSettings()
        {
            RecordDirectory = "";
            StopKey = WinInput.DefaultStopKey;
        }
    }

    internal sealed class SettingsStore
    {
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(AppSettings));
        private readonly string applicationDirectory;
        private readonly string file;

        internal string DefaultDirectory { get { return Path.Combine(applicationDirectory, "record"); } }
        internal bool Exists { get { return File.Exists(file); } }

        // 设置随应用保存，目录由启动程序提供以正确处理快捷方式和不同工作目录。
        internal SettingsStore(string applicationDirectory)
        {
            this.applicationDirectory = applicationDirectory;
            file = Path.Combine(applicationDirectory, "settings.xml");
        }

        // 首次运行提供默认值。旧配置中的非法热键回退到默认停止键。
        internal AppSettings Load()
        {
            if (!Exists)
                return new AppSettings();
            using (FileStream stream = File.OpenRead(file))
            {
                var settings = (AppSettings)Serializer.Deserialize(stream);
                if (!IsSupportedKey(settings.StopKey))
                    settings.StopKey = WinInput.DefaultStopKey;
                return settings;
            }
        }

        // 接受手工填写的相对目录和Windows环境变量，统一生成可比较的完整路径。
        internal string ResolveDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return DefaultDirectory;
            string expanded = Environment.ExpandEnvironmentVariables(directory.Trim());
            if (Path.IsPathRooted(expanded) && Path.GetPathRoot(expanded).Length < 3)
                throw new ArgumentException("请输入完整目录，例如D:\\录制，或填写相对于应用的目录。");
            string fullPath = Path.GetFullPath(Path.Combine(applicationDirectory, expanded));
            string root = Path.GetPathRoot(fullPath);
            return fullPath.Length == root.Length ? fullPath : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        // 使用功能键避免把日常录制中的字母或鼠标操作当作停止命令。
        internal static bool IsSupportedKey(int key)
        {
            return key >= (int)Keys.F1 && key <= (int)Keys.F24 && key != (int)Keys.F12;
        }

        // 把完整设置写入旁边的临时文件，再一次性提交，保存失败时仍保留上一份设置。
        internal void Save(AppSettings settings)
        {
            string pending = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(pending, FileMode.CreateNew))
                {
                    Serializer.Serialize(stream, settings);
                    stream.Flush(true);
                }
                if (File.Exists(file))
                    File.Replace(pending, file, null);
                else
                    File.Move(pending, file);
            }
            finally
            {
                File.Delete(pending);
            }
        }
    }

    internal sealed class RecordingDirectory
    {
        private const string MacroFileName = "宏记录.xml";
        private const string CombinedFileName = "联合宏记录.xml";
        internal readonly string PathName;
        internal readonly MacroStore Standard;
        internal readonly MacroStore Combined;

        // 每个录制目录沿用原有两份XML，允许直接打开此前保存的录制。
        internal RecordingDirectory(string directory)
        {
            PathName = directory;
            Standard = new MacroStore(Path.Combine(directory, MacroFileName));
            Combined = new MacroStore(Path.Combine(directory, CombinedFileName));
        }

        // 先验证目标目录允许保存，再为缺少文件的目录复制当前录制。
        internal void Prepare(string previousDirectory, List<string> copied)
        {
            Directory.CreateDirectory(PathName);
            string probe = Path.Combine(PathName, Guid.NewGuid().ToString("N") + ".tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose)) { }
            if (SamePath(previousDirectory, PathName))
                return;
            CopyMissing(previousDirectory, MacroFileName, copied);
            CopyMissing(previousDirectory, CombinedFileName, copied);
        }

        // 只为不存在的文件建立副本，先完成临时副本以免留下未复制完的XML。
        private void CopyMissing(string sourceDirectory, string name, List<string> copied)
        {
            string source = Path.Combine(sourceDirectory, name);
            string target = Path.Combine(PathName, name);
            if (!File.Exists(source) || File.Exists(target))
                return;
            string pending = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, pending);
                File.Move(pending, target);
                copied.Add(target);
            }
            finally
            {
                File.Delete(pending);
            }
        }

        // Windows常规目录按忽略大小写的完整路径判断，避免仅修改输入拼写时触发复制。
        internal static bool SamePath(string first, string second)
        {
            return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }

        // 切换失败时只撤回本次创建的副本，已有录制文件不属于回滚范围。
        internal static void UndoCopies(List<string> copied)
        {
            foreach (string file in copied)
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
