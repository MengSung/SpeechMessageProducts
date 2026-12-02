/*
檔案整體說明
目的與定位：直連通道在收到可信 MIG 處理結果後，依明確核定的代碼表判斷此次送件證據。
主要功能與流程：訊息名稱及關聯值須同時相符，只採用已知成功或同一確定拒絕代碼。混合、缺項及未知碼維持不確定。
使用邊界與維護：代碼表由可信適配端組成；在官方規格缺少時只使用合成代碼。結果不保存自由文字、參數、秘密或原 XML。
本檔只持有部署的不可變代碼字典，不處置來自傳輸的串流或任何背景資源。
*/
using System.Collections.Frozen;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.MofGateway.Mig41;

namespace SpeechMessage.Invoicing.MofGateway.Channels;

/// <summary>把已完成來源和原操作關聯驗證的 ProcessResult 轉為有限候選結果。</summary>
internal sealed class MofProcessOutcome
{
    private readonly FrozenSet<string> _accepted;
    private readonly FrozenDictionary<(OperationKind Kind, string Code), string> _rejections;

    /// <summary>凍結已核定代碼表。成功與拒絕不得衝突；合成測試由自身提供虛構代碼。</summary>
    internal MofProcessOutcome(IEnumerable<string> accepted,
        IEnumerable<KeyValuePair<(OperationKind Kind, string Code), string>> rejections)
    {
        _accepted = accepted.ToFrozenSet(StringComparer.Ordinal);
        _rejections = rejections.ToFrozenDictionary();
        if (_accepted.Any(code => !IsSafeCode(code)) ||
            _rejections.Any(pair => !IsSafeCode(pair.Key.Code) || _accepted.Contains(pair.Key.Code)
                || string.IsNullOrWhiteSpace(pair.Value) || pair.Value.Length > 512))
        {
            throw new ArgumentException("MIG 處理結果代碼表含未知或衝突定義。");
        }
    }

    /// <summary>只認得同次操作類型的明確拒絕代碼，不根據平台自由文字推測。</summary>
    internal bool IsKnownRejectionCode(OperationKind kind, string code) => _rejections.ContainsKey((kind, code));

    /// <summary>用相同的核定代碼表處理單一文件的全部結果。混用不同代碼時保留不確定。</summary>
    internal ChannelResult Map(MigProcessReply reply, ChannelOperation operation, string messageType, string messageId)
    {
        if (!string.Equals(reply.MessageId, messageId, StringComparison.Ordinal)
            || !string.Equals(reply.MessageType, messageType, StringComparison.Ordinal)
            || reply.Infos.IsDefaultOrEmpty)
        {
            return new(OutcomeKind.Unknown);
        }

        var order = operation.Invoice.ChannelOrderNo;
        var key = operation.OperationKey;
        var firstCode = reply.Infos[0].Code;
        if (reply.Infos.All(info => _accepted.Contains(info.Code)))
        {
            return new(OutcomeKind.Accepted, order, key, Verified: true, Status: "Processed", Code: firstCode);
        }

        if (_rejections.TryGetValue((operation.Kind, firstCode), out var safeMessage)
            && reply.Infos.All(info => string.Equals(info.Code, firstCode, StringComparison.Ordinal)))
        {
            return new(OutcomeKind.Rejected, order, key, Verified: true, Status: "Rejected",
                Code: firstCode, SafeMessage: safeMessage);
        }

        return new(OutcomeKind.Unknown);
    }

    /// <summary>保留可作機器識別及診斷的固定 ASCII 字元集，拒絕自由文字及控制字元。</summary>
    private static bool IsSafeCode(string code) =>
        code is { Length: > 0 and <= 40 } && code.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_');
}
