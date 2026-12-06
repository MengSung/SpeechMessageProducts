/*
檔案整體說明
目的與定位：驗證 G1-9「我的通知」只能發布當次已驗會友的個人事項。
主要功能與流程：以同教會其他會友、另一教會同會友、同標題及不同種類同來源鍵等合成資料，驗證個人範圍、穩定識別及完整快照。
使用邊界與維護：各案獨占清單與取消權杖，驗證截斷及取消均拒絕發布。沒有 D365、LINE、背景工作或共用狀態。
*/
using System;
using System.Linq;
using System.Threading;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Bulletin;

/// <summary>使用合成個人事項驗證發布規則，正式身份及資料來源由 Host 整合另驗。</summary>
public sealed class MyNoticesQueryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 14, 0, 0, TimeSpan.Zero);
    private static readonly Guid Church = Guid.Parse("00000000-0000-4000-8000-000000000011");
    private static readonly Guid Member = Guid.Parse("00000000-0000-4000-8000-000000000012");

    /// <summary>同教會其他會友及異教會都排除，管理資格不能擴大個人查詢範圍。</summary>
    [Fact]
    public void MyNotices_OnlyOwnItems()
    {
        var own = Notice(MyNoticeKind.ApprovalResult);
        var other = own with { ContactId = Guid.NewGuid(), Id = Guid.NewGuid() };
        var foreign = own with { ChurchId = Guid.NewGuid(), Id = Guid.NewGuid() };
        var rows = new[] { other, foreign, own };
        var viewer = new BulletinViewer(Church, Member, true, true, Guid.NewGuid());

        var first = MyNoticesQuery.ForViewer(rows, viewer);
        var second = MyNoticesQuery.ForViewer(rows, viewer with { ContactId = other.ContactId });
        Assert.Equal(own, Assert.Single(first));
        Assert.Equal(other, Assert.Single(second));
        Assert.Empty(MyNoticesQuery.ForViewer(rows, viewer with { ContactId = Guid.Empty }));
    }

    /// <summary>同名事項及不同類別共用來源主鍵均保留，且結果與後續來源變更隔離。</summary>
    [Fact]
    public void OwnedRows_KeepDistinctTypedIdentityAndReturnDetachedSnapshot()
    {
        var fee = Notice(MyNoticeKind.RegistrationPayment);
        var approval = fee with { Kind = MyNoticeKind.ApprovalResult, OccurredAt = Now.AddMinutes(-1) };
        var service = Notice(MyNoticeKind.ServiceResponse);
        var leave = Notice(MyNoticeKind.LeaveApproval);
        var input = new[] { approval, service, leave, fee };
        var result = MyNoticesQuery.ForViewer(input, new(Church, Member, false, false, null));

        input[0] = default;
        Assert.Equal(4, result.Count);
        Assert.Equal(approval, result[3]);
        Assert.Contains(fee, result);
        Assert.Contains(service, result);
        Assert.Contains(leave, result);
    }

    /// <summary>同類重複正式主鍵、空鍵、不明類別、批次截斷及取消皆不發布部分結果。</summary>
    [Fact]
    public void InvalidSource_DoesNotPublishPartialResults()
    {
        var row = Notice(MyNoticeKind.ApprovalResult);
        var viewer = new BulletinViewer(Church, Member, false, false, null);
        Assert.Throws<InvalidOperationException>(() => MyNoticesQuery.ForViewer(
            new[] { row, row with { Title = "不同標題" } }, viewer));
        Assert.Throws<InvalidOperationException>(() => MyNoticesQuery.ForViewer(
            new[] { row, row with { Id = Guid.Empty } }, viewer));
        Assert.Throws<InvalidOperationException>(() => MyNoticesQuery.ForViewer(
            new[] { row with { Kind = (MyNoticeKind)999 } }, viewer));
        Assert.Throws<InvalidOperationException>(() => MyNoticesQuery.ForViewer(new[] { row }, viewer, hasMoreRecords: true));
        var overflow = Enumerable.Repeat(row, MyNoticesQuery.MaximumCandidates + 1).ToArray();
        Assert.Throws<InvalidOperationException>(() => MyNoticesQuery.ForViewer(overflow, viewer));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => MyNoticesQuery.ForViewer(
            new[] { row }, viewer, cancellationToken: cancellation.Token));
    }

    /// <summary>建立同標題的合成通知投影，各列保有來源識別。</summary>
    private static MyNoticeRow Notice(MyNoticeKind kind) =>
        new(Guid.NewGuid(), Church, Member, kind, "同一個人事項", Now);
}
