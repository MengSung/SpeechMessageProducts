/*
 * 檔案整體說明
 * 目的與定位：G4-2 原試用待查占用的正式讀取邊界。測試以合成 SDK 回覆代表已發布與尚未發布的原商戶欄。
 * 主要流程：在單次測試內建立教會、原名額、付款意圖及占用，注入錯誤世代、跨教會、重複、競爭與缺欄，
 * 確認只有原試用正確時可交付待查快照。已終結的占用不查付款資料，舊租約不會取得重新送出權。
 * 使用邊界與維護：只模擬 SDK，使用正式資料端與嚴格租約核對，無銀行或 D365 連線，不保留測試外狀態。
 */
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>從正式入口驗證待查資料只能來自同一個仍有效的試用及原始付款意圖。</summary>
public sealed partial class D365TrialLifecycleStoreTests
{
    /// <summary>各異常都應拒絕，不得自行填補歷史資料。已完成或查無回空值，原占用只讀不寫且歸還唯一租約。</summary>
    [Theory]
    [InlineData("capture")]
    [InlineData("cancel")]
    [InlineData("closed")]
    [InlineData("none")]
    [InlineData("duplicate")]
    [InlineData("stale")]
    [InlineData("wrong-slot")]
    [InlineData("wrong-order")]
    [InlineData("missing-profile")]
    [InlineData("missing-schema")]
    [InlineData("wrong-generation")]
    [InlineData("changed")]
    public async Task PendingTrial_OnlyReturnsOriginalBoundIntent(string variant)
    {
        var scenario = new Scenario(string.Empty);
        var org = scenario.Sdk;
        var id = Scope.TenantId;
        var slotId = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var order = Guid.NewGuid();
        var op = Guid.NewGuid();
        const string generation = "0000000000000000007";
        var end = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var account = new Entity("account", id)
        {
            RowVersion = "101", ["new_trialgeneration"] = generation, ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0), ["new_lifecyclestatus"] = new OptionSetValue(100000002),
            ["new_trialenddate"] = end, ["new_channelslot"] = new EntityReference("new_channelslot", slotId)
        };
        var slot = new Entity("new_channelslot", slotId)
        {
            RowVersion = "102", ["new_tenant"] = variant == "wrong-slot" ? new EntityReference("account", Guid.NewGuid()) : account.ToEntityReference(),
            ["new_channel"] = new EntityReference("new_linechannel", channel),
            ["new_slotstatus"] = new OptionSetValue((int)SlotStatus.Allocated)
        };
        var claim = new Entity("new_gs2trialclaim", Guid.NewGuid())
        {
            RowVersion = "103", ["new_tenantid"] = account.ToEntityReference(), ["new_trialid"] = account.ToEntityReference(),
            ["new_generation"] = variant == "stale" ? "0000000000000000006" : generation,
            ["new_operationid"] = op.ToString("D"), ["new_fence"] = "0000000000000000001",
            ["new_claimstatus"] = new OptionSetValue(variant == "closed" ? 100000002 : 100000001),
            ["new_action"] = new OptionSetValue(variant == "cancel" ? 100000001 : 100000000),
            ["new_claimedon"] = end, ["new_leaseexpireson"] = end.AddMinutes(1), ["statecode"] = new OptionSetValue(0)
        };
        var intent = new Entity("new_paymentintent", order)
        {
            RowVersion = "104", ["new_tenantid"] = account.ToEntityReference(), ["new_product"] = "GoodShepherd2",
            ["new_trialgeneration"] = variant == "wrong-generation" ? "7" : generation,
            ["new_merchantorderno"] = (variant == "wrong-order" ? Guid.NewGuid() : order).ToString("N"),
            ["new_amount"] = 1, ["new_purpose"] = new OptionSetValue(100000000),
            ["new_activationmode"] = new OptionSetValue(100000000), ["new_intentstatus"] = new OptionSetValue(100000002),
            ["new_trialsubmissionstage"] = new OptionSetValue(100000003), ["statecode"] = new OptionSetValue(0)
        };
        if (variant != "missing-profile") intent["new_originalpaymentprofileid"] = profile.ToString("D");
        var metadata = new EntityMetadata { LogicalName = "new_paymentintent" };
        StringAttributeMetadata Field(string name, int length) => new()
        {
            LogicalName = name, MaxLength = length, IsAuditEnabled = new BooleanManagedProperty(true),
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
        };
        typeof(EntityMetadata).GetProperty(nameof(metadata.Attributes))!.SetValue(metadata, new AttributeMetadata[]
        {
            Field("new_trialgeneration", 19), Field("new_originalpaymentprofileid", variant == "missing-schema" ? 32 : 36)
        });
        org.Setup(o => o.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentintent" &&
            !r.RetrieveAsIfPublished))).Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });
        org.Setup(o => o.Retrieve("new_gs2trialclaim", claim.Id, It.IsAny<ColumnSet>())).Returns(claim);
        org.Setup(o => o.Retrieve("new_paymentintent", order, It.IsAny<ColumnSet>())).Returns(intent);
        int accountReads = 0;
        org.Setup(o => o.Retrieve("account", id, It.IsAny<ColumnSet>())).Returns(() =>
            ++accountReads > 1 && variant == "changed" ? new Entity("account", id) { RowVersion = "105" } : account);
        org.Setup(o => o.Retrieve("new_channelslot", slotId, It.IsAny<ColumnSet>())).Returns(slot);
        org.Setup(o => o.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase raw) =>
        {
            var q = Assert.IsType<QueryExpression>(raw);
            Assert.Equal(2, q.TopCount);
            Assert.Contains(q.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && id.Equals(c.Values.Single()));
            if (q.EntityName == "new_paymentintent")
            {
                Assert.False(variant is "closed" or "none" or "missing-schema");
                return new EntityCollection([intent]);
            }
            Assert.Equal("new_gs2trialclaim", q.EntityName);
            return variant switch
            {
                "none" => new EntityCollection(),
                "duplicate" => new EntityCollection([claim, claim]),
                _ => new EntityCollection([claim])
            };
        });
        Task<TrialMaintenanceClaim?> Read() => scenario.Store.ReadPendingClaimAsync(Scope, id, default);
        if (variant is "none" or "closed") Assert.Null(await Read());
        else if (variant is "capture" or "cancel")
        {
            var result = Assert.IsType<TrialMaintenanceClaim>(await Read());
            Assert.Equal(variant == "cancel" ? TrialMaintenanceAction.Cancel : TrialMaintenanceAction.Capture, result.Action);
            Assert.Equal(op, result.OperationId);
            Assert.Equal(7, result.Generation);
            Assert.Equal(1, result.Fence);
            Assert.Equal(profile, result.Trial.PaymentProfileId);
            Assert.Equal(channel, result.Trial.ChannelId);
            Assert.Equal(order.ToString("N"), result.Trial.OriginalOrderNumber);
            Assert.Equal(end.AddMinutes(1), result.LeaseExpiresAtUtc.UtcDateTime);
        }
        else await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Read);
        Assert.Equal(1, scenario.LeaseDisposals);
        Assert.Equal(0, scenario.BusinessRowWrites);
    }
}
