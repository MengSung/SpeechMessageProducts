/*
檔案整體說明
G1-2 自有欄位實機驗收僅借用 G1-1 合成申請建立器、組織核對及清理器。安全入口持有 goodshepherd20 鎖，
本案例以獨立服務容器及隨機合成申請人建立一張申請，用正式資料端更新身分核驗並注入舊版本重送，
要求拒絕舊版且原稽核仍可讀。全程不呼叫簽章、配發、通知或銀行，不能作為跨包簽核通過的證據。
連線由各操作持有，故障即淘汰。即使建立回覆遺失也以本輪關聯、申請人及登記號核對後依版本精確清理，
再釋放容器、組態與鎖借用，禁止保留申請人或憑據至下一個測試。
*/
using Microsoft.Extensions.DependencyInjection;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>只驗已發布的申請核驗欄，舊版本重送不可推進序號或覆寫稽核。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-2-D365")]
public sealed class ReviewChecklistLiveTests(ITestOutputHelper output)
{
    /// <summary>以真實 RowVersion 核驗一次，讀回項目並在獨立清理期限內確認原關聯剩餘零列。</summary>
    [Fact]
    public async Task Checklist_CompareExchangeReadbackCleanup()
    {
        const string product = "GoodShepherd2";
        using var handle = G1ApplicationLiveLock.OpenD365("G1-2-D365");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)config;
        using var provider = new ServiceCollection().AddToolUtility(config, product).BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using (var lease = manager.Acquire(ct))
        {
            try { ApplicationD365LiveTests.VerifyPublishedMetadata(lease.Service, ct); }
            catch { lease.MarkFaulted(); throw; }
        }
        var tag = Guid.NewGuid().ToString("N");
        var clock = new ApplicationD365LiveTests.TestValues(tag);
        var store = new D365TenantApplicationStore(manager);
        var apply = new ApplyService(store, clock, clock, clock, product, "live-g1");
        var attempt = (Correlation: apply.IssueCorrelationId(), Applicant: "U" + tag);
        var registration = "GS2T-" + tag;
        try
        {
            var result = await apply.ApplyAsync(attempt.Applicant, attempt.Correlation,
                new ApplicationSubmission("GS2 G1-2 驗收", "合成測試地址", 9, null, registration,
                    "合成測試聯絡人", "0000000000", null, consentAccepted: true), ct);
            Assert.Equal(ApplyOutcome.Created, result.Outcome);
            var original = await store.FindByCorrelationIdAsync(product, attempt.Correlation, ct);
            Assert.NotNull(original);
            Assert.NotNull(original.Version);
            var audit = new VerificationAudit(Guid.NewGuid().ToString("D"), 1,
                "U" + Guid.NewGuid().ToString("N"), new DateTimeOffset(clock.UtcNow));
            var mutation = new VerificationMutation(original.Id, original.Version, 1, VerificationItem.IdentityAndName,
                0, new VerificationChecklist(identityAndNameVerified: true, identityAudit: audit));
            Assert.True(await store.TryUpdateVerificationAsync(mutation, ct));
            Assert.False(await store.TryUpdateVerificationAsync(mutation, ct));
            var current = await store.FindByCorrelationIdAsync(product, attempt.Correlation, ct);
            Assert.NotNull(current);
            Assert.Equal(original.Id, current.Id);
            Assert.NotEqual(original.Version, current.Version);
            Assert.True(current.VerificationChecklist.IsVerified(VerificationItem.IdentityAndName));
            Assert.Equal(1, current.VerificationChecklist.GetRevision(VerificationItem.IdentityAndName));
        }
        finally
        {
            ApplicationD365LiveTests.CleanupRound(manager, attempt, attempt, registration, registration);
        }
        output.WriteLine("goodshepherd20 checklist=1 staleRejected=1 revision=1 remaining=0");
    }
}
