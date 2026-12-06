/*
檔案整體說明
目的與定位：驗證 G1-9 佈告欄單次伺服器查詢的教會、角色、小組與時間隔離。
主要功能與流程：以固定時間與合成資料測試全體及三種受限對象、跨教會拒絕、發布與到期邊界、
同名不同主鍵、重複正式主鍵、資料來源截斷，以及發布後呼叫端修改來源清單的情況。
使用邊界與維護：純同步測試獨占每案清單與純值，不連 D365 或 LINE。只驗證查詢規則與回傳快照，
Host 的會友、角色及小組權威接線另行驗證。測試結束不持有連線、背景工作或快取。
*/
using System;
using System.Linq;
using System.Threading;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Bulletin;

/// <summary>用正式資料形狀的合成列驗證公佈範圍及精確時間。</summary>
public sealed class AudienceFilterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 14, 0, 0, TimeSpan.Zero);
    private static readonly Guid Church = Guid.Parse("00000000-0000-4000-8000-000000000001");
    private static readonly Guid Group = Guid.Parse("00000000-0000-4000-8000-000000000002");
    private static readonly Guid Member = Guid.Parse("00000000-0000-4000-8000-000000000003");

    /// <summary>即使另一教會列指向同小組，或身份不具相應角色，也不能出現在輸出。</summary>
    [Fact]
    public void Bulletin_AudienceScope_ServerFiltered()
    {
        var all = Announcement(BulletinAudience.Everyone);
        var coworker = Announcement(BulletinAudience.Coworkers);
        var groupLeader = Announcement(BulletinAudience.GroupLeaders);
        var group = Announcement(BulletinAudience.Group) with { GroupId = Group };
        var foreign = group with { Id = Guid.NewGuid(), ChurchId = Guid.NewGuid() };
        var candidates = new[] { all, coworker, groupLeader, group, foreign };

        var ordinary = new BulletinViewer(Church, Member, false, false, null);
        Assert.Equal(all.Id, Assert.Single(AudienceFilter.Latest(candidates, ordinary, Now)).Id);

        var worker = ordinary with { IsCoworker = true, GroupId = Group };
        Assert.Equal(new[] { all.Id, coworker.Id, group.Id }.OrderBy(id => id),
            AudienceFilter.Latest(candidates, worker, Now).Select(row => row.Id).OrderBy(id => id));

        var leader = ordinary with { IsGroupLeader = true, GroupId = Guid.NewGuid() };
        Assert.Equal(new[] { all.Id, groupLeader.Id }.OrderBy(id => id),
            AudienceFilter.Latest(candidates, leader, Now).Select(row => row.Id).OrderBy(id => id));

        Assert.Empty(AudienceFilter.Latest(candidates, ordinary with { ContactId = Guid.Empty }, Now));
    }

    /// <summary>發布即刻可見，到期即刻排除，草稿與下架任何時候都不可見。</summary>
    [Fact]
    public void Bulletin_Expired_NotShown()
    {
        var visible = Announcement(BulletinAudience.Everyone) with { PublishedAt = Now, ExpiresAt = Now.AddTicks(1) };
        var expired = visible with { Id = Guid.NewGuid(), PublishedAt = Now.AddHours(-1), ExpiresAt = Now };
        var future = visible with { Id = Guid.NewGuid(), PublishedAt = Now.AddTicks(1), ExpiresAt = null };
        var draft = visible with { Id = Guid.NewGuid(), Status = BulletinStatus.Draft };
        var removed = visible with { Id = Guid.NewGuid(), Status = BulletinStatus.Withdrawn };

        Assert.Equal(visible.Id, Assert.Single(AudienceFilter.Latest(
            new[] { visible, expired, future, draft, removed }, new(Church, Member, false, false, null), Now)).Id);
    }

    /// <summary>最新五筆以時間及正式主鍵排序。相同標題保留，結果也與後續來源變更隔離。</summary>
    [Fact]
    public void Latest_UsesStableIdentityAndReturnsDetachedFive()
    {
        var rows = Enumerable.Range(1, 7).Select(index =>
            Announcement(BulletinAudience.Everyone) with { PublishedAt = Now.AddHours(-index) }).ToArray();
        rows[1] = rows[1] with { PublishedAt = rows[0].PublishedAt };
        var result = AudienceFilter.Latest(rows.AsEnumerable().Reverse().ToArray(), new(Church, Member, false, false, null), Now);
        var expected = rows.Take(2).OrderBy(row => row.Id).Concat(rows.Skip(2).Take(3)).ToArray();
        Assert.Equal(expected, result);
        var published = AudienceFilter.Latest(rows, new(Church, Member, false, false, null), Now);
        rows[0] = default;
        Assert.Equal(expected, published);
    }

    /// <summary>重複與空正式主鍵、來源截斷及取消均讓整批停止發布。</summary>
    [Fact]
    public void InvalidBatches_DoNotPublish()
    {
        var row = Announcement(BulletinAudience.Everyone);
        var viewer = new BulletinViewer(Church, Member, false, false, null);
        Assert.Throws<InvalidOperationException>(() => AudienceFilter.Latest(
            new[] { row, row with { Status = BulletinStatus.Draft } }, viewer, Now));
        Assert.Throws<InvalidOperationException>(() => AudienceFilter.Latest(
            new[] { row with { Id = Guid.Empty } }, viewer, Now));
        Assert.Throws<InvalidOperationException>(() => AudienceFilter.Latest(new[] { row }, viewer, Now, hasMoreRecords: true));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => AudienceFilter.Latest(
            new[] { row }, viewer, Now, cancellationToken: cancellation.Token));
    }

    /// <summary>在同教會產生一列已發布的合成佈告。所有標題刻意相同。</summary>
    private static BulletinRow Announcement(BulletinAudience audience) =>
        new(Guid.NewGuid(), Church, "同一標題", BulletinStatus.Published, audience, null, Now.AddHours(-1), null);
}
