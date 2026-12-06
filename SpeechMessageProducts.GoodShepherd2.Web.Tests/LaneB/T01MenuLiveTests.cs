/*
檔案整體說明
目的與定位：G1-4 的 LiveGS2 唯讀盤點、站內單張回執及整組宮格驗收。
主要功能與流程：CX-007 單張探測由已部署的 GoodShepherd2Test 原程序執行。測試只讀維運交付的同輪
領取、原意圖、額度、LINE 建立／歸屬／刪除、基線、終止及入口關閉回執，確認 g201／T01 的成立條件。
整組案例先核對同一組回執，再借用 Host
的 F3、F4、平台 SQL 及正式宮格作業重新比對基線，之後才執行建立、重送、換版及清理。三份階段回執保存本次 D365 正式列識別，供線 C 核對已清理狀態與實體存在。
使用邊界與維護：盤點及整組案例依序取得 D365、SQL、LINE 的測試鎖，只使用固定測試組織與具憑證
釘選的測試 SQL。這兩個案例的 User Secrets 由當次測試 Host 借用，站內單張回執讀取器不載入秘密。
維運在權威鎖下完成探測，撤除啟用檔並讀回不存在，關閉回執以同輪權威雜湊及原終止檔雜湊繫結。
維運將回執交付到受限資料夾。檔案讀取有大小限制，
每次同步寫入及釋放唯一串流；單份版本回執最多二十四筆，不保存原始資料列或錯誤欄位。測試 Host 等各操作返回後反序處置 LINE、作用範圍、Host 與鎖。
資料不明或有遺留意圖即停止，保留原作業供對帳。驗收證據來自原站內作業及維運交付。
*/
using System.Security.Cryptography;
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

    /// <summary>以 g201 的固定清冊核對站內單張、終止及維運關閉回執。驗證期間只讀交付檔案。</summary>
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
            (phase, rows) => SaveNew(Path.Combine(context.Evidence, $"operation-versions-{phase}.json"), new
            {
                scope.OrganizationId,
                context.ChurchCode,
                scope.TenantId,
                ChannelId = channel.Id,
                Operations = new { intent.Build, intent.Swap, intent.Cleanup },
                CapturedAtUtc = DateTimeOffset.UtcNow,
                Rows = rows.Select(row => new
                {
                    row.Id,
                    row.RoleCode,
                    row.TemplateVersion,
                    State = row.State.ToString(),
                    row.RichMenuId,
                    row.AliasId
                })
            }), ct);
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

    /// <summary>
    /// 借用固定證據檔至讀取完成。限制單檔長度，拒絕連結、超量或無法解析的回執。
    /// 有交接雜湊時，以同一批原始位元組完成雜湊與解析，避免兩次讀取確認不同版本。
    /// </summary>
    private static T ReadEvidence<T>(string path, string? expectedSha256 = null) where T : class
    {
        T01WebhookProbe.RequireOrdinaryPath(path);
        if (!File.Exists(path))
            throw new InvalidDataException("The T01 evidence file is missing.");
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length is < 2 or > 8192)
            throw new InvalidDataException("The T01 evidence size is invalid.");

        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 ||
            expectedSha256 is not null && Convert.ToHexString(SHA256.HashData(bytes)) != expectedSha256 ||
            JsonSerializer.Deserialize<T>(bytes, EvidenceJson) is not { } value)
            throw new InvalidDataException("The T01 evidence shape or digest is invalid.");
        return value;
    }

    /// <summary>
    /// 只接受維運從站內交付的同輪 g201 回執。確認終態、原權威窗口以及同輪額度與 LINE 操作，
    /// 讀回的基線須與原意圖一致。關閉讀回同時繫結啟用檔已移除、權威窗口及終止檔原始位元組。
    /// </summary>
    internal static MenuChannelBaseline ReadProbeBaseline(string evidence, Guid channel)
    {
        T01WebhookProbe.RequireOrdinaryPath(evidence);
        var claimPath = Path.Combine(evidence, "claimed.json");
        var settledPath = Path.Combine(evidence, "settled.json");
        var finalPath = Path.Combine(evidence, "menu-probe-final.json");
        var closurePath = Path.Combine(evidence, "closed.json");
        if (!File.Exists(claimPath) || !File.Exists(settledPath) || !File.Exists(finalPath) ||
            !File.Exists(closurePath) || Directory.EnumerateFileSystemEntries(evidence, "failure.json").Any())
            throw new InvalidDataException("The T01 site probe receipts are incomplete or show a failure.");

        var claim = ReadEvidence<ProbeClaim>(claimPath);
        var closure = ReadEvidence<ProbeClosure>(closurePath);
        if (channel == Guid.Empty || claim.OperationId == Guid.Empty || claim.Church != "g201" ||
            claim.AuthoritySha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigitUpper) ||
            claim.AuthorityExpiresUtc.Offset != TimeSpan.Zero ||
            closure.OperationId != claim.OperationId || closure.AuthoritySha256 != hash ||
            closure.SiteName != "GoodShepherd2Test" || !closure.EnableFileAbsent ||
            closure.ObservedUtc == default || closure.ObservedUtc.Offset != TimeSpan.Zero ||
            closure.ObservedUtc >= claim.AuthorityExpiresUtc ||
            closure.SettlementSha256 is not { Length: 64 } settlementHash || !settlementHash.All(char.IsAsciiHexDigitUpper))
            throw new InvalidDataException("The T01 site probe closure does not identify the original authority window.");

        var settled = ReadEvidence<ProbeSettlement>(settledPath, settlementHash);
        var receipt = ReadEvidence<ProbeReceipt>(finalPath);
        if (!settled.Terminal || settled.OperationId != claim.OperationId || receipt.OperationId != claim.OperationId ||
            receipt.Baseline is not { } baseline || baseline.OrganizationId != Organization || baseline.ChannelId != channel)
            throw new InvalidDataException("The T01 site probe receipts do not identify one operation and channel.");

        CheckProbeHistory(evidence, claim.OperationId, baseline);
        return baseline;
    }

    /// <summary>
    /// 以站內原意圖為基準查五份受限回執，核對同一 UTC 額度桶及同一正式 LINE 宮格識別。
    /// 歸屬回執才證明本輪讀回該識別，刪除回覆與回復基線同時成立才接受。每檔讀畢立即釋放，
    /// 本方法不持有 LINE 用戶端、租約或任何可用於重送的狀態。
    /// </summary>
    private static void CheckProbeHistory(string evidence, Guid operation, MenuChannelBaseline restored)
    {
        var intent = ReadEvidence<ProbeIntent>(Path.Combine(evidence, "menu-probe-intent.json"));
        var budget = ReadEvidence<ProbeBudget>(Path.Combine(evidence, "menu-probe-budget.json"));
        var create = ReadEvidence<ProbeCreateResponse>(Path.Combine(evidence, "menu-probe-create-response.json"));
        var owned = ReadEvidence<ProbeMenuReceipt>(Path.Combine(evidence, "menu-probe-created.json"));
        var deleted = ReadEvidence<ProbeMenuReceipt>(Path.Combine(evidence, "menu-probe-delete-response.json"));
        if (intent.OperationId != operation || intent.Name != $"gs2-t01-probe-{operation:N}" ||
            intent.Baseline != restored || intent.BudgetHourUtc <= 0 ||
            budget.OperationId != operation || budget.BudgetHourUtc != intent.BudgetHourUtc ||
            !budget.CreateConfirmed || !budget.DeleteConfirmed ||
            create.OperationId != operation || !create.ValidId || !MenuBuildSession.IsProviderId(create.MenuId) ||
            owned.OperationId != operation || owned.MenuId != create.MenuId ||
            deleted.OperationId != operation || deleted.MenuId != owned.MenuId)
            throw new InvalidDataException("The T01 site probe receipts do not confirm the original intent, ownership and cleanup.");
    }

    /// <summary>站內領取證明，作業綁定同一教會、維運三鎖交接雜湊及權威期限。</summary>
    private sealed record ProbeClaim(Guid OperationId, string Church, string AuthoritySha256, DateTimeOffset AuthorityExpiresUtc);

    /// <summary>站內租約均已歸還的終止證明，由同一作業固定回執傳回。</summary>
    private sealed record ProbeSettlement(Guid OperationId, bool Terminal);

    /// <summary>
    /// 既有維運管道在鎖有效期間讀回固定測試站啟用檔不存在。只保存原作業、權威與終止檔雜湊、
    /// 固定站名及 UTC 觀測時間，供線 B 確認關閉回執屬於同一輪。
    /// </summary>
    private sealed record ProbeClosure(Guid OperationId, string AuthoritySha256, string SettlementSha256,
        string SiteName, bool EnableFileAbsent, DateTimeOffset ObservedUtc);

    /// <summary>對外建立前的原意圖，保存當時已對帳基線以及預計使用的 UTC 額度桶。</summary>
    private sealed record ProbeIntent(Guid OperationId, string Name, MenuChannelBaseline Baseline, long BudgetHourUtc);

    /// <summary>同一 F4 計數窗口內取得的建立與刪除額度讀回，台帳由原站內 F4 擁有。</summary>
    private sealed record ProbeBudget(Guid OperationId, long BudgetHourUtc, bool CreateConfirmed, bool DeleteConfirmed);

    /// <summary>LINE 回覆的候選 ID，只代表建立回覆，須有同輪歸屬讀回才可作為刪除的證據。</summary>
    private sealed record ProbeCreateResponse(Guid OperationId, string? MenuId, bool ValidId);

    /// <summary>站內盤點確認的本輪宮格或同一正式 ID 的刪除回覆，兩者由各自固定檔名區分。</summary>
    private sealed record ProbeMenuReceipt(Guid OperationId, string MenuId);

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
