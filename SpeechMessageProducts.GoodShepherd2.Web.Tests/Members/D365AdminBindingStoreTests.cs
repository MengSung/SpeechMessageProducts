/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-5 Dataverse 綁定資料端的範圍、F3 配發 CAS、原事件冪等與資源清理。
 * 主要流程：使用獨立 D365AdminBindingStore 與嚴格 SDK manager 替身，驗證錯誤主體與預先取消在取 lease 前停止，
 * 並以完整轉接流程檢查 F3 帳戶同值 RowVersion 更新是邀請兌換交易首項，版本競爭時整筆交易回滾；
 * 另模擬交易已提交但回覆遺失，確認資料端只按原事件讀回完整綁定，重送不會再提交交易。
 * 使用邊界與不變條件：測試只用合成 GUID、固定測試組織、合成 versionnumber／RowVersion 與空白秘密設定，
 * 不建置外部連線、不使用 F12 事件、不連 D365、不建立或修改資料列；測試只驗 SDK request 形狀，不冒充實機競爭結果。
 * 故障注入與決定性斷言：嚴格替身只回傳具名測試資料，覆蓋 F3 同一 account 列版本衝突，以及五項交易已提交後的回覆遺失；
 * 驗交易首項以原 RowVersion／slot lookup 執行 IfRowVersionMatches，競爭時零部分提交，未知結果依相同邀請與 OperationId 讀回且不重寫。
 * 資源生命週期：預先取消與錯誤主體斷言 Acquire 為零；成功查詢租約均需 Dispose，交易故障租約另需 MarkFaulted。
 */
using Moq;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>保護錯誤主體及取消不會建立 D365 lease 的 G1-5 生命週期契約。</summary>
public sealed class D365AdminBindingStoreTests
{
    private static readonly Guid TestOrganization = D365TenantApplicationAccountLookup.TestOrganizationId;
    private static readonly Guid Church = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Channel = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    /// <summary>錯誤 LINE 主體必須在 F3 查詢及 SDK lease 前拒絕，不能依輸入值連接或讀取任何教會資料。</summary>
    [Fact]
    public async Task EnsureBinding_InvalidSubject_ReturnsNullWithoutAcquiringLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var store = CreateStore(manager.Object);
        var redemption = new AdminInviteRedemption(Guid.NewGuid(), Church, Channel, "U-not-a-canonical-id");

        var result = await store.EnsureBindingAsync(redemption, CancellationToken.None);

        Assert.Null(result);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>呼叫端取消必須在排程權威查詢與 SDK lease 之前傳遞，不能留下等待中的資源。</summary>
    [Fact]
    public async Task EnsureBinding_PreCanceledRequest_ThrowsWithoutAcquiringLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var store = CreateStore(manager.Object);
        var redemption = new AdminInviteRedemption(Guid.NewGuid(), Church, Channel,
            "U0123456789abcdef0123456789abcdef");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.EnsureBindingAsync(redemption, cancellation.Token));

        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>F3 帳戶 RowVersion 必須作為交易首項 CAS，且只重寫當次讀回的原名額 Lookup。</summary>
    [Fact]
    public void CurrentChannelGuard_UsesAccountVersionAndPreservesOriginalSlot()
    {
        var slot = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
        var account = new Entity("account", Church)
        {
            RowVersion = "41",
            ["new_channelslot"] = new EntityReference("new_channelslot", slot)
        };

        var guard = D365AdminBindingStore.CreateCurrentChannelGuard(account, Church);

        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, guard.ConcurrencyBehavior);
        Assert.Equal(Church, guard.Target.Id);
        Assert.Equal("41", guard.Target.RowVersion);
        Assert.Equal(slot, guard.Target.GetAttributeValue<EntityReference>("new_channelslot")?.Id);
        Assert.Equal("new_channelslot", guard.Target.GetAttributeValue<EntityReference>("new_channelslot")?.LogicalName);
    }

    /// <summary>只有正式正 RowVersion 可形成 F3 同交易守門，缺失／無效版本或錯教會都不得寫入。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("not-a-version")]
    public void CurrentChannelGuard_RejectsMissingOrInvalidVersion(string? version)
    {
        var account = new Entity("account", Church)
        {
            ["new_channelslot"] = new EntityReference("new_channelslot", Channel)
        };
        if (version is not null) account.RowVersion = version;

        Assert.Throws<InvalidOperationException>(() =>
            D365AdminBindingStore.CreateCurrentChannelGuard(account, Church));
        Assert.Throws<InvalidOperationException>(() =>
            D365AdminBindingStore.CreateCurrentChannelGuard(account, Guid.NewGuid()));
    }

    /// <summary>若 SDK 只投影 versionnumber，仍以正規不變文化形成同一 RowVersion 比對值。</summary>
    [Fact]
    public void CurrentChannelGuard_UsesNumericVersionProjectionWhenRowVersionPropertyIsEmpty()
    {
        var account = new Entity("account", Church)
        {
            ["versionnumber"] = 73L,
            ["new_channelslot"] = new EntityReference("new_channelslot", Channel)
        };

        var guard = D365AdminBindingStore.CreateCurrentChannelGuard(account, Church);

        Assert.Equal("73", guard.Target.RowVersion);
    }

    /// <summary>F3 改派先更新同一 account 後，RowVersion CAS 必須拒絕兌換交易的全部 Contact／邀請／角色／稽核寫入。</summary>
    [Fact]
    public async Task EnsureBinding_F3ReassignmentVersionConflict_RollsBackEntireRedemptionTransaction()
    {
        var scenario = new TransactionConflictScenario();

        var result = await scenario.Store.EnsureBindingAsync(new AdminInviteRedemption(
            scenario.Invite.Id, Church, Channel, "U0123456789abcdef0123456789abcdef")
        {
            OperationId = scenario.OperationId,
            SourceWebhookEventId = "admin-binding-f3-race-event"
        }, CancellationToken.None);

        Assert.Null(result);
        Assert.True(scenario.AttemptedTransaction is not null,
            $"No transaction was reached. Observed queries: {string.Join(",", scenario.ObservedQueries)}");
        Assert.Equal(5, scenario.AttemptedTransaction.Requests.Count);
        var channelGuard = Assert.IsType<UpdateRequest>(scenario.AttemptedTransaction.Requests[0]);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, channelGuard.ConcurrencyBehavior);
        Assert.Equal(Church, channelGuard.Target.Id);
        Assert.Equal("41", channelGuard.Target.RowVersion);
        Assert.Equal(scenario.SlotId,
            channelGuard.Target.GetAttributeValue<EntityReference>("new_channelslot")?.Id);
        Assert.IsType<CreateRequest>(scenario.AttemptedTransaction.Requests[1]);
        var inviteMutation = Assert.IsType<UpdateRequest>(scenario.AttemptedTransaction.Requests[2]);
        Assert.Equal(scenario.OperationId.ToString("D"),
            inviteMutation.Target.GetAttributeValue<string>("new_redeemoperationid"));
        Assert.Equal(64, inviteMutation.Target.GetAttributeValue<string>("new_redeemersubjectdigest")?.Length);
        Assert.IsType<CreateRequest>(scenario.AttemptedTransaction.Requests[3]);
        Assert.IsType<CreateRequest>(scenario.AttemptedTransaction.Requests[4]);
        Assert.Equal(1, scenario.F3ReassignmentCount);
        Assert.Equal(42L, scenario.Account.GetAttributeValue<long>("versionnumber"));
        Assert.NotEqual(scenario.SlotId,
            scenario.Account.GetAttributeValue<EntityReference>("new_channelslot")?.Id);
        Assert.Equal(0, scenario.CommittedMutationCount);
        Assert.Equal(1, scenario.VersionConflictCount);
        Assert.Equal(3, scenario.ReleasedLeaseCount);
        Assert.Equal(1, scenario.FaultedLeaseCount);
    }

    /// <summary>五項原子交易成功後必須讀回同一原邀請、Contact、管理員角色與 audit。</summary>
    [Fact]
    public async Task EnsureBinding_CommittedTransaction_ReadsBackCompleteBinding()
    {
        var scenario = new TransactionConflictScenario(commitTransaction: true);
        var redemption = new AdminInviteRedemption(
            scenario.Invite.Id, Church, Channel, "U0123456789abcdef0123456789abcdef")
        {
            OperationId = scenario.OperationId,
            SourceWebhookEventId = "admin-binding-committed-event"
        };

        var receipt = await scenario.Store.EnsureBindingAsync(redemption, CancellationToken.None);

        Assert.NotNull(receipt);
        Assert.Equal(redemption, receipt.Redemption);
        Assert.Equal(scenario.Contact?.Id, receipt.ContactId);
        Assert.Equal(MenuRole.TrialStaffAdministration, receipt.MenuRole);
        Assert.Equal(5, scenario.CommittedMutationCount);
        Assert.Equal(1, scenario.TransactionExecutionCount);
        Assert.Equal(0, scenario.FaultedLeaseCount);
        Assert.Equal(3, scenario.ReleasedLeaseCount);
    }

    /// <summary>已有失敗窗口時，CAS 清除必須和邀請耗用、Contact、角色及稽核同交易提交。</summary>
    [Fact]
    public async Task EnsureBinding_ExistingFailureWindowResetsInsideCompleteTransaction()
    {
        var scenario = new TransactionConflictScenario(commitTransaction: true, seedFailureWindow: true);
        var redemption = new AdminInviteRedemption(
            scenario.Invite.Id, Church, Channel, "U0123456789abcdef0123456789abcdef")
        {
            OperationId = scenario.OperationId,
            SourceWebhookEventId = "admin-binding-failure-reset-event"
        };

        var receipt = await scenario.Store.EnsureBindingAsync(redemption, CancellationToken.None);

        Assert.NotNull(receipt);
        Assert.Equal(6, scenario.AttemptedTransaction!.Requests.Count);
        Assert.IsType<UpdateRequest>(scenario.AttemptedTransaction.Requests[2]);
        Assert.IsType<CreateRequest>(scenario.AttemptedTransaction.Requests[3]);
        Assert.IsType<CreateRequest>(scenario.AttemptedTransaction.Requests[4]);
        var failureReset = Assert.IsType<UpdateRequest>(scenario.AttemptedTransaction.Requests[5]);
        Assert.Equal("new_inviteredeemfailure", failureReset.Target.LogicalName);
        Assert.Equal("17", failureReset.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, failureReset.ConcurrencyBehavior);
        Assert.Equal("[]", failureReset.Target.GetAttributeValue<string>("new_recentattempts"));
        Assert.Equal(0, failureReset.Target.GetAttributeValue<int>("new_failedattempts"));
        Assert.Equal("[]", scenario.FailureWindow!.GetAttributeValue<string>("new_recentattempts"));
        Assert.Equal(0, scenario.FailureWindow.GetAttributeValue<int>("new_failedattempts"));
        Assert.Equal(6, scenario.CommittedMutationCount);
        Assert.Equal(1, scenario.TransactionExecutionCount);
    }

    /// <summary>已發布 metadata 缺少失敗窗口時，管理員綁定在任何交易寫入前拒絕並保留原邀請。</summary>
    [Fact]
    public async Task EnsureBinding_MissingPublishedFailureSchema_FailsBeforeWrite()
    {
        var scenario = new TransactionConflictScenario(failureSchemaAvailable: false);
        var redemption = new AdminInviteRedemption(
            scenario.Invite.Id, Church, Channel, "U0123456789abcdef0123456789abcdef")
        {
            OperationId = scenario.OperationId,
            SourceWebhookEventId = "admin-binding-missing-failure-schema-event"
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Store.EnsureBindingAsync(redemption, CancellationToken.None));

        Assert.Null(scenario.AttemptedTransaction);
        Assert.Equal(0, scenario.CommittedMutationCount);
        Assert.False(scenario.Invite.Attributes.ContainsKey("new_usedon"));
        Assert.False(scenario.Invite.Attributes.ContainsKey("new_usedbycontactid"));
        Assert.False(scenario.Invite.Attributes.ContainsKey("new_redeemoperationid"));
        Assert.Equal(1, scenario.FaultedLeaseCount);
        Assert.Equal(3, scenario.ReleasedLeaseCount);
    }

    /// <summary>五項原子交易已提交但 acknowledgement 遺失時只按原事件讀回，原事件重送不會再次提交。</summary>
    [Fact]
    public async Task EnsureBinding_LostTransactionResponse_ReadsBackOriginalAndReplayDoesNotWriteAgain()
    {
        var scenario = new TransactionConflictScenario(commitTransaction: true, commitThenLoseResponse: true);
        var redemption = new AdminInviteRedemption(
            scenario.Invite.Id, Church, Channel, "U0123456789abcdef0123456789abcdef")
        {
            OperationId = scenario.OperationId,
            SourceWebhookEventId = "admin-binding-lost-response-event"
        };

        var recovered = await scenario.Store.EnsureBindingAsync(redemption, CancellationToken.None);

        Assert.NotNull(recovered);
        Assert.Equal(redemption, recovered.Redemption);
        Assert.Equal(scenario.Contact?.Id, recovered.ContactId);
        Assert.Equal(MenuRole.TrialStaffAdministration, recovered.MenuRole);
        Assert.Equal(5, scenario.CommittedMutationCount);
        Assert.Equal(1, scenario.TransactionExecutionCount);
        Assert.Equal(1, scenario.LostResponseCount);
        Assert.Equal(scenario.OperationId.ToString("D"),
            scenario.Invite.GetAttributeValue<string>("new_redeemoperationid"));
        Assert.Equal(recovered.ContactId,
            scenario.Invite.GetAttributeValue<EntityReference>("new_usedbycontactid")?.Id);
        Assert.NotNull(scenario.RoleAssignment);
        Assert.NotNull(scenario.Audit);

        var replayed = await scenario.Store.EnsureBindingAsync(redemption, CancellationToken.None);

        Assert.Equal(recovered, replayed);
        Assert.Equal(1, scenario.TransactionExecutionCount);
        Assert.Equal(5, scenario.CommittedMutationCount);
        Assert.Equal(1, scenario.FaultedLeaseCount);
        Assert.Equal(6, scenario.ReleasedLeaseCount);
    }

    /// <summary>每個案例各自擁有固定測試部署快照，取消案例不會初始化或開啟 SQL／D365 client。</summary>
    private static D365AdminBindingStore CreateStore(IDataverseConnectionManager manager)
    {
        var deployment = new SchedulingOptions("GoodShepherd2", TestOrganization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var liff = new LiffOptions("synthetic-liff", "2012805991", "");
        var channels = new MenuJobChannelAuthority(manager, deployment, liff);
        return new D365AdminBindingStore(manager, channels, deployment, TimeProvider.System);
    }

    /// <summary>用三次獨立借用模擬兩次 F3 重驗及一次兌換，交易在首筆 account CAS 遇到版本衝突。</summary>
    private sealed class TransactionConflictScenario
    {
        private readonly bool commitTransaction;
        private readonly bool commitThenLoseResponse;
        private readonly bool seedFailureWindow;
        private readonly bool failureSchemaAvailable;
        internal readonly Guid SlotId = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
        internal readonly Guid OperationId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        internal readonly Entity Invite;
        internal readonly Entity Account;
        internal readonly Entity Role;
        internal Entity? FailureWindow { get; private set; }
        internal Entity? Contact { get; private set; }
        internal Entity? RoleAssignment { get; private set; }
        internal Entity? Audit { get; private set; }
        internal ExecuteTransactionRequest? AttemptedTransaction { get; private set; }
        internal int CommittedMutationCount { get; private set; }
        internal int TransactionExecutionCount { get; private set; }
        internal int LostResponseCount { get; private set; }
        internal int F3ReassignmentCount { get; private set; }
        internal int VersionConflictCount { get; private set; }
        internal int ReleasedLeaseCount { get; private set; }
        internal int FaultedLeaseCount { get; private set; }
        internal List<string> ObservedQueries { get; } = [];
        internal D365AdminBindingStore Store { get; }

        /// <summary>只建立本測試擁有的 Entity 與 strict mock，不啟動網路、SDK client 或持久化資源。</summary>
        internal TransactionConflictScenario(bool commitTransaction = false, bool commitThenLoseResponse = false,
            bool seedFailureWindow = false, bool failureSchemaAvailable = true)
        {
            this.commitTransaction = commitTransaction;
            this.commitThenLoseResponse = commitThenLoseResponse;
            this.seedFailureWindow = seedFailureWindow;
            this.failureSchemaAvailable = failureSchemaAvailable;
            var roleId = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");
            Invite = new Entity("new_memberinvite", Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff"))
            {
                RowVersion = "8",
                ["statecode"] = new OptionSetValue(0),
                ["new_tenantid"] = new EntityReference("account", Church),
                ["new_channelid"] = new EntityReference("new_linechannel", Channel),
                ["new_purpose"] = new OptionSetValue(100000000),
                ["new_expireson"] = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };
            Account = new Entity("account", Church)
            {
                RowVersion = "41",
                ["versionnumber"] = 41L,
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["new_lifecyclestatus"] = new OptionSetValue(100000002),
                ["statecode"] = new OptionSetValue(0),
                ["new_channelslot"] = new EntityReference("new_channelslot", SlotId)
            };
            Role = new Entity("new_role", roleId)
            {
                ["new_tenantid"] = new EntityReference("account", Church),
                ["new_code"] = "admin",
                ["new_isadmin"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            };
            if (seedFailureWindow)
            {
                const string lineUserId = "U0123456789abcdef0123456789abcdef";
                var subjectDigest = D365InviteCodeHash.HashSubject(lineUserId);
                FailureWindow = new Entity("new_inviteredeemfailure",
                    SpeechMessageProducts.GoodShepherd.Core.Rules.DeterministicGuid.Create(
                        "Gs2.Invite.Failure.v1", Channel, subjectDigest))
                {
                    RowVersion = "17",
                    ["statecode"] = new OptionSetValue(0),
                    ["new_channelid"] = new EntityReference("new_linechannel", Channel),
                    ["new_subjectdigest"] = subjectDigest,
                    ["new_recentattempts"] = "[{\"OperationId\":\"aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa\",\"AtUtc\":\"2026-12-09T00:59:00+00:00\"}]",
                    ["new_failedattempts"] = 1,
                    ["new_lockoutuntil"] = null,
                    ["new_lastattempton"] = new DateTime(2026, 12, 9, 0, 59, 0, DateTimeKind.Utc)
                };
            }
            var service = new Mock<IOrganizationService>(MockBehavior.Strict);
            service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
            {
                if (request is RetrieveEntityRequest { LogicalName: "new_inviteredeemfailure" })
                    return failureSchemaAvailable ? FailureMetadataResponse()
                        : throw new InvalidOperationException("Synthetic Published metadata is missing the failure table.");

                if (request is WhoAmIRequest)
                    return new WhoAmIResponse
                    {
                        Results =
                        {
                            ["OrganizationId"] = TestOrganization,
                            ["UserId"] = Guid.Parse("22222222-2222-4222-8222-222222222222"),
                            ["BusinessUnitId"] = Guid.Parse("33333333-3333-4333-8333-333333333333")
                        }
                    };

                if (request is ExecuteTransactionRequest transaction)
                {
                    AttemptedTransaction = transaction;
                    TransactionExecutionCount++;
                    if (commitTransaction)
                    {
                        ApplyCommittedTransaction(transaction);
                        if (commitThenLoseResponse && LostResponseCount == 0)
                        {
                            LostResponseCount++;
                            throw new IOException("The synthetic transaction response was lost after commit.");
                        }
                        return new ExecuteTransactionResponse();
                    }

                    Account["new_channelslot"] = new EntityReference("new_channelslot",
                        Guid.Parse("abababab-abab-4bab-8bab-abababababab"));
                    Account["versionnumber"] = 42L;
                    Account.RowVersion = "42";
                    F3ReassignmentCount++;
                    VersionConflictCount++;
                    throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
                    {
                        FaultedRequestIndex = 0,
                        ErrorCode = unchecked((int)0x80060882)
                    });
                }

                throw new InvalidOperationException("Unexpected synthetic organization request.");
            });
            service.Setup(value => value.Retrieve("new_memberinvite", Invite.Id, It.IsAny<ColumnSet>()))
                .Returns(Invite);
            service.Setup(value => value.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(Account);
            service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
            {
                var query = Assert.IsType<QueryExpression>(request);
                ObservedQueries.Add(query.EntityName);
                if (query.EntityName == "account") return new EntityCollection([CurrentChannelAccount(SlotId)]);
                if (query.EntityName == "new_role") return new EntityCollection([Role]);
                if (query.EntityName == "contact") return FindMatching(query, Contact);
                if (query.EntityName == "new_roleassignment") return FindMatching(query, RoleAssignment);
                if (query.EntityName == "new_auditentry") return FindMatching(query, Audit);
                if (query.EntityName == "new_inviteredeemfailure") return FindMatching(query, FailureWindow);
                throw new InvalidOperationException("Unexpected synthetic query table.");
            });

            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(service.Object);
            lease.Setup(value => value.Dispose()).Callback(() => ReleasedLeaseCount++);
            lease.Setup(value => value.MarkFaulted()).Callback(() => FaultedLeaseCount++);
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
            var deployment = new SchedulingOptions("GoodShepherd2", TestOrganization,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
            var liff = new LiffOptions("2012805991", "2012805991", "");
            var channels = new MenuJobChannelAuthority(manager.Object, deployment, liff);
            var clock = new Mock<TimeProvider>(MockBehavior.Strict);
            clock.Setup(value => value.GetUtcNow()).Returns(new DateTimeOffset(2026, 12, 9, 1, 0, 0, TimeSpan.Zero));
            Store = new D365AdminBindingStore(manager.Object, channels, deployment, clock.Object);
        }

        /// <summary>合成已發布失敗表的唯一鍵、必要欄位與 RowVersion 能力，絕不代表現場 metadata。</summary>
        private static RetrieveEntityResponse FailureMetadataResponse()
        {
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_inviteredeemfailure",
                KeyAttributes = ["new_channelid", "new_subjectdigest"]
            };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                .SetValue(key, EntityKeyIndexStatus.Active);
            var metadata = new EntityMetadata { LogicalName = "new_inviteredeemfailure" };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!
                .SetValue(metadata, "new_inviteredeemfailureid");
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!
                .SetValue(metadata, true);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(metadata,
                new AttributeMetadata[]
                {
                    new() { LogicalName = "new_name" }, new() { LogicalName = "new_channelid" },
                    new() { LogicalName = "new_subjectdigest" }, new() { LogicalName = "new_failedattempts" },
                    new() { LogicalName = "new_lockoutuntil" }, new() { LogicalName = "new_lastattempton" },
                    new() { LogicalName = "statecode" },
                    new MemoAttributeMetadata { LogicalName = "new_recentattempts", MaxLength = 4000 }
                });
            return new RetrieveEntityResponse
            {
                Results = new ParameterCollection { ["EntityMetadata"] = metadata }
            };
        }

        /// <summary>只套用測試交易列後再故意遺失回覆，讓產品恢復路徑必須以權威讀回證明提交。</summary>
        private void ApplyCommittedTransaction(ExecuteTransactionRequest transaction)
        {
            Assert.Equal(seedFailureWindow ? 6 : 5, transaction.Requests.Count);
            foreach (var request in transaction.Requests)
            {
                switch (request)
                {
                    case UpdateRequest { Target.LogicalName: "account" } guard:
                        Assert.Equal("41", guard.Target.RowVersion);
                        Assert.Equal(SlotId, guard.Target.GetAttributeValue<EntityReference>("new_channelslot")?.Id);
                        Account["versionnumber"] = 42L;
                        Account.RowVersion = "42";
                        break;
                    case CreateRequest { Target.LogicalName: "contact" } createContact:
                        Contact = createContact.Target;
                        Contact["statecode"] = new OptionSetValue(0);
                        Contact["versionnumber"] = 1L;
                        Contact.RowVersion = "1";
                        break;
                    case UpdateRequest { Target.LogicalName: "new_memberinvite" } consumeInvite:
                        foreach (var attribute in consumeInvite.Target.Attributes)
                            Invite[attribute.Key] = attribute.Value;
                        Invite["versionnumber"] = 9L;
                        Invite.RowVersion = "9";
                        break;
                    case UpdateRequest { Target.LogicalName: "new_inviteredeemfailure" } resetFailure:
                        Assert.Equal("17", resetFailure.Target.RowVersion);
                        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, resetFailure.ConcurrencyBehavior);
                        foreach (var attribute in resetFailure.Target.Attributes)
                            FailureWindow![attribute.Key] = attribute.Value;
                        FailureWindow!.RowVersion = "18";
                        break;
                    case CreateRequest { Target.LogicalName: "new_roleassignment" } assignment:
                        RoleAssignment = WithAssignedId(assignment.Target);
                        RoleAssignment["statecode"] = new OptionSetValue(0);
                        break;
                    case CreateRequest { Target.LogicalName: "new_auditentry" } audit:
                        Audit = WithAssignedId(audit.Target);
                        break;
                    default:
                        throw new InvalidOperationException("Unexpected request in the synthetic binding transaction.");
                }
                CommittedMutationCount++;
            }
        }

        /// <summary>將已成功建立的 request 候選映射為具固定主鍵的唯讀合成列。</summary>
        private static Entity WithAssignedId(Entity candidate)
        {
            if (candidate.Id == Guid.Empty) candidate.Id = Guid.NewGuid();
            return candidate;
        }

        /// <summary>按 QueryExpression 的所有條件回傳零或一筆合成資料，重複候選不會被覆蓋。</summary>
        private static EntityCollection FindMatching(QueryExpression query, Entity? candidate)
        {
            if (candidate is null || !query.Criteria.Conditions.All(condition =>
                candidate.Attributes.TryGetValue(condition.AttributeName, out var actual) &&
                MatchesValue(actual, condition.Values.Single())))
                return new EntityCollection();
            return new EntityCollection([candidate]);
        }

        /// <summary>模擬 SDK 對 Lookup GUID／EntityReference 及純值條件的相符結果。</summary>
        private static bool MatchesValue(object actual, object expected) => (actual, expected) switch
        {
            (EntityReference reference, Guid id) => reference.Id == id,
            (EntityReference actualReference, EntityReference expectedReference) =>
                actualReference.Id == expectedReference.Id && actualReference.LogicalName == expectedReference.LogicalName,
            _ => Equals(actual, expected)
        };

    }

    /// <summary>合成 F3 唯讀聯結結果，用正式 account、slot、channel 主鍵及公開測試 Channel 值。</summary>
    private static Entity CurrentChannelAccount(Guid slotId) => new("account", Church)
    {
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(100000001),
        ["statecode"] = new OptionSetValue(0),
        ["new_channelslot"] = new EntityReference("new_channelslot", slotId),
        ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slotId),
        ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", Church)),
        ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
        ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
        ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", Channel)),
        ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", Channel),
        ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "2012805991"),
        ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
        ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
        ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0)),
        ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus",
            new OptionSetValue((int)DirectoryChannelStatus.Operating))
    };

}
