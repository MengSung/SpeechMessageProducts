/*
檔案整體說明
目的與定位：將 G1-4 的單次建立工作接到已發布的 C-020 四欄資料帳。外層工作傳入已重新核對的
組織、教會、Channel 及原作業，這個轉接不註冊或變更 D365 結構。
主要功能與流程：先綁定同一組作用範圍，以伺服器作業識別的 32 位 N 格式作為同次候選的持久
版本。讀取、唯一發起、LINE 識別綁定、發布及清理狀態轉換均在短期權威租約內執行。另在各 LINE 寫入前提供
較輕量的權威 Channel 重驗，不把之前的授權視為當次授權。
使用邊界與維護：固定 GoodShepherd2 組織與測試 Channel 由既有權威查詢檢查；本類別不保存
SDK、LINE client、憑證、背景工作或資料快取。每次同步 SDK 呼叫由原租約等待返回並歸還，
原例外傳遞給 F4。租約拒絕與確認空集合分開，拒絕不得成為 LINE 建立的依據。
*/
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>工作只持有原組織、教會、Channel 與版本的一次性帳務轉接。</summary>
internal sealed class D365MenuBuildLedger : IMenuBuildLedger, IMenuCleanupLedger
{
    private static readonly object CompletedWrite = new();
    private readonly MenuJobChannelAuthority authority;
    private readonly JobScope scope;
    private readonly MenuJobChannel channel;
    private readonly string version;

    /// <summary>綁定外層權威讀回的 Channel 與同一 F4 作業，任何讀寫仍會重驗當時的實際歸屬。</summary>
    /// <param name="authority">借用 Host 的 D365 短期組織租約入口。</param>
    /// <param name="scope">F4 組織及教會正式識別。</param>
    /// <param name="channel">經驗證的 Channel 正式識別與已綁定的 Messaging 公開鍵。</param>
    /// <param name="operationId">同一建立或換版意圖在所有重試使用的原伺服器作業識別。</param>
    internal D365MenuBuildLedger(MenuJobChannelAuthority authority, JobScope scope, MenuJobChannel channel, Guid operationId)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId == Guid.Empty ||
            scope.TenantId is not Guid tenant || tenant == Guid.Empty ||
            channel.Id == Guid.Empty || string.IsNullOrWhiteSpace(channel.MessagingKey))
            throw InvalidScope();

        this.authority = authority;
        this.scope = scope;
        this.channel = channel;
        version = operationId.ToString("N");
    }

    /// <summary>執行 LINE 寫入前重驗正式 Channel 與 Messaging 鍵，防止重新指派時沿用舊憑證。</summary>
    public void VerifyChannel(CancellationToken ct)
    {
        if (authority.ResolveCurrent(scope, ct) != channel)
            throw InvalidScope();
    }

    /// <summary>讀取單一四欄鍵。只有成功執行查詢後的空值可作為尚未發起的依據。</summary>
    public D365MenuSetRecord? Read(string role, CancellationToken ct) =>
        InScope((store, token) => new AttemptReadback(store.ReadCreateAttempt(role, version, token)), ct).Record;

    /// <summary>新增四欄唯一發起紀錄，只有 D365 已確認才回傳控制權給 LINE 建立端。</summary>
    public void RecordAttempt(string role, string hash, CancellationToken ct) =>
        Write((store, token) => store.RecordCreateAttempt(role, version, hash, token), ct);

    /// <summary>將 LINE 已確認的正式識別綁定同一版本，不丟棄原發起帳或摘要。</summary>
    public void Bind(string role, string hash, string menuId, CancellationToken ct) =>
        Write((store, token) => store.BindCreatedMenu(role, version, hash, menuId, token), ct);

    /// <summary>以同一版本提交完整已確認組合，租約釋放後才回報工作階段成功。</summary>
    public void Publish(IReadOnlyList<D365PreparedMenu> ready, CancellationToken ct) =>
        Write((store, token) => store.PublishPreparedVersion(version, ready, token), ct);

    /// <summary>讀取同一原作業的清理候選，租約拒絕時不回傳可被誤認為空帳的值。</summary>
    IReadOnlyList<D365MenuSetRecord> IMenuCleanupLedger.Read(CancellationToken ct) =>
        InScope((store, token) => store.ReadOperationVersion(version, token), ct);

    /// <summary>保存待清理狀態，讓重入仍能讀回同一目標。</summary>
    public void MarkPending(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct) =>
        Write((store, token) => store.TransitionCleanup(version, target, D365MenuSetState.CleanupPending, token), ct);

    /// <summary>保留原識別與摘要並記錄已清理，讓外層可依原作業歸還容量。</summary>
    public void MarkCleaned(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct) =>
        Write((store, token) => store.TransitionCleanup(version, target, D365MenuSetState.Cleaned, token), ct);

    /// <summary>在共同權威條件下執行單次同步資料帳寫入，只返回已完成的標記。</summary>
    private void Write(Action<D365MenuSetStore, CancellationToken> action, CancellationToken ct) =>
        InScope((store, token) =>
        {
            action(store, token);
            return CompletedWrite;
        }, ct);

    /// <summary>每次操作都核對實際 Channel 與最初由 Host 確認的公開鍵，未匹配不執行帳務。</summary>
    private T InScope<T>(Func<D365MenuSetStore, CancellationToken, T> action, CancellationToken ct) where T : class =>
        authority.WithPublishedStore(scope, channel.Id, (current, store, token) =>
        {
            if (current != channel)
                throw InvalidScope();
            return action(store, token);
        }, ct) ?? throw InvalidScope();

    /// <summary>包裝成功完成的查詢結果，與租約拒絕的空值分開。</summary>
    private sealed record AttemptReadback(D365MenuSetRecord? Record);

    /// <summary>固定拒絕訊息，不揭露其他教會或 Channel 的正式識別。</summary>
    private static InvalidOperationException InvalidScope() => new("The church menu build scope is no longer authorized.");
}
