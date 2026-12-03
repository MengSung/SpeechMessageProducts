/*
檔案整體說明

目的與定位：提供 G1-4 Core 契約使用的記憶體假服務，供離線呼叫端與測試驗證請求形狀、
Channel／教會隔離、同鍵重試及併行行為。此類不是真正的宮格佈建服務，不可註冊為測試站正式實作。

主要功能與流程：以「Channel GUID＋教會 GUID＋伺服器冪等鍵」作為複合識別，在單一短鎖區內建立或讀回
作業 GUID。相同鍵搭配不同操作本文拒絕覆寫；快取最多保留建構時指定的記錄數且上限固定
4096，滿載採 fail closed。每個操作只產生一個 Guid，輸入與回傳不暴露內部可變集合。

信任邊界與生命週期：假服務仍要求呼叫端先完成 F6 及 Channel／教會歸屬授權，不能以請求中的識別
作為權限證明。冪等範圍只在此 instance 存活期間有效，不代表跨程序或 F4 SQL 唯一性。唯一
owner 是建立它的測試／離線 Host；Dispose 在鎖內拒絕新工作並清空所有記錄。服務不建立
連線、Task.Run、計時器、佇列、取消註冊或訂閱；caller cancellation 只在入場和寫入前檢查。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>只供離線測試的有界記憶體實作；不連線 LINE、D365 或 F4，也不提供正式唯一性。</summary>
public sealed class InMemoryMenuSetService : IMenuSetService, IDisposable
{
    private const int MaximumSupportedOperations = 4096;
    private readonly object gate = new object();
    private readonly Dictionary<string, OperationRecord> operations = new Dictionary<string, OperationRecord>(StringComparer.Ordinal);
    private readonly int maxOperations;
    private bool disposed;

    /// <summary>建立最多保留指定數量冪等結果的單一測試假服務。</summary>
    /// <param name="maxOperations">記錄容量，範圍 1 到 4096；滿載即拒絕新操作。</param>
    /// <exception cref="ArgumentOutOfRangeException">容量不在支援範圍內。</exception>
    public InMemoryMenuSetService(int maxOperations = MaximumSupportedOperations)
    {
        if (maxOperations < 1 || maxOperations > MaximumSupportedOperations)
            throw new ArgumentOutOfRangeException(nameof(maxOperations));
        this.maxOperations = maxOperations;
    }

    /// <summary>模擬建立教會宮格，並以教會和冪等鍵重用尚存的作業識別。</summary>
    /// <param name="request">已授權教會及伺服器冪等鍵。</param>
    /// <param name="cancellationToken">呼叫端取消訊號。</param>
    /// <returns>此記憶體 instance 內穩定的作業 GUID。</returns>
    public Task<Guid> BuildForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        SubmitAsync(request, OperationKind.Build, null, null, cancellationToken);

    /// <summary>模擬教會宮格換版；不模擬 LINE 傳輸或舊版保留實機行為。</summary>
    /// <param name="request">已授權教會及伺服器冪等鍵。</param>
    /// <param name="cancellationToken">呼叫端取消訊號。</param>
    /// <returns>此記憶體 instance 內穩定的作業 GUID。</returns>
    public Task<Guid> SwapForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        SubmitAsync(request, OperationKind.Swap, null, null, cancellationToken);

    /// <summary>記錄單一教會會友的目標角色意圖；不執行授權或發送 LINE 請求。</summary>
    /// <param name="request">已由伺服器核對教會歸屬的 Contact、角色及冪等鍵。</param>
    /// <param name="cancellationToken">呼叫端取消訊號。</param>
    /// <returns>此記憶體 instance 內穩定的作業 GUID。</returns>
    public Task<Guid> SwitchMemberMenuAsync(MenuSetMemberSwitchRequest request, CancellationToken cancellationToken)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(request);
#else
        if (request is null) throw new ArgumentNullException(nameof(request));
#endif
        return SubmitAsync(request.ChannelId, request.ChurchId, request.IdempotencyKey, OperationKind.SwitchMember,
            request.ContactId, request.MenuRole, cancellationToken);
    }

    /// <summary>模擬教會宮格清理意圖；不執行供應商刪除或 D365 資料清除。</summary>
    /// <param name="request">已授權教會及伺服器冪等鍵。</param>
    /// <param name="cancellationToken">呼叫端取消訊號。</param>
    /// <returns>此記憶體 instance 內穩定的作業 GUID。</returns>
    public Task<Guid> CleanupChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        SubmitAsync(request, OperationKind.Cleanup, null, null, cancellationToken);

    /// <summary>清空有界的測試狀態並封閉此 owner；多次 Dispose 安全。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            operations.Clear();
            disposed = true;
        }
    }

    private Task<Guid> SubmitAsync(MenuSetOperationRequest request, OperationKind kind,
        Guid? contactId, MenuRole? menuRole, CancellationToken cancellationToken)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(request);
#else
        if (request is null) throw new ArgumentNullException(nameof(request));
#endif
        return SubmitAsync(request.ChannelId, request.ChurchId, request.IdempotencyKey, kind, contactId, menuRole, cancellationToken);
    }

    private Task<Guid> SubmitAsync(Guid channelId, Guid churchId, Guid idempotencyKey, OperationKind kind,
        Guid? contactId, MenuRole? menuRole, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<Guid>(cancellationToken);

        try
        {
            return Task.FromResult(Submit(channelId, churchId, idempotencyKey, kind, contactId, menuRole, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<Guid>(cancellationToken);
        }
        catch (ArgumentException exception)
        {
            return Task.FromException<Guid>(exception);
        }
        catch (InvalidOperationException exception)
        {
            return Task.FromException<Guid>(exception);
        }
    }

    private Guid Submit(Guid channelId, Guid churchId, Guid idempotencyKey, OperationKind kind,
        Guid? contactId, MenuRole? menuRole, CancellationToken cancellationToken)
    {
        if (channelId == Guid.Empty) throw new ArgumentException("A channel identity is required.", nameof(channelId));
        if (churchId == Guid.Empty) throw new ArgumentException("A church identity is required.", nameof(churchId));
        if (idempotencyKey == Guid.Empty) throw new ArgumentException("A server operation key is required.", nameof(idempotencyKey));

        var key = channelId.ToString("N") + ":" + churchId.ToString("N") + ":" + idempotencyKey.ToString("N");
        lock (gate)
        {
#if NET10_0_OR_GREATER
            ObjectDisposedException.ThrowIf(disposed, this);
#else
            if (disposed) throw new ObjectDisposedException(nameof(InMemoryMenuSetService));
#endif
            cancellationToken.ThrowIfCancellationRequested();

            if (operations.TryGetValue(key, out var existing))
            {
                if (!existing.Matches(kind, contactId, menuRole))
                    throw new InvalidOperationException("A menu operation key cannot be reused for a different intent.");
                return existing.OperationId;
            }

            if (operations.Count >= maxOperations)
                throw new InvalidOperationException("The in-memory menu operation capacity has been reached.");

            var operationId = Guid.NewGuid();
            operations.Add(key, new OperationRecord(operationId, kind, contactId, menuRole));
            return operationId;
        }
    }

    private enum OperationKind
    {
        Build = 1,
        Swap = 2,
        SwitchMember = 3,
        Cleanup = 4
    }

    private sealed class OperationRecord
    {
        internal Guid OperationId { get; }
        private readonly OperationKind kind;
        private readonly Guid? contactId;
        private readonly MenuRole? menuRole;

        internal OperationRecord(Guid operationId, OperationKind kind, Guid? contactId, MenuRole? menuRole)
        {
            OperationId = operationId;
            this.kind = kind;
            this.contactId = contactId;
            this.menuRole = menuRole;
        }

        internal bool Matches(OperationKind candidateKind, Guid? candidateContactId, MenuRole? candidateMenuRole) =>
            kind == candidateKind && contactId == candidateContactId && menuRole == candidateMenuRole;
    }
}
