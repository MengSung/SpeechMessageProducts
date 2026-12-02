/*
檔案整體說明
目的與定位：提供顯式離線的作廢、折讓、折讓作廢、註銷及同號重傳合成回執。
主要功能與流程：以完整授權的賣方、原訂單及階段操作關聯保存有限結果，對同一工作返回相同證據；重傳成功證據保存原票號與開立時間。
使用邊界與維護：只能搭配 Test 賣方與假通道，無遠端依賴、持久秘密、買方資料或背景工作。結果長度有上限，鎖內只做有限記憶體操作；測試主機停止後回收。
*/
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Channels.Fake;

/// <summary>在同一假通道生命週期提供不重編號的離線調整回執。</summary>
public sealed partial class FakeInvoiceChannel
{
    /// <summary>離線調整借用原工作上限及鎖；不保存明細、買方快照或賣方設定。</summary>
    private readonly Dictionary<(SellerScope Seller, string Order, string Key), ChannelResult> adjustments = [];

    /// <summary>僅供 E4 離線驗收，對已核對的業務階段回傳穩定證據。不得作為財政部通道。</summary>
    public Task<ChannelResult> SendAdjustmentAsync(SellerProfile profile, AdjustmentDispatch dispatch,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = dispatch.Operation;
        if (profile.Scope != operation.Invoice.Scope || profile.Scope.Kind != SellerKind.Platform ||
            profile.Environment != InvoicingEnvironment.Test || !profile.TransmissionEnabled ||
            operation.Invoice.InvoiceNumber is null || operation.Invoice.IssuedAtUtc is null ||
            dispatch.Step is not (AdjustmentStep.Initial or AdjustmentStep.Reissue) ||
            dispatch.Step == AdjustmentStep.Initial && AdjustmentProtocol.Begin(operation).MessageType != dispatch.MessageType ||
            dispatch.Step == AdjustmentStep.Reissue && (dispatch.MessageType != "F0401" || operation.Kind != OperationKind.CancelReissue))
        {
            throw new InvalidOperationException("The fake adjustment only accepts authorized test stages.");
        }

        lock (gate)
        {
            var identifier = (profile.Scope, operation.Invoice.ChannelOrderNo, operation.OperationKey);
            if (!adjustments.TryGetValue(identifier, out var result))
            {
                if (adjustments.Count >= MaximumEntries)
                {
                    throw new InvalidOperationException("The fake adjustment test capacity has been reached.");
                }
                result = Evidence(operation, OutcomeKind.Accepted) with
                {
                    InvoiceNumber = operation.Invoice.InvoiceNumber,
                    IssuedAtUtc = operation.Invoice.IssuedAtUtc,
                    RandomCode = operation.Invoice.RandomCode
                };
                adjustments.Add(identifier, result);
            }
            return Task.FromResult(result);
        }
    }
}
