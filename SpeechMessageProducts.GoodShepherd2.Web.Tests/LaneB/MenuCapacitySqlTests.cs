/*
檔案整體說明
目的與定位：驗證 G1-4／C-012 的 SQL 宮格容量帳，以兩個獨立的 store 與真實 LocalDB 交易競爭同一個 Channel。
主要功能與流程：交錯提交不同教會與同教會作業，核對已接受的張數及 SQL 帳；驗證同作業重送、不同內容衝突、
異 Channel 隔離、取消與確認清理後歸還容量。初始化與基線測試由合成 D365 及 LINE 交付盤點，
注入異組織、異 Channel、錯指別名、同張數資源替換，以及 SQL 暫存、清理或作業識別漂移。
每個 store 分別開線，不借用程序內互斥。
單人切換的目標讀回涵蓋異教會、換版中與清理中的拒絕。C-053 以兩個獨立連線競爭舊版批次，核對回執續跑與範圍隔離，再以合成 LINE 驗證原回執確認。
使用邊界與維護：所有身分皆為合成 GUID，資料庫僅存在固定 MSSQLLocalDB。案例使用不入池的連線，先等待所有作業
完成並關閉，再刪除本案隨機資料庫。取消在入帳前注入，另由 SQL trigger 在扣額後拒絕明細，
確認交易沒有留下部分入帳。未用測試結果推論外部 LINE／D365 行為。
*/
using System.Net;
using Line.Messaging;
using Microsoft.Data.SqlClient;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以真 SQL 交易驗證 G1-4 的精確容量及工作範圍，不需外部測試環境。</summary>
[Trait("Category", "Gs2Sql")]
[Trait("WP", "G1-4")]
public sealed class MenuCapacitySqlTests
{
    /// <summary>兩個獨立執行個體競爭最後的 Channel 空間，且每間教會依正式身分計數。</summary>
    [Fact]
    public async Task MenuCapacity_TwoHosts_NeverExceedsChannelOrChurchBudget()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        var sameChurch = await Task.WhenAll(
            first.TryReserveAsync(church, channel, Guid.NewGuid(), 7, ct),
            second.TryReserveAsync(church, channel, Guid.NewGuid(), 7, ct));
        Assert.Single(sameChurch, accepted => accepted);

        // 43 張含 7 張平台保留與 12 張換版預算，活動容量為 24。餘量 17 張僅能接受一個 12 張候選。
        var otherChurches = await Task.WhenAll(
            first.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 12, ct),
            second.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 12, ct));
        Assert.Single(otherChurches, accepted => accepted);
        Assert.Equal(19, await database.ReadUsageAsync(channel));
        Assert.True(await first.TryReserveAsync(church, channel, Guid.NewGuid(), 5, ct));
        Assert.False(await second.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 1, ct));
        Assert.Equal(24, await database.ReadUsageAsync(channel));
    }

    /// <summary>重送沿用原預留，跨 Channel 與組織隔離，清理重送只歸還一次。</summary>
    [Fact]
    public async Task MenuCapacity_ReplayAndCleanup_AreScopedAndIdempotent()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        var otherChannel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        await database.AddChannelAsync(otherChannel);
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        var operation = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        var replays = await Task.WhenAll(
            first.TryReserveAsync(church, channel, operation, 12, ct),
            second.TryReserveAsync(church, channel, operation, 12, ct));
        Assert.All(replays, accepted => Assert.True(accepted));
        Assert.Equal(12, await database.ReadUsageAsync(channel));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.TryReserveAsync(church, channel, operation, 11, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.TryReserveAsync(church, Guid.NewGuid(), operation, 12, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => second.TryReserveAsync(
            church with { OrganizationId = Guid.NewGuid() }, channel, operation, 12, ct));
        Assert.True(await second.TryReserveAsync(church, otherChannel, operation, 12, ct));

        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => second.ReleaseAfterCleanupAsync(church, channel, operation, canceled.Token));
        Assert.False(await second.ReleaseAfterCleanupAsync(database.Scope(), channel, operation, ct));
        Assert.Equal(12, await database.ReadUsageAsync(channel));
        var releases = await Task.WhenAll(
            first.ReleaseAfterCleanupAsync(church, channel, operation, ct),
            second.ReleaseAfterCleanupAsync(church, channel, operation, ct));
        Assert.Single(releases, released => released);
        Assert.Equal(0, await database.ReadUsageAsync(channel));
        Assert.Equal(12, await database.ReadUsageAsync(otherChannel));
        Assert.Equal(MenuCapacityDecision.Retired, await second.ReserveForBuildAsync(church, channel, operation, 12, ct));
        Assert.True(await first.TryReserveAsync(church, channel, Guid.NewGuid(), 12, ct));
    }

    /// <summary>兩個執行個體競爭 1,000 張上限下的最後一組容量，保留平台及換版空間。</summary>
    [Fact]
    public async Task MenuCapacity_TwoHosts_NeverExceedsOneThousandIncludingReservedMenus()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        var first = database.CreateStore(churches: 82, systemReserved: 4);
        var second = database.CreateStore(churches: 82, systemReserved: 4);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        for (var index = 0; index < 81; index++)
            Assert.True(await first.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 12, ct));

        var attempts = await Task.WhenAll(
            first.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 12, ct),
            second.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 12, ct));
        Assert.Single(attempts, accepted => accepted);
        Assert.Equal(1000, await database.ReadUsageAsync(channel) + 4 + 12);
        Assert.False(await second.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 1, ct));
    }

    /// <summary>以真 SQL 觸發器在扣額後拒絕新增明細。查帳確認回滾，再以同一作業重試成功。</summary>
    [Fact]
    public async Task MenuCapacity_FailedInsert_RollsBackChannelDebit()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        var operation = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await database.RejectReservationInsertAsync();

        var exception = await Assert.ThrowsAsync<SqlException>(
            () => first.TryReserveAsync(church, channel, operation, 12, ct));
        Assert.Equal(51000, exception.Number);
        Assert.Equal(0, await database.ReadUsageAsync(channel));

        await database.RestoreReservationInsertAsync();
        Assert.True(await second.TryReserveAsync(church, channel, operation, 12, ct));
        Assert.Equal(12, await database.ReadUsageAsync(channel));
    }

    /// <summary>同 Channel 只能有一個換版，重試沿用原帳。清理舊版後將新版原子轉入活動帳。</summary>
    [Fact]
    public async Task MenuCapacity_SwapSlot_SerializesChurchesAndPromotesAtomically()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        var first = database.CreateStore();
        var second = database.CreateStore();
        var churchA = database.Scope();
        var churchB = database.Scope();
        var oldA = Guid.NewGuid();
        var oldB = Guid.NewGuid();
        var nextA = Guid.NewGuid();
        var nextB = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        Assert.True(await first.TryReserveAsync(churchA, channel, oldA, 12, ct));
        Assert.True(await second.TryReserveAsync(churchB, channel, oldB, 12, ct));

        var contenders = await Task.WhenAll(
            first.TryReserveSwapAsync(churchA, channel, oldA, nextA, 11, ct),
            second.TryReserveSwapAsync(churchB, channel, oldB, nextB, 11, ct));
        Assert.Single(contenders, accepted => accepted);
        var winner = contenders[0] ? churchA : churchB;
        var loser = contenders[0] ? churchB : churchA;
        var oldWinner = contenders[0] ? oldA : oldB;
        var oldLoser = contenders[0] ? oldB : oldA;
        var newWinner = contenders[0] ? nextA : nextB;
        var newLoser = contenders[0] ? nextB : nextA;

        Assert.Equal(24, await database.ReadUsageAsync(channel));
        Assert.True(await second.TryReserveSwapAsync(winner, channel, oldWinner, newWinner, 11, ct));
        Assert.Equal(MenuCapacityDecision.Exhausted,
            await second.BeginCleanupAsync(winner, channel, oldWinner, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.TryReserveSwapAsync(winner, channel, oldWinner, newWinner, 10, ct));
        Assert.False(await second.AbortSwapAfterCleanupAsync(loser, channel, oldWinner, newWinner, ct));
        Assert.False(await second.ReleaseAfterCleanupAsync(winner, channel, oldWinner, ct));
        Assert.True(await first.CompleteSwapAfterCleanupAsync(winner, channel, oldWinner, newWinner, ct));
        Assert.False(await second.CompleteSwapAfterCleanupAsync(winner, channel, oldWinner, newWinner, ct));
        Assert.Equal(MenuCapacityDecision.Retired,
            await second.BeginCleanupAsync(winner, channel, oldWinner, ct));
        Assert.Equal(MenuCapacityDecision.Completed,
            await second.ReserveForSwapAsync(winner, channel, oldWinner, newWinner, 11, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.ReserveForSwapAsync(winner, channel, oldLoser, newWinner, 11, ct));
        Assert.True(await first.TryReserveAsync(winner, channel, newWinner, 11, ct));
        Assert.Equal(MenuCapacityDecision.Reserved,
            await second.BeginCleanupAsync(winner, channel, newWinner, ct));
        Assert.Equal(MenuCapacityDecision.Retired,
            await first.ReserveForBuildAsync(winner, channel, newWinner, 11, ct));
        Assert.Equal(MenuCapacityDecision.Reserved,
            await first.BeginCleanupAsync(winner, channel, newWinner, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.ReserveForSwapAsync(winner, channel, newWinner, Guid.NewGuid(), 11, ct));
        Assert.Equal(23, await database.ReadUsageAsync(channel));
        Assert.False(await second.TryReserveAsync(winner, channel, oldWinner, 1, ct));
        Assert.True(await second.TryReserveSwapAsync(loser, channel, oldLoser, newLoser, 12, ct));
        Assert.True(await second.AbortSwapAfterCleanupAsync(loser, channel, oldLoser, newLoser, ct));
        Assert.False(await first.AbortSwapAfterCleanupAsync(loser, channel, oldLoser, newLoser, ct));
        Assert.False(await first.TryReserveSwapAsync(loser, channel, oldLoser, newLoser, 12, ct));
        Assert.Equal(23, await database.ReadUsageAsync(channel));
    }

    /// <summary>保留換版後增加的活動張數，同一教會與另一教會都不能消耗該餘額。取消清理後才歸還。</summary>
    [Fact]
    public async Task MenuCapacity_SwapGrowth_IsReservedUntilCleanup()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        var otherChannel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        await database.AddChannelAsync(otherChannel);
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        var otherChurch = database.Scope();
        var old = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        Assert.True(await first.TryReserveAsync(church, channel, old, 6, ct));
        Assert.True(await first.TryReserveAsync(otherChurch, channel, Guid.NewGuid(), 12, ct));
        Assert.True(await first.TryReserveAsync(church, otherChannel, old, 6, ct));

        Assert.True(await first.TryReserveSwapAsync(church, channel, old, replacement, 10, ct));
        Assert.True(await second.TryReserveSwapAsync(church, otherChannel, old, replacement, 10, ct));
        Assert.False(await second.TryReserveAsync(church, channel, Guid.NewGuid(), 3, ct));
        Assert.False(await second.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 3, ct));
        Assert.True(await second.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 2, ct));
        Assert.Equal(20, await database.ReadUsageAsync(channel));
        Assert.True(await first.AbortSwapAfterCleanupAsync(church, channel, old, replacement, ct));
        Assert.True(await second.TryReserveAsync(database.Scope(), channel, Guid.NewGuid(), 4, ct));
        Assert.Equal(24, await database.ReadUsageAsync(channel));
        Assert.True(await second.CompleteSwapAfterCleanupAsync(church, otherChannel, old, replacement, ct));
        Assert.Equal(10, await database.ReadUsageAsync(otherChannel));
    }

    /// <summary>以兩個獨立連線在單一教會內選取原作業，驗證暫存、轉正重送與多活動版本拒絕。</summary>
    [Fact]
    public async Task MenuCapacity_OperationLookup_UsesOriginalVersionAcrossSwapAndReplay()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        var otherChannel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        await database.AddChannelAsync(otherChannel);
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        var otherChurch = database.Scope();
        var original = Guid.NewGuid();
        var next = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        Assert.True(await first.TryReserveAsync(church, channel, original, 6, ct));
        Assert.True(await first.TryReserveAsync(otherChurch, channel, Guid.NewGuid(), 6, ct));
        Assert.Equal(6, await second.ReadActiveQuantityAsync(church, channel, original, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.ReadActiveQuantityAsync(otherChurch, channel, original, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.ReadActiveQuantityAsync(church, otherChannel, original, ct));
        Assert.Null(await second.ReadOperationTargetAsync(church, otherChannel, null, ct));
        Assert.Equal(original, await second.ReadOperationTargetAsync(church, channel, null, ct));
        Assert.Equal(original, await second.ReadOperationTargetAsync(church, channel, next, ct));
        Assert.True(await first.TryReserveSwapAsync(church, channel, original, next, 6, ct));
        Assert.Equal(original, await second.ReadOperationTargetAsync(church, channel, next, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.ReadOperationTargetAsync(church, channel, null, ct));
        Assert.True(await first.CompleteSwapAfterCleanupAsync(church, channel, original, next, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.ReadActiveQuantityAsync(church, channel, original, ct));
        Assert.Equal(6, await second.ReadActiveQuantityAsync(church, channel, next, ct));
        Assert.Equal(original, await second.ReadOperationTargetAsync(church, channel, next, ct));
        Assert.Equal(next, await second.ReadOperationTargetAsync(church, channel, null, ct));

        Assert.True(await first.TryReserveAsync(church, channel, Guid.NewGuid(), 6, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.ReadOperationTargetAsync(church, channel, null, ct));
    }

    /// <summary>單人切換只讀同教會唯一活動作業。用真 SQL 驗證換版暫存、轉正與清理標記。</summary>
    [Fact]
    public async Task MenuCapacity_SwitchLookup_RejectsSwappingOrCleaning()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        var writer = database.CreateStore();
        var reader = database.CreateStore();
        var church = database.Scope();
        var original = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        Assert.True(await writer.TryReserveAsync(church, channel, original, 6, ct));
        Assert.Equal(original, await reader.ReadSwitchTargetAsync(church, channel, ct));
        Assert.Null(await reader.ReadSwitchTargetAsync(database.Scope(), channel, ct));
        Assert.True(await writer.TryReserveSwapAsync(church, channel, original, replacement, 6, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadSwitchTargetAsync(church, channel, ct));
        Assert.True(await writer.CompleteSwapAfterCleanupAsync(church, channel, original, replacement, ct));
        Assert.Equal(replacement, await reader.ReadSwitchTargetAsync(church, channel, ct));
        Assert.Equal(MenuCapacityDecision.Reserved, await writer.BeginCleanupAsync(church, channel, replacement, ct));
        Assert.Null(await reader.ReadSwitchTargetAsync(church, channel, ct));
        Assert.Equal(6, await reader.ReadActiveQuantityAsync(church, channel, replacement, ct));
    }

    /// <summary>清理意圖完成後仍指向原版本，遲到的重送不得改為清除新建的活動版本。</summary>
    [Fact]
    public async Task MenuCapacity_CleanupBinding_PreservesTargetWhenAnotherVersionBecomesActive()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        var otherChurch = database.Scope();
        var original = Guid.NewGuid();
        var next = Guid.NewGuid();
        var cleanup = Guid.NewGuid();
        var emptyCleanup = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        Assert.Null(await first.BindCleanupTargetAsync(church, channel, emptyCleanup, ct));
        Assert.True(await first.TryReserveAsync(church, channel, original, 6, ct));
        Assert.Null(await second.BindCleanupTargetAsync(church, channel, emptyCleanup, ct));
        var targets = await Task.WhenAll(first.BindCleanupTargetAsync(church, channel, cleanup, ct),
            second.BindCleanupTargetAsync(church, channel, cleanup, ct));
        Assert.All(targets, id => Assert.Equal(original, id));
        Assert.Null(await second.BindCleanupTargetAsync(otherChurch, channel, cleanup, ct));
        Assert.Equal(MenuCapacityDecision.Reserved, await first.BeginCleanupAsync(church, channel, original, ct));
        Assert.True(await first.ReleaseAfterCleanupAsync(church, channel, original, ct));
        Assert.True(await second.TryReserveAsync(church, channel, next, 6, ct));
        Assert.Equal(original, await second.BindCleanupTargetAsync(church, channel, cleanup, ct));
        Assert.Equal(next, await second.BindCleanupTargetAsync(church, channel, Guid.NewGuid(), ct));
    }

    /// <summary>既有宮格計入 Channel 及教會預算。重跑初始化不會覆寫或清空已使用的帳。</summary>
    [Fact]
    public async Task MenuCapacity_InitialInventory_CountsExistingMenusAndCannotBeOverwritten()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        var store = database.CreateStore();
        var churchA = database.Scope();
        var churchB = database.Scope();
        var oldA = Guid.NewGuid();
        var oldB = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.TryReserveAsync(churchA, channel, oldA, 8, ct));
        var firstItem = new MenuCapacityInventoryItem(churchA.TenantId!.Value, oldA, 8);
        var secondItem = new MenuCapacityInventoryItem(churchB.TenantId!.Value, oldB, 12);
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.InitializeChannelAsync(channel, [firstItem, firstItem], ct));
        Assert.True(await store.InitializeChannelAsync(channel, [firstItem, secondItem], ct));
        Assert.Equal(20, await database.ReadUsageAsync(channel));
        Assert.True(await store.TryReserveAsync(churchA, channel, oldA, 8, ct));
        Assert.False(await store.TryReserveAsync(churchB, channel, Guid.NewGuid(), 1, ct));
        Assert.True(await store.TryReserveAsync(churchA, channel, Guid.NewGuid(), 4, ct));
        Assert.False(await store.InitializeChannelAsync(channel, [], ct));
        Assert.Equal(24, await database.ReadUsageAsync(channel));
    }

    /// <summary>獨立執行個體同時初始化只會寫入其中一個完整盤點，不把兩次盤點合併。</summary>
    [Fact]
    public async Task MenuCapacity_ConcurrentInitialization_CreatesOnlyOneCompleteLedger()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        var tenant = church.TenantId!.Value;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        var results = await Task.WhenAll(
            first.InitializeChannelAsync(channel, [new(tenant, Guid.NewGuid(), 7)], ct),
            second.InitializeChannelAsync(channel, [new(tenant, Guid.NewGuid(), 12)], ct));

        Assert.Single(results, created => created);
        Assert.Equal(results[0] ? 7 : 12, await database.ReadUsageAsync(channel));
    }

    /// <summary>在新 LocalDB 注入錯誤別名及教會宮格被設為預設兩種衝突，確認資料表皆保持零張；完整對帳後才以原作業入帳。</summary>
    [Fact]
    public async Task MenuCapacity_ReconciledInitialization_OnlyWritesCompleteMatchedInventory()
    {
        await using var database = await CapacityDatabase.CreateAsync(installSchema: false);
        var channel = Guid.NewGuid();
        var store = database.CreateStore(systemReserved: 1);
        var church = database.Scope();
        var operation = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        const string menu = "richmenu-church";
        const string shared = "richmenu-shared";
        var scope = church with { TenantId = null };
        var route = new MenuJobChannel(channel, "1234");
        var releases = new List<string>();
        var authority = CreateInventoryAuthority(scope, church.TenantId!.Value, route, operation, releases, ct);
        SystemMenuInventoryEntry[] sharedRows = [new(shared, null)];
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        await using var lineLease = new InventoryLineLease(route, line.Object);
        await using var otherLineLease = new InventoryLineLease(route with { MessagingKey = "9999" }, line.Object);
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuInventoryReconciler.InitializeAsync(
            scope, route, authority, lineLease, [.. sharedRows, new("richmenu-extra-system", null)], store, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuInventoryReconciler.InitializeAsync(
            scope, route, authority, otherLineLease, sharedRows, store, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuInventoryReconciler.InitializeAsync(
            scope with { OrganizationId = Guid.NewGuid() }, route, authority, lineLease, sharedRows, store, ct));
        line.VerifyNoOtherCalls();
        Assert.Empty(releases);

        IList<ResponseRichMenu> providerMenus = [new(menu, new RichMenu()), new(shared, new RichMenu())];
        var target = shared;
        line.Setup(item => item.GetRichMenuListAsync()).ReturnsAsync(() =>
        {
            Assert.All(releases, release => Assert.Equal("dispose", release));
            Assert.NotEmpty(releases);
            return providerMenus;
        });
        line.Setup(item => item.GetRichMenuAliasListAsync()).Returns(() => Task.FromResult(new RichMenuAliasList
        {
            Aliases = [new() { RichMenuAliasId = "church-staff-m", RichMenuId = target }]
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuInventoryReconciler.InitializeAsync(
            scope, route, authority, lineLease, sharedRows, store, ct));
        Assert.Equal(0, await database.ReadMenuTableCountAsync());

        target = menu;
        var defaultId = menu;
        line.Setup(item => item.GetDefaultRichMenuIdAsync()).ReturnsAsync(() => defaultId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuInventoryReconciler.InitializeAsync(
            scope, route, authority, lineLease, sharedRows, store, ct));
        Assert.Equal(0, await database.ReadMenuTableCountAsync());

        defaultId = shared;
        Assert.True(await MenuInventoryReconciler.InitializeAsync(scope, route, authority, lineLease, sharedRows, store, ct));
        Assert.Equal(6, await database.ReadMenuTableCountAsync());
        Assert.True(await store.TryReserveAsync(church, channel, operation, 1, ct));
        Assert.False(await MenuInventoryReconciler.InitializeAsync(scope, route, authority, lineLease, sharedRows, store, ct));
        Assert.Equal(1, await database.ReadUsageAsync(channel));
        Assert.Equal(["dispose", "dispose", "dispose", "dispose"], releases);
        Assert.False(lineLease.Disposed);
    }

    /// <summary>同 Channel 盤點若與原容量帳同張數但作業不同，重跑初始化須拒絕並保留原帳。</summary>
    [Fact]
    public async Task MenuCapacity_ReinitializeRejectsSameCountWithDifferentOperation()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var church = database.Scope();
        var tenant = church.TenantId!.Value;
        var scope = church with { TenantId = null };
        var route = new MenuJobChannel(Guid.NewGuid(), "1234");
        var store = database.CreateStore();
        var original = Guid.NewGuid();
        var releases = new List<string>();
        var authority = CreateInventoryAuthority(scope, tenant, route, Guid.NewGuid(), releases, ct);
        const string menu = "richmenu-church";
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        await using var lease = new InventoryLineLease(route, line.Object);
        line.Setup(client => client.GetRichMenuListAsync()).ReturnsAsync([new(menu, new RichMenu())]);
        line.Setup(client => client.GetRichMenuAliasListAsync()).ReturnsAsync(new RichMenuAliasList
        {
            Aliases = [new() { RichMenuAliasId = "church-staff-m", RichMenuId = menu }]
        });
        line.Setup(client => client.GetDefaultRichMenuIdAsync()).ThrowsAsync(
            new HttpRequestException("synthetic", null, System.Net.HttpStatusCode.NotFound));

        Assert.True(await store.InitializeChannelAsync(route.Id, [new(tenant, original, 1)], ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuInventoryReconciler.InitializeAsync(
            scope, route, authority, lease, [], store, ct));
        await store.VerifyQuiescentInventoryAsync(scope, route.Id, [new(tenant, original, 1)], ct);
        Assert.Equal("dispose", Assert.Single(releases));
        Assert.False(lease.Disposed);
    }

    /// <summary>靜止基線需核對精確作業及張數。未初始化、總數不符、換版中及待清理都不得冒充恢復。</summary>
    [Fact]
    public async Task MenuCapacity_BaselineRejectsDriftAndNonQuiescentLedger()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        var store = database.CreateStore();
        var church = database.Scope();
        var scope = church with { TenantId = null };
        var operation = Guid.NewGuid();
        var request = new MenuCapacityInventoryItem(church.TenantId!.Value, operation, 1);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.VerifyQuiescentInventoryAsync(scope, channel, [], ct));
        Assert.True(await store.InitializeChannelAsync(channel, [request], ct));
        await store.VerifyQuiescentInventoryAsync(scope, channel, [request], ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.VerifyQuiescentInventoryAsync(church, channel, [request], ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.VerifyQuiescentInventoryAsync(
            scope, channel, [request with { OperationId = Guid.NewGuid() }], ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.VerifyQuiescentInventoryAsync(
            scope, channel, [request with { Quantity = 2 }], ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.VerifyQuiescentInventoryAsync(
            scope, channel, [request, request with { OperationId = Guid.NewGuid() }], ct));

        var replacement = Guid.NewGuid();
        Assert.True(await store.TryReserveSwapAsync(church, channel, operation, replacement, 1, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.VerifyQuiescentInventoryAsync(scope, channel, [request], ct));
        Assert.True(await store.AbortSwapAfterCleanupAsync(church, channel, operation, replacement, ct));
        await store.VerifyQuiescentInventoryAsync(scope, channel, [request], ct);
        Assert.Equal(MenuCapacityDecision.Reserved, await store.BeginCleanupAsync(church, channel, operation, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.VerifyQuiescentInventoryAsync(scope, channel, [request], ct));
        Assert.True(await store.ReleaseAfterCleanupAsync(church, channel, operation, ct));
        await store.VerifyQuiescentInventoryAsync(scope, channel, [], ct);
    }

    /// <summary>
    /// 使用已安裝的 LocalDB 與合成 D365／LINE 清冊。寫前回執失敗時 SQL 活動帳仍不存在，
    /// 成功時將寫前摘要與初始化後重新讀回的完整基線比對，且原帳重讀不另建。
    /// </summary>
    [Fact]
    public async Task MenuCapacity_InstalledInitializationPreservesBaselineBeforeFirstWrite()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var channel = new MenuJobChannel(Guid.NewGuid(), "1234");
        var store = database.CreateStore();
        var church = database.Scope();
        var scope = church with { TenantId = null };
        var operation = Guid.NewGuid();
        var authority = CreateInventoryAuthority(scope, church.TenantId!.Value, channel, operation, [], ct);
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        line.Setup(client => client.GetRichMenuListAsync()).ReturnsAsync(
            [new("richmenu-church", new RichMenu()), new("richmenu-shared", new RichMenu())]);
        line.Setup(client => client.GetRichMenuAliasListAsync()).ReturnsAsync(new RichMenuAliasList
        {
            Aliases = [new() { RichMenuAliasId = "church-staff-m", RichMenuId = "richmenu-church" }]
        });
        line.Setup(client => client.GetDefaultRichMenuIdAsync()).ReturnsAsync("richmenu-shared");
        await using var lease = new InventoryLineLease(channel, line.Object);
        SystemMenuInventoryEntry[] shared = [new("richmenu-shared", null)];
        await store.InstallSchemaAsync(scope, ct);

        await Assert.ThrowsAsync<IOException>(() => MenuInventoryReconciler.InitializeInstalledAsync(
            scope, channel, authority, lease, shared, store, _ => throw new IOException("合成回執落盤失敗"), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.VerifyQuiescentInventoryAsync(scope, channel.Id, [new(church.TenantId!.Value, operation, 1)], ct));

        var intents = new List<MenuChannelBaseline>(2);
        Assert.True(await MenuInventoryReconciler.InitializeInstalledAsync(scope, channel, authority, lease,
            shared, store, intents.Add, ct));
        var readback = await MenuInventoryReconciler.CaptureBaselineAsync(scope, channel, authority, lease,
            shared, store, ct);
        Assert.Equal(Assert.Single(intents), readback);
        Assert.Equal(1, readback.ActiveMenuCount);
        Assert.False(await MenuInventoryReconciler.InitializeInstalledAsync(scope, channel, authority, lease,
            shared, store, intents.Add, ct));
        Assert.Equal(new[] { readback, readback }, intents);
    }

    /// <summary>以真容量帳及合成 LINE／D365 比較前後快照。調換同數量共用宮格或預設宮格都使基線不同。</summary>
    [Fact]
    public async Task MenuCapacity_CaptureBaselineDetectsSameSizeResourceChanges()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var route = new MenuJobChannel(Guid.NewGuid(), "1234");
        var store = database.CreateStore();
        var church = database.Scope();
        var scope = church with { TenantId = null };
        var operation = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var releases = new List<string>();
        var authority = CreateInventoryAuthority(scope, church.TenantId!.Value, route, operation, releases, ct);
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        await using var lease = new InventoryLineLease(route, line.Object);
        var primary = "richmenu-shared";
        const string alternate = "richmenu-alternate";
        var defaultId = primary;
        line.Setup(client => client.GetRichMenuListAsync()).ReturnsAsync(() =>
            [new("richmenu-church", new RichMenu()), new(primary, new RichMenu()), new(alternate, new RichMenu())]);
        line.Setup(client => client.GetRichMenuAliasListAsync()).ReturnsAsync(new RichMenuAliasList
        {
            Aliases = [new() { RichMenuAliasId = "church-staff-m", RichMenuId = "richmenu-church" }]
        });
        line.Setup(client => client.GetDefaultRichMenuIdAsync()).ReturnsAsync(() => defaultId);
        SystemMenuInventoryEntry[] SharedMenus() => [new(alternate, null), new(primary, null)];
        Task<MenuChannelBaseline> Capture() => MenuInventoryReconciler.CaptureBaselineAsync(
            scope, route, authority, lease, SharedMenus(), store, ct);

        Assert.True(await MenuInventoryReconciler.InitializeAsync(scope, route, authority, lease, SharedMenus(), store, ct));
        var before = await Capture();
        var repeated = await Capture();
        Assert.Equal(before, repeated);
        Assert.Equal(3, before.MenuCount);
        Assert.Equal(1, before.AliasCount);
        Assert.Equal(1, before.ActiveMenuCount);
        Assert.Equal(before, await MenuInventoryReconciler.CaptureBaselineAsync(scope, route, authority, lease,
            [.. SharedMenus().Reverse()], store, ct));
        defaultId = "richmenu-church";
        await Assert.ThrowsAsync<InvalidOperationException>(Capture);
        defaultId = alternate;
        Assert.NotEqual(before, await Capture());
        primary = "richmenu-replaced";
        defaultId = primary;
        var changed = await Capture();
        Assert.Equal(before.MenuCount, changed.MenuCount);
        Assert.NotEqual(before, changed);
    }

    /// <summary>
    /// 讓單張探測直接沿用 C-012、D365 與 LINE 基線。相同 GUID 但不同 Messaging 鍵或異組織必須在任何 SDK 呼叫前拒絕。
    /// 合成 LINE 只建立及刪除本次宮格。LocalDB 驗證既有活動帳及預設宮格在清理後回到原基線。
    /// </summary>
    [Fact]
    public async Task MenuLimit_Probe_ReconcilesAuthorityAndPreservesExistingInventory()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var church = database.Scope();
        var scope = church with { TenantId = null };
        var route = new MenuJobChannel(Guid.NewGuid(), "1234");
        var store = database.CreateStore();
        var releases = new List<string>();
        var authority = CreateInventoryAuthority(scope, church.TenantId!.Value, route, Guid.NewGuid(), releases, ct);
        const string shared = "richmenu-shared";
        const string created = "richmenu-probe";
        SystemMenuInventoryEntry[] sharedMenus = [new(shared, null)];
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        await using var lease = new InventoryLineLease(route, line.Object);
        await using var otherLease = new InventoryLineLease(route with { MessagingKey = "9999" }, line.Object);
        var budget = new Mock<IChannelRateBudget>(MockBehavior.Strict);
        var rate = new MenuBuildRateBudget(budget.Object);
        var operation = Guid.NewGuid();
        var root = Directory.CreateTempSubdirectory("gs2-t01-reconciled-").FullName;

        Task Probe(JobScope candidate, IMenuJobLineLease candidateLease) =>
            T01MenuPermissionProbe.RunReconciledAsync(candidate, route, operation, root, candidateLease,
                authority, sharedMenus, store, rate, ct);

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Probe(scope, otherLease));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Probe(scope with { OrganizationId = Guid.NewGuid() }, lease));
            line.VerifyNoOtherCalls();
            budget.VerifyNoOtherCalls();
            Assert.Empty(releases);
            Assert.Empty(Directory.GetFiles(root));

            var menus = new List<ResponseRichMenu> { new("richmenu-church", new RichMenu()), new(shared, new RichMenu()) };
            line.Setup(client => client.GetRichMenuListAsync()).ReturnsAsync(() => menus.ToArray());
            line.Setup(client => client.GetRichMenuAliasListAsync()).ReturnsAsync(new RichMenuAliasList
            {
                Aliases = [new() { RichMenuAliasId = "church-staff-m", RichMenuId = "richmenu-church" }]
            });
            line.Setup(client => client.GetDefaultRichMenuIdAsync()).ReturnsAsync(shared);
            line.Setup(client => client.CreateRichMenuAsync(It.IsAny<RichMenu>())).ReturnsAsync((RichMenu menu) =>
            {
                menus.Add(new(created, menu));
                return created;
            });
            line.Setup(client => client.DeleteRichMenuAsync(created)).Returns(() =>
            {
                Assert.Equal(1, menus.RemoveAll(menu => menu.RichMenuId == created));
                return Task.CompletedTask;
            });
            budget.Setup(value => value.TryAcquireAsync(scope.Product, route.Id.ToString("N"), "richmenu-create", ct))
                .ReturnsAsync(true);
            budget.Setup(value => value.TryAcquireAsync(scope.Product, route.Id.ToString("N"), "richmenu-delete", ct))
                .ReturnsAsync(true);

            Assert.True(await MenuInventoryReconciler.InitializeAsync(scope, route, authority, lease, sharedMenus, store, ct));
            await Probe(scope, lease);

            line.Verify(client => client.CreateRichMenuAsync(It.IsAny<RichMenu>()), Times.Once);
            line.Verify(client => client.DeleteRichMenuAsync(It.IsAny<string>()), Times.Once);
            line.Verify(client => client.GetDefaultRichMenuIdAsync(), Times.Exactly(3));
            Assert.Equal(["richmenu-church", shared], menus.Select(menu => menu.RichMenuId));
            Assert.Equal(1, await database.ReadUsageAsync(route.Id));
            Assert.Equal(["dispose", "dispose", "dispose"], releases);
            Assert.True(File.Exists(Path.Combine(root, "menu-probe-final.json")));
            Assert.False(lease.Disposed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>組合單案固定組織、Channel、教會與宮格的合成唯讀租約，不會建真實 SDK 連線。</summary>
    private static MenuJobChannelAuthority CreateInventoryAuthority(JobScope scope, Guid church, MenuJobChannel route,
        Guid operation, List<string> releases, CancellationToken ct)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose()).Callback(() => releases.Add("dispose"));
        manager.Setup(value => value.Acquire(ct)).Returns(lease.Object);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = scope.OrganizationId, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveEntityRequest>()))
            .Returns(() => MenuJobChannelAuthorityTests.PublishedMetadata([]));
        var channel = new Entity("new_linechannel", route.Id)
        {
            ["new_channelid"] = route.MessagingKey, ["new_product"] = scope.Product,
            ["new_channeltype"] = new OptionSetValue(100000001), ["new_channelstatus"] = new OptionSetValue(100000002),
            ["statecode"] = new OptionSetValue(0)
        };
        var slot = Guid.NewGuid();
        var menu = new Entity("new_menuset", Guid.NewGuid())
        {
            ["new_name"] = "合成教會宮格", ["new_tenantid"] = new EntityReference("account", church),
            ["new_channelid"] = new EntityReference("new_linechannel", route.Id), ["new_menurole"] = "⑤",
            ["new_templateversion"] = operation.ToString("N"), ["new_richmenuid"] = "richmenu-church",
            ["new_aliasid"] = "church-staff-m", ["new_menustate"] = new OptionSetValue(100000001),
            ["tenant.accountid"] = new AliasedValue("account", "accountid", church),
            ["tenant.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001)),
            ["tenant.new_istesttenant"] = new AliasedValue("account", "new_istesttenant", new OptionSetValue(100000001)),
            ["tenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0)),
            ["tenant.new_channelslot"] = new AliasedValue("account", "new_channelslot", new EntityReference("new_channelslot", slot)),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", church)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", route.Id)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0))
        };
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
            Assert.IsType<QueryExpression>(request).EntityName == "new_linechannel"
                ? new EntityCollection([channel])
                : new EntityCollection([menu]));
        var options = new SchedulingOptions(scope.Product, scope.OrganizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        return new MenuJobChannelAuthority(manager.Object, options, new LiffOptions("12345", route.MessagingKey, ""));
    }

    /// <summary>此替身只提供盤點需用的固定路由及合成 LINE client，處置旗標用來斷言歸還責任。</summary>
    private sealed class InventoryLineLease(MenuJobChannel route, ILineMessagingClient client) : IMenuJobLineLease
    {
        /// <summary>合成 F3 已核對的固定 Channel。</summary>
        public MenuJobChannel Channel => route;
        /// <summary>僅供盤點借用的 client，讀取結束前須保持租約有效。</summary>
        public ILineMessagingClient Client => Disposed ? throw new ObjectDisposedException(nameof(InventoryLineLease)) : client;
        /// <summary>由測試呼叫端歸還，盤點本身只有借用權。</summary>
        internal bool Disposed { get; private set; }
        /// <summary>合成租約不持有資源，標記期間結束。</summary>
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
        /// <summary>初始化不允許進入舊版清理。</summary>
        public Task ConfirmNoReferencesAsync(Guid originalOperation, IReadOnlySet<string> ids, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected cleanup from inventory initialization.");
    }

    /// <summary>兩個部署執行個體競爭空資料庫時只安裝一次，重跑保留已初始化的活動明細。</summary>
    [Fact]
    public async Task MenuCapacity_ProvisioningInstallsOnceAndKeepsExistingRows()
    {
        await using var database = await CapacityDatabase.CreateAsync(installSchema: false);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var first = database.CreateStore();
        var second = database.CreateStore();
        var church = database.Scope();
        var scope = church with { TenantId = null };
        var channel = Guid.NewGuid();
        var item = new MenuCapacityInventoryItem(church.TenantId!.Value, Guid.NewGuid(), 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => first.InstallSchemaAsync(church, ct));
        var outcomes = await Task.WhenAll(first.InstallSchemaAsync(scope, ct), second.InstallSchemaAsync(scope, ct));
        Assert.Single(outcomes, installed => installed);
        Assert.True(await first.InitializeChannelAsync(channel, [item], ct));
        Assert.False(await second.InstallSchemaAsync(scope, ct));
        await first.VerifyQuiescentInventoryAsync(scope, channel, [item], ct);
    }

    /// <summary>
    /// 以兩個 LocalDB store 競爭同一舊版，只有一個可發起 LINE 批次。模擬送出結果未明後重跑，
    /// 確認只待原回執。核對異教會、異 Channel、異組織及異目標皆不得讀回或寫入原回執。
    /// </summary>
    [Fact]
    public async Task MenuCapacity_UnlinkReceipt_ClaimsOnceAndResumesOnlyTheSameOldVersion()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var first = database.CreateStore();
        var second = database.CreateStore();
        var channel = Guid.NewGuid();
        var otherChannel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        await database.AddChannelAsync(otherChannel);
        var church = database.Scope();
        var operation = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        string[] targets = ["richmenu-one", "richmenu-two"];

        Assert.True(await first.TryReserveAsync(church, channel, operation, targets.Length, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            first.GetOrClaimUnlinkAsync(church, channel, operation, targets, ct));
        Assert.Equal(MenuCapacityDecision.Reserved, await first.BeginCleanupAsync(church, channel, operation, ct));
        var attempts = await Task.WhenAll(
            first.GetOrClaimUnlinkAsync(church, channel, operation, targets, ct),
            second.GetOrClaimUnlinkAsync(church, channel, operation, targets.Reverse().ToArray(), ct));
        Assert.Single(attempts, attempt => attempt.Submit);
        Assert.All(attempts, attempt => Assert.Null(attempt.RequestId));
        Assert.False((await second.GetOrClaimUnlinkAsync(church, channel, operation, targets, ct)).Submit);

        await Assert.ThrowsAsync<InvalidOperationException>(() => second.GetOrClaimUnlinkAsync(
            church, channel, operation, ["richmenu-one", "richmenu-other"], ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            second.GetOrClaimUnlinkAsync(database.Scope(), channel, operation, targets, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            second.GetOrClaimUnlinkAsync(church, otherChannel, operation, targets, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => second.GetOrClaimUnlinkAsync(
            church with { OrganizationId = Guid.NewGuid() }, channel, operation, targets, ct));

        await first.RecordUnlinkReceiptAsync(church, channel, operation, targets, "original-receipt", ct);
        var resumed = await second.GetOrClaimUnlinkAsync(church, channel, operation, targets, ct);
        Assert.False(resumed.Submit);
        Assert.Equal("original-receipt", resumed.RequestId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            second.RecordUnlinkReceiptAsync(church, channel, operation, targets, "different-receipt", ct));
        Assert.Equal(2, await database.ReadUsageAsync(channel));
    }

    /// <summary>
    /// 將測試資料庫退回第一版結構並保留已初始化的真實容量列。升版必須保留既有作業，
    /// 建立可用的回執表，而且同版重跑不得重建任何表。
    /// </summary>
    [Fact]
    public async Task MenuCapacity_UnlinkSchema_UpgradesWithoutReplacingExistingCapacity()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var store = database.CreateStore();
        var channel = Guid.NewGuid();
        await database.AddChannelAsync(channel);
        var church = database.Scope();
        var operation = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        Assert.True(await store.TryReserveAsync(church, channel, operation, 1, ct));
        await database.RestoreVersionOneShapeAsync();

        var maintenance = church with { TenantId = null };
        Assert.True(await store.InstallSchemaAsync(maintenance, ct));
        Assert.False(await store.InstallSchemaAsync(maintenance, ct));
        Assert.Equal(1, await store.ReadActiveQuantityAsync(church, channel, operation, ct));
        Assert.Equal(MenuCapacityDecision.Reserved, await store.BeginCleanupAsync(church, channel, operation, ct));
        Assert.True((await store.GetOrClaimUnlinkAsync(church, channel, operation, ["richmenu-one"], ct)).Submit);
    }

    /// <summary>
    /// 對真 LocalDB 及合成 LINE 回應注入已接受但尚在處理的批次，重建查證工作只能查原回執。
    /// 供應商成功前不得交出確認，交換目標組後也不得以原回執查詢。
    /// </summary>
    [Fact]
    public async Task MenuCapacity_UnlinkProof_UsesPersistedReceiptUntilConfirmed()
    {
        await using var database = await CapacityDatabase.CreateAsync();
        var channel = Guid.NewGuid();
        var church = database.Scope();
        var operation = Guid.NewGuid();
        var store = database.CreateStore();
        HashSet<string> targets = ["richmenu-" + new string('a', 32)];
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await database.AddChannelAsync(channel);
        Assert.True(await store.TryReserveAsync(church, channel, operation, 1, ct));
        Assert.Equal(MenuCapacityDecision.Reserved, await store.BeginCleanupAsync(church, channel, operation, ct));

        using var handler = new UnlinkProofHandler();
        using var transport = new HttpClient(handler, disposeHandler: false);
        using var sdk = new LineMessagingClient(transport, "synthetic-token");
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuJobLineLeaseFactory.ConfirmUnlinkAsync(
            store, sdk, church, channel, operation, targets, _ => { }, ct));
        Assert.Equal(1, handler.Submissions);
        Assert.Equal(1, handler.ProgressReads);

        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuJobLineLeaseFactory.ConfirmUnlinkAsync(
            database.CreateStore(), sdk, church, channel, operation,
            new HashSet<string> { "richmenu-" + new string('b', 32) }, _ => { }, ct));
        Assert.Equal(1, handler.ProgressReads);

        handler.Phase = "failed";
        await Assert.ThrowsAsync<InvalidOperationException>(() => MenuJobLineLeaseFactory.ConfirmUnlinkAsync(
            database.CreateStore(), sdk, church, channel, operation, targets, _ => { }, ct));
        handler.Phase = "succeeded";
        await MenuJobLineLeaseFactory.ConfirmUnlinkAsync(
            database.CreateStore(), sdk, church, channel, operation, targets, _ => { }, ct);
        Assert.Equal(1, handler.Submissions);
        Assert.Equal(3, handler.ProgressReads);
        Assert.Equal(1, await database.ReadUsageAsync(channel));
    }

    /// <summary>只在本測試內處理 SDK 原始請求，以合成回執驗證提交與續查的固定關聯。</summary>
    private sealed class UnlinkProofHandler : HttpMessageHandler
    {
        internal int Submissions { get; private set; }
        internal int ProgressReads { get; private set; }
        internal string Phase { get; set; } = "ongoing";

        /// <summary>唯一 POST 交回已接受，GET 驗原回執。全部回應由借用 SDK 處置，沒有外部連線。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/v2/bot/richmenu/batch", request.RequestUri!.AbsolutePath);
                Submissions++;
                var accepted = new HttpResponseMessage(HttpStatusCode.Accepted);
                accepted.Headers.Add("x-line-request-id", "original-receipt");
                return Task.FromResult(accepted);
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("?requestId=original-receipt", request.RequestUri!.Query);
            ProgressReads++;
            var completed = Phase == "ongoing" ? "" : ",\"completedTime\":\"2026-12-05T01:00:00Z\"";
            var content = "{\"phase\":\"" + Phase + "\",\"acceptedTime\":\"2026-12-05T00:00:00Z\"" + completed + "}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }
    }

    /// <summary>既有不明表只是部署衝突，不能靜默接管。額外資料表與原表內容都不改動。</summary>
    [Fact]
    public async Task MenuCapacity_ProvisioningRefusesPartialSchema()
    {
        await using var database = await CapacityDatabase.CreateAsync(installSchema: false);
        var store = database.CreateStore();
        var scope = database.Scope() with { TenantId = null };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await database.AddPartialSchemaAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.InstallSchemaAsync(scope, deadline.Token));

        Assert.Equal(1, await database.ReadMenuTableCountAsync());
        await database.VerifyPartialSchemaRowAsync();
    }

    /// <summary>單案擁有固定 LocalDB 上的一個全新資料庫。所有執行個體分享該庫的資料列。</summary>
    private sealed class CapacityDatabase : IAsyncDisposable
    {
        private const string Master = """
            Server=(localdb)\MSSQLLocalDB;Database=master;Integrated Security=true;Encrypt=true;Pooling=false;Connect Timeout=5;ConnectRetryCount=0;Enlist=false
            """;
        private readonly string name = "Gs2MenuCapacity_" + Guid.NewGuid().ToString("N");
        private readonly Guid organization = Guid.NewGuid();

        /// <summary>建立合成資料庫並安裝產品帳的結構，失敗亦清理當次唯一資料庫。</summary>
        internal static async Task<CapacityDatabase> CreateAsync(bool installSchema = true)
        {
            var database = new CapacityDatabase();
            try
            {
                await ExecuteAsync(Master, $"CREATE DATABASE [{database.name}]");
                if (installSchema)
                    await database.CreateStore().InstallSchemaAsync(database.Scope() with { TenantId = null }, default);
                return database;
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        /// <summary>每案的資料庫連線保留嚴格憑證檢查及關閉池化，跨 store 只共享資料庫。</summary>
        private string ConnectionString => new SqlConnectionStringBuilder(Master)
        {
            InitialCatalog = name
        }.ConnectionString;

        /// <summary>建立獨立的 store 及新的 SQL 連線工廠，組織由本案固定。</summary>
        internal SqlMenuCapacityStore CreateStore(int churches = 2, int systemReserved = 7)
        {
            var settings = new MenuSetBudgetOptions
            {
                ChannelBudget = churches * 12 + systemReserved + 12,
                SystemReservedMenus = systemReserved, ChurchesPerChannel = churches,
                PerChurchLimit = 12, SwapTemporaryMenus = 12, BulkLinkBatchSize = 100
            };
            return new SqlMenuCapacityStore(organization, () => new SqlConnection(ConnectionString), settings);
        }

        /// <summary>產生在固定測試組織內彼此獨立的合成教會範圍。</summary>
        internal JobScope Scope() => new("GoodShepherd2", organization, Guid.NewGuid());

        /// <summary>只建本案的單一衝突表，重現中斷或未知部署留下的物件。</summary>
        internal Task AddPartialSchemaAsync() => ExecuteAsync(ConnectionString,
            "CREATE TABLE dbo.Gs2MenuCapacityChannel (Dummy int NOT NULL); INSERT dbo.Gs2MenuCapacityChannel VALUES (1);");

        /// <summary>只在本案獨有 LocalDB 重建第一版的表集合與版本標記，保留原五表及其活動列。</summary>
        internal Task RestoreVersionOneShapeAsync() => ExecuteAsync(ConnectionString, """
            DROP TABLE dbo.Gs2MenuCapacityUnlink;
            EXEC sys.sp_updateextendedproperty @name = N'Gs2MenuCapacitySchemaVersion', @value = 1,
                @level0type = N'SCHEMA', @level0name = N'dbo',
                @level1type = N'TABLE', @level1name = N'Gs2MenuCapacityChannel';
            """);

        /// <summary>核對已部署的容量表數量，返回前釋放本案連線與命令。</summary>
        internal async Task<int> ReadMenuTableCountAsync()
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 5;
            command.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name LIKE N'Gs2MenuCapacity%';";
            return (int)(await command.ExecuteScalarAsync())!;
        }

        /// <summary>確認安裝遭拒後原表內容仍完整，資料庫連線屬於當次檢查。</summary>
        internal Task VerifyPartialSchemaRowAsync() => ExecuteAsync(ConnectionString,
            """
            IF (SELECT COUNT(*) FROM dbo.Gs2MenuCapacityChannel WHERE Dummy = 1) <> 1
                THROW 51000, 'Synthetic row lost.', 1;
            """);

        /// <summary>測試初始化確認是空白的 Channel 帳；參數均為本案產生的 GUID。</summary>
        internal Task AddChannelAsync(Guid channel) => ExecuteAsync(ConnectionString,
            "INSERT dbo.Gs2MenuCapacityChannel (OrganizationId, ChannelId, Used) VALUES (@organization, @channel, 0)",
            new SqlParameter("@organization", organization), new SqlParameter("@channel", channel));

        /// <summary>在本案資料表的明細 INSERT 階段注入錯誤，確保觸發點晚於 Channel 扣額。</summary>
        internal Task RejectReservationInsertAsync() => ExecuteAsync(ConnectionString,
            """
            CREATE TRIGGER dbo.Gs2MenuCapacityTestRejectInsert ON dbo.Gs2MenuCapacityReservation
            AFTER INSERT AS THROW 51000, 'Synthetic reservation insert failure.', 1;
            """);

        /// <summary>解除本案錯誤注入，讓另一個 store 可從持久狀態以原作業重試。</summary>
        internal Task RestoreReservationInsertAsync() => ExecuteAsync(ConnectionString,
            "DROP TRIGGER dbo.Gs2MenuCapacityTestRejectInsert");

        /// <summary>用獨立連線查詢已完成交易的帳，並斷言總數與明細加總一致。</summary>
        internal async Task<int> ReadUsageAsync(Guid channel)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 5;
            command.CommandText = """
                SELECT c.Used, COALESCE(SUM(r.Quantity), 0)
                FROM dbo.Gs2MenuCapacityChannel c
                LEFT JOIN dbo.Gs2MenuCapacityReservation r
                  ON r.OrganizationId = c.OrganizationId AND r.ChannelId = c.ChannelId
                WHERE c.OrganizationId = @organization AND c.ChannelId = @channel
                GROUP BY c.Used
                """;
            command.Parameters.Add(new SqlParameter("@organization", organization));
            command.Parameters.Add(new SqlParameter("@channel", channel));
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            var usage = reader.GetInt32(0);
            Assert.Equal(usage, reader.GetInt32(1));
            Assert.False(await reader.ReadAsync());
            return usage;
        }

        /// <summary>所有工作排空後只刪除本案資料庫。若仍有連線，清理逾時應使測試失敗。</summary>
        public async ValueTask DisposeAsync() => await ExecuteAsync(Master,
            $"IF DB_ID(N'{name}') IS NOT NULL DROP DATABASE [{name}]");

        /// <summary>執行本案 SQL 並在返回前關閉命令與連線，逾時上限涵蓋資料庫初始化和清理。</summary>
        private static async Task ExecuteAsync(string connectionString, string sql, params SqlParameter[] parameters)
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 15;
            command.CommandText = sql;
            command.Parameters.AddRange(parameters);
            await command.ExecuteNonQueryAsync();
        }
    }
}
