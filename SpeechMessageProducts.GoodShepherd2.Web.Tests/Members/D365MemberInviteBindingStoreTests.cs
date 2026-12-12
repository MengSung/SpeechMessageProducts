/*
檔案整體說明
目的與定位：驗證 G1-7 MemberBinding D365 owner 對已發布結構缺項採 fail closed，並固定合成 SDK 的資料存取邊界。
主要功能與流程：以合成 WhoAmI、Published metadata 與短期租約呼叫真實 D365MemberInviteBindingStore。缺少 `new_codeprotected` 時，斷言 owner 在讀列或 ExecuteTransaction 前拒絕，沒有 Create／Update；結構齊備時，合成 SDK 執行帳戶、Contact 與邀請 CAS 更新及稽核 Create，並供 owner 沿原鍵讀回。
使用邊界與維護：測試不連線 D365、LINE 或 SQL。合成 SDK 要求明確投影已發布實體及欄位，並只接受明列的 metadata、Retrieve、RetrieveMultiple 與一筆 ExecuteTransactionRequest，租約由每案 mock 持有並確定 Dispose。成功案例檢查三筆版本條件更新與同交易稽核，故障案例檢查 metadata 拒絕；兩者都不代表新鮮 Published metadata 或 LiveGS2。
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

    /// <summary>結構齊備時，Contact 綁定、邀請耗用與唯一稽核必須和帳戶 Channel guard 同一 CAS 交易。模擬提交後遺失回應時，須淘汰原租約、借新租約驗證相同原鍵且交易只有一次。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnsureBindingAsync_CommitsBindingInviteAndAuditInOneVersionedTransaction(bool loseResponse)
    {
        var organization = VerseSeedImporter.TestOrganizationId;
        var churchId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var inviteId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        const string lineUserId = "U0123456789abcdef0123456789abcdef";
        var now = new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero);
        var currentInvite = new Entity("new_memberinvite", inviteId)
        {
            RowVersion = "1",
            ["statecode"] = new OptionSetValue(0),
            ["new_tenantid"] = new EntityReference("account", churchId),
            ["new_channelid"] = new EntityReference("new_linechannel", channelId),
            ["new_purpose"] = new OptionSetValue(100000001),
            ["new_contactid"] = new EntityReference("contact", contactId),
            ["new_expireson"] = now.AddDays(14).UtcDateTime
        };
        var currentContact = new Entity("contact", contactId)
        {
            RowVersion = "2",
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", churchId)
        };
        var account = new Entity("account", churchId)
        {
            RowVersion = "3",
            ["new_product"] = "GoodShepherd2",
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["new_lifecyclestatus"] = new OptionSetValue(100000002),
            ["new_channelslot"] = new EntityReference("new_channelslot", Guid.NewGuid())
        };
        Entity? savedAudit = null;
        ExecuteTransactionRequest? committedTransaction = null;
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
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
            if (request is RetrieveEntityRequest retrieve)
            {
                // 僅取實體時合成端不得額外供應欄位，避免掩蓋實機取得空投影的問題。
                Assert.Equal(EntityFilters.Entity | EntityFilters.Attributes, retrieve.EntityFilters);
                Assert.False(retrieve.RetrieveAsIfPublished);
                return retrieve.LogicalName switch
                {
                    "new_memberinvite" => Metadata("new_memberinvite", "new_memberinviteid",
                        "new_ak_memberinvite_codehash", ["new_codehash"], InviteFields(), "new_codeprotected"),
                    "new_inviteredeemfailure" => Metadata("new_inviteredeemfailure", "new_inviteredeemfailureid",
                        "new_ak_inviteredeemfailure", ["new_channelid", "new_subjectdigest"], FailureFields(),
                        "new_recentattempts"),
                    "contact" => Metadata("contact", "contactid", "new_ak_gs2linebinding",
                        ["new_gs2linebindingkey"], ["new_gs2linebindingkey", "new_lineid"], null),
                    _ => throw new InvalidOperationException("Unexpected synthetic metadata request.")
                };
            }
            if (request is ExecuteTransactionRequest transaction)
            {
                committedTransaction = transaction;
                foreach (var mutation in transaction.Requests)
                {
                    switch (mutation)
                    {
                        case UpdateRequest update when update.Target.LogicalName == "account":
                            Apply(account, update.Target);
                            account.RowVersion = "4";
                            break;
                        case UpdateRequest update when update.Target.LogicalName == "contact":
                            Apply(currentContact, update.Target);
                            currentContact.RowVersion = "5";
                            break;
                        case UpdateRequest update when update.Target.LogicalName == "new_memberinvite":
                            Apply(currentInvite, update.Target);
                            currentInvite.RowVersion = "6";
                            break;
                        case CreateRequest create when create.Target.LogicalName == "new_auditentry":
                            savedAudit = Clone(create.Target);
                            savedAudit.Id = Guid.NewGuid();
                            break;
                        default:
                            throw new InvalidOperationException("Unexpected request inside synthetic transaction.");
                    }
                }
                if (loseResponse)
                    throw new TimeoutException("合成交易已提交但傳輸逾時。");
                return new ExecuteTransactionResponse();
            }
            throw new InvalidOperationException("Unexpected synthetic SDK request.");
        });
        service.Setup(item => item.Retrieve("new_memberinvite", inviteId, It.IsAny<ColumnSet>()))
            .Returns(() => Clone(currentInvite));
        service.Setup(item => item.Retrieve("contact", contactId, It.IsAny<ColumnSet>()))
            .Returns(() => Clone(currentContact));
        service.Setup(item => item.Retrieve("account", churchId, It.IsAny<ColumnSet>()))
            .Returns(() => Clone(account));
        service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            var expression = Assert.IsType<QueryExpression>(query);
            if (expression.EntityName == "new_auditentry" && savedAudit is not null)
                return new EntityCollection([Clone(savedAudit)]);
            if (expression.EntityName is "contact" or "new_auditentry" or "new_inviteredeemfailure")
                return new EntityCollection();
            throw new InvalidOperationException("Unexpected synthetic SDK query.");
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(item => item.Service).Returns(service.Object);
        lease.Setup(item => item.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var first = new Mock<IClientLease>(MockBehavior.Strict);
        first.SetupGet(item => item.Service).Returns(service.Object);
        first.Setup(item => item.MarkFaulted());
        first.Setup(item => item.Dispose());
        manager.SetupSequence(item => item.Acquire(It.IsAny<CancellationToken>()))
            .Returns(first.Object).Returns(lease.Object);
        var verifier = new AcceptingScopeVerifier();
        var store = new D365MemberInviteBindingStore(manager.Object, verifier,
            new SchedulingOptions("GoodShepherd2", organization,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new FixedTimeProvider(now));
        var scope = new InviteScope(churchId, channelId);
        var redemption = new InviteRedemption(inviteId, scope, InvitePurpose.MemberBinding, lineUserId, contactId)
        {
            OperationId = operationId,
            SourceWebhookEventId = "original-member-binding-event"
        };

        var result = await store.EnsureBindingAsync(redemption, default);

        Assert.Equal(contactId, result);
        Assert.NotNull(committedTransaction);
        Assert.Equal(4, committedTransaction!.Requests.Count);
        Assert.All(committedTransaction.Requests.OfType<UpdateRequest>(), update =>
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior));
        Assert.Collection(committedTransaction.Requests.OfType<UpdateRequest>(),
            update => Assert.Equal("account", update.Target.LogicalName),
            update => Assert.Equal("contact", update.Target.LogicalName),
            update => Assert.Equal("new_memberinvite", update.Target.LogicalName));
        Assert.Equal(D365AdminBindingStore.CreateBindingKey(churchId, lineUserId),
            currentContact.GetAttributeValue<string>("new_gs2linebindingkey"));
        Assert.Equal(operationId.ToString("D"), currentInvite.GetAttributeValue<string>("new_redeemoperationid"));
        Assert.Equal(new EntityReference("contact", contactId),
            currentInvite.GetAttributeValue<EntityReference>("new_usedbycontactid"));
        Assert.NotNull(savedAudit);
        Assert.Equal(operationId.ToString("D"), savedAudit!.GetAttributeValue<string>("new_eventid"));
        Assert.Equal(3, verifier.Calls);
        first.Verify(item => item.MarkFaulted(), loseResponse ? Times.Once() : Times.Never());
        first.Verify(item => item.Dispose(), Times.Once);
        lease.Verify(item => item.Dispose(), loseResponse ? Times.Once() : Times.Never());
        service.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        manager.VerifyAll();
    }

    /// <summary>合成 SDK 測試時鐘，不建立 timer 或跨測試共享狀態。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        /// <summary>回傳測試固定的 UTC 即時值。</summary>
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>只套用 ExecuteTransaction 中的欄位差異，模擬 Dataverse 已提交的列版本遞增。</summary>
    private static void Apply(Entity target, Entity changes)
    {
        Assert.Equal(target.Id, changes.Id);
        foreach (var attribute in changes.Attributes)
            target[attribute.Key] = attribute.Value;
    }

    /// <summary>建立合成 SDK 讀回副本，避免測試端直接共用被更新的 AttributeCollection。</summary>
    private static Entity Clone(Entity source)
    {
        var clone = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var attribute in source.Attributes)
            clone[attribute.Key] = attribute.Value;
        return clone;
    }

    /// <summary>只建立被測 gate 需要的 Active key、欄型與 RowVersion metadata。</summary>
    private static RetrieveEntityResponse Metadata(string logicalName, string primaryId, string keyName,
        string[] keyAttributes, string[] fields, string? memoField)
    {
        var key = new EntityKeyMetadata { LogicalName = keyName, KeyAttributes = keyAttributes };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(key, EntityKeyIndexStatus.Active);
        var attributes = fields.Select(field => field == memoField
            ? (AttributeMetadata)new MemoAttributeMetadata { LogicalName = field, MaxLength = 4000 }
            : field is "new_gs2linebindingkey" or "new_lineid"
                ? new StringAttributeMetadata { LogicalName = field, MaxLength = 64 }
                : new AttributeMetadata { LogicalName = field }).ToArray();
        var metadata = new EntityMetadata { LogicalName = logicalName };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(metadata, primaryId);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(metadata, attributes);
        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
    }

    /// <summary>列出邀請 gate 實際讀取的欄位，不包含與本用途無關的擴充資料。</summary>
    private static string[] InviteFields() =>
    [
        "new_name", "new_tenantid", "new_channelid", "new_purpose", "new_codehash", "new_codeprotected",
        "new_expireson", "new_contactid", "new_revokedon", "new_usedon", "new_usedbycontactid",
        "new_redeemoperationid", "new_redeemersubjectdigest", "statecode"
    ];

    /// <summary>列出失敗窗口 gate 實際讀取的欄位。</summary>
    private static string[] FailureFields() =>
    [
        "new_name", "new_channelid", "new_subjectdigest", "new_recentattempts", "new_failedattempts",
        "new_lockoutuntil", "new_lastattempton"
    ];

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
