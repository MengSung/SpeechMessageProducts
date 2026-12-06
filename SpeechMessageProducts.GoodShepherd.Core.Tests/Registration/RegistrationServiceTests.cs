/*
檔案整體說明
目的與定位：驗證 G1-7 姓名電話註冊的送審契約，使用每案獨立的合成儲存。
主要功能與流程：驗證精確命中及零命中皆送審，並以異範圍回執、截斷資料與取消測試拒絕路徑。
使用邊界與維護：測試持有其自身輸入及儲存替身，等待所有呼叫完成。沒有外部連線或資源待排空。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Registration;

/// <summary>鎖定註冊候選只會進入待審流程，以及儲存回執須符合原作業。</summary>
public sealed class RegistrationServiceTests
{
    private const string UserId = "U0123456789abcdef0123456789abcdef";

    /// <summary>命中時將同教會候選交給待審儲存；沒有命中也建立待審案件。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Register_NamePhoneMatch_NeverAutoBinds(bool matched)
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var contact = Guid.NewGuid();
        var store = new Store(new RegistrationCandidateBatch(
        [
            new(scope.ChurchId, contact, "王小明", matched ? "0912345678" : "0987654321"),
            new(Guid.NewGuid(), Guid.NewGuid(), "王小明", "0912345678")
        ], false));
        var request = new RegistrationRequest(scope, UserId, Guid.NewGuid(), " 王小明 ", "0912-345-678");
        var service = new RegistrationService(store);

        var reviewId = await service.SubmitAsync(request, default);

        Assert.Equal(store.ReviewId, reviewId);
        Assert.Equal(scope, store.LookupScope);
        var saved = Assert.IsType<PendingRegistration>(store.Submission);
        Assert.Equal(scope, saved.Scope);
        Assert.Equal(request.OperationId, saved.OperationId);
        Assert.Equal("王小明", saved.Name);
        Assert.Equal("0912345678", saved.Phone);
        Assert.Equal(matched ? new[] { contact } : Array.Empty<Guid>(), saved.CandidateContactIds);
    }

    /// <summary>來源截斷時整批拒絕且不送審。儲存若回傳其他作業，也不回傳成功識別。</summary>
    [Fact]
    public async Task IncompleteCandidateBatchOrDifferentReceipt_Rejects()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var request = new RegistrationRequest(scope, UserId, Guid.NewGuid(), "王小明", "0912345678");
        var partial = new Store(new RegistrationCandidateBatch([], true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RegistrationService(partial).SubmitAsync(request, default));
        Assert.Null(partial.Submission);
        var wrong = new Store(new RegistrationCandidateBatch([], false), wrongOperation: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RegistrationService(wrong).SubmitAsync(request, default));
    }

    /// <summary>沒有有效教會及已取消的作業一律在讀取候選之前退出。</summary>
    [Fact]
    public async Task InvalidScopeAndCancellation_DoNotReachStore()
    {
        var store = new Store(new RegistrationCandidateBatch([], false));
        var service = new RegistrationService(store);
        var request = new RegistrationRequest(default, UserId, Guid.NewGuid(), "王小明", "0912345678");
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(request, default));
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SubmitAsync(request, source.Token));
        Assert.Null(store.LookupScope);
        Assert.Null(store.Submission);
    }

    /// <summary>每案唯一擁有的儲存替身，捕捉已送審資料並傳回原案或故意錯配的回執。</summary>
    private sealed class Store(RegistrationCandidateBatch batch, bool wrongOperation = false) : IRegistrationReviewStore
    {
        /// <summary>合成儲存配置的正式審核識別。</summary>
        public Guid ReviewId { get; } = Guid.NewGuid();
        /// <summary>查詢採用的權威範圍。</summary>
        public InviteScope? LookupScope { get; private set; }
        /// <summary>此個案收到的待審命令。</summary>
        public PendingRegistration? Submission { get; private set; }

        /// <summary>回傳此案預設的完整或截斷候選。</summary>
        public Task<RegistrationCandidateBatch> ReadCandidatesAsync(InviteScope scope, string name, string phone,
            CancellationToken cancellationToken)
        {
            LookupScope = scope;
            return Task.FromResult(batch);
        }

        /// <summary>擷取送審命令，依情境回傳範圍相同但作業錯配的結果。</summary>
        public Task<RegistrationReviewReceipt> SavePendingAsync(PendingRegistration review, CancellationToken cancellationToken)
        {
            Submission = review;
            return Task.FromResult(new RegistrationReviewReceipt(review.Scope,
                wrongOperation ? Guid.NewGuid() : review.OperationId, ReviewId));
        }
    }
}
