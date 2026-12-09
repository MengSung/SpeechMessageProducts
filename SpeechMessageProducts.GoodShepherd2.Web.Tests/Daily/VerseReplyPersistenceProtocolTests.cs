/*
檔案整體說明
目的與定位：保護 G2-1 經文歷史與原 Webhook 收據的離線協議，明確區分 Contact 最近歷史和每事件重播記錄。
主要功能與流程：使用合成固定 scope、Channel、Contact、OperationId、候選 ID 與 UTC 時鐘，驗證先核對原收據、
再以最近十節挑選、更新歷史並原子建立事件收據的契約；同時覆蓋隔離、候選重複、無候選及未知提交後唯讀對帳。
使用邊界與維護：測試只執行純協議，不使用 D365 欄位、Active key、SDK、LINE、外部資料或持久連線。每個 fixture
由單一測試擁有且只保存有限純值。未知結果只能由原事件收據讀回確認，不重送寫入。測試通過不代表 D365 schema 已核定。
*/
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>離線驗證原事件收據優先、Contact 歷史更新及雙目標識別的協議契約。</summary>
public sealed class VerseReplyPersistenceProtocolTests
{
    /// <summary>較新操作已推進 Contact 歷史時，舊事件仍從自己的收據取回原選擇。</summary>
    [Fact]
    public void Plan_OriginalReceiptWinsAfterHistoryHasAdvanced()
    {
        var fixture = new Fixture();
        var original = fixture.Receipt(fixture.OperationId, VerseReplySelectionStatus.Selected, fixture.Candidates[10]);
        var laterHistory = fixture.History([fixture.Candidates[11], fixture.Candidates[12]], "18");

        var plan = VerseReplyPersistenceProtocol.Plan(fixture.Scope, fixture.ChannelId, fixture.ContactId,
            fixture.OperationId, fixture.UtcNow, fixture.Candidates, laterHistory, original);

        Assert.Same(original, plan.ReceiptToCommit);
        Assert.True(plan.IsReplay);
        Assert.Null(plan.NextHistory);
        Assert.False(plan.MustCommitAtomically);
    }

    /// <summary>新操作排除本人最近十節，保留最多十筆並要求歷史 CAS 與收據建立同交易。</summary>
    [Fact]
    public void Plan_NewOperationExcludesRecentAndRequiresAtomicHistoryAndReceipt()
    {
        var fixture = new Fixture();
        var history = fixture.History(fixture.Candidates.Take(10).ToArray(), "17");

        var plan = VerseReplyPersistenceProtocol.Plan(fixture.Scope, fixture.ChannelId, fixture.ContactId,
            fixture.OperationId, fixture.UtcNow, fixture.Candidates, history, null);

        Assert.False(plan.IsReplay);
        Assert.NotNull(plan.ReceiptToCommit);
        Assert.Equal(fixture.Scope, plan.ReceiptToCommit!.Scope);
        Assert.Equal(fixture.ChannelId, plan.ReceiptToCommit.ChannelId);
        Assert.Equal(fixture.ContactId, plan.ReceiptToCommit.ContactId);
        Assert.Equal(fixture.OperationId, plan.ReceiptToCommit.OperationId);
        Assert.Equal(TimeSpan.Zero, plan.ReceiptToCommit.SelectedAtUtc.Offset);
        Assert.Equal(10, plan.NextHistory!.RecentVerseIds.Count);
        var selectedVerseId = plan.ReceiptToCommit.VerseId!.Value;
        Assert.DoesNotContain(fixture.Candidates.Take(10), id => id == selectedVerseId);
        Assert.DoesNotContain(plan.NextHistory.RecentVerseIds, id => id == fixture.Candidates[0]);
        Assert.All(fixture.Candidates.Skip(1).Take(9), id => Assert.Contains(id, plan.NextHistory.RecentVerseIds));
        Assert.Contains(selectedVerseId, plan.NextHistory.RecentVerseIds);
        Assert.Equal("17", plan.ExpectedHistoryRowVersion);
        Assert.True(plan.MustCommitAtomically);
    }

    /// <summary>原收據任何主體、教會或 Channel 不一致都拒絕，禁止跨範圍重播。</summary>
    [Theory]
    [InlineData("channel")]
    [InlineData("contact")]
    [InlineData("church")]
    [InlineData("operation")]
    public void Plan_MismatchedReceiptScopeFailsClosed(string mismatch)
    {
        var fixture = new Fixture();
        var receipt = fixture.Receipt(fixture.OperationId, VerseReplySelectionStatus.Selected, fixture.Candidates[10]);
        receipt = mismatch switch
        {
            "channel" => receipt with { ChannelId = "other-channel" },
            "contact" => receipt with { ContactId = Guid.NewGuid() },
            "church" => receipt with { Scope = new AttendanceScope(fixture.Scope.OrganizationId, Guid.NewGuid()) },
            _ => receipt with { OperationId = Guid.NewGuid() }
        };

        Assert.Throws<InvalidOperationException>(() => VerseReplyPersistenceProtocol.Plan(fixture.Scope,
            fixture.ChannelId, fixture.ContactId, fixture.OperationId, fixture.UtcNow, fixture.Candidates,
            fixture.History([], "19"), receipt));
    }

    /// <summary>既有歷史的 scope、Contact 或 RowVersion 缺失時不產生任何交易候選。</summary>
    [Theory]
    [InlineData("church")]
    [InlineData("contact")]
    [InlineData("version")]
    public void Plan_MismatchedHistoryFailsClosed(string mismatch)
    {
        var fixture = new Fixture();
        var history = mismatch switch
        {
            "church" => new VerseHistorySnapshot(new AttendanceScope(fixture.Scope.OrganizationId, Guid.NewGuid()),
                fixture.ContactId, [], Guid.NewGuid(), "21"),
            "contact" => new VerseHistorySnapshot(fixture.Scope, Guid.NewGuid(), [], Guid.NewGuid(), "21"),
            _ => new VerseHistorySnapshot(fixture.Scope, fixture.ContactId, [], null, null)
        };

        Assert.Throws<InvalidOperationException>(() => VerseReplyPersistenceProtocol.Plan(fixture.Scope,
            fixture.ChannelId, fixture.ContactId, fixture.OperationId, fixture.UtcNow, fixture.Candidates,
            history, null));
    }

    /// <summary>沒有可用經文時不造收據或虛構歷史更新，已用盡結果仍可正常回覆簽到。</summary>
    [Fact]
    public void Plan_AllCandidatesRecentProducesNoWrite()
    {
        var fixture = new Fixture();
        var exhaustedCandidates = fixture.Candidates.Take(10).ToArray();
        var history = fixture.History(exhaustedCandidates, "20");

        var plan = VerseReplyPersistenceProtocol.Plan(fixture.Scope, fixture.ChannelId, fixture.ContactId,
            fixture.OperationId, fixture.UtcNow, exhaustedCandidates, history, null);

        Assert.Equal(VerseReplySelectionStatus.NoVerseAvailable, plan.ReceiptToCommit!.Status);
        Assert.Null(plan.ReceiptToCommit.VerseId);
        Assert.Null(plan.NextHistory);
        Assert.True(plan.MustCommitAtomically);
    }

    /// <summary>未核定發布讀回時能力 DTO 固定 fail closed，阻斷原因不含任何資料列內容。</summary>
    [Fact]
    public void SchemaReadiness_RemainsClosedUntilAuthorityConfirmsPublishedContract()
    {
        Assert.False(VerseReplySchemaReadiness.AwaitingAuthority.IsReady);
        Assert.Single(VerseReplySchemaReadiness.AwaitingAuthority.Blockers);
    }

    /// <summary>未知交易結果只用原鍵讀回逐欄比對；不符合時維持未知，不建議重送。</summary>
    [Fact]
    public void ResolveUnknownCommit_RequiresExactOriginalReceiptReadback()
    {
        var fixture = new Fixture();
        var intended = fixture.Receipt(fixture.OperationId, VerseReplySelectionStatus.Selected, fixture.Candidates[10]);

        Assert.Equal(VerseReplyUnknownCommitResolution.Confirmed,
            VerseReplyPersistenceProtocol.ResolveUnknownCommit(intended, intended));
        Assert.Equal(VerseReplyUnknownCommitResolution.Unresolved,
            VerseReplyPersistenceProtocol.ResolveUnknownCommit(intended, null));
        Assert.Equal(VerseReplyUnknownCommitResolution.Unresolved,
            VerseReplyPersistenceProtocol.ResolveUnknownCommit(intended, intended with { VerseId = Guid.NewGuid() }));
    }

    /// <summary>原事件操作鍵只依固定組織、Channel 與 WebhookEventId，會員目前綁定變更不會改鍵。</summary>
    [Fact]
    public void CreateOperationId_IsStableAcrossContactChanges()
    {
        var fixture = new Fixture();
        var originalContact = Guid.NewGuid();
        var changedContact = Guid.NewGuid();
        var first = VerseReplyPersistenceProtocol.CreateOperationId(fixture.Scope.OrganizationId,
            fixture.ChannelId, fixture.EventId);
        var afterBindingChange = VerseReplyPersistenceProtocol.CreateOperationId(fixture.Scope.OrganizationId,
            fixture.ChannelId, fixture.EventId);

        Assert.NotEqual(originalContact, changedContact);
        Assert.Equal(first, afterBindingChange);
    }

    /// <summary>無可用候選也是原事件收據終態，歷史之後改變仍重播原空結果。</summary>
    [Fact]
    public void Plan_NoVerseAvailableIsPersistedAsReplayableTerminalReceipt()
    {
        var fixture = new Fixture();
        var candidates = fixture.Candidates.Take(10).ToArray();
        var history = fixture.History(candidates, "22");
        var first = VerseReplyPersistenceProtocol.Plan(fixture.Scope, fixture.ChannelId, fixture.ContactId,
            fixture.OperationId, fixture.UtcNow, candidates, history, null);

        var replay = VerseReplyPersistenceProtocol.Plan(fixture.Scope, fixture.ChannelId, fixture.ContactId,
            fixture.OperationId, fixture.UtcNow.AddMinutes(1), fixture.Candidates, null, first.ReceiptToCommit);

        Assert.Equal(VerseReplySelectionStatus.NoVerseAvailable, first.ReceiptToCommit!.Status);
        Assert.Null(first.ReceiptToCommit.VerseId);
        Assert.True(first.MustCommitAtomically);
        Assert.True(replay.IsReplay);
        Assert.Same(first.ReceiptToCommit, replay.ReceiptToCommit);
        Assert.Null(replay.NextHistory);
    }

    /// <summary>每案使用不共享的 scope、Channel、Contact 和十二個互異正式經文 ID。</summary>
    private sealed class Fixture
    {
        internal AttendanceScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid());
        internal string ChannelId { get; } = "channel-fixture";
        internal Guid ContactId { get; } = Guid.NewGuid();
        internal Guid OperationId { get; } = Guid.NewGuid();
        internal string EventId { get; } = Guid.NewGuid().ToString("N");
        internal DateTimeOffset UtcNow { get; } = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        internal Guid[] Candidates { get; } = Enumerable.Range(0, 13).Select(_ => Guid.NewGuid()).ToArray();

        /// <summary>建立只有本案例持有的歷史快照。</summary>
        internal VerseHistorySnapshot History(IReadOnlyList<Guid> recent, string? version) =>
            new(Scope, ContactId, recent, version is null ? null : Guid.NewGuid(), version);

        /// <summary>建立原操作已保存的完整合成收據。</summary>
        internal VerseReplyReceipt Receipt(Guid operationId, VerseReplySelectionStatus status, Guid? verseId) =>
            new(Scope, ChannelId, ContactId, operationId, status, verseId, UtcNow);
    }
}
