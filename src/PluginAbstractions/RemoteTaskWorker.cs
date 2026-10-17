using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>单个远程任务的执行结果（由 worker 统一上报）</summary>
    public sealed class RemoteTaskResult
    {
        public string TaskId { get; set; }
        public bool Ok { get; set; }
        public string Message { get; set; } = "";
        public object Payload { get; set; } = new { };
    }

    /// <summary>
    /// 轮询式远程任务 worker 的配置：把原先四份各写一遍的「轮询 + 门控 + 退避 + 上报」收拢为参数，
    /// 各服务只需提供「取任务/上报 的路径」与「怎么执行」。
    /// </summary>
    public sealed class RemoteTaskOptions
    {
        /// <summary>日志标识，如 "Log" / "nginx"</summary>
        public string Name { get; set; } = "task";
        /// <summary>控制中心基地址（各服务自取，如 () =&gt; _serverConfigService.ResolveBaseUrl()）</summary>
        public Func<string> BaseUrlProvider { get; set; } = () => "";
        /// <summary>本机设备 Id</summary>
        public Func<string> DeviceIdProvider { get; set; } = () => "";
        /// <summary>取任务路径（不含 deviceId 查询串），如 "/api/terminal/logs/tasks"</summary>
        public string TasksPath { get; set; }
        /// <summary>上报路径，如 "/api/terminal/logs/report"</summary>
        public string ReportPath { get; set; }
        /// <summary>轮询周期（秒）</summary>
        public Func<int> IntervalSecProvider { get; set; } = () => 30;
        /// <summary>是否拉取任务（false 时仅空转，供插件 enabled 门控；不影响循环存活以便热开启）</summary>
        public Func<bool> EnabledProvider { get; set; } = () => true;
        /// <summary>执行器：入参为单个任务 JSON，返回执行结果</summary>
        public Func<JsonElement, CancellationToken, Task<RemoteTaskResult>> Executor { get; set; }

        /// <summary>
        /// 执行前置条件（典型：机器空闲）。返回 false 时**不执行、不上报、不丢弃**本批任务，
        /// 留待条件满足的下一轮再执行——用于 nginx/system 这类「后台会反复返回未上报任务」的服务。
        /// 默认恒为 true（如日志任务，取到即执行上报）。
        /// </summary>
        public Func<bool> CanExecuteProvider { get; set; } = () => true;

        /// <summary>因前置条件不满足而暂缓时回调（入参为本批待执行任务数；调用方自行节流日志）</summary>
        public Action<int> OnHold { get; set; } = _ => { };
        /// <summary>单次请求超时（毫秒）</summary>
        public int TimeoutMs { get; set; } = 5000;
        /// <summary>轮询周期下限（秒）</summary>
        public int MinIntervalSec { get; set; } = 5;
        /// <summary>失败退避上限（秒）</summary>
        public int MaxBackoffSec { get; set; } = 900;
        /// <summary>日志输出（Info/Warning/Debug 由调用方决定语义，此处仅传文本）</summary>
        public Action<string> Log { get; set; } = _ => { };
    }

    /// <summary>
    /// 通用「轮询控制中心任务 → 执行 → 上报」worker（终端侧）。
    /// 统一实现现四份服务各自的重复逻辑：**周期轮询 + 可门控 + 失败指数退避 + 逐任务执行 + 结果上报 + 密钥头**。
    /// 认证头由 <see cref="PluginTerminalAuth"/> 自动附加（读主程序目录 settings.xml 的 TerminalApiKey）。
    /// 约束：任何异常都内部消化，绝不向调用方抛出，也不阻塞宿主启动。
    /// </summary>
    public sealed class RemoteTaskWorker : IDisposable
    {
        private static readonly HttpClient HttpClient = new(PluginTerminalAuth.CreateHandler())
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
        };

        private readonly RemoteTaskOptions _opt;
        private CancellationTokenSource _cts;
        private Task _loop;
        private int _failures;

        public RemoteTaskWorker(RemoteTaskOptions options)
        {
            _opt = options ?? throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(_opt.TasksPath) || string.IsNullOrWhiteSpace(_opt.ReportPath))
                throw new ArgumentException("TasksPath / ReportPath 不能为空");
            if (_opt.Executor == null)
                throw new ArgumentException("Executor 不能为空");
        }

        public void Start()
        {
            if (_loop != null) return;
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoop(_cts.Token));
            _opt.Log($"[{_opt.Name}] 任务轮询已启动（周期={_opt.IntervalSecProvider()}s）");
        }

        private async Task RunLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_opt.EnabledProvider())
                    {
                        await PollOnceAsync(token);
                        Interlocked.Exchange(ref _failures, 0);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    var n = Interlocked.Increment(ref _failures);
                    _opt.Log($"[{_opt.Name}] 轮询失败（第 {n} 次）：{ex.Message}");
                }

                try { await Task.Delay(TimeSpan.FromSeconds(NextIntervalSec()), token); }
                catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>下次等待：正常为配置周期；连续失败按 2 的幂退避（上限 MaxBackoffSec）</summary>
        private int NextIntervalSec()
        {
            var baseSec = Math.Max(_opt.MinIntervalSec, _opt.IntervalSecProvider());
            var failures = Volatile.Read(ref _failures);
            if (failures == 0) return baseSec;
            var factor = Math.Pow(2, Math.Min(failures - 1, 4));
            return (int)Math.Min(baseSec * factor, _opt.MaxBackoffSec);
        }

        private async Task PollOnceAsync(CancellationToken token)
        {
            var baseUrl = _opt.BaseUrlProvider();
            if (string.IsNullOrEmpty(baseUrl)) return;

            var deviceId = _opt.DeviceIdProvider();
            var url = $"{baseUrl}{_opt.TasksPath}?deviceId={Uri.EscapeDataString(deviceId ?? "")}";

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(_opt.TimeoutMs);
            using var response = await HttpClient.GetAsync(url, cts.Token);
            if (!response.IsSuccessStatusCode) return;

            var body = await response.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return;

            foreach (var task in data.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();

                // 前置条件（如机器空闲）不满足：本批全部暂缓——不执行、不上报、不丢弃，
                // 下一轮若有任务仍会被返回（nginx/system 语义），届时条件可能已满足。
                if (!_opt.CanExecuteProvider())
                {
                    _opt.OnHold(data.GetArrayLength());
                    return;
                }

                RemoteTaskResult result;
                try
                {
                    result = await _opt.Executor(task, token) ?? new RemoteTaskResult { Ok = false, Message = "执行器未返回结果" };
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    result = new RemoteTaskResult { Ok = false, Message = ex.Message };
                }

                await ReportAsync(baseUrl, deviceId, task, result, token);
            }
        }

        private async Task ReportAsync(string baseUrl, string deviceId, JsonElement task, RemoteTaskResult result, CancellationToken token)
        {
            // 任务 Id 从原任务里兜底取（执行器未回填时）
            var taskId = result.TaskId;
            if (string.IsNullOrEmpty(taskId) && task.TryGetProperty("id", out var idEl)) taskId = idEl.GetString() ?? "";
            if (string.IsNullOrEmpty(taskId)) return;

            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    taskId,
                    deviceId,
                    ok = result.Ok,
                    payload = result.Payload ?? new { },
                    message = result.Message ?? ""
                }, JsonOptions);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(_opt.TimeoutMs);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await HttpClient.PostAsync($"{baseUrl}{_opt.ReportPath}", content, cts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    _opt.Log($"[{_opt.Name}] 结果上报失败 HTTP {(int)response.StatusCode}（任务 {taskId}）");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _opt.Log($"[{_opt.Name}] 结果上报异常（任务 {taskId}）：{ex.Message}");
            }
        }

        public void Dispose()
        {
            try
            {
                _cts?.Cancel();
                _loop?.Wait(2000);
                _cts?.Dispose();
            }
            catch { }
        }
    }
}
