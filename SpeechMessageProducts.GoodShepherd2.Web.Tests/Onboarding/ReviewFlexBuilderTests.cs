/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-2 ReviewFlexBuilder 將權威申請投影成 F9 固定用途、主體及建卡版本，防止卡片洩漏不必要的申請人個資。
 * 主要流程：以含合成聯絡資料的申請檢查 ApprovalRequest，並以真 F9 與合成 SDK 讀回建立一張同時含核驗及最終決定的卡片。
 * 故障注入與決定性斷言：一般卡片只保留案件編號與組織名稱；subject ID 等於正式申請 ID，tenant 與 feature 固定，聯絡資料與 applicant LINE ID 不得出現在標題／fields。
 * 使用邊界與維護：SDK 替身的列與已雜湊憑證只留在單一案例，診斷輸出均關閉。測試確認 F9 借用的租約只歸還一次，並於案例結束釋放服務及簽章器。沒有遠端連線或背景工作。
 */
using System;
using System.Linq;
using System.Reflection;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護 F9 建卡候選的 stable identity、固定 scope 與申請個資最小化。</summary>
public sealed class ReviewFlexBuilderTests
{
    private static readonly string[] RejectionReasons = ["資料不足", "資格不符"];

    /// <summary>以合成金鑰確認案件、兩種版次、項目和目標全部由同一段簽章保護。</summary>
    [Theory]
    [InlineData(1, false, 0)]
    [InlineData(999999999, true, int.MaxValue)]
    public void VerificationPostback_TamperedData_IsRejected(int version, bool verified, int revision)
    {
        using var signer = new VerificationPostbackSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var action = new SignedVerificationAction(Guid.NewGuid(), version, VerificationItem.PublicPhoneCallback, verified, revision);
        string data = signer.Sign(action);
        Assert.True(signer.TryVerify(data, out var parsed));
        Assert.Equal(action, parsed);

        string tampered = data[..^45] + (verified ? "0" : "1") + data[^44..];
        Assert.False(signer.TryVerify(tampered, out _));
        string tamperedRevision = data[..^47] + (revision == 0 ? "1" : "6") + data[^46..];
        Assert.False(signer.TryVerify(tamperedRevision, out _));
        Assert.False(signer.TryVerify(data + "x", out _));
        using var foreignSigner = new VerificationPostbackSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        Assert.False(foreignSigner.TryVerify(data, out _));
    }

    /// <summary>正式 Flex 產生恰好三個伺服器簽章按鈕，各自綁定同一權威案件與不同核驗項目。</summary>
    [Fact]
    public void BuildChecklist_UsesThreeSignedActions()
    {
        using var signer = new VerificationPostbackSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var application = CreateApplication(ApplicationStatus.UnderReview, "v7");
        var contents = Assert.IsType<BubbleContainer>(ReviewFlexBuilder.BuildChecklist(application, signer).Contents);
        var actions = contents.Footer.Contents.Select(component =>
            Assert.IsType<PostbackTemplateAction>(Assert.IsType<ButtonComponent>(component).Action)).ToArray();
        Assert.Equal(3, actions.Length);
        for (int index = 0; index < actions.Length; index++)
        {
            Assert.True(signer.TryVerify(actions[index].Data, out var action));
            Assert.Equal(new SignedVerificationAction(application.Id, 7, (VerificationItem)index, true, 0), action);
        }
    }

    /// <summary>從真 F9 建立的卡片驗證六個按鈕共用同案，三個核驗只走獨立簽章，決定按鈕保持 F9 語法與原因索引。</summary>
    [Fact]
    public async Task InitialCard_CombinesSignedChecksAndCanonicalApprovalActions()
    {
        Guid platform = Guid.NewGuid();
        Guid organization = Guid.NewGuid();
        var application = CreateApplication(ApplicationStatus.UnderReview, "v7");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var lease = new Mock<IApprovalDataverseLease>(MockBehavior.Strict);
        var policy = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        Entity? saved = null;
        var metadata = CreateApprovalCapability();
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>()))
            .Returns(new WhoAmIResponse { Results = { ["OrganizationId"] = organization } });
        sdk.Setup(service => service.Execute(It.Is<RetrieveEntityRequest>(request => request.LogicalName == "new_approval" &&
            !request.RetrieveAsIfPublished))).Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });
        sdk.Setup(service => service.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            Assert.Equal("new_approval", row.LogicalName);
            Assert.Equal("tenantapplication_v7", row.GetAttributeValue<string>("new_type"));
            Assert.Equal(application.Id.ToString("N"), row.GetAttributeValue<string>("new_subjectid"));
            row.RowVersion = "1";
            row["statecode"] = new OptionSetValue(0);
            saved = row;
            return row.Id;
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()))
            .Returns((QueryExpression query) =>
            {
                Assert.NotNull(saved);
                Assert.Equal("new_approval", query.EntityName);
                Assert.Equal(saved.Id, Assert.Single(Assert.Single(query.Criteria.Conditions).Values));
                return new EntityCollection([saved]);
            });
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose());
        policy.Setup(value => value.IsPlatformTenant(platform)).Returns(true);
        policy.Setup(value => value.ValidatePlatformCreateAsync(sdk.Object,
                It.Is<ApprovalRequest>(request => request.SubjectId == application.Id && request.TenantId == platform),
                CancellationToken.None)).ReturnsAsync(true);

        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(Path.GetTempPath(), "gs2-flex-" + Guid.NewGuid().ToString("N")),
            outputOptions: new(false, false));
        await using var approvals = new DataverseApprovalService(_ => lease.Object, Mock.Of<IAccessPolicy>(), diagnostics,
            "GoodShepherd2", organization, scopePolicy: policy.Object);
        using var signer = new VerificationPostbackSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

        var card = await ReviewFlexBuilder.CreateInitialAsync(application, platform, RejectionReasons,
            TimeSpan.FromHours(48), signer, approvals.CreateAsync, CancellationToken.None);

        var bubble = Assert.IsType<BubbleContainer>(card.Contents);
        var actions = bubble.Footer.Contents.Select(component =>
            Assert.IsType<PostbackTemplateAction>(Assert.IsType<ButtonComponent>(component).Action)).ToArray();
        Assert.Equal(6, actions.Length);
        for (int index = 0; index < 3; index++)
        {
            Assert.True(signer.TryVerify(actions[index].Data, out var item));
            Assert.Equal(new SignedVerificationAction(application.Id, 7, (VerificationItem)index, true, 0), item);
            Assert.False(ApprovalPostbackParser.TryParse(actions[index].Data, out _));
        }
        Assert.NotNull(saved);
        for (int index = 3; index < actions.Length; index++)
        {
            Assert.False(signer.TryVerify(actions[index].Data, out _));
            Assert.True(ApprovalPostbackParser.TryParse(actions[index].Data, out var decision));
            Assert.Equal(saved.Id, decision.ApprovalId);
            Assert.Equal(index == 3 ? ApprovalDecision.Approve : ApprovalDecision.Reject, decision.Decision);
            Assert.Equal(index == 3 ? (int?)null : index - 4, decision.ReasonIndex);
        }
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>首張卡沿同案同版事件送到權威營運名單。建卡後案件變動時攔截發送。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InitialNotification_RechecksCaseBeforeSendingToOperators(bool sameSnapshot)
    {
        Guid platform = Guid.NewGuid();
        const string channel = "1234";
        const string operatorLineId = "U22222222222222222222222222222222";
        var application = CreateApplication(ApplicationStatus.UnderReview, "v7");
        var cases = new Mock<IReviewStore>(MockBehavior.Strict);
        cases.SetupSequence(x => x.FindByIdAsync("GoodShepherd2", application.Id, CancellationToken.None))
            .ReturnsAsync(application)
            .ReturnsAsync(sameSnapshot ? application : CreateApplication(ApplicationStatus.UnderReview, "v8",
                id: application.Id, correlationId: application.CorrelationId));
        var approvals = new Mock<IPlatformApprovalCardService>(MockBehavior.Strict);
        approvals.Setup(x => x.CreateOrRecoverAsync(It.Is<ApprovalRequest>(request => request.TenantId == platform &&
                request.SubjectId == application.Id && request.Type == "tenantapplication_v7"), CancellationToken.None))
            .Returns((ApprovalRequest request, CancellationToken _) => Task.FromResult(CreateApprovalCard(request)));
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        if (sameSnapshot)
        {
            gateway.Setup(x => x.SendAsync(
                    It.Is<PushScope>(scope => scope.TenantId == platform && scope.ChannelKey == channel &&
                        scope.PlatformApplicationId == application.Id),
                    It.Is<IReadOnlyList<string>>(users => users.SequenceEqual(new[] { operatorLineId })),
                    It.Is<IReadOnlyList<ISendMessage>>(messages => messages.Count == 1 && messages[0] is FlexMessage),
                    MessageCategory.Transactional, "onboarding-review:7", CancellationToken.None))
                .ReturnsAsync((LinePushGatewayResult)typeof(LinePushGatewayResult)
                    .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
                    .Invoke([1, false, PushRejectedReason.None, Array.Empty<SendBatchSummary>()]));
        }
        using var signer = new VerificationPostbackSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var notify = new InitialReviewNotification(cases.Object, approvals.Object, signer, new PlatformApplicationPush(gateway.Object),
            _ => Task.FromResult<IReadOnlyList<string>>([operatorLineId]), platform, channel);

        Assert.Equal(sameSnapshot, await notify.SendAsync(application.Id, 7, RejectionReasons, TimeSpan.FromHours(48),
            CancellationToken.None));

        cases.VerifyAll();
        approvals.VerifyAll();
        gateway.VerifyAll();
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>名單為空時不建立 F9，以免無收件人的憑證先消耗案件版本的唯一鍵。</summary>
    [Fact]
    public async Task InitialNotification_EmptyRosterDoesNotCreateCard()
    {
        var application = CreateApplication(ApplicationStatus.Submitted, "v7");
        var cases = new Mock<IReviewStore>(MockBehavior.Strict);
        cases.Setup(x => x.FindByIdAsync("GoodShepherd2", application.Id, CancellationToken.None)).ReturnsAsync(application);
        var approvals = new Mock<IPlatformApprovalCardService>(MockBehavior.Strict);
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        using var signer = new VerificationPostbackSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var notify = new InitialReviewNotification(cases.Object, approvals.Object, signer, new PlatformApplicationPush(gateway.Object),
            _ => Task.FromResult<IReadOnlyList<string>>([]), Guid.NewGuid(), "1234");

        Assert.False(await notify.SendAsync(application.Id, 7, RejectionReasons, TimeSpan.FromHours(48), CancellationToken.None));

        cases.Verify(x => x.FindByIdAsync("GoodShepherd2", application.Id, CancellationToken.None), Times.Once);
        approvals.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>只組一張由真模型渲染的測試卡。憑證為合成值，所有參照於本案結束後釋放。</summary>
    internal static ApprovalCard CreateApprovalCard(ApprovalRequest request) =>
        (ApprovalCard)typeof(ApprovalCard).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
            .Invoke([Guid.NewGuid(), new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero), request, new string('1', 64)]);

    /// <summary>建立已發布 Active 事件鍵與資料列版本能力的合成 SDK 回應，測試不變更結構。</summary>
    private static EntityMetadata CreateApprovalCapability()
    {
        var entity = new EntityMetadata { LogicalName = "new_approval", OwnershipType = OwnershipTypes.UserOwned };
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_approval_event",
            KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(entity, new[] { key });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(entity, true);
        return entity;
    }

    /// <summary>普通審核事件只接受伺服器保存的正整數版本，拒絕衍生字尾、符號和混合數字。</summary>
    [Theory]
    [InlineData("tenantapplication_v1", 1)]
    [InlineData("tenantapplication_v999999999", 999999999)]
    [InlineData("tenantapplication_v1000000000", 0)]
    [InlineData("tenantapplication_v1_iid_r0", 0)]
    [InlineData("tenantapplication_v-1", 0)]
    [InlineData("tenantapplication_v1 ", 0)]
    [InlineData("tenantapplication_v１", 0)]
    [InlineData("tenantapplication_v01", 0)]
    public void ReviewType_AcceptsOnlyCanonicalVersion(string type, int expectedVersion)
    {
        Assert.Equal(expectedVersion != 0, VerificationEventType.TryParseReview(type, out int version));
        Assert.Equal(expectedVersion, version);
    }

    /// <summary>超過 C-027 的九位上限時，編碼器拒絕建立無法回讀的審核單。</summary>
    [Fact]
    public void ReviewType_RejectsTenDigitVersion()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => VerificationEventType.CreateReview(1_000_000_000));
    }

    /// <summary>只把案件號和組織名稱放入平台審核卡，subject 使用正式 application ID。</summary>
    [Fact]
    public void Build_UsesFixedPlatformSubjectAndOnlyNecessaryDisplayFields()
    {
        var application = CreateApplication(ApplicationStatus.UnderReview, "v7");
        Guid platformTenantId = Guid.NewGuid();

        ApprovalRequest request = ReviewFlexBuilder.Build(application, platformTenantId,
            RejectionReasons, TimeSpan.FromHours(48));

        Assert.Equal("tenantapplication_v7", request.Type);
        Assert.Equal(platformTenantId, request.TenantId);
        Assert.Equal("new_tenantapplication", request.SubjectEntity);
        Assert.Equal(application.Id, request.SubjectId);
        Assert.Equal(GoodShepherd2OnboardingFeatures.Review, request.ApproverFeature);
        Assert.Equal(2, request.Fields.Count);
        Assert.Collection(request.Fields,
            field => Assert.Equal(new KeyValuePair<string, string>("案件編號", application.CaseNumber), field),
            field => Assert.Equal(new KeyValuePair<string, string>("申請組織", application.OrganizationName), field));
        Assert.Equal(RejectionReasons, request.RejectReasons);
        string displayedContent = string.Join("\n", new[] { request.Title }
            .Concat(request.Fields.SelectMany(field => new[] { field.Key, field.Value }))
            .Concat(request.RejectReasons));
        Assert.DoesNotContain("合成聯絡人", displayedContent, StringComparison.Ordinal);
        Assert.DoesNotContain("0900000000", displayedContent, StringComparison.Ordinal);
        Assert.DoesNotContain("reviewer@example.invalid", displayedContent, StringComparison.Ordinal);
        Assert.DoesNotContain("台北市合成地址", displayedContent, StringComparison.Ordinal);
        Assert.DoesNotContain("12345678", displayedContent, StringComparison.Ordinal);
        Assert.DoesNotContain("U11111111111111111111111111111111", displayedContent, StringComparison.Ordinal);
    }

    /// <summary>不允許其他產品的案件被投影到好牧人平台審核用途。</summary>
    [Fact]
    public void Build_WrongProduct_RejectsBeforePublishing()
    {
        var application = CreateApplication(ApplicationStatus.UnderReview, "v7", "GoodButler");

        Assert.Throws<InvalidOperationException>(() =>
            ReviewFlexBuilder.Build(application, Guid.NewGuid(), RejectionReasons, TimeSpan.FromHours(48)));
    }

    /// <summary>不允許空平台範圍、未持久化版本或非待審案件形成 F9 token／卡片候選。</summary>
    [Theory]
    [InlineData(true, ApplicationStatus.UnderReview, "v1")]
    [InlineData(false, ApplicationStatus.Rejected, "v1")]
    [InlineData(false, ApplicationStatus.UnderReview, null)]
    public void Build_InvalidScopeOrApplication_RejectsBeforePublishing(bool emptyPlatform,
        ApplicationStatus status, string? version)
    {
        var application = CreateApplication(status, version);
        Guid platformTenantId = emptyPlatform ? Guid.Empty : Guid.NewGuid();

        Assert.Throws<InvalidOperationException>(() =>
            ReviewFlexBuilder.Build(application, platformTenantId, ["資料不足"], TimeSpan.FromHours(48)));
    }

    /// <summary>建立包含足以偵測個資洩漏的合成申請，時間及識別僅屬此測試案例。</summary>
    private static TenantApplication CreateApplication(ApplicationStatus status, string? version,
        string product = "GoodShepherd2", Guid? id = null, Guid? correlationId = null)
    {
        const string caseNumber = "GS-2026-0007";
        return new TenantApplication(id ?? Guid.NewGuid(), product, correlationId ?? Guid.NewGuid(), caseNumber,
            "合成教會", "台北市合成地址", 120, "12345678", null, "合成聯絡人", "0900000000",
            "reviewer@example.invalid", "U11111111111111111111111111111111", status,
            new VerificationChecklist(), new ApplicationConsent("v1", new DateTime(2026, 12, 4, 2, 0, 0, DateTimeKind.Utc)),
            OpenGuard.Create(status, caseNumber, "12345678", null), version, reviewVersion: 7);
    }
}
