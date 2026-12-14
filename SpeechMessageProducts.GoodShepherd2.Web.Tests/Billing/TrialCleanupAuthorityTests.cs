/*
 * 檔案整體說明
 * 目的與定位：驗證 G4-2 D365 清理續作的租戶、代次與名額隔離，使用既有嚴格 SDK 替身，不連外部服務。
 * 主要功能與流程：以當次合成的原取消、已隔離名額和清理工作為輸入，注入跨教會、重複、清冊截斷及交易故障；
 * 驗證拒絕前零寫入、接手只遞增一次欄標、原到期工作與進度以同一筆版本交易更新，無帳實證明不釋放。
 * 使用邊界與維護：每案獨立持有資料，替身只回放交易補丁，不模擬實機的資料庫鎖。每個入口的租約歸還數
 * 逐案核對，不建立外部資源或背景作業。本測試不宣稱首次清冊凍結或 LINE 實機驗收完成。
 */
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>沿用已發布十種工作及原商戶綁定的嚴格場景，只替換清理階段所需的單次合成列。</summary>
public sealed partial class D365TrialLifecycleStoreTests
{
    /// <summary>清冊或占用不完整必須在取權前退出。並行接手與逾時僅提交一次，每次呼叫結束均回收租約。</summary>
    [Theory]
    [InlineData("early")]
    [InlineData("owned")]
    [InlineData("allocated")]
    [InlineData("wrong-tenant")]
    [InlineData("stale-generation")]
    [InlineData("wrong-fence")]
    [InlineData("missing-release")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    [InlineData("timeout")]
    [InlineData("resume")]
    public async Task Cleanup_ReclaimsOnlyExpiredScopedManifest(string variant)
    {
        var (scenario, claim, _, _, _, _) = PendingFixture("cancel");
        var sdk = scenario.Sdk;
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var due = now.AddHours(variant == "early" ? 1 : -2).UtcDateTime;
        var account = sdk.Object.Retrieve("account", Scope.TenantId, new ColumnSet());
        account["new_lifecyclestatus"] = new OptionSetValue(100000005);
        account["new_reserveuntil"] = due;
        var slotId = account.GetAttributeValue<EntityReference>("new_channelslot").Id;
        var slot = sdk.Object.Retrieve("new_channelslot", slotId, new ColumnSet());
        slot["new_slotstatus"] = new OptionSetValue((int)(variant == "allocated" ? SlotStatus.Allocated : SlotStatus.Cleaning));
        claim["new_claimstatus"] = new OptionSetValue(100000002);
        claim["new_providerstatus"] = "1C351";

        Entity Work(string table, string version) => new(table, Guid.NewGuid())
        {
            RowVersion = version, ["new_tenantid"] = account.ToEntityReference(), ["new_trialid"] = account.ToEntityReference(),
            ["new_generation"] = claim["new_generation"], ["new_operationid"] = claim["new_operationid"],
            ["new_fence"] = claim["new_fence"], ["statecode"] = new OptionSetValue(0),
            ["new_leaseexpireson"] = now.AddMinutes(variant == "owned" ? 2 : -2).UtcDateTime
        };
        var job = Work("new_gs2trialjob", "201");
        job["new_jobkey"] = "trial-retention-cleanup-" + claim["new_operationid"];
        job["new_jobkind"] = new OptionSetValue(100000007);
        job["new_jobstatus"] = new OptionSetValue(100000001);
        job["new_dueon"] = due;
        var target = Work("new_gs2trialjob", "202");
        target.Attributes.Remove("new_leaseexpireson");
        target["new_jobkind"] = new OptionSetValue(100000005);
        target["new_jobstatus"] = new OptionSetValue(100000000);
        var cancellation = Work("new_gs2cleanupresource", "203");
        cancellation["new_resourcekind"] = new OptionSetValue(100000001);
        cancellation["new_resourceid"] = target.Id.ToString("D");
        cancellation["new_entitylogicalname"] = target.LogicalName;
        cancellation["new_cleanupstatus"] = new OptionSetValue(100000000);
        var release = Work("new_gs2cleanupresource", "204");
        release["new_resourcekind"] = new OptionSetValue(100000004);
        release["new_resourceid"] = slot.Id.ToString("D");
        release["new_entitylogicalname"] = slot.LogicalName;
        release["new_cleanupstatus"] = new OptionSetValue(100000000);
        if (variant == "wrong-tenant") release["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        if (variant == "wrong-fence") release["new_fence"] = "0000000000000000002";
        if (variant == "stale-generation") job["new_generation"] = "0000000000000000006";
        var steps = new EntityCollection([release, cancellation]) { MoreRecords = variant == "truncated" };
        if (variant == "missing-release") steps.Entities.Remove(release);
        if (variant == "duplicate") steps.Entities.Add(cancellation);
        sdk.Setup(s => s.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == job.LogicalName)))
            .Returns(new EntityCollection([job]));
        sdk.Setup(s => s.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == release.LogicalName && q.TopCount == 4097)))
            .Returns(steps);
        sdk.Setup(s => s.Retrieve(target.LogicalName, target.Id, It.IsAny<ColumnSet>())).Returns(target);
        int commits = 0;
        sdk.Setup(s => s.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns((OrganizationRequest raw) =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(raw);
            commits++;
            Assert.Equal(7, transaction.Requests.Count);
            if (variant == "timeout") throw new TimeoutException();
            foreach (var request in transaction.Requests)
            {
                var update = Assert.IsType<UpdateRequest>(request);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.False(string.IsNullOrWhiteSpace(update.Target.RowVersion));
                var existing = new[] { job, cancellation, release, target }.SingleOrDefault(row => row.Id == update.Target.Id);
                if (existing == null) continue;
                Assert.Equal(existing.RowVersion, update.Target.RowVersion);
                foreach (var pair in update.Target.Attributes) existing[pair.Key] = pair.Value;
            }
            return new ExecuteTransactionResponse();
        });

        Task<TenantCleanupClaimResult> Claim() => scenario.Store.ClaimCleanupAsync(Scope, Scope.TenantId, now, default);
        if (variant == "resume")
        {
            var result = await Claim();
            var plan = Assert.IsType<TenantCleanupPlan>(result.Plan);
            Assert.Equal(2, plan.Fence);
            Assert.Equal(job.Id, plan.ClaimId);
            Assert.Equal(2, plan.Resources.Count);
            Assert.Equal(TrialLifecycleOutcome.Conflict, await scenario.Store.ProcessResourceAsync(
                plan with { Fence = 1 }, plan.Resources[0], default));
            Assert.Equal(TrialLifecycleOutcome.Applied, await scenario.Store.ProcessResourceAsync(plan, plan.Resources[0], default));
            Assert.Equal(100000003, target.GetAttributeValue<OptionSetValue>("new_jobstatus").Value);
            Assert.Equal(100000002, cancellation.GetAttributeValue<OptionSetValue>("new_cleanupstatus").Value);
            Assert.Equal(TrialLifecycleOutcome.AlreadyApplied, await scenario.Store.ProcessResourceAsync(plan, plan.Resources[0], default));
            await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() =>
                scenario.Store.ProcessResourceAsync(plan, plan.Resources[1], default));
            Assert.Equal((int)SlotStatus.Cleaning, slot.GetAttributeValue<OptionSetValue>("new_slotstatus").Value);
            Assert.Equal(2, commits);
            Assert.Equal(5, scenario.LeaseDisposals);
            return;
        }
        if (variant is "early" or "owned")
            Assert.Equal(new TenantCleanupClaimResult(variant == "early" ? TrialLifecycleOutcome.NotDue : TrialLifecycleOutcome.Processing),
                await Claim());
        else if (variant == "timeout") await Assert.ThrowsAsync<TimeoutException>(Claim);
        else await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Claim);
        Assert.Equal(variant == "timeout" ? 1 : 0, commits);
        Assert.Equal(1, scenario.LeaseDisposals);
    }
}
