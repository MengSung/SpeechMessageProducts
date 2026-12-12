/*
 * 檔案整體說明
 * 目的與定位：G3-4 只供固定 goodshepherd20 測試 Host 的未發布持久化契約邊界，讓差勤及附件服務能在 DI 中解析。
 * 主要功能與流程：所有業務權威交易、假別初始化、附件上傳與私有檔案寫入都以固定契約例外拒絕；授權查詢固定拒絕，
 * 附件 claim 固定不取得，避免把缺少 D365 欄鍵、F9 收據、F4/F5 outbox 或附件主檔誤報為查無／成功。
 * 使用邊界與維護：只由 AddLaneA 在明確 goodshepherd20 測試組態且既有服務未覆寫時註冊；不讀 D365、不連線、
 * 不建立檔案或資料列，亦不持有請求、同工、租約、串流、快取或背景工作。不得把本類別視作 D365 production adapter。
 * 失敗處理與驗證：一般持久操作回固定、無識別資料的例外；權限／到期 claim 以拒絕值結束。合成測試驗證每個 port、
 * 呼叫端取消及完整 Program Host 服務解析。正式操作須待 CR-A-012 發布欄鍵及同交易權威讀回後接替本邊界。
 */
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Leave;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>指出 G3-4 尚無已發布持久化權威，避免測試組態因缺少 DI 服務而把路由誤報為 503。</summary>
internal sealed class LeavePersistenceContractException : InvalidOperationException
{
    /// <summary>固定且不洩漏教會、案件、Contact、附件或檔案位置的錯誤訊息。</summary>
    internal const string SafeMessage = "G3-4 持久化權威尚未完成發布讀回；操作已拒絕。";

    /// <summary>建立不含外部輸入的安全契約錯誤。</summary>
    internal LeavePersistenceContractException() : base(SafeMessage) { }
}

/// <summary>讓 G3-4 服務可解析，但在任何未發布資料操作前明確封閉所有權威介面。</summary>
internal sealed class LeavePersistenceContractAdapter : ILeaveAuthority, ILeaveTypeDefaultAuthority,
    ILeaveEntryOptions, ILeaveAttachmentGrantSource, ILeaveAttachmentUpload, ILeaveAttachmentRetentionStore,
    IPrivateAttachmentStore
{
    /// <summary>所有讀寫交易都須等已發布欄鍵與原子權限／F9／F4 契約，不能執行呼叫端 delegate。</summary>
    public Task<T> ExecuteAsync<T>(Guid tenantId, Func<ILeaveTransaction, T> operation,
        CancellationToken cancellationToken) => Reject<T>(cancellationToken);

    /// <summary>暫定 GS-D8 範本尚未由教會確認，拒絕初始化任何正式假別或額度。</summary>
    public Task EnsureInitializedAsync(LeaveActorScope actor, IReadOnlyList<LeaveTypeDefault> templates,
        CancellationToken cancellationToken) => Reject(cancellationToken);

    /// <summary>缺少具權威交易與教會確認的假別來源時，不提供可提交的選項集合。</summary>
    public Task<LeaveEntryOptions?> ReadAsync(LeaveActorScope scope, CancellationToken ct) => Reject<LeaveEntryOptions?>(ct);

    /// <summary>附件正式主檔及即時 F9 授權未發布前，任何 Contact 都沒有可取得的附件授權。</summary>
    public Task<bool> HasActiveGrantAsync(LeaveAttachmentKey key, Guid contactId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }

    /// <summary>缺少附件正式主鍵與原案 metadata 時拒絕預留或保存任何上傳內容。</summary>
    public Task<LeaveAttachmentKey?> SaveForApplicantAsync(LeaveActorScope applicant, Guid requestId, string idempotencyKey, Stream content,
        CancellationToken cancellationToken) => Reject<LeaveAttachmentKey?>(cancellationToken);

    /// <summary>沒有發布完成／結案 UTC 欄位及持久 claim 時，不取得附件刪除權。</summary>
    public Task<bool> TryClaimAsync(LeaveAttachmentKey key, DateTimeOffset closedByUtc, DateTimeOffset nowUtc,
        DateTimeOffset leaseUntilUtc, Guid claimId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }

    /// <summary>永遠沒有本 adapter 持有的清理 claim，因此不會標記檔案已刪除。</summary>
    public Task<bool> CompleteAsync(LeaveAttachmentKey key, Guid claimId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }

    /// <summary>不建立或覆寫任何檔案；呼叫端取消先行傳遞，其他情況明確拒絕。</summary>
    public Task SaveAsync(LeaveAttachmentKey reservedKey, Stream content, CancellationToken cancellationToken) =>
        Reject(cancellationToken);

    /// <summary>沒有附件讀取權威時拒絕開啟任何路徑或回傳內容串流。</summary>
    public Task<Stream?> OpenReadAsync(LeaveAttachmentKey key, CancellationToken cancellationToken) =>
        Reject<Stream?>(cancellationToken);

    /// <summary>沒有持久 claim 時不得刪除檔案或宣稱清理成功。</summary>
    public Task DeleteAsync(LeaveAttachmentKey key, CancellationToken cancellationToken) => Reject(cancellationToken);

    /// <summary>Task 型業務入口先尊重呼叫端取消，再回傳固定契約例外且不建立任何外部工作。</summary>
    private static Task<T> Reject<T>(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException<T>(new LeavePersistenceContractException());
    }

    /// <summary>無回傳值入口共用相同取消順序及無副作用拒絕行為。</summary>
    private static Task Reject(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException(new LeavePersistenceContractException());
    }
}
