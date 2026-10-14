using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// 前端包差异化部署：把 ZIP 包解压到 web 内容根目录，按内容 SHA-256 与上一版清单比对，
    /// 仅写入新增/变更文件、删除上一版清单中存在但新版已移除的文件。安全约束：绝不删除清单外由运维手动放入的文件。
    /// </summary>
    public sealed class WebContentDeployer
    {
        private const string ManifestFileName = ".deploy-manifest.json";
        private const int MaxSample = 500;

        public sealed class DiffResult
        {
            public int Added { get; set; }
            public int Changed { get; set; }
            public int Removed { get; set; }
            public List<string> AddedFiles { get; set; } = new();
            public List<string> ChangedFiles { get; set; } = new();
            public List<string> RemovedFiles { get; set; } = new();
        }

        /// <summary>部署 ZIP 包到 rootDir（差异化），返回本次变更摘要并刷新清单。</summary>
        public DiffResult Deploy(string zipPath, string rootDir, IPluginLogger logger)
        {
            var result = new DiffResult();
            Directory.CreateDirectory(rootDir);

            var manifestPath = Path.Combine(rootDir, ManifestFileName);
            var oldManifest = LoadManifest(manifestPath);

            // 解压到临时目录后逐文件比对，避免半途失败污染线上目录
            var tempDir = Path.Combine(Path.GetTempPath(), "thisdll-nginx-deploy-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                Directory.CreateDirectory(tempDir);

                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    ExtractArchive(archive, tempDir);
                }

                var newManifest = BuildManifest(tempDir);

                var newKeys = new HashSet<string>(newManifest.Keys);
                var oldKeys = new HashSet<string>(oldManifest.Keys);

                // 新增 + 变更
                foreach (var kvp in newManifest)
                {
                    var rel = kvp.Key;
                    var target = Path.Combine(rootDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!oldManifest.ContainsKey(rel))
                    {
                        WriteFileSafe(tempDir, rel, target);
                        AddSample(result.AddedFiles, rel);
                        result.Added++;
                    }
                    else if (!string.Equals(oldManifest[rel], kvp.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        WriteFileSafe(tempDir, rel, target);
                        AddSample(result.ChangedFiles, rel);
                        result.Changed++;
                    }
                }

                // 删除（仅限旧清单中存在、且新包已移除的文件；不碰清单外文件）
                foreach (var rel in oldKeys)
                {
                    if (newKeys.Contains(rel)) continue;
                    var target = Path.Combine(rootDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    try
                    {
                        if (File.Exists(target))
                        {
                            File.Delete(target);
                            AddSample(result.RemovedFiles, rel);
                            result.Removed++;
                        }
                    }
                    catch (Exception ex)
                    {
                        logger?.Warning($"[WebDeploy] 删除文件失败 {rel}：{ex.Message}");
                    }
                }

                SaveManifest(manifestPath, newManifest);
                logger?.Info($"[WebDeploy] 部署完成：新增 {result.Added}，变更 {result.Changed}，删除 {result.Removed}（根目录 {rootDir}）");
                return result;
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
                catch { }
            }
        }

        /// <summary>计算 ZIP 包的文件清单（相对路径 -> SHA-256，十六进制小写），供后台差异化预览使用。</summary>
        public static Dictionary<string, string> ComputePackageManifest(string zipPath)
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var tempDir = Path.Combine(Path.GetTempPath(), "thisdll-nginx-manifest-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                Directory.CreateDirectory(tempDir);
                ExtractArchive(archive, tempDir);
                return BuildManifest(tempDir);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
                catch { }
            }
        }

        // ---------- 内部辅助 ----------

        private static void ExtractArchive(System.IO.Compression.ZipArchive archive, string destDir)
        {
            var rootFull = Path.GetFullPath(destDir);
            foreach (var entry in archive.Entries)
            {
                var fullName = entry.FullName.Replace('\\', '/');
                if (fullName.EndsWith("/")) continue; // 目录项跳过

                // 防目录穿越（Zip Slip）：解析后的绝对路径必须仍位于目标目录内
                var target = Path.GetFullPath(Path.Combine(destDir, fullName));
                if (!target.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"前端包包含非法路径条目：{entry.FullName}");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
            }
        }

        private static Dictionary<string, string> BuildManifest(string dir)
        {
            var manifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(dir.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (rel.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
                manifest[rel] = HashFile(file);
            }
            return manifest;
        }

        private static string HashFile(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }

        private static void WriteFileSafe(string sourceDir, string rel, string target)
        {
            var source = Path.Combine(sourceDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, true);
        }

        private static Dictionary<string, string> LoadManifest(string path)
        {
            if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var files = doc.RootElement.GetProperty("files");
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in files.EnumerateObject())
                {
                    map[prop.Name] = prop.Value.GetString() ?? "";
                }
                return map;
            }
            catch
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static void SaveManifest(string path, Dictionary<string, string> manifest)
        {
            var obj = new Dictionary<string, object> { ["generatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), ["files"] = manifest };
            File.WriteAllText(path, JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = false }), new UTF8Encoding(false));
        }

        private static void AddSample(List<string> list, string rel)
        {
            if (list.Count < MaxSample) list.Add(rel);
        }
    }
}
