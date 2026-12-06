/*
檔案整體說明
目的與定位：G4-3 的同 Channel 每日對帳規則，供外層排程以核定範圍提取同月累計用量並發布快照。
主要功能與流程：先驗組織、產品、正式數字 Channel 與台北日期，再讀同範圍的 F5 計帳及 LINE 用量。
差異嚴格大於 LINE 累計的 3％ 才要求告警。平台與帳本均零視為相符，LINE 零而帳本有值則要求查證。
使用邊界與維護：讀取埠負責各來源受限連線期限、憑證隔離與排空，寫入埠按同日鍵原子保存快照及差異待辦。
本核心工作只等待單一同源快照，不建立計時器、排程、快取、SDK 或背景工作。取消及失敗不得當零使用量。
*/
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Quota;

/// <summary>由排程固定的對帳等價範圍，兩來源須屬同一台北取樣日及累計月。</summary>
/// <param name="OrganizationId">Host 固定組織。</param>
/// <param name="Product">Host 固定產品（不可混合跨產品帳目）。</param>
/// <param name="ChannelKey">權威通道資料目錄證明的數字鍵。</param>
/// <param name="TaipeiDay">本輪台北日 YYYYMMDD。</param>
public sealed record QuotaChannelDay(Guid OrganizationId, string Product, string ChannelKey, int TaipeiDay)
{
    /// <summary>診斷不直接展開通道識別。</summary>
    public override string ToString() => nameof(QuotaChannelDay);
}

/// <summary>同範圍帳本與 LINE 月累計的唯讀數字。</summary>
/// <param name="Scope">核對後的同一正式對帳範圍。</param>
/// <param name="AccountedMessages">已確認接受且 LINE 有計費的訊息數，含平台吸收推播，不含 Reply。</param>
/// <param name="ProviderMessages">LINE 端已確認的同範圍月累計數。</param>
public sealed record QuotaUsageReading(QuotaChannelDay Scope, long AccountedMessages, long ProviderMessages);

/// <summary>供儲存層發行單一日期快照的已驗投影。</summary>
/// <param name="Scope">原組織、產品、Channel 與台北日。</param>
/// <param name="AccountedMessages">包含平台吸收推播且已確認的帳本月累計。</param>
/// <param name="ProviderMessages">LINE 端已確認月累計。</param>
/// <param name="NeedsAlert">是否應原子保存差異待辦，供正式檢視表和通知 owner 消費。</param>
public sealed record QuotaUsageSnapshot(QuotaChannelDay Scope, long AccountedMessages, long ProviderMessages, bool NeedsAlert);

/// <summary>對帳資料 owner 借用核定正式 Channel 憑證及帳本，投影純值後釋放本輪資源。</summary>
public interface IQuotaReconcilePort
{
    /// <summary>讀同一 Channel、累計期間及當輪截止點的帳本和權威 LINE 用量，缺證或部分查詢失敗即錯誤。</summary>
    Task<QuotaUsageReading> ReadAsync(QuotaChannelDay scope, CancellationToken ct);

    /// <summary>按當日正式等價鍵原子發布一筆快照和所需告警，確認同值重播，異值須走已核定的更正流程。</summary>
    Task PublishAsync(QuotaUsageSnapshot snapshot, CancellationToken ct);
}

/// <summary>一次受限對帳工作由外層排程擁有，不會自行延伸到其他 Channel 或時間。</summary>
public sealed class QuotaReconcileJob(IQuotaReconcilePort port)
{
    /// <summary>完成同 Scope 確定讀回才發布快照。規格使用百分比上限 3％，比較時不先取整。</summary>
    public async Task RunAsync(QuotaChannelDay scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope is null || scope.OrganizationId == Guid.Empty || string.IsNullOrWhiteSpace(scope.Product) ||
            scope.Product.Length > 64 || !QuotaLedgerService.IsChannel(scope.ChannelKey))
            throw new ArgumentException("對帳範圍不完整。", nameof(scope));
        _ = new DateTime(scope.TaipeiDay / 10000, scope.TaipeiDay / 100 % 100, scope.TaipeiDay % 100);

        var reading = await port.ReadAsync(scope, ct).ConfigureAwait(false);
        if (reading is null || reading.Scope != scope || reading.AccountedMessages < 0 || reading.ProviderMessages < 0)
            throw new InvalidOperationException("對帳用量與原範圍不符。");
        ct.ThrowIfCancellationRequested();
        var difference = Math.Abs((decimal)reading.AccountedMessages - reading.ProviderMessages);
        var alert = difference * 100 > (decimal)reading.ProviderMessages * 3;
        await port.PublishAsync(new QuotaUsageSnapshot(scope, reading.AccountedMessages, reading.ProviderMessages, alert), ct)
            .ConfigureAwait(false);
    }
}
