/*
檔案整體說明
目的與定位：驗證 G1-7 D365 邀請發碼、兌換及管理員用途交接的固定測試組織、原作業識別與明碼保護契約。
主要功能與流程：使用合成 WhoAmI、IOrganizationService 與短期 Data Protection key，檢查發碼只以原 OperationId
作正式邀請主鍵，保存教會、Channel、用途、雜湊、期限及受保護明碼。測試從 SDK CreateRequest 斷言實際投影，
不能只驗 mock 呼叫次數。另確認回傳明碼與儲存值不同，且時間精確依一般邀請的十四天期限計算。
使用邊界與維護：測試每案建立並釋放唯一合成租約和臨時資料保護 provider，不建立網路連線、不接觸 D365、LINE、
User Secrets 或部署金鑰。訊息入口在用途 owner 尚未提交時重送原事件，並驗證已完成的 MemberBinding 綁定鍵回執可被原事件讀回；任一用途只要有部分耗用欄位即拒絕且不增加失敗窗口。這些回讀測試不取代用途 owner 的同交易測試。假 SDK 在測試結束後不保留請求，確定性斷言保護建立鍵及敏感資料不以明碼落盤。
另檢查小數秒事件的整秒欄位投影與精確鎖定期限。以可回復的合成 ExecuteTransaction 驗證 ProxyRegistration 的 invite CAS、待審草稿與唯一 audit 同筆提交、原 OperationId 重送不重複 Create，以及 audit 故障使整筆回滾；Published 欄位缺失時零交易。所有合成結果均不代表新鮮 D365 metadata 或 LiveGS2。
*/
using System.Linq;
using System.Globalization;
using System.Collections.Concurrent;
using System.ServiceModel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>以合成 SDK 驗證 D365 邀請碼的原作業與受保護落盤行為。</summary>
public sealed class D365InviteCodeServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] SchemaFields =
    [
        "new_name", "new_tenantid", "new_channelid", "new_purpose", "new_codehash", "new_expireson", "new_contactid",
        "new_revokedon", "new_usedon", "new_usedbycontactid", "new_redeemoperationid", "new_redeemersubjectdigest", "statecode"
    ];

    /// <summary>新邀請以作業識別指定正式主鍵，只保存雜湊及可由同 key ring 解封的受保護碼。</summary>
    [Fact]
    public async Task IssueAsync_PersistsProtectedCodeUnderOriginalOperation()
    {
        var organization = VerseSeedImporter.TestOrganizationId;
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var request = new InviteIssueRequest(new InviteScope(church, channel), InvitePurpose.MemberBinding,
            operation, Guid.NewGuid(), Guid.NewGuid());
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var key = new EntityKeyMetadata { LogicalName = "new_ak_memberinvite_codehash", KeyAttributes = ["new_codehash"] };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(key, EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = "new_memberinvite" };
        Entity? saved = null;
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!
            .SetValue(metadata, "new_memberinviteid");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!
            .SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(metadata,
            SchemaFields.Select(name => new AttributeMetadata { LogicalName = name })
                .Append(new MemoAttributeMetadata { LogicalName = "new_codeprotected", MaxLength = 4000 }).ToArray());
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveEntityRequest>())).Returns(new RetrieveEntityResponse
        {
            Results = new ParameterCollection { ["EntityMetadata"] = metadata }
        });
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization,
                ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(() =>
            saved is null ? new EntityCollection() : new EntityCollection([saved]));
        sdk.Setup(service => service.Execute(It.IsAny<CreateRequest>())).Returns<CreateRequest>(create =>
        {
            saved = create.Target;
            saved.RowVersion = "1";
            saved["statecode"] = new OptionSetValue(0);
            return new CreateResponse { Results = new ParameterCollection { ["id"] = create.Target.Id } };
        });
        var releases = new List<string>();
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose()).Callback(() => releases.Add("dispose"));
        lease.Setup(value => value.MarkFaulted()).Callback(() => releases.Add("fault"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var protection = new EphemeralDataProtectionProvider();
        var provider = new FixedTimeProvider(Now);
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var scopeVerifier = new AcceptingInviteScopeVerifier();
        var service = new D365InviteCodeService(manager.Object, deployment, scopeVerifier, protection, provider);

        var issued = await service.IssueAsync(request, default);

        Assert.Equal(operation, issued.InviteId);
        Assert.Equal(Now.AddDays(14), issued.ExpiresAt);
        Assert.NotNull(saved);
        Assert.Equal(operation, saved!.Id);
        Assert.Equal(new EntityReference("account", church), saved.GetAttributeValue<EntityReference>("new_tenantid"));
        Assert.Equal(new EntityReference("new_linechannel", channel), saved.GetAttributeValue<EntityReference>("new_channelid"));
        Assert.Equal(100000001, saved.GetAttributeValue<OptionSetValue>("new_purpose")?.Value);
        Assert.Equal(Now.AddDays(14).UtcDateTime, saved.GetAttributeValue<DateTime>("new_expireson"));
        Assert.Equal(D365InviteCodeHash.HashCode(issued.Code), saved.GetAttributeValue<string>("new_codehash"));
        var protectedCode = Assert.IsType<string>(saved.GetAttributeValue<string>("new_codeprotected"));
        Assert.NotEqual(issued.Code, protectedCode);
        Assert.DoesNotContain(issued.Code, saved.Attributes.Values.OfType<string>());
        Assert.Equal(issued.Code, protection.CreateProtector("GoodShepherd2.Invite.Code.v1",
            organization.ToString("N"), operation.ToString("N")).Unprotect(protectedCode));
        Assert.Equal("dispose", Assert.Single(releases));
        manager.Verify(value => value.Acquire(default), Times.Once);
        sdk.Verify(service => service.Execute(It.IsAny<CreateRequest>()), Times.Once);
    }

    /// <summary>ProxyRegistration 建立待審草稿、邀請耗用及原事件稽核須出現在同一 ExecuteTransaction。</summary>
    [Fact]
    public async Task SavePending_ProxyInviteConsumesInvitationAndCreatesDraftAndAuditAtomically()
    {
        var fixture = new InviteServiceFixture(Now);
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var lineUserId = "U0123456789abcdef0123456789abcdef";
        var inviteOperation = Guid.NewGuid();
        var issueRequest = new InviteIssueRequest(new InviteScope(church, channel),
            InvitePurpose.ProxyRegistration, inviteOperation, Guid.NewGuid(), null);
        var issue = await fixture.Service.IssueAsync(issueRequest, default);
        var redemption = new InviteRedemption(issue.InviteId, issueRequest.Scope, InvitePurpose.ProxyRegistration,
            lineUserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "01JGS2ProxyAtomicSubmission"
        };
        var request = new PendingRegistration(issueRequest.Scope, lineUserId, Guid.NewGuid(), "王小明", "0912345678", []);

        var draftId = fixture.Service.SavePending(redemption, request, Now, default);

        Assert.NotNull(draftId);
        Assert.Equal(1, fixture.Database.CreateCount("new_memberdraft"));
        Assert.Equal(1, fixture.Database.CreateCount("new_auditentry"));
        var savedInvite = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        Assert.Equal(redemption.OperationId.ToString("D"), savedInvite.GetAttributeValue<string>("new_redeemoperationid"));
        Assert.Equal(Now.UtcDateTime, savedInvite.GetAttributeValue<DateTime>("new_usedon"));
        Assert.Single(fixture.Database.LastTransactionRequests.OfType<UpdateRequest>());
        Assert.Equal(2, fixture.Database.LastTransactionRequests.OfType<CreateRequest>().Count());
        Assert.All(fixture.Database.LastTransactionRequests.OfType<UpdateRequest>(), update =>
        {
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal("new_memberinvite", update.Target.LogicalName);
        });
        var savedDraft = Assert.Single(fixture.Database.ReadRows("new_memberdraft"));
        using (var payload = System.Text.Json.JsonDocument.Parse(savedDraft.GetAttributeValue<string>("new_payload")!))
            Assert.Equal(request.OperationId, payload.RootElement.GetProperty("OperationId").GetGuid());
        Assert.Equal(draftId, fixture.Service.SavePending(redemption, request, Now, default));
        Assert.Equal(1, fixture.Database.CreateCount("new_memberdraft"));
        Assert.Equal(1, fixture.Database.CreateCount("new_auditentry"));
        Assert.Throws<InvalidOperationException>(() => fixture.Service.SavePending(redemption,
            request with { Name = "其他姓名" }, Now, default));
        Assert.Equal(1, fixture.Database.CreateCount("new_memberdraft"));
        Assert.Equal(1, fixture.Database.CreateCount("new_auditentry"));
        fixture.AssertAllLeasesReleasedWithFaults();
    }

    /// <summary>稽核 Create 故障時整筆交易回滾，邀請仍可用且不留下無稽核草稿。</summary>
    [Fact]
    public async Task SavePending_ProxyInviteAuditCreateFailureRollsBackInvitationAndDraft()
    {
        var fixture = new InviteServiceFixture(Now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var lineUserId = "U0123456789abcdef0123456789abcdef";
        var issue = await fixture.Service.IssueAsync(new InviteIssueRequest(scope, InvitePurpose.ProxyRegistration,
            Guid.NewGuid(), Guid.NewGuid(), null), default);
        var redemption = new InviteRedemption(issue.InviteId, scope, InvitePurpose.ProxyRegistration, lineUserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "01JGS2ProxyAtomicRollback"
        };
        var request = new PendingRegistration(scope, lineUserId, Guid.NewGuid(), "王小明", "0912345678", []);
        fixture.Database.FailNextCreateTable = "new_auditentry";

        await Assert.ThrowsAsync<FaultException<OrganizationServiceFault>>(() => Task.Run(() =>
            fixture.Service.SavePending(redemption, request, Now, default)));

        var invite = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        Assert.Null(invite.GetAttributeValue<DateTime?>("new_usedon"));
        Assert.Null(invite.GetAttributeValue<string>("new_redeemoperationid"));
        Assert.Empty(fixture.Database.ReadRows("new_memberdraft"));
        Assert.Empty(fixture.Database.ReadRows("new_auditentry"));
        fixture.AssertAllLeasesReleasedWithFaults();
    }

    /// <summary>缺少新鮮 Published invite 欄位時不得耗用邀請、查寫待審草稿或建立稽核。</summary>
    [Fact]
    public async Task SavePending_ProxyInviteMissingPublishedFieldFailsBeforeAnyTransaction()
    {
        var fixture = new InviteServiceFixture(Now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var lineUserId = "U0123456789abcdef0123456789abcdef";
        var issueRequest = new InviteIssueRequest(scope, InvitePurpose.ProxyRegistration, Guid.NewGuid(), Guid.NewGuid(), null);
        var issued = await fixture.Service.IssueAsync(issueRequest, default);
        fixture.Database.RemoveMetadataField("new_memberinvite", "new_codeprotected");
        var redemption = new InviteRedemption(issued.InviteId, scope, InvitePurpose.ProxyRegistration, lineUserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "01JGS2ProxyMissingPublishedField"
        };
        var request = new PendingRegistration(scope, lineUserId, Guid.NewGuid(), "王小明", "0912345678", []);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() =>
            fixture.Service.SavePending(redemption, request, Now, default)));

        var invite = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        Assert.Null(invite.GetAttributeValue<DateTime?>("new_usedon"));
        Assert.Empty(fixture.Database.ReadRows("new_memberdraft"));
        Assert.Empty(fixture.Database.ReadRows("new_auditentry"));
        fixture.AssertAllLeasesReleasedWithFaults();
    }

    /// <summary>回覆遺失後沿原主鍵解封同一碼與期限，不得新增第二張邀請或延長有效期。</summary>
    [Fact]
    public async Task IssueAsync_ReplaysOriginalOperationWithoutCreatingAnotherInvite()
    {
        var fixture = new InviteServiceFixture(Now);
        var request = IssueRequest();

        var first = await fixture.Service.IssueAsync(request, default);
        var retry = await fixture.Service.IssueAsync(request, default);

        Assert.Equal(first, retry);
        Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        Assert.Equal(1, fixture.Database.CreateCount("new_memberinvite"));
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>管理員交接用途沿伺服器核定命令保存七天期限且不把發碼者改成客戶端欄位。</summary>
    [Fact]
    public async Task IssueAsync_AdministratorHandoverUsesSevenDayExpiry()
    {
        var fixture = new InviteServiceFixture(Now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var request = InviteIssueRequest.ForAdministratorHandover(scope, Guid.NewGuid(), Guid.NewGuid());

        var issued = await fixture.Service.IssueAsync(request, default);
        var saved = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));

        Assert.Equal(Now.AddDays(7), issued.ExpiresAt);
        Assert.Equal(Now.AddDays(7).UtcDateTime, saved.GetAttributeValue<DateTime>("new_expireson"));
        Assert.Contains("交接", saved.GetAttributeValue<string>("new_name"), StringComparison.Ordinal);
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>撤銷限於原教會與 Channel 的未耗用邀請，成功後讀回固定時間且不可再次撤銷。</summary>
    [Fact]
    public async Task RevokeAsync_UsesOriginalScopeAndConfirmsTheRevokedRow()
    {
        var fixture = new InviteServiceFixture(Now);
        var request = IssueRequest();
        var issued = await fixture.Service.IssueAsync(request, default);

        Assert.False(await fixture.Service.RevokeAsync(request.Scope with { ChannelId = Guid.NewGuid() }, issued.InviteId, default));
        Assert.True(await fixture.Service.RevokeAsync(request.Scope, issued.InviteId, default));
        Assert.False(await fixture.Service.RevokeAsync(request.Scope, issued.InviteId, default));
        var saved = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        Assert.Equal(Now.UtcDateTime, saved.GetAttributeValue<DateTime>("new_revokedon"));
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>注入非整秒時鐘，確認原始事件保留精度、日期欄可整秒讀回且鎖定不會提前解除。</summary>
    [Fact]
    public async Task RedeemAsync_FractionalClockKeepsFullLockout()
    {
        var instant = Now.AddTicks(7654321);
        var fixture = new InviteServiceFixture(instant);
        var channel = Guid.NewGuid();
        const string subject = "U0123456789abcdef0123456789abcdef";
        for (var index = 0; index < 5; index++)
            Assert.Null(await fixture.Service.RedeemAsync(RedeemRequest(Guid.Empty, channel, subject, Guid.NewGuid(), "bad!"), default));

        var row = Assert.Single(fixture.Database.ReadRows("new_inviteredeemfailure"));
        Assert.Equal(Now.UtcDateTime, row.GetAttributeValue<DateTime>("new_lastattempton"));
        Assert.Equal(Now.AddMinutes(15).UtcDateTime, row.GetAttributeValue<DateTime>("new_lockoutuntil"));
        using var json = System.Text.Json.JsonDocument.Parse(row.GetAttributeValue<string>("new_recentattempts"));
        Assert.Equal(instant, json.RootElement[4].GetProperty("AtUtc").GetDateTimeOffset());
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>第五筆失敗鎖定 15 分鐘，並以 Channel 與 subject digest 隔離其他使用者及其他 Channel。</summary>
    [Fact]
    public async Task RedeemAsync_FifthFailureLocksOnlyThatChannelAndSubject()
    {
        var fixture = new InviteServiceFixture(Now);
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var otherChannel = Guid.NewGuid();
        var subject = "U0123456789abcdef0123456789abcdef";

        for (var index = 0; index < 5; index++)
            Assert.Null(await fixture.Service.RedeemAsync(RedeemRequest(church, channel, subject, Guid.NewGuid(), "bad!"), default));

        var locked = Assert.Single(fixture.Database.ReadRows("new_inviteredeemfailure"));
        Assert.Equal(5, locked.GetAttributeValue<int>("new_failedattempts"));
        Assert.Equal(Now.AddMinutes(15).UtcDateTime, locked.GetAttributeValue<DateTime>("new_lockoutuntil"));
        var lastAttempt = locked.GetAttributeValue<DateTime>("new_lastattempton");

        Assert.Null(await fixture.Service.RedeemAsync(RedeemRequest(church, channel, subject, Guid.NewGuid(), "bad!"), default));
        var stillLocked = Assert.Single(fixture.Database.ReadRows("new_inviteredeemfailure"));
        Assert.Equal(5, stillLocked.GetAttributeValue<int>("new_failedattempts"));
        Assert.Equal(lastAttempt, stillLocked.GetAttributeValue<DateTime>("new_lastattempton"));

        Assert.Null(await fixture.Service.RedeemAsync(RedeemRequest(church, otherChannel, subject, Guid.NewGuid(), "bad!"), default));
        Assert.Null(await fixture.Service.RedeemAsync(RedeemRequest(church, channel,
            "Uabcdef0123456789abcdef0123456789", Guid.NewGuid(), "bad!"), default));
        Assert.Equal(3, fixture.Database.ReadRows("new_inviteredeemfailure").Length);
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>注入鎖定期限缺漏或超過十五分鐘的損壞摘要，確認不把不一致狀態當成未鎖定並歸還租約。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedeemAsync_InconsistentLockoutMetadataFailsClosed(bool exceedsWindow)
    {
        var fixture = new InviteServiceFixture(Now);
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        const string subject = "U0123456789abcdef0123456789abcdef";

        for (var index = 0; index < 5; index++)
            Assert.Null(await fixture.Service.RedeemAsync(
                RedeemRequest(church, channel, subject, Guid.NewGuid(), "bad!"), default));

        fixture.Database.SetFailureLockout(exceedsWindow ? Now.AddMinutes(16).UtcDateTime : null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.RedeemAsync(
            RedeemRequest(church, channel, subject, Guid.NewGuid(), "bad!"), default));
        Assert.Equal(5, Assert.Single(fixture.Database.ReadRows("new_inviteredeemfailure"))
            .GetAttributeValue<int>("new_failedattempts"));
        fixture.AssertSuccessfulAndFaultedLeasesReleased();
    }

    /// <summary>成功兌換將邀請耗用與失敗窗口清理同交易提交，原 webhook 重送只讀回原收據。</summary>
    [Fact]
    public async Task RedeemAsync_ConsumesOnceAndReplaysTheConfirmedOriginalEvent()
    {
        var fixture = new InviteServiceFixture(Now);
        var request = IssueRequest();
        var issued = await fixture.Service.IssueAsync(request, default);
        var scope = new InviteScope(request.Scope.ChurchId, request.Scope.ChannelId);
        var redeem = RedeemRequest(scope.ChurchId, scope.ChannelId, "U0123456789abcdef0123456789abcdef",
            Guid.NewGuid(), issued.Code);

        var first = await fixture.Service.RedeemAsync(redeem, default);
        var replay = await fixture.Service.RedeemAsync(redeem, default);

        Assert.NotNull(first);
        Assert.Equal(first, replay);
        Assert.Equal(issued.InviteId, first!.InviteId);
        Assert.Equal(scope, first.Scope);
        Assert.Equal(InvitePurpose.MemberBinding, first.Purpose);
        Assert.Equal(request.TargetContactId, first.TargetContactId);
        Assert.Empty(fixture.Database.ReadRows("new_inviteredeemfailure"));
        var saved = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        Assert.Equal(redeem.OperationId.ToString("D"), saved.GetAttributeValue<string>("new_redeemoperationid"));
        Assert.Equal(D365InviteCodeHash.HashSubject(redeem.LineUserId),
            saved.GetAttributeValue<string>("new_redeemersubjectdigest"));
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>MemberBinding owner 已用 church／LINE binding key 完成交易後，原 webhook 重送讀回同一用途收據。</summary>
    [Fact]
    public async Task RedeemForDispatchAsync_ReplaysCompletedMemberBindingUsingBindingKey()
    {
        var fixture = new InviteServiceFixture(Now);
        var issue = IssueRequest();
        var issued = await fixture.Service.IssueAsync(issue, default);
        var redeem = RedeemRequest(issue.Scope.ChurchId, issue.Scope.ChannelId,
            "U0123456789abcdef0123456789abcdef", Guid.NewGuid(), issued.Code) with
        {
            SourceWebhookEventId = "original-member-binding-event"
        };
        var original = await fixture.Service.RedeemForDispatchAsync(redeem, default);
        Assert.NotNull(original);

        fixture.Database.SetInviteRedemptionField(issued.InviteId, "new_usedon", Now.AddMinutes(-1).UtcDateTime);
        fixture.Database.SetInviteRedemptionField(issued.InviteId, "new_usedbycontactid",
            new EntityReference("contact", issue.TargetContactId!.Value));
        fixture.Database.SetInviteRedemptionField(issued.InviteId, "new_redeemoperationid", redeem.OperationId.ToString("D"));
        fixture.Database.SetInviteRedemptionField(issued.InviteId, "new_redeemersubjectdigest",
            D365AdminBindingStore.CreateBindingKey(issue.Scope.ChurchId, redeem.LineUserId));

        var replay = await fixture.Service.RedeemForDispatchAsync(redeem, default);

        Assert.NotNull(replay);
        Assert.Equal(original!.InviteId, replay!.InviteId);
        Assert.Equal(original.OperationId, replay.OperationId);
        Assert.Equal(original.SourceWebhookEventId, replay.SourceWebhookEventId);
        Assert.Equal(InvitePurpose.MemberBinding, replay.Purpose);
        Assert.Equal(issue.TargetContactId, replay.TargetContactId);
        Assert.Empty(fixture.Database.ReadRows("new_inviteredeemfailure"));
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>任何用途的單一耗用欄位都視為不確定部分提交，不記失敗、不把邀請再交給用途 owner。</summary>
    [Theory]
    [InlineData("new_usedon")]
    [InlineData("new_usedbycontactid")]
    [InlineData("new_redeemoperationid")]
    [InlineData("new_redeemersubjectdigest")]
    public async Task RedeemForDispatchAsync_PartiallyConsumedInviteFailsClosedWithoutRecordingFailure(string field)
    {
        var fixture = new InviteServiceFixture(Now);
        var issue = IssueRequest();
        var issued = await fixture.Service.IssueAsync(issue, default);
        fixture.Database.SetInviteRedemptionField(issued.InviteId, field, field switch
        {
            "new_usedon" => Now.AddMinutes(-1).UtcDateTime,
            "new_usedbycontactid" => new EntityReference("contact", issue.TargetContactId!.Value),
            "new_redeemoperationid" => Guid.NewGuid().ToString("D"),
            _ => new string('a', 64)
        });
        var redeem = RedeemRequest(issue.Scope.ChurchId, issue.Scope.ChannelId,
            "U0123456789abcdef0123456789abcdef", Guid.NewGuid(), issued.Code);

        Assert.Null(await fixture.Service.RedeemForDispatchAsync(redeem, default));

        Assert.Empty(fixture.Database.ReadRows("new_inviteredeemfailure"));
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>管理員文字入口只回傳同原事件的候選；邀請未被耗用，直到綁定交易 owner 提交完整結果。</summary>
    [Theory]
    [InlineData(InvitePurpose.Administrator)]
    [InlineData(InvitePurpose.MemberBinding)]
    [InlineData(InvitePurpose.ProxyRegistration)]
    public async Task RedeemForDispatchAsync_PurposeReplayKeepsOriginalCandidateUnconsumed(InvitePurpose purpose)
    {
        var fixture = new InviteServiceFixture(Now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var targetContact = purpose == InvitePurpose.MemberBinding ? Guid.NewGuid() : (Guid?)null;
        var issue = new InviteIssueRequest(scope, purpose, Guid.NewGuid(), Guid.NewGuid(), targetContact);
        var issued = await fixture.Service.IssueAsync(issue, default);
        var request = RedeemRequest(scope.ChurchId, scope.ChannelId, "U0123456789abcdef0123456789abcdef",
            Guid.NewGuid(), issued.Code);
        request = request with { SourceWebhookEventId = "original-admin-webhook" };

        var first = await fixture.Service.RedeemForDispatchAsync(request, default);
        var replay = await fixture.Service.RedeemForDispatchAsync(request, default);

        Assert.NotNull(first);
        Assert.Equal(first, replay);
        Assert.Equal(purpose, first!.Purpose);
        Assert.Equal(targetContact, first.TargetContactId);
        Assert.Equal(request.OperationId, first.OperationId);
        Assert.Equal(request.SourceWebhookEventId, first.SourceWebhookEventId);
        var saved = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        Assert.False(saved.Attributes.ContainsKey("new_usedon"));
        Assert.False(saved.Attributes.ContainsKey("new_usedbycontactid"));
        Assert.False(saved.Attributes.ContainsKey("new_redeemoperationid"));
        Assert.False(saved.Attributes.ContainsKey("new_redeemersubjectdigest"));
        Assert.Empty(fixture.Database.ReadRows("new_inviteredeemfailure"));
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>兩個已驗事件同時兌換同一原碼時，只有一個事件可提交，勝方原事件仍可冪等讀回。</summary>
    [Fact]
    public async Task RedeemAsync_ConcurrentEventsHaveOneWinnerAndStableReplay()
    {
        var fixture = new InviteServiceFixture(Now);
        var request = IssueRequest();
        var issued = await fixture.Service.IssueAsync(request, default);
        var scope = request.Scope;
        var first = RedeemRequest(Guid.Empty, scope.ChannelId, "U0123456789abcdef0123456789abcdef",
            Guid.NewGuid(), issued.Code);
        var second = first with
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = Guid.NewGuid().ToString("N")
        };
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<InviteRedemption?> BeginTogether(InviteRedeemRequest value)
        {
            await start.Task;
            return await fixture.Service.RedeemAsync(value, default);
        }
        var operations = new[] { Task.Run(() => BeginTogether(first)), Task.Run(() => BeginTogether(second)) };
        start.SetResult();
        var outcomes = await Task.WhenAll(operations);

        var winner = Assert.Single(outcomes.OfType<InviteRedemption>());
        var saved = Assert.Single(fixture.Database.ReadRows("new_memberinvite"));
        var winningRequest = saved.GetAttributeValue<string>("new_redeemoperationid") == first.OperationId.ToString("D")
            ? first
            : second;
        Assert.Equal(winner, await fixture.Service.RedeemAsync(winningRequest, default));
        Assert.Single(fixture.Database.ReadRows("new_inviteredeemfailure"));
        fixture.AssertAllLeasesReleased();
    }

    /// <summary>供 G1-7 離線交易案例共用的伺服器端發碼請求，不含任何客戶端授權值。</summary>
    private static InviteIssueRequest IssueRequest() => new(
        new InviteScope(Guid.NewGuid(), Guid.NewGuid()), InvitePurpose.MemberBinding, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    /// <summary>從已驗事件建立的同 Channel 兌換命令，作業識別只在測試中固定供重送。</summary>
    private static InviteRedeemRequest RedeemRequest(Guid church, Guid channel, string subject, Guid operation, string code) =>
        new(new InviteScope(church, channel), subject, operation, code)
        {
            SourceWebhookEventId = operation.ToString("N")
        };

    /// <summary>固定測試時鐘不建立資源，僅讓十四天期限斷言不受牆上時鐘影響。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        /// <summary>回傳本測試唯一的 UTC 瞬間。</summary>
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>只在本測試接受明確指定的邀請範圍，不接觸資料層或保存任何請求狀態。</summary>
    private sealed class AcceptingInviteScopeVerifier : IInviteScopeVerifier
    {
        /// <summary>合成當前配發有效，服務仍會以真實測試 SDK 執行發碼查詢與 CreateRequest。</summary>
        public bool IsCurrentScope(IOrganizationService service, InviteScope scope, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return scope.ChurchId != Guid.Empty && scope.ChannelId != Guid.Empty;
        }
    }

    /// <summary>建立固定 goodshepherd20、共用合成資料庫與逐次新租約，供邀請交易案例重複使用。</summary>
    private sealed class InviteServiceFixture
    {
        private readonly ConcurrentBag<List<string>> leaseReleases = [];

        internal InviteServiceFixture(DateTimeOffset now)
        {
            Database = new SyntheticInviteDatabase(VerseSeedImporter.TestOrganizationId);
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                var releases = new List<string>();
                leaseReleases.Add(releases);
                var lease = new Mock<IClientLease>(MockBehavior.Strict);
                lease.SetupGet(value => value.Service).Returns(Database);
                lease.Setup(value => value.MarkFaulted()).Callback(() => releases.Add("fault"));
                lease.Setup(value => value.Dispose()).Callback(() => releases.Add("dispose"));
                return lease.Object;
            });
            Service = new D365InviteCodeService(manager.Object,
                new SchedulingOptions("GoodShepherd2", VerseSeedImporter.TestOrganizationId,
                    "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
                new AcceptingInviteScopeVerifier(), new EphemeralDataProtectionProvider(), new FixedTimeProvider(now));
        }

        /// <summary>只保存在測試 fixture 內的合成實體狀態，不連線或寫入外部資料服務。</summary>
        internal SyntheticInviteDatabase Database { get; }

        /// <summary>服務使用固定測試組織與測試專用 key ring。</summary>
        internal D365InviteCodeService Service { get; }

        /// <summary>確認每次 SDK 操作都歸還其唯一租約。</summary>
        internal void AssertAllLeasesReleased() => Assert.All(leaseReleases, release =>
            Assert.Equal("dispose", Assert.Single(release)));

        /// <summary>成功租約正常 Dispose；因 SDK 故障的租約先標 fault 再 Dispose，兩種路徑都必須終結。</summary>
        internal void AssertAllLeasesReleasedWithFaults() => Assert.All(leaseReleases, release =>
            Assert.True(release.SequenceEqual(["dispose"]) || release.SequenceEqual(["fault", "dispose"]),
                "Every invite transaction lease must be disposed, and faulted leases must be evicted first."));

        /// <summary>資料層故障必須標記該租約並立即釋放，不得將不可信連線交回池供下一位呼叫重用。</summary>
        internal void AssertSuccessfulAndFaultedLeasesReleased()
        {
            Assert.Equal(5, leaseReleases.Count(release => release.Count == 1 && release[0] == "dispose"));
            Assert.Equal(2, leaseReleases.Count(release => release.Count == 2 &&
                release[0] == "fault" && release[1] == "dispose"));
        }
    }

    /// <summary>無外部連線的 Dataverse 替身，依真實 SDK 請求執行鍵唯一性、RowVersion CAS 與交易回復。</summary>
    private sealed class SyntheticInviteDatabase(Guid organizationId) : IOrganizationService
    {
        private const int DuplicateKey = unchecked((int)0x80060892);
        private const int ConcurrencyConflict = unchecked((int)0x80060882);
        private readonly object gate = new();
        private readonly Dictionary<string, Dictionary<Guid, Entity>> rows = new(StringComparer.Ordinal)
        {
            ["new_memberinvite"] = [],
            ["new_inviteredeemfailure"] = [],
            ["new_memberdraft"] = [],
            ["new_auditentry"] = []
        };
        private readonly Dictionary<string, EntityMetadata> metadata = new(StringComparer.Ordinal)
        {
            ["new_memberinvite"] = Metadata("new_memberinvite", "new_memberinviteid", "new_ak_memberinvite_codehash",
                ["new_codehash"], InviteMetadataFields(), ["new_codeprotected"]),
            ["new_inviteredeemfailure"] = Metadata("new_inviteredeemfailure", "new_inviteredeemfailureid",
                "new_ak_inviteredeemfailure", ["new_channelid", "new_subjectdigest"], FailureMetadataFields(),
                ["new_recentattempts"]),
            ["new_memberdraft"] = Metadata("new_memberdraft", "new_memberdraftid", "new_ak_memberdraft",
                ["new_lineuserid", "new_tenantid"],
                ["new_name", "new_tenantid", "new_lineuserid", "new_payload", "new_draftstatus", "new_expireson", "statecode"],
                ["new_payload"]),
            ["new_auditentry"] = Metadata("new_auditentry", "new_auditentryid", "new_ak_auditevent",
                ["new_eventid", "new_tenantid"],
                ["new_name", "new_tenantid", "new_at", "new_entity", "new_recordid", "new_field", "new_eventid", "new_correlationid"],
                [])
        };
        private readonly Dictionary<string, int> creates = new(StringComparer.Ordinal);
        private long version;
        internal string? FailNextCreateTable { get; set; }

        /// <summary>最近一筆合成 ExecuteTransaction 的脫離請求快照。</summary>
        internal OrganizationRequestCollection LastTransactionRequests { get; private set; } = [];

        /// <summary>以固定欄位 projection 讀取目前合成列的副本，避免測試呼叫端直接改寫資料庫狀態。</summary>
        internal Entity[] ReadRows(string table)
        {
            lock (gate)
                return rows[table].Values.Select(Clone).ToArray();
        }

        /// <summary>回報合成 Create 次數，驗證同作業重送沒有建立第二列。</summary>
        internal int CreateCount(string table)
        {
            lock (gate)
                return creates.GetValueOrDefault(table);
        }

        /// <summary>移除一個 Published 欄位作為 schema gate 故障注入，不改造受測程式的 gate。</summary>
        internal void RemoveMetadataField(string entity, string field)
        {
            lock (gate)
            {
                var original = metadata[entity];
                var attributes = (original.Attributes ?? []).Where(attribute => attribute?.LogicalName != field).ToArray();
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(original, attributes);
            }
        }

        /// <summary>只在合成資料庫中注入單一邀請耗用欄，模擬 owner 交易留下的部分或完成結果。</summary>
        internal void SetInviteRedemptionField(Guid inviteId, string field, object value)
        {
            lock (gate)
            {
                var existing = rows["new_memberinvite"].TryGetValue(inviteId, out var row)
                    ? row : throw new InvalidOperationException("合成邀請列不存在。");
                var updated = Clone(existing);
                updated[field] = value;
                rows["new_memberinvite"][inviteId] = updated;
            }
        }

        /// <summary>故障注入只改合成摘要，供驗證不完整鎖定資料被服務拒絕，正式服務不提供此操作。</summary>
        internal void SetFailureLockout(DateTime? lockoutUntil)
        {
            lock (gate)
            {
                var existing = Assert.Single(rows["new_inviteredeemfailure"].Values);
                var corrupted = Clone(existing);
                corrupted["new_lockoutuntil"] = lockoutUntil;
                rows["new_inviteredeemfailure"][existing.Id] = corrupted;
            }
        }

        /// <summary>合成直接 Create 路徑，只由 SDK Execute(CreateRequest) 呼叫。</summary>
        public Guid Create(Entity entity)
        {
            lock (gate)
                return Add(entity);
        }

        /// <summary>按正式實體及主鍵讀回一份副本。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            lock (gate)
                return Project(rows[entityName].TryGetValue(id, out var row) ? row : throw Fault(unchecked((int)0x80040217), "missing"),
                    columnSet);
        }

        /// <summary>直接更新不提供任何 bypass，測試必須使用帶 RowVersion 的 UpdateRequest。</summary>
        public void Update(Entity entity) => throw new NotSupportedException("測試只允許明確版本條件更新。");

        /// <summary>刪除只供清理型測試；邀請服務本身不呼叫。</summary>
        public void Delete(string entityName, Guid id)
        {
            lock (gate)
                rows[entityName].Remove(id);
        }

        /// <summary>此測試資料層不支援關聯寫入。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship,
            EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

        /// <summary>此測試資料層不支援解除關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship,
            EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

        /// <summary>依 Dataverse 請求型別執行 whoami、metadata、Create、Update 或原子交易。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            lock (gate)
            {
                return request switch
                {
                    WhoAmIRequest => new WhoAmIResponse
                    {
                        Results = new ParameterCollection
                        {
                            ["OrganizationId"] = organizationId,
                            ["UserId"] = Guid.NewGuid(),
                            ["BusinessUnitId"] = Guid.NewGuid()
                        }
                    },
                    RetrieveEntityRequest retrieve => ReadMetadata(retrieve),
                    CreateRequest create => new CreateResponse { Results = new ParameterCollection { ["id"] = Add(create.Target) } },
                    UpdateRequest update => UpdateRow(update),
                    ExecuteTransactionRequest transaction => ExecuteTransaction(transaction),
                    _ => throw new NotSupportedException($"合成 SDK 未支援 {request.GetType().Name}。")
                };
            }
        }

        /// <summary>執行受測 QueryExpression 條件，回傳完整範圍一致且依 ColumnSet 複製的有界結果。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            lock (gate)
            {
                var expression = Assert.IsType<QueryExpression>(query);
                var matches = rows[expression.EntityName].Values
                    .Where(row => expression.Criteria.Conditions.All(condition =>
                        condition.Operator == ConditionOperator.Equal &&
                        Matches(row, condition.AttributeName, Assert.Single(condition.Values))))
                    .Take(expression.TopCount ?? int.MaxValue)
                    .Select(row => Project(row, expression.ColumnSet))
                    .ToArray();
                return new EntityCollection(matches);
            }
        }

        /// <summary>取得以已發布 key 與欄位構成的不可變 metadata snapshot。</summary>
        private RetrieveEntityResponse ReadMetadata(RetrieveEntityRequest request)
        {
            if (!metadata.TryGetValue(request.LogicalName, out var snapshot))
                throw Fault(unchecked((int)0x80040217), "missing metadata");
            return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = snapshot } };
        }

        /// <summary>於 Create 前檢查正式主鍵及既有 Active Alternate Key，成功後保存 detached entity。</summary>
        private Guid Add(Entity source)
        {
            var entity = Clone(source);
            if (string.Equals(FailNextCreateTable, entity.LogicalName, StringComparison.Ordinal))
            {
                FailNextCreateTable = null;
                throw Fault(unchecked((int)0x80040216), "synthetic create failure");
            }
            if (entity.Id == Guid.Empty)
                entity.Id = Guid.NewGuid();
            if (rows[entity.LogicalName].ContainsKey(entity.Id))
                throw Fault(DuplicateKey, "duplicate id");
            if (entity.LogicalName == "new_memberinvite" &&
                rows[entity.LogicalName].Values.Any(row => row.GetAttributeValue<string>("new_codehash") ==
                    entity.GetAttributeValue<string>("new_codehash")))
                throw Fault(DuplicateKey, "duplicate invite hash");
            if (entity.LogicalName == "new_inviteredeemfailure" &&
                rows[entity.LogicalName].Values.Any(row =>
                    Equals(row.GetAttributeValue<EntityReference>("new_channelid"), entity.GetAttributeValue<EntityReference>("new_channelid")) &&
                    row.GetAttributeValue<string>("new_subjectdigest") == entity.GetAttributeValue<string>("new_subjectdigest")))
                throw Fault(DuplicateKey, "duplicate failure scope");
            if (entity.LogicalName == "new_memberdraft" &&
                rows[entity.LogicalName].Values.Any(row =>
                    Equals(row.GetAttributeValue<EntityReference>("new_tenantid"), entity.GetAttributeValue<EntityReference>("new_tenantid")) &&
                    row.GetAttributeValue<string>("new_lineuserid") == entity.GetAttributeValue<string>("new_lineuserid")))
                throw Fault(DuplicateKey, "duplicate draft subject");
            if (entity.LogicalName == "new_auditentry" &&
                rows[entity.LogicalName].Values.Any(row =>
                    Equals(row.GetAttributeValue<EntityReference>("new_tenantid"), entity.GetAttributeValue<EntityReference>("new_tenantid")) &&
                    row.GetAttributeValue<string>("new_eventid") == entity.GetAttributeValue<string>("new_eventid")))
                throw Fault(DuplicateKey, "duplicate audit event");

            entity.RowVersion = Interlocked.Increment(ref version).ToString(CultureInfo.InvariantCulture);
            if (!entity.Attributes.ContainsKey("statecode"))
                entity["statecode"] = new OptionSetValue(0);
            rows[entity.LogicalName].Add(entity.Id, entity);
            creates[entity.LogicalName] = creates.GetValueOrDefault(entity.LogicalName) + 1;
            return entity.Id;
        }

        /// <summary>更新只接受原版次，衝突使用正式 Dataverse concurrency fault 供重讀重試。</summary>
        private UpdateResponse UpdateRow(UpdateRequest request)
        {
            var patch = request.Target;
            if (request.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
                !rows[patch.LogicalName].TryGetValue(patch.Id, out var current))
                throw Fault(unchecked((int)0x80040217), "update row unavailable");
            if (patch.RowVersion != current.RowVersion)
                throw Fault(ConcurrencyConflict, "row version conflict");

            var updated = Clone(current);
            foreach (var value in patch.Attributes)
                updated[value.Key] = value.Value;
            updated.RowVersion = Interlocked.Increment(ref version).ToString(CultureInfo.InvariantCulture);
            rows[patch.LogicalName][patch.Id] = updated;
            return new UpdateResponse();
        }

        /// <summary>模擬 Dataverse 的原子 ExecuteTransaction，任何成員失敗都回復整份合成資料快照。</summary>
        private ExecuteTransactionResponse ExecuteTransaction(ExecuteTransactionRequest transaction)
        {
            var requestCopy = new OrganizationRequestCollection();
            foreach (var request in transaction.Requests)
                requestCopy.Add(CloneRequest(request));
            LastTransactionRequests = requestCopy;
            var snapshot = rows.ToDictionary(table => table.Key,
                table => table.Value.ToDictionary(item => item.Key, item => Clone(item.Value)), StringComparer.Ordinal);
            try
            {
                foreach (var request in transaction.Requests)
                {
                    OrganizationResponse response = request switch
                    {
                        CreateRequest create => new CreateResponse { Results = new ParameterCollection { ["id"] = Add(create.Target) } },
                        UpdateRequest update => UpdateRow(update),
                        _ => throw new NotSupportedException("交易含未支援的合成 SDK 請求。")
                    };
                    _ = response;
                }
            }
            catch
            {
                rows.Clear();
                foreach (var table in snapshot)
                    rows.Add(table.Key, table.Value);
                throw;
            }
            return new ExecuteTransactionResponse();
        }

        /// <summary>保存可供測試斷言的純 Create／Update 請求副本，不保留 SDK 交易容器。</summary>
        private static OrganizationRequest CloneRequest(OrganizationRequest request) => request switch
        {
            CreateRequest create => new CreateRequest { Target = Clone(create.Target) },
            UpdateRequest update => new UpdateRequest
            {
                Target = Clone(update.Target),
                ConcurrencyBehavior = update.ConcurrencyBehavior
            },
            _ => throw new NotSupportedException("只允許代理邀請交易的合成請求類型。")
        };

        /// <summary>投影查詢欄位，同時複製 RowVersion 與正式主鍵。</summary>
        private static Entity Project(Entity source, ColumnSet columns)
        {
            if (columns.AllColumns)
                return Clone(source);
            var result = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var column in columns.Columns)
                if (source.Attributes.TryGetValue(column, out var value))
                    result[column] = value;
            return result;
        }

        /// <summary>查閱欄位的 QueryExpression 值使用 GUID，資料列內則保存 EntityReference。</summary>
        private static bool Matches(Entity row, string field, object value)
        {
            var actual = field switch
            {
                "new_memberinviteid" or "new_inviteredeemfailureid" => row.Id,
                _ => row.Attributes.TryGetValue(field, out var saved) ? saved : null
            };
            return actual is EntityReference reference ? Equals(reference.Id, value) : Equals(actual, value);
        }

        /// <summary>不共用 AttributeCollection，避免查詢回傳修改測試資料庫的內部快照。</summary>
        private static Entity Clone(Entity source)
        {
            var clone = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var value in source.Attributes)
                clone[value.Key] = value.Value;
            return clone;
        }

        /// <summary>建構具 Active key、固定主鍵、必要欄位及並行能力的合成 published metadata。</summary>
        private static EntityMetadata Metadata(string entity, string primaryId, string keyName, string[] keyFields,
            string[] fields, string[] memoFields)
        {
            var key = new EntityKeyMetadata { LogicalName = keyName, KeyAttributes = keyFields };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                .SetValue(key, EntityKeyIndexStatus.Active);
            var result = new EntityMetadata { LogicalName = entity };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(result, primaryId);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(result, true);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(result, new[] { key });
            var attributes = fields.Select(name => memoFields.Contains(name, StringComparer.Ordinal)
                    ? (AttributeMetadata)new MemoAttributeMetadata { LogicalName = name, MaxLength = 4000 }
                    : new AttributeMetadata { LogicalName = name })
                .ToArray();
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(result, attributes);
            return result;
        }

        /// <summary>唯讀 Invite schema 欄位清單含 Active hash key 與新保護欄。</summary>
        private static string[] InviteMetadataFields() =>
        [
            "new_name", "new_tenantid", "new_channelid", "new_purpose", "new_codehash", "new_codeprotected", "new_expireson",
            "new_contactid", "new_revokedon", "new_usedon", "new_usedbycontactid", "new_redeemoperationid",
            "new_redeemersubjectdigest", "statecode"
        ];

        /// <summary>唯讀 failure schema 欄位清單與同 Channel／主體摘要複合 Active key。</summary>
        private static string[] FailureMetadataFields() =>
        [
            "new_name", "new_channelid", "new_subjectdigest", "new_recentattempts", "new_failedattempts",
            "new_lockoutuntil", "new_lastattempton", "statecode"
        ];

        /// <summary>合成唯一鍵、RowVersion 或 transaction fault，供服務的確定性恢復分支使用。</summary>
        private static FaultException<OrganizationServiceFault> Fault(int code, string message)
        {
            var detail = new OrganizationServiceFault { ErrorCode = code, Message = message };
            return new FaultException<OrganizationServiceFault>(detail, new FaultReason(message));
        }
    }
}
