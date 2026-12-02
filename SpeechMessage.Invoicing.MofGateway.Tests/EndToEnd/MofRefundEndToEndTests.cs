/*
檔案整體說明
目的與定位：由實際開立、退款分流及持久化操作走到合成財政部回執，確認全額作廢與部分折讓所用訊息不同。
主要功能與流程：LocalDB 測試逐案開立一張發票，停止開立工作者後以已驗證原票綁定退款操作，經 MIG 產生與同次回執驗證更新原票或折讓。
使用邊界與維護：退款為本案合成資料，作廢及折讓分別使用獨立測試庫與擁有者。工作者與 SQL 連線先排空或關閉，再由測試夾具清理。
以未知回執模擬證據不足，確認不得推進。取得可信合成回執後才核對終局、原票號、單次提交次數及測試資源歸還。全程離線。
*/
using System.Collections.Immutable;
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.MofGateway.Channels;
using SpeechMessage.Invoicing.MofGateway.Mig41;
using SpeechMessage.Invoicing.MofGateway.Tests.Channels;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.Tests.EndToEnd;

/// <summary>沿用同一離線路徑及其工作者排空驗證退款情境。</summary>
public sealed partial class MofEndToEndTests
{
    /// <summary>全額時只送一次 F0501，部分退款只送一次 G0401，未知結果不能先改變狀態。</summary>
    [Theory]
    [InlineData(true, "F0501")]
    [InlineData(false, "G0401")]
    [Trait("Category", "EiSql")]
    public async Task EndToEnd_FakeTransport_RefundRoutesToVoidAndAllowance(bool fullRefund, string message)
    {
        await using var database = await LocalDbFixture.CreateAsync();
        await using var transport = new OfflineMofTransport();
        var documents = new RefundDocuments();
        var path = await CreatePathAsync(database, transport, documents);
        await using var services = path.Services;
        using var worker = path.Worker;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var scope = path.Seller.Scope;
        var id = await path.RequestAsync("refund-source", token);
        await worker.StartAsync(token);
        InvoiceSnapshot original;
        try
        {
            original = await WaitForValueAsync(async () =>
            {
                var invoice = await path.Invoices.FindAsync(scope, id, token);
                return invoice?.State == InvoiceState.Issued ? invoice : null;
            }, token);
        }
        finally
        {
            await StopAsync(worker);
        }

        var cutoff = new VoidCutoffPolicy(path.Clock);
        var directive = new RefundRouter(cutoff).Route(original, fullRefund ? original.Request.TotalAmount : 50m);
        Assert.Equal(original.InvoiceNumber, directive.OriginalNumber);
        Assert.Equal(original.IssuedAtUtc, directive.OriginalIssueTime);
        var unknown = new ChannelResult(OutcomeKind.Unknown);
        if (fullRefund)
        {
            Assert.Equal(OperationKind.Void, directive.Kind);
            var reversal = new SqlInvoiceReversalStore(database.ConnectionString, path.Invoices, path.Clock);
            var operation = Assert.IsType<ChannelOperation>(
                await reversal.PrepareAsync(scope, id, Guid.NewGuid(), directive.Kind, cutoff, token));
            Assert.False(await reversal.ConfirmAsync(scope, operation.OperationId, unknown, cancellationToken: token));
            Assert.Equal(InvoiceState.Voiding, (await path.Invoices.FindAsync(scope, id, token))?.State);

            var receipt = await path.Channel.SendAsync(path.Seller, operation, token);
            Assert.True(await reversal.ConfirmAsync(scope, operation.OperationId, receipt, cancellationToken: token));
            Assert.True(await reversal.ConfirmAsync(scope, operation.OperationId, receipt, cancellationToken: token));
            Assert.Equal(InvoiceState.Voided, (await path.Invoices.FindAsync(scope, id, token))?.State);
        }
        else
        {
            Assert.Equal(OperationKind.Allowance, directive.Kind);
            var allowances = new SqlAllowanceStore(database.ConnectionString);
            var now = path.Clock.GetUtcNow();
            var request = new AllowanceRequest(Guid.NewGuid(), id, new AllowanceConsent(now, "Offline", "case-consent"),
                [new AllowancePortion(1, 0.5m, 100m, 50m, 0m)]);
            var saved = Assert.IsType<PreparedAllowance>(
                await new AllowanceService(allowances, path.Clock).PrepareAsync(scope, request, token));
            documents.Allowance = saved;
            var operation = Assert.IsType<ChannelOperation>(
                await path.Invoices.FindOperationAsync(scope, saved.OperationId, token));
            Assert.False(await allowances.ConfirmAsync(scope, operation.OperationId, unknown, now, path.Invoices, token));
            Assert.Equal((byte)0, await ReadAllowanceStateAsync(database, scope, saved.AllowanceId, token));

            var receipt = await path.Channel.SendAsync(path.Seller, operation, token);
            Assert.True(await allowances.ConfirmAsync(scope, operation.OperationId, receipt, now, path.Invoices, token));
            Assert.True(await allowances.ConfirmAsync(scope, operation.OperationId, receipt, now, path.Invoices, token));
            Assert.Equal((byte)1, await ReadAllowanceStateAsync(database, scope, saved.AllowanceId, token));
            Assert.Equal(InvoiceState.Issued, (await path.Invoices.FindAsync(scope, id, token))?.State);
        }

        var final = Assert.IsType<InvoiceSnapshot>(await path.Invoices.FindAsync(scope, id, token));
        Assert.Equal(original.InvoiceNumber, final.InvoiceNumber);
        Assert.Equal(original.IssuedAtUtc, final.IssuedAtUtc);
        Assert.Collection(transport.Submissions, issued => Assert.Equal("F0401", issued),
            adjustment => Assert.Equal(message, adjustment));
        Assert.Equal(2, transport.ReadCount);
        Assert.Equal(0, transport.ActiveStreams);
        Assert.Equal(new WorkCounts(0, 0, 0), await ReadWorkAsync(database, token));
    }

    /// <summary>從本案合成庫取得同賣方折讓狀態，斷言只有一列並立即釋放讀取資源。</summary>
    private static async Task<byte> ReadAllowanceStateAsync(LocalDbFixture database, SellerScope scope,
        Guid allowanceId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandTimeout = 10;
        command.CommandText = "SELECT State FROM einv.Allowance WHERE SellerId = @seller AND AllowanceId = @id;";
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = scope.SellerId;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = allowanceId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        var state = reader.GetByte(0);
        Assert.False(await reader.ReadAsync(cancellationToken));
        return state;
    }

    /// <summary>同案唯一候選來源。折讓參照只在開立工作者排空後指定，與本案持久操作一併核對。</summary>
    private sealed class RefundDocuments : IMofOutboundDocuments
    {
        /// <summary>合成庫已保留的折讓意圖。</summary>
        internal PreparedAllowance? Allowance { get; set; }

        /// <summary>用本案可信資料組成傳輸候選，並確認折讓 ID 及操作 ID 都屬於同一筆。</summary>
        public ValueTask<ImmutableArray<MofOutboundDocument>> PrepareAsync(SellerProfile seller,
            ChannelOperation operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var issuedAt = operation.Invoice.IssuedAtUtc ?? OfflineMofCase.IssuedAt;
            var local = issuedAt.ToOffset(TimeSpan.FromHours(8)).DateTime;
            var date = DateOnly.FromDateTime(local);
            var number = operation.Invoice.InvoiceNumber ?? OfflineMofCase.InvoiceNumber;
            var sellerParty = new MigParty(seller.TaxId, seller.DisplayName, seller.Address);
            var buyerParty = new MigParty("0000000000", "合成買方");

            return ValueTask.FromResult(operation.Kind switch
            {
                OperationKind.Issue => ImmutableArray.Create(OfflineMofCase.MakeInvoice(seller, operation, number, issuedAt)),
                OperationKind.Void => ImmutableArray.Create(MofOutboundDocument.ReverseInvoice(OfflineMofCase.Namespaces,
                    seller, operation, new MigReversal(number, date, buyerParty.Identifier, sellerParty.Identifier,
                        date, TimeOnly.FromDateTime(local), "合成全額退款"))),
                OperationKind.Allowance when Allowance is { } saved && saved.AllowanceId == operation.AllowanceId
                    && saved.OperationId == operation.OperationId => ImmutableArray.Create(MofOutboundDocument.Allowance(
                        OfflineMofCase.Namespaces, seller, operation,
                        new MigAllowanceHeader(saved.Number, date, sellerParty, buyerParty),
                        [new MigAllowanceItem(date, number, "1", "合成商品", 0.5m, 100m, 50m, 0m, "1", "1")],
                        0m, 50m)),
                _ => ImmutableArray<MofOutboundDocument>.Empty
            });
        }
    }
}
