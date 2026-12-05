/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-3 生命週期服務只允許啟用與配發階段的明確轉換。
 * 主要流程：合成資料庫以單一核對和寫入接收狀態轉換、組織範圍及來源事件。測試驗證合法狀態、越級拒絕及相同來源事件重播。
 * 使用邊界與維護：所有識別屬單案合成資料，沒有 D365、LINE、金流、共享狀態或背景工作。測試替身只有案例本身持有。
 * 失敗與驗證：非法轉換與缺少 F3 名額主鍵的啟用不呼叫資料層。合法轉換保存同一教會、事件與必要名額，重播不產生第二次寫入。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Activation;

/// <summary>驗證 G1-3 的狀態轉換寫入邊界與固定事件識別。</summary>
public sealed class TenantLifecycleServiceTests
{
    /// <summary>啟用流程只允許待啟用或待配發進入對應的可用狀態。非法轉換在存取前被拒絕。</summary>
    [Theory]
    [InlineData(TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.Trial, true)]
    [InlineData(TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.Active, true)]
    [InlineData(TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.PendingSlot, true)]
    [InlineData(TenantLifecycleStatus.PendingSlot, TenantLifecycleStatus.Trial, true)]
    [InlineData(TenantLifecycleStatus.PendingSlot, TenantLifecycleStatus.Active, true)]
    [InlineData(TenantLifecycleStatus.Trial, TenantLifecycleStatus.PendingSlot, false)]
    [InlineData(TenantLifecycleStatus.Active, TenantLifecycleStatus.PendingActivation, false)]
    [InlineData(TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.PendingActivation, false)]
    public async Task Lifecycle_IllegalTransition_Rejected(TenantLifecycleStatus from, TenantLifecycleStatus to, bool allowed)
    {
        var store = new FakeStore();
        var service = new TenantLifecycleService(store);
        Guid? slotId = to is TenantLifecycleStatus.Trial or TenantLifecycleStatus.Active ? Guid.NewGuid() : null;
        var change = new TenantLifecycleChange(Guid.NewGuid(), Guid.NewGuid(), from, to, slotId);

        var result = await service.TransitionAsync(change, CancellationToken.None);

        Assert.Equal(allowed ? TenantLifecycleResult.Applied : TenantLifecycleResult.Rejected, result);
        Assert.Equal(allowed ? change : null, store.Applied);
    }

    /// <summary>試用及正式啟用都須附上非空的 F3 名額主鍵。錯誤命令不得交給資料層。</summary>
    [Theory]
    [InlineData(TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.Trial, false)]
    [InlineData(TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.Active, false)]
    [InlineData(TenantLifecycleStatus.PendingSlot, TenantLifecycleStatus.Trial, false)]
    [InlineData(TenantLifecycleStatus.PendingSlot, TenantLifecycleStatus.Active, false)]
    [InlineData(TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.Trial, true)]
    [InlineData(TenantLifecycleStatus.PendingSlot, TenantLifecycleStatus.Active, true)]
    public async Task Transition_WithoutAllocatedSlot_RejectsActivation(
        TenantLifecycleStatus from, TenantLifecycleStatus to, bool emptySlot)
    {
        var store = new FakeStore();
        var service = new TenantLifecycleService(store);
        var change = new TenantLifecycleChange(Guid.NewGuid(), Guid.NewGuid(), from, to, emptySlot ? Guid.Empty : null);

        Assert.Equal(TenantLifecycleResult.Rejected, await service.TransitionAsync(change, CancellationToken.None));
        Assert.Null(store.Applied);
        Assert.Equal(0, store.Writes);
    }

    /// <summary>相同教會與來源事件重播由原子資料層判定已處理，服務完整交付相同命令。</summary>
    [Fact]
    public async Task Transition_ReplayedEvent_PreservesIdentity()
    {
        var store = new FakeStore();
        var service = new TenantLifecycleService(store);
        var change = new TenantLifecycleChange(Guid.NewGuid(), Guid.NewGuid(), TenantLifecycleStatus.PendingActivation,
            TenantLifecycleStatus.Trial, Guid.NewGuid());

        Assert.Equal(TenantLifecycleResult.Applied, await service.TransitionAsync(change, CancellationToken.None));
        Assert.Equal(TenantLifecycleResult.AlreadyApplied, await service.TransitionAsync(change, CancellationToken.None));
        Assert.Equal(1, store.Writes);
    }

    /// <summary>以案例專屬同步區段模擬只寫入一次的儲存契約，沒有外部資源。</summary>
    private sealed class FakeStore : ITenantLifecycleStore
    {
        private readonly object gate = new();

        /// <summary>第一筆已保存的固定轉換與來源事件。</summary>
        internal TenantLifecycleChange? Applied { get; private set; }

        /// <summary>案例完成後可讀的成功寫入次數。</summary>
        internal int Writes { get; private set; }

        /// <summary>於同一互斥區段驗證原事件與寫入次數，讓重播回傳既有結果。</summary>
        public Task<TenantLifecycleResult> CompareAndRecordAsync(TenantLifecycleChange change, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (Applied == change) return Task.FromResult(TenantLifecycleResult.AlreadyApplied);
                if (Applied is not null) return Task.FromResult(TenantLifecycleResult.Conflict);
                Applied = change;
                Writes++;
                return Task.FromResult(TenantLifecycleResult.Applied);
            }
        }
    }
}
