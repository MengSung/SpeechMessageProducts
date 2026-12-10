/*
檔案整體說明
目的與定位：G2-3 關懷 LIFF 任務資料的固定部署 adapter，實作 ICareOperations，供 Host 組合根核准後註冊。
主要功能與流程：每次操作先驗證 F6 actor 與固定 goodshepherd20 組織，再透過既有 D365CareSchemaCapability
使用單次 SDK lease 讀取已發布 CareTask、CareLog、原小組及 outbox metadata。結構不符時回報不含個資的阻斷摘要；
結構相符後仍因正式任務列讀取、現任角色授權及同交易結果／通知 owner 尚未核定而 fail closed，不執行資料列查詢或寫入。
使用邊界與維護：adapter 僅保存無使用者狀態的 manager、部署快照與唯讀 gate 委派，不保存 actor、資料列、連線或租約。
lease 由共用 helper 在同步 SDK 呼叫結束時確定歸還，原呼叫端取消於 SDK 返回後傳遞；沒有 cache、計時器或背景工作。
目前未接入 AddLaneB DI；組合根須待權威核定後明確註冊。合成測試只能證明缺件及未知狀態拒絕，不代表正式資料 owner、D365 讀回或 LIFF 功能已完成。
*/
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

    private readonly Func<CancellationToken, CareSchemaReadiness> readCapability;

    /// <summary>建立僅針對固定 goodshepherd20 組織的 adapter，並以共用 capability gate 驗證已發布結構。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager；gate 每次借用單一短期 lease。</param>
    /// <param name="deployment">Host 啟動時固定的產品與組織設定。</param>
    public D365CareOperations(IDataverseConnectionManager manager, SchedulingOptions deployment)
        : this(CreateCapabilityReader(manager, deployment), ValidateDeployment(deployment))
    {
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

    /// <summary>檢查結構及目前已知權威缺口後拒絕發布任務清單，未知狀態不偽裝成空清單。</summary>
    /// <param name="actor">由本次 F6 驗證所得的操作者；僅用於輸入形狀檢查，不構成資料授權。</param>
    /// <param name="maximumItems">呼叫端所需的完整清單上限。</param>
    /// <param name="ct">原 HTTP 取消訊號；metadata SDK 返回並歸還 lease 後再傳遞取消。</param>
    /// <returns>本 adapter 在權威 owner 核定前不會回傳部分或空清單。</returns>
    public Task<IReadOnlyList<CareTaskSnapshot>?> ReadAssignedAsync(LiffActor actor, int maximumItems, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty || maximumItems is < 1 or > 200)
            throw new ArgumentException("關懷任務讀取缺少有效 actor 或有界上限。", nameof(actor));

        ThrowIfUnavailable(nameof(ReadAssignedAsync), ct);
        throw new InvalidOperationException("關懷任務清單目前無法取得權威結果。");
    }

    /// <summary>檢查結構及交易 owner 缺口後拒絕結果提交，避免以呼叫端快照授權或造成不明結果。</summary>
    /// <param name="actor">F6 驗證後的本次操作者。</param>
    /// <param name="decision">封閉結果碼、正式任務、版次及由伺服器產生的原操作鍵。</param>
    /// <param name="ct">原 HTTP 取消訊號。</param>
    /// <returns>權威與 CAS owner 核定前不回成功、拒絕或版本衝突等未證實結果。</returns>
    public Task<CareOperationResult> RecordResultAsync(LiffActor actor, CareOperationDecision decision, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty || decision.TaskId == Guid.Empty ||
            decision.Version <= 0 || decision.OperationId == Guid.Empty ||
            decision.Code is < CareResultCode.Contacted or > CareResultCode.Other)
            throw new ArgumentException("關懷結果指令缺少正式識別或封閉結果碼。", nameof(decision));

        ThrowIfUnavailable(nameof(RecordResultAsync), ct);
        throw new InvalidOperationException("關懷結果目前無法取得權威交易結果。");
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
        return ct => D365CareSchemaCapability.Read(manager, organizationId, ct);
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
