// 文件名：AppUpdate.cs
// 文件功能：检查GitHub发布版本、校验并准备更新包。
// 文件用途：供关于窗口发现新版本，并在用户确认后启动安装进程。
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MacroPad
{
    internal static class AppUpdate
    {
        internal const string Repository = "https://github.com/sq8161/keymouse-macro";
        internal const string ReleasePage = Repository + "/releases/latest";
        internal const string ExecutableName = "键鼠宏操作.exe";
        private const string StagingPrefix = "keymouse-update-";
        private const string ReleasePath = "/sq8161/keymouse-macro/releases/tag/";
        private const string PackageRoot = "键鼠宏操作/";
        internal static readonly string[] Files =
        {
            "键鼠宏操作.exe.config", "runtime/MacroPad.Core.dll", "使用说明.txt", "LICENSE", "app-icon.ico", ExecutableName
        };

        // 每次检查获取新的跳转地址，避免匿名API额度和GitHub缓存影响版本结果。
        internal static async Task<Version> CheckLatestAsync()
        {
            using (var client = CreateClient())
            using (var request = new HttpRequestMessage(HttpMethod.Head, ReleasePage + "?check=" + Guid.NewGuid().ToString("N")))
            {
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using (HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false))
                {
                    if (response.Headers.Location == null || (response.StatusCode != HttpStatusCode.Redirect &&
                        response.StatusCode != HttpStatusCode.MovedPermanently && response.StatusCode != HttpStatusCode.TemporaryRedirect &&
                        (int)response.StatusCode != 308))
                        throw new IOException("GitHub未返回最新正式版，HTTP状态码为" + (int)response.StatusCode + "。");
                    return ParseReleaseVersion(new Uri(new Uri(ReleasePage), response.Headers.Location));
                }
            }
        }

        // 验证跳转确实来自本仓库的正式版本标签，再解析三个版本字段。
        internal static Version ParseReleaseVersion(Uri release)
        {
            if (release.Scheme != Uri.UriSchemeHttps || release.Host != "github.com" || !release.IsDefaultPort ||
                !release.AbsolutePath.StartsWith(ReleasePath, StringComparison.Ordinal))
                throw new IOException("GitHub返回了无法识别的发布地址。");
            string tag = release.AbsolutePath.Substring(ReleasePath.Length);
            Version version;
            if (!Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") || !Version.TryParse(tag.Substring(1), out version))
                throw new IOException("最新发布的版本标签格式无法识别。");
            return version;
        }

        // 使用同一发布页的SHA-256文件校验ZIP，再解包并验证EXE版本。
        internal static async Task<string> PrepareAsync(Version version)
        {
            string label = version.ToString(3);
            string filename = "keymouse-macro-" + label + "-windows.zip";
            string url = Repository + "/releases/download/v" + label + "/" + filename;
            using (var client = CreateClient())
            {
                byte[] checksum = await ReadAssetAsync(client, new Uri(url + ".sha256")).ConfigureAwait(false);
                byte[] package = await ReadAssetAsync(client, new Uri(url)).ConfigureAwait(false);
                CheckHash(package, Encoding.UTF8.GetString(checksum), filename);
                return StagePackage(package, version);
            }
        }

        // 为更新请求设置超时和下载上限，重定向由下载逻辑逐次验证。
        private static HttpClient CreateClient()
        {
            // 现有构建器生成面向旧版CLR的程序元数据，显式启用GitHub支持的TLS 1.2。
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            client.Timeout = TimeSpan.FromSeconds(40);
            client.MaxResponseContentBufferSize = 64 * 1024 * 1024;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("KeyMouseMacro-Updater/1.0");
            return client;
        }

        // 只跟随GitHub的HTTPS发布资源重定向，避免下载被转移到无关地址。
        private static async Task<byte[]> ReadAssetAsync(HttpClient client, Uri location)
        {
            for (int redirect = 0; redirect < 5; redirect++)
            {
                if (location.Scheme != Uri.UriSchemeHttps || !location.IsDefaultPort ||
                    (location.Host != "github.com" && location.Host != "release-assets.githubusercontent.com" && location.Host != "objects.githubusercontent.com"))
                    throw new IOException("更新文件的下载地址无法验证。");
                using (HttpResponseMessage response = await client.GetAsync(location).ConfigureAwait(false))
                {
                    int status = (int)response.StatusCode;
                    if (status >= 300 && status < 400 && response.Headers.Location != null)
                    {
                        location = new Uri(location, response.Headers.Location);
                        continue;
                    }
                    if (!response.IsSuccessStatusCode)
                        throw new IOException("GitHub更新文件下载失败，HTTP状态码为" + status + "。");
                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
            throw new IOException("GitHub更新文件的重定向次数过多。");
        }

        // 校验文件必须明确对应待安装ZIP，并包含完整的SHA-256摘要。
        internal static void CheckHash(byte[] package, string checksum, string filename)
        {
            var match = Regex.Match(checksum.Trim(), @"\A([a-fA-F0-9]{64})[ \t]+\*?" + Regex.Escape(filename) + @"\z");
            using (SHA256 sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "");
                if (!match.Success || !actual.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("更新包SHA-256校验失败，请从GitHub发布页重新下载。");
            }
        }

        // 只取约定的程序文件，拒绝缺项、重复项及与标签版本不符的EXE。
        internal static string StagePackage(byte[] package, Version version)
        {
            string staging = Path.Combine(Path.GetTempPath(), StagingPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                using (var stream = new MemoryStream(package))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (string file in Files)
                    {
                        ZipArchiveEntry entry = zip.Entries.SingleOrDefault(item => item.FullName == PackageRoot + file);
                        if (entry == null || entry.Length <= 0 || entry.Length > 32 * 1024 * 1024)
                            throw new IOException("更新包缺少有效的程序文件“" + file + "”。");
                        string output = Path.Combine(staging, file);
                        Directory.CreateDirectory(Path.GetDirectoryName(output));
                        using (Stream source = entry.Open())
                        using (FileStream target = File.Create(output))
                            source.CopyTo(target);
                    }
                }
                Version actual = System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(staging, ExecutableName)).Version;
                if (actual.ToString(3) != version.ToString(3))
                    throw new IOException("更新包的程序版本与发布标签不一致。");
                return staging;
            }
            catch
            {
                CleanStaging(staging);
                throw;
            }
        }

        // 让已校验的新EXE从临时目录运行，原进程退出后才能替换磁盘文件。
        internal static void BeginInstall(string staging)
        {
            string target = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (target.Length == 2 && target[1] == Path.VolumeSeparatorChar)
                target += Path.DirectorySeparatorChar;
            using (Process current = Process.GetCurrentProcess())
            using (Process helper = Process.Start(new ProcessStartInfo(Path.Combine(staging, ExecutableName),
                "--apply-update " + current.Id + " " + QuotePath(target)) { UseShellExecute = false, WorkingDirectory = staging }))
            {
                if (helper == null)
                    throw new IOException("无法启动更新安装程序。");
            }
        }

        // 为Windows命令行引用完整目录，特殊处理盘符根目录的尾随分隔符。
        internal static string QuotePath(string path)
        {
            return "\"" + path + (path.EndsWith("\\", StringComparison.Ordinal) ? "\\" : "") + "\"";
        }

        // 只清理本程序创建的临时目录中的已知文件，不递归删除任意目录。
        internal static void CleanStaging(string staging)
        {
            if (!IsStagingDirectory(staging))
                return;
            try
            {
                string runtime = Path.Combine(staging, "runtime");
                if (IsLink(staging) || IsLink(runtime))
                    return;
                foreach (string file in Files)
                {
                    string path = Path.Combine(staging, file);
                    if (File.Exists(path)) File.Delete(path);
                }
                if (Directory.Exists(runtime)) Directory.Delete(runtime);
                if (Directory.Exists(staging)) Directory.Delete(staging);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // 识别由本应用创建的临时目录，避免把安装目录当作更新缓存。
        internal static bool IsStagingDirectory(string path)
        {
            string directory = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(directory);
            Guid identifier;
            return string.Equals(Path.GetDirectoryName(directory), temp, StringComparison.OrdinalIgnoreCase) &&
                name.StartsWith(StagingPrefix, StringComparison.Ordinal) && Guid.TryParseExact(name.Substring(StagingPrefix.Length), "N", out identifier);
        }

        // 清理前检查目录是否被重定向到其他磁盘位置。
        private static bool IsLink(string directory)
        {
            return Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
        }
    }
}
