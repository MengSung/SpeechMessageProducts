/*
檔案整體說明
目的與定位：好牧人 2.0 F2 的唯一 ASP.NET Core 組合根，只組裝固定產品的主機服務，不承接租戶或 LINE 事件業務。
主要功能與流程：Main 依 DOTNET、ASPNETCORE、Production 選定環境。BuildApplication 從已發佈程式目錄載入三份無秘密線別 JSON 作預設，只補既有組態未設定的鍵，環境變數、User Secrets、命令列及測試覆寫優先；再驗測試組織與禁止外送設定，組合共用 Hosting、語系、ToolUtility、Webhook 及既有 F2–F12 入口。隨後只透過 `AddLaneA/B/C` 註冊線別，Build 後只透過 `MapLaneA/B/C` 接入 endpoint。線 A dispatcher 保留原 F9 handler 為 scoped fallback，依固定優先序派送；Host 啟動時先驗描述子及前綴。F6 的 `/api/liff` 仍是既有終端分支，lane API 使用獨立前綴。程式不直接承接租戶或 LINE 事件業務。
使用邊界與維護：啟動設定只來自受信任部署來源，不從 request 選產品或組織。F7單行入口僅在配置齊全時註冊公開PNG唯讀分支及由DI唯一擁有的store，不提供匿名上傳；分支內自行交共用diagnostics。Build 成功後 WebApplication 接管組態，Main 是唯一啟停及非同步釋放 owner；不使用會自行 Dispose 主機的 RunAsync。以單次 ApplicationStopping 登錄等待停止，先記錄真正啟動失敗，再 Stop 排空及 Dispose；清理失敗不取代原始例外，登錄與主機均完整釋放。Build 失敗時呼叫端仍擁有組態。正常取消不告警，真正失敗交共用 diagnostics，無可用診斷 owner 的清理失敗走固定 stderr，不建立任何產品 LINE client。沒有 Session、跨使用者快取或自行建立背景 task；離線主機測試不代表 VM、D365、SQL 或 LINE 實機成功。
*/
using System.Runtime.ExceptionServices;
using System.Text.Json;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Health;
using SpeechMessageProducts.GoodShepherd2.Web.Startup;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web;

/// <summary>固定 GoodShepherd2 產品的主機入口；所有服務與設定均以當次主機為唯一 owner。</summary>
public static class Program
{
    /// <summary>建立主機並完整等待關閉；建立失敗時釋放尚未移交的組態，執行失敗時先上報再釋放主機。</summary>
    /// <param name="args">受信任程序參數；環境邊界仍由 D27 的程序環境優先序決定。</param>
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            EnvironmentName = GoodShepherd2StartupGuard.ResolveEnvironmentName(
                Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"),
                Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"))
        });
        WebApplication? app = null;
        try
        {
            app = BuildApplication(builder);
            await RunOwnedApplicationAsync(app).ConfigureAwait(false);
        }
        catch (Exception exception) when (app is null)
        {
            await ReportStartupFailureAsync(builder, exception).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (app is null) ((IDisposable)builder.Configuration).Dispose();
        }
    }

    /// <summary>
    /// 接管已 Build 的唯一主機；原始啟動例外先交仍存活的診斷入口，再依序停止及釋放。
    /// 停止通知只持有本方法的純完成訊號，不啟動背景工作；登錄在成功與故障路徑均解除。
    /// 任一清理步驟失敗仍嘗試其餘步驟，最後保留第一個真實例外及其原始堆疊。
    /// </summary>
    /// <param name="app">成功後由本方法唯一 Stop／DisposeAsync 的主機，不得再交給 RunAsync。</param>
    private static async Task RunOwnedApplicationAsync(WebApplication app)
    {
        Exception? primary = null;
        ExceptionDiagnostics? diagnostics = null;
        try
        {
            diagnostics = app.Services.GetRequiredService<ExceptionDiagnostics>();
            var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
            var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = lifetime.ApplicationStopping.Register(
                static state => ((TaskCompletionSource)state!).TrySetResult(), stopping);
            await app.StartAsync().ConfigureAwait(false);
            await stopping.Task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            primary = exception;
            ReportHostFailure(diagnostics, exception, "GoodShepherd2.Host.Run");
        }
        finally
        {
            try { await app.StopAsync().ConfigureAwait(false); }
            catch (Exception exception)
            {
                primary ??= exception;
                ReportHostFailure(diagnostics, exception, "GoodShepherd2.Host.Stop");
            }
            try { await app.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception)
            {
                primary ??= exception;
                // 容器可能已部分關閉，不能重新解析或建立第二個診斷 owner，也不能蓋掉原始故障。
                ReportHostFailure(diagnostics, exception, "GoodShepherd2.Host.Dispose");
            }
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    }

    /// <summary>先使用借入的共用入口；owner 已關閉或不可用時走獨立固定 stderr，診斷自身故障不能阻擋清理。</summary>
    /// <param name="diagnostics">單一主機已解析的 owner，不能在容器關閉後重新取得。</param>
    /// <param name="exception">保留真實型別與程式位置的故障，不序列化訊息或資料。</param>
    /// <param name="operation">本檔固定的 operation 符號，不接受 request 或設定值。</param>
    private static void ReportHostFailure(ExceptionDiagnostics? diagnostics, Exception exception, string operation)
    {
        try
        {
            if (diagnostics is not null && diagnostics.Report(exception, operation)) return;
        }
        catch (Exception)
        {
            // 保留目前的主故障，stderr 僅是診斷通道本身不可用的最後出口。
        }
        try { Console.Error.WriteLine("[GoodShepherd2] HostFailureDiagnosticsUnavailable"); }
        catch (Exception)
        {
            // stderr 也可能由主機關閉；不得因告警出口故障而略過 Stop／Dispose。
        }
    }

    /// <summary>借用部署 builder 建立尚未開始接收 HTTP 的主機；成功後由主機接管組態，失敗則仍由呼叫端清理。</summary>
    /// <param name="builder">單一組合根擁有的 builder；不得從 request 建立或重用。</param>
    /// <returns>呼叫端必須 Start／Stop／DisposeAsync 的完整主機。</returns>
    public static WebApplication BuildApplication(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddLaneConfigurationDefaults(builder.Configuration);
        GoodShepherd2StartupGuard.Validate(builder.Configuration, builder.Environment);
        builder.Services.AddGoodShepherd2Foundation(builder.Configuration, builder.Environment, builder.Logging);
        Observability.F11AcceptanceDiagnostics.AddIfEnabled(builder);
        Channels.GoodShepherd2ChannelHosting.AddGoodShepherd2Channels(builder);
        Scheduling.GoodShepherd2SchedulingHosting.AddGoodShepherd2Scheduling(builder);
        Liff.GoodShepherd2LiffHosting.AddGoodShepherd2Liff(builder);
        Assets.AssetHostingExtensions.AddGoodShepherd2PublicAssets(builder);
        Liff.DevEnrollmentEndpoint.AddGoodShepherd2DevEnrollment(builder);
        Observability.GoodShepherd2ObservationHosting.AddGoodShepherd2Observation(builder);
        Approvals.GoodShepherd2ApprovalHosting.AddGoodShepherd2Approvals(builder);
        Composition.GoodShepherd2LaneComposition.AddLaneA(builder);
        LaneB.LaneBComposition.AddLaneB(builder);
        LaneC.LaneCComposition.AddLaneC(builder);
        var app = builder.Build();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseExceptionHandler(error => error.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Task.CompletedTask;
        }));
        app.Use(async (context, next) =>
        {
            try { await next(context).ConfigureAwait(false); }
            catch (Exception exception)
            {
                context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                    .Report(exception, "GoodShepherd2.Http", context.RequestAborted);
                throw;
            }
        });
        app.MapHealthEndpoints();
        Composition.GoodShepherd2LaneComposition.MapLaneA(app);
        LaneB.LaneBComposition.MapLaneB(app);
        LaneC.LaneCComposition.MapLaneC(app);
        return app;
    }

    /// <summary>
    /// 從已發佈目錄載入三線 JSON，僅補入既有組態未設定的鍵；環境變數、User Secrets、命令列與測試覆寫優先。
    /// 每個檔案以獨立唯讀 stream／JsonDocument 讀取並確定 Dispose，固定程序路徑不受 request 或目前目錄影響。
    /// </summary>
    /// <param name="configuration">由本次 WebApplicationBuilder 擁有的組態管理器。</param>
    private static void AddLaneConfigurationDefaults(ConfigurationManager configuration)
    {
        AddLaneConfigurationDefaults(configuration, AppContext.BaseDirectory);
    }

    /// <summary>讀取指定的合成／發佈目錄供 Host 組合與離線測試使用；所有 JSON stream 均由本次呼叫 Dispose。</summary>
    /// <param name="configuration">本 Host 唯一組態管理器，既有非 null 值優先於線別檔案。</param>
    /// <param name="basePath">受信任的線別設定目錄；不接受 request 或租戶輸入。</param>
    internal static void AddLaneConfigurationDefaults(ConfigurationManager configuration, string basePath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);
        var lanePaths = new[]
        {
            Path.Combine(basePath, "appsettings.GS2LaneA.json"),
            Path.Combine(basePath, "appsettings.GS2LaneB.json"),
            Path.Combine(basePath, "appsettings.GS2LaneC.json")
        };
        foreach (var path in lanePaths)
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Lane configuration root must be a JSON object.");
            AddLaneConfigurationDefaults(configuration, document.RootElement, string.Empty);
        }
    }

    /// <summary>遞迴展開受信任 JSON 物件與陣列為組態 key；只補缺值，不覆蓋既有部署來源。</summary>
    /// <param name="configuration">本 Host 唯一組態管理器。</param>
    /// <param name="element">目前 JSON 節點，只來自發佈目錄的線別設定檔。</param>
    /// <param name="prefix">已驗證 JSON 欄位形成的冒號路徑。</param>
    private static void AddLaneConfigurationDefaults(ConfigurationManager configuration, JsonElement element, string prefix)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Length == 0 || property.Name.Contains(':', StringComparison.Ordinal))
                    throw new InvalidDataException("Lane configuration key is invalid.");
                var key = string.IsNullOrEmpty(prefix) ? property.Name : $"{prefix}:{property.Name}";
                AddLaneConfigurationDefaults(configuration, property.Value, key);
            }
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
                AddLaneConfigurationDefaults(configuration, item, string.IsNullOrEmpty(prefix)
                    ? (index++).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : $"{prefix}:{index++}");
            return;
        }

        var value = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True or JsonValueKind.False => element.GetRawText(),
            JsonValueKind.Null => null,
            _ => throw new InvalidDataException("Lane configuration contains an unsupported JSON value.")
        };
        // IConfigurationManager index assignment broadcasts to its existing providers. Only non-secret defaults
        // with no current effective value reach here, preserving source precedence while keeping JSON providers untouched.
        if (value is not null && configuration[prefix] is null) configuration[prefix] = value;
    }

    /// <summary>Build 前沒有 DI owner 的真正失敗使用共用安全記錄器；遵守寫檔開關，不建立 LINE 傳送者或留下資源。</summary>
    /// <param name="builder">仍由 Main 擁有的組態與部署路徑。</param>
    /// <param name="exception">保留真實例外供安全型別／位置記錄，不序列化原始訊息。</param>
    private static async Task ReportStartupFailureAsync(WebApplicationBuilder builder, Exception exception)
    {
        try
        {
            var options = ExceptionOutputOptions.FromConfiguration(builder.Configuration);
            await using var diagnostics = new ExceptionDiagnostics(
                Path.Combine(builder.Environment.ContentRootPath, "Logs"),
                outputOptions: new ExceptionOutputOptions(options.WriteExceptionLog, false));
            diagnostics.Report(exception, "GoodShepherd2.Host.Startup");
        }
        catch (Exception)
        {
            // 診斷本身失敗只交獨立 stderr，不能遞迴通知或取代正在傳播的原始錯誤。
            Console.Error.WriteLine("[GoodShepherd2] StartupDiagnosticsFailed");
        }
    }
}
