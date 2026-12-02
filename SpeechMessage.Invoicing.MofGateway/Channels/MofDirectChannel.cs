/*
檔案整體說明
目的與定位：電子發票核心的財政部直連通道。在缺少官方傳輸規格時，此通道只與內部合成傳輸連用。
主要功能與流程：驗證原操作的賣方、測試環境與模式，組成已核對的 MIG 候選，依序發送指定訊息，
再根據同賣方與原操作的交換關聯、來源信任及 ProcessResult 代碼表進行有限結果分類。
使用邊界與維護：只有獲准的測試平台賣方可送件。原操作相同才可採用，無權威查詢或自動重送。
每次擁有有界的取消來源、XML 記憶體及接收文件串流；傳輸與來源只借用，由主機在工作者排空後處置。
輸出免含回覆原文或秘密。缺格、遺失、逾時或來源不明保持 Unknown；測試以合成故障驗證拒絕與排空。
*/
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.MofGateway.Mig41;
using SpeechMessage.Invoicing.MofGateway.Transport;
using SpeechMessage.Invoicing.Sellers;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.MofGateway.Channels;

/// <summary>在測試賣方範圍內組合 MIG 文件與受控直連介面，無權威查詢能力。</summary>
/// <param name="namespaces">部署已明確提供的 MIG 命名空間，合成測試使用獨立的測試命名空間。</param>
/// <param name="documents">E7 的出站文件來源，只提供當次已驗證的穩定快照。</param>
/// <param name="transport">每個檔案單次提交、具有排空所有權的傳輸；此通道只借用。</param>
/// <param name="outcome">由可信部署提供的已知代碼對應。</param>
/// <param name="clock">控制外部操作時間上限的 UTC 時鐘。</param>
internal sealed class MofDirectChannel(MigNamespaces namespaces, IMofOutboundDocuments documents,
    IMofTransport transport, MofProcessOutcome outcome, TimeProvider clock) : IInvoiceChannel
{
    private static readonly ChannelCapabilities OfflineCapabilities = new(false, true, true);
    private static readonly TimeSpan SendDeadline = TimeSpan.FromSeconds(15);
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    /// <summary>直連離線接面沒有按通道訂單編號權威查詢的實作。</summary>
    public ChannelCapabilities Capabilities => OfflineCapabilities;

    /// <summary>檢查該操作在核定代碼表內是否確定拒絕。</summary>
    public bool IsKnownRejectionCode(OperationKind kind, string code) => outcome.IsKnownRejectionCode(kind, code);

    /// <summary>每份合法文件最多提交一次。只有核對完成的結果才可推進；故障保持原業務識別。</summary>
    public async Task<ChannelResult> SendAsync(SellerProfile profile, ChannelOperation operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IssueModeHandler.TransmissionBlockReason(profile) is not null || profile.Scope != operation.Invoice.Scope
            || profile.Scope.SellerId == Guid.Empty || operation.OperationId == Guid.Empty
            || operation.Invoice.InvoiceId == Guid.Empty
            || string.IsNullOrWhiteSpace(operation.OperationKey) || string.IsNullOrWhiteSpace(operation.Invoice.ChannelOrderNo))
        {
            return new(OutcomeKind.Unknown);
        }

        using var deadline = new CancellationTokenSource(SendDeadline, clock);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var token = source.Token;
        try
        {
            var files = await documents.PrepareAsync(profile, operation, token).ConfigureAwait(false);
            if (!MatchesOperation(files, operation.Kind) || files.Any(file => !file.Matches(profile, operation, namespaces)))
            {
                return new(OutcomeKind.Unknown);
            }

            var result = new ChannelResult(OutcomeKind.Unknown);
            foreach (var file in files)
            {
                var firstFileAccepted = result.Outcome == OutcomeKind.Accepted;
                result = await SendFileAsync(profile, operation, file, token).ConfigureAwait(false);
                if (firstFileAccepted && result.Outcome != OutcomeKind.Accepted)
                {
                    // 註銷已生效，但重開沒有完成，整體不能當作一次完整拒絕處理。
                    result = new(OutcomeKind.Unknown);
                }
                if (result.Outcome != OutcomeKind.Accepted)
                {
                    break;
                }
            }

            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException
            or OperationCanceledException or System.Xml.XmlException)
        {
            ExceptionReporting.Report(error, "Invoicing.MofDirect.Send", cancellationToken);
            return new(OutcomeKind.Unknown);
        }
    }

    /// <summary>回傳無權威證據，不呼叫傳輸。工作者因此無法從本通道取得允許重送的證明。</summary>
    public Task<ChannelLookup> QueryAsync(SellerProfile profile, ChannelOperation operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ChannelLookup(LookupKind.Unknown, new ChannelResult(OutcomeKind.Unknown)));
    }

    /// <summary>建立單次傳輸記憶體，完整核對接收範圍與關聯後才解析並映射結果。</summary>
    private async Task<ChannelResult> SendFileAsync(SellerProfile profile, ChannelOperation operation,
        MofOutboundDocument file, CancellationToken cancellationToken)
    {
        var xml = file.Serialize();
        if (Utf8.GetByteCount(xml) > MigXml.MaxDocumentCharacters)
        {
            throw new InvalidDataException("MIG 出站文件超過本機大小上限。");
        }

        var bytes = Utf8.GetBytes(xml);
        MofSubmissionReceipt? receipt;
        try
        {
            var request = new MofSubmission(profile.Scope, operation.OperationId, operation.Invoice.ChannelOrderNo,
                operation.OperationKey, file.MessageType, bytes);
            receipt = await transport.SubmitAsync(request, cancellationToken).ConfigureAwait(false);
            if (receipt is null || receipt.Scope != request.Scope || receipt.OperationId != request.OperationId
                || !string.Equals(receipt.OrderNumber, request.OrderNumber, StringComparison.Ordinal)
                || !string.Equals(receipt.OperationKey, request.OperationKey, StringComparison.Ordinal)
                || receipt.MessageId is not { Length: > 0 and <= 512 })
            {
                return new(OutcomeKind.Unknown);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        await using var received = await transport.ReadProcessResultAsync(receipt, cancellationToken).ConfigureAwait(false);
        if (received is not { Verified: true } || received.Scope != profile.Scope)
        {
            return new(OutcomeKind.Unknown);
        }

        var reply = MigProcessResultReader.Read(received.Content, namespaces.For("ProcessResult"));
        if (reply is null)
        {
            return new(OutcomeKind.Unknown);
        }

        var result = outcome.Map(reply, operation, file.MessageType, receipt.MessageId);
        return result.Outcome == OutcomeKind.Accepted && file.MessageType == "F0401"
            ? result with
            {
                InvoiceNumber = file.InvoiceNumber,
                RandomCode = file.RandomCode,
                IssuedAtUtc = file.IssuedAtUtc
            }
            : result;
    }

    /// <summary>確認文件候選數量、種類與操作一致，避免通道發出錯誤業務訊息或部分註銷序列。</summary>
    private static bool MatchesOperation(ImmutableArray<MofOutboundDocument> files, OperationKind kind)
    {
        if (files.IsDefaultOrEmpty)
        {
            return false;
        }

        return kind switch
        {
            OperationKind.Issue => files is [{ MessageType: "F0401" }],
            OperationKind.Void => files is [{ MessageType: "F0501" }],
            OperationKind.Allowance => files is [{ MessageType: "G0401" }],
            OperationKind.VoidAllowance => files is [{ MessageType: "G0501" }],
            OperationKind.CancelReissue => files is [{ MessageType: "F0701" }, { MessageType: "F0401" }],
            _ => false
        };
    }
}
