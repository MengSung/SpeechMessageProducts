/*
檔案整體說明
目的與定位：以產品正常呼叫入口驗證賣方隔離及四種開立模式，防止以買方欄位或來源 ID 取得別的賣方權限。
主要功能與流程：在實際 LocalDB 建立四種模式的合成賣方，從可信主機解析器進入 E2 服務，交叉讀回同時寫入的資料及驗證列數。
使用邊界與維護：不使用測試平台、User Secrets 或真實票號。每個案例獨立擁有夾具及連線；作業完成後先釋放 SQL 資源，再由夾具確認排空及清除。
故障注入包括不存在租戶、嘗試跨賣方讀回、真實唯一鍵重複及不適用模式。決定性斷言使用持久化的發票、操作與佇列。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>驗證主機已驗證的範圍如何轉成有資料庫邊界的模式行為。</summary>
public sealed class SellerModesTests
{
    private static readonly DateTimeOffset KnownTime = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    /// <summary>兩個同產品租戶用同業務來源並行開立，互相讀不到持久化快照。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Isolation_TwoSellersConcurrent_NoCrossRead()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = await OpenAsync(database, token);
        var first = await InsertAsync(connection, "GS", IssueMode.Managed, SellerKind.Tenant, token);
        var second = await InsertAsync(connection, "GS", IssueMode.Managed, SellerKind.Tenant, token);
        var scopeA = new InvoicingCaller(first.Product, first.Kind, first.TenantId);
        var scopeB = new InvoicingCaller(second.Product, second.Kind, second.TenantId);
        var results = await Task.WhenAll(
            Service(database, scopeA).RequestIssueAsync(Request("same-source"), token),
            Service(database, scopeB).RequestIssueAsync(Request("same-source"), token));
        var left = results[0];
        var right = results[1];
        Assert.NotNull(left.InvoiceId);
        Assert.NotNull(right.InvoiceId);
        Assert.NotEqual(left.InvoiceId, right.InvoiceId);
        Assert.NotEqual(left.ChannelOrderNo, right.ChannelOrderNo);
        var store = new SqlInvoiceStore(database.ConnectionString);
        Assert.NotNull(await store.FindAsync(first, left.InvoiceId.Value, token));
        Assert.NotNull(await store.FindAsync(second, right.InvoiceId.Value, token));
        Assert.Null(await store.FindAsync(first, right.InvoiceId.Value, token));
        Assert.Null(await store.FindAsync(second, left.InvoiceId.Value, token));
        Assert.Null(await store.FindAsync(first with { TenantId = second.TenantId }, left.InvoiceId.Value, token));
        Assert.Null(await store.FindAsync(first with { Product = "gs" }, left.InvoiceId.Value, token));
        var profiles = new SqlSellerProfileStore(database.ConnectionString);
        Assert.Null(await profiles.FindByScopeAsync(first with { TenantId = second.TenantId }, token));
        Assert.Null(await profiles.FindByScopeAsync(first with { Product = "gs" }, token));
    }

    /// <summary>同時領取合成賣方 A、B 的工作，錯產品及過期版次均不授予租約。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Isolation_OutboxClaim_NeverReturnsOtherSellersWork()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = await OpenAsync(database, token);
        var first = await InsertAsync(connection, "GS", IssueMode.Managed, SellerKind.Platform, token);
        var second = await InsertAsync(connection, "GB", IssueMode.Managed, SellerKind.Platform, token);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE einv.SellerProfile SET TransmissionEnabled = 1;";
            Assert.Equal(2, await command.ExecuteNonQueryAsync(token));
        }

        var results = await Task.WhenAll(
            Service(database, new InvoicingCaller(first.Product, first.Kind, null)).RequestIssueAsync(Request("same-source"), token),
            Service(database, new InvoicingCaller(second.Product, second.Kind, null)).RequestIssueAsync(Request("same-source"), token));
        var outbox = new SqlOutboxStore(database.ConnectionString);
        var now = TimeProvider.System.GetUtcNow();
        var until = now.AddMinutes(1);
        Assert.Empty(await outbox.ClaimAsync(first with { Product = second.Product }, Guid.NewGuid(), now, until, 5, token));
        var claimed = await Task.WhenAll(
            outbox.ClaimAsync(first, Guid.NewGuid(), now, until, 5, token),
            outbox.ClaimAsync(second, Guid.NewGuid(), now, until, 5, token));
        var leaseA = Assert.Single(claimed[0]);
        var leaseB = Assert.Single(claimed[1]);
        Assert.NotEqual(leaseA.OperationId, leaseB.OperationId);
        var store = new SqlInvoiceStore(database.ConnectionString);
        Assert.Equal(results[0].InvoiceId, (await store.FindOperationAsync(first, leaseA.OperationId, token))?.Invoice.InvoiceId);
        Assert.Equal(results[1].InvoiceId, (await store.FindOperationAsync(second, leaseB.OperationId, token))?.Invoice.InvoiceId);
        Assert.Null(await store.FindOperationAsync(first, leaseB.OperationId, token));
        Assert.Null(await store.FindOperationAsync(first with { Product = second.Product }, leaseA.OperationId, token));
        Assert.Null(await store.FindOperationAsync(second, leaseA.OperationId, token));
        Assert.False(await outbox.ReleaseAsync(second, leaseA, token));
        Assert.True(await outbox.ReleaseAsync(first, leaseA, token));
        Assert.True(await outbox.ReleaseAsync(second, leaseB, token));

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE einv.SellerProfile SET CredentialEpoch = 1 WHERE Product = 'GS';";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }
        Assert.Empty(await outbox.ClaimAsync(first, Guid.NewGuid(), now, until, 5, token));
        var stillCurrent = Assert.Single(await outbox.ClaimAsync(second, Guid.NewGuid(), now, until, 5, token));
        Assert.Equal(leaseB.OperationId, stillCurrent.OperationId);
        Assert.True(await outbox.ReleaseAsync(second, stillCurrent, token));
    }

    /// <summary>來源文字即使是另一個賣方的 GUID，仍只在可信主機提供的範圍內建立資料。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Resolver_CallerSuppliedSellerId_Ignored()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = await OpenAsync(database, token);
        var authorized = await InsertAsync(connection, "GS", IssueMode.Managed, SellerKind.Platform, token);
        var other = await InsertAsync(connection, "GB", IssueMode.Managed, SellerKind.Platform, token);
        var caller = new InvoicingCaller(authorized.Product, authorized.Kind, authorized.TenantId);
        var result = await Service(database, caller).RequestIssueAsync(Request(other.SellerId.ToString("D")), token);
        Assert.NotNull(result.InvoiceId);
        var store = new SqlInvoiceStore(database.ConnectionString);
        Assert.NotNull(await store.FindAsync(authorized, result.InvoiceId.Value, token));
        Assert.Null(await store.FindAsync(other, result.InvoiceId.Value, token));
    }

    /// <summary>不存在與偽造的範圍在進入開立交易前即遭拒絕。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Resolver_UnknownScope_FailsClosed()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = await OpenAsync(database, token);
        await InsertAsync(connection, "GS", IssueMode.Managed, SellerKind.Tenant, token);
        var caller = new InvoicingCaller("GS", SellerKind.Tenant, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Service(database, caller).RequestIssueAsync(Request("one"), token));
        Assert.Equal(0, await CountWorkAsync(connection, token));
    }

    /// <summary>不開立模式即使收到合法請求，也不得建立發票、操作或佇列。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task ModeD_RequestIssue_CreatesNothing()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = await OpenAsync(database, token);
        var scope = await InsertAsync(connection, "GB", IssueMode.Disabled, SellerKind.Platform, token);
        var result = await Service(database, new InvoicingCaller(scope.Product, scope.Kind, null))
            .RequestIssueAsync(Request("skip"), token);
        Assert.Equal(new IssueResult(null, null, InvoiceState.NotApplicable), result);
        Assert.Equal(0, await CountWorkAsync(connection, token));
    }

    /// <summary>付款商代開時只登錄既有發票及回傳日期，不新增開立操作或送件佇列。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task ModeB_PaymentProvider_RegistersWithoutSending()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = await OpenAsync(database, token);
        var scope = await InsertAsync(connection, "GB", IssueMode.PaymentProvider, SellerKind.Platform, token);
        var service = Service(database, new InvoicingCaller(scope.Product, scope.Kind, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestIssueAsync(Request("source"), token));
        var registration = new ExternalInvoiceRegistration(Request("source"), "ZZ00000002", KnownTime);
        var result = await service.RegisterExternalInvoiceAsync(registration, token);
        Assert.Equal(InvoiceState.Issued, result.State);
        var invoice = await new SqlInvoiceStore(database.ConnectionString).FindAsync(scope, result.InvoiceId!.Value, token);
        Assert.NotNull(invoice);
        Assert.Equal(registration.InvoiceNumber, invoice.InvoiceNumber);
        Assert.Equal(KnownTime, invoice.IssuedAtUtc);
        Assert.Equal(1, await CountWorkAsync(connection, token));
    }

    /// <summary>外部登錄同來源維持業務身分，不同來源試圖重複使用同一票號時，SQL 拒絕第二筆。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task ModeC_RegisterExternal_DuplicateNumber_Rejected()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        await using var database = await LocalDbFixture.CreateAsync(token);
        await using var connection = await OpenAsync(database, token);
        var scope = await InsertAsync(connection, "GG", IssueMode.External, SellerKind.Platform, token);
        var service = Service(database, new InvoicingCaller(scope.Product, scope.Kind, null));
        var existing = new ExternalInvoiceRegistration(Request("first"), "ZZ00000001", KnownTime);
        var result = await service.RegisterExternalInvoiceAsync(existing, token);
        Assert.Equal(InvoiceState.Issued, result.State);
        Assert.Equal(result, await service.RegisterExternalInvoiceAsync(existing, token));
        var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterExternalInvoiceAsync(
            existing with { Request = Request("second") }, token));
        Assert.Contains("conflicts", conflict.Message, StringComparison.Ordinal);
        Assert.Equal(1, await CountWorkAsync(connection, token));
    }

    /// <summary>即使呼叫端取得非法開啟傳輸的租戶快照，前置守門也拒絕並指明財政部尚未核定。</summary>
    [Fact]
    public void ModeA_TenantSeller_TransmissionDisabled()
    {
        var scope = new SellerScope(Guid.NewGuid(), "Synthetic", SellerKind.Tenant, Guid.NewGuid());
        var profile = new SellerProfile(scope, "00000000", "合成賣方", "Fake", IssueMode.Managed,
            InvoicingEnvironment.Test, 0, true);
        Assert.Contains("待財政部答覆", IssueModeHandler.TransmissionBlockReason(profile), StringComparison.Ordinal);
    }

    /// <summary>以真實服務及持久化儲存擷取驗收結果，假主機只提供本案例的固定授權。</summary>
    private static InvoicingService Service(LocalDbFixture database, InvoicingCaller caller) =>
        new(new FixedCaller(caller), new SellerResolver(new SqlSellerProfileStore(database.ConnectionString)),
            new SqlInvoiceStore(database.ConnectionString), TimeProvider.System);

    /// <summary>建立合法且不含真實買方或字軌的紙本業務意圖。</summary>
    private static IssueRequest Request(string source) =>
        new("Synthetic", source, new BuyerInfo(CarrierChoice.Paper, PrintRequested: true),
            [new InvoiceLine(1, "合成品項", 1, 50, 50)], 50, SalesAmount: 50);

    /// <summary>建立這次測試唯一使用的 SQL 連線並套用真實資料表。失敗時先清理再重新拋出。</summary>
    private static async Task<SqlConnection> OpenAsync(LocalDbFixture fixture, CancellationToken token)
    {
        var connection = new SqlConnection(fixture.ConnectionString);
        try
        {
            await connection.OpenAsync(token);
            await InvoicingSchema.ApplyAsync(connection, token);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>以權威資料庫鍵植入合成設定，租戶與測試模式不開啟傳輸。</summary>
    private static async Task<SellerScope> InsertAsync(SqlConnection connection, string product,
        IssueMode mode, SellerKind kind, CancellationToken token)
    {
        var scope = new SellerScope(Guid.NewGuid(), product, kind, kind == SellerKind.Tenant ? Guid.NewGuid() : null);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT einv.SellerProfile (SellerId, Product, SellerKind, TenantId, TaxId, DisplayName, ChannelName,
                IssueMode, Environment) VALUES (@seller, @product, @kind, @tenant, '00000000', N'合成賣方', 'Fake', @mode, 0);
            """;
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = scope.SellerId;
        command.Parameters.Add("@product", SqlDbType.VarChar, 32).Value = product;
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)kind;
        command.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = (object?)scope.TenantId ?? DBNull.Value;
        command.Parameters.Add("@mode", SqlDbType.TinyInt).Value = (byte)mode;
        Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        return scope;
    }

    /// <summary>計算合成資料庫中由開立或外部登錄可能產生的全部業務列，不混入賣方設定。</summary>
    private static async Task<int> CountWorkAsync(SqlConnection connection, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT (SELECT COUNT(*) FROM einv.Invoice) + (SELECT COUNT(*) FROM einv.InvoiceOperation)
                + (SELECT COUNT(*) FROM einv.Outbox);
            """;
        return Assert.IsType<int>(await command.ExecuteScalarAsync(token));
    }

    /// <summary>只擁有本案例的合成身分，不保存工作、連線、請求或其他案例資料。</summary>
    private sealed class FixedCaller(InvoicingCaller value) : IInvoicingCallerScope
    {
        /// <summary>回傳測試主機預先指定的範圍，忽略所有開立請求欄位。</summary>
        public ValueTask<InvoicingCaller?> GetVerifiedCallerAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<InvoicingCaller?>(value);
        }
    }
}
