/*
 * 檔案整體說明
 * 目的與定位：保護 CX-002 試用綁卡及原單提交的持久順序，避免重複送銀行。
 * 主要流程：以本案例獨有的原意圖儲存及嚴格 F10 替身注入錯綁卡、回覆遺失與兩個並行操作。
 * 使用邊界與維護：只用合成識別及銀行證據，不連 D365 或永豐。替身不保存憑證，測試完整等待所有工作。
 * 失敗與驗證：重播須沿原識別，只有同一保留的勝者可建單。錯誤證據在寫入前拒絕，無付款成功或啟用副作用。
 */
using Moq;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>從合成 F10 邊界驗證試用各階段，所有識別、時限與替身只活在個別案例。</summary>
public sealed class ActivationTrialSubmissionTests
{
    private static readonly Uri ReturnUri = new("https://gs2-test.speechmessage.com.tw/api/QPayCard/QPayReturnUrl");
    private static readonly Uri CheckoutOrigin = new("https://sandbox.sinopac.com/");
    private readonly Mock<IPaymentGateway> bank = new(MockBehavior.Strict);

    /// <summary>綁卡建頁逾時後，重啟也不能重送建頁。原意圖已持久保存綁卡保留與未知狀態。</summary>
    [Fact]
    public async Task Start_LostBindingResponse_NeverRecreates()
    {
        var store = new TrialStore(TrialSubmissionStage.NotSubmitted);
        bank.Setup(g => g.CreateCardBindAsync(It.Is<CardBindRequest>(r => r.ProfileName == "test-profile" &&
            r.BindNo.Length == 32 && new Uri(r.ReturnUrl).AbsolutePath == ReturnUri.AbsolutePath &&
            new Uri(r.ReturnUrl).Query.Contains(store.Current.OrderNumber, StringComparison.Ordinal)),
            CancellationToken.None)).ThrowsAsync(new TimeoutException());

        Assert.Null(await Service(store).StartAsync(store.Current.TenantId, 1m, CancellationToken.None));
        Assert.Equal(TrialSubmissionStage.BindingReserved, store.Current.TrialStage);
        Assert.Equal(ActivationPaymentStatus.Unknown, store.Current.Status);
        Assert.Null(await Service(store).StartAsync(store.Current.TenantId, 1m, CancellationToken.None));
        Assert.Single(bank.Invocations);
    }

    /// <summary>合成錯誤的 BindNo 不得推進階段。正確綁卡的並行回跳只允許一次原單建立。</summary>
    [Fact]
    public async Task Return_WrongBindingRejected_ConcurrentVerifiedBindingSubmitsOnce()
    {
        var store = new TrialStore(TrialSubmissionStage.BindingReserved);
        string bindNo = store.Current.Id.ToString("N");
        bank.Setup(g => g.QueryCardBindAsync(It.Is<CardBindQueryRequest>(r => r.ExpectedBindNo == bindNo &&
            r.PayToken == "synthetic-pay" && r.ProfileName == "test-profile"), CancellationToken.None))
            .ReturnsAsync(new CardBindQueryResult { Status = PaymentStatus.Succeeded, BindNo = "different-binding",
                ProtectedBindToken = "synthetic-protected" });
        Assert.False(await Service(store).ConfirmBindingAsync(store.Current.OrderNumber, "synthetic-pay", CancellationToken.None));
        Assert.Equal(TrialSubmissionStage.BindingReserved, store.Current.TrialStage);

        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;
        bank.Setup(g => g.QueryCardBindAsync(It.Is<CardBindQueryRequest>(r => r.ExpectedBindNo == bindNo &&
            r.PayToken == "synthetic-pay" && r.ProfileName == "test-profile"), CancellationToken.None))
            .Returns(async (CardBindQueryRequest _, CancellationToken ct) =>
            {
                if (Interlocked.Increment(ref arrivals) == 2) bothEntered.TrySetResult();
                await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return new CardBindQueryResult { Status = PaymentStatus.Succeeded, BindNo = bindNo,
                    ProtectedBindToken = "synthetic-protected" };
            });
        bank.Setup(g => g.CreatePaymentAsync(It.Is<PaymentCreateRequest>(r => r.ProductOrderId == store.Current.OrderNumber &&
            r.ProfileName == "test-profile" && r.Total.Amount == 1m && r.Total.Currency == "TWD" &&
            r.Metadata["AutoBilling"] == "N" && r.Metadata["ExpBillingDays"] == "30" &&
            r.Metadata["BindNo"] == bindNo && r.Metadata["ProtectedBindToken"] == "synthetic-protected"),
            CancellationToken.None)).ThrowsAsync(new TimeoutException());

        var results = await Task.WhenAll(
            Service(store).ConfirmBindingAsync(store.Current.OrderNumber, "synthetic-pay", CancellationToken.None),
            Service(store).ConfirmBindingAsync(store.Current.OrderNumber, "synthetic-pay", CancellationToken.None));

        Assert.All(results, value => Assert.True(value));
        Assert.Equal(TrialSubmissionStage.OrderReserved, store.Current.TrialStage);
        Assert.Equal(ActivationPaymentStatus.Unknown, store.Current.Status);
        bank.Verify(g => g.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), CancellationToken.None), Times.Once);
    }

    /// <summary>歷史空值無權威綁卡提交，零銀行與階段更新。</summary>
    [Fact]
    public async Task Return_OldIntentWithNoStageDoesNotQuery()
    {
        var store = new TrialStore(null);
        Assert.False(await Service(store).ConfirmBindingAsync(store.Current.OrderNumber, "synthetic-pay", CancellationToken.None));
        Assert.Null(store.Current.TrialStage);
        bank.VerifyNoOtherCalls();
    }

    /// <summary>每次重組服務都借同一案例的儲存，模擬 Host 重啟後的持久階段。</summary>
    private ActivationTrialSubmission Service(TrialStore store) =>
        new(store, bank.Object, "test-profile", ReturnUri, CheckoutOrigin, 30);

    /// <summary>案例內模擬單一持久列及版本 CAS；短鎖外才允許執行服務後續工作，沒有 I/O 或背景資源。</summary>
    private sealed class TrialStore : IActivationTrialStageStore
    {
        private readonly object sync = new();
        private ActivationIntent current;

        /// <summary>建構固定原意圖。空階段代表無法證明銀行操作的歷史資料。</summary>
        internal TrialStore(TrialSubmissionStage? stage)
        {
            var id = Guid.NewGuid();
            current = new(id, Guid.NewGuid(), id.ToString("N"), 1m, "TWD",
                stage == TrialSubmissionStage.NotSubmitted ? ActivationPaymentStatus.Pending : ActivationPaymentStatus.Unknown,
                "1", ActivationPaymentMethod.TrialCardBinding) { TrialStage = stage };
        }

        /// <summary>取得不可變的最新快照，不披露任何銀行憑證。</summary>
        internal ActivationIntent Current { get { lock (sync) return current; } }

        /// <summary>讀同教會原意圖，測試用嚴格斷言避免意外更換金額或付款方式。</summary>
        public Task<ActivationIntent> GetOrCreateAsync(Guid tenantId, decimal amount, string currency,
            ActivationPaymentMethod method, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = Current;
            Assert.Equal((snapshot.TenantId, snapshot.Amount, snapshot.Currency, snapshot.Method), (tenantId, amount, currency, method));
            return Task.FromResult(snapshot);
        }

        /// <summary>只讀同一原單；不會以回跳建立付款意圖。</summary>
        public Task<ActivationIntent?> FindByOrderAsync(string order, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = Current;
            return Task.FromResult<ActivationIntent?>(order == snapshot.OrderNumber ? snapshot : null);
        }

        /// <summary>只由持有目前快照者改一次。成功時交付較新快照，沒有任何金流狀態被當成已扣款。</summary>
        public Task<ActivationIntent?> TryAdvanceTrialStageAsync(ActivationIntent expected, TrialSubmissionStage stage, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (sync)
            {
                if (current != expected) return Task.FromResult<ActivationIntent?>(null);
                current = expected with { Version = Guid.NewGuid().ToString("N"), TrialStage = stage,
                    Status = ActivationPaymentStatus.Unknown };
                return Task.FromResult<ActivationIntent?>(current);
            }
        }

        /// <summary>本測試模擬逾時而無已驗供應商回覆，不應保存任何銀行診斷。</summary>
        public Task<ActivationIntent?> TryRecordAsync(ActivationIntent expected, ActivationPaymentStatus status,
            ActivationPaymentEvidence? evidence, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected trial diagnostic write.");
    }
}
