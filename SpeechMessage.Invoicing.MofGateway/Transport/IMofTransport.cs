/*
檔案整體說明
目的與定位：描述財政部直連通道與互換訊息的本機邊界，供尚無官方介面規格時的合成傳輸使用。
主要功能與流程：提交已驗證且同賣方的 MIG 檔，取得該次交換的關聯識別，再取得處理結果、配號或中獎檔。
使用邊界與維護：介面不指定網路協定、資料夾、檔名、簽章或識別格式。實際傳輸只有取得官方規格後才能實作與註冊。
輸出文件串流移交呼叫端並由它釋放，輸入記憶體只在單次 SubmitAsync 期間借用。傳輸的主機 owner 必須先停止接受工作，
完成有界取消或排空再釋放背景資源。離線測試使用獨立合成實例並驗證同賣方關聯、無二次送件與排空。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.MofGateway.Transport;

/// <summary>由可信主機建立、為單次已授權送件借用的 XML 與其穩定業務識別。</summary>
/// <param name="Scope">由權威設定解析的完整賣方範圍。</param>
/// <param name="OperationId">持久化原操作 ID。</param>
/// <param name="OrderNumber">原發票的通道訂單編號。</param>
/// <param name="OperationKey">同一業務操作不可改變的鍵。</param>
/// <param name="MessageType">由 MIG 產生器決定的訊息代號。</param>
/// <param name="Content">適配端只可在當次 SubmitAsync 呼叫存在期間借用的 XML 記憶體。</param>
internal sealed record MofSubmission(SellerScope Scope, Guid OperationId, string OrderNumber, string OperationKey,
    string MessageType, ReadOnlyMemory<byte> Content)
{
    /// <summary>不得把 XML、操作識別或賣方範圍展開至診斷。</summary>
    public override string ToString() => nameof(MofSubmission);
}

/// <summary>由可信傳輸適配端辨識的單次提交關聯。只有與原提交完整一致時才能取回結果。</summary>
/// <param name="Scope">適配端核對過的賣方。</param>
/// <param name="OperationId">與原提交對應的持久操作。</param>
/// <param name="OrderNumber">原通道訂單編號。</param>
/// <param name="OperationKey">原操作鍵。</param>
/// <param name="MessageId">傳輸適配端核定的 MIG 關聯值，介面不指定外部格式。</param>
internal sealed record MofSubmissionReceipt(SellerScope Scope, Guid OperationId, string OrderNumber,
    string OperationKey, string MessageId)
{
    /// <summary>關聯文字只供此次交換核對，診斷不展開它。</summary>
    public override string ToString() => nameof(MofSubmissionReceipt);
}

/// <summary>接收端交付的單次結果檔。呼叫端須處置串流並核對賣方、關聯與來源證據。</summary>
/// <param name="Scope">已從適配端權威接收邊界確認的賣方。</param>
/// <param name="Verified">適配端是否已證明來源、權限與內容完整性。</param>
/// <param name="Content">仍在同一接收邊界內的文件串流，所有權移交給呼叫端。</param>
internal sealed record MofReceivedFile(SellerScope Scope, bool Verified, Stream Content)
    : IAsyncDisposable
{
    /// <summary>解析完成、取消或放棄後釋放本次接收串流。</summary>
    public ValueTask DisposeAsync() => Content.DisposeAsync();

    /// <summary>不在診斷展開內容或接收者資訊。</summary>
    public override string ToString() => nameof(MofReceivedFile);
}

/// <summary>財政部檔案傳輸的內部接面。只有合成替身可在未核定實際協定時使用。</summary>
internal interface IMofTransport : IAsyncDisposable
{
    /// <summary>只嘗試提交一次。逾時、取消或未確認時不得由此層另以新識別重送。</summary>
    /// <param name="submission">本次單一 MIG 文件，適配端不得逾時保留輸入記憶體。</param>
    /// <param name="cancellationToken">關閉或操作逾時要求，適配端應排空當次 I/O。</param>
    /// <returns>可核對同賣方與原操作的候選關聯，或結果不明的空值。</returns>
    Task<MofSubmissionReceipt?> SubmitAsync(MofSubmission submission, CancellationToken cancellationToken);

    /// <summary>嘗試取得同次提交的處理結果檔，移交內容所有權；缺檔時僅回空值。</summary>
    Task<MofReceivedFile?> ReadProcessResultAsync(MofSubmissionReceipt receipt, CancellationToken cancellationToken);

    /// <summary>嘗試取得該已驗證賣方的配號檔，格式驗證由 MIG 解析器進行。</summary>
    Task<MofReceivedFile?> ReadAssignedRangeAsync(SellerScope scope, CancellationToken cancellationToken);

    /// <summary>嘗試取得該已驗證賣方的中獎清冊，呼叫端仍須核對每筆賣方與發票。</summary>
    Task<MofReceivedFile?> ReadAwardListAsync(SellerScope scope, CancellationToken cancellationToken);
}
