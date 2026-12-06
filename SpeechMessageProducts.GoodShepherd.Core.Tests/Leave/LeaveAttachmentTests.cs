/*
 * 檔案整體說明
 *
 * 目的與定位：離線驗證請假證明附件的簽核授權及三十天保留契約，只使用合成教會、同工、請假單及附件識別。
 *
 * 主要功能與流程：以測試控制的簽核狀態及假時鐘覆蓋非簽核人、異租戶、異附件、撤權與到期邊界；在刪檔後注入參照更新
 * 故障，斷言同一鍵可由下一持有人恢復。兩個並行執行者只能由持有租約者操作檔案。
 *
 * 使用邊界與維護：替身只保存單測的合成識別與有限附件狀態，不使用實體檔案、租戶連線、登入資料或背景計時器。
 * 成功讀取的記憶體串流由測試清理；開檔後撤權的串流由服務關閉；併發測試在終止時開啟閘門並等待排空。
 */
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>以合成授權與假時鐘驗證附件讀取、撤權、占用與故障重入。</summary>
public sealed class LeaveAttachmentTests
{
    /// <summary>
    /// 注入其他教會、請假單、附件及申請人，斷言未觸及檔案儲存。開檔時撤權後，驗證產品關閉未移交的串流。
    /// </summary>
    [Fact]
    public async Task Leave_MedicalAttachment_OnlyApprovers()
    {
        var key = NewKey();
        var approver = Guid.NewGuid();
        var grants = new GrantSource(key, approver);
        var files = new SyntheticFiles();
        var service = new LeaveAttachmentAccessService(grants, files);
        var ct = CancellationToken.None;

        Assert.Null(await service.OpenReadAsync(key, Guid.NewGuid(), ct));
        Assert.Null(await service.OpenReadAsync(key with { TenantId = Guid.NewGuid() }, approver, ct));
        Assert.Null(await service.OpenReadAsync(key with { RequestId = Guid.NewGuid() }, approver, ct));
        Assert.Null(await service.OpenReadAsync(key with { AttachmentId = Guid.NewGuid() }, approver, ct));
        Assert.Null(await service.OpenReadAsync(default, approver, ct));
        Assert.Equal(0, files.OpenCount);

        using (var authorized = await service.OpenReadAsync(key, approver, ct))
        {
            Assert.NotNull(authorized);
            Assert.Equal(42, authorized.ReadByte());
        }

        files.OnOpen = () => grants.Active = false;
        Assert.Null(await service.OpenReadAsync(key, approver, ct));
        Assert.False(Assert.IsType<MemoryStream>(files.Opened).CanRead);
        Assert.Null(await service.OpenReadAsync(key, approver, ct));
        Assert.Equal(2, files.OpenCount);
    }

    /// <summary>
    /// 在三十天邊界檢查同一鍵刪除及參照標記順序。刪檔後注入更新故障，租約到期後只可重試同一鍵。
    /// </summary>
    [Fact]
    public async Task Leave_AttachmentDeleted30DaysAfterClose()
    {
        var key = NewKey();
        var closedUtc = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var now = closedUtc.AddDays(30).AddTicks(-1);
        var state = new RetentionStore(key, closedUtc);
        var files = new SyntheticFiles();
        var job = new AttachmentRetentionJob(state, files, () => now);
        var ct = CancellationToken.None;

        Assert.False(await job.RunAsync(key, ct));
        Assert.Empty(files.Deletes);
        now = closedUtc.AddDays(30);
        Assert.False(await job.RunAsync(key with { TenantId = Guid.NewGuid() }, ct));
        Assert.False(await job.RunAsync(key with { RequestId = Guid.NewGuid() }, ct));
        Assert.False(await job.RunAsync(key with { AttachmentId = Guid.NewGuid() }, ct));
        Assert.False(await job.RunAsync(default, ct));
        Assert.Empty(files.Deletes);
        state.OnComplete = () =>
        {
            Assert.False(files.Exists);
            throw new IOException("Synthetic reference update failure.");
        };

        await Assert.ThrowsAsync<IOException>(() => job.RunAsync(key, ct));
        Assert.False(state.Deleted);
        Assert.False(await job.RunAsync(key, ct));
        Assert.Equal(key, Assert.Single(files.Deletes));

        state.OnComplete = () => Assert.False(files.Exists);
        now = state.LeaseUntil;
        Assert.True(await job.RunAsync(key, ct));
        Assert.True(state.Deleted);
        Assert.Equal(new[] { key, key }, files.Deletes);
        Assert.False(await job.RunAsync(key, ct));
    }

    /// <summary>第一次占用停在刪除界線時第二次必須返回。釋放閘門後只確認一次刪除與參照完成。</summary>
    [Fact]
    public async Task Leave_AttachmentRetentionConcurrentClaim_OneOwner()
    {
        var key = NewKey();
        var now = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var state = new RetentionStore(key, now.AddDays(-30));
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new SyntheticFiles
        {
            BeforeDelete = async () =>
            {
                entered.SetResult(true);
                await release.Task;
            },
        };
        var job = new AttachmentRetentionJob(state, files, () => now);
        var ct = CancellationToken.None;
        var first = job.RunAsync(key, ct);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, first));
            Assert.False(await job.RunAsync(key, ct));
            Assert.False(state.Deleted);
            Assert.Equal(key, Assert.Single(files.Deletes));
        }
        finally
        {
            release.TrySetResult(true);
            await first;
        }

        Assert.True(await first);
        Assert.True(state.Deleted);
    }

    /// <summary>
    /// 暫停舊持有人，推進至租約到期，由新持有人完成。舊作業恢復時只可冪等刪除同一鍵，
    /// 參照比對必須拒絕過期 claim，並保留已完成狀態。
    /// </summary>
    [Fact]
    public async Task Leave_AttachmentRetentionExpiredClaimCannotCompleteReplacement()
    {
        var key = NewKey();
        var now = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var state = new RetentionStore(key, now.AddDays(-30));
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new SyntheticFiles
        {
            BeforeDelete = () => entered.TrySetResult(true) ? release.Task : Task.CompletedTask,
        };
        var job = new AttachmentRetentionJob(state, files, () => now);
        var ct = CancellationToken.None;
        var first = job.RunAsync(key, ct);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, first));
            now = state.LeaseUntil;
            Assert.True(await job.RunAsync(key, ct));
        }
        finally
        {
            release.TrySetResult(true);
            await first;
        }

        Assert.False(await first);
        Assert.True(state.Deleted);
        Assert.Equal(new[] { key, key }, files.Deletes);
    }

    /// <summary>取得每次測試互相獨立的合成識別。</summary>
    private static LeaveAttachmentKey NewKey() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    /// <summary>模擬單一附件的簽核查詢，不擁有持久連線或登入資料。</summary>
    private sealed class GrantSource(LeaveAttachmentKey key, Guid approver) : ILeaveAttachmentGrantSource
    {
        /// <summary>控制測試內撤權時點，初始為當前待簽核。</summary>
        internal bool Active { get; set; } = true;

        /// <summary>核對完整鍵及當前簽核人，取消直接交回呼叫端。</summary>
        public Task<bool> HasActiveGrantAsync(LeaveAttachmentKey candidate, Guid contactId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Active && candidate == key && contactId == approver);
        }
    }

    /// <summary>只擁有單測的合成資料，沒有磁碟、外部連線或需額外排空的背景工作。</summary>
    private sealed class SyntheticFiles : IPrivateAttachmentStore
    {
        /// <summary>實際觸及儲存層的讀取次數，用來確認授權短路。</summary>
        internal int OpenCount { get; private set; }

        /// <summary>最近讀取的合成串流，用於檢查撤權清理。</summary>
        internal Stream? Opened { get; private set; }

        /// <summary>模擬實體資料是否存在，重複刪除維持同一結果。</summary>
        internal bool Exists { get; private set; } = true;

        /// <summary>保存單測內刪除的完整鍵，用來檢查操作範圍。</summary>
        internal List<LeaveAttachmentKey> Deletes { get; } = [];

        /// <summary>注入第一次驗權與開檔之間的撤權。</summary>
        internal Action? OnOpen { get; set; }

        /// <summary>由測試閘門控制並發，並於測試結束前釋放。</summary>
        internal Func<Task>? BeforeDelete { get; init; }

        /// <summary>拒絕此替身外的上傳操作，沒有借入串流的所有權。</summary>
        public Task SaveAsync(LeaveAttachmentKey reservedKey, Stream content, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        /// <summary>建立一次性的合成串流，回傳後交給產品處理。</summary>
        public Task<Stream?> OpenReadAsync(LeaveAttachmentKey key, CancellationToken cancellationToken)
        {
            OpenCount++;
            OnOpen?.Invoke();
            Opened = new MemoryStream([42]);
            return Task.FromResult<Stream?>(Opened);
        }

        /// <summary>紀錄完整鍵並刪除合成資料，阻塞時由測試閘門排空。</summary>
        public async Task DeleteAsync(LeaveAttachmentKey key, CancellationToken cancellationToken)
        {
            Deletes.Add(key);
            if (BeforeDelete is not null)
                await BeforeDelete();
            Exists = false;
        }
    }

    /// <summary>以單測範圍的資料列模擬原子比對，沒有長效計時器或跨測試資料。</summary>
    private sealed class RetentionStore(LeaveAttachmentKey key, DateTimeOffset closedUtc) : ILeaveAttachmentRetentionStore
    {
        private readonly object _gate = new();
        private Guid _claimId;

        /// <summary>現有租約的有效期限，以便合成時計精確推進。</summary>
        internal DateTimeOffset LeaseUntil { get; private set; }

        /// <summary>已刪除標記在完成處比對成功後才可見。</summary>
        internal bool Deleted { get; private set; }

        /// <summary>模擬參照更新出錯，供驗證刪檔順序與重試。</summary>
        internal Action? OnComplete { get; set; }

        /// <summary>在同一臨界區檢查鍵、期限及既有租約，再設定新持有人。</summary>
        public Task<bool> TryClaimAsync(LeaveAttachmentKey candidate, DateTimeOffset closedByUtc, DateTimeOffset nowUtc,
            DateTimeOffset leaseUntilUtc, Guid claimId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (candidate != key || closedUtc > closedByUtc || Deleted || LeaseUntil > nowUtc)
                    return Task.FromResult(false);

                LeaseUntil = leaseUntilUtc;
                _claimId = claimId;
                return Task.FromResult(true);
            }
        }

        /// <summary>完成前比對鍵及持有人，所注入的更新故障不改變狀態。</summary>
        public Task<bool> CompleteAsync(LeaveAttachmentKey candidate, Guid claimId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (candidate != key || claimId != _claimId || Deleted)
                    return Task.FromResult(false);

                OnComplete?.Invoke();
                Deleted = true;
                return Task.FromResult(true);
            }
        }
    }
}
