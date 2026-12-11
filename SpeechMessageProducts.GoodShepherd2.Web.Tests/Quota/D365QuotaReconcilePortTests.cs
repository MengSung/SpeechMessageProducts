/*
檔案整體說明
目的與定位：保護 G4-3 對帳 adapter 在 CR-A-017 Published 欄鍵尚未具備時先行 fail closed 的契約。
主要流程：使用固定 goodshepherd20 測試組織、合成 IOrganizationService 與一次性 lease，呼叫正式 IQuotaReconcilePort；回傳缺少的 Published metadata 後，確認程式未讀取 F3 credential、未查帳本、未呼叫 LINE 用量 reader。
使用邊界與維護：測試不連 D365、LINE 或排程；合成 lease 由單一案例擁有並在 finally／using 歸還，LineChannelUsageReader 由案例建立並確定 Dispose，不含跨案例狀態。
故障注入與決定性斷言：只提供正確的組織身分，故意讓 Published metadata 缺少額度實體；斷言固定 fail-closed 例外、credential source 呼叫數為零、業務列讀取數為零及 lease 恰好歸還一次。另以合成 join 投影拒絕非測試教會、錯 Channel 或缺失／錯來源 alias 的 slot。測試只驗離線守門順序，不代表 schema 已讀回或 D365／LINE 實機完成。
輸入與輸出：固定 `QuotaChannelDay`、一次性 SDK lease、strict credential source 與測試專用 usage reader 組成單案測試依賴。錯誤 Published shape 必須在 credential 借用、業務帳本讀取與外部用量查詢之前停止；所有替身由案例獨占且不建立網路連線。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;

/// <summary>在資料結構未發布時，確認 G4-3 對帳不查 LINE、不讀業務列且完整歸還 SDK lease。</summary>
public sealed class D365QuotaReconcilePortTests
{
    private static readonly QuotaChannelDay Scope = new(
        D365TenantApplicationAccountLookup.TestOrganizationId, GoodShepherd2Product.Name, "1234567890123456789", 20261211);

    /// <summary>metadata 缺少 CR-A-017 實體時，任何 credential／LINE／帳本資料操作都不得開始。</summary>
    [Fact]
    public async Task ReadAsync_MissingPublishedSchema_FailsBeforeCredentialOrBusinessReads()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var credentials = new Mock<IChannelCredentialSource>(MockBehavior.Strict);
        int businessReads = 0;

        lease.SetupGet(value => value.Service).Returns(service.Object);
        lease.Setup(value => value.Dispose());
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results =
                    {
                        ["Detail"] = new OrganizationDetail
                        {
                            UniqueName = "goodshepherd20",
                            OrganizationId = D365TenantApplicationAccountLookup.TestOrganizationId
                        }
                    }
                };
            if (request is RetrieveEntityRequest metadata && !metadata.RetrieveAsIfPublished)
                return new RetrieveEntityResponse();
            throw new InvalidOperationException("測試遇到未預期的 SDK request。");
        });
        service.Setup(value => value.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Callback(() => businessReads++)
            .Throws(new InvalidOperationException("Published metadata gate 未能阻止業務列讀取。"));

        using var reader = new LineChannelUsageReader();
        var port = new D365QuotaReconcilePort(
            D365TenantApplicationAccountLookup.TestOrganizationId,
            manager.Object,
            credentials.Object,
            reader);

        await Assert.ThrowsAsync<InvalidOperationException>(() => port.ReadAsync(Scope, CancellationToken.None));

        credentials.Verify(value => value.TryGetCredential(It.IsAny<string>(), out It.Ref<LineChannelCredential?>.IsAny), Times.Never);
        Assert.Equal(0, businessReads);
        lease.Verify(value => value.Dispose(), Times.Once);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        service.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.AtLeastOnce);
    }

    /// <summary>同一 Channel 的帳本聚合只接受有效 GoodShepherd2 測試教會及目前配發的 Channel slot。</summary>
    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public void IsValidTestTenantSlot_RejectsOutOfScopeRows(
        bool testTenant,
        bool channelMatches,
        bool slotExists,
        bool productMatches)
    {
        var tenantId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var row = new Entity("new_quotaledger", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", tenantId),
            ["quota_tenant.new_product"] = new AliasedValue("account", "new_product",
                productMatches ? GoodShepherd2Product.Name : "OtherProduct"),
            ["quota_tenant.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001)),
            ["quota_tenant.new_istesttenant"] = new AliasedValue("account", "new_istesttenant",
                new OptionSetValue(testTenant ? 100000001 : 100000000)),
            ["quota_tenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0))
        };
        if (slotExists)
        {
            row["quota_slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant",
                new EntityReference("account", tenantId));
            row["quota_slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel",
                new EntityReference("new_linechannel", channelMatches ? channelId : Guid.NewGuid()));
            row["quota_slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus",
                new OptionSetValue(100000001));
            row["quota_slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0));
        }

        Assert.False(D365QuotaReconcilePort.IsValidTestTenantSlot(row, channelId));
    }

    /// <summary>所有測試旗標、產品、帳戶主鍵與有效 Channel slot 都吻合時才計入平台用量。</summary>
    [Fact]
    public void IsValidTestTenantSlot_AcceptsVerifiedTestChurchAndChannel()
    {
        var tenantId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var row = new Entity("new_quotaledger", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", tenantId),
            ["quota_tenant.new_product"] = new AliasedValue("account", "new_product", GoodShepherd2Product.Name),
            ["quota_tenant.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001)),
            ["quota_tenant.new_istesttenant"] = new AliasedValue("account", "new_istesttenant", new OptionSetValue(100000001)),
            ["quota_tenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0)),
            ["quota_slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", tenantId)),
            ["quota_slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channelId)),
            ["quota_slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["quota_slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0))
        };

        Assert.True(D365QuotaReconcilePort.IsValidTestTenantSlot(row, channelId));

        row["quota_tenant.new_product"] = new AliasedValue("contact", "new_product", GoodShepherd2Product.Name);
        Assert.False(D365QuotaReconcilePort.IsValidTestTenantSlot(row, channelId));
    }
}
