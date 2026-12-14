/*
 * 檔案整體說明
 * 目的與定位：G4-2 清理及換版異常的離線回歸測試。沿用同一測試類別的嚴格 SDK 模擬及完整發布中繼資料，
 * 測試範圍：只在個別測試保存一張原工作列與一張異常列。注入提交後回覆遺失、錯誤世代與重複查詢結果，
 * 檢查原鍵恢復、通知不倒退及租約釋放。
 * 使用邊界與維護：沒有跨測試資料庫、網路或計時器，不能取代實機回執。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>以正式資料端處理異常，只模擬組織邊界並核對兩條業務路徑共用的隔離契約。</summary>
public sealed partial class D365TrialLifecycleStoreTests
{
    /// <summary>模擬建立成功但回覆遺失，已通知後重播不可再建、重設或更動原工作。異常重複或跨租戶時一律拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Incident_ReconcilesLostReplyWithoutOverwritingProgress(bool swap)
    {
        var scenario = new Scenario(string.Empty);
        var tenant = Scope.TenantId;
        var deadline = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600);
        var menu = MenuSwapPlan with { TrialId = tenant, LeaseExpiresAtUtc = deadline };
        var resource = CleanupResource with { TrialId = tenant };
        var cleanup = CleanupPlan with { Trial = Snapshot with { TrialId = tenant, State = TrialLifecycleState.CleanupPending },
            Resources = [resource], LeaseExpiresAtUtc = deadline };
        var anomaly = new LifecycleAnomaly(Scope, tenant,
            swap ? LifecycleAnomalyKind.MenuSwapFailed : LifecycleAnomalyKind.CleanupFailed,
            swap ? menu.TrialMenuSetId : resource.ResourceId);
        var operation = swap ? menu.OperationId : cleanup.OperationId;
        const string generation = "0000000000000000001";
        var account = new Entity("account", tenant)
        {
            ["new_product"] = "GoodShepherd2", ["new_trialgeneration"] = generation,
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0)
        };
        var work = new Entity(swap ? "new_gs2menuswap" : "new_gs2cleanupresource", swap ? menu.SwapId : Guid.NewGuid())
        {
            ["new_tenantid"] = account.ToEntityReference(), ["new_trialid"] = account.ToEntityReference(),
            ["new_generation"] = generation, ["new_operationid"] = operation.ToString("D"),
            ["new_fence"] = generation, ["new_leaseexpireson"] = deadline.UtcDateTime,
            ["new_resourcekind"] = new OptionSetValue(100000000), ["new_resourceid"] = resource.ResourceId.ToString("D"),
            ["new_entitylogicalname"] = resource.EntityLogicalName,
            ["new_originalchannelid"] = new EntityReference("new_linechannel", menu.ChannelId),
            ["new_originalmenusetid"] = new EntityReference("new_menuset", menu.TrialMenuSetId),
            ["new_targetmenusetid"] = new EntityReference("new_menuset", menu.ActiveMenuSetId),
            ["statecode"] = new OptionSetValue(0)
        };
        Entity? saved = null;
        bool duplicate = false;
        scenario.Sdk.Setup(s => s.Retrieve("account", tenant, It.IsAny<ColumnSet>())).Returns(account);
        scenario.Sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase raw) =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal(2, query.TopCount);
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && tenant.Equals(c.Values.Single()));
            if (query.EntityName == work.LogicalName) return new EntityCollection([work]);
            Assert.Equal("new_gs2lifecycleincident", query.EntityName);
            if (saved == null) return new EntityCollection();
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_incidentkey" &&
                Equals(saved["new_incidentkey"], c.Values.Single()));
            return duplicate ? new EntityCollection([saved, saved]) : new EntityCollection([saved]);
        });
        scenario.Sdk.Setup(s => s.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            Assert.Null(saved);
            Assert.Equal("new_gs2lifecycleincident", row.LogicalName);
            Assert.Equal(swap ? 100000003 : 100000002, row.GetAttributeValue<OptionSetValue>("new_incidentkind").Value);
            Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_notificationintent").Value);
            Assert.Equal(operation.ToString("D"), row["new_operationid"]);
            saved = row;
            throw new TimeoutException();
        });
        Task Report() => swap ? scenario.Store.RecordSwapFailureAsync(menu, anomaly, default)
            : scenario.Store.RecordCleanupFailureAsync(cleanup, anomaly, default);

        work["new_fence"] = "0000000000000000002";
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Report);
        work["new_fence"] = generation;
        await Assert.ThrowsAsync<TimeoutException>(Report);
        saved!["new_notificationintent"] = new OptionSetValue(100000002);
        await Report();
        duplicate = true;
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Report);
        duplicate = false;
        saved["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Report);
        scenario.Sdk.Verify(s => s.Create(It.IsAny<Entity>()), Times.Once);
        scenario.Sdk.Verify(s => s.Update(It.IsAny<Entity>()), Times.Never);
        Assert.Equal(5, scenario.LeaseDisposals);
    }
}
