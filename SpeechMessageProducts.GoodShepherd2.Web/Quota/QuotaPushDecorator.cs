/*
檔案整體說明
目的與定位：G4-3 在真 F5 已核對權威組織、教會、Channel、完整名單及不可變內容後提供整案額度。
主要功能與流程：第一批占用前沿用 F5 retry key 預扣所有收件人。F5 仍獨占發送紀錄與 HTTP。
只有 F5 無待對帳且無前置拒絕的結果才結算並退還未接受點數。已接受但寫回未知沿原鍵讀回；
後續 batch 在同一預扣內，不另計費。既有交易通知保留 F5 成本紀錄，Reply 走原直接回覆入口。
使用邊界與維護：每次產品 Send 建立單一裝飾器，借用當次同步 SDK 租約及正式 ISendRecordStore。
不建立第二租約或傳輸、計時器工作或跨請求快取；結算以同次租約及獨立十秒取消來源完整等待。
任一修改、例外或重播仍由原 F5／帳本權威驗證。外層在所有 await 結束後釋放裝飾器借用依賴。
*/
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd.Core.Quota;

namespace SpeechMessageProducts.GoodShepherd2.Web.Quota;

/// <summary>只借產品 Host 的既有 SDK 租約製作單次權威帳本，不取得第二份 SDK 或持有跨操作狀態。</summary>
internal interface IQuotaLedgerFactory
{
    /// <summary>建立操作區域的適配；完成時所有同步 SDK 操作已返回。禁止釋放或快取借入的服務。</summary>
    IQuotaLedger Create(IOrganizationService service);
}

/// <summary>可信部署顯式啟用的 marker，無執行期租戶狀態或發送副作用。</summary>
internal sealed record QuotaPushEnabled;

/// <summary>註冊同一 F5 Host 額度接縫。無核定資料 owner 時保留未啟用狀態。</summary>
internal static class QuotaPushHosting
{
    /// <summary>啟用必須有真預扣工廠及原 F5 描述子。沒有設定時不探索資料或建構替代帳本。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue<bool>("Quota:Enabled")) return;
        var factories = builder.Services.Where(d => d.ServiceType == typeof(IQuotaLedgerFactory) && !d.IsKeyedService);
        if (factories.Take(2).ToArray() is not [{ Lifetime: ServiceLifetime.Singleton }] ||
            !builder.Services.Any(d => d.ServiceType == typeof(ILinePushGateway) && !d.IsKeyedService))
            throw new InvalidOperationException("啟用訊息額度須有正式 F5 及單一權威帳本工廠。");
        builder.Services.TryAddSingleton(new QuotaPushEnabled());
    }
}

/// <summary>預期業務拒絕分類。由呼叫端決定暫停或進核准，既有 F5 不發送、不要求換鍵。</summary>
internal sealed class QuotaPushDeniedException(QuotaReservationStatus status)
    : InvalidOperationException("此訊息額度操作未獲准。")
{
    /// <summary>固定政策分類，無配額、租戶、Channel 或個資。</summary>
    internal QuotaReservationStatus Status { get; } = status;
}

/// <summary>於 F5 唯一發送紀錄接點套用整案額度，借用同次操作的正式依賴。</summary>
internal sealed class QuotaPushDecorator(ISendRecordStore records, QuotaLedgerService ledger, Guid organizationId, int units)
    : ISendRecordStore
{
    private QuotaReservation? reservation;

    /// <summary>識別需扣教會額度的營運與行銷推播。既有匯入完成通知沿 B 類平台吸收契約。</summary>
    internal static bool IsCharged(MessageCategory category, string correlationId) =>
        category == MessageCategory.Marketing || category == MessageCategory.Operational && !IsImportNotice(correlationId);

    /// <summary>只認既有匯入通知以正式批次 GUID 產生的固定事件格式，普通營運事件不沿用此豁免。</summary>
    private static bool IsImportNotice(string? correlationId)
    {
        const string prefix = "member-import:";
        return correlationId is { Length: 46 } && correlationId.StartsWith(prefix, StringComparison.Ordinal) &&
               Guid.TryParseExact(correlationId.AsSpan(prefix.Length), "N", out Guid id) && id != Guid.Empty;
    }

    /// <summary>在額度與 F5 間共用同一個有界收件數快照，不把 caller 可變集合保留到 I/O 之後。</summary>
    internal static string[] CaptureRecipients(IReadOnlyList<string> recipients)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        int count = recipients.Count;
        if (count is < 1 or > 5000) throw new ArgumentException("發送收件人數不符額度邊界。", nameof(recipients));
        var copy = new string[count];
        for (int index = 0; index < count; index++) copy[index] = recipients[index];
        return copy;
    }

    /// <summary>
    /// 只在授權完成的首批預扣並重驗原回條。F5 前置政策拒絕保留自己的紀錄，不會占用額度。
    /// 權威預扣後若 F5 寫入或傳送未知，不從本機補償或換鍵，保留原案供權威重查。
    /// </summary>
    public async Task<SendBatchClaim> ClaimBatchAsync(SendBatchIdentity identity, CancellationToken cancellationToken)
    {
        if (identity.BatchIndex < 0) return await records.ClaimBatchAsync(identity, cancellationToken).ConfigureAwait(false);
        if (identity.BatchCount != (units + 499) / 500 || identity.RecipientCount != Math.Min(500, units - identity.BatchIndex * 500))
            throw new InvalidOperationException("F5 批次與額度收件人數不符。");
        if (identity.BatchIndex == 0)
        {
            // 固定 0 是事件識別的命名空間，非發送 Channel。這條護欄讓改派後仍能找原事件。
            string eventKey = SendBatchKeys.Create(identity.Product, "0", identity.TenantId, identity.CorrelationId, 0);
            var debit = new QuotaDebit(organizationId, identity.Product, identity.TenantId, identity.ChannelKey,
                identity.RetryKey, eventKey, identity.OperationHash, identity.Category, units);
            var receipt = await ledger.ReserveAsync(debit, cancellationToken).ConfigureAwait(false);
            if (receipt.Status != QuotaReservationStatus.Reserved) throw new QuotaPushDeniedException(receipt.Status);
            reservation = receipt;
        }
        else if (reservation?.Debit is not { } debit || debit.Product != identity.Product ||
            debit.ChurchId != identity.TenantId || debit.ChannelKey != identity.ChannelKey ||
            debit.OperationHash != identity.OperationHash || debit.Category != identity.Category)
            throw new InvalidOperationException("F5 後續批次與原預扣不符。");
        return await records.ClaimBatchAsync(identity, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>各批完成與傳輸未知仍由 F5 資料 owner 以原 RowVersion 保存，裝飾器不接手 HTTP。</summary>
    public Task CompleteBatchAsync(SendBatchClaim claim, SendBatchCompletion completion, CancellationToken cancellationToken) =>
        records.CompleteBatchAsync(claim, completion, cancellationToken);

    /// <summary>
    /// F5 輸出整案明確結果後才結算。隔離 caller 晚取消，本次 await 權威結算並確定性釋放十秒期限。
    /// 部分接受只保留原接受人數，退還已確定未送出者。衝突或未知不退還。
    /// </summary>
    internal async Task CompleteOperationAsync(LinePushGatewayResult result)
    {
        if (reservation is not { } held || result.RequiresReconciliation || result.RejectedReason != PushRejectedReason.None) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await ledger.SettleAsync(held, result.AcceptedRecipientCount, deadline.Token).ConfigureAwait(false);
    }
}
