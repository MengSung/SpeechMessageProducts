/*
檔案整體說明
目的與定位：CX-034 的權威時鐘判定，以已提交的固定節點和啟動記錄校驗同一啟動階段的單調 UTC。
主要流程：比對正式節點、啟動識別、計數頻率與證據有效期間，從錨點與單調刻度推導 UTC，
並同時檢查牆鐘漂移與已獨立提交的高水位。有效時回傳權威世代與單調 UTC，由父交易驗到期。
信任與生命週期：兩份輸入皆只能來自伺服器執行環境及已驗的時鐘服務。外部 TimeProvider、
Caller 值與事務內未提交的值不能提供權威。錨點讀取只借用一次父交易的 SDK 執行一次有界唯讀查詢；獨立取樣器擁有寫入、續租與時鐘同步，本檔不持有計時器、連線、靜態可變資料或背景工作。
失敗及驗證：缺正確的開機證據、誤差超限、判斷溢位或落後高水位會拒絕。實際節點與外部權威的取得另由部署及實機讀回驗證。
*/
using System;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>輪次外獨立提交的權威時間錨點。有效期限、誤差上限均來自已驗的主機維運設定。</summary>
/// <param name="Node">核定的單一 D365 節點。</param>
/// <param name="Boot">實際同一啟動階段的權威識別。</param>
/// <param name="Epoch">取樣機制每次變更時遞增的持久世代。</param>
/// <param name="AnchorUtc">錨點在同步健康時的 UTC。</param>
/// <param name="AnchorCounter">同一時刻的單調刻度。</param>
/// <param name="Frequency">採樣器每秒刻度。</param>
/// <param name="CommittedHighWaterUtc">與應用交易分開提交通過的最小 UTC。</param>
/// <param name="ValidThroughUtc">到這個 UTC 起不得使用此錨點。</param>
/// <param name="MaximumWallSkew">同步監控核定的最大誤差。</param>
internal sealed record F12ClockAnchor(string Node, Guid Boot, int Epoch, DateTime AnchorUtc,
    long AnchorCounter, long Frequency, DateTime CommittedHighWaterUtc, DateTime ValidThroughUtc, TimeSpan MaximumWallSkew);

/// <summary>單次 Action 取得的同機器權威觀察，不允許用戶或其他主機的時間代入。</summary>
/// <param name="Node">從實際伺服器驗出的機器識別。</param>
/// <param name="Boot">從伺服器取得且可核對的啟動識別。</param>
/// <param name="Counter">本機同啟動單調來源的當下刻度。</param>
/// <param name="Frequency">該來源當下正式頻率。</param>
/// <param name="WallUtc">同機器當下 UTC，僅用於檢查偏移與回退。</param>
internal sealed record F12ClockObservation(string Node, Guid Boot, long Counter, long Frequency, DateTime WallUtc);

/// <summary>從獨立權威與當次觀察驗證時間，減少應用時鐘回退造成兩主機判斷不同的可能。</summary>
internal static class F12ClockAuthority
{
    private const string TestNode = "D365APP01";
    private const string Table = "new_f12clockauthority";

    /// <summary>只讀固定測試節點的獨立錨點列，不接受原案、操作者或外部參數選擇節點。</summary>
    /// <remarks>服務必須由固定 goodshepherd20 父交易借出，並已驗證正式角色與已發布鍵。
    /// SDK 發生錯誤時保留原例外。沒有唯一正式列或缺欄時，父交易須中止，不能以本機 UTC 取代。</remarks>
    internal static F12ClockAnchor ReadCommittedAnchor(IOrganizationService service)
    {
        var query = new QueryExpression(Table)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_host", "new_bootidentity", "new_epoch", "new_anchorutc",
                "new_anchorticks", "new_tickfrequency", "new_highwaterutc", "new_validthroughutc", "new_maxwallskewms"),
        };
        query.Criteria.AddCondition("new_name", ConditionOperator.Equal, TestNode);
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count != 1)
            throw Rejected();

        var row = result.Entities[0];
        if (row.LogicalName != Table || row.Id == Guid.Empty ||
            ReadValue<string>(row, "new_name") != TestNode || ReadValue<string>(row, "new_host") != TestNode)
            throw Rejected();

        var bootText = ReadValue<string>(row, "new_bootidentity");
        if (!Guid.TryParseExact(bootText, "D", out var boot) || boot == Guid.Empty ||
            boot.ToString("D") != bootText)
            throw Rejected();

        return new F12ClockAnchor(TestNode, boot, ReadValue<int>(row, "new_epoch"),
            ReadValue<DateTime>(row, "new_anchorutc"), ReadCounter(row, "new_anchorticks"),
            ReadCounter(row, "new_tickfrequency"), ReadValue<DateTime>(row, "new_highwaterutc"),
            ReadValue<DateTime>(row, "new_validthroughutc"),
            TimeSpan.FromMilliseconds(ReadValue<int>(row, "new_maxwallskewms")));
    }

    /// <summary>欄位必須存在且符合 SDK 型別。缺值不能以零或預設日期補齊。</summary>
    private static T ReadValue<T>(Entity row, string name) =>
        row.Attributes.TryGetValue(name, out var value) && value is T typed ? typed : throw Rejected();

    /// <summary>以完整 Int64 承接單調刻度，拒絕帶符號、空白或溢位的非規範字串。</summary>
    private static long ReadCounter(Entity row, string name)
    {
        var text = ReadValue<string>(row, name);
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var counter) &&
            counter.ToString(CultureInfo.InvariantCulture) == text ? counter : throw Rejected();
    }

    /// <summary>同一啟動階段的刻度推導 UTC，只有健康且不落後已提交高水位的時間能進入保留事務。</summary>
    internal static F12Time Read(F12ClockAnchor anchor, F12ClockObservation observation)
    {
        if (anchor.Node != TestNode || observation.Node != TestNode || anchor.Boot == Guid.Empty ||
            observation.Boot != anchor.Boot || anchor.Epoch <= 0 || anchor.Frequency <= 0 ||
            observation.Frequency != anchor.Frequency || anchor.AnchorCounter < 0 || observation.Counter < anchor.AnchorCounter ||
            anchor.MaximumWallSkew <= TimeSpan.Zero || anchor.AnchorUtc.Kind != DateTimeKind.Utc ||
            anchor.ValidThroughUtc.Kind != DateTimeKind.Utc || anchor.CommittedHighWaterUtc.Kind != DateTimeKind.Utc ||
            observation.WallUtc.Kind != DateTimeKind.Utc || anchor.CommittedHighWaterUtc < anchor.AnchorUtc ||
            anchor.CommittedHighWaterUtc >= anchor.ValidThroughUtc || observation.WallUtc < anchor.CommittedHighWaterUtc)
            throw Rejected();

        // 用 decimal 先做比例換算避免長期運轉的刻度乘數溢位，最後只保留已經過去的整數 tick。
        var elapsedTicks = (decimal)(observation.Counter - anchor.AnchorCounter) * TimeSpan.TicksPerSecond / anchor.Frequency;
        if (elapsedTicks > DateTime.MaxValue.Ticks - anchor.AnchorUtc.Ticks)
            throw Rejected();
        var derived = anchor.AnchorUtc.AddTicks((long)elapsedTicks);
        if (derived < anchor.CommittedHighWaterUtc || derived >= anchor.ValidThroughUtc ||
            observation.WallUtc >= anchor.ValidThroughUtc ||
            Math.Abs(derived.Ticks - observation.WallUtc.Ticks) > anchor.MaximumWallSkew.Ticks)
            throw Rejected();
        return new F12Time(derived, anchor.Epoch);
    }

    /// <summary>不把時鐘、採樣環境、伺服器狀態或回合值帶入用戶可見錯誤。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_CLOCK_AUTHORITY_REJECTED");
}
