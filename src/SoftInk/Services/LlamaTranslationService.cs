using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SoftInk.Models;

namespace SoftInk.Services;

public sealed record SentenceTranslationResult(
    string TranslatedText,
    List<(string SourceTerm, string TargetTerm, string Domain)> AppliedTerms,
    TimeSpan Elapsed,
    bool UsedGpu,
    bool FallbackToCpu
);

/// <summary>
/// Manages local llama-server.exe running Tencent HY-MT1.5-1.8B (or any local GGUF model) with:
/// - Win32 JobObject automatic process cleanup (zero zombie processes on exit/crash)
/// - GPU acceleration (Vulkan) with automatic graceful fallback to CPU if GPU init fails
/// - Graceful Lite mode detection when no local model/runtime is bundled
/// - Real-time SSE token streaming and automatic multi-glossary terminology injection
/// </summary>
public sealed class LlamaTranslationService : IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly GlossaryStore _glossaryStore;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly CancellationTokenSource _serviceCts = new();

    private Process? _serverProcess;
    private IntPtr _jobHandle = IntPtr.Zero;
    private int _port;
    private bool _requestedGpu;
    private bool _runningWithGpu;
    private bool _usedCpuFallback;
    private string? _runningModelPath;
    private DateTime _lastUsedUtc = DateTime.UtcNow;
    private bool _disposed;

    public string StatusText { get; private set; } = "未启动";
    public bool IsReady { get; private set; }
    public bool IsRunningWithGpu => _runningWithGpu;
    public bool UsedCpuFallback => _usedCpuFallback;
    public event Action<string, bool>? StatusChanged;

    public LlamaTranslationService(SettingsStore settingsStore, GlossaryStore glossaryStore)
    {
        _settingsStore = settingsStore;
        _glossaryStore = glossaryStore;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
    }

    public bool HasLocalEngineAndModel(AppSettings settings)
    {
        return File.Exists(_settingsStore.ResolveLlamaServerPath()) &&
               File.Exists(_settingsStore.ResolveModelPath(settings));
    }

    public void StartIdleMonitor(Func<AppSettings> getSettings)
    {
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            try
            {
                while (await timer.WaitForNextTickAsync(_serviceCts.Token))
                {
                    var settings = getSettings();
                    if (!settings.AutoUnloadOnIdle) continue;
                    if (_serverProcess is null || _serverProcess.HasExited) continue;

                    var idle = DateTime.UtcNow - _lastUsedUtc;
                    if (idle >= TimeSpan.FromMinutes(Math.Max(1, settings.IdleUnloadMinutes)))
                    {
                        await StopAsync();
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    /// <summary>
    /// Pre-warms the local model in the background so even the first sentence translation is instant.
    /// In Lite mode (without model/runtime), cleanly enters "纯词典模式" without errors.
    /// </summary>
    public async Task WarmUpAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (!settings.EnableSentenceTranslation)
        {
            UpdateStatus("纯词典模式", false);
            return;
        }

        if (!HasLocalEngineAndModel(settings))
        {
            UpdateStatus("纯词典模式", false);
            return;
        }

        try
        {
            await EnsureStartedAsync(settings, cancellationToken);
            var payload = JsonSerializer.Serialize(new
            {
                model = "hy-mt",
                max_tokens = 1,
                temperature = 0.0,
                messages = new[] { new { role = "user", content = "将以下文本翻译为中文：hi" } }
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var _ = await _http.PostAsync($"http://127.0.0.1:{_port}/v1/chat/completions", content, cancellationToken);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("LlamaWarmUp", ex);
        }
    }

    public async Task<SentenceTranslationResult> TranslateSentenceAsync(
        string text,
        bool translateToEnglish,
        AppSettings settings,
        Action<string>? onTokenDelta,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        _lastUsedUtc = DateTime.UtcNow;

        await EnsureStartedAsync(settings, cancellationToken);

        var matchedTerms = settings.EnableAcademicGlossary
            ? _glossaryStore.FindTermsInSentence(text, isChineseSource: translateToEnglish, maxTerms: 8)
            : [];

        var prompt = BuildHyMtPrompt(text, translateToEnglish, matchedTerms);

        var payload = new
        {
            model = "hy-mt",
            stream = true,
            temperature = 0.1,
            top_p = 0.7,
            top_k = 20,
            repeat_penalty = 1.05,
            max_tokens = Math.Clamp(text.Length * 3 + 128, 256, 1536),
            messages = new[]
            {
                new { role = "user", content = prompt }
            }
        };

        var json = JsonSerializer.Serialize(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/v1/chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var sb = new StringBuilder();
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line[5..].Trim();
            if (data == "[DONE]") break;

            try
            {
                using var doc = JsonDocument.Parse(data);
                if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                    choices.GetArrayLength() > 0 &&
                    choices[0].TryGetProperty("delta", out var delta) &&
                    delta.TryGetProperty("content", out var contentEl))
                {
                    var piece = contentEl.GetString();
                    if (!string.IsNullOrEmpty(piece))
                    {
                        sb.Append(piece);
                        onTokenDelta?.Invoke(piece);
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore incomplete SSE keep-alive frames
            }
        }

        _lastUsedUtc = DateTime.UtcNow;
        sw.Stop();
        return new SentenceTranslationResult(sb.ToString().Trim(), matchedTerms, sw.Elapsed, _runningWithGpu, _usedCpuFallback);
    }

    public static string BuildHyMtPrompt(
        string sourceText,
        bool translateToEnglish,
        List<(string SourceTerm, string TargetTerm, string Domain)> matchedTerms)
    {
        var targetLang = translateToEnglish ? "英文" : "中文";
        var sb = new StringBuilder();

        if (matchedTerms.Count > 0)
        {
            sb.AppendLine("参考下面的翻译：");
            foreach (var (src, dst, _) in matchedTerms)
            {
                sb.Append(src).Append(" 翻译成 ").AppendLine(dst);
            }
            sb.AppendLine();
        }

        sb.Append($"将以下文本翻译为{targetLang}，注意只需要输出翻译后的结果，不要额外解释：\n\n");
        sb.Append(sourceText);
        return sb.ToString();
    }

    public async Task EnsureStartedAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var modelPath = _settingsStore.ResolveModelPath(settings);
        var serverExe = _settingsStore.ResolveLlamaServerPath();

        if (!File.Exists(serverExe))
        {
            UpdateStatus("纯词典模式", false);
            throw new FileNotFoundException("当前为纯词典模式（未检测到本地句译引擎 Runtime\\llama\\llama-server.exe）。如需离线整句翻译，请从 Releases 下载「离线整句引擎扩展包」解压至程序目录。");
        }

        if (!File.Exists(modelPath))
        {
            UpdateStatus("纯词典模式", false);
            throw new FileNotFoundException("当前为纯词典模式（未检测到本地 .gguf 翻译模型）。请将模型放入 Models\\ 目录，或在设置中点击「选择模型...」指定本地 .gguf 文件。");
        }

        if (_serverProcess is { HasExited: false } &&
            IsReady &&
            _requestedGpu == settings.UseGpu &&
            string.Equals(_runningModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (_serverProcess is { HasExited: false } &&
                IsReady &&
                _requestedGpu == settings.UseGpu &&
                string.Equals(_runningModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            StopInternal();
            _requestedGpu = settings.UseGpu;
            _runningModelPath = modelPath;
            _usedCpuFallback = false;

            if (settings.UseGpu)
            {
                var (ok, err) = await TryLaunchServerAsync(serverExe, modelPath, useGpu: true, cancellationToken);
                if (ok)
                {
                    _runningWithGpu = true;
                    _usedCpuFallback = false;
                    _lastUsedUtc = DateTime.UtcNow;
                    UpdateStatus("已就绪 (GPU)", true);
                    return;
                }

                // Graceful automatic fallback to CPU when Vulkan GPU is unavailable or driver fails
                CrashLogger.Log("LlamaGpuFallback", new InvalidOperationException($"GPU launch failed, falling back to CPU: {err}"));
                StopInternal();
                UpdateStatus("GPU 不可用，自动切换 CPU...", false);

                var (cpuOk, cpuErr) = await TryLaunchServerAsync(serverExe, modelPath, useGpu: false, cancellationToken);
                if (cpuOk)
                {
                    _runningWithGpu = false;
                    _usedCpuFallback = true;
                    _lastUsedUtc = DateTime.UtcNow;
                    UpdateStatus("已就绪 (CPU·自动回退)", true);
                    return;
                }

                StopInternal();
                UpdateStatus("模型启动失败", false);
                throw new InvalidOperationException($"本地翻译引擎启动失败（GPU 与 CPU 均无法启动）：{cpuErr}");
            }
            else
            {
                var (cpuOk, cpuErr) = await TryLaunchServerAsync(serverExe, modelPath, useGpu: false, cancellationToken);
                if (cpuOk)
                {
                    _runningWithGpu = false;
                    _usedCpuFallback = false;
                    _lastUsedUtc = DateTime.UtcNow;
                    UpdateStatus("已就绪 (CPU)", true);
                    return;
                }

                StopInternal();
                UpdateStatus("模型启动失败", false);
                throw new InvalidOperationException($"本地翻译引擎启动失败：{cpuErr}");
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<(bool Ok, string Error)> TryLaunchServerAsync(
        string serverExe,
        string modelPath,
        bool useGpu,
        CancellationToken cancellationToken)
    {
        _port = GetFreeLoopbackPort();
        var ngl = useGpu ? 99 : 0;
        var threads = Math.Clamp(Environment.ProcessorCount / 2, 4, 16);
        var modeLabel = useGpu ? "GPU" : "CPU";
        UpdateStatus($"正在加载模型 ({modeLabel})...", false);

        var psi = new ProcessStartInfo
        {
            FileName = serverExe,
            Arguments = $"--model \"{modelPath}\" --host 127.0.0.1 --port {_port} --n-gpu-layers {ngl} --ctx-size 2048 --threads {threads} --batch-size 512 --no-webui --log-disable",
            WorkingDirectory = Path.GetDirectoryName(serverExe) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        var proc = Process.Start(psi);
        if (proc is null)
        {
            return (false, "无法启动本地翻译引擎进程。");
        }

        AttachKillOnCloseJob(proc);
        _serverProcess = proc;

        var stderrTail = new StringBuilder();
        proc.OutputDataReceived += (_, _) => { };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data) && stderrTail.Length < 4000)
            {
                stderrTail.AppendLine(e.Data);
            }
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (proc.HasExited)
            {
                var err = stderrTail.ToString().Trim();
                return (false, string.IsNullOrWhiteSpace(err)
                    ? $"进程异常退出 (Code {proc.ExitCode})"
                    : err);
            }

            try
            {
                using var ping = await _http.GetAsync($"http://127.0.0.1:{_port}/health", cancellationToken);
                if (ping.StatusCode == HttpStatusCode.OK)
                {
                    return (true, string.Empty);
                }
            }
            catch (HttpRequestException)
            {
                // Still initializing
            }

            await Task.Delay(150, cancellationToken);
        }

        return (false, "本地翻译引擎加载超时（45秒）。");
    }

    public async Task RestartWithSettingsAsync(AppSettings settings)
    {
        await StopAsync();
        if (settings.EnableSentenceTranslation)
        {
            await WarmUpAsync(settings);
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            StopInternal();
            UpdateStatus("已休眠（零显存占用）", false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void StopInternal()
    {
        IsReady = false;
        if (_serverProcess is not null)
        {
            try
            {
                if (!_serverProcess.HasExited)
                {
                    _serverProcess.Kill(entireProcessTree: true);
                    _serverProcess.WaitForExit(2000);
                }
            }
            catch
            {
            }
            finally
            {
                _serverProcess.Dispose();
                _serverProcess = null;
            }
        }

        if (_jobHandle != IntPtr.Zero)
        {
            CloseHandle(_jobHandle);
            _jobHandle = IntPtr.Zero;
        }
    }

    private void UpdateStatus(string text, bool isReady)
    {
        StatusText = text;
        IsReady = isReady;
        StatusChanged?.Invoke(text, isReady);
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private void AttachKillOnCloseJob(Process proc)
    {
        try
        {
            _jobHandle = CreateJobObject(IntPtr.Zero, null);
            if (_jobHandle == IntPtr.Zero) return;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };

            var len = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, ptr, (uint)len);
                AssignProcessToJobObject(_jobHandle, proc.Handle);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _serviceCts.Cancel();
        StopInternal();
        _http.Dispose();
        _lifecycleLock.Dispose();
        _serviceCts.Dispose();
    }

    #region Win32 JobObject Interop
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);
    #endregion
}
