/*
 * 檔案整體說明
 * 目的與定位：驗證 F9 的好牧人平台案件、T00 與教會互斥邊界。
 * 主要功能與流程：每案使用獨立的合成 SDK，交付平台 account、案件或 Contact，透過實際 policy 檢查版本與來源。
 * 使用邊界與維護：所有值屬單次測試，SDK 替身無外部資源、共享候選或背景工作。F8 及實機驗證在其他對應邊界執行。
 * 失敗與驗證：錯 Channel、無效 T00 設定、外教會 Contact 與過期建卡版本均不能進入決定，並驗證正確範圍仍可建立及解析。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>驗證固定平台帳戶的 F9 嚴格查詢及案件版本。</summary>
public sealed class PlatformApprovalScopePolicyTests
{
    private const string Channel = "1234";
    private const string User = "U00000000000000000000000000000000";
    private const string CaseEntity = "new_tenantapplication";
    private const string Product = "GoodShepherd2";

    /// <summary>外部 Channel 與 Contact 不得取得平台身分。相符時保留正式 Contact 與固定產品範圍。</summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task Resolve_OnlyFixedPlatformChannelAndContact(bool wrongChannel, bool wrongContact, bool allowed)
    {
        var fixture = new Fixture(wrongContact);

        Actor? actor = await fixture.Policy.ResolvePlatformActorAsync(fixture.Sdk.Object, fixture.PlatformId,
            "tenantapplication_v2", CaseEntity, fixture.Case.Id, wrongChannel ? "5678" : Channel, User, CancellationToken.None);

        Assert.Equal(allowed ? new Actor(fixture.Contact.Id, fixture.PlatformId, Product) : null, actor);
        if (wrongChannel) Assert.Empty(fixture.Sdk.Invocations);
    }

    /// <summary>當案只可使用建卡版本，且外教會來源不會轉到平台授權。</summary>
    [Theory]
    [InlineData("tenantapplication_v2", false, true)]
    [InlineData("tenantapplication_v1", false, false)]
    [InlineData("tenantapplication_v2", true, false)]
    public async Task Validate_RequiresAuthoritativeBuildVersion(string type, bool churchActor, bool allowed)
    {
        var fixture = new Fixture();
        var actor = new Actor(fixture.Contact.Id, churchActor ? Guid.NewGuid() : fixture.PlatformId, Product);
        var request = new ApprovalRequest(type, actor.TenantId, CaseEntity, fixture.Case.Id, "測試", [],
            [], TimeSpan.FromHours(1), GoodShepherd2OnboardingFeatures.Review);

        Assert.Equal(allowed, await fixture.Policy.ValidatePlatformCreateAsync(fixture.Sdk.Object, request, CancellationToken.None));
        Assert.Equal(allowed, await fixture.Policy.ValidatePlatformDecisionAsync(fixture.Sdk.Object,
            fixture.PlatformId, type, CaseEntity, fixture.Case.Id, actor, CancellationToken.None));
    }

    /// <summary>無效平台設定仍識別原帳戶為平台，三個入口均須在讀取資料前拒絕，避免落入教會行為。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("T00")]
    public async Task InvalidConfiguredChannel_BlocksPlatformApprovalBeforeSdk(string configuredChannel)
    {
        var fixture = new Fixture();
        var policy = new PlatformApprovalScopePolicy(fixture.PlatformId, configuredChannel);
        const string reviewType = "tenantapplication_v2";
        var request = new ApprovalRequest(reviewType, fixture.PlatformId, CaseEntity, fixture.Case.Id, "測試", [],
            [], TimeSpan.FromHours(1), GoodShepherd2OnboardingFeatures.Review);
        var actor = new Actor(fixture.Contact.Id, fixture.PlatformId, Product);

        Assert.True(policy.IsPlatformTenant(fixture.PlatformId));
        Assert.False(await policy.ValidatePlatformCreateAsync(fixture.Sdk.Object, request, CancellationToken.None));
        Assert.Null(await policy.ResolvePlatformActorAsync(fixture.Sdk.Object, fixture.PlatformId, reviewType,
            CaseEntity, fixture.Case.Id, configuredChannel, User, CancellationToken.None));
        Assert.False(await policy.ValidatePlatformDecisionAsync(fixture.Sdk.Object, fixture.PlatformId,
            reviewType, CaseEntity, fixture.Case.Id, actor, CancellationToken.None));
        Assert.Empty(fixture.Sdk.Invocations);
    }

    /// <summary>只在測試案例存續的權威資料形狀，Contact 可注入錯 lookup。</summary>
    private sealed class Fixture
    {
        /// <summary>固定測試平台 account 正式識別。</summary>
        internal Guid PlatformId { get; } = Guid.NewGuid();

        /// <summary>本次合成操作借用的 SDK。</summary>
        internal Mock<IOrganizationService> Sdk { get; } = new(MockBehavior.Strict);

        /// <summary>唯一測試案件，建卡版本固定為二。</summary>
        internal Entity Case { get; } = new(CaseEntity, Guid.NewGuid())
        {
            ["statecode"] = new OptionSetValue(0), ["new_product"] = Product,
            ["new_reviewversion"] = 2, ["new_appstatus"] = new OptionSetValue(100000001)
        };

        /// <summary>測試 Webhook 來源的唯一 Contact 候選。</summary>
        internal Entity Contact { get; }

        /// <summary>執行測試的實際產品 policy。</summary>
        internal PlatformApprovalScopePolicy Policy { get; }

        /// <summary>組裝獨立的 SDK 回傳列及固定識別，避免權限或資料跨案例。</summary>
        internal Fixture(bool wrongContact = false)
        {
            Contact = new Entity("contact", Guid.NewGuid())
            {
                ["statecode"] = new OptionSetValue(0), ["new_lineid"] = User,
                ["parentcustomerid"] = new EntityReference("account", wrongContact ? Guid.NewGuid() : PlatformId)
            };
            var account = new Entity("account", PlatformId)
            {
                ["statecode"] = new OptionSetValue(0), ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001)
            };
            Sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == CaseEntity)))
                .Returns(new EntityCollection([Case]));
            Sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "contact")))
                .Returns(new EntityCollection([Contact]));
            Sdk.Setup(x => x.Retrieve("account", PlatformId, It.IsAny<ColumnSet>())).Returns(account);
            Sdk.Setup(x => x.Retrieve("contact", Contact.Id, It.IsAny<ColumnSet>())).Returns(Contact);
            Policy = new PlatformApprovalScopePolicy(PlatformId, Channel);
        }
    }
}
