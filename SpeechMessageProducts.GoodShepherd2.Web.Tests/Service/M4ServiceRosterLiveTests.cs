/*
檔案整體說明
目的與定位：M4 第一輪步驟 1、2 的 goodshepherd20 LiveGS2 自有資料列驗收，透過本機完整產品 Host 呼叫正式 G3-3 排班 adapter。
主要流程：讀取本輪 g290 的已確認測試租戶清冊，預檢專用前綴為零，建立一項合成職分和三位同名會友，
再由 Host DI 解析 IServiceSlotStore 與 D365ServiceSlotStore，建立班表草稿並經原主鍵讀回。
第一位婉拒、第二位逾時、第三位並行接受兩次，最後依本輪固定主鍵、教會、前綴與 RowVersion 精確刪除並讀回零。
信任邊界與隔離：只使用固定 goodshepherd20 組織和 test-tenant CLI 建立的 g290 測試教會，所有姓名、職分、班表與事件皆為合成資料。
測試不讀取或呼叫手機、真人 LINE、F4、F5、F12 父 Action、銀行或跨包 F9 權威。未經正式交易權威驗證的外部邀請仍依產品 adapter fail closed。
資源生命週期：安全入口持有本次 D365 組織鎖，完整 Host 唯一擁有 manager、DI scope、組態及 loopback listener。
測試先排空所有並行提交，再以獨立清理期限核對八類原列，依原 ID／RowVersion 在單一交易刪除並重讀；Host 停止時四項資源指標必須回到零。
若前置清冊、Published 形狀、資料歸屬、交易結果或清理讀回不符，保留 intent 並使案例失敗，不擴大刪除範圍。
驗證：先對照線 C 最新 Published metadata，再用 Invoke-Gs2ProjectTest.ps1 的明示 goodshepherd20、WP=M4 LiveGS2 選取器執行。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>以本機完整 Host 在 g290 驗收 M4 合成班表的正式資料層閉環，不碰手機或外部派送。</summary>
[Collection(LiveGs2D365TestSuite.Name)]
[Trait("Category", "LiveGS2")]
[Trait("WP", "M4")]
public sealed class M4ServiceRosterLiveTests(ITestOutputHelper output)
{
    private const string TenantCode = "g290";
    private const string Product = "GoodShepherd2";
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>驗證同名會友以主鍵保留、婉拒與逾時遞補沿原名額、並行同版僅一位接受者，最後精確清理本輪資料。</summary>
    [Fact]
    public async Task LiveGS2_M4_ServiceRosterOwnRowsWriteReplayReadbackAndExactCleanup()
    {
        const string package = "M4";
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        Assert.Equal(package, Environment.GetEnvironmentVariable("GS2_D365_READBACK"));
        string lockPath = Path.Combine(common, "lanes", "gs2", "test-env-d365.lock");
        string owner = File.ReadAllText(lockPath);
        Assert.StartsWith($"lane=B wp={package} start=", owner, StringComparison.Ordinal);
        Assert.Contains(" purpose=LiveGS2-", owner, StringComparison.Ordinal);

        string repository = FindRepositoryRoot();
        Guid church = ReadTenantAccount(repository);
        DateOnly today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
        DateOnly serviceDate = today.AddDays(21 - (int)today.DayOfWeek);
        string code = "B34M4" + Guid.NewGuid().ToString("N")[..12];
        var draft = new ServiceRosterDraft(church, Guid.NewGuid(), Guid.NewGuid(), serviceDate, code,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        string evidenceDirectory = Path.Combine(common, "evidence", "gs2", "M4", "service-roster-live-" + code);
        Directory.CreateDirectory(evidenceDirectory);
        Save(evidenceDirectory, "intent.json", new { Organization, TenantCode, Code = code, ServiceDate = serviceDate,
            Draft = new { draft.RoleId, draft.ContactId, draft.SecondContactId, draft.ThirdContactId, draft.TeamId,
                draft.MemberId, draft.ScheduleId, draft.SlotId, draft.CandidateId, draft.HistoryId,
                draft.SecondCandidateId, draft.ThirdCandidateId }, StartedAtUtc = DateTimeOffset.UtcNow });
        output.WriteLine("M4 LiveGS2 evidence " + evidenceDirectory);

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        CancellationToken ct = deadline.Token;
        await using var liveHost = await M3M4LiveHost.OpenAsync();
        await using var scope = liveHost.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        IServiceSlotStore contract = services.GetRequiredService<IServiceSlotStore>();
        var store = services.GetRequiredService<D365ServiceSlotStore>();
        Assert.Same(store, contract);
        var metricsBefore = liveHost.Meters.GetSnapshot();
        Exception? operationFailure = null;

        try
        {
            List<Entity> preexisting = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => D365ServiceSlotStoreLiveTests.ReadOwned(service, draft, ct, VerifyM4TestChurch), ct);
            Assert.Empty(preexisting);
            Save(evidenceDirectory, "preflight.json", new { TenantCode, OwnedRows = preexisting.Count,
                PrefixIsUnique = true, TestHost = "local-full-host" });

            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                VerifyM4TestChurch(service, church, ct);
                D365ServiceSlotStoreLiveTests.CreateFixtures(service, draft);
                return true;
            }, ct);

            ServiceRosterReceipt first = store.EnsureDraft(draft, ct);
            Assert.Equal(1, first.Rank);
            Assert.Null(first.AcceptedContactId);
            Assert.Equal(first, store.ReadDraft(draft, ct));
            Assert.Equal(first, store.EnsureDraft(draft, ct));

            ServiceRosterReceipt second = Promote(first, ServiceInvitationAction.Decline,
                first.InvitedAtUtc.AddMinutes(1));
            ServiceRosterReceipt third = Promote(second, ServiceInvitationAction.Expire,
                second.InvitedAtUtc.AddHours(24));
            DateTimeOffset acceptanceAt = third.InvitedAtUtc.AddMinutes(1);
            Task<bool> AcceptAsync() => Task.Run(() =>
                store.TryTransition(draft, third, ServiceInvitationAction.Accept, acceptanceAt, ct), ct);
            bool[] outcomes = await Task.WhenAll(AcceptAsync(), AcceptAsync());
            Assert.Single(outcomes, applied => applied);

            ServiceRosterReceipt final = store.ReadDraft(draft, ct)
                ?? throw new InvalidOperationException("M4 原名額在並行接受後消失。");
            Assert.Equal(draft.ThirdContactId, final.AcceptedContactId);
            Assert.True(final.SlotVersion > third.SlotVersion);
            Assert.True(final.CandidateVersion > third.CandidateVersion);
            List<Entity> rows = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => D365ServiceSlotStoreLiveTests.ReadOwned(service, draft, ct, VerifyM4TestChurch), ct);
            Assert.Equal(12, rows.Count);
            Save(evidenceDirectory, "readback.json", new { First = first, Second = second, Third = third,
                AcceptanceAt = acceptanceAt, Outcomes = outcomes, Final = final, Rows = rows.Count,
                SameNameContactsRetained = 3, SelectedContactIsThirdCandidate = final.AcceptedContactId == draft.ThirdContactId });

            ServiceRosterReceipt Promote(ServiceRosterReceipt before, ServiceInvitationAction action, DateTimeOffset at)
            {
                Assert.True(store.TryTransition(draft, before, action, at, ct));
                ServiceRosterReceipt next = store.ReadDraft(draft, ct)
                    ?? throw new InvalidOperationException("M4 遞補後原名額消失。");
                Assert.Equal(before.Rank + 1, next.Rank);
                Assert.Null(next.AcceptedContactId);
                Assert.True(next.SlotVersion > before.SlotVersion);
                Assert.InRange(next.InvitedAtUtc, at, at.AddMinutes(1));
                return next;
            }
        }
        catch (Exception failure)
        {
            operationFailure = failure;
            throw;
        }
        finally
        {
            try
            {
                using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                int deleted = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                    service => D365ServiceSlotStoreLiveTests.Cleanup(service, draft, cleanupDeadline.Token,
                        VerifyM4TestChurch),
                    cleanupDeadline.Token);
                Save(evidenceDirectory, "cleanup-readback.json", new { Deleted = deleted, Remaining = 0,
                    OperationPassed = operationFailure is null, CompletedAtUtc = DateTimeOffset.UtcNow });
                if (operationFailure is null) Assert.Equal(12, deleted);
                output.WriteLine($"M4 g290 原列精確清理 {deleted}，讀回零殘留。");
            }
            catch (Exception cleanupFailure) when (operationFailure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(
                    new AggregateException("M4 操作及本輪原列清理皆失敗，需依 intent 對帳。", operationFailure, cleanupFailure));
            }

            var metricsAfter = liveHost.Meters.GetSnapshot();
            Save(evidenceDirectory, "resource-baseline.json", new { Before = metricsBefore, After = metricsAfter,
                QueueReturnedToZero = metricsAfter.WebhookQueueDepth == 0,
                DataverseLeasesReturnedToZero = metricsAfter.DataverseLeasesActive == 0,
                SchedulerJobsReturnedToZero = metricsAfter.SchedulerJobsRunning == 0,
                PushBatchesReturnedToZero = metricsAfter.PushBatchesInflight == 0 });
            Assert.Equal(0, metricsAfter.WebhookQueueDepth);
            Assert.Equal(0, metricsAfter.DataverseLeasesActive);
            Assert.Equal(0, metricsAfter.SchedulerJobsRunning);
            Assert.Equal(0, metricsAfter.PushBatchesInflight);
        }
    }

    /// <summary>每次建立、讀取及清理前都驗證同一清冊中的 g290 測試教會，阻止共用 G2-1 g201 範圍被誤用。</summary>
    private static void VerifyM4TestChurch(IOrganizationService service, Guid accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", accountId,
            new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account", Id: var id } || id != accountId ||
            account.GetAttributeValue<string>("new_tenantcode") != TenantCode ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: 100000001 })
            throw new InvalidOperationException("M4 g290 is not the active GoodShepherd2 test church.");
    }

    /// <summary>由正式 CLI 留下的 g290 manifest 讀取唯一帳戶主鍵，拒絕其他組織、代碼或未知建立結果。</summary>
    private static Guid ReadTenantAccount(string repository)
    {
        string path = Path.Combine(repository, "artifacts", "test-tenants", TenantCode + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 8
        });
        JsonElement root = document.RootElement;
        if (root.GetProperty("organization").GetString() != "goodshepherd20" ||
            root.GetProperty("product").GetString() != Product || root.GetProperty("code").GetString() != TenantCode ||
            root.GetProperty("creationOutcome").GetString() != "confirmed")
            throw new InvalidDataException("M4 test-tenant manifest is not confirmed g290 in goodshepherd20.");
        Guid[] accounts = root.GetProperty("records").EnumerateArray()
            .Where(item => item.GetProperty("entity").GetString() == "account")
            .Select(item => Guid.Parse(item.GetProperty("id").GetString()!)).ToArray();
        return Assert.Single(accounts);
    }

    /// <summary>從目前隔離 worktree 的固定根目錄讀 manifest，不使用工作站 cwd 作為資料範圍。</summary>
    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "SpeechMessageProducts.sln")))
            current = current.Parent;
        return current?.FullName ?? throw new DirectoryNotFoundException("M4 worktree root was not found.");
    }

    /// <summary>使用 create-new 與同步 flush 保存合成意圖及逐步讀回，避免覆寫前一場次證據。</summary>
    private static void Save<T>(string directory, string name, T value)
    {
        using var stream = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value);
        stream.Flush(flushToDisk: true);
    }
}
