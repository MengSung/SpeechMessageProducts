/*
 * 檔案整體說明
 * 目的與定位：驗證 CX-003 營運手動續配只能對原教會已付款意圖使用 F3 的權威結果。
 * 主要流程：以案例獨有的 F8、付款意圖及 F3 替身，驗證營運撤權、付款不符、池滿、並行續配與不可信讀回。
 * 使用邊界與維護：使用合成主鍵與嚴格替身，不連 D365、LINE、銀行或 SQL，不保留使用者、銀行憑證與可變狀態。
 * 失敗與驗證：注入未授權、跨教會或未付款結果，斷言零 F3 寫入。原操作必須為配發，重送給 F3 同一意圖。
 * 測試擁有各替身，所有非同步操作由案例完整等候，沒有背景工作、租約或連線需清理。
 */
using System.Collections.Concurrent;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>以合成權威驗證續配入口拒絕、保留原鍵及讀回邊界。</summary>
public sealed class ActivationPaidSlotResumeTests
{
    private readonly Guid operatorId = Guid.NewGuid();
    private readonly ActivationIntent paid = new(Guid.NewGuid(), Guid.NewGuid(), "original-test-order", 300m, "TWD",
        ActivationPaymentStatus.Succeeded, "3", ActivationPaymentMethod.DirectPayment);
    private readonly Mock<IReviewOperatorRoster> roster = new(MockBehavior.Strict);
    private readonly Mock<IActivationIntentStore> payments = new(MockBehavior.Strict);
    private readonly ContinuationFake f3 = new();

    /// <summary>撤權時連付款與 F3 都不能讀取。付款意圖或教會不符時不得發動續配。</summary>
    [Theory]
    [InlineData("access")]
    [InlineData("tenant")]
    [InlineData("intent")]
    [InlineData("unpaid")]
    public async Task Resume_InvalidAuthority_StopsBeforeF3(string failure)
    {
        roster.Setup(store => store.IsOperatorAsync(operatorId, CancellationToken.None)).ReturnsAsync(failure != "access");
        if (failure != "access")
        {
            var result = failure switch
            {
                "tenant" => paid with { TenantId = Guid.NewGuid() },
                "intent" => paid with { Id = Guid.NewGuid() },
                "unpaid" => paid with { Status = ActivationPaymentStatus.Unknown },
                _ => throw new InvalidOperationException()
            };
            payments.Setup(store => store.FindByTenantAsync(paid.TenantId, CancellationToken.None)).ReturnsAsync(result);
        }

        var resume = new ActivationPaidSlotResume(roster.Object, payments.Object, f3);
        Assert.Null(await resume.RequestAsync(operatorId, paid.TenantId, paid.Id, CancellationToken.None));
        Assert.Empty(f3.Keys);
        payments.Verify(store => store.FindByTenantAsync(paid.TenantId, CancellationToken.None),
            failure == "access" ? Times.Never() : Times.Once());
    }

    /// <summary>兩次同時續配都交給 F3 原教會、既有配發操作與原付款意圖。池滿時兩次都回同一等待結果。</summary>
    [Fact]
    public async Task Resume_PoolFull_ReplaysOriginalAllocationKey()
    {
        roster.Setup(store => store.IsOperatorAsync(operatorId, CancellationToken.None)).ReturnsAsync(true);
        payments.Setup(store => store.FindByTenantAsync(paid.TenantId, CancellationToken.None)).ReturnsAsync(paid);
        var key = new ActivationSlotContinuationKey(paid.TenantId, 100000000, paid.Id);
        var readback = new ActivationSlotContinuationResult(key, Guid.NewGuid(), Guid.NewGuid(), null, null);
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;

        f3.Handle = async (_, ct) =>
        {
            if (Interlocked.Increment(ref arrivals) == 2)
                bothEntered.SetResult();
            await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            return readback;
        };

        var resume = new ActivationPaidSlotResume(roster.Object, payments.Object, f3);
        var results = await Task.WhenAll(resume.RequestAsync(operatorId, paid.TenantId, paid.Id, CancellationToken.None),
            resume.RequestAsync(operatorId, paid.TenantId, paid.Id, CancellationToken.None));
        Assert.All(results, result =>
        {
            Assert.NotNull(result);
            Assert.Equal(readback.OriginalRequestId, result.RequestId);
            Assert.Null(result.ChannelId);
            Assert.Null(result.SlotId);
        });
        Assert.Equal(new[] { key, key }, f3.Keys.ToArray());
        payments.Verify(store => store.FindByTenantAsync(paid.TenantId, CancellationToken.None), Times.Exactly(2));
        payments.VerifyNoOtherCalls();
    }

    /// <summary>F3 回覆的教會、原意圖、作業或正式識別不完整時停止，避免把其他案件的名額交給後續啟用。</summary>
    [Theory]
    [InlineData("tenant")]
    [InlineData("intent")]
    [InlineData("operation")]
    [InlineData("missing-resume")]
    [InlineData("missing-original")]
    [InlineData("incomplete")]
    [InlineData("empty-slot")]
    [InlineData("channel")]
    public async Task Resume_InconsistentF3Readback_IsRejected(string failure)
    {
        roster.Setup(store => store.IsOperatorAsync(operatorId, CancellationToken.None)).ReturnsAsync(true);
        payments.Setup(store => store.FindByTenantAsync(paid.TenantId, CancellationToken.None)).ReturnsAsync(paid);
        var key = new ActivationSlotContinuationKey(paid.TenantId, 100000000, paid.Id);
        var valid = new ActivationSlotContinuationResult(key, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var readback = failure switch
        {
            "tenant" => valid with { Key = key with { TenantId = Guid.NewGuid() } },
            "intent" => valid with { Key = key with { PaymentIntentId = Guid.NewGuid() } },
            "operation" => valid with { Key = key with { Operation = key.Operation + 1 } },
            "missing-resume" => valid with { ContinuationId = Guid.Empty },
            "missing-original" => valid with { OriginalRequestId = Guid.Empty },
            "incomplete" => valid with { SlotId = null },
            "empty-slot" => valid with { SlotId = Guid.Empty },
            "channel" => valid with { ChannelId = Guid.Empty },
            _ => throw new InvalidOperationException()
        };
        f3.Handle = (_, _) => Task.FromResult(readback);
        var resume = new ActivationPaidSlotResume(roster.Object, payments.Object, f3);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resume.RequestAsync(operatorId, paid.TenantId, paid.Id, CancellationToken.None));
    }

    /// <summary>銀行與付款資料零重寫。F3 先提交後遺失回覆，重啟後以同一原意圖恢復各自的權威配發。</summary>
    [Fact]
    public async Task Resume_LostResponseAndAnotherChurch_ReadBackDistinctSlots()
    {
        var other = paid with { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), OrderNumber = "other-test-order" };
        roster.Setup(store => store.IsOperatorAsync(operatorId, CancellationToken.None)).ReturnsAsync(true);
        payments.Setup(store => store.FindByTenantAsync(paid.TenantId, CancellationToken.None)).ReturnsAsync(paid);
        payments.Setup(store => store.FindByTenantAsync(other.TenantId, CancellationToken.None)).ReturnsAsync(other);
        var firstKey = new ActivationSlotContinuationKey(paid.TenantId, 100000000, paid.Id);
        var otherKey = new ActivationSlotContinuationKey(other.TenantId, 100000000, other.Id);
        var firstRead = new ActivationSlotContinuationResult(firstKey, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var otherRead = new ActivationSlotContinuationResult(otherKey, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        int firstRequests = 0;
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;
        f3.Handle = async (key, ct) =>
        {
            if (key == firstKey && Interlocked.Increment(ref firstRequests) == 1)
                throw new TimeoutException("Synthetic F3 response lost.");
            if (Interlocked.Increment(ref arrivals) == 2)
                bothEntered.SetResult();
            await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (key == firstKey) return firstRead;
            Assert.Equal(otherKey, key);
            return otherRead;
        };

        var beforeRestart = new ActivationPaidSlotResume(roster.Object, payments.Object, f3);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            beforeRestart.RequestAsync(operatorId, paid.TenantId, paid.Id, CancellationToken.None));
        Assert.Equal(firstKey, Assert.Single(f3.Keys));
        var afterRestart = new ActivationPaidSlotResume(roster.Object, payments.Object, f3);
        var recovered = await Task.WhenAll(
            afterRestart.RequestAsync(operatorId, paid.TenantId, paid.Id, CancellationToken.None),
            afterRestart.RequestAsync(operatorId, other.TenantId, other.Id, CancellationToken.None));

        Assert.Equal(new ActivationSlotResult(firstRead.OriginalRequestId, firstRead.SlotId, firstRead.ChannelId), recovered[0]);
        Assert.Equal(new ActivationSlotResult(otherRead.OriginalRequestId, otherRead.SlotId, otherRead.ChannelId), recovered[1]);
        Assert.NotEqual(recovered[0]!.SlotId, recovered[1]!.SlotId);
        Assert.NotEqual(recovered[0]!.ChannelId, recovered[1]!.ChannelId);
        Assert.Equal(2, f3.Keys.Count(key => key == firstKey));
        Assert.Single(f3.Keys, key => key == otherKey);
        payments.Verify(store => store.FindByTenantAsync(paid.TenantId, CancellationToken.None), Times.Exactly(2));
        payments.Verify(store => store.FindByTenantAsync(other.TenantId, CancellationToken.None), Times.Once());
        payments.VerifyNoOtherCalls();
    }

    /// <summary>記錄案例內送入 F3 的原作業鍵。替身不開連線，並行記錄只活在案例，所有作業由測試等待。</summary>
    private sealed class ContinuationFake : IF3ActivationSlotContinuation
    {
        /// <summary>此案例收到的作業鍵，測試用於核對跨教會與重播。</summary>
        internal ConcurrentQueue<ActivationSlotContinuationKey> Keys { get; } = new();

        /// <summary>測試注入的權威結果或失敗；未設定時拒絕任何意外的呼叫。</summary>
        internal Func<ActivationSlotContinuationKey, CancellationToken, Task<ActivationSlotContinuationResult>> Handle { get; set; } =
            (_, _) => throw new InvalidOperationException("Unexpected synthetic F3 request.");

        /// <summary>記錄該次鍵後委派同一案例的權威讀回，並傳遞呼叫端的取消與故障。</summary>
        public Task<ActivationSlotContinuationResult> ResumeAsync(ActivationSlotContinuationKey original, CancellationToken ct)
        {
            Keys.Enqueue(original);
            return Handle(original, ct);
        }
    }
}
