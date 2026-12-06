/*
檔案整體說明
目的與定位：依核定的 04 補充，組裝 G1-9 當次 Reply 的過渡期第二、第三張卡。
主要功能與流程：只啟用本人 F9 審核查詢，要求唯一來源。成功查詢後驗證資料歸屬與完整性，再交付純值。
使用邊界與維護：已驗會友、原事件的 LINE 主體與正式 Channel 由外層同次查詢提供。只借用當次 SDK，
查詢及驗證結束才歸還租約。無跨事件狀態、外部推播或重試。來源缺項拒絕交付，故障交原診斷。
*/
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>當次公告事件已驗的正式會友、配發 Channel 主鍵與 LINE 綁定。</summary>
internal sealed record BulletinNoticeScope(BulletinViewer Viewer, Guid ChannelId, string Subject)
{
    /// <summary>診斷只輸出型別，不保留 LINE 主體與會友資料。</summary>
    public override string ToString() => nameof(BulletinNoticeScope);
}

/// <summary>一種正式本人通知的查詢來源，執行於已驗組織及會友範圍。</summary>
internal interface IBulletinPersonalNoticeSource
{
    /// <summary>唯一正式通知分類，用於驗證供應來源及資料識別。</summary>
    MyNoticeKind Kind { get; }

    /// <summary>讀取完整有界的本人通知候選，資料缺欄、錯配或截斷時回報故障。</summary>
    IReadOnlyList<MyNoticeRow> Read(IOrganizationService service, BulletinNoticeScope scope, DateTimeOffset asOf, CancellationToken ct);
}

/// <summary>G1 過渡期只讀已啟用的本人 F9，依 CX-028 交付週行事曆的未提供提示。</summary>
internal sealed class D365BulletinReplySupplementSource(
    IEnumerable<IBulletinPersonalNoticeSource> noticeSources) : IBulletinReplySupplementSource
{
    /// <summary>缺少來源時不交付；重複啟用、錯範圍與超量資料中止整則回覆。</summary>
    public BulletinReplySupplement? Read(IOrganizationService service, BulletinNoticeScope scope, DateTimeOffset asOf, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sources = noticeSources.Where(source => source.Kind == MyNoticeKind.ApprovalResult).Take(2).ToArray();
        if (sources.Length == 0)
            return null;
        if (sources.Length != 1)
            throw new InvalidOperationException("本人審核通知有重複的權威來源。");

        var rows = sources[0].Read(service, scope, asOf, ct);
        ct.ThrowIfCancellationRequested();
        if (rows.Count > MyNoticesQuery.MaximumCandidates ||
            rows.Any(row => row.Kind != MyNoticeKind.ApprovalResult || row.ChurchId != scope.Viewer.ChurchId ||
                row.ContactId != scope.Viewer.ContactId))
            throw new InvalidOperationException("本人通知批次來源或歸屬不完整。");

        var snapshot = MyNoticesQuery.ForViewer(rows, scope.Viewer, cancellationToken: ct);
        return new BulletinReplySupplement([], snapshot, RegistrationOnlyNotices: true);
    }
}
