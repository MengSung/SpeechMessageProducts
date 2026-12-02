/*
檔案整體說明
目的與定位：E9 與端到端離線驗收共用的合成賣方、MIG 文件來源及可觀察傳輸。
主要功能與流程：沿用 E7 產生器，依原送件回傳可注入錯誤的合成 ProcessResult。替身只記錄訊息種類及計數，不保存發票、XML 或呼叫者資料。
使用邊界與維護：本檔不使用網路或正式字軌。個別測試擁有傳輸及取消來源，先排空工作再關閉傳輸。結果串流移交通道釋放；測試斷言傳輸及串流均回到零。
*/
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.MofGateway.Channels;
using SpeechMessage.Invoicing.MofGateway.Mig41;
using SpeechMessage.Invoicing.MofGateway.Transport;

using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.Tests.Channels;

/// <summary>固定合成測試基準，可改用同次測試擁有的文件來源和時鐘。</summary>
internal static class OfflineMofCase
{
    /// <summary>只用於離線的合成格式號碼。</summary>
    internal const string InvoiceNumber = "ZZ00000001";

    /// <summary>固定 UTC 時間，供開立證據與 MIG 日期互相核對。</summary>
    internal static readonly DateTimeOffset IssuedAt = new(2026, 12, 2, 3, 0, 0, TimeSpan.Zero);

    /// <summary>只在測試中設定的各訊息命名空間，不對應任何平台環境。</summary>
    internal static readonly MigNamespaces Namespaces = CreateNamespaces();

    /// <summary>建立同賣方的原始發票操作，包含持久化工作所需的穩定關聯。</summary>
    internal static (SellerProfile Seller, ChannelOperation Operation) Issue()
    {
        var scope = new SellerScope(Guid.NewGuid(), "GS", SellerKind.Platform, null);
        var seller = new SellerProfile(scope, "12345678", "合成賣方", "offline", IssueMode.Managed,
            InvoicingEnvironment.Test, 1, true) { Address = "合成地址" };
        var request = new IssueRequest("offline", "one", new BuyerInfo(CarrierChoice.Paper, PrintRequested: true),
            [new InvoiceLine(1, "合成商品", 1m, 100m, 100m)], 105m, SalesAmount: 100m,
            TaxAmount: 5m, TaxRate: 0.05m);
        var invoice = new InvoiceSnapshot(Guid.NewGuid(), scope, "offline-order", InvoiceState.Sending, request, IssuedAt);
        return (seller, new ChannelOperation(Guid.NewGuid(), "offline-operation", OperationKind.Issue, invoice));
    }

    /// <summary>建立實際直連通道，結果碼只屬於合成回訊。</summary>
    internal static MofDirectChannel Channel(OfflineMofTransport transport, IMofOutboundDocuments? documents = null,
        TimeProvider? clock = null) => new(Namespaces, documents ?? new IssueDocuments(), transport,
        new MofProcessOutcome(["offline-accepted"], new Dictionary<(OperationKind, string), string>
        {
            [(OperationKind.Issue, "offline-rejected")] = "合成拒絕。",
            [(OperationKind.CancelReissue, "offline-rejected")] = "合成拒絕。"
        }), clock ?? TimeProvider.System);

    /// <summary>交給 E7 驗證同次合成配號、金額、日期與賣方資料。</summary>
    internal static MofOutboundDocument MakeInvoice(SellerProfile seller, ChannelOperation operation,
        string number, DateTimeOffset when, string randomCode = "1234")
    {
        var local = when.ToOffset(TimeSpan.FromHours(8)).DateTime;
        return MofOutboundDocument.Invoice(Namespaces, seller, operation,
            new MigInvoiceHeader(number, DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local),
                new MigParty(seller.TaxId, seller.DisplayName, seller.Address), new MigParty("0000000000", "合成買方"),
                "07", true, RandomNumber: randomCode),
            [new MigInvoiceItem("1", "合成商品", 1m, 100m, "1", 100m)],
            new MigInvoiceAmount(100m, 0m, 0m, "1", 0.05m, 5m, 105m), when);
    }

    /// <summary>建立只與 E9 測試資料相容的命名空間快照。</summary>
    private static MigNamespaces CreateNamespaces()
    {
        string[] messages = ["F0401", "F0501", "F0701", "G0401", "G0501", "ProcessResult"];
        using var settings = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(messages.Select(
            code => new KeyValuePair<string, string?>("Invoicing:Mig:Namespaces:" + code, "urn:offline:mig:" + code)))
            .Build();
        return new MigNamespaces(settings, messages);
    }

    /// <summary>單次產生合成 F0401，候選不跨操作保存。</summary>
    private sealed class IssueDocuments : IMofOutboundDocuments
    {
        /// <summary>取消時不配置文件。正常時從當次賣方與操作建立 E7 候選。</summary>
        public ValueTask<ImmutableArray<MofOutboundDocument>> PrepareAsync(SellerProfile seller,
            ChannelOperation operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(ImmutableArray.Create(MakeInvoice(seller, operation, InvoiceNumber, IssuedAt)));
        }
    }
}

/// <summary>每案獨立的傳輸，不持有真實身分。只會記錄有限量的離線測試送件及當前使用計數。</summary>
internal sealed class OfflineMofTransport(string? fault = null, string responseCode = "offline-accepted",
    Func<string, string?>? responseForMessage = null) : IMofTransport
{
    private readonly ConcurrentDictionary<string, string> _messages = new();
    private int _reads;
    private int _activeTransfers;
    private int _activeStreams;

    /// <summary>保留本次案例各次提交的訊息種類，供斷言沒有第二次送出。</summary>
    internal ConcurrentQueue<string> Submissions { get; } = new();

    /// <summary>替身開始等待取消時通知測試，避免以猜測性延遲觀察排空。</summary>
    internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>讓停機測試在送件仍在途時明確控制完成訊號。</summary>
    internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>實際接收呼叫次數，未知查詢不應再觸發一次。</summary>
    internal int ReadCount => Volatile.Read(ref _reads);

    /// <summary>尚在使用的傳輸和其取消等待數，測試退出前必須回到零。</summary>
    internal int ActiveTransfers => Volatile.Read(ref _activeTransfers);

    /// <summary>已借出、尚未由通道釋放的結果串流數。</summary>
    internal int ActiveStreams => Volatile.Read(ref _activeStreams);

    /// <summary>只留下訊息種類，故障注入可在同次提交後阻塞直到工作者取消。</summary>
    public async Task<MofSubmissionReceipt?> SubmitAsync(MofSubmission submission, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Assert.False(submission.Content.IsEmpty);
        Submissions.Enqueue(submission.MessageType);
        if (fault is "block" or "pause")
        {
            Interlocked.Increment(ref _activeTransfers);
            try
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _activeTransfers);
            }
        }

        var packet = Guid.NewGuid().ToString("N");
        Assert.True(_messages.TryAdd(packet, submission.MessageType));
        return new MofSubmissionReceipt(submission.Scope, submission.OperationId,
            submission.OrderNumber, fault == "receipt" ? "wrong-operation" : submission.OperationKey, packet);
    }

    /// <summary>用 E7 期待的合成形狀生成串流，錯誤注入由測試選定。</summary>
    public Task<MofReceivedFile?> ReadProcessResultAsync(MofSubmissionReceipt receipt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _reads);
        Assert.True(_messages.TryRemove(receipt.MessageId, out var messageType));
        var code = responseForMessage is null ? responseCode : responseForMessage(messageType!);
        if (fault == "missing" || code is null)
        {
            return Task.FromResult<MofReceivedFile?>(null);
        }

        var ns = OfflineMofCase.Namespaces.For("ProcessResult");
        var result = new XElement(ns + "ProcessResult",
            new XElement(ns + "RoutingInfo",
                new XElement(ns + "From", new XElement(ns + "PartyId", "test-origin")),
                new XElement(ns + "FromVAC", new XElement(ns + "RoutingId", "test-origin-route")),
                new XElement(ns + "To", new XElement(ns + "PartyId", "test-destination")),
                new XElement(ns + "ToVAC", new XElement(ns + "RoutingId", "test-destination-route"))),
            new XElement(ns + "MessageInfo",
                new XElement(ns + "Id", fault == "packet" ? "other-packet" : receipt.MessageId),
                new XElement(ns + "Size", "1"),
                new XElement(ns + "MessageType", fault == "type" ? "F0501" : messageType),
                new XElement(ns + "Service", "S"), new XElement(ns + "Action", "B2S")),
            new XElement(ns + "Result", new XElement(ns + "Info",
                new XElement(ns + "Code", fault == "code" ? "offline-unlisted" : code),
                new XElement(ns + "Description", "合成未遮罩欄位"))));
        var content = Encoding.UTF8.GetBytes(fault == "shape" ? "<invalid/>" : result.ToString());
        var scope = fault == "seller" ? receipt.Scope with { SellerId = Guid.NewGuid() } : receipt.Scope;
        Interlocked.Increment(ref _activeStreams);
        return Task.FromResult<MofReceivedFile?>(new(scope, fault != "source", new ResultStream(this, content)));
    }

    /// <summary>此替身只覆蓋送件回執，未提供任何平台配號證據。</summary>
    public Task<MofReceivedFile?> ReadAssignedRangeAsync(SellerScope scope, CancellationToken cancellationToken) =>
        Task.FromResult<MofReceivedFile?>(null);

    /// <summary>此替身只覆蓋送件回執，未提供任何平台中獎證據。</summary>
    public Task<MofReceivedFile?> ReadAwardListAsync(SellerScope scope, CancellationToken cancellationToken) =>
        Task.FromResult<MofReceivedFile?>(null);

    /// <summary>在持有者完成排空後釋放剩下的測試關聯，驗證沒有未完成的傳輸或結果串流。</summary>
    public ValueTask DisposeAsync()
    {
        _messages.Clear();
        Assert.Equal(0, ActiveTransfers);
        Assert.Equal(0, ActiveStreams);
        return ValueTask.CompletedTask;
    }

    /// <summary>追蹤通道是否確實接管串流所有權，藉由原子旗標避免重複計數。</summary>
    private sealed class ResultStream(OfflineMofTransport owner, byte[] content) : MemoryStream(content, writable: false)
    {
        private int _disposed;

        /// <summary>同步或非同步釋放時都將結果串流歸還，減少一次計數。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref owner._activeStreams);
            }

            base.Dispose(disposing);
        }
    }
}
