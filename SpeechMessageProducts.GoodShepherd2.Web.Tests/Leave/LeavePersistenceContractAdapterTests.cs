/*
 * 檔案整體說明
 * 目的與定位：驗證 G3-4 未發布持久化權威的 Host-local adapter 不會執行差勤、假別、附件或清理操作。
 * 主要功能與流程：直接呼叫 adapter 的每個 Core／Web port，注入一般呼叫與預先取消，檢查固定契約例外、拒絕結果及 delegate 零呼叫。
 * 使用邊界與維護：僅使用記憶體純值與 Strict 合成依賴，不連 D365、檔案系統、LINE、銀行或 SQL，也不建立業務列或附件。
 * 決定性斷言：未發布權威方法不得回成功、查無或已刪除；授權固定拒絕，清理 claim 固定不取得，呼叫端取消須先行傳遞。
 * 資源與清理：adapter 無 instance state、租約、串流、timer 或背景工作；案例只擁有自行建立的取消來源及合成值。
 * 驗證限制：這些測試只證明 Host-local fail-closed 邊界，不代表 CR-A-012 schema、D365 交易或 LiveGS2 通過。
 */
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>保護未發布 G3-4 資料權威時，Host 註冊的 contract adapter 只拒絕，不假造業務狀態。</summary>
public sealed class LeavePersistenceContractAdapterTests
{
    private static readonly LeaveActorScope Actor = new(Guid.NewGuid(), Guid.NewGuid());
    private static readonly LeaveAttachmentKey Attachment = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    /// <summary>所有持久操作固定拒絕且不呼叫權威 delegate，grant 與清理 claim 只回拒絕值。</summary>
    [Fact]
    public async Task UnpublishedAuthorityAndStorageOperations_FailClosedWithoutSideEffects()
    {
        var adapter = new LeavePersistenceContractAdapter();
        var operationCalled = false;

        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => adapter.ExecuteAsync<Guid>(Actor.TenantId,
            _ =>
            {
                operationCalled = true;
                return Guid.NewGuid();
            }, CancellationToken.None));
        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => adapter.EnsureInitializedAsync(Actor, [],
            CancellationToken.None));
        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => adapter.ReadAsync(Actor, CancellationToken.None));
        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => adapter.SaveForApplicantAsync(Actor,
            Attachment.RequestId, "synthetic-upload-key", Stream.Null, CancellationToken.None));
        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => adapter.SaveAsync(Attachment, Stream.Null,
            CancellationToken.None));
        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => adapter.OpenReadAsync(Attachment,
            CancellationToken.None));
        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => adapter.DeleteAsync(Attachment,
            CancellationToken.None));

        Assert.False(operationCalled);
        Assert.False(await adapter.HasActiveGrantAsync(Attachment, Actor.ContactId, CancellationToken.None));
        Assert.False(await adapter.TryClaimAsync(Attachment, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(2), Guid.NewGuid(), CancellationToken.None));
        Assert.False(await adapter.CompleteAsync(Attachment, Guid.NewGuid(), CancellationToken.None));
    }

    /// <summary>呼叫端預先取消會先行傳遞，不借用權威、開啟附件或留下可恢復工作。</summary>
    [Fact]
    public async Task EveryAsyncOperation_PreCanceled_PropagatesCancellation()
    {
        var adapter = new LeavePersistenceContractAdapter();
        using var source = new CancellationTokenSource();
        source.Cancel();
        var token = source.Token;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.ExecuteAsync(Actor.TenantId,
            _ => true, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.EnsureInitializedAsync(Actor, [], token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.ReadAsync(Actor, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.HasActiveGrantAsync(Attachment,
            Actor.ContactId, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.SaveForApplicantAsync(Actor,
            Attachment.RequestId, "synthetic-upload-key", Stream.Null, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.TryClaimAsync(Attachment,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(2), Guid.NewGuid(), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.CompleteAsync(Attachment, Guid.NewGuid(), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.SaveAsync(Attachment, Stream.Null, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.OpenReadAsync(Attachment, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.DeleteAsync(Attachment, token));
    }

    /// <summary>驗證共享 scoped adapter 不保留任何同工、教會、附件或 SDK 狀態。</summary>
    [Fact]
    public void Adapter_IsStatelessAndSafeForHostScopedResolution()
    {
        Assert.Empty(typeof(LeavePersistenceContractAdapter).GetFields(BindingFlags.Instance | BindingFlags.Public |
            BindingFlags.NonPublic));
        Assert.Equal(10, typeof(LeavePersistenceContractAdapter).GetMethods(BindingFlags.Instance | BindingFlags.Public |
            BindingFlags.DeclaredOnly).Length);
    }
}
