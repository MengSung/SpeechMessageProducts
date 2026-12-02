/*
檔案整體說明
目的與定位：保護直連通道在缺官方傳輸規格時仍可驗證的同賣方單次送件與結果分類。
主要功能與流程：產生合成 MIG 文件及回執，注入回覆遺失、錯賣方、錯關聯、錯代碼及停機取消。
使用邊界與維護：測試資料、釋放訊號及回應串流只歸當次測試所有。斷言送件次數、正式與租戶設定拒絕、回執串流釋放及停機後無未完成傳輸，證據全為離線。
*/
using System.Collections.Immutable;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.MofGateway.Channels;
using SpeechMessage.Invoicing.MofGateway.Mig41;

using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.Tests.Channels;

/// <summary>驗證 E9 的安全分類以及傳輸生命週期，合成通道不註冊到產品主機。</summary>
public sealed class MofDirectChannelTests
{
    /// <summary>有來源證據、回執關聯及已知成功碼才帶回原發票開立材料。</summary>
    [Fact]
    public async Task MofDirect_ProcessResultSuccess_Issued()
    {
        var (seller, operation) = OfflineMofCase.Issue();
        await using var transport = new OfflineMofTransport();
        var result = await OfflineMofCase.Channel(transport).SendAsync(seller, operation, default);
        Assert.Equal(OutcomeKind.Accepted, result.Outcome);
        Assert.True(result.Verified);
        Assert.Equal(operation.Invoice.ChannelOrderNo, result.ChannelOrderNo);
        Assert.Equal(operation.OperationKey, result.OperationKey);
        Assert.Equal(OfflineMofCase.InvoiceNumber, result.InvoiceNumber);
        Assert.Equal(OfflineMofCase.IssuedAt, result.IssuedAtUtc);
        Assert.Equal(0, transport.ActiveStreams);
        Assert.Equal("F0401", Assert.Single(transport.Submissions));
    }

    /// <summary>拒絕碼必須為已知代碼，且來源、賣方、回執及原封包必須全部核對。</summary>
    [Theory]
    [InlineData("known", true)]
    [InlineData("code", false)]
    [InlineData("source", false)]
    [InlineData("seller", false)]
    [InlineData("receipt", false)]
    [InlineData("packet", false)]
    [InlineData("type", false)]
    public async Task MofDirect_ProcessResultKnownError_NeedsFix(string fault, bool rejected)
    {
        var (seller, operation) = OfflineMofCase.Issue();
        await using var transport = new OfflineMofTransport(fault, "offline-rejected");
        var channel = OfflineMofCase.Channel(transport);
        var result = await channel.SendAsync(seller, operation, default);
        Assert.True(channel.IsKnownRejectionCode(operation.Kind, "offline-rejected"));
        Assert.False(channel.IsKnownRejectionCode(operation.Kind, "offline-unlisted"));
        Assert.Equal(rejected ? OutcomeKind.Rejected : OutcomeKind.Unknown, result.Outcome);
        Assert.Equal(rejected, result.Verified);
        Assert.Equal(rejected ? "offline-rejected" : null, result.Code);
        Assert.Equal(rejected ? "合成拒絕。" : null, result.SafeMessage);
        Assert.Single(transport.Submissions);
        Assert.Equal(0, transport.ActiveStreams);
    }

    /// <summary>缺檔或錯形狀都保持不明，即使內容帶有拒絕字樣也不能判定失敗。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("shape")]
    public async Task MofDirect_NoResult_Unknown(string fault)
    {
        var (seller, operation) = OfflineMofCase.Issue();
        await using var transport = new OfflineMofTransport(fault);
        var result = await OfflineMofCase.Channel(transport).SendAsync(seller, operation, default);
        Assert.Equal(OutcomeKind.Unknown, result.Outcome);
        Assert.False(result.Verified);
        Assert.Single(transport.Submissions);
        Assert.Equal(0, transport.ActiveStreams);
    }

    /// <summary>直連通道的查詢入口不得呼叫適配端或回傳可授權重送的證據。</summary>
    [Fact]
    public async Task MofDirect_NotAuthoritative_NeverAutoResends()
    {
        var (seller, operation) = OfflineMofCase.Issue();
        await using var transport = new OfflineMofTransport("missing");
        var channel = OfflineMofCase.Channel(transport);
        Assert.Equal(OutcomeKind.Unknown, (await channel.SendAsync(seller, operation, default)).Outcome);
        Assert.False(channel.Capabilities.CanQueryByOrderNumber);
        var lookup = await channel.QueryAsync(seller, operation, default);
        Assert.Equal(LookupKind.Unknown, lookup.Kind);
        Assert.False(lookup.Evidence.Verified);
        Assert.Single(transport.Submissions);
        Assert.Equal(1, transport.ReadCount);
    }

    /// <summary>租戶模式即使聲稱啟用也不得送件；關聯正確仍需處於合成測試環境。</summary>
    [Fact]
    public async Task MofDirect_TenantSeller_Refused()
    {
        var (seller, operation) = OfflineMofCase.Issue();
        var scope = seller.Scope with { Kind = SellerKind.Tenant, TenantId = Guid.NewGuid() };
        await using var transport = new OfflineMofTransport();
        var channel = OfflineMofCase.Channel(transport);
        Assert.Equal(OutcomeKind.Unknown, (await channel.SendAsync(seller with { Scope = scope },
            operation with { Invoice = operation.Invoice with { Scope = scope } }, default)).Outcome);
        Assert.Equal(OutcomeKind.Unknown, (await channel.SendAsync(seller with { Environment = InvoicingEnvironment.Production },
            operation, default)).Outcome);
        Assert.Empty(transport.Submissions);
        Assert.Equal(0, transport.ReadCount);
    }

    /// <summary>相同操作識別仍須核對原發票識別與通道訂單，拒絕重用另一次送件候選。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MofDirect_OutboundDocumentMismatch_RefusedBeforeTransport(bool changeInvoiceId)
    {
        var (seller, operation) = OfflineMofCase.Issue();
        var otherInvoice = changeInvoiceId
            ? operation.Invoice with { InvoiceId = Guid.NewGuid() }
            : operation.Invoice with { ChannelOrderNo = "unrelated-order" };
        var candidate = OfflineMofCase.MakeInvoice(seller, operation with { Invoice = otherInvoice },
            OfflineMofCase.InvoiceNumber, OfflineMofCase.IssuedAt);
        await using var transport = new OfflineMofTransport();
        var channel = OfflineMofCase.Channel(transport, new FixedDocuments(candidate));

        var result = await channel.SendAsync(seller, operation, default);

        Assert.Equal(OutcomeKind.Unknown, result.Outcome);
        Assert.Empty(transport.Submissions);
        Assert.Equal(0, transport.ReadCount);
    }

    /// <summary>註銷已被確認後，重開被明確拒絕或無回執仍是不確定；雙成功才保留原票的開立證據。</summary>
    [Theory]
    [InlineData("offline-accepted", OutcomeKind.Accepted)]
    [InlineData("offline-rejected", OutcomeKind.Unknown)]
    [InlineData(null, OutcomeKind.Unknown)]
    public async Task MofDirect_CancelThenReissue_PreservesOriginalAndReportsPartialResult(
        string? reissueCode, OutcomeKind expected)
    {
        var (seller, issue) = OfflineMofCase.Issue();
        var invoice = issue.Invoice with
        {
            InvoiceNumber = OfflineMofCase.InvoiceNumber,
            IssuedAtUtc = OfflineMofCase.IssuedAt,
            RandomCode = "1234"
        };
        var operation = issue with { Kind = OperationKind.CancelReissue, Invoice = invoice };
        var local = OfflineMofCase.IssuedAt.ToOffset(TimeSpan.FromHours(8)).DateTime;
        var date = DateOnly.FromDateTime(local);
        var cancel = MofOutboundDocument.ReverseInvoice(OfflineMofCase.Namespaces, seller, operation,
            new MigReversal(OfflineMofCase.InvoiceNumber, date, "0000000000", seller.TaxId,
                date, TimeOnly.FromDateTime(local), "離線註銷"));
        var reissue = OfflineMofCase.MakeInvoice(seller, operation, OfflineMofCase.InvoiceNumber,
            OfflineMofCase.IssuedAt);
        await using var transport = new OfflineMofTransport(
            responseForMessage: type => type == "F0701" ? "offline-accepted" : reissueCode);
        var channel = OfflineMofCase.Channel(transport, new FixedDocuments(cancel, reissue));

        var result = await channel.SendAsync(seller, operation, default);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected == OutcomeKind.Accepted ? invoice.InvoiceNumber : null, result.InvoiceNumber);
        Assert.Equal(expected == OutcomeKind.Accepted ? invoice.IssuedAtUtc : null, result.IssuedAtUtc);
        Assert.Collection(transport.Submissions, message => Assert.Equal("F0701", message),
            message => Assert.Equal("F0401", message));
        Assert.Equal(2, transport.ReadCount);
        Assert.Equal(0, transport.ActiveStreams);
    }

    /// <summary>注入這一案固定的文件候選。替身只存放本案不可變的候選集合。</summary>
    private sealed class FixedDocuments(params MofOutboundDocument[] documents) : IMofOutboundDocuments
    {
        /// <summary>回傳測試預先做好的一組文件；錯誤候選由通道在傳輸前擋下。</summary>
        public ValueTask<ImmutableArray<MofOutboundDocument>> PrepareAsync(SellerProfile seller,
            ChannelOperation operation, CancellationToken cancellationToken) =>
            ValueTask.FromResult(ImmutableArray.Create(documents));
    }

    /// <summary>在傳輸持有取消註冊時停止，通道傳回呼叫端取消，提交租約與註冊回到零。</summary>
    [Fact]
    public async Task MofDirect_FakeTransport_DrainOnShutdown()
    {
        var (seller, operation) = OfflineMofCase.Issue();
        await using var transport = new OfflineMofTransport("block");
        using var stop = new CancellationTokenSource();
        var send = OfflineMofCase.Channel(transport).SendAsync(seller, operation, stop.Token);
        try
        {
            await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, transport.ActiveTransfers);
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        }
        Assert.Single(transport.Submissions);
        Assert.Equal(0, transport.ActiveTransfers);
        Assert.Equal(0, transport.ActiveStreams);
    }
}
