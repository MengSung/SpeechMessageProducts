/*
檔案整體說明
目的與定位：以 E2 服務和真 LocalDB 保護持久業務來源的冪等、不可變明細及賣方隔離。
主要功能與流程：同一賣方二十個並行請求共用資料庫且使用各自連線，再逐表檢查只留下各一張發票、明細、操作和佇列。不同來源同內容及兩賣方同一來源要分別保留。
使用邊界與維護：賣方、買方、來源與時間皆合成。主機身分及解析器是不帶可變共用狀態的替身，資料庫使用正式儲存類別；每項查詢釋放連線，最外層夾具在所有並行要求排空後刪除合成庫與實體檔。不讀取正式設定或秘密。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Invoicing.AspNetCore;
using SpeechMessage.Invoicing.Channels.Fake;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>從產品的正常服務入口走到真正的交易與索引，驗證關聯、競爭和分區。</summary>
public sealed partial class IssuePersistenceTests
{
    /// <summary>同次並行提交使用相同來源，二十個回覆必須指向同一持久發票、原操作與原編號。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Issue_SameSource_Concurrent20_CreatesOneInvoice()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var seller = NewSeller();
        await InitializeAsync(fixture, seller);
        var store = new SqlInvoiceStore(fixture.ConnectionString);
        var service = NewService(seller, store);
        var request = NewRequest("source-exact");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(1, 20).Select(async _ =>
        {
            await ready.Task;
            return await service.RequestIssueAsync(request);
        }).ToArray();

        ready.SetResult();
        var results = await Task.WhenAll(attempts);
        Assert.All(results, result => Assert.Equal(results[0], result));
        var invoiceId = Assert.IsType<Guid>(results[0].InvoiceId);
        Assert.NotNull(results[0].ChannelOrderNo);
        Assert.All(await CountsAsync(fixture), count => Assert.Equal(1, count));
        var invoice = Assert.IsType<InvoiceSnapshot>(await store.FindAsync(seller.Scope, invoiceId, default));
        Assert.Equal(request.Lines, invoice.Request.Lines.ToArray());
        Assert.Equal(results[0].ChannelOrderNo, invoice.ChannelOrderNo);
    }

    /// <summary>同品名、同金額及同內容共用顯示欄，僅來源尾端空白不同，必須保有兩張。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Issue_DifferentSourceSameContent_CreatesTwoInvoices()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var seller = NewSeller();
        await InitializeAsync(fixture, seller);
        var service = NewService(seller, new SqlInvoiceStore(fixture.ConnectionString));

        var first = await service.RequestIssueAsync(NewRequest("same-content"));
        var second = await service.RequestIssueAsync(NewRequest("same-content "));
        Assert.NotEqual(first.InvoiceId, second.InvoiceId);
        Assert.NotEqual(first.ChannelOrderNo, second.ChannelOrderNo);
        Assert.Equal(first, await service.RequestIssueAsync(NewRequest("same-content")));
        Assert.Equal(second, await service.RequestIssueAsync(NewRequest("same-content ")));
        Assert.All(await CountsAsync(fixture), count => Assert.Equal(2, count));
    }

    /// <summary>兩賣方並行使用完全相同來源。持久意圖各自存在，互查原主鍵必須回傳空值。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Issue_SameSourceAcrossSellers_RemainsIsolated()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var firstSeller = NewSeller();
        var secondSeller = NewSeller();
        await InitializeAsync(fixture, firstSeller, secondSeller);
        var store = new SqlInvoiceStore(fixture.ConnectionString);
        var request = NewRequest("shared-reference");

        var results = await Task.WhenAll(NewService(firstSeller, store).RequestIssueAsync(request),
            NewService(secondSeller, store).RequestIssueAsync(request));
        var firstId = Assert.IsType<Guid>(results[0].InvoiceId);
        var secondId = Assert.IsType<Guid>(results[1].InvoiceId);
        Assert.NotEqual(firstId, secondId);
        Assert.Null(await store.FindAsync(firstSeller.Scope, secondId, default));
        Assert.Null(await store.FindAsync(secondSeller.Scope, firstId, default));
        Assert.All(await CountsAsync(fixture), count => Assert.Equal(2, count));
    }

    /// <summary>沿用同一 SellerId 卻置換產品、租戶或種類，發票與原操作均須視為不存在。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Issue_MixedSellerScope_CannotReadInvoiceOrOperation()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var seller = NewSeller();
        var other = NewSeller();
        await InitializeAsync(fixture, seller, other);
        var store = new SqlInvoiceStore(fixture.ConnectionString);
        var issue = await NewService(seller, store).RequestIssueAsync(NewRequest("synthetic-isolation"));
        var invoiceId = Assert.IsType<Guid>(issue.InvoiceId);
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        const string sql = """
            SELECT OperationId FROM einv.InvoiceOperation WHERE SellerId = @seller AND InvoiceId = @invoice;
            """;
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
        command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = invoiceId;
        var operationId = Assert.IsType<Guid>(await command.ExecuteScalarAsync());

        SellerScope[] mixed =
        [
            seller.Scope with { TenantId = other.Scope.TenantId },
            seller.Scope with { Product = "GS " },
            seller.Scope with { Product = "OTHER" },
            seller.Scope with { Product = new string('G', 31) + "S-extra" },
            seller.Scope with { Kind = SellerKind.Platform, TenantId = null },
            seller.Scope with { SellerId = other.Scope.SellerId }
        ];
        Assert.NotNull(await store.FindAsync(seller.Scope, invoiceId, default));
        Assert.NotNull(await store.FindOperationAsync(seller.Scope, operationId, default));
        foreach (var scope in mixed)
        {
            Assert.Null(await store.FindAsync(scope, invoiceId, default));
            Assert.Null(await store.FindOperationAsync(scope, operationId, default));
        }
    }

    /// <summary>已驗證接受必須保存合成號碼、隨機碼及不可覆寫的開立時間。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public Task Fake_Accepted_MarksIssued() => VerifyFakeAsync(FakeInvoiceScenario.Accepted, InvoiceState.Issued);

    /// <summary>明確已知拒絕轉 NeedsFix，並保留通道機器代碼與去敏的說明原文。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public Task Fake_KnownRejection_MarksNeedsFix() =>
        VerifyFakeAsync(FakeInvoiceScenario.KnownRejection, InvoiceState.NeedsFix);

    /// <summary>發出前的通道逾時在本地缺乏權威證明，必須保留未知。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public Task Fake_Timeout_MarksUnknown() =>
        VerifyFakeAsync(FakeInvoiceScenario.TimeoutBeforeAccept, InvoiceState.Unknown);

    /// <summary>無法解讀的回應不可成為明確拒絕。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public Task Fake_Malformed_MarksUnknown() =>
        VerifyFakeAsync(FakeInvoiceScenario.Malformed, InvoiceState.Unknown);

    /// <summary>合成通道已保留接受結果但遺失回覆，資料庫保持 Unknown 且同租約不可再送。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public Task Fake_LostReplyAfterAccept_MarksUnknown() =>
        VerifyFakeAsync(FakeInvoiceScenario.LostReplyAfterAccept, InvoiceState.Unknown);

    /// <summary>重播開立與存證證據，插入過時的拒絕與重複回呼，原號碼及存證狀態須保留。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Fake_DuplicateOutOfOrderCallbacks_SameFinalState()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var found = await setup.Channel.QueryAsync(setup.Seller, setup.Operation, default);
        var issued = found.Evidence;
        var deposited = issued with { DepositedAtUtc = issued.IssuedAtUtc!.Value.AddMinutes(1) };
        await setup.Executor.ApplyIssueCallbackAsync(setup.Seller.Scope, setup.Operation.OperationId,
            setup.Channel, deposited);
        var oldRejected = issued with
        {
            Outcome = OutcomeKind.Rejected, Code = FakeInvoiceChannel.RejectionCode, Status = "Rejected"
        };
        foreach (var oldResult in new[] { oldRejected, issued, deposited })
        {
            await setup.Executor.ApplyIssueCallbackAsync(setup.Seller.Scope, setup.Operation.OperationId,
                setup.Channel, oldResult);
        }

        var snapshot = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(setup.Seller.Scope,
            setup.Operation.Invoice.InvoiceId, default));
        Assert.Equal(InvoiceState.Deposited, snapshot.State);
        Assert.Equal(issued.InvoiceNumber, snapshot.InvoiceNumber);
        Assert.Equal(deposited.DepositedAtUtc, snapshot.DepositedAtUtc);
    }

    /// <summary>原通道先送拒絕再送權威開立，必須與相反順序收斂；不產生第二次送件。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Fake_AuthoritativeIssuanceAfterEarlierRejection_Converges()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.KnownRejection);
        var lookup = await setup.Channel.QueryAsync(setup.Seller, setup.Operation, default);
        var authoritative = lookup.Evidence with
        {
            Outcome = OutcomeKind.Accepted,
            InvoiceNumber = "SIMU123456",
            RandomCode = "0456",
            IssuedAtUtc = new FixedClock().GetUtcNow()
        };
        await setup.Executor.ApplyIssueCallbackAsync(setup.Seller.Scope, setup.Operation.OperationId,
            setup.Channel, authoritative);
        await setup.Executor.ApplyIssueCallbackAsync(setup.Seller.Scope, setup.Operation.OperationId,
            setup.Channel, lookup.Evidence);

        var invoice = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(setup.Seller.Scope,
            setup.Operation.Invoice.InvoiceId, default));
        Assert.Equal(InvoiceState.Issued, invoice.State);
        Assert.Equal(authoritative.InvoiceNumber, invoice.InvoiceNumber);
    }

    /// <summary>在同筆交易的 Outbox 寫入點故意拒絕，發票與明細和操作必須一起回滾。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Issue_OutboxWriteFails_RollsBackTheEntireIntent()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var seller = NewSeller();
        await InitializeAsync(fixture, seller);
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        const string sql = """
            CREATE TRIGGER einv.SyntheticOutboxFault ON einv.Outbox
            AFTER INSERT AS THROW 51088, 'Synthetic outbox fault.', 1;
            """;
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        await command.ExecuteNonQueryAsync();

        var service = NewService(seller, new SqlInvoiceStore(fixture.ConnectionString));
        var failure = await Assert.ThrowsAsync<SqlException>(() => service.RequestIssueAsync(NewRequest("rollback")));
        Assert.Equal(51088, failure.Number);
        Assert.All(await CountsAsync(fixture), count => Assert.Equal(0, count));
    }


    /// <summary>即使明確指定 Fake，正式主機服務集合不可解析假通道。</summary>
    [Fact]
    public void Fake_NotRegisteredInProduction()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationManager { ["Invoicing:Channel"] = "Fake" };
        services.AddInvoicingFakeChannel(configuration, new HostBuilderEnvironment());
        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<FakeInvoiceChannel>());
        Assert.Null(provider.GetService<IInvoiceChannel>());
    }

    /// <summary>以真資料庫檢查結果、發票識別及原始去敏證據；每案獨立釋放其本機庫。</summary>
    private static async Task VerifyFakeAsync(FakeInvoiceScenario scenario, InvoiceState expected)
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, scenario);
        var snapshot = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(setup.Seller.Scope,
            setup.Operation.Invoice.InvoiceId, default));
        Assert.Equal(expected, snapshot.State);
        if (expected == InvoiceState.Issued)
        {
            Assert.NotNull(snapshot.InvoiceNumber);
            Assert.NotNull(snapshot.RandomCode);
        }
        else
        {
            Assert.Null(snapshot.InvoiceNumber);
            Assert.Null(snapshot.RandomCode);
        }

        if (expected == InvoiceState.NeedsFix)
        {
            await using var connection = new SqlConnection(fixture.ConnectionString);
            await connection.OpenAsync();
            const string sql = """
                SELECT ResultCode, SafeMessage FROM einv.InvoiceAttempt
                WHERE SellerId = @seller AND OperationId = @operation AND Outcome = 2;
                """;
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = setup.Seller.Scope.SellerId;
            command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = setup.Operation.OperationId;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(FakeInvoiceChannel.RejectionCode, reader.GetString(0));
            Assert.Equal("Synthetic known rejection.", reader.GetString(1));
        }
    }

    /// <summary>建立獨立平台賣方的合成工作，仿造後續工作程序已領租約，並驗證同租約兩個呼叫只准一次。</summary>
    private static async Task<FakeSetup> StartSendAsync(LocalDbFixture fixture, FakeInvoiceScenario scenario)
    {
        var seller = NewSeller() with
        {
            Scope = new SellerScope(Guid.NewGuid(), "GS", SellerKind.Platform, null),
            TransmissionEnabled = true
        };
        var clock = new FixedClock();
        await InitializeAsync(fixture, seller);
        var store = new SqlInvoiceStore(fixture.ConnectionString);
        var service = NewService(seller, store);
        var issue = await service.RequestIssueAsync(NewRequest("synthetic-channel"));
        var owner = Guid.NewGuid();
        var until = clock.GetUtcNow().AddMinutes(1);
        Guid operationId;
        await using (var connection = new SqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            const string sql = """
                UPDATE einv.Outbox SET LeaseOwner = @owner, LeaseUntilUtc = @until
                OUTPUT inserted.OperationId WHERE SellerId = @seller;
                """;
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
            command.Parameters.Add("@owner", SqlDbType.UniqueIdentifier).Value = owner;
            command.Parameters.Add("@until", SqlDbType.DateTimeOffset).Value = until;
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
            operationId = Assert.IsType<Guid>(await command.ExecuteScalarAsync());
        }

        var operation = Assert.IsType<ChannelOperation>(await store.FindOperationAsync(seller.Scope, operationId, default));
        var lease = new OutboxLease(operationId, owner, until, seller.CredentialEpoch, 0, false);
        var channel = new FakeInvoiceChannel(clock);
        channel.SetScenario(seller.Scope.SellerId, issue.ChannelOrderNo!, scenario);
        var executor = new OperationExecutor(store, new SqlIssueExecutionStore(fixture.ConnectionString, store), clock);
        var sends = await Task.WhenAll(executor.ExecuteIssueAsync(seller, lease, channel),
            executor.ExecuteIssueAsync(seller, lease, channel));
        Assert.Single(sends.Where(sent => sent));
        return new FakeSetup(seller, store, executor, channel, operation);
    }

    /// <summary>只在當次測試保留的一次操作資料及無 I/O 的假通道，資源由測試夾具釋放。</summary>
    private sealed record FakeSetup(SellerProfile Seller, SqlInvoiceStore Store, OperationExecutor Executor,
        FakeInvoiceChannel Channel, ChannelOperation Operation);

    /// <summary>提供服務登錄測試的最小正式主機環境，無外部檔案或 I/O。</summary>
    private sealed class HostBuilderEnvironment : IHostEnvironment
    {
        /// <summary>測試固定在正式環境。</summary>
        public string EnvironmentName { get; set; } = Environments.Production;
        /// <summary>測試程序的顯示名稱。</summary>
        public string ApplicationName { get; set; } = nameof(IssuePersistenceTests);
        /// <summary>測試不需去檔案系統找設定。</summary>
        public string ContentRootPath { get; set; } = string.Empty;
        /// <summary>測試使用固定不開啟檔案的提供者。</summary>
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }


    /// <summary>每次造新的合成租戶，SQL 的租戶唯一索引維持作用，測試不用借平台資料或允許傳輸。</summary>
    private static SellerProfile NewSeller() =>
        new(new SellerScope(Guid.NewGuid(), "GS", SellerKind.Tenant, Guid.NewGuid()),
            "00000000", "合成賣方", "Fake", IssueMode.Managed, InvoicingEnvironment.Test, 0, false);

    /// <summary>標準的一筆新臺幣明細與紙本選項，只有伺服器來源鍵由測試指定。</summary>
    private static IssueRequest NewRequest(string source) =>
        new("Synthetic", source, new BuyerInfo(CarrierChoice.Paper, PrintRequested: true),
            [new InvoiceLine(1, "合成品項", 1, 50, 50)], 50, SalesAmount: 50);

    /// <summary>正式入口只借用單一測試情境的固定主機身分、賣方與時鐘。</summary>
    private static InvoicingService NewService(SellerProfile seller, SqlInvoiceStore store)
    {
        var host = new VerifiedHost(seller);
        return new InvoicingService(host, host, store, new FixedClock());
    }

    /// <summary>在本案 LocalDB 初始化結構並建立相同資料庫內的合成賣方，各次呼叫擁有其連線。</summary>
    private static async Task InitializeAsync(LocalDbFixture fixture, params SellerProfile[] sellers)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await InvoicingSchema.ApplyAsync(connection);
        foreach (var seller in sellers)
        {
            const string sql = """
                INSERT einv.SellerProfile
                    (SellerId, Product, SellerKind, TenantId, TaxId, DisplayName, ChannelName, IssueMode, Environment, TransmissionEnabled)
                VALUES (@seller, 'GS', @kind, @tenant, '00000000', N'合成賣方', 'Fake', 0, 0, @enabled);
                """;
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
            command.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = (object?)seller.Scope.TenantId ?? DBNull.Value;
            command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)seller.Scope.Kind;
            command.Parameters.Add("@enabled", SqlDbType.Bit).Value = seller.TransmissionEnabled;
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>直接從本案資料庫讀取四表計數，命令、連線與讀取器都在回傳前釋放。</summary>
    private static async Task<int[]> CountsAsync(LocalDbFixture fixture)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        const string sql = """
            SELECT (SELECT COUNT(*) FROM einv.Invoice), (SELECT COUNT(*) FROM einv.InvoiceLine),
                (SELECT COUNT(*) FROM einv.InvoiceOperation), (SELECT COUNT(*) FROM einv.Outbox);
            """;
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return [reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3)];
    }

    /// <summary>單次服務使用的合成可信主機，只有不可變賣方資料，沒有登入或資源。</summary>
    /// <param name="seller">同一測試授權的賣方。</param>
    private sealed class VerifiedHost(SellerProfile seller) : IInvoicingCallerScope, ISellerResolver
    {
        /// <summary>固定回傳本測試驗證過的租戶，不採用任何請求資料取得身分。</summary>
        public ValueTask<InvoicingCaller?> GetVerifiedCallerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<InvoicingCaller?>(new(seller.Scope.Product, seller.Scope.Kind, seller.Scope.TenantId));

        /// <summary>僅在伺服器指定租戶與本測試設定相符時返回資料。</summary>
        public Task<SellerProfile?> ResolveAsync(InvoicingCaller caller, CancellationToken cancellationToken) =>
            Task.FromResult(caller.TenantId == seller.Scope.TenantId ? seller : null);
    }

    /// <summary>測試用固定時刻，不擁有計時器或背景工作。</summary>
    private sealed class FixedClock : TimeProvider
    {
        /// <summary>所有並行請求讀取同一時刻，避免由時間先後隱藏競爭。</summary>
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    }
}
