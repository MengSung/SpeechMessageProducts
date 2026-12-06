/*
檔案整體說明
目的與定位：核定 GoodShepherd2Test 網站每日健康工作的一次性實機取證；非營運日誌、不建立任意診斷端點。
主要功能與流程：固定 ProgramData 開關不存在即不註冊；只允許 Development、指定 VM／IIS 集區與專用 release。
只收同一 Host 既有的固定 JobKey scope 與兩個終態事件；停機後記四項即時計數。有效驗收開關也啟用同一 Meter 的兩項即時絕對量，供受限程序監控取樣。
使用邊界與維護：固定 repo 外目錄，由管理者配置 ACL 與當輪純值 GUID；每次 Host 只持單一新檔及最多 16 筆。
寫入、flush、停止、Dispose 由同一有界 writer 串行，沒有 timer、queue、client 或跨 Host 共享狀態；
日誌異常只用固定 stderr，原工作結果不變；缺少收據不得宣稱實機通過。
*/
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using ToolUtilityNameSpace.Diagnostics;
using SpeechMessage.Hosting.Observability;

namespace SpeechMessageProducts.GoodShepherd2.Web.Observability;

/// <summary>單一測試站 Host 的受限 logger／停機觀察服務，不保存使用者、Channel、token 或任意事件內容。</summary>
internal sealed class F11AcceptanceDiagnostics : ILoggerProvider, ISupportExternalScope, IHostedLifecycleService
{
    /// <summary>只有此類別的固定工作終態事件可以進入驗收 writer。</summary>
    internal const string Category = "SpeechMessageProducts.GoodShepherd2.Web.Observability.GoodShepherd2HealthSchedule.ChannelHealthJob";
    /// <summary>健康工作已走完所有候選且回報健康；持久化終態仍另由 SQL 狀態讀回。</summary>
    internal static readonly EventId Completed = new(11101, "F11DailyHealthCompleted");
    /// <summary>健康工作移交的失敗終態，不序列化錯誤本文或憑證。</summary>
    internal static readonly EventId Failed = new(11102, "F11DailyHealthFailed");
    private const string JobKey = "GoodShepherd2:channel-health:daily";
    private const string Prefix = "job-" + JobKey + "-";
    private const string Root = @"C:\ProgramData\SpeechMessage\evidence\lane-b-f11-host-proof";
    private const int MaxJobEntries = 15;
    private readonly object gate = new();
    private readonly FileStream writer;
    private readonly HostingMeters meters;
    private IExternalScopeProvider? scopes;
    private int count;
    private bool stopped;
    private bool disposed;

    /// <summary>開啟領用者專屬的新檔，禁止覆寫前輪或共用路徑；DI 接手後負責關閉。</summary>
    internal F11AcceptanceDiagnostics(string receipt, HostingMeters meters)
    {
        this.meters = meters;
        writer = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }

    /// <summary>只從固定管理者開關領用新的 nonce；未開啟時不建立服務、writer 或背景工作。</summary>
    internal static void AddIfEnabled(WebApplicationBuilder builder)
    {
        var flag = Path.Combine(Root, "enable.txt");
        if (!OperatingSystem.IsWindows() || !File.Exists(flag))
            return;
        using var identity = WindowsIdentity.GetCurrent();
        if (!ApprovedHost(builder.Environment.EnvironmentName, Environment.MachineName, identity.Name,
                builder.Environment.ContentRootPath))
            return;
        for (var dir = new DirectoryInfo(Root); dir is not null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("F11 proof directory cannot be redirected.");
        if ((File.GetAttributes(flag) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("F11 proof switch cannot be redirected.");
        using var source = new FileStream(flag, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (source.Length != 32)
            throw new InvalidDataException("F11 proof switch must contain a single run ID.");
        Span<byte> data = stackalloc byte[32];
        source.ReadExactly(data);
        var id = Encoding.ASCII.GetString(data);
        if (!Guid.TryParseExact(id, "N", out var run) || run == Guid.Empty || run.ToString("N") != id)
            throw new InvalidDataException("F11 proof switch invalid.");

        // 只有核定的 IIS 測試站與有效驗收開關可啟用絕對量；在 Build 前替換同一 DI 服務。
        builder.Services.Replace(ServiceDescriptor.Singleton<HostingMeters>(provider =>
            new HostingMeters(provider.GetRequiredService<ExceptionDiagnostics>(), enableRuntimeBaselineGauges: true)));
        var receipt = Path.Combine(Root, run.ToString("N") + ".jsonl");
        builder.Services.AddSingleton(provider => new F11AcceptanceDiagnostics(receipt, provider.GetRequiredService<HostingMeters>()));
        builder.Services.AddSingleton<ILoggerProvider>(provider => provider.GetRequiredService<F11AcceptanceDiagnostics>());
        builder.Services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<F11AcceptanceDiagnostics>());
        builder.Logging.AddFilter<F11AcceptanceDiagnostics>(Category, LogLevel.Information);
    }

    /// <summary>測試環境名稱、VM、虛擬集區身分及版本路徑必須共同相符，不能由 HTTP 或任意組態指定。</summary>
    internal static bool ApprovedHost(string environment, string host, string identity, string contentRoot) =>
        environment == Environments.Development && host == "D365APP01" &&
        identity.Equals(@"IIS APPPOOL\GoodShepherd2Test", StringComparison.OrdinalIgnoreCase) &&
        Regex.IsMatch(contentRoot,
            @"^C:\\inetpub\\GoodShepherd2Test\\releases\\[0-9]{8}T[0-9]{6}Z-[a-f0-9]{32}\\?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>LoggerFactory 借用的外部 scope accessor；本 owner 不保存任何實際 scope 或其內容。</summary>
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => Volatile.Write(ref scopes, scopeProvider);

    /// <summary>只為核定類別建立短元件；其他來源不因開啟測試開關而被收集。</summary>
    public ILogger CreateLogger(string categoryName) => categoryName == Category ? new JobLogger(this) : NullLogger.Instance;

    /// <summary>目標事件中只讀唯一精確 correlation；不執行 formatter，也不寫入不相符或重複的值。</summary>
    private void Observe(EventId eventId)
    {
        if (eventId != Completed && eventId != Failed) return;
        var candidate = new ScopeCandidate();
        Volatile.Read(ref scopes)?.ForEachScope(static (scope, value) =>
        {
            if (scope is not IReadOnlyDictionary<string, object> values ||
                !values.TryGetValue("CorrelationId", out var raw) || raw is not string correlation ||
                !correlation.StartsWith(Prefix, StringComparison.Ordinal) ||
                correlation.Length <= Prefix.Length || correlation.Length > Prefix.Length + 19)
                return;
            var suffix = correlation.AsSpan(Prefix.Length);
            foreach (var character in suffix)
                if (!char.IsAsciiDigit(character)) return;
            value.Number = correlation[Prefix.Length..];
            value.Matches++;
        }, candidate);
        if (candidate.Matches != 1 || candidate.Number is null) return;
        lock (gate)
        {
            if (disposed || stopped || count >= MaxJobEntries) return;
            count++;
            Write(new { JobKey, CorrelationId = Prefix + candidate.Number, ExecutionNumber = candidate.Number,
                Outcome = eventId == Completed ? "Completed" : "Failed" });
        }
    }

    /// <summary>固定單行純值在同一 Host writer 立即 flush；不回報任意例外內容或產生第二份日誌。</summary>
    private void Write<T>(T record)
    {
        try
        {
            writer.Write(JsonSerializer.SerializeToUtf8Bytes(record));
            writer.WriteByte((byte)'\n');
            writer.Flush(flushToDisk: true);
        }
        catch (IOException) { Console.Error.WriteLine("F11 proof write unavailable."); }
    }

    /// <summary>本 owner 沒有在 Host 服務啟動前的 I/O 或延遲。</summary>
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>工作只在 Hangfire lifecycle 中觸發，本服務不自行啟動背景工作。</summary>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>啟動完成不代表工作開始，這裡不寫假驗收事件。</summary>
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>工作者依自己的 Host 停機順序排空；這個 observer 不攔截或隱藏取消。</summary>
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>必須等所有 StopAsync 結束，不用本方法向收據寫入過早的零值。</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>所有 HostedService.StopAsync 跑完後的即時值；不重置計數、不把故障的非零值改零。</summary>
    public Task StoppedAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (disposed || stopped) return Task.CompletedTask;
            stopped = true;
            Write(new { Outcome = "HostStopped", Counters = meters.GetSnapshot() });
        }
        return Task.CompletedTask;
    }

    /// <summary>同一 DI owner 可能有多個 alias；第一次才確定關閉 writer 及解除 scope accessor。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            writer.Dispose();
            Volatile.Write(ref scopes, null);
        }
    }

    /// <summary>只存在固定事件的同步 scope 讀取內，不保存 scope 或跨工作共享資料。</summary>
    private sealed class ScopeCandidate
    {
        internal int Matches;
        internal string? Number;
    }

    /// <summary>借用同一 Host 的 writer；即使框架提供 formatter 或 Exception 也不存取。</summary>
    private sealed class JobLogger(F11AcceptanceDiagnostics owner) : ILogger
    {
        /// <summary>委派框架的外部 scope，logger 不擁有任何註冊。</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        /// <summary>單一級別；其他事件不進入端點。</summary>
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;
        /// <summary>只傳遞固定事件編號，忽略文字、exception 與 state。</summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) owner.Observe(eventId);
        }
    }
}
