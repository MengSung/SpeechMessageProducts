/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 GoodShepherd.Core 奉獻訂單、付款入帳與核銷收據的產品契約，供
 * net48 與 net10.0 測試宿主共同執行。使用獨立記憶體權威代替資料庫及供應商，
 * 不依賴任何正式款項、真實會友或外部連線。
 * 主要流程：以合成教會與會友建立原單；注入併發、缺幣別、錯誤金額、外教會及角色撤銷，
 * 檢查唯一收費列、固定的無重付狀態、核銷稽核及以臺北時間切分的年度收據。
 * 使用邊界與維護：每個案例擁有自己的 fake、列集合、權限與完成信號。並行測試
 * 在兩次 CAS 都抵達後放行並等待兩支工作完成；案例結束釋放所有合成快照，無常駐服務。
 * 失敗與驗證：資料損毀與權限錯誤須拒絕發布，呼叫端不得用回傳資料改寫權威資料；
 * 驗證範圍限核心與交易契約的替身，不代表 D365 或付款平台讀回。
 */
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.OfferingPayments;

/// <summary>保護奉獻的原單唯一性、權限、帳務資料一致性與發布邊界。</summary>
public sealed class OfferingServicesTests
{
    private static readonly OfferingActor Donor = new(Guid.Parse("10000000-1111-2222-3333-444444444444"),
        Guid.Parse("20000000-1111-2222-3333-444444444444"));
    private static readonly Guid Category = Guid.Parse("30000000-1111-2222-3333-444444444444");
    private static readonly DateTimeOffset Clock = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
    private const string Merchant = "sandbox-offering-test";

    /// <summary>把兩個已驗證回呼停在 CAS 前，斷言只新增一筆收費列，且二者均讀回已付款。</summary>
    [Fact]
    public async Task Offering_CallbackReplay_NoDoubleEntry()
    {
        var store = new OfferingAuthorityFake();
        var service = new OfferingService(store);
        var draft = await service.PrepareCardAsync(Donor, Category, 100m, null, Merchant, default);
        var start = Assert.IsType<OfferingCardStart>(await service.BeginCardAsync(Donor, draft.DraftId, default));
        Assert.True(start.MayCreate);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        store.BeforeConfirm = () =>
        {
            if (Interlocked.Increment(ref arrived) == 2)
                ready.TrySetResult(true);
            return release.Task;
        };

        var proof = new OfferingPaidEvidence(Donor.ChurchId, Merchant, draft.OrderNumber, 100m, "TWD", Clock, true);
        var first = service.ConfirmCardAsync(proof, default);
        var second = service.ConfirmCardAsync(proof, default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var registration = timeout.Token.Register(() => ready.TrySetCanceled());
            await ready.Task;
        }
        finally
        {
            release.TrySetResult(true);
            await Task.WhenAll(first, second);
        }

        Assert.Equal(OfferingConfirmation.Paid, await first);
        Assert.Equal(OfferingConfirmation.Paid, await second);
        Assert.Equal(1, store.PaidFees);
        Assert.Equal(OfferingCardState.Paid, (await service.ReadCardAsync(Donor, draft.DraftId, default))?.State);
    }

    /// <summary>未確認回呼與缺實際 TWD 欄位、錯幣別、金額或教會均回未知，收費列保持零筆。</summary>
    [Theory]
    [InlineData(null, 100, true, false)]
    [InlineData("USD", 100, true, false)]
    [InlineData("TWD", 99, true, false)]
    [InlineData("TWD", 100, false, false)]
    [InlineData("TWD", 100, true, true)]
    public async Task Offering_IncompletePaymentEvidence_DoesNotPost(string? currency, int amount,
        bool verified, bool otherChurch)
    {
        var store = new OfferingAuthorityFake();
        var service = new OfferingService(store);
        var draft = await service.PrepareCardAsync(Donor, Category, 100m, null, Merchant, default);
        await service.BeginCardAsync(Donor, draft.DraftId, default);

        var evidence = new OfferingPaidEvidence(otherChurch ? Guid.NewGuid() : Donor.ChurchId,
            Merchant, draft.OrderNumber, amount, currency, Clock, verified);
        Assert.Equal(OfferingConfirmation.Unknown, await service.ConfirmCardAsync(evidence, default));
        Assert.Equal(OfferingCardState.Unknown, (await service.ReadCardAsync(Donor, draft.DraftId, default))?.State);
        Assert.Equal(0, store.PaidFees);
    }

    /// <summary>模擬建立請求回覆遺失；原單以相同鍵讀回，未知狀態不得再次取得建立付款權。</summary>
    [Fact]
    public async Task Offering_UnknownResult_NoRetryPrompt()
    {
        var store = new OfferingAuthorityFake();
        var service = new OfferingService(store);
        var draft = await service.PrepareCardAsync(Donor, Category, 100m, "合成奉獻", Merchant, default);
        var first = Assert.IsType<OfferingCardStart>(await service.BeginCardAsync(Donor, draft.DraftId, default));
        var replay = await service.PrepareCardAsync(Donor, Category, 100m, "合成奉獻", Merchant, default);
        var state = Assert.IsType<OfferingCardStart>(await service.BeginCardAsync(Donor, replay.DraftId, default));

        Assert.True(first.MayCreate);
        Assert.Equal(draft.DraftId, replay.DraftId);
        Assert.Equal(draft.OrderNumber, state.Order.OrderNumber);
        Assert.Equal(OfferingCardState.Unknown, state.Order.State);
        Assert.False(state.MayCreate);
        Assert.Equal(1, store.CardCount);
        await Assert.ThrowsAsync<OfferingIntentConflictException>(() =>
            service.PrepareCardAsync(Donor, Category, 200m, "合成奉獻", Merchant, default));
        await Assert.ThrowsAsync<OfferingIntentConflictException>(() =>
            service.PrepareCardAsync(Donor, Category, 100m, null, Merchant, default, draft.DraftId));
        Assert.Equal(1, store.CardCount);
    }

    /// <summary>注入兩位會友及外教會，驗證原單不可讀或送出，且前筆已支付才可明示下一次奉獻。</summary>
    [Fact]
    public async Task Offering_OriginalOrder_IsolatedByDonorAndChurch()
    {
        var store = new OfferingAuthorityFake();
        var service = new OfferingService(store);
        var draft = await service.PrepareCardAsync(Donor, Category, 100m, null, Merchant, default);
        var otherDonor = new OfferingActor(Donor.ChurchId, Guid.NewGuid());
        var otherChurch = new OfferingActor(Guid.NewGuid(), Donor.ContactId);

        await Task.WhenAll(new[] { otherDonor, otherChurch }.Select(async actor =>
        {
            Assert.Null(await service.ReadCardAsync(actor, draft.DraftId, default));
            Assert.Null(await service.BeginCardAsync(actor, draft.DraftId, default));
            await Assert.ThrowsAsync<OfferingIntentConflictException>(() =>
                service.PrepareCardAsync(actor, Category, 100m, null, Merchant, default, draft.DraftId));
        }));

        await service.BeginCardAsync(Donor, draft.DraftId, default);
        var proof = new OfferingPaidEvidence(Donor.ChurchId, Merchant, draft.OrderNumber, 100m, "TWD", Clock, true);
        Assert.Equal(OfferingConfirmation.Paid, await service.ConfirmCardAsync(proof, default));
        var second = await service.PrepareCardAsync(Donor, Category, 75m, null, Merchant, default, draft.DraftId);
        Assert.NotEqual(draft.OrderNumber, second.OrderNumber);
        Assert.Equal(draft.DraftId, (await service.PrepareCardAsync(Donor, Category, 100m, null, Merchant, default)).DraftId);
        Assert.Equal(2, store.CardCount);
    }

    /// <summary>以統計角色及已撤權的財務操作者嘗試核銷；CAS 不得留下帳務異動或稽核。</summary>
    [Fact]
    public async Task Offering_NonFinance_CannotReconcile()
    {
        var store = new OfferingAuthorityFake { Access = OfferingAccess.Statistics };
        var service = new ReconciliationService(store);
        var feeId = Guid.NewGuid();
        store.Fees.Add(feeId, new OfferingFeeForReconciliation(feeId, Donor.ChurchId, false, "1"));

        Assert.Equal(OfferingReconciliation.Forbidden, await service.ReconcileAsync(Donor, feeId, Clock, default));
        Assert.Equal(0, store.ReconciliationReads);
        store.Access = OfferingAccess.Finance;
        store.BeforeReconcile = () => store.Access = OfferingAccess.None;
        Assert.Equal(OfferingReconciliation.Forbidden, await service.ReconcileAsync(Donor, feeId, Clock, default));
        Assert.Equal(0, store.AuditCount);
    }

    /// <summary>同一現金事件代登兩次、核銷兩次，斷言唯一正式收費 ID 與一筆操作者軌跡。</summary>
    [Fact]
    public async Task Offering_CashDelegationAndReconciliationAreIdempotent()
    {
        var store = new OfferingAuthorityFake { Access = OfferingAccess.Finance };
        var offerings = new OfferingService(store);
        var service = new ReconciliationService(store);
        var operation = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var first = await offerings.RecordCashAsync(Donor, operation, contact, Category, 100m, null, OfferingMethod.Cash, default);
        var distinct = await offerings.RecordCashAsync(Donor, Guid.NewGuid(), contact, Category, 100m, null, OfferingMethod.Cash, default);
        var replay = await offerings.RecordCashAsync(Donor, operation, contact, Category, 100m, null, OfferingMethod.Cash, default);
        Assert.NotNull(first);
        Assert.NotEqual(first, distinct);
        Assert.Equal(first, replay);
        Assert.NotEqual(operation, first.Value);
        Assert.Equal(contact, store.CashEntries[(Donor.ChurchId, operation)].Entry.DonorContactId);
        Assert.Equal(2, store.CashEntries.Count);

        Assert.Equal(OfferingReconciliation.Reconciled, await service.ReconcileAsync(Donor, first.Value, Clock, default));
        Assert.Equal(OfferingReconciliation.AlreadyReconciled, await service.ReconcileAsync(Donor, first.Value, Clock, default));
        Assert.Equal(1, store.AuditCount);
        Assert.Equal(Donor.ContactId, store.AuditActor);
        Assert.Equal(Clock, store.AuditAt);
        Assert.False(store.Fees[distinct!.Value].IsReconciled);
    }

    /// <summary>以臺北年初年末邊界及不同會友的收費金額驗證總計；翌年零時與跨教會列不得混入。</summary>
    [Fact]
    public async Task Offering_ReportEqualsFees()
    {
        var store = new OfferingAuthorityFake { Access = OfferingAccess.Finance };
        var service = new AnnualReceiptService(store);
        var januaryTaipei = new DateTimeOffset(2025, 12, 31, 16, 0, 0, TimeSpan.Zero);
        var nextJanuaryTaipei = new DateTimeOffset(2026, 12, 31, 16, 0, 0, TimeSpan.Zero);
        var otherContact = Guid.NewGuid();
        store.Rows.Add(new OfferingReceiptRow(Guid.NewGuid(), Donor.ChurchId, Donor.ContactId, Category, 20m, januaryTaipei));
        store.Rows.Add(new OfferingReceiptRow(Guid.NewGuid(), Donor.ChurchId, otherContact, Category, 30m, nextJanuaryTaipei.AddTicks(-1)));
        store.Rows.Add(new OfferingReceiptRow(Guid.NewGuid(), Donor.ChurchId, otherContact, Category, 1m, nextJanuaryTaipei));
        store.Rows.Add(new OfferingReceiptRow(Guid.NewGuid(), Guid.NewGuid(), Donor.ContactId, Category, 9m, januaryTaipei));

        var report = Assert.IsType<OfferingAnnualReceipt>(await service.ReadAsync(Donor, 2026, default));
        Assert.Equal(50m, report.Total);
        Assert.Equal(2, report.Count);
        Assert.Equal(new[] { Donor.ContactId, otherContact }.OrderBy(id => id),
            report.Details.Select(row => row.ContactId).OrderBy(id => id));
    }

    /// <summary>統計角色與查詢途中被降權者不取得任何會友列；完全撤權後拒絕回傳。</summary>
    [Fact]
    public async Task Offering_DetailOnlyForFinance()
    {
        var store = new OfferingAuthorityFake { Access = OfferingAccess.Statistics };
        store.Rows.Add(new OfferingReceiptRow(Guid.NewGuid(), Donor.ChurchId, Donor.ContactId, Category, 20m, Clock));
        var service = new AnnualReceiptService(store);

        var statistics = Assert.IsType<OfferingAnnualReceipt>(await service.ReadAsync(Donor, 2026, default));
        Assert.Empty(statistics.Details);
        Assert.Equal(20m, statistics.Total);
        store.Access = OfferingAccess.Finance;
        store.AfterRows = () => store.Access = OfferingAccess.Statistics;
        Assert.Empty(Assert.IsType<OfferingAnnualReceipt>(await service.ReadAsync(Donor, 2026, default)).Details);
        store.Access = OfferingAccess.None;
        Assert.Null(await service.ReadAsync(Donor, 2026, default));
    }

    /// <summary>不接受超出永豐分單位可表示範圍的金額，避免原單無法查詢而永久停在未知。</summary>
    [Fact]
    public async Task Offering_OutOfRangeCardAmount_DoesNotReserveAnOrder()
    {
        var store = new OfferingAuthorityFake();
        var service = new OfferingService(store);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.PrepareCardAsync(Donor, Category, 21_474_836.48m, null, Merchant, default));
        Assert.Equal(0, store.CardCount);
    }

    /// <summary>在 CAS 前注入權威故障，斷言未發布部分交易，重播明確已付證據只入帳一次。</summary>
    [Fact]
    public async Task Offering_PersistFailure_LeavesOriginalUntilSameEvidenceReplayed()
    {
        var store = new OfferingAuthorityFake();
        var service = new OfferingService(store);
        var draft = await service.PrepareCardAsync(Donor, Category, 100m, null, Merchant, default);
        await service.BeginCardAsync(Donor, draft.DraftId, default);
        var error = new TimeoutException("Synthetic pre-transaction timeout.");
        store.BeforeConfirm = () => Task.FromException(error);
        var proof = new OfferingPaidEvidence(Donor.ChurchId, Merchant, draft.OrderNumber, 100m, "TWD", Clock, true);

        Assert.Same(error, await Assert.ThrowsAsync<TimeoutException>(() => service.ConfirmCardAsync(proof, default)));
        Assert.Equal(0, store.PaidFees);
        Assert.Equal(OfferingCardState.Unknown, (await service.ReadCardAsync(Donor, draft.DraftId, default))?.State);

        store.BeforeConfirm = null;
        Assert.Equal(OfferingConfirmation.Paid, await service.ConfirmCardAsync(proof, default));
        Assert.Equal(1, store.PaidFees);
    }

    /// <summary>
    /// M3 步驟 8 同輪保護卡付、現金代登與報表。注入無法驗簽的原回呼後讀同單；
    /// 待合成已驗回覆及重播後，只能核銷兩張原費用，報表為已核銷的總額且乙教會為空。
    /// </summary>
    [Fact]
    public async Task Offering_M3CardCashAndReplay_MatchReconciledOriginalFees()
    {
        var store = new OfferingAuthorityFake { Access = OfferingAccess.Finance };
        var offerings = new OfferingService(store);
        var reconciliation = new ReconciliationService(store);
        var reports = new AnnualReceiptService(store);
        var draft = await offerings.PrepareCardAsync(Donor, Category, 100m, null, Merchant, default);
        var first = Assert.IsType<OfferingCardStart>(await offerings.BeginCardAsync(Donor, draft.DraftId, default));
        Assert.True(first.MayCreate);
        var proof = new OfferingPaidEvidence(Donor.ChurchId, Merchant, draft.OrderNumber, 100m, "TWD", Clock, true);
        Assert.Equal(OfferingConfirmation.Unknown,
            await offerings.ConfirmCardAsync(proof with { IsVerifiedPaid = false }, default));
        Assert.Empty(store.Fees);
        var unknown = Assert.IsType<OfferingCardStart>(await offerings.BeginCardAsync(Donor, draft.DraftId, default));
        Assert.False(unknown.MayCreate);
        Assert.Equal(draft.OrderNumber, unknown.Order.OrderNumber);

        var cardOutcomes = await Task.WhenAll(offerings.ConfirmCardAsync(proof, default), offerings.ConfirmCardAsync(proof, default));
        Assert.All(cardOutcomes, outcome => Assert.Equal(OfferingConfirmation.Paid, outcome));
        var cardId = Assert.Single(store.Fees).Key;
        Assert.Equal(1, store.PaidFees);
        var cashOperation = Guid.NewGuid();
        var cashId = await offerings.RecordCashAsync(Donor, cashOperation, Donor.ContactId, Category, 35m, null,
            OfferingMethod.Cash, default);
        Assert.NotNull(cashId);
        Assert.Equal(cashId, await offerings.RecordCashAsync(Donor, cashOperation, Donor.ContactId, Category, 35m, null,
            OfferingMethod.Cash, default));
        Assert.Equal(2, store.Fees.Count);
        Assert.Equal(0, (await reports.ReadAsync(Donor, 2026, default))?.Count);

        foreach (var feeId in new[] { cardId, cashId.Value })
        {
            Assert.Equal(OfferingReconciliation.Reconciled, await reconciliation.ReconcileAsync(Donor, feeId, Clock, default));
            Assert.Equal(OfferingReconciliation.AlreadyReconciled, await reconciliation.ReconcileAsync(Donor, feeId, Clock, default));
        }

        var receipt = Assert.IsType<OfferingAnnualReceipt>(await reports.ReadAsync(Donor, 2026, default));
        Assert.Equal(135m, receipt.Total);
        Assert.Equal(2, store.AuditCount);
        Assert.Equal(2, receipt.Count);
        Assert.Equal(new[] { cardId, cashId.Value }.OrderBy(id => id), receipt.Details.Select(row => row.FeeId).OrderBy(id => id));
        var other = new OfferingActor(Guid.NewGuid(), Donor.ContactId);
        var otherReceipt = Assert.IsType<OfferingAnnualReceipt>(await reports.ReadAsync(other, 2026, default));
        Assert.Empty(otherReceipt.Details);
        Assert.Equal(0m, otherReceipt.Total);
    }

    /// <summary>向兩筆除了正式主鍵都相同的資料請求個人收據，保留合法雙列並拒絕統計角色推知個人金額。</summary>
    [Fact]
    public async Task Offering_ContactReceipt_PreservesDistinctFeesAndRequiresFinance()
    {
        var store = new OfferingAuthorityFake { Access = OfferingAccess.Finance };
        var service = new AnnualReceiptService(store);
        var first = new OfferingReceiptRow(Guid.NewGuid(), Donor.ChurchId, Donor.ContactId, Category, 20m, Clock);
        var second = first with { FeeId = Guid.NewGuid() };
        store.Rows.AddRange(new[] { first, second, first with { FeeId = Guid.NewGuid(), ContactId = Guid.NewGuid() } });

        var receipt = Assert.IsType<OfferingAnnualReceipt>(await service.ReadAsync(Donor, 2026, default, Donor.ContactId));
        Assert.Equal(40m, receipt.Total);
        Assert.Equal(new[] { first.FeeId, second.FeeId }, receipt.Details.Select(row => row.FeeId));
        store.AfterRows = () => store.Access = OfferingAccess.Statistics;
        Assert.Null(await service.ReadAsync(Donor, 2026, default, Donor.ContactId));
        Assert.Null(await service.ReadAsync(Donor, 2026, default, Donor.ContactId));
    }


    /// <summary>注入重複資料庫主鍵後讀取失敗，移除衝突再讀可發布唯一不可變快照。</summary>
    [Fact]
    public async Task Offering_DuplicateFeeId_RejectsPublicationAndCanReadAgain()
    {
        var store = new OfferingAuthorityFake { Access = OfferingAccess.Finance };
        var row = new OfferingReceiptRow(Guid.NewGuid(), Donor.ChurchId, Donor.ContactId, Category, 20m, Clock);
        store.Rows.Add(row);
        store.Rows.Add(row);
        var service = new AnnualReceiptService(store);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadAsync(Donor, 2026, default));
        store.Rows.RemoveAt(1);
        var recovered = Assert.IsType<OfferingAnnualReceipt>(await service.ReadAsync(Donor, 2026, default));
        store.Rows.Clear();
        Assert.Single(recovered.Details);
        Assert.Equal(20m, recovered.Total);
    }
}
