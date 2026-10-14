using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ThisDLL.Updater;

/// <summary>升级任务描述（主程序写入的 job.json）</summary>
internal sealed class UpdateJob
{
    public string TaskId { get; set; }
    public string Version { get; set; }
    public string MainExePath { get; set; }
    public string MainProcessName { get; set; }
    public string PackagePath { get; set; }
    public string Sha256 { get; set; }
    public int VerifyTimeoutSec { get; set; } = 60;
}

internal static class Program
{
    private static readonly JsonSerializerOptions JobJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static int Main(string[] args)
    {
        var jobArg = args.FirstOrDefault(a => a.StartsWith("--job=", StringComparison.OrdinalIgnoreCase));
        if (jobArg == null)
        {
            Console.Error.WriteLine("Usage: ThisDLL.Updater.exe --job=<job.json>");
            return 1;
        }

        var jobPath = jobArg.Substring("--job=".Length).Trim('"');
        if (!File.Exists(jobPath))
        {
            Console.Error.WriteLine($"Job file not found: {jobPath}");
            return 1;
        }

        UpdateJob job;
        try
        {
            job = JsonSerializer.Deserialize<UpdateJob>(File.ReadAllText(jobPath), JobJsonOptions);
        }
        catch (JsonException ex)
        {
            Console.Error.WriteLine($"Job file parse error: {ex.Message}");
            return 1;
        }
        if (job == null || string.IsNullOrEmpty(job.TaskId) || string.IsNullOrEmpty(job.PackagePath))
        {
            Console.Error.WriteLine("Invalid job file.");
            return 1;
        }

        var appDir = Path.GetDirectoryName(Path.GetFullPath(job.MainExePath));
        var updatesDir = Path.Combine(appDir, "updates");
        var backupDir = Path.Combine(appDir, "backups", job.TaskId);
        Directory.CreateDirectory(updatesDir);

        Console.WriteLine($"[Updater] task={job.TaskId} version={job.Version}");

        // 1. 等待主进程退出（最多 60 秒，超时放弃本轮，主程序继续运行）
        if (!WaitMainExit(job.MainProcessName, TimeSpan.FromSeconds(60)))
        {
            Console.Error.WriteLine("[Updater] 主进程未在 60 秒内退出，放弃本次升级");
            return 3;
        }

        // 2. 备份当前程序目录（排除 updates/backups/logs/data）
        try
        {
            Backup(appDir, backupDir);
            Console.WriteLine($"[Updater] 已备份至 {backupDir}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Updater] 备份失败：{ex.Message}");
            return 1;
        }

        // 3. 解压并替换（失败自动回滚）
        try
        {
            ExtractAndReplace(job.PackagePath, appDir);
            Console.WriteLine("[Updater] 文件替换完成");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Updater] 替换失败，执行回滚：{ex.Message}");
            Rollback(backupDir, appDir);
            return 2;
        }

        // 4. 拉起新版本（带 --post-upgrade-verify 自检参数）
        string verifyOk;
        try
        {
            var exeName = Path.GetFileName(job.MainExePath);
            var startInfo = new ProcessStartInfo(Path.Combine(appDir, exeName), $"--post-upgrade-verify={job.TaskId}")
            {
                WorkingDirectory = appDir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(startInfo);
            Console.WriteLine("[Updater] 已拉起新版本，等待自检结果");

            verifyOk = Path.Combine(updatesDir, $"verify-{job.TaskId}.ok");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Updater] 拉起新版本失败：{ex.Message}");
            Rollback(backupDir, appDir);
            Relaunch(job, appDir);
            return 2;
        }

        // 5. 等待自检标记（超时回滚）
        var timeout = TimeSpan.FromSeconds(Math.Max(job.VerifyTimeoutSec, 15));
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(verifyOk))
            {
                Console.WriteLine("[Updater] 自检通过，升级成功");
                CleanupStaleVerifyMarks(updatesDir, job.TaskId);
                return 0;
            }
            Thread.Sleep(1000);
        }

        Console.Error.WriteLine("[Updater] 自检超时，执行回滚");
        Rollback(backupDir, appDir);
        Relaunch(job, appDir);
        return 2;
    }

    private static bool WaitMainExit(string processName, TimeSpan timeout)
    {
        if (string.IsNullOrEmpty(processName)) return true;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var running = Process.GetProcessesByName(processName).Any(p => !p.HasExited);
            if (!running) return true;
            Thread.Sleep(500);
        }
        return !Process.GetProcessesByName(processName).Any(p => !p.HasExited);
    }

    private static readonly string[] ExcludedDirs = { "updates", "backups", "logs", "data" };

    // Updater 自身文件：运行时不能被备份/替换/回滚触碰，否则覆盖正在运行的
    // exe/DLL 触发文件锁导致未处理异常（Onova 的做法是把 updater 放到应用目录
    // 之外的 %LocalAppData%；这里退一步——直接排除自身文件集，效果等价且无架构改动）
    private static readonly string[] ExcludedFilePrefixes = ComputeSelfFilePrefixes();

    private static string[] ComputeSelfFilePrefixes()
    {
        try
        {
            var selfExe = Process.GetCurrentProcess().MainModule?.FileName ?? "ThisDLL.Updater.exe";
            var baseName = Path.GetFileNameWithoutExtension(selfExe); // 例如 "ThisDLL.Updater"
            return new[] { baseName };
        }
        catch
        {
            return new[] { "ThisDLL.Updater" };
        }
    }

    private static void Backup(string appDir, string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        CopyDirectory(appDir, backupDir, excludedDirs: ExcludedDirs, excludedFilePrefixes: ExcludedFilePrefixes);
    }

    private static void ExtractAndReplace(string packagePath, string appDir)
    {
        var extractDir = Path.Combine(Path.GetDirectoryName(packagePath)!, "extracted");
        if (Directory.Exists(extractDir))
        {
            Directory.Delete(extractDir, true);
        }
        Directory.CreateDirectory(extractDir);

        using (var archive = ZipFile.OpenRead(packagePath))
        {
            foreach (var entry in archive.Entries)
            {
                var destPath = Path.GetFullPath(Path.Combine(extractDir, entry.FullName));
                if (!destPath.StartsWith(extractDir, StringComparison.OrdinalIgnoreCase))
                {
                    continue; // 防路径穿越
                }
                if (entry.FullName.EndsWith("/") || string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destPath);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                using var entryStream = entry.Open();
                using var target = File.Create(destPath);
                entryStream.CopyTo(target);
            }
        }

        // 替换主程序目录（锁定文件重试 3 次；排除 updater 自身文件，避免覆盖运行中的 exe）
        CopyDirectory(extractDir, appDir, excludedDirs: null, overwrite: true,
            retryLocked: true, excludedFilePrefixes: ExcludedFilePrefixes);
        Directory.Delete(extractDir, true);
    }

    private static void Rollback(string backupDir, string appDir)
    {
        if (!Directory.Exists(backupDir))
        {
            Console.Error.WriteLine("[Updater] 无可用备份，无法回滚");
            return;
        }
        CopyDirectory(backupDir, appDir, excludedDirs: ExcludedDirs, overwrite: true,
            retryLocked: true, excludedFilePrefixes: ExcludedFilePrefixes);
        Console.WriteLine("[Updater] 已回滚至旧版本");
    }

    private static void Relaunch(UpdateJob job, string appDir)
    {
        try
        {
            Process.Start(new ProcessStartInfo(job.MainExePath)
            {
                WorkingDirectory = appDir,
                UseShellExecute = false
            });
            Console.WriteLine("[Updater] 已重新拉起旧版本主程序");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Updater] 拉起旧版本失败：{ex.Message}");
        }
    }

    private static void CleanupStaleVerifyMarks(string updatesDir, string currentTaskId)
    {
        try
        {
            foreach (var file in Directory.GetFiles(updatesDir, "verify-*.ok"))
            {
                if (!Path.GetFileName(file).Equals($"verify-{currentTaskId}.ok", StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                }
            }
        }
        catch { }
    }

    private static void CopyDirectory(string sourceDir, string targetDir,
        string[] excludedDirs, bool overwrite = false, bool retryLocked = false,
        string[] excludedFilePrefixes = null)
    {
        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, dir);
            if (excludedDirs != null && excludedDirs.Any(d =>
                    relative.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            Directory.CreateDirectory(Path.Combine(targetDir, relative));
        }

        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            if (excludedDirs != null && excludedDirs.Any(d =>
                    relative.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // 排除 updater 自身文件（按文件名前缀匹配，覆盖 exe/dll/json/pdb 等）
            if (excludedFilePrefixes != null)
            {
                var fileName = Path.GetFileName(file);
                if (excludedFilePrefixes.Any(p =>
                        fileName.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
            }

            var destFile = Path.Combine(targetDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);

            const int maxRetry = 3;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Copy(file, destFile, overwrite);
                    break;
                }
                catch (IOException) when (retryLocked && attempt < maxRetry)
                {
                    Thread.Sleep(500);
                }
            }
        }
    }
}