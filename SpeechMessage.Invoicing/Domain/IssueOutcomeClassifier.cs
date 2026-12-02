/*
檔案整體說明
目的與定位：把通道開立回執轉換為核心可持久化的結果，實作電子發票結果判定契約。
主要功能與流程：先核對已驗證的賣方通道提供的回執、原訂單與原操作，再判定已知拒絕、等候配號或有權威開立證據。依當前狀態選擇可收斂的後繼。信任或長度不足都不採用成為拒絕的證據。
使用邊界與維護：通道負責去除敏感資料，本檔只處理同賣方的當次可信快照且不記錄任何原值、配置、連線或共享狀態。回呼與送件共用同一分類，實際版次與一次提交由資料庫驗證。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>處理首次開立結果，維持原工作關聯與權威開立證據。</summary>
internal static class IssueOutcomeClassifier
{
    /// <summary>判斷回執是否由原通道驗證且確實關聯到原訂單與操作。</summary>
    internal static bool IsCorrelated(ChannelOperation operation, ChannelResult result) =>
        result.Verified && StringComparer.Ordinal.Equals(result.ChannelOrderNo, operation.Invoice.ChannelOrderNo) &&
        StringComparer.Ordinal.Equals(result.OperationKey, operation.OperationKey);

    /// <summary>從當次通道的白名單與證據欄位，得到接下來可安全持久化的結果。</summary>
    internal static ChannelResult Classify(IInvoiceChannel channel, ChannelOperation operation, ChannelResult? result)
    {
        if (result is null || !IsCorrelated(operation, result))
        {
            return new ChannelResult(OutcomeKind.Unknown);
        }

        var outcome = result.Outcome switch
        {
            OutcomeKind.Accepted when HasIssuanceEvidence(result) => OutcomeKind.Accepted,
            OutcomeKind.Pending => OutcomeKind.Pending,
            OutcomeKind.Rejected when result.Status is { Length: > 0 and <= 80 } &&
                result.Code is { Length: > 0 and <= 40 } code &&
                channel.IsKnownRejectionCode(operation.Kind, code) => OutcomeKind.Rejected,
            _ => OutcomeKind.Unknown
        };
        return result with { Outcome = outcome };
    }

    /// <summary>要求發票號碼、四位隨機碼及可用的開立時間，避免只收到收件狀態就確認開立。</summary>
    private static bool HasIssuanceEvidence(ChannelResult result) =>
        result.InvoiceNumber is { Length: 10 } number && number.All(char.IsAsciiLetterOrDigit) &&
        result.RandomCode is { Length: 4 } randomCode &&
        randomCode.AsSpan().IndexOfAnyExceptInRange('0', '9') < 0 &&
        result.IssuedAtUtc is { } issued && issued != default &&
        (result.DepositedAtUtc is null || result.DepositedAtUtc >= issued);

    /// <summary>用持久現況收斂同一開立操作的結果。失敗或過時資訊不可覆蓋既有成功。</summary>
    internal static InvoiceState NextState(InvoiceState state, string? invoiceNumber, string? randomCode,
        DateTimeOffset? issuedAtUtc, ChannelResult result)
    {
        if (state == InvoiceState.Issued && result.Outcome == OutcomeKind.Accepted &&
            result.DepositedAtUtc is not null && invoiceNumber == result.InvoiceNumber &&
            randomCode == result.RandomCode && issuedAtUtc == result.IssuedAtUtc)
        {
            return InvoiceState.Deposited;
        }

        if (state is InvoiceState.Issued or InvoiceState.Deposited or InvoiceState.Voiding or InvoiceState.Voided ||
            state == InvoiceState.NeedsFix && result.Outcome != OutcomeKind.Accepted)
        {
            return state;
        }

        return result.Outcome switch
        {
            OutcomeKind.Accepted when result.DepositedAtUtc is not null => InvoiceState.Deposited,
            OutcomeKind.Accepted => InvoiceState.Issued,
            OutcomeKind.Rejected when state != InvoiceState.ManualReview => InvoiceState.NeedsFix,
            OutcomeKind.Unknown when state == InvoiceState.Sending => InvoiceState.Unknown,
            _ => state
        };
    }
}
