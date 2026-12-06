/*
檔案整體說明
目的與定位：驗證 G1-9 佈告草稿與狀態轉換候選，保護伺服器代碼、欄位容量及教會推出邊界。
主要功能與流程：以合成伺服器事件和同教會的小組查核結果建立草稿，模擬重送、異教會、到期及重複下架。
將狀態投影交給既有 AudienceFilter 驗證發布後可見、下架後立即排除。
使用邊界與維護：所有案例只用純值和各案擁有的輸入，不持有資料庫、LINE、時鐘或非同步資源。
正式持久層的替代鍵、列版本、稽核及寫入權限由 Host 測試另證。
*/
using System;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Bulletin;

/// <summary>鎖定佈告寫入規則及會友讀取對狀態的解讀，測試資料全為合成。</summary>
public sealed class BulletinServiceTests
{
    private static readonly Guid Church = Guid.Parse("00000000-0000-4000-8000-000000000021");
    private static readonly Guid OtherChurch = Guid.Parse("00000000-0000-4000-8000-000000000022");
    private static readonly Guid Operation = Guid.Parse("00000000-0000-4000-8000-000000000023");
    private static readonly Guid Group = Guid.Parse("00000000-0000-4000-8000-000000000024");
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

    /// <summary>相同伺服器事件可重送同一代碼，不同教會或事件各用自己的鍵。</summary>
    [Fact]
    public void DraftCode_IsStableAndScoped()
    {
        var draft = BulletinService.PrepareDraft(Church, Operation, "  週報  ", "本文", BulletinAudience.Everyone, null);
        Assert.Equal(Church, draft.ChurchId);
        Assert.Equal("週報", draft.Title);
        Assert.Equal("本文", draft.Body);
        Assert.True(Guid.TryParseExact(draft.Code, "D", out var code));
        Assert.NotEqual(Guid.Empty, code);
        Assert.Equal(draft.Code, BulletinService.PrepareDraft(
            Church, Operation, "週報", "本文", BulletinAudience.Everyone, null).Code);
        Assert.NotEqual(draft.Code, BulletinService.PrepareDraft(
            OtherChurch, Operation, "週報", "本文", BulletinAudience.Everyone, null).Code);
        Assert.NotEqual(draft.Code, BulletinService.PrepareDraft(
            Church, Guid.NewGuid(), "週報", "本文", BulletinAudience.Everyone, null).Code);
    }

    /// <summary>標題、本文及小組關聯不合契約時拒絕產出任何待提交候選。</summary>
    [Fact]
    public void Draft_ValidatesFieldLimitsAndGroupAuthority()
    {
        Assert.Throws<ArgumentException>(() => BulletinService.PrepareDraft(
            Church, Operation, " ", null, BulletinAudience.Everyone, null));
        Assert.Throws<ArgumentException>(() => BulletinService.PrepareDraft(
            Church, Operation, new string('標', 101), null, BulletinAudience.Everyone, null));
        Assert.Throws<ArgumentException>(() => BulletinService.PrepareDraft(
            Church, Operation, "週報", new string('文', 4001), BulletinAudience.Everyone, null));
        Assert.Throws<ArgumentException>(() => BulletinService.PrepareDraft(
            Church, Operation, "週報", null, BulletinAudience.Group, new(OtherChurch, Group)));
        Assert.Throws<ArgumentException>(() => BulletinService.PrepareDraft(
            Church, Operation, "週報", null, BulletinAudience.Group, null));
        Assert.Throws<ArgumentException>(() => BulletinService.PrepareDraft(
            Church, Operation, "週報", null, BulletinAudience.Everyone, new(Church, Group)));
        Assert.Equal(Group, BulletinService.PrepareDraft(
            Church, Operation, new string('標', 100), new string('文', 4000),
            BulletinAudience.Group, new(Church, Group)).GroupId);
    }

    /// <summary>同一正式列發布後能讀取，下架後不可再讀或用重送恢復發布。</summary>
    [Fact]
    public void PublishedThenWithdrawn_PreservesIdentityAndOriginalTime()
    {
        var draft = StoredDraft();
        var viewer = new BulletinViewer(Church, Guid.NewGuid(), false, false, null);
        var published = BulletinService.Publish(Church, draft, Now);
        Assert.Equal(draft.Id, published.Id);
        Assert.Equal(Now, published.PublishedAt);
        Assert.Equal(published, BulletinService.Publish(Church, published, Now.AddSeconds(1)));
        Assert.Equal(published, Assert.Single(AudienceFilter.Latest(new[] { published }, viewer, Now)));

        var withdrawn = BulletinService.Withdraw(Church, published);
        Assert.Equal(draft.Id, withdrawn.Id);
        Assert.Equal(Now, withdrawn.PublishedAt);
        Assert.Equal(withdrawn, BulletinService.Withdraw(Church, withdrawn));
        Assert.Empty(AudienceFilter.Latest(new[] { withdrawn }, viewer, Now));
        Assert.Throws<InvalidOperationException>(() => BulletinService.Publish(Church, withdrawn, Now.AddSeconds(1)));
    }

    /// <summary>異教會、缺正式主鍵、已過期草稿及草稿直接下架皆遭拒絕。</summary>
    [Fact]
    public void Transitions_RejectInvalidSourceAndExpiry()
    {
        var draft = StoredDraft();
        Assert.Throws<InvalidOperationException>(() => BulletinService.Publish(OtherChurch, draft, Now));
        Assert.Throws<InvalidOperationException>(() => BulletinService.Publish(
            Church, draft with { Id = Guid.Empty }, Now));
        Assert.Throws<InvalidOperationException>(() => BulletinService.Publish(
            Church, draft with { ExpiresAt = Now }, Now));
        Assert.Throws<InvalidOperationException>(() => BulletinService.Withdraw(Church, draft));
    }

    /// <summary>合成由伺服器讀回的同教會正式草稿，缺發布時間是草稿的正常狀態。</summary>
    private static BulletinRow StoredDraft() =>
        new(Guid.NewGuid(), Church, "週報", BulletinStatus.Draft, BulletinAudience.Everyone, null, null, Now.AddDays(1));
}
