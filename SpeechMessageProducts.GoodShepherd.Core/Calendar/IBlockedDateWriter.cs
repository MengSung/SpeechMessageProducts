/*
檔案整體說明
目的與定位：G3-1 向服事排班及差勤交付共用無法服事日寫入契約，對應 G3-0 的 new_blockeddate。
主要功能與流程：從已授權同工與核定原案定位一筆日期區間，保存 ChurchDate 純日期與來源版本。
伺服器生成正式主鍵，D365 以同一主鍵的 D 格式填入 CR-A-012 替代鍵。停用保留墓碑版本，避免舊核准晚到時覆蓋撤除。
使用邊界與維護：來源先驗組織、教會、同工、委派及日期用途，權威交易再次確認範圍、來源版本及資料列版本。
取消及非同步連線由正式介接擁有並等候釋放；本檔只傳純值，不保存病假原因、附件、憑證或資料庫連線。
無背景作業或快取。離線測試確認日期沒有經主機時區移日、同人鍵與撤除重播；Phase 11 DateOnly 行為仍須實機讀回。
正式介接須核對來源版本欄及同交易權威來源或已提交意圖，資料不足就拒絕。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Calendar;

/// <summary>已核准原案的單段不可服事日期，日期含起日與迄日，不把牆上午夜換算為 UTC。</summary>
/// <param name="Scope">伺服器驗證的正式組織、教會、同工與當下教會時區。</param>
/// <param name="Source">個人標記或已核准請假明細的正式識別。</param>
/// <param name="StartsOn">包含在區間內的第一個純日期。</param>
/// <param name="EndsOn">包含在區間內的最後一個純日期。</param>
/// <param name="SourceVersion">已提交的正式來源版本。</param>
/// <param name="Active">是否套用封鎖日。撤除使用 false 保存防重版本。</param>
/// <param name="ExpectedRowVersion">選用的正式列版本，未指定仍須原子比對來源版本。</param>
public sealed record BlockedDateChange(CalendarScope Scope, CalendarSource Source, ChurchDate StartsOn, ChurchDate EndsOn,
    long SourceVersion, bool Active, long? ExpectedRowVersion = null)
{
    /// <summary>得到唯一正式主鍵。相同教會與同工的不同來源明細不能用相同顯示日期合併。</summary>
    public Guid GetBlockedDateId()
    {
        Scope.Validate();
        Source.Validate();
        if (Source.Kind is not (CalendarSourceKind.Manual or CalendarSourceKind.ApprovedLeave))
            throw new ArgumentException("無法服事日須來自人工標記或權威請假明細。");

        return DeterministicGuid.Create("Gs2.Calendar.BlockedDate.v1", Scope.OrganizationId, Scope.ChurchId,
            Scope.ContactId, (int)Source.Kind, Source.Id);
    }

    /// <summary>檢查日期和版本後建立一筆完整候選，純日期保持原值，不做瞬間換算。</summary>
    internal BlockedDateSnapshot ToCandidate()
    {
        if (EndsOn.ToDateTime() < StartsOn.ToDateTime() || SourceVersion <= 0 || ExpectedRowVersion is <= 0)
            throw new ArgumentException("無法服事日的日期或版本無效。");

        return new BlockedDateSnapshot(GetBlockedDateId(), Scope, Source, StartsOn, EndsOn, SourceVersion, Active, 0);
    }

    /// <summary>一般診斷省略個人範圍、日期與來源資料。</summary>
    public override string ToString() => nameof(BlockedDateChange);
}

/// <summary>權威正式封鎖兼具人員及來源身份，呈現服事候選前仍需核對本次教會及同工。</summary>
/// <param name="Id">資料庫正式主鍵。</param>
/// <param name="Scope">受影響同工的權威組織、教會及人員。</param>
/// <param name="Source">與原核定來源相同的正式識別。</param>
/// <param name="StartsOn">第一個封鎖純日期。</param>
/// <param name="EndsOn">最後一個封鎖純日期。</param>
/// <param name="SourceVersion">最新已確認的業務投影版本。</param>
/// <param name="Active">仍生效時為真；已撤除墓碑不發布給排班。</param>
/// <param name="RowVersion">持久層正式列版本。</param>
public sealed record BlockedDateSnapshot(Guid Id, CalendarScope Scope, CalendarSource Source, ChurchDate StartsOn,
    ChurchDate EndsOn, long SourceVersion, bool Active, long RowVersion)
{
    /// <summary>一般診斷摘要不展開人員來源與日期。</summary>
    public override string ToString() => nameof(BlockedDateSnapshot);
}

/// <summary>由同工標記或核准請假的正式來源寫入不可服事日，不保存備註、附件或原因文字。</summary>
public interface IBlockedDateWriter
{
    /// <summary>
    /// 原子建／停用正式列並保留來源版本，先重驗當下授權及正式人員；
    /// 同一確定意圖重播不再寫入。結果未知沿原正式主鍵對帳，不換鍵、不刪除墓碑。
    /// </summary>
    Task<CalendarWriteReceipt> ApplyAsync(BlockedDateChange change, CancellationToken cancellationToken);
}
