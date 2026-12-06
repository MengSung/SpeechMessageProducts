/*
檔案整體說明
目的與定位：將 G4-5 已核對的共通電子發票快照投影回原帳期，供後續 new_billingperiod 持久配接器使用。
主要功能與流程：沿用正式帳期、賣方、發票、狀態及來源版本，產出最小寫入指令。只在確認開立或存證時帶
票號，不將付款原單、買受人、原通道證據或其他帳務內容帶回帳期。重複與晚到快照由寫入者原子比較。
使用邊界與維護：服務借用唯一的帳期投影擁有者。取消只結束當次等候，重播沿用同一正式識別及版次。
無本機鎖、快取、連線或背景資源。正式配接者必須在固定組織及同教會範圍核對原帳期，以持久交易保護
版本單調及同意圖唯一，連線、資料保留與排空由正式擁有者管理。離線替身驗證並行與亂序不覆寫。
*/
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;

/// <summary>原帳期可安全保存的最小發票欄位，同一正式發票的版次不可倒退。</summary>
/// <param name="Source">權威帳期所在組織、教會及原列。</param>
/// <param name="SellerId">已核驗、只屬原開立意圖的賣方。</param>
/// <param name="InvoiceId">共通層正式發票識別。</param>
/// <param name="State">共通層已核驗的開立或存證狀態。</param>
/// <param name="Revision">比對重播與亂序的正式發票單調版次。</param>
/// <param name="InvoiceNumber">原發票的正式號碼；處理中、未知及待修正狀態無號碼。</param>
public sealed record BillingInvoiceStatusUpdate(
    BillingInvoiceSource Source, Guid SellerId, Guid InvoiceId, BillingInvoiceState State, ulong Revision,
    string? InvoiceNumber)
{
    /// <summary>避免一般診斷自動展開正式發票號碼。</summary>
    public override string ToString() => nameof(BillingInvoiceStatusUpdate);
}

/// <summary>原帳期狀態的唯一持久寫入邊界。</summary>
public interface IBillingInvoiceStatusStore
{
    /// <summary>
    /// 依組織、教會、帳期限制查寫，原子核對既有賣方與發票主鍵。相同完整版本或較舊版本為冪等略過，
    /// 同版不同內容、不同發票、終局倒退或票號變更及範圍不符須以安全錯誤阻止覆寫。
    /// 成功返回表示已確認寫入或安全略過。
    /// </summary>
    Task ApplyAsync(BillingInvoiceStatusUpdate update, CancellationToken cancellationToken);
}

/// <summary>沿用原帳期身分投影已核對的共通發票狀態，重播、版本與範圍原子性由持久層負責。</summary>
/// <param name="store">Host 所提供的帳期持久投影擁有者，委派期間借用。</param>
public sealed class InvoiceStatusWriter(IBillingInvoiceStatusStore store)
{
    /// <summary>只接受橋核對過的原發票快照並製作最小投影。結束後不保留付款或發票資料。</summary>
    internal Task ApplyAsync(InvoiceIssueSnapshot snapshot, CancellationToken cancellationToken) =>
        store.ApplyAsync(new BillingInvoiceStatusUpdate(snapshot.Intent.Source, snapshot.Intent.SellerId,
            snapshot.InvoiceId, snapshot.State, snapshot.Revision, snapshot.InvoiceNumber), cancellationToken);
}
