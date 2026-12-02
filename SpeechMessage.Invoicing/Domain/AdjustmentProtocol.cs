/*
檔案整體說明
目的與定位：定義作廢、折讓及資料修正的離線派送步驟及證據配對。
主要功能與流程：每一階段以持久操作鍵派出獨立穩定關聯。只有同一操作和階段的已核驗結果才能向前；資料修正必須先確認註銷，再以原號與原時刻重傳。此層不猜測對外格式或傳輸規則。
使用邊界與維護：輸入是受信任通道已去敏的回執。流程只保存當次原發票快照；持久儲存接口在呼叫端保護 SQL 版本及重入。測試用合成回執模擬不同階段、未知與異常身分。
*/
using System.Security.Cryptography;
using System.Text.Json;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>同一業務操作內的資料修正派送順序，本值只作內部處理依據。</summary>
public enum AdjustmentStep
{
    /// <summary>作廢、折讓、折讓作廢或先註銷的首件。</summary>
    Initial,
    /// <summary>權威證據已確認原票註銷，才可重傳原號。</summary>
    Reissue
}

/// <summary>對同一操作的當次中立訊息，通道依合成或核定的正式規格獨立轉換。</summary>
/// <param name="Step">內部職責與證據關聯階段。</param>
/// <param name="MessageType">核定計畫所引用的 MIG 訊息代號。</param>
/// <param name="Operation">包含原票快照及本階段專用關聯。</param>
public sealed record AdjustmentDispatch(AdjustmentStep Step, string MessageType, ChannelOperation Operation);

/// <summary>阻止亂序或未知回執令註銷重開繼續，且保持原身分供後續作業。</summary>
public static class AdjustmentProtocol
{
    /// <summary>對已持久化的初始操作建立內部派送工作；不替操作取得賣方授權。</summary>
    public static AdjustmentDispatch Begin(ChannelOperation operation)
    {
        var message = operation.Kind switch
        {
            OperationKind.Void => "F0501",
            OperationKind.CancelReissue => "F0701",
            OperationKind.Allowance => "G0401",
            OperationKind.VoidAllowance => "G0501",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        return new AdjustmentDispatch(AdjustmentStep.Initial, message, operation);
    }

    /// <summary>確認屬於首件註銷的成功證據後才產生 F0401，保留原票號、時刻及作業識別。</summary>
    public static AdjustmentDispatch? StartReissue(AdjustmentDispatch cancelled, ChannelResult receipt, BuyerInfo replacement)
    {
        if (cancelled.Step != AdjustmentStep.Initial || cancelled.MessageType != "F0701" ||
            cancelled.Operation.Kind != OperationKind.CancelReissue || !IsAccepted(cancelled, receipt))
        {
            return null;
        }
        return ReissueCandidate(cancelled, replacement);
    }

    /// <summary>計算確定的買方資料修正與階段關聯；呼叫端仍需以持久狀態核對已註銷。</summary>
    internal static AdjustmentDispatch? ReissueCandidate(AdjustmentDispatch cancelled, BuyerInfo replacement)
    {
        var original = cancelled.Operation.Invoice;
        if (original.InvoiceNumber is null || original.IssuedAtUtc is null)
        {
            return null;
        }
        var request = original.Request with { Buyer = replacement };
        Validation.IssueRequestValidator.Validate(request);
        // 同一關聯包含實際修正的快照，拒絕用不同買方資料套用舊的重傳回執。
        var material = JsonSerializer.SerializeToUtf8Bytes(new ReissueIdentity(cancelled.Operation.OperationKey, replacement));
        var stageKey = Convert.ToHexString(SHA256.HashData(material));
        var operation = cancelled.Operation with { OperationKey = stageKey, Invoice = original with { Request = request } };
        return new AdjustmentDispatch(AdjustmentStep.Reissue, "F0401", operation);
    }

    /// <summary>驗證結果來源及同階段的原操作關聯；重傳另須同號同日，格式或內容不明時保留未確認。</summary>
    public static bool IsAccepted(AdjustmentDispatch dispatch, ChannelResult receipt)
    {
        if (receipt.Outcome != OutcomeKind.Accepted || !IssueOutcomeClassifier.IsCorrelated(dispatch.Operation, receipt))
        {
            return false;
        }
        return dispatch.Step != AdjustmentStep.Reissue ||
            StringComparer.Ordinal.Equals(receipt.InvoiceNumber, dispatch.Operation.Invoice.InvoiceNumber) &&
            receipt.IssuedAtUtc == dispatch.Operation.Invoice.IssuedAtUtc;
    }

    /// <summary>關聯摘要的純值材料，只存活到雜湊計算完成，不交給日誌或跨工作保存。</summary>
    private sealed record ReissueIdentity(string OperationKey, BuyerInfo Buyer);

}
