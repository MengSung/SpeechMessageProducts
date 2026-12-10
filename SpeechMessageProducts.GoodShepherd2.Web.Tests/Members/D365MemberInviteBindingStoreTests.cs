/*
檔案整體說明
目的與定位：驗證 G1-7 MemberBinding D365 owner 對已發布結構缺項採 fail closed，並固定合成 SDK 的資料存取邊界。
主要功能與流程：以合成 WhoAmI、Published metadata 與短期租約呼叫真實 D365MemberInviteBindingStore。注入 new_memberinvite 缺少 `new_codeprotected` 的 metadata，斷言 owner 在查詢任何資料列或組裝 ExecuteTransaction 前拒絕，沒有 Create／Update；metadata fault 後唯一 lease 必須標記 fault 並 Dispose。
使用邊界與維護：測試不連線 D365、LINE 或 SQL，所有 Entity、metadata、lease 與 mock 由單案持有。故障注入只改合成 metadata，測試結束即釋放；目前僅證明已發布 capability gate 的拒絕行為，尚未覆蓋成功交易、Contact 綁定讀回或 LiveGS2，也不代表新鮮 metadata 已讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>以合成 Dataverse metadata 驗證 MemberBinding owner 在 schema 缺件時零列寫入。</summary>
public sealed class D365MemberInviteBindingStoreTests
{
    /// <summary>缺失已發布受保護明碼欄時拒絕於 row query 前，並 fault／dispose 唯一租約。</summary>
    [Fact]
    public async Task EnsureBindingAsync_MissingPublishedInviteField_FailsBeforeAnyRowWrite()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var organization = VerseSeedImporter.TestOrganizationId;
        service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest)
                return new WhoAmIResponse
                {
                    Results = new ParameterCollection
                    {
                        ["OrganizationId"] = organization,
                        ["UserId"] = Guid.NewGuid(),
                        ["BusinessUnitId"] = Guid.NewGuid()
                    }
                };
            if (request is RetrieveEntityRequest { LogicalName: "new_memberinvite" })
                return MissingProtectedCodeMetadata();
            throw new InvalidOperationException("Unexpected synthetic SDK request.");
        });
        service.Setup(item => item.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_memberinvite", Guid.NewGuid()));
        var failedLease = new Mock<IClientLease>(MockBehavior.Strict);
        failedLease.SetupGet(item => item.Service).Returns(service.Object);
        failedLease.Setup(item => item.MarkFaulted());
        failedLease.Setup(item => item.Dispose());
        var recoveryLease = new Mock<IClientLease>(MockBehavior.Strict);
        recoveryLease.SetupGet(item => item.Service).Returns(service.Object);
        recoveryLease.Setup(item => item.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(item => item.Acquire(It.IsAny<CancellationToken>()))
            .Returns(failedLease.Object)
            .Returns(recoveryLease.Object);
        var verifier = new AcceptingScopeVerifier();
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var store = new D365MemberInviteBindingStore(manager.Object, verifier, deployment, TimeProvider.System);
        var redemption = new InviteRedemption(Guid.NewGuid(), new InviteScope(Guid.NewGuid(), Guid.NewGuid()),
            InvitePurpose.MemberBinding, "U0123456789abcdef0123456789abcdef", Guid.NewGuid())
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "original-member-binding-event"
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.EnsureBindingAsync(redemption, default));

        Assert.Equal(0, verifier.Calls);
        service.Verify(item => item.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        service.Verify(item => item.Execute(It.Is<ExecuteTransactionRequest>(_ => true)), Times.Never);
        service.Verify(item => item.Execute(It.Is<CreateRequest>(_ => true)), Times.Never);
        service.Verify(item => item.Execute(It.Is<UpdateRequest>(_ => true)), Times.Never);
        failedLease.Verify(item => item.MarkFaulted(), Times.Once);
        failedLease.Verify(item => item.Dispose(), Times.Once);
        recoveryLease.Verify(item => item.Dispose(), Times.Once);
        manager.VerifyAll();
    }

    /// <summary>合成發布快照保留唯一鍵及 RowVersion，只省略部署尚未發布的受保護碼欄位。</summary>
    private static RetrieveEntityResponse MissingProtectedCodeMetadata()
    {
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_memberinvite_codehash",
            KeyAttributes = ["new_codehash"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(key, EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = "new_memberinvite" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!
            .SetValue(metadata, "new_memberinviteid");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!
            .SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(metadata,
            new AttributeMetadata[]
            {
                new() { LogicalName = "new_name" }, new() { LogicalName = "new_tenantid" },
                new() { LogicalName = "new_channelid" }, new() { LogicalName = "new_purpose" },
                new() { LogicalName = "new_codehash" }, new() { LogicalName = "new_expireson" },
                new() { LogicalName = "new_contactid" }, new() { LogicalName = "new_revokedon" },
                new() { LogicalName = "new_usedon" }, new() { LogicalName = "new_usedbycontactid" },
                new() { LogicalName = "new_redeemoperationid" }, new() { LogicalName = "new_redeemersubjectdigest" },
                new() { LogicalName = "statecode" }
            });
        return new RetrieveEntityResponse
        {
            Results = new ParameterCollection { ["EntityMetadata"] = metadata }
        };
    }

    /// <summary>只驗證合成固定 scope，不進行資料查詢，也不持有跨操作狀態。</summary>
    private sealed class AcceptingScopeVerifier : IInviteScopeVerifier
    {
        /// <summary>記錄本案例在 Published schema gate 通過後是否進入 scope 核對。</summary>
        internal int Calls { get; private set; }

        /// <summary>合成通道配置有效，資料層仍須完成其他交易前置。</summary>
        public bool IsCurrentScope(IOrganizationService service, InviteScope scope, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return scope.ChurchId != Guid.Empty && scope.ChannelId != Guid.Empty;
        }
    }
}
