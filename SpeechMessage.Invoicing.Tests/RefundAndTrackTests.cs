/*
檔案整體說明
目的與定位：驗證 E4 退款分流、截止、原票身分、折讓額度與測試字軌分配。
主要功能與流程：使用只由測試控制的時鐘，核對期別和截止日。合成原發票經核心開立入口建立，兩個折讓及五十個取號由 LocalDB 實際競爭；直接檢查輸出與持久狀態。
使用邊界與維護：每案獨立擁有合成賣方、假通道與 LocalDB；連線和工作均在夾具釋放前完成。沒有財政部、正式字軌或買方真實資料。測試失敗應能指出是分流、原值覆寫、原子取號或累計並行契約。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Channels.Fake;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>對同賣方與同業務身分驗證 E4 的純規則及真 SQL 寫入。</summary>
public sealed partial class IssuePersistenceTests
{
    /// <summary>全額且在截止時間內，應選作廢原票。</summary>
    [Fact]
    public void Refund_FullBeforeCutoff_RoutesToVoid()
    {
        var (invoice, clock) = RefundFixture();
        Assert.Equal(OperationKind.Void, new RefundRouter(new VoidCutoffPolicy(clock)).Route(invoice, invoice.Request.TotalAmount).Kind);
    }

    /// <summary>超過次期 7 日的全額退款，應保留原票並選折讓。</summary>
    [Fact]
    public void Refund_AfterCutoff_RoutesToAllowance()
    {
        var (invoice, clock) = RefundFixture();
        clock.Now = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.FromHours(8));
        Assert.Equal(OperationKind.Allowance, new RefundRouter(new VoidCutoffPolicy(clock)).Route(invoice, invoice.Request.TotalAmount).Kind);
    }

    /// <summary>部分退款即使可作廢仍選折讓，防止整張原票被取消。</summary>
    [Fact]
    public void Refund_Partial_RoutesToAllowance()
    {
        var (invoice, clock) = RefundFixture();
        Assert.Equal(OperationKind.Allowance, new RefundRouter(new VoidCutoffPolicy(clock)).Route(invoice, 1m).Kind);
    }

    /// <summary>不改金額且在截止前，送件意圖要求註銷後重傳原身分。</summary>
    [Fact]
    public void Refund_DataFixOnly_RoutesToCancelReissue()
    {
        var (invoice, clock) = RefundFixture();
        Assert.Equal(OperationKind.CancelReissue, new RefundRouter(new VoidCutoffPolicy(clock)).Route(invoice, 0m, dataFixOnly: true).Kind);
    }

    /// <summary>作廢截止秒仍可安排；時鐘越過一毫秒便不可安排。</summary>
    [Fact]
    public void Void_AfterCutoff_Rejected()
    {
        var (invoice, clock) = RefundFixture();
        var issued = invoice.IssuedAtUtc!.Value;
        var policy = new VoidCutoffPolicy(clock);
        clock.Now = new DateTimeOffset(2026, 3, 7, 23, 59, 59, TimeSpan.FromHours(8));
        Assert.Equal(clock.Now, policy.Deadline(issued));
        Assert.True(policy.Allows(issued));
        clock.Now = clock.Now.AddMilliseconds(1);
        Assert.False(policy.Allows(issued));
    }

    /// <summary>LocalDB 保存註銷、重傳階段，核對錯誤時刻、亂序回覆及同原號重傳。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task CancelReissue_KeepsNumberAndDate()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var scope = setup.Seller.Scope;
        var before = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, setup.Operation.Invoice.InvoiceId, default));
        var clock = new OutboxTestClock { Now = before.IssuedAtUtc!.Value.AddDays(1) };
        var store = new SqlInvoiceReversalStore(fixture.ConnectionString, setup.Store, clock);
        var operationId = Guid.NewGuid();
        var original = Assert.IsType<ChannelOperation>(await store.PrepareAsync(scope, before.InvoiceId,
            operationId, OperationKind.CancelReissue, new VoidCutoffPolicy(clock)));
        var initial = AdjustmentProtocol.Begin(original);
        var profile = setup.Seller with { TransmissionEnabled = true };
        var cancelled = await setup.Channel.SendAdjustmentAsync(profile, initial);
        var buyer = before.Request.Buyer with { Name = "合成資料修正" };
        var reissue = Assert.IsType<AdjustmentDispatch>(AdjustmentProtocol.StartReissue(initial, cancelled, buyer));
        Assert.Equal("F0401", reissue.MessageType);
        Assert.Equal(before.InvoiceId, reissue.Operation.Invoice.InvoiceId);
        Assert.Equal(before.InvoiceNumber, reissue.Operation.Invoice.InvoiceNumber);
        Assert.Equal(before.IssuedAtUtc, reissue.Operation.Invoice.IssuedAtUtc);
        var result = await setup.Channel.SendAdjustmentAsync(profile, reissue);
        Assert.False(await store.ConfirmAsync(scope, operationId, result, buyer));
        Assert.Null(await store.ReserveReissueAsync(scope, operationId, buyer));
        Assert.True(await store.ConfirmAsync(scope, operationId, cancelled));
        Assert.False(await store.ConfirmAsync(scope, operationId, result, buyer));
        var reservations = await Task.WhenAll(store.ReserveReissueAsync(scope, operationId, buyer),
            store.ReserveReissueAsync(scope, operationId, buyer));
        Assert.All(reservations, item => Assert.Equal(reissue.Operation.OperationKey,
            Assert.IsType<AdjustmentDispatch>(item).Operation.OperationKey));
        Assert.False(await store.ConfirmAsync(scope, operationId,
            result with { IssuedAtUtc = before.IssuedAtUtc.Value.AddDays(1) }, buyer));
        Assert.False(await store.ConfirmAsync(scope, operationId, result, buyer with { Name = "不相符" }));
        Assert.True(await store.ConfirmAsync(scope, operationId, result, buyer));
        Assert.True(await store.ConfirmAsync(scope, operationId, result, buyer));
        var after = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, before.InvoiceId, default));
        Assert.Equal(before.InvoiceNumber, after.InvoiceNumber);
        Assert.Equal(before.IssuedAtUtc, after.IssuedAtUtc);
        Assert.Equal(before.Request.TotalAmount, after.Request.TotalAmount);
        Assert.Equal(buyer, after.Request.Buyer);
    }

    /// <summary>註銷已獲權威確認後，同號重傳的明確拒絕轉人工且不能被遲到的註銷拒絕回復。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task CancelReissue_ReissueRejected_AfterCancellation_GoesToManualReview()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var scope = setup.Seller.Scope;
        var profile = setup.Seller with { TransmissionEnabled = true };
        var invoice = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, setup.Operation.Invoice.InvoiceId, default));
        var clock = new OutboxTestClock { Now = invoice.IssuedAtUtc!.Value.AddDays(1) };
        var store = new SqlInvoiceReversalStore(fixture.ConnectionString, setup.Store, clock);
        var operationId = Guid.NewGuid();
        var operation = Assert.IsType<ChannelOperation>(await store.PrepareAsync(scope, invoice.InvoiceId,
            operationId, OperationKind.CancelReissue, new VoidCutoffPolicy(clock)));
        var initial = AdjustmentProtocol.Begin(operation);
        var cancelled = await setup.Channel.SendAdjustmentAsync(profile, initial);
        Assert.True(await store.ConfirmAsync(scope, operationId, cancelled));

        var buyer = invoice.Request.Buyer with { Name = "合成資料修正" };
        var dispatch = Assert.IsType<AdjustmentDispatch>(await store.ReserveReissueAsync(scope, operationId, buyer));
        var rejected = new ChannelResult(OutcomeKind.Rejected, dispatch.Operation.Invoice.ChannelOrderNo,
            dispatch.Operation.OperationKey, Verified: true, Status: "Rejected", Code: FakeInvoiceChannel.RejectionCode);
        Assert.True(await store.RejectAsync(scope, operationId, dispatch, rejected, setup.Channel));
        var lateReissueSuccess = await setup.Channel.SendAdjustmentAsync(profile, dispatch);
        Assert.False(await store.ConfirmAsync(scope, operationId, lateReissueSuccess, buyer));
        Assert.False(await store.RejectAsync(scope, operationId, initial,
            cancelled with { Outcome = OutcomeKind.Rejected, Status = "Rejected", Code = FakeInvoiceChannel.RejectionCode },
            setup.Channel));
        var saved = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, invoice.InvoiceId, default));
        Assert.Equal(InvoiceState.ManualReview, saved.State);
        Assert.Equal(invoice.InvoiceNumber, saved.InvoiceNumber);
        Assert.Equal(invoice.IssuedAtUtc, saved.IssuedAtUtc);
    }

    /// <summary>臺灣日界比 UTC 早八小時；民國雙數月跨年時重算。</summary>
    [Theory]
    [InlineData("2026-02-28T15:59:59Z", "11502")]
    [InlineData("2026-02-28T16:00:00Z", "11504")]
    [InlineData("2026-12-31T16:00:00Z", "11602")]
    public void Period_YearMonth_IsRocEvenMonth(string time, string expected) =>
        Assert.Equal(expected, PeriodRules.YearMonth(DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>跳號、跳號相鄰及未用尾段保留完整區間；重複身分不能靜默省略。</summary>
    [Fact]
    public void BlankTrack_UnusedRanges_IncludeSkipped()
    {
        Assert.Equal<BlankTrackRange>([new BlankTrackRange(102, 103), new BlankTrackRange(107, 115)],
            BlankTrackCalculator.Calculate(100, 115, 108, [107, 103, 102]));
        Assert.Throws<InvalidOperationException>(() => BlankTrackCalculator.Calculate(100, 115, 108, [105, 105]));
    }

    /// <summary>缺買方同意時不能到達 SQL，無效連線設定只用來驗證短路行為。</summary>
    [Fact]
    public async Task Allowance_WithoutConsent_CannotSend()
    {
        var (invoice, clock) = RefundFixture();
        var service = new AllowanceService(new SqlAllowanceStore("unavailable"), clock);
        Assert.Null(await service.PrepareAsync(invoice.Scope, new AllowanceRequest(Guid.NewGuid(), invoice.InvoiceId, null,
            [new AllowancePortion(1, 1m, 1m, 1m, 0m)])));
    }

    /// <summary>同原票兩筆合計超過額度只准一筆；重試得原單號，混入別產品不能窺讀。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Allowance_ConcurrentCumulative_CannotExceedOriginal()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var scope = setup.Seller.Scope;
        var original = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, setup.Operation.Invoice.InvoiceId, default));
        var issued = original.IssuedAtUtc!.Value;
        var clock = new OutboxTestClock { Now = issued.AddHours(1) };
        var service = new AllowanceService(new SqlAllowanceStore(fixture.ConnectionString), clock);
        var line = original.Request.Lines[0];
        var portion = new AllowancePortion(line.Sequence, line.Quantity, line.UnitPrice, line.Amount, 0m);
        var first = new AllowanceRequest(Guid.NewGuid(), original.InvoiceId,
            new AllowanceConsent(issued.AddMinutes(1), "Test", "e4-consent"), [portion]);
        var second = first with { AllowanceId = Guid.NewGuid() };
        var results = await Task.WhenAll(service.PrepareAsync(scope, first), service.PrepareAsync(scope, second));
        var winner = Assert.Single(results.OfType<PreparedAllowance>());
        var repeated = await service.PrepareAsync(scope, results[0] is null ? second : first);
        Assert.Equal(winner, repeated);
        Assert.Null(await service.PrepareAsync(scope with { Product = "GS " }, results[0] is null ? second : first));
    }

    /// <summary>折讓類型只由產品指定為 2，SQL 建立列與可傳輸結果均維持固定值。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Allowance_TypeIsAlways2()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var invoice = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(setup.Seller.Scope, setup.Operation.Invoice.InvoiceId, default));
        var issued = invoice.IssuedAtUtc!.Value;
        var clock = new OutboxTestClock { Now = issued.AddHours(1) };
        var orig = invoice.Request.Lines[0];
        var allowance = new AllowanceRequest(Guid.NewGuid(), invoice.InvoiceId, new AllowanceConsent(issued, "Test", "type"),
            [new AllowancePortion(orig.Sequence, orig.Quantity, orig.UnitPrice, orig.Amount, 0m)]);
        var saved = Assert.IsType<PreparedAllowance>(await new AllowanceService(new SqlAllowanceStore(fixture.ConnectionString), clock)
            .PrepareAsync(setup.Seller.Scope, allowance));
        Assert.Equal((byte)2, saved.AllowanceType);
        Assert.Equal(16, saved.Number.Length);
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        using var command = new SqlCommand("SELECT AllowanceType FROM einv.Allowance WHERE SellerId = @seller AND AllowanceId = @id;", connection);
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = setup.Seller.Scope.SellerId;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = saved.AllowanceId;
        Assert.Equal((byte)2, Assert.IsType<byte>(await command.ExecuteScalarAsync()));
    }

    /// <summary>G0501 沒有權威成功不釋出額度；合成確定作廢後本期允許新折讓。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Allowance_Void_ReleasesAmountOnlyAfterVerifiedReceipt()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var profile = setup.Seller with { TransmissionEnabled = true };
        var scope = profile.Scope;
        var original = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, setup.Operation.Invoice.InvoiceId, default));
        var clock = new OutboxTestClock { Now = original.IssuedAtUtc!.Value.AddHours(1) };
        var store = new SqlAllowanceStore(fixture.ConnectionString);
        var service = new AllowanceService(store, clock);
        var line = original.Request.Lines[0];
        var request = new AllowanceRequest(Guid.NewGuid(), original.InvoiceId,
            new AllowanceConsent(clock.Now.AddMinutes(-1), "Test", "void-allowance"),
            [new AllowancePortion(line.Sequence, line.Quantity, line.UnitPrice, line.Amount, 0m)]);
        var prepared = Assert.IsType<PreparedAllowance>(await service.PrepareAsync(scope, request));
        var allowance = Assert.IsType<ChannelOperation>(await setup.Store.FindOperationAsync(scope, prepared.OperationId, default));
        var issued = await setup.Channel.SendAdjustmentAsync(profile, AdjustmentProtocol.Begin(allowance));
        Assert.True(await store.ConfirmAsync(scope, allowance.OperationId, issued, clock.Now, setup.Store));
        var lateRejection = new ChannelResult(OutcomeKind.Rejected, allowance.Invoice.ChannelOrderNo,
            allowance.OperationKey, Verified: true, Status: "Rejected", Code: FakeInvoiceChannel.RejectionCode);
        Assert.False(await store.RejectAsync(scope, allowance.OperationId, allowance, lateRejection,
            setup.Channel, clock.Now));
        var reversal = Assert.IsType<ChannelOperation>(await store.PrepareVoidAsync(scope,
            prepared.AllowanceId, Guid.NewGuid(), clock.Now, setup.Store));
        var next = request with { AllowanceId = Guid.NewGuid() };
        Assert.False(await store.ConfirmAsync(scope, reversal.OperationId,
            new ChannelResult(OutcomeKind.Unknown), clock.Now, setup.Store));
        Assert.Null(await service.PrepareAsync(scope, next));
        var voided = await setup.Channel.SendAdjustmentAsync(profile, AdjustmentProtocol.Begin(reversal));
        Assert.True(await store.ConfirmAsync(scope, reversal.OperationId, voided, clock.Now, setup.Store));
        Assert.NotNull(await service.PrepareAsync(scope, next));
    }

    /// <summary>合成通道的已知明確拒絕會釋出預留折讓額，但未驗證或未知證據不能釋出。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Allowance_KnownRejection_ReleasesReservation()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var scope = setup.Seller.Scope;
        var profile = setup.Seller with { TransmissionEnabled = true };
        var original = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, setup.Operation.Invoice.InvoiceId, default));
        var clock = new OutboxTestClock { Now = original.IssuedAtUtc!.Value.AddHours(1) };
        var service = new AllowanceService(new SqlAllowanceStore(fixture.ConnectionString), clock);
        var line = original.Request.Lines[0];
        var consent = new AllowanceConsent(clock.Now.AddMinutes(-1), "Test", "rejection-release");
        var first = new AllowanceRequest(Guid.NewGuid(), original.InvoiceId, consent,
            [new AllowancePortion(line.Sequence, line.Quantity, line.UnitPrice, line.Amount, 0m)]);
        var rejected = Assert.IsType<PreparedAllowance>(await service.PrepareAsync(scope, first));
        var operation = Assert.IsType<ChannelOperation>(await setup.Store.FindOperationAsync(scope, rejected.OperationId, default));
        var channel = setup.Channel;
        var rejection = new ChannelResult(OutcomeKind.Rejected, operation.Invoice.ChannelOrderNo,
            operation.OperationKey, Verified: true, Status: "Rejected", Code: FakeInvoiceChannel.RejectionCode);
        var store = new SqlAllowanceStore(fixture.ConnectionString);
        Assert.False(await store.RejectAsync(scope, operation.OperationId, operation,
            rejection with { Verified = false }, channel, clock.Now));
        Assert.True(await store.RejectAsync(scope, operation.OperationId, operation, rejection, channel, clock.Now));
        var lateSuccess = await channel.SendAdjustmentAsync(profile, AdjustmentProtocol.Begin(operation));
        Assert.False(await store.ConfirmAsync(scope, operation.OperationId, lateSuccess, clock.Now, setup.Store));
        var retry = Assert.IsType<PreparedAllowance>(await service.PrepareAsync(scope, first with { AllowanceId = Guid.NewGuid() }));
        var retryOperation = Assert.IsType<ChannelOperation>(await setup.Store.FindOperationAsync(scope, retry.OperationId, default));
        var accepted = await channel.SendAdjustmentAsync(profile, AdjustmentProtocol.Begin(retryOperation));
        Assert.True(await store.ConfirmAsync(scope, retryOperation.OperationId, accepted, clock.Now, setup.Store));
        var voidAllowance = Assert.IsType<ChannelOperation>(await store.PrepareVoidAsync(scope,
            retry.AllowanceId, Guid.NewGuid(), clock.Now, setup.Store));
        var repeatedVoidAllowance = Assert.IsType<ChannelOperation>(await store.PrepareVoidAsync(scope,
            retry.AllowanceId, voidAllowance.OperationId, clock.Now, setup.Store));
        Assert.Equal(voidAllowance.OperationId, repeatedVoidAllowance.OperationId);
        var voidAllowanceReceipt = new ChannelResult(OutcomeKind.Rejected, voidAllowance.Invoice.ChannelOrderNo,
            voidAllowance.OperationKey, Verified: true, Status: "Rejected", Code: FakeInvoiceChannel.RejectionCode);
        Assert.True(await store.RejectAsync(scope, voidAllowance.OperationId, voidAllowance,
            voidAllowanceReceipt, channel, clock.Now));
        var lateVoidAllowanceSuccess = await channel.SendAdjustmentAsync(profile, AdjustmentProtocol.Begin(voidAllowance));
        Assert.False(await store.ConfirmAsync(scope, voidAllowance.OperationId, lateVoidAllowanceSuccess,
            clock.Now, setup.Store));
        Assert.Null(await service.PrepareAsync(scope, first with { AllowanceId = Guid.NewGuid() }));
        var retriedVoid = Assert.IsType<ChannelOperation>(await store.PrepareVoidAsync(scope,
            retry.AllowanceId, Guid.NewGuid(), clock.Now, setup.Store));
        Assert.Null(await store.PrepareVoidAsync(scope, retry.AllowanceId, Guid.NewGuid(), clock.Now, setup.Store));
        var voided = await channel.SendAdjustmentAsync(profile, AdjustmentProtocol.Begin(retriedVoid));
        Assert.True(await store.ConfirmAsync(scope, retriedVoid.OperationId, voided, clock.Now, setup.Store));
        Assert.False(await store.RejectAsync(scope, retriedVoid.OperationId, retriedVoid,
            voidAllowanceReceipt with { ChannelOrderNo = retriedVoid.Invoice.ChannelOrderNo,
                OperationKey = retriedVoid.OperationKey }, channel, clock.Now));
        var reversal = new SqlInvoiceReversalStore(fixture.ConnectionString, setup.Store, clock);
        var voidOperation = Assert.IsType<ChannelOperation>(await reversal.PrepareAsync(scope, original.InvoiceId,
            Guid.NewGuid(), OperationKind.Void, new VoidCutoffPolicy(clock)));
        var voidDispatch = AdjustmentProtocol.Begin(voidOperation);
        var voidRejection = rejection with { ChannelOrderNo = original.ChannelOrderNo,
            OperationKey = voidOperation.OperationKey };
        Assert.True(await reversal.RejectAsync(scope, voidOperation.OperationId, voidDispatch, voidRejection,
            channel, default));
        var lateVoidSuccess = await channel.SendAdjustmentAsync(profile, voidDispatch);
        Assert.False(await reversal.ConfirmAsync(scope, voidOperation.OperationId, lateVoidSuccess));
        var restored = Assert.IsType<InvoiceSnapshot>(await setup.Store.FindAsync(scope, original.InvoiceId, default));
        Assert.Equal(InvoiceState.Issued, restored.State);
        Assert.NotNull(await service.PrepareAsync(scope, first with { AllowanceId = Guid.NewGuid() }));
    }

    /// <summary>未知或可接受遲到權威成功的發票會封鎖本期空白清冊，NeedsFix 也不能被提前宣告未使用。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task BlankTrack_UnknownAllocatedNumber_IsNotReportedAsBlank()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var (seller, trackId, clock) = await SeedSyntheticTrackAsync(fixture);
        clock.Now = new DateTimeOffset(2026, 4, 15, 1, 0, 0, TimeSpan.Zero);
        var store = new SqlInvoiceStore(fixture.ConnectionString);
        var issued = await NewService(seller, store).RequestIssueAsync(NewRequest("unknown-track-number"));
        var invoiceId = Assert.IsType<Guid>(issued.InvoiceId);
        await using (var connection = new SqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            using var command = new SqlCommand("""
                UPDATE einv.Invoice SET State = @unknown, InvoiceNumber = 'ZZ00000100'
                    WHERE SellerId = @seller AND InvoiceId = @invoice;
                UPDATE einv.TrackRange SET NextNo = 101 WHERE SellerId = @seller AND TrackRangeId = @range;
                INSERT einv.SkippedNumber(SellerId,TrackRangeId,Number,InvoiceId,RecordedAtUtc)
                    VALUES(@seller,@range,100,@invoice,@now);
                """, connection);
            command.Parameters.Add("@unknown", SqlDbType.TinyInt).Value = (byte)InvoiceState.Unknown;
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
            command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = invoiceId;
            command.Parameters.Add("@range", SqlDbType.UniqueIdentifier).Value = trackId;
            command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = clock.Now;
            await command.ExecuteNonQueryAsync();
        }

        var reader = new SqlBlankTrackReader(fixture.ConnectionString, clock);
        await Assert.ThrowsAsync<SqlException>(() => reader.FindAsync(seller.Scope, "11502"));
        await using (var connection = new SqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            using var command = new SqlCommand("UPDATE einv.Invoice SET State = @rejected WHERE SellerId = @seller AND InvoiceId = @invoice;", connection);
            command.Parameters.Add("@rejected", SqlDbType.TinyInt).Value = (byte)InvoiceState.NeedsFix;
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
            command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = invoiceId;
            await command.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsAsync<SqlException>(() => reader.FindAsync(seller.Scope, "11502"));
    }

    /// <summary>五十筆同區間原子配號逐筆不同，持久跳號及下一號證明無回收。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task TrackRange_Concurrent50_NoDuplicateNumbers()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var (seller, trackId, clock) = await SeedSyntheticTrackAsync(fixture);
        var store = new SqlTrackRangeStore(fixture.ConnectionString, clock);
        var allocations = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(_ => store.TakeNextAsync(seller.Scope, trackId, clock.Now)));
        Assert.Equal(Enumerable.Range(100, 50), allocations.OfType<TrackNumber>().Select(value => value.Number).Order());
        Assert.Null(await store.TakeNextAsync(seller.Scope, trackId, clock.Now));
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        using var command = new SqlCommand("SELECT COUNT(*) FROM einv.SkippedNumber WHERE SellerId = @seller AND TrackRangeId = @range;", connection);
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
        command.Parameters.Add("@range", SqlDbType.UniqueIdentifier).Value = trackId;
        Assert.Equal(50, Assert.IsType<int>(await command.ExecuteScalarAsync()));
    }

    /// <summary>發票時間換算後跨期或原賣方不符時不得取號，原本第一號還在。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task TrackRange_WrongPeriod_Rejected()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var (seller, trackId, clock) = await SeedSyntheticTrackAsync(fixture);
        var store = new SqlTrackRangeStore(fixture.ConnectionString, clock);
        var reader = new SqlBlankTrackReader(fixture.ConnectionString, clock);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.FindAsync(seller.Scope, "11502"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.FindAsync(seller.Scope, "11504"));
        Assert.Null(await store.TakeNextAsync(seller.Scope, trackId, clock.Now.AddMonths(2)));
        Assert.Null(await store.TakeNextAsync(seller.Scope with { Product = "GS " }, trackId, clock.Now));
        var first = Assert.IsType<TrackNumber>(await store.TakeNextAsync(seller.Scope, trackId, clock.Now));
        Assert.Equal(100, first.Number);
    }

    /// <summary>純規則共同借用一張由 test code 構成的已開立發票；不向平台或 SQL 讀取。</summary>
    private static (InvoiceSnapshot Invoice, OutboxTestClock Clock) RefundFixture()
    {
        var issued = new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.FromHours(8));
        var invoice = new InvoiceSnapshot(Guid.NewGuid(), NewSeller().Scope, "test", InvoiceState.Issued,
            NewRequest("synthetic-refund"), issued, "ZZ00000100", IssuedAtUtc: issued);
        return (invoice, new OutboxTestClock { Now = issued.AddDays(1) });
    }

    /// <summary>在當次合成測試庫提供固定五十號可用的 Test 範圍；不用正式字軌，命令返回前釋放。</summary>
    private static async Task<(SellerProfile Seller, Guid RangeId, OutboxTestClock Clock)> SeedSyntheticTrackAsync(LocalDbFixture fixture)
    {
        var seller = PlatformOutboxSeller();
        await InitializeAsync(fixture, seller);
        var range = Guid.NewGuid();
        var clock = new OutboxTestClock { Now = new DateTimeOffset(2026, 1, 15, 1, 0, 0, TimeSpan.Zero) };
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        using var command = new SqlCommand("""
            INSERT einv.TrackRange(TrackRangeId,SellerId,YearMonth,TrackPrefix,BeginNo,EndNo,NextNo,Environment)
            VALUES(@range,@seller,'11502','ZZ',100,149,100,0);
            """, connection);
        command.Parameters.Add("@range", SqlDbType.UniqueIdentifier).Value = range;
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
        await command.ExecuteNonQueryAsync();
        return (seller, range, clock);
    }
}
