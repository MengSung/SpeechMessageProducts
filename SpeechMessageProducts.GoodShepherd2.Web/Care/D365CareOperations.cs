/*
檔案整體說明
目的與定位：G2-3 關懷 LIFF 任務資料的固定部署 adapter，實作 ICareOperations，供 Host 組合根核准後註冊。
主要功能與流程：由已驗 F6 主體取得現任帶領節點，經 F8 讀取授權，再以 CareTask／CareLog 核心結構讀同教會同指派的完整關懷任務；此讀／結果路徑不依賴建立及 F4 派送專用的週快照或 outbox 欄鍵。
查詢前後核對帶領範圍，權威缺失拒絕，結構或資料異常拋出；結果先驗更新權限，依原操作查回日誌，只有開放且同版的任務才交 Core 交易端重驗撤權。
使用邊界與維護：AddLaneB 以 scoped 注入，僅保存服務與固定部署設定。同步 SDK 返回後由共用 helper
歸還單次租約才繼續 F8 或發布，取消不遺棄連線，不快取主體、權限或候選。離線測試覆蓋權限缺失與全批拒絕。
*/
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>固定 goodshepherd20 部署的關懷任務 adapter；未具備經核定的資料與授權 owner 時一律拒絕讀寫。</summary>
internal sealed class D365CareOperations : ICareOperations
{
    private static readonly IReadOnlyList<string> AuthorityBlockers = Array.AsReadOnly(new[]
    {
        "尚無已核定的 CareTask 完整讀取與 F6 actor 現任角色授權 owner。",
        "尚無已核定的 CareTask／CareLog CAS、原操作對帳及同交易 F4 outbox owner。"
    });

    private readonly IDataverseConnectionManager? manager;
    private readonly CareTaskService? tasks;
    private readonly IAccessPolicy? access;
    private readonly IAccessGroupSource? groups;
    private readonly Func<CancellationToken, CareSchemaReadiness> readCapability;

    /// <summary>建立僅針對固定 goodshepherd20 組織的 adapter，並以共用 capability gate 驗證已發布結構。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager；gate 每次借用單一短期 lease。</param>
    /// <param name="deployment">Host 啟動時固定的產品與組織設定。</param>
    /// <param name="access">由 Host 提供每次重驗的 F8 決策。</param>
    /// <param name="groups">由伺服器讀取目前帶領牧養範圍，不接受前端節點。</param>
    /// <param name="tasks">依當前服務範圍取得 Core 交易入口，缺少交易端時拒絕寫入。</param>
    public D365CareOperations(IDataverseConnectionManager manager, SchedulingOptions deployment,
        IAccessPolicy? access = null, IAccessGroupSource? groups = null, CareTaskService? tasks = null)
        : this(CreateCapabilityReader(manager, deployment), ValidateDeployment(deployment))
    {
        this.manager = manager;
        this.access = access;
        this.groups = groups;
        this.tasks = tasks;
    }

    /// <summary>建立可注入離線 gate 的內部測試實例，不接受 actor 或資料列狀態。</summary>
    internal D365CareOperations(Func<CancellationToken, CareSchemaReadiness> readCapability, Guid organizationId)
    {
        this.readCapability = readCapability ?? throw new ArgumentNullException(nameof(readCapability));
        if (organizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("關懷操作 adapter 只能使用固定 goodshepherd20 組織。");
        OrganizationId = organizationId;
    }

    /// <summary>回傳由不可變部署設定固定的組織識別。</summary>
    public Guid OrganizationId { get; }

    /// <summary>依本人當前帶領範圍與 F8 授權發布完整清單，未知狀態不偽裝成空清單。</summary>
    /// <param name="actor">由本次 F6 驗證所得的操作者；僅用於輸入形狀檢查，不構成資料授權。</param>
    /// <param name="maximumItems">呼叫端所需的完整清單上限。</param>
    /// <param name="ct">原 HTTP 取消訊號；metadata SDK 返回並歸還 lease 後再傳遞取消。</param>
    /// <returns>授權通過後的完整集合，無權時回空值。</returns>
    public async Task<IReadOnlyList<CareTaskSnapshot>?> ReadAssignedAsync(LiffActor actor, int maximumItems, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty || maximumItems is < 1 or > 200)
            throw new ArgumentException("關懷任務讀取缺少有效 actor 或有界上限。", nameof(actor));

        return await ReadAuthorizedAsync(actor, maximumItems, null, ct).ConfigureAwait(false);
    }

    /// <summary>結果對帳限定原任務且必須具有更新權；讀取後再次確認帶領範圍，租約不跨非同步呼叫。</summary>
    private async Task<IReadOnlyList<CareTaskSnapshot>?> ReadAuthorizedAsync(LiffActor actor, int maximumItems,
        Guid? taskId, CancellationToken ct)
    {
        var operation = taskId.HasValue ? nameof(RecordResultAsync) : nameof(ReadAssignedAsync);
        if (manager is null || access is null || groups is null)
        {
            ThrowIfUnavailable(operation, ct);
            return null;
        }

        var subject = new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name);
        var scope = new AttendanceScope(OrganizationId, actor.TenantId);
        var node = GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            D365CareDetectionSource.VerifyChurch(service, scope.ChurchId, ct);
            var snapshot = groups.Read(service, subject, ct);
            return snapshot is not null && snapshot.ContactId == subject.ContactId &&
                snapshot.TenantId == subject.TenantId && snapshot.Product == subject.Product
                ? snapshot.MemberNodeId : Guid.Empty;
        }, ct);
        if (node == Guid.Empty) return null;
        var target = new DataScope(actor.TenantId, null, node);
        var decision = await access.AuthorizeAsync(subject, "new_caretask", taskId.HasValue ? AccessOperation.Update : AccessOperation.Read, target, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!decision.Allowed || decision.Scope is not (ScopeLevel.Group or ScopeLevel.Tenant)) return null;

        return GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            var blockers = D365CareTaskTransactions.ReadCoreSchemaReadiness(service);
            ct.ThrowIfCancellationRequested();
            if (blockers.Count != 0)
                throw new D365CareOperationsUnavailableException(operation, blockers);
            D365CareDetectionSource.VerifyChurch(service, scope.ChurchId, ct);
            var query = D365CareAssignedReader.Query(scope, actor.ContactId, maximumItems, taskId);
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            var current = groups.Read(service, subject, ct);
            if (current is null || current.MemberNodeId != node || current.ContactId != subject.ContactId ||
                current.TenantId != subject.TenantId || current.Product != subject.Product) return null;
            return D365CareAssignedReader.Project(rows, scope, actor.ContactId, node, maximumItems, ct, taskId);
        }, ct);
    }

    /// <summary>從原任務重建角色並先按原操作對帳，只有同版開放任務允許交交易端重驗。</summary>
    /// <param name="actor">F6 驗證後的本次操作者。</param>
    /// <param name="decision">封閉結果碼、正式任務、版次及由伺服器產生的原操作鍵。</param>
    /// <param name="ct">原 HTTP 取消訊號。</param>
    /// <returns>同一操作已確認才回成功，版本變動及無權分別回傳。</returns>
    public async Task<CareOperationResult> RecordResultAsync(LiffActor actor, CareOperationDecision decision, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty || decision.TaskId == Guid.Empty ||
            decision.Version <= 0 || decision.OperationId == Guid.Empty ||
            decision.Code is < CareResultCode.Contacted or > CareResultCode.Other)
            throw new ArgumentException("關懷結果指令缺少正式識別或封閉結果碼。", nameof(decision));

        if (tasks is null || manager is null)
        {
            ThrowIfUnavailable(nameof(RecordResultAsync), ct);
            return CareOperationResult.Unknown;
        }
        var rows = await ReadAuthorizedAsync(actor, 1, decision.TaskId, ct).ConfigureAwait(false);
        if (rows is not { Count: 1 }) return CareOperationResult.Forbidden;
        var task = rows[0];
        var worker = new CareWorker(task.Key.Scope, task.GroupId, actor.ContactId,
            D365CareTaskTransactions.GetAssigneeRole(task));
        if (task.Version != decision.Version || task.Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed)
        {
            // 只在唯讀對帳時帶回原版次，不能用前端提供的舊版次建立新交易。
            var logId = D365CareTransactionCandidates.CreateCareLogId(task.Id, decision.OperationId);
            var command = new CareResultWrite(task with { Version = decision.Version }, worker, logId,
                decision.Code, decision.Close, task.OpenedAtUtc) { OperationId = decision.OperationId };
            var candidate = new D365CareResultCandidate(command, decision.OperationId);
            var matched = GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId,
                service => D365CareTaskTransactions.HasMatchingReceipt(service, candidate), ct);
            return matched ? CareOperationResult.RecordedOrExisting : CareOperationResult.VersionConflict;
        }
        var result = await tasks.RecordResultAsync(task, worker, decision.OperationId, decision.Code,
            decision.Close, ct).ConfigureAwait(false);
        return result switch
        {
            CareMutationResult.Applied or CareMutationResult.AlreadyApplied => CareOperationResult.RecordedOrExisting,
            CareMutationResult.RetryRequired => CareOperationResult.VersionConflict,
            CareMutationResult.NoChange => CareOperationResult.Forbidden,
            _ => CareOperationResult.Unknown
        };
    }

    /// <summary>執行唯讀發布結構 gate；形狀通過仍須由固定權威缺口阻止資料列 I/O。</summary>
    private void ThrowIfUnavailable(string operation, CancellationToken ct)
    {
        var readiness = readCapability(ct);
        ct.ThrowIfCancellationRequested();
        var blockers = readiness.SchemaReady
            ? AuthorityBlockers
            : readiness.Blockers.Concat(AuthorityBlockers).Distinct(StringComparer.Ordinal).ToArray();
        throw new D365CareOperationsUnavailableException(operation, blockers);
    }

    /// <summary>建立不捕捉資料列或登入狀態的共用 schema gate 委派。</summary>
    private static Func<CancellationToken, CareSchemaReadiness> CreateCapabilityReader(
        IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(manager);
        var organizationId = ValidateDeployment(deployment);
        return ct => D365CareSchemaCapability.ReadCore(manager, organizationId, ct);
    }

    /// <summary>只接受啟動時固定的 GoodShepherd2 goodshepherd20 部署。</summary>
    private static Guid ValidateDeployment(SchedulingOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Product != GoodShepherd2Product.Name ||
            value.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("Care operations adapter 只能使用固定 goodshepherd20 部署。");
        return value.OrganizationId;
    }
}

/// <summary>關懷 LIFF 資料層安全停用結果，僅含固定操作名稱與不含個資的阻斷項目。</summary>
/// <param name="operation">固定介面操作名稱。</param>
/// <param name="blockers">已發布結構或權威 owner 的固定缺件摘要。</param>
internal sealed class D365CareOperationsUnavailableException(string operation, IEnumerable<string> blockers)
    : InvalidOperationException($"Care D365 {operation} 已 fail closed：{string.Join("；", blockers)}")
{
    /// <summary>供離線驗收與診斷使用的固定操作識別。</summary>
    internal string Operation { get; } = operation;

    /// <summary>不含 actor、資料列或 SDK 例外本文的不可變阻斷清單。</summary>
    internal IReadOnlyList<string> Blockers { get; } = Array.AsReadOnly(blockers.ToArray());
}
