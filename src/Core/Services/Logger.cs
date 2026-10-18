using System.Text;

namespace ThisDLL.Core.Services
{
    public class Logger
    {
        private const long MaxFileSizeBytes = 2 * 1024 * 1024;
        private const string LogDirectory = "logs";

        private string _currentLogFile;
        private string _currentLogDate;
        private int _currentFileIndex;
        private readonly object _lock = new();

        public enum LogLevel
        {
            Info,
            Warning,
            Error,
            Debug
        }

        public Logger()
        {
            if (!Directory.Exists(LogDirectory))
            {
                Directory.CreateDirectory(LogDirectory);
            }
            InitializeLogFile();
        }

        private void InitializeLogFile()
        {
            var today = DateTime.Now.ToString("yyyyMMdd");
            var (fileName, index) = GetNextFileName(today);
            _currentLogDate = today;
            _currentFileIndex = index;
            _currentLogFile = Path.Combine(LogDirectory, fileName);
        }

        private (string FileName, int Index) GetNextFileName(string date)
        {
            var existingFiles = Directory.GetFiles(LogDirectory, $"log_{date}*.log")
                .Select(f => new FileInfo(f).Name)
                .Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, $@"log_{date}(_\d+)?\.log$"))
                .ToList();

            if (existingFiles.Count == 0)
            {
                return ($"log_{date}.log", 0);
            }

            var maxIndex = 0;
            foreach (var file in existingFiles)
            {
                var match = System.Text.RegularExpressions.Regex.Match(file, $@"log_{date}(?:_(\d+))?\.log");
                if (match.Success && match.Groups[1].Success)
                {
                    var idx = int.Parse(match.Groups[1].Value);
                    if (idx > maxIndex)
                        maxIndex = idx;
                }
            }

            return ($"log_{date}_{maxIndex + 1}.log", maxIndex + 1);
        }

        private void CheckAndRotate()
        {
            var today = DateTime.Now.ToString("yyyyMMdd");

            if (today != _currentLogDate)
            {
                _currentLogDate = today;
                _currentFileIndex = 0;
                var (fileName, index) = GetNextFileName(today);
                _currentFileIndex = index;
                _currentLogFile = Path.Combine(LogDirectory, fileName);
                return;
            }

            try
            {
                if (File.Exists(_currentLogFile))
                {
                    var fileInfo = new FileInfo(_currentLogFile);
                    if (fileInfo.Length >= MaxFileSizeBytes)
                    {
                        RotateLogFile();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error checking log file size: {ex.Message}");
            }
        }

        private void RotateLogFile()
        {
            try
            {
                var (fileName, index) = GetNextFileName(_currentLogDate);
                _currentFileIndex = index;
                _currentLogFile = Path.Combine(LogDirectory, fileName);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error rotating log file: {ex.Message}");
            }
        }

        public void Log(LogLevel level, string message, Exception ex = null)
        {
            lock (_lock)
            {
                try
                {
                    CheckAndRotate();

                    var sb = new StringBuilder();
                    sb.Append($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}");

                    if (ex != null)
                    {
                        sb.AppendLine();
                        sb.Append($"Exception: {ex.Message}");
                        if (ex.StackTrace != null)
                        {
                            sb.AppendLine();
                            sb.Append($"Stack Trace: {ex.StackTrace}");
                        }
                    }

                    File.AppendAllText(_currentLogFile, sb.ToString() + Environment.NewLine);
                }
                catch (Exception logEx)
                {
                    Console.WriteLine($"Error writing to log: {logEx.Message}");
                }
            }
        }

        public void Info(string message)
        {
            Log(LogLevel.Info, message);
        }

        public void Warning(string message)
        {
            Log(LogLevel.Warning, message);
        }

        public void Error(string message, Exception ex = null)
        {
            Log(LogLevel.Error, message, ex);
        }

        public void Debug(string message)
        {
            Log(LogLevel.Debug, message);
        }

        /// <summary>
        /// 取最近的日志行（可按级别与分类过滤，取**过滤后**的最后 count 行）。
        /// 分类 = 行内 level 之后那个方括号段，如 "[ts] [Debug] [NginxTaskService] ..." 里的 NginxTaskService；
        /// 这是全仓约定俗成的分类写法，过滤按 "] [分类" 前缀匹配（忽略大小写），
        /// 避免把消息正文里恰好出现的同名文本也算进来。
        /// </summary>
        public List<string> GetRecentLogs(int count = 100, LogLevel? level = null, string category = null)
        {
            var logs = new List<string>();
            try
            {
                if (!File.Exists(_currentLogFile)) return logs;

                var lines = File.ReadAllLines(_currentLogFile);
                var filtered = lines.AsEnumerable();

                if (level.HasValue)
                {
                    var levelStr = $"[{level}]";
                    filtered = lines.Where(l => l.Contains(levelStr));
                }

                if (!string.IsNullOrWhiteSpace(category))
                {
                    var token = $"] [{category.Trim()}";
                    filtered = filtered.Where(l => l.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
                }

                logs = filtered.TakeLast(count).ToList();
            }
            catch { }
            return logs;
        }

        public List<string> GetErrors(int count = 100)
        {
            return GetRecentLogs(count, LogLevel.Error);
        }
    }
}
