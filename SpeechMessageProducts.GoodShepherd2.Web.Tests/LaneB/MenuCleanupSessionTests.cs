/*
檔案整體說明
目的與定位：驗證 G1-4 的 LINE 宮格清理，可由 F4 在取得容量作業及 Channel 閘門後執行。
主要功能與流程：以合成權威版本與本機 LINE 替身注入額度延期、外來別名、仍在使用、清單遺漏及刪除回覆遺失。
斷言只刪除同教會目標，保留已在同範圍完成交接的別名。外來別名或 Channel 預設指向原版時，連 C-053 解除都不得發起。
使用邊界與維護：測試資料單案擁有，無實機、憑證、背景工作或連線，替身所有工作在測試返回前完成。
*/
using System.Net;
using Line.Messaging;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以有狀態合成 LINE 帳檢查逐張刪除、保留外部資源及重入的實際效果。</summary>
public sealed class MenuCleanupSessionTests
{
    /// <summary>只讀回兩筆宮格但容量帳仍占三張時拒絕，避免刪除部分資源後歸還整組額度。</summary>
    [Fact]
    public async Task MenuCleanup_RequiresExactReservedQuantityBeforeProviderIo()
    {
        var fixture = new Fixture();
        await using var session = fixture.Open();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAndConfirmAsync(fixture.Rate, 3, default));
        fixture.Budget.VerifyNoOtherCalls();
        fixture.Line.VerifyNoOtherCalls();
        Assert.False(fixture.Cleaned);
        Assert.Empty(fixture.Deleted);
    }

    /// <summary>第一次已刪一張後延期，只有剩餘宮格在下一次耗用額度。共用預設與外教會宮格保留。</summary>
    [Fact]
    public async Task MenuCleanup_ResumesWithoutChargingAlreadyDeletedMenus()
    {
        var fixture = new Fixture();
        fixture.Budget.SetupSequence(x => x.TryAcquireAsync("GoodShepherd2", fixture.Channel.ToString("N"),
            "richmenu-delete", CancellationToken.None)).ReturnsAsync(true).ReturnsAsync(false).ReturnsAsync(true);

        await using (var first = fixture.Open())
            Assert.False(await first.DeleteAndConfirmAsync(fixture.Rate, 2, default));
        Assert.False(fixture.Cleaned);
        Assert.Equal("richmenu-old-a", Assert.Single(fixture.Deleted));

        await using (var retry = fixture.Open())
            Assert.True(await retry.DeleteAndConfirmAsync(fixture.Rate, 2, default));
        Assert.Collection(fixture.Deleted, id => Assert.Equal("richmenu-old-a", id), id => Assert.Equal("richmenu-old-b", id));
        Assert.True(fixture.Cleaned);
        Assert.Equal("richmenu-shared", Assert.Single(fixture.Menus));
        Assert.Equal("richmenu-shared", fixture.Aliases["m0"]);
        Assert.False(fixture.Aliases.ContainsKey("g201-staff-a"));
    }

    /// <summary>已發生刪除但回覆遺失，原錯保留。下一工作重讀 LINE 後只刪仍存在的宮格。</summary>
    [Fact]
    public async Task MenuCleanup_RecoversUnknownDeleteFromReadback()
    {
        var fixture = new Fixture { LoseFirstDeleteResponse = true };
        fixture.Budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", fixture.Channel.ToString("N"),
            "richmenu-delete", CancellationToken.None)).ReturnsAsync(true);
        await using (var first = fixture.Open())
            await Assert.ThrowsAsync<TimeoutException>(() => first.DeleteAndConfirmAsync(fixture.Rate, 2, default));
        Assert.False(fixture.Cleaned);
        await using (var retry = fixture.Open())
            Assert.True(await retry.DeleteAndConfirmAsync(fixture.Rate, 2, default));
        Assert.Collection(fixture.Deleted, id => Assert.Equal("richmenu-old-a", id), id => Assert.Equal("richmenu-old-b", id));
        fixture.Budget.Verify(x => x.TryAcquireAsync("GoodShepherd2", fixture.Channel.ToString("N"),
            "richmenu-delete", CancellationToken.None), Times.Exactly(2));
    }

    /// <summary>宮格未出現在清單仍須依正式 ID 查證，查到存在時仍占容量並必須刪除。</summary>
    [Fact]
    public async Task MenuCleanup_ListOmissionDoesNotProveDeletion()
    {
        var fixture = new Fixture { HiddenFromList = "richmenu-old-a" };
        fixture.Budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", fixture.Channel.ToString("N"),
            "richmenu-delete", CancellationToken.None)).ReturnsAsync(true);
        await using var session = fixture.Open();
        Assert.True(await session.DeleteAndConfirmAsync(fixture.Rate, 2, default));
        Assert.Contains("richmenu-old-a", fixture.Deleted);
        fixture.Line.Verify(x => x.GetRichMenuAsync("richmenu-old-a"), Times.AtLeast(2));
    }

    /// <summary>單筆讀回逾時不能當成不存在，應保留原始錯誤及所有目標。</summary>
    [Fact]
    public async Task MenuCleanup_UnknownIndividualReadPreservesCapacity()
    {
        var fixture = new Fixture
        {
            HiddenFromList = "richmenu-old-a",
            LookupFailure = new TimeoutException("合成讀回逾時")
        };
        await using var session = fixture.Open();
        Assert.Same(fixture.LookupFailure,
            await Assert.ThrowsAsync<TimeoutException>(() => session.DeleteAndConfirmAsync(fixture.Rate, 2, default)));
        Assert.Empty(fixture.Deleted);
        Assert.False(fixture.Cleaned);
    }

    /// <summary>發現仍有權威會員引用、舊版改為 Channel 預設或 alias 指向不屬本次的資源時停止。</summary>
    [Theory]
    [InlineData("member")]
    [InlineData("default")]
    [InlineData("foreign-alias")]
    [InlineData("changed-alias")]
    public async Task MenuCleanup_RejectsReferencedOrUnexpectedTargets(string scenario)
    {
        var fixture = new Fixture();
        if (scenario == "member") fixture.MemberReference = true;
        if (scenario == "default") fixture.DefaultMenu = "richmenu-old-b";
        if (scenario == "foreign-alias") fixture.Aliases.Add("g202-foreign", "richmenu-old-b");
        if (scenario == "changed-alias") fixture.Aliases["g201-staff-a"] = "richmenu-shared";

        await using var session = fixture.Open();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAndConfirmAsync(fixture.Rate, 2, default));
        Assert.Empty(fixture.Deleted);
        Assert.False(fixture.Cleaned);
        fixture.Line.Verify(x => x.DeleteRichMenuAliasAsync(It.IsAny<string>()), Times.Never);
        Assert.Equal(scenario == "member" ? 1 : 0, fixture.ReferenceChecks);
    }

    /// <summary>盤點後別名轉向共用宮格時，刪除前的單筆讀回必須阻止刪除該別名及舊宮格。</summary>
    [Fact]
    public async Task MenuCleanup_RechecksAliasOwnershipImmediatelyBeforeDeletion()
    {
        var fixture = new Fixture { MoveAliasAfterPending = true };
        fixture.Budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", fixture.Channel.ToString("N"),
            "richmenu-delete", CancellationToken.None)).ReturnsAsync(true);
        await using var session = fixture.Open();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAndConfirmAsync(fixture.Rate, 2, default));
        Assert.Empty(fixture.Deleted);
        Assert.False(fixture.Cleaned);
        Assert.Equal("richmenu-shared", fixture.Aliases["g201-staff-a"]);
        fixture.Line.Verify(x => x.DeleteRichMenuAliasAsync(It.IsAny<string>()), Times.Never);
    }

    /// <summary>只保留已交接同角色新宮格的別名。模擬他教會前帳、角色不同或別名未交接時拒絕刪除。</summary>
    [Theory]
    [InlineData("ready")]
    [InlineData("other-church")]
    [InlineData("other-role")]
    [InlineData("not-transferred")]
    public async Task MenuCleanup_ProtectsTransferredAlias(string scenario)
    {
        const string successorId = "richmenu-successor";
        const string alias = "g201-staff-a";
        var fixture = new Fixture();
        var operation = Guid.NewGuid();
        var successor = new D365MenuSetRecord(Guid.NewGuid(), scenario == "other-church" ? Guid.NewGuid() : fixture.Church,
            fixture.Channel, scenario == "other-role" ? "②" : "⑤", operation.ToString("N"), successorId, alias,
            new string('a', 64), D365MenuSetState.Ready, null);
        fixture.Menus.Add(successorId);
        if (scenario != "not-transferred") fixture.Aliases[alias] = successorId;
        fixture.Budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", fixture.Channel.ToString("N"),
            "richmenu-delete", CancellationToken.None)).ReturnsAsync(true);

        await using var cleanup = fixture.Open((operation, [successor]));
        if (scenario == "ready")
        {
            Assert.True(await cleanup.DeleteAndConfirmAsync(fixture.Rate, 2, default));
            Assert.True(fixture.Cleaned);
            Assert.Equal(successorId, fixture.Aliases[alias]);
            Assert.Contains(successorId, fixture.Menus);
            Assert.Equal(2, fixture.Deleted.Count);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => cleanup.DeleteAndConfirmAsync(fixture.Rate, 2, default));
            Assert.False(fixture.Cleaned);
            Assert.Empty(fixture.Deleted);
        }
        fixture.Line.Verify(line => line.DeleteRichMenuAliasAsync(It.IsAny<string>()), Times.Never);
    }

    /// <summary>持有一個工作範圍的合成宮格帳、會員引用及 LINE 目錄，可模擬傳輸已執行但回覆丟失。</summary>
    private sealed class Fixture : IMenuCleanupLedger
    {
        internal readonly Guid Channel = Guid.NewGuid();
        internal readonly Guid Church = Guid.NewGuid();
        internal readonly Guid Operation = Guid.NewGuid();
        internal readonly HashSet<string> Menus = ["richmenu-old-a", "richmenu-old-b", "richmenu-shared"];
        internal readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
        {
            ["g201-staff-a"] = "richmenu-old-a",
            ["m0"] = "richmenu-shared"
        };
        internal readonly List<string> Deleted = [];
        internal readonly Mock<ILineMessagingClient> Line = new(MockBehavior.Strict);
        internal readonly Mock<IChannelRateBudget> Budget = new(MockBehavior.Strict);
        internal bool LoseFirstDeleteResponse;
        internal bool MemberReference;
        internal int ReferenceChecks;
        internal string DefaultMenu = "richmenu-shared";
        internal bool Cleaned;
        internal string? HiddenFromList;
        internal TimeoutException? LookupFailure;
        internal bool MoveAliasAfterPending;
        internal MenuBuildRateBudget Rate => new(Budget.Object);
        private readonly D365MenuSetRecord[] rows;

        /// <summary>測試工作只刪除此替身內的資源，讀回每次從現在狀態產生獨立集合。</summary>
        internal Fixture()
        {
            rows =
            [
                new(Guid.NewGuid(), Church, Channel, "⑤", Operation.ToString("N"), "richmenu-old-a", "g201-staff-a",
                    new string('a', 64), D365MenuSetState.Ready, null),
                new(Guid.NewGuid(), Church, Channel, "②", Operation.ToString("N"), "richmenu-old-b", null,
                    new string('b', 64), D365MenuSetState.Ready, null)
            ];
            Line.Setup(x => x.GetRichMenuListAsync()).ReturnsAsync(() =>
                Menus.Where(id => id != HiddenFromList).Select(id => new RichMenu().ToResponseRichMenu(id)).ToList());
            Line.Setup(x => x.GetRichMenuAsync(It.IsAny<string>())).Returns<string>(id =>
                LookupFailure is { } failure ? Task.FromException<RichMenu>(failure) :
                Menus.Contains(id) ? Task.FromResult<RichMenu>(new RichMenu().ToResponseRichMenu(id)) :
                Task.FromException<RichMenu>(new LineResponseException("合成宮格不存在") { StatusCode = HttpStatusCode.NotFound }));
            Line.Setup(x => x.GetRichMenuAliasListAsync()).ReturnsAsync(() => new RichMenuAliasList
            {
                Aliases = Aliases.Select(pair => new RichMenuAlias { RichMenuAliasId = pair.Key, RichMenuId = pair.Value }).ToList()
            });
            Line.Setup(x => x.GetRichMenuAliasAsync(It.IsAny<string>())).Returns<string>(alias =>
                Aliases.TryGetValue(alias, out var id)
                    ? Task.FromResult(new RichMenuAlias { RichMenuAliasId = alias, RichMenuId = id })
                    : Task.FromException<RichMenuAlias>(
                        new LineResponseException("合成別名不存在") { StatusCode = HttpStatusCode.NotFound }));
            Line.Setup(x => x.GetDefaultRichMenuIdAsync()).ReturnsAsync(() => DefaultMenu);
            Line.Setup(x => x.DeleteRichMenuAliasAsync(It.IsAny<string>())).Returns<string>(alias =>
            {
                Assert.True(Aliases.Remove(alias));
                return Task.CompletedTask;
            });
            Line.Setup(x => x.DeleteRichMenuAsync(It.IsAny<string>())).Returns<string>(id =>
            {
                Assert.True(Menus.Remove(id));
                Deleted.Add(id);
                return LoseFirstDeleteResponse && Deleted.Count == 1
                    ? Task.FromException(new TimeoutException("合成刪除回覆遺失"))
                    : Task.CompletedTask;
            });
        }

        /// <summary>以既有作業版本開啟可重跑的清理流程，用合成會員確認取代遠端身分服務。</summary>
        internal MenuCleanupSession Open(
            (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus)? successor = null) =>
            new(Channel, Church, Operation, this, Line.Object, VerifyReferencesAsync, successor);

        /// <summary>返回原教會的完整作業，外層從同一範圍選擇清理項目。</summary>
        public IReadOnlyList<D365MenuSetRecord> Read(CancellationToken ct) => rows;

        /// <summary>模擬清理前的權威 Channel 重驗，不提前中止已送出的 SDK 操作。</summary>
        public void VerifyChannel(CancellationToken ct) => ct.ThrowIfCancellationRequested();

        /// <summary>開始前確認本次收到的版本未變。</summary>
        public void MarkPending(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct)
        {
            Assert.Equal(rows, target);
            if (MoveAliasAfterPending)
                Aliases["g201-staff-a"] = "richmenu-shared";
        }

        /// <summary>只有完整 LINE 讀回確認後才接受最終資料帳更新。</summary>
        public void MarkCleaned(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct)
        {
            Assert.Equal(rows, target);
            Assert.DoesNotContain(Menus, id => target.Any(row => row.RichMenuId == id));
            Cleaned = true;
        }

        /// <summary>合成會員引用仍存在時直接拒絕，成功回應只表示本案權威會員已無舊版引用。</summary>
        private Task VerifyReferencesAsync(IReadOnlySet<string> target, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReferenceChecks++;
            Assert.Contains("richmenu-old-b", target);
            if (MemberReference) throw new InvalidOperationException("合成會員仍使用舊版");
            return Task.CompletedTask;
        }
    }
}
