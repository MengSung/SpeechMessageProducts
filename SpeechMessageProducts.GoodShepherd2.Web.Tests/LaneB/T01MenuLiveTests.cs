/*
檔案整體說明
目的與定位：G1-4 的 LiveGS2 唯讀盤點、站內單張回執及整組宮格驗收。
主要功能與流程：CX-007 單張探測由已部署的 GoodShepherd2Test 原程序執行。測試以維運交付的同輪領取、
完成及終止回執驗證 g201／T01；這一步只讀本機檔案。整組案例先核對同一份回執，再借用 Host
的 F3、F4、平台 SQL 及正式宮格作業重新比對基線，之後才執行建立、重送、換版及清理。
使用邊界與維護：盤點及整組案例依序取得 D365、SQL、LINE 的測試鎖，只使用固定測試組織與具憑證
釘選的測試 SQL。這兩個案例的 User Secrets 由當次測試 Host 借用，站內單張回執讀取器不載入秘密。
維運在權威鎖下完成探測、關閉及讀回後，將同一輪回執交付到受限資料夾。檔案讀取有大小限制，
每次同步釋放串流。測試 Host 等各操作返回後反序處置 LINE、作用範圍、Host 與鎖。
資料不明或有遺留意圖即停止，保留原作業供對帳。驗收證據來自原站內作業及維運交付。
*/
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>持同一測試範圍執行 T01 盤點，驗證站內單張回執，再以整組案例重新對帳。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-4")]
public sealed class T01MenuLiveTests(ITestOutputHelper output)
{
    // 只保存解析規則，回執值與串流均限當次讀取。
    private static readonly JsonSerializerOptions EvidenceJson = new() { AllowDuplicateProperties = false };
    private static readonly Guid Organization = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string SqlPin = @"C:\ProgramData\SpeechMessage\certs\d365-9.1-sql-strict-pin.cer";

    /// <summary>讀回已核對 T01 的 D365 與 LINE 清冊，僅保存識別。沒有既有所有權證據的資源留待維運逐項核對。</summary>
    [Fact]
    public Task MenuInventory_Preflight_T01() => RunAsync("inventory", async (context, ct) =>
    {
        var church = context.Authority.ReadInitializationMenus(context.OrganizationScope, context.Channel, ct);
        var provider = await context.Line.Client.GetRichMenuListAsync();
        ct.ThrowIfCancellationRequested();
        var aliases = await context.Line.Client.GetRichMenuAliasListAsync();
        ct.ThrowIfCancellationRequested();
        if (provider is null || provider.Count > MenuBudget.PlatformChannelLimit ||
            aliases?.Aliases is not { Count: <= MenuBudget.PlatformChannelLimit } entries)
            throw new InvalidOperationException("The T01 provider inventory exceeds the permitted scope.");

        SaveNew(Path.Combine(context.Evidence, "inventory-readback.json"), new
        {
            ChurchMenuCount = church.Count,
            ChurchMenus = church.Select(menu => new { menu.Row.RichMenuId, menu.Row.AliasId }),
            ProviderMenus = provider.Select(menu => menu.RichMenuId),
            Aliases = entries.Select(alias => new { alias.RichMenuAliasId, alias.RichMenuId })
        });
    });

    /// <summary>以 g201 的固定清冊核對本站單張探測回執。驗證期間只讀交付檔案。</summary>
    [Fact]
    public void MenuLimit_Probe_T01()
    {
        var root = EvidenceRoot();
        var fixture = ReadFixture(Path.Combine(root, "probe-fixture.json"), "probe");
        _ = ReadProbeBaseline(Path.Combine(root, "probe"), fixture.ChannelId);
        output.WriteLine("G1-4 T01 site probe receipts verified.");
    }

    /// <summary>由 F4 正式處理器建立及原鍵重送，再驗已提交的主題色換版與原容量回復。</summary>
    [Fact]
    public Task MenuBuild_OneTestChurch_T01_Readback() => RunAsync("lifecycle", async (context, ct) =>
    {
        var (scope, channel, authority) = (context.ChurchScope, context.Channel, context.Authority);
        Task<MenuChannelBaseline> Capture(CancellationToken token) =>
            MenuInventoryReconciler.CaptureBaselineAsync(context.OrganizationScope, channel,
                authority, context.Line, context.SystemMenus, context.Capacity, token);
        if (await Capture(ct) != context.ProbeBaseline)
            throw new InvalidOperationException("T01 has changed since the permission probe.");

        if (!authority.ReadActiveMemberMenuFacts(scope, channel, context.LeaderContactId, "gs2.groupleader", ct).IsGroupLeader)
            throw new InvalidOperationException("The T01 fixture lacks the authoritative group leader.");
        var intent = (Build: Guid.NewGuid(), Swap: context.SwapOperation, Cleanup: Guid.NewGuid());
        var before = authority.ReadInitialBrand(scope, channel.Id, intent.Build, ct);
        var replacement = authority.ReadLogoSwapBrand(scope, channel.Id, intent.Swap, ct);
        if (before is null || replacement is null || before.TenantCode != context.ChurchCode ||
            replacement.TenantCode != context.ChurchCode || before.Logo is not null || replacement.Logo is not null ||
            before.Subscription != MenuSubscriptionStatus.Trial || replacement.Subscription != before.Subscription ||
            before.ThemeColor == replacement.ThemeColor)
            throw new InvalidOperationException("The T01 fixture does not have the authorized no-logo theme replacement.");

        ct.ThrowIfCancellationRequested();
        SaveNew(Path.Combine(context.Evidence, "operation-intent.json"), new { Scope = scope, channel.Id, intent });
        var handler = context.Services.GetServices<IScheduledJobHandler>().Single(service => service.Name == MenuSetService.HandlerName);
        var baseline = await T01MenuLifecycle.RunAsync(handler, scope, channel, intent,
            [MenuRole.RegistrationReview, MenuRole.Member, MenuRole.GroupLeader, MenuRole.StaffMemberService,
                MenuRole.GroupLeaderMemberService, MenuRole.TrialStaffAdministration, MenuRole.TrialGroupLeaderAdministration],
            token => authority.ReadPublished(scope, channel.Id, token),
            Capture,
            token => authority.ReadLogoSwapBrand(scope, channel.Id, intent.Swap, token) == replacement
                ? Task.CompletedTask : throw new InvalidOperationException("The T01 fixture theme intent has changed."),
            ct);
        SaveNew(Path.Combine(context.Evidence, "operation-final.json"), baseline);
    });

    /// <summary>以單一未啟動 Host 借用真正服務。同一範圍完成權威讀回後才開 LINE。錯誤保留原證據。</summary>
    private async Task RunAsync(string stage, Func<Context, CancellationToken, Task> execute)
    {
        using var locks = T01MenuLiveLocks.Hold();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var ct = deadline.Token;
        var root = EvidenceRoot();
        var inputPath = Path.Combine(root, stage == "lifecycle" ? "fixture.json" : stage + "-fixture.json");
        var evidence = Path.Combine(root, stage);
        T01WebhookProbe.RequireOrdinaryPath(evidence);
        T01WebhookProbe.RequireOrdinaryPath(inputPath);
        T01WebhookProbe.RequireOrdinaryPath(SqlPin);
        var input = ReadFixture(inputPath, stage);
        var probeBaseline = stage == "lifecycle" ? ReadProbeBaseline(Path.Combine(root, "probe"), input.ChannelId) : null;
        if (!File.Exists(SqlPin))
            throw new InvalidOperationException("The approved test SQL certificate pin is missing.");

        Directory.CreateDirectory(evidence);
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(evidence, "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        var phase = "compose";
        try
        {
            await using var host = BuildHost(evidence);
            await using var scope = host.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var authority = services.GetRequiredService<MenuJobChannelAuthority>();
            var churchScope = new JobScope(GoodShepherd2Product.Name, Organization, input.ChurchId);
            phase = "church-and-channel";
            if (authority.ResolveRegistrationScope(input.ChurchCode, ct) is not { } fixture ||
                fixture.ChurchId != input.ChurchId || fixture.ChannelId != input.ChannelId ||
                authority.ResolveCurrent(churchScope, ct) is not { } channel || channel.Id != input.ChannelId ||
                authority.ReadPublished(churchScope, channel.Id, ct) is not { } inventory ||
                inventory.Channel != channel || inventory.Menus.Any(row => row.State != D365MenuSetState.Cleaned))
                throw new InvalidOperationException("The verified T01 fixture does not match the evidence.");

            phase = "line-lease";
            await using var line = await services.GetRequiredService<IMenuJobLineLeaseFactory>()
                .OpenAsync(churchScope, channel, ct);
            var capacity = services.GetRequiredService<SqlMenuCapacityStore>();
            phase = stage;
            await execute(new Context(evidence, input.ChurchCode, input.SwapOperation, input.LeaderContactId, probeBaseline, churchScope,
                churchScope with { TenantId = null }, channel, authority, line, input.SystemMenus ?? [], capacity, services), ct);
            phase = "dispose";
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "G1-4.Live.T01." + phase, notify: false);
            throw new InvalidOperationException("G1-4 T01 " + phase + " failed (" + exception.GetType().Name + ").");
        }
        output.WriteLine("G1-4 T01 " + stage + " verified.");
    }

    /// <summary>僅複製固定部署鍵，所有值由單次 Host 擁有。設定守門、SQL pin 及 T01 公開鍵獨立比對。</summary>
    private static WebApplication BuildHost(string evidence)
    {
        const string endpoint = "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc";
        const string credentialPrefix = "Deployment:Organizations:goodshepherd20:";
        var secrets = new ConfigurationBuilder()
            .AddUserSecrets("SpeechMessage.Dynamics.Deployment.P0", reloadOnChange: false)
            .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
        using var owner = (IDisposable)secrets;
        var deployment = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json", optional: false, reloadOnChange: false).Build();
        using var deploymentOwner = (IDisposable)deployment;
        var publicChannel = secrets["ThreeProducts:Line:T01:ChannelId"];
        if (secrets[credentialPrefix + "OrganizationUrl"] != endpoint ||
            string.IsNullOrWhiteSpace(secrets[credentialPrefix + "Username"]) ||
            string.IsNullOrWhiteSpace(secrets[credentialPrefix + "Password"]) ||
            string.IsNullOrWhiteSpace(secrets[credentialPrefix + "TokenKey"]) ||
            publicChannel is not { Length: >= 10 and <= 20 } || !publicChannel.All(char.IsAsciiDigit) ||
            deployment["Liff:MessagingChannelKey"] != publicChannel)
            throw new InvalidOperationException("The test credentials and public LIFF settings must match the approved organization and T01.");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            Args = [], EnvironmentName = Environments.Development, ApplicationName = typeof(Program).Assembly.FullName,
            ContentRootPath = evidence
        });
        try
        {
            builder.WebHost.UseKestrel();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CrmConnection:ServerUrl"] = endpoint,
                ["CrmConnection:Username"] = secrets[credentialPrefix + "Username"],
                ["CrmConnection:Password"] = secrets[credentialPrefix + "Password"],
                ["GoodShepherd2:AllowedDevelopmentOrganizations:0"] = "goodshepherd20.speechmessage.com.tw",
                ["Channels:OrganizationId"] = Organization.ToString("D"),
                ["Scheduling:OrganizationId"] = Organization.ToString("D"),
                ["LineChannels:TokenKey"] = secrets[credentialPrefix + "TokenKey"],
                ["Liff:LoginChannelId"] = deployment["Liff:LoginChannelId"],
                ["Liff:MessagingChannelKey"] = publicChannel,
                ["Liff:LiffId"] = deployment["Liff:LiffId"],
                ["MenuSets:ApplyLiffId"] = deployment["MenuSets:ApplyLiffId"],
                ["MenuSets:GroupLeaderRoleCode"] = "gs2.groupleader",
                ["ExceptionNotifications:SendLine"] = "false",
                ["PublicAssets:RootPath"] = Path.Combine(evidence, "unused-assets"),
                ["PublicAssets:PublicBaseUrl"] = "https://gs2-test.speechmessage.com.tw/assets/",
                ["ConnectionStrings:Platform"] =
                    "Server=tcp:D365APP01,1433;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict;" +
                    "TrustServerCertificate=false;Server Certificate=" + SqlPin
            });
            return Program.BuildApplication(builder);
        }
        catch
        {
            ((IDisposable)builder.Configuration).Dispose();
            throw;
        }
    }

    /// <summary>取得三線計畫指定的本機實機回執路徑，目錄及檔案由維運在交付時保護。</summary>
    private static string EvidenceRoot() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SpeechMessage", "evidence", "gs2", "G1-4", "t01-live");

    /// <summary>限制維運清冊的大小、線 B 代碼區間及必要識別。共享宮格的完整所有權再由現場對帳驗證。</summary>
    private static Fixture ReadFixture(string path, string stage)
    {
        var fixture = ReadEvidence<Fixture>(path);
        if (fixture.ChurchCode is not { Length: 4 } code || code[0] != 'g' || code[1] != '2' ||
            !char.IsAsciiDigit(code[2]) || !char.IsAsciiDigit(code[3]) || code == "g200" ||
            fixture.ChurchId == Guid.Empty || fixture.ChannelId == Guid.Empty ||
            (stage != "inventory" && (code != "g201" || fixture.SystemMenus is not { Length: <= 20 })) ||
            (stage == "lifecycle" && (fixture.SwapOperation == Guid.Empty || fixture.LeaderContactId == Guid.Empty)))
            throw new InvalidDataException("The T01 evidence fixture is invalid.");
        return fixture;
    }

    /// <summary>借用固定證據檔至讀取完成。拒絕連結、超量或無法解析的回執。</summary>
    private static T ReadEvidence<T>(string path) where T : class
    {
        T01WebhookProbe.RequireOrdinaryPath(path);
        using var stream = File.OpenRead(path);
        if (stream.Length is < 2 or > 8192 || JsonSerializer.Deserialize<T>(stream, EvidenceJson) is not { } value)
            throw new InvalidDataException("The T01 evidence shape is invalid.");
        return value;
    }

    /// <summary>
    /// 只接受維運從站內交付的同輪 g201 回執。領取與終止不代表探測成功，
    /// 因此另核對失敗檔、正式完成檔及 T01 基線，讓後續步驟能拒絕舊版或錯配證據。
    /// </summary>
    internal static MenuChannelBaseline ReadProbeBaseline(string evidence, Guid channel)
    {
        T01WebhookProbe.RequireOrdinaryPath(evidence);
        var claimPath = Path.Combine(evidence, "claimed.json");
        var settledPath = Path.Combine(evidence, "settled.json");
        var finalPath = Path.Combine(evidence, "menu-probe-final.json");
        if (!File.Exists(claimPath) || !File.Exists(settledPath) || !File.Exists(finalPath) ||
            Directory.EnumerateFileSystemEntries(evidence, "failure.json").Any())
            throw new InvalidDataException("The T01 site probe receipts are incomplete or show a failure.");

        var claim = ReadEvidence<ProbeClaim>(claimPath);
        var settled = ReadEvidence<ProbeSettlement>(settledPath);
        var receipt = ReadEvidence<ProbeReceipt>(finalPath);
        if (channel == Guid.Empty || claim.OperationId == Guid.Empty || claim.Church != "g201" ||
            claim.AuthoritySha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigitUpper) ||
            !settled.Terminal || settled.OperationId != claim.OperationId || receipt.OperationId != claim.OperationId ||
            receipt.Baseline is not { } baseline || baseline.OrganizationId != Organization || baseline.ChannelId != channel)
            throw new InvalidDataException("The T01 site probe receipts do not identify one operation and channel.");
        return baseline;
    }

    /// <summary>站內領取證明，作業綁定同一教會與維運三鎖交接雜湊。</summary>
    private sealed record ProbeClaim(Guid OperationId, string Church, string AuthoritySha256);

    /// <summary>站內租約均已歸還的終止證明，由同一作業固定回執傳回。</summary>
    private sealed record ProbeSettlement(Guid OperationId, bool Terminal);

    /// <summary>探測成功暨原基線讀回，以整體指紋供整組驗收重新對帳。</summary>
    private sealed record ProbeReceipt(Guid OperationId, MenuChannelBaseline Baseline);

    /// <summary>只建立新的一次性證據檔並同步落盤。既有嘗試留給維運使用原作業核對。</summary>
    private static void SaveNew<T>(string path, T value)
    {
        T01WebhookProbe.RequireOrdinaryPath(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>由線 C 與 T01 維運核定的單案識別及共用宮格，不含個資或憑證。</summary>
    private sealed record Fixture(string ChurchCode, Guid ChurchId, Guid ChannelId, Guid SwapOperation,
        Guid LeaderContactId, SystemMenuInventoryEntry[]? SystemMenus);

    /// <summary>單案借用的服務與純值，離開實機入口前依序歸還，不保存於欄位或其他案例。</summary>
    private sealed record Context(string Evidence, string ChurchCode, Guid SwapOperation,
        Guid LeaderContactId, MenuChannelBaseline? ProbeBaseline, JobScope ChurchScope, JobScope OrganizationScope, MenuJobChannel Channel, MenuJobChannelAuthority Authority,
        IMenuJobLineLease Line, IReadOnlyList<SystemMenuInventoryEntry> SystemMenus, SqlMenuCapacityStore Capacity,
        IServiceProvider Services);
}
