/*
檔案整體說明
目的與定位：CX-024 管理員邀請耗用的同案 CAS 與重送離線測試。
主要功能與流程：用嚴格合成 SDK 讀正式邀請，驗專用管理員用途、原教會、Channel、
正式列版本及原事件與主體。依已耗用或首次各條件注入破損或衝突來源。
使用邊界與維護：合成 SDK 和列只活一次案例。沒有 D365、LINE 或真實秘密，也不做任何寫入。
測試只驗耗用交易候選，以及回覆遺失時同一邀請讀回，不把部分回執視為四項交易成功。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>逐案核對原邀請、同範圍、CAS 及已耗用的完整回執。</summary>
public sealed class D365AdminInviteConsumptionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 5, 5, 0, TimeSpan.Zero);
    private static readonly string Digest = new('a', 64);

    /// <summary>只準備原列 CAS，或在回覆遺失後返回原耗用日期。錯範圍、列版次、身分或部分資料不得再寫。</summary>
    [Theory]
    [InlineData("first")]
    [InlineData("replay")]
    [InlineData("replay-after-expiry")]
    [InlineData("other-operation")]
    [InlineData("other-contact")]
    [InlineData("other-subject")]
    [InlineData("other-church")]
    [InlineData("other-channel")]
    [InlineData("missing-channel")]
    [InlineData("other-purpose")]
    [InlineData("missing-utc")]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("changed-version")]
    [InlineData("partial")]
    [InlineData("unexpected-target")]
    public void Prepare_UsesOriginalInviteAndOnlyOneConsumption(string scenario)
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var origin = new InviteOrigin(scope, Guid.NewGuid(), "26");
        var operation = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var row = new Entity("new_memberinvite", origin.InviteId)
        {
            RowVersion = scenario == "changed-version" ? "27" : "26",
            ["statecode"] = new OptionSetValue(0),
            ["new_tenantid"] = new EntityReference("account", scenario == "other-church" ? Guid.NewGuid() : scope.ChurchId),
            ["new_channelid"] = new EntityReference("new_linechannel", scenario == "other-channel" ? Guid.NewGuid() : scope.ChannelId),
            ["new_purpose"] = new OptionSetValue(scenario == "other-purpose" ? 100000001 : 100000000),
            ["new_expireson"] = (scenario is "expired" or "replay-after-expiry" ? Now.AddSeconds(-1) : Now.AddDays(1)).UtcDateTime
        };
        if (scenario == "missing-channel") row.Attributes.Remove("new_channelid");
        if (scenario == "revoked") row["new_revokedon"] = Now.AddSeconds(-1).UtcDateTime;
        if (scenario == "partial") row["new_redeemoperationid"] = operation.ToString("D");
        if (scenario == "unexpected-target") row["new_contactid"] = new EntityReference("contact", Guid.NewGuid());
        if (scenario is "replay" or "replay-after-expiry" or "other-operation" or "other-contact" or "other-subject" or "missing-utc")
        {
            var old = Now.AddMinutes(-1).UtcDateTime;
            row["new_usedon"] = scenario == "missing-utc" ? DateTime.SpecifyKind(old, DateTimeKind.Unspecified) : old;
            row["new_usedbycontactid"] = new EntityReference("contact", scenario == "other-contact" ? Guid.NewGuid() : contact);
            row["new_redeemoperationid"] = (scenario == "other-operation" ? Guid.NewGuid() : operation).ToString("D");
            row["new_redeemersubjectdigest"] = scenario == "other-subject" ? new string('b', 64) : Digest;
        }
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Retrieve("new_memberinvite", origin.InviteId, It.IsAny<ColumnSet>())).Returns(row);

        var plan = D365AdminInviteConsumption.Prepare(sdk.Object, origin, scope, operation, contact, Digest, Now, default);

        if (scenario == "first")
        {
            Assert.NotNull(plan);
            var update = Assert.IsType<UpdateRequest>(plan.Mutation);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(origin.InviteId, update.Target.Id);
            Assert.Equal("26", update.Target.RowVersion);
            Assert.Equal(4, update.Target.Attributes.Count);
            Assert.Equal(operation.ToString("D"), update.Target.GetAttributeValue<string>("new_redeemoperationid"));
            Assert.Equal(Digest, update.Target.GetAttributeValue<string>("new_redeemersubjectdigest"));
            Assert.Equal(new EntityReference("contact", contact), update.Target.GetAttributeValue<EntityReference>("new_usedbycontactid"));
            Assert.Equal(Now.UtcDateTime, update.Target.GetAttributeValue<DateTime>("new_usedon"));
        }
        else if (scenario is "replay" or "replay-after-expiry")
        {
            Assert.NotNull(plan);
            Assert.Null(plan.Mutation);
            Assert.Equal(Now.AddMinutes(-1).UtcDateTime, plan.ConsumedAtUtc);
        }
        else
        {
            Assert.Null(plan);
        }

        sdk.Verify(x => x.Retrieve("new_memberinvite", origin.InviteId, It.IsAny<ColumnSet>()), Times.Once());
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>首次無 Contact 的四項變更必須同一 SDK 交易，拒絕其他教會、會友及稽核事件。重送只走讀回。</summary>
    [Theory]
    [InlineData("match")]
    [InlineData("foreign-church")]
    [InlineData("foreign-assignment")]
    [InlineData("other-role")]
    [InlineData("foreign-consumption")]
    [InlineData("foreign-audit")]
    [InlineData("already-used")]
    public void PrepareTransaction_FirstBindingTiesFourWritesToSameOriginalEvent(string scenario)
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var operation = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var invite = Guid.NewGuid();
        var role = Guid.NewGuid();
        var mutation = new UpdateRequest
        {
            Target = new Entity("new_memberinvite", invite)
            {
                RowVersion = "42",
                ["new_redeemoperationid"] = operation.ToString("D"),
                ["new_usedbycontactid"] = new EntityReference("contact", contact)
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
        var consumption = new AdminInviteConsumption(scenario == "foreign-consumption" ? scope with { ChurchId = Guid.NewGuid() } : scope,
            operation, scenario == "already-used" ? null : mutation, Now.UtcDateTime);
        var createContact = new CreateRequest
        {
            Target = new Entity("contact", contact)
            {
                ["parentcustomerid"] = new EntityReference("account", scenario == "foreign-church" ? Guid.NewGuid() : scope.ChurchId),
                ["new_lineid"] = "U0123456789abcdef0123456789abcdef",
                ["new_gs2linebindingkey"] = new string('b', 64)
            }
        };
        var createAssignment = new CreateRequest
        {
            Target = new Entity("new_roleassignment", Guid.NewGuid())
            {
                ["new_contactid"] = new EntityReference("contact", scenario == "foreign-assignment" ? Guid.NewGuid() : contact),
                ["new_roleid"] = new EntityReference("new_role", scenario == "other-role" ? Guid.NewGuid() : role)
            }
        };
        var createAudit = new CreateRequest
        {
            Target = new Entity("new_auditentry")
            {
                ["new_tenantid"] = new EntityReference("account", scope.ChurchId),
                ["new_eventid"] = (scenario == "foreign-audit" ? Guid.NewGuid() : operation).ToString("D"),
                ["new_entity"] = "new_memberinvite",
                ["new_recordid"] = invite.ToString("D"),
                ["new_actorcontactid"] = new EntityReference("contact", contact)
            }
        };

        var transaction = D365AdminInviteConsumption.PrepareTransaction(scope, operation, role, consumption, createContact,
            createAssignment, createAudit);
        if (scenario != "match")
        {
            Assert.Null(transaction);
            return;
        }

        Assert.NotNull(transaction);
        Assert.False(transaction.ReturnResponses);
        Assert.Collection(transaction.Requests, request => Assert.Same(createContact, request),
            request => Assert.Same(mutation, request), request => Assert.Same(createAssignment, request),
            request => Assert.Same(createAudit, request));
    }

    /// <summary>沿已確認的既有會友綁定準備同筆 CAS，且不建立第二人。換綁、轉籍、停用或缺列版本均停止。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("rebound")]
    [InlineData("foreign-tenant")]
    [InlineData("old-binding")]
    [InlineData("no-version")]
    [InlineData("disabled")]
    public void PrepareTransaction_ExistingContactKeepsSameBindingAndGuardsVersion(string scenario)
    {
        const string subject = "U0123456789abcdef0123456789abcdef";
        var binding = new string('b', 64);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var operation = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var role = Guid.NewGuid();
        var invite = Guid.NewGuid();
        var mutation = new UpdateRequest
        {
            Target = new Entity("new_memberinvite", invite)
            {
                RowVersion = "42",
                ["new_redeemoperationid"] = operation.ToString("D"),
                ["new_usedbycontactid"] = new EntityReference("contact", contact)
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
        var consumption = new AdminInviteConsumption(scope, operation, mutation, Now.UtcDateTime);
        var existing = new Entity("contact", contact)
        {
            RowVersion = scenario == "no-version" ? null : "31",
            ["parentcustomerid"] = new EntityReference("account", scenario == "foreign-tenant" ? Guid.NewGuid() : scope.ChurchId),
            ["statecode"] = new OptionSetValue(scenario == "disabled" ? 1 : 0),
            ["new_lineid"] = scenario == "rebound" ? "U00000000000000000000000000000000" : subject,
            ["new_gs2linebindingkey"] = scenario == "old-binding" ? null : binding
        };
        var assignment = new CreateRequest
        {
            Target = new Entity("new_roleassignment", Guid.NewGuid())
            {
                ["new_contactid"] = new EntityReference("contact", contact),
                ["new_roleid"] = new EntityReference("new_role", role)
            }
        };
        var audit = new CreateRequest
        {
            Target = new Entity("new_auditentry")
            {
                ["new_tenantid"] = new EntityReference("account", scope.ChurchId),
                ["new_eventid"] = operation.ToString("D"),
                ["new_entity"] = "new_memberinvite",
                ["new_recordid"] = invite.ToString("D"),
                ["new_actorcontactid"] = new EntityReference("contact", contact)
            }
        };

        var transaction = D365AdminInviteConsumption.PrepareExistingContactTransaction(scope, operation, role,
            consumption, existing, subject, binding, assignment, audit);
        if (scenario != "valid")
        {
            Assert.Null(transaction);
            return;
        }

        Assert.NotNull(transaction);
        Assert.False(transaction.ReturnResponses);
        var update = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal("31", update.Target.RowVersion);
        Assert.Equal(contact, update.Target.Id);
        var field = Assert.Single(update.Target.Attributes);
        Assert.Equal("new_gs2linebindingkey", field.Key);
        Assert.Equal(binding, field.Value);
        Assert.Same(mutation, transaction.Requests[1]);
        Assert.Same(assignment, transaction.Requests[2]);
        Assert.Same(audit, transaction.Requests[3]);
    }

    /// <summary>不同教會或已取消工作不能借正式邀請主鍵讀取資料。</summary>
    [Fact]
    public void Prepare_RejectsForeignOriginAndCancellationBeforeRead()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var origin = new InviteOrigin(scope, Guid.NewGuid(), "26");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Assert.Null(D365AdminInviteConsumption.Prepare(sdk.Object, origin, scope with { ChurchId = Guid.NewGuid() },
            Guid.NewGuid(), Guid.NewGuid(), Digest, Now, default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => D365AdminInviteConsumption.Prepare(sdk.Object, origin, scope,
            Guid.NewGuid(), Guid.NewGuid(), Digest, Now, cancellation.Token));
        sdk.VerifyNoOtherCalls();
    }
}
