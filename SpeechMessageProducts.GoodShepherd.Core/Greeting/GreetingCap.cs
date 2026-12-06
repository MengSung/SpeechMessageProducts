/*
檔案整體說明
目的與定位：G2-4 同教會當地日限額與同人同類型年度意圖的 Core 契約，對持久擁有者的純值做邊界重驗。
主要功能與流程：先核對持久年鍵及正式 claim；新意圖在同一交易保留日槽，不以分開查總數與建立近似。
終態與額度同步提交，拒絕明確未接受才釋放；未知保留原槽與原鍵。已滿在同交易寫入固定略過回執。
使用邊界與維護：組織、教會、Contact 與日期必須來自已驗資料。Core 不建立 SQL、SDK、背景工作、
進程鎖或持久資料；部署 adapter 是每筆短期交易與連線的唯一擁有者，不得把其租約留到 LINE 網路工作。
正式持久 owner 負責併行、版本條件、有限逾時、取消後確定排空及後續 D365 寫回。測試以合成 owner 驗證
同教會與跨教會額度、未知查回、原 claim 及嚴格生命週期，實際交易原子性須由部署 adapter 另行驗收。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Greeting;

/// <summary>固定年意圖，對應 new_greetinglog 的 Active 複合鍵，改日期或重排不產生第二個發送鍵。</summary>
/// <param name="Scope">已驗部署組織及教會。</param>
/// <param name="ContactId">該教會的正式 Contact。</param>
/// <param name="Kind">核定的生日或結婚紀念日。</param>
/// <param name="Year">預定發送的台北年度。</param>
public readonly record struct GreetingIntent(GreetingScope Scope, Guid ContactId, GreetingEventKind Kind, int Year)
{
    /// <summary>由不可改變的年意圖衍生同一 F5 業務鍵，不使用排程日時或日期版次。</summary>
    public Guid GetRetryKey()
    {
        if (Scope.OrganizationId == Guid.Empty || Scope.ChurchId == Guid.Empty || ContactId == Guid.Empty ||
            Kind is not (GreetingEventKind.Birthday or GreetingEventKind.WeddingAnniversary) || Year is < 1 or > 9999)
            throw new InvalidOperationException("祝福原意圖不完整。");

        return DeterministicGuid.Create("Gs2.Greeting.Intent.v1", Scope.OrganizationId, Scope.ChurchId, ContactId, (int)Kind, Year);
    }

    /// <summary>一般診斷不帶會友、教會或年意圖資料。</summary>
    public override string ToString() => nameof(GreetingIntent);
}

/// <summary>要求正式持久 owner 原子更新同教會當日額度及年意圖。</summary>
/// <param name="Intent">伺服器導出的正式年意圖。</param>
/// <param name="LocalDate">本次發送的台北曆日，只用於同教會額度分區。</param>
/// <param name="CardCode">有界原卡片代碼，確保待確認時仍可核對同一操作。</param>
/// <param name="MaximumPerDay">教會當次有效的每日上限。空值僅接受權威已確認不限。</param>
/// <param name="PolicyVersion">經重驗有效的政策版次，持久 owner 須拒絕失效設定或較舊版本覆蓋現行決策。</param>
public readonly record struct GreetingReserveRequest(GreetingIntent Intent, DateTime LocalDate, string CardCode,
    int? MaximumPerDay, int PolicyVersion)
{
    /// <summary>一般診斷只出名稱，避免記錄原收件資料。</summary>
    public override string ToString() => nameof(GreetingReserveRequest);
}

/// <summary>持久層取得且僅供同年意圖使用的套用憑據。</summary>
/// <param name="Intent">正式年意圖，也是 F5 原業務鍵來源。</param>
/// <param name="ReservationId">持久資料端唯一 claim 主鍵，只供原記錄完成或查回。</param>
/// <param name="LocalDate">這次實際保留或略過的台北曆日，改期後續查仍須保留原日。</param>
/// <param name="CardCode">原操作選擇，不可在未知狀態下換卡重送。</param>
public readonly record struct GreetingClaim(GreetingIntent Intent, Guid ReservationId, DateTime LocalDate, string CardCode)
{
    /// <summary>原 claim 只限同次工作傳遞，不加入普通診斷。</summary>
    public override string ToString() => nameof(GreetingClaim);
}

/// <summary>年意圖持久狀態。只有首次交易勝者有權開始發送。</summary>
public enum GreetingReservationState
{
    /// <summary>本次原子取得。僅可出現在首次 Reserve 結果，既有列查讀須回 Pending。</summary>
    Acquired = 1,
    /// <summary>既有原案只可同鍵查回，保留額度含在途。</summary>
    Pending,
    /// <summary>已確認 LINE 接受，保留額度，不冒稱手機送達。</summary>
    Accepted,
    /// <summary>達當日上限或授權明確撤銷，已記略過。</summary>
    Skipped,
    /// <summary>已確認 LINE 拒絕且沒有接受，不占保留額度。</summary>
    Failed
}

/// <summary>年意圖查詢或持久保留的完整純值結果。</summary>
/// <param name="Claim">原持久 claim 與分區，呼叫端仍須核對與原意圖吻合。</param>
/// <param name="State">唯一合法狀態，表示終態、保留中或當次取得。</param>
public readonly record struct GreetingReservation(GreetingClaim Claim, GreetingReservationState State);

/// <summary>由部署實作的唯一原子帳本介面，不能以記憶體字典當正式實作。</summary>
public interface IGreetingCapStore
{
    /// <summary>查當次原年鍵。成功零列才為空，故障、部分、未知或觀察不到穩定狀態必須保留原例外。</summary>
    Task<GreetingReservation?> ReadAsync(GreetingIntent intent, CancellationToken ct);

    /// <summary>在單一有界跨程序交易，依現行政策核對唯一年鍵及同教會同日的已送或未確認保留。
    /// 已滿只寫同一年度略過回執。允許時寫入原卡片與原日時並保留一個槽，後續同鍵只可見既有狀態。
    /// 持久故障或取消未知時必須在釋放連線後向上傳遞，不能回零或授予新 claim。</summary>
    Task<GreetingReservation> ReserveAsync(GreetingReserveRequest request, CancellationToken ct);

    /// <summary>以原 claim 條件、終態與同教會日槽在同一交易完成。相同已完成回執需冪等，
    /// 若保留同時存在且已證實無接受，才可釋放該原槽。呼叫端傳 None 時實作仍必須有獨立有界完成期限。</summary>
    Task CompleteAsync(GreetingClaim claim, GreetingDeliveryOutcome result, CancellationToken ct);
}

/// <summary>以正式純值防守持久 adapter 的完整分區。只借用 adapter，不保留 scope 或任何每次作業資源。</summary>
/// <param name="store">部署擁有的跨程序原子帳本。</param>
public sealed class GreetingCap(IGreetingCapStore store)
{
    /// <summary>既有年意圖只需核對原分區，不靠新一天的限額或卡片替換。</summary>
    internal async Task<GreetingReservation?> ReadAsync(GreetingIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await store.ReadAsync(intent, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (result is { } existing)
        {
            Verify(existing, intent);
            if (existing.State == GreetingReservationState.Acquired)
                throw new InvalidOperationException("祝福帳本的既有意圖不能重新取得。");
        }
        return result;
    }

    /// <summary>呼叫一次原子保留，並核對新取得的 claim 沿用同日同卡，不將錯誤列交發送。</summary>
    internal async Task<GreetingReservation> ReserveAsync(GreetingReserveRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await store.ReserveAsync(request, ct).ConfigureAwait(false);
        Verify(result, request.Intent);
        if (result.State == GreetingReservationState.Acquired &&
            (request.LocalDate != result.Claim.LocalDate || request.CardCode != result.Claim.CardCode))
            throw new InvalidOperationException("祝福額度保留不符原申請。");
        return result;
    }

    /// <summary>由已確認的回執完成同一持久列。失敗仍保留原年意圖供對帳，不能讓稍後的 caller 取消蓋掉結果。</summary>
    internal Task CompleteAsync(GreetingClaim claim, GreetingDeliveryOutcome result) =>
        store.CompleteAsync(claim, result, CancellationToken.None);

    /// <summary>持久 owner 回覆必須與原唯一鍵及台北年日一致，拒絕跨教會、沒有正規代碼或無效狀態。</summary>
    private static void Verify(GreetingReservation result, GreetingIntent intent)
    {
        var claim = result.Claim;
        if (claim.Intent != intent || claim.ReservationId == Guid.Empty || claim.LocalDate.Kind != DateTimeKind.Unspecified ||
            claim.LocalDate.TimeOfDay != TimeSpan.Zero || claim.LocalDate.Year != intent.Year ||
            !GreetingCardPicker.IsCardCode(claim.CardCode) ||
            result.State is < GreetingReservationState.Acquired or > GreetingReservationState.Failed)
            throw new InvalidOperationException("祝福帳本回執的正式身分或狀態不符。");
    }
}
