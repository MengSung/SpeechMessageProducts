/*
檔案整體說明
目的與定位：將 G1-9 第二及第三張卡所需的核定來源收斂為一次完整 Reply 候選。
主要功能與流程：完整來源包含一份週行事曆及四種本人通知。依正式來源種類辨識唯一實作，
任一缺項回空。逐份完成資料驗證後將同教會、同會友的純值提交同一 Reply 讀取器。
使用邊界與維護：只借用同事件的 SDK 與取消，來源無權保留跨事件資料。SDK 由外層租約排空；
來源或整批超量時維持明確失敗，無部分 Reply、背景重試或持久化。合成測試驗證來源缺項阻擋查詢。
*/
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>一種正式本人通知的查詢來源，執行於已驗組織及會友範圍。</summary>
internal interface IBulletinPersonalNoticeSource
{
    /// <summary>唯一正式通知分類，用於驗證供應來源及資料識別。</summary>
    MyNoticeKind Kind { get; }

    /// <summary>讀取完整有界的本人通知候選，資料缺欄、錯配或截斷時回報故障。</summary>
    IReadOnlyList<MyNoticeRow> Read(IOrganizationService service, BulletinViewer viewer, DateTimeOffset asOf, CancellationToken ct);
}

/// <summary>已核定的週行事曆來源，使用教會時區和會友範圍交付當週活動。</summary>
internal interface IBulletinWeeklyCalendarSource
{
    /// <summary>交付已核定的資料候選，資料源若仍未就緒，回空值而非空清單。</summary>
    IReadOnlyList<BulletinCalendarRow>? Read(IOrganizationService service, BulletinViewer viewer, DateTimeOffset asOf, CancellationToken ct);
}

/// <summary>將完整的三張卡來源與目前會友範圍交由外層 Reply 組裝。</summary>
internal sealed class D365BulletinReplySupplementSource(IBulletinWeeklyCalendarSource calendar,
    IEnumerable<IBulletinPersonalNoticeSource> noticeSources) : IBulletinReplySupplementSource
{
    private static readonly MyNoticeKind[] AllKinds = Enum.GetValues<MyNoticeKind>();

    /// <summary>四類來源與週行事曆都可用才交付候選。來源分類、教會或本人錯配均停止發布。</summary>
    public BulletinReplySupplement? Read(IOrganizationService service, BulletinViewer viewer, DateTimeOffset asOf, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sources = noticeSources.ToDictionary(source => source.Kind);
        if (sources.Count != AllKinds.Length || AllKinds.Any(kind => !sources.ContainsKey(kind)))
            return null;
        if (calendar.Read(service, viewer, asOf, ct) is not { } week)
            return null;

        var notices = new List<MyNoticeRow>();
        foreach (var source in sources.Values)
        {
            ct.ThrowIfCancellationRequested();
            var rows = source.Read(service, viewer, asOf, ct);
            if (rows.Count > MyNoticesQuery.MaximumCandidates - notices.Count ||
                rows.Any(row => row.Kind != source.Kind || row.ChurchId != viewer.ChurchId || row.ContactId != viewer.ContactId))
                throw new InvalidOperationException("本人通知批次來源或歸屬不完整。");
            notices.AddRange(rows);
        }

        var snapshot = MyNoticesQuery.ForViewer(notices, viewer, cancellationToken: ct);
        return new BulletinReplySupplement(week, snapshot);
    }
}
