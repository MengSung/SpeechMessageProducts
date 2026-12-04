/*
 * 檔案整體說明
 * 目的與定位：驗證 F5 平台開通案件的整批收件人邊界，保護申請人、平台運營及教會資料隔離。
 * 主要功能與流程：以獨立合成 SDK 回傳目前案件與 Contact，受控 F8 替身僅允許指定的營運 Contact。
 * 使用邊界與維護：資料、取消來源與租約替身皆屬單次案例。案例完整等待驗證並確認 SDK 租約先歸還，F8 才能借用下一個連線。
 * 失敗與驗證：注入無效平台或 T00 設定、外教會 Contact、其他案件、F8 拒絕、SDK 逾時及歸還租約時取消。多重故障須保留原始逾時或原取消權杖，只有歸還失敗時停止驗權。診斷輸出關閉並由測試結束時排空。初次發卡另驗完整且有界的候選、重複身分，以及 F8 允許後的穩定排序。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護固定 T00 開通通知只能發給案件申請人或營運審核者。</summary>
public sealed class PlatformReviewRecipientsTests : IAsyncLifetime, IAsyncDisposable
{
    private const string Channel = "1234";
    private const string Applicant = "U00000000000000000000000000000000";
    private const string Operator = "U11111111111111111111111111111111";
    private readonly ExceptionDiagnostics diagnostics = new(
        Path.Combine(Path.GetTempPath(), "gs2-platform-recipients-" + Guid.NewGuid().ToString("N")),
        outputOptions: new(false, false));

    /// <summary>案例的診斷 owner 已建立，測試不啟動日誌或 LINE 輸出。</summary>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>每個案例等待自己的診斷資源完整釋放，沒有跨案例共享狀態。</summary>
    public ValueTask DisposeAsync() => diagnostics.DisposeAsync();

    /// <summary>xUnit 在案例結束時等候同一條診斷清理路徑。</summary>
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    /// <summary>權威案件申請人和 F8 營運人可同批通過，權限撤銷則整批拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlatformRecipient_OnlyRosterOrCaseApplicant(bool rosterAllows)
    {
        var fixture = new Fixture(diagnostics, rosterAllows: rosterAllows);
        bool allowed = await fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant, Operator]);

        Assert.Equal(rosterAllows, allowed);
        fixture.Roster.Verify(x => x.IsOperatorAsync(fixture.ContactId, CancellationToken.None), Times.Once);
        fixture.Lease.Verify(x => x.Dispose(), Times.Once);
    }

    /// <summary>外教會 Contact 不能透過平台範圍取得 F8 驗權或被納入平台收件名單。</summary>
    [Fact]
    public async Task Platform_CannotTargetChurchMember()
    {
        var fixture = new Fixture(diagnostics, foreignContact: true);

        Assert.False(await fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant, Operator]));
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>以外教會 account 呼叫平台驗證時，在查詢之前拒絕。</summary>
    [Fact]
    public async Task Church_CannotUsePlatformScope()
    {
        var fixture = new Fixture(diagnostics);

        Assert.False(await fixture.VerifyAsync(Guid.NewGuid(), fixture.CaseId, [Applicant]));
        Assert.Empty(fixture.Sdk.Invocations);
        Assert.Empty(fixture.Manager.Invocations);
    }

    /// <summary>呼叫端值即使等於無效的 Host 頻道設定，也不能讀取案件或借用 SDK。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("T00")]
    public async Task PlatformRecipient_InvalidConfiguredChannelRejectsBeforeBorrowingLease(string configuredChannel)
    {
        var fixture = new Fixture(diagnostics);
        var checks = new PlatformReviewRecipients(fixture.Platform, configuredChannel, fixture.Manager.Object, diagnostics);

        Assert.False(await checks.AreAuthorizedAsync(fixture.Roster.Object, fixture.Platform,
            configuredChannel, fixture.CaseId, [Applicant], CancellationToken.None));
        Assert.Empty(fixture.Manager.Invocations);
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>帳戶撤銷測試標記、停用或回傳錯誤帳戶時，連本案申請人也不得進入推播名單。</summary>
    [Theory]
    [InlineData(0, 100000000, true)]
    [InlineData(1, 100000001, true)]
    [InlineData(0, 100000001, false)]
    public async Task PlatformRecipient_IneligiblePlatformRejectsBeforeReadingApplication(int state, int testFlag, bool sameAccount)
    {
        var fixture = new Fixture(diagnostics);
        fixture.SetPlatformAccount(state, testFlag, sameAccount);

        Assert.False(await fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant]));
        fixture.Sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>SDK 意外回傳其他案件時，申請人相同也不能代替正式案件核對。</summary>
    [Fact]
    public async Task PlatformRecipient_DifferentApplicationIsRejected()
    {
        var fixture = new Fixture(diagnostics);

        Assert.False(await fixture.VerifyAsync(fixture.Platform, Guid.NewGuid(), [Applicant]));
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>SDK 查詢逾時應淘汰並歸還原租約，不進入第二階段 F8 查核。</summary>
    [Fact]
    public async Task PlatformRecipient_SdkTimeoutFaultsAndReleasesLease()
    {
        var fixture = new Fixture(diagnostics);
        var failure = new TimeoutException("Synthetic platform case lookup timeout.");
        fixture.Sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Throws(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() =>
            fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant, Operator])));
        fixture.Lease.Verify(x => x.MarkFaulted(), Times.Once);
        fixture.Lease.Verify(x => x.Dispose(), Times.Once);
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>查詢先失敗時，故障標記及歸還即使都拋錯，也要各嘗試一次並保留原始逾時。</summary>
    [Fact]
    public async Task PlatformRecipient_SecondaryLeaseFailuresPreserveTimeout()
    {
        var fixture = new Fixture(diagnostics);
        var failure = new TimeoutException("Synthetic platform case lookup timeout.");
        fixture.Sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Throws(failure);
        var calls = new List<string>();
        fixture.Lease.Setup(x => x.MarkFaulted()).Callback(() =>
        {
            calls.Add("fault");
            throw new InvalidOperationException("Synthetic platform lease eviction failure.");
        });
        fixture.Lease.Setup(x => x.Dispose()).Callback(() =>
        {
            calls.Add("release");
            throw new InvalidOperationException("Synthetic platform lease release failure.");
        });

        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() =>
            fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant, Operator])));
        Assert.Collection(calls, call => Assert.Equal("fault", call), call => Assert.Equal("release", call));
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>已確認呼叫端取消時仍歸還租約，清理故障不得覆蓋原取消權杖或造成 F8 查核。</summary>
    [Fact]
    public async Task PlatformRecipient_ReleaseFailurePreservesCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture(diagnostics);
        fixture.Manager.Setup(x => x.Acquire(cancellation.Token)).Returns(fixture.Lease.Object);
        fixture.Sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Callback(cancellation.Cancel)
            .Returns(new EntityCollection());
        fixture.Lease.Setup(x => x.Dispose()).Throws(new InvalidOperationException("Synthetic platform lease release failure."));

        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant, Operator], cancellation.Token));
        Assert.Equal(cancellation.Token, cancelled.CancellationToken);
        fixture.Lease.Verify(x => x.MarkFaulted(), Times.Never);
        fixture.Lease.Verify(x => x.Dispose(), Times.Once);
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>讀取成功但租約無法歸還時拒絕發布結果，且不進入須借另一個租約的 F8。</summary>
    [Fact]
    public async Task PlatformRecipient_ReleaseFailureAloneBlocksRoster()
    {
        var fixture = new Fixture(diagnostics);
        var failure = new InvalidOperationException("Synthetic platform lease release failure.");
        fixture.Lease.Setup(x => x.Dispose()).Throws(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant, Operator])));
        fixture.Lease.Verify(x => x.MarkFaulted(), Times.Never);
        fixture.Lease.Verify(x => x.Dispose(), Times.Once);
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>在 SDK 歸還租約時取消，必須保留取消結果且不得呼叫 F8 或淘汰已正常歸還的連線。</summary>
    [Fact]
    public async Task PlatformRecipient_CancelledAfterLeaseReleaseDoesNotEnterRoster()
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture(diagnostics);
        fixture.Manager.Setup(x => x.Acquire(cancellation.Token)).Returns(fixture.Lease.Object);
        fixture.Lease.Setup(x => x.Dispose()).Callback(cancellation.Cancel);
        fixture.Roster.Setup(x => x.IsOperatorAsync(fixture.ContactId, cancellation.Token)).ReturnsAsync(true);

        OperationCanceledException cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.VerifyAsync(fixture.Platform, fixture.CaseId, [Applicant, Operator], cancellation.Token));

        Assert.Equal(cancellation.Token, cancelled.CancellationToken);
        fixture.Lease.Verify(x => x.Dispose(), Times.Once);
        fixture.Lease.Verify(x => x.MarkFaulted(), Times.Never);
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>初次發卡只取得即時 F8 允許的收件人，即使 SDK 回傳順序不同也保持固定名單次序。</summary>
    [Fact]
    public async Task InitialCard_OnlyListsAuthorizedOperatorsInStableOrder()
    {
        var fixture = new Fixture(diagnostics);
        const string lowerUser = "U0123456789abcdef0123456789abcdef";
        const string revokedUser = "Uffffffffffffffffffffffffffffffff";
        Guid lowerContact = Guid.NewGuid();
        Guid revokedContact = Guid.NewGuid();
        fixture.SetOperatorCandidates([
            fixture.PlatformContact(fixture.ContactId, Operator),
            fixture.PlatformContact(revokedContact, revokedUser),
            fixture.PlatformContact(lowerContact, lowerUser)
        ]);
        fixture.AllowOperator(lowerContact, true);
        fixture.AllowOperator(revokedContact, false);

        var actual = await fixture.ListOperatorsAsync();

        Assert.Equal(new[] { lowerUser, Operator }, actual);
        fixture.Lease.Verify(x => x.Dispose(), Times.Once);
        Assert.Equal(3, fixture.Roster.Invocations.Count);
    }

    /// <summary>以重複 LINE ID、外教會、分頁及超限注入不完整資料。任何一項均在 F8 前停止整批。</summary>
    [Theory]
    [InlineData("duplicate-line")]
    [InlineData("duplicate-contact")]
    [InlineData("foreign")]
    [InlineData("paged")]
    [InlineData("over-limit")]
    public async Task InitialCard_RejectsAmbiguousOrIncompleteCandidates(string fault)
    {
        var fixture = new Fixture(diagnostics);
        var first = fixture.PlatformContact(fixture.ContactId, Operator);
        Entity[] rows = fault switch
        {
            "duplicate-line" => [first, fixture.PlatformContact(Guid.NewGuid(), Operator)],
            "duplicate-contact" => [first, fixture.PlatformContact(fixture.ContactId, Applicant)],
            "foreign" => [first, fixture.PlatformContact(Guid.NewGuid(), Applicant, Guid.NewGuid())],
            "over-limit" => Enumerable.Range(0, 65)
                .Select(index => fixture.PlatformContact(Guid.NewGuid(), $"U{index:x32}")).ToArray(),
            _ => [first]
        };
        fixture.SetOperatorCandidates(rows, moreRecords: fault == "paged");

        await Assert.ThrowsAsync<InvalidOperationException>(fixture.ListOperatorsAsync);

        Assert.Empty(fixture.Roster.Invocations);
        fixture.Lease.Verify(x => x.Dispose(), Times.Once);
    }

    /// <summary>撤銷平台測試旗標時，查無可發卡的營運者，且不列舉 Contact。</summary>
    [Fact]
    public async Task InitialCard_NonTestPlatformDoesNotReadCandidates()
    {
        var fixture = new Fixture(diagnostics);
        fixture.SetPlatformAccount(0, 100000000, sameAccount: true);

        Assert.Empty(await fixture.ListOperatorsAsync());

        fixture.Sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        Assert.Empty(fixture.Roster.Invocations);
    }

    /// <summary>單次案例從固定組態與 SDK 取得收件人事實，沒有跨測試狀態。</summary>
    private sealed class Fixture
    {
        /// <summary>固定的測試平台 account。</summary>
        internal Guid Platform { get; } = Guid.NewGuid();
        /// <summary>權威案件正式 ID。</summary>
        internal Guid CaseId { get; } = Guid.NewGuid();
        /// <summary>平台營運 Contact 正式 ID。</summary>
        internal Guid ContactId { get; } = Guid.NewGuid();
        /// <summary>只支援本次權威資料回讀的 SDK。</summary>
        internal Mock<IOrganizationService> Sdk { get; } = new(MockBehavior.Strict);
        /// <summary>借出模擬單連線池的租約。</summary>
        internal Mock<IDataverseConnectionManager> Manager { get; } = new(MockBehavior.Strict);
        /// <summary>供測試確認 F8 查核前已完成 Dispose。</summary>
        internal Mock<IClientLease> Lease { get; } = new(MockBehavior.Strict);
        /// <summary>本次指定營運核准結果的 F8 邊界。</summary>
        internal Mock<IReviewOperatorRoster> Roster { get; } = new(MockBehavior.Strict);
        private readonly PlatformReviewRecipients checks;
        private bool released;

        /// <summary>允許測試注入外教會 lookup 或已撤銷的 F8 授權。</summary>
        internal Fixture(ExceptionDiagnostics diagnostics, bool foreignContact = false, bool rosterAllows = true)
        {
            Manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(Lease.Object);
            Lease.SetupGet(x => x.Service).Returns(Sdk.Object);
            Lease.Setup(x => x.MarkFaulted());
            Lease.Setup(x => x.Dispose()).Callback(() => released = true);
            SetPlatformAccount(0, 100000001, sameAccount: true);
            var application = new Entity("new_tenantapplication", CaseId)
            {
                ["statecode"] = new OptionSetValue(0), ["new_product"] = "GoodShepherd2",
                ["new_applicantlineid"] = Applicant
            };
            var contact = new Entity("contact", ContactId)
            {
                ["statecode"] = new OptionSetValue(0), ["new_lineid"] = Operator,
                ["parentcustomerid"] = new EntityReference("account", foreignContact ? Guid.NewGuid() : Platform)
            };
            Sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_tenantapplication")))
                .Returns(new EntityCollection([application]));
            Sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "contact")))
                .Returns(new EntityCollection([contact]));
            AllowOperator(ContactId, rosterAllows);
            checks = new PlatformReviewRecipients(Platform, Channel, Manager.Object, diagnostics);
        }

        /// <summary>只替換此案例的權威平台帳戶讀回，模擬部署設定仍存在但平台資格已變動。</summary>
        internal void SetPlatformAccount(int state, int testFlag, bool sameAccount)
        {
            var account = new Entity("account", sameAccount ? Platform : Guid.NewGuid())
            {
                ["statecode"] = new OptionSetValue(state),
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(testFlag)
            };
            Sdk.Setup(x => x.Retrieve("account", Platform, It.IsAny<ColumnSet>())).Returns(account);
        }

        /// <summary>以固定 Channel 執行實際收件人驗證，本案例只替換外部資料與角色來源。</summary>
        internal Task<bool> VerifyAsync(Guid tenantId, Guid caseId, IReadOnlyList<string> users,
            CancellationToken ct = default) =>
            checks.AreAuthorizedAsync(Roster.Object, tenantId, Channel, caseId, users, ct);

        /// <summary>初次發卡只從固定測試平台列舉，不提供任何呼叫端收件人。</summary>
        internal Task<IReadOnlyList<string>> ListOperatorsAsync() =>
            checks.ListOperatorsAsync(Roster.Object, CancellationToken.None);

        /// <summary>建立合成 Contact，可故意回傳外教會 lookup 驗證後端錯誤。</summary>
        internal Entity PlatformContact(Guid id, string userId, Guid? account = null) => new("contact", id)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_lineid"] = userId,
            ["parentcustomerid"] = new EntityReference("account", account ?? Platform)
        };

        /// <summary>擷取查詢並核對只讀取有上限的同平台有效 Contact 投影。</summary>
        internal void SetOperatorCandidates(Entity[] rows, bool moreRecords = false) =>
            Sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "contact")))
                .Returns((QueryExpression query) =>
                {
                    Assert.Equal(65, query.TopCount);
                    Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "parentcustomerid" &&
                        condition.Operator == ConditionOperator.Equal && Equals(Assert.Single(condition.Values), Platform));
                    Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_lineid" &&
                        condition.Operator == ConditionOperator.NotNull);
                    Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "statecode" &&
                        condition.Operator == ConditionOperator.Equal && Equals(Assert.Single(condition.Values), 0));
                    return new EntityCollection(rows) { MoreRecords = moreRecords };
                });

        /// <summary>每次 F8 查核先斷言合成 SDK 租約已歸還，避免雙租約競爭。</summary>
        internal void AllowOperator(Guid id, bool allowed) =>
            Roster.Setup(x => x.IsOperatorAsync(id, CancellationToken.None)).Returns(() =>
            {
                Assert.True(released);
                return Task.FromResult(allowed);
            });
    }
}
