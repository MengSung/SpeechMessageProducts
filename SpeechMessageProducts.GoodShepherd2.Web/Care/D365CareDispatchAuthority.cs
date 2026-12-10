/*
檔案整體說明
目的與定位：G2-3 F5 關懷提示的 D365 派送 authority adapter，負責固定組織與已發布結構 gate，供 Host 組合根核准後註冊。
主要功能與流程：以原 F4 事件及教會範圍作為唯一查詢意圖，先重驗固定 goodshepherd20 部署與 Care schema capability，
再要求正式 outbox、Channel／LIFF 原值及目前角色／LINE 綁定 authority。候選 schema 即使通過，目前也因 outbox 欄位狀態、
原子建立 owner、現行授權查詢及 F5 對帳責任尚未核定而 fail closed，不讀取或修改任何業務資料列。
使用邊界與維護：adapter 只保留部署 manager 與唯讀 gate 委派，不緩存教會、事件、LINE ID、credential 或 SDK lease。
每次 gate 借用一個短期 lease，SDK 返回時確定歸還，取消於同步 SDK 結束後傳遞；沒有新 timer、佇列或工作。
目前未接入 AddLaneB DI；缺少原子 outbox 及收件授權前不可註冊。合成測試可驗證未知狀態不被當作「查無事件」且不派送，不能宣稱 D365 outbox、F5 或正式授權已完成。
*/
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>固定部署的 Care F5 authority adapter；未知或未核定原通知權威時絕不回報查無事件或有效收件者。</summary>
internal sealed class D365CareDispatchAuthority : ICareDispatchAuthority
{
    private static readonly IReadOnlyList<string> AuthorityBlockers = Array.AsReadOnly(new[]
    {
        "尚無已核定的 durable Care outbox 原事件讀取與 F4 重試 owner。",
        "尚無已核定的原 Channel／LIFF、現任關懷角色及唯一 LINE 綁定 authority。"
    });

    private readonly Func<CancellationToken, CareSchemaReadiness> readCapability;

    /// <summary>建立只使用固定 goodshepherd20 部署及共用已發布 metadata gate 的 adapter。</summary>
    public D365CareDispatchAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment)
        : this(CreateCapabilityReader(manager, deployment), ValidateDeployment(deployment))
    {
    }

    /// <summary>建立可注入離線 gate 的內部測試實例。</summary>
    internal D365CareDispatchAuthority(Func<CancellationToken, CareSchemaReadiness> readCapability, Guid organizationId)
    {
        this.readCapability = readCapability ?? throw new ArgumentNullException(nameof(readCapability));
        if (organizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("關懷派送 adapter 只能使用固定 goodshepherd20 組織。");
        OrganizationId = organizationId;
    }

    /// <summary>唯讀 gate 的固定部署組織識別。</summary>
    internal Guid OrganizationId { get; }

    /// <summary>以原事件鍵確認權威結構；未知結果以明確例外保留，絕不偽裝成事件不存在。</summary>
    /// <param name="scope">F4 已驗證的固定組織及教會範圍。</param>
    /// <param name="eventId">原交易建立且重試必須沿用的事件識別。</param>
    /// <param name="ct">原 F4 取消訊號。</param>
    /// <returns>目前沒有核定的 outbox owner，因此不回傳推測的 reservation。</returns>
    public ValueTask<CareDispatchReservation?> ReadReservedAsync(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(scope, eventId);
        ThrowIfUnavailable(nameof(ReadReservedAsync), ct);
        throw new InvalidOperationException("關懷通知原事件目前無法取得權威讀回結果。");
    }

    /// <summary>同輪重新核驗原事件、現任角色及唯一 LINE 綁定；缺權威時不產生派送綁定。</summary>
    /// <param name="reservation">上一階段權威讀回的原事件與原路由快照。</param>
    /// <param name="ct">原 F4 取消訊號。</param>
    /// <returns>目前沒有核定的現任授權 owner，因此不回傳推測的收件者。</returns>
    public ValueTask<CareDispatchBinding?> ResolveCurrentAsync(CareDispatchReservation reservation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (reservation.Scope.OrganizationId != OrganizationId || reservation.Scope.ChurchId == Guid.Empty ||
            reservation.Intent.Id == Guid.Empty || reservation.Intent.TaskId == Guid.Empty ||
            reservation.Intent.Recipient.Scope != reservation.Scope ||
            reservation.Intent.Recipient.ContactId == Guid.Empty)
            throw new ArgumentException("關懷派送原事件缺少固定組織或正式收件範圍。", nameof(reservation));

        ThrowIfUnavailable(nameof(ResolveCurrentAsync), ct);
        throw new InvalidOperationException("關懷通知現行授權目前無法取得權威讀回結果。");
    }

    /// <summary>檢查唯讀發布 schema gate；通過也不能取代尚缺的 outbox 與現行授權 owner。</summary>
    private void ThrowIfUnavailable(string operation, CancellationToken ct)
    {
        var readiness = readCapability(ct);
        ct.ThrowIfCancellationRequested();
        var blockers = readiness.SchemaReady
            ? AuthorityBlockers
            : readiness.Blockers.Concat(AuthorityBlockers).Distinct(StringComparer.Ordinal).ToArray();
        throw new D365CareDispatchAuthorityUnavailableException(operation, blockers);
    }

    /// <summary>拒絕空識別、錯組織或無效教會的原事件查詢。</summary>
    private void ValidateScope(AttendanceScope scope, Guid eventId)
    {
        if (scope.OrganizationId != OrganizationId || scope.ChurchId == Guid.Empty || eventId == Guid.Empty)
            throw new ArgumentException("關懷派送範圍或原事件識別無效。", nameof(scope));
    }

    /// <summary>建立固定 deployment 的共用發布結構 gate，不捕捉呼叫者身分或資料列狀態。</summary>
    private static Func<CancellationToken, CareSchemaReadiness> CreateCapabilityReader(
        IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(manager);
        var organizationId = ValidateDeployment(deployment);
        return ct => D365CareSchemaCapability.Read(manager, organizationId, ct);
    }

    /// <summary>只允許固定產品與 goodshepherd20 組織設定。</summary>
    private static Guid ValidateDeployment(SchedulingOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Product != GoodShepherd2Product.Name ||
            value.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("Care dispatch adapter 只能使用固定 goodshepherd20 部署。");
        return value.OrganizationId;
    }
}

/// <summary>Care dispatch 未能確認原事件或現行授權時的固定 fail-closed 結果。</summary>
/// <param name="operation">固定的 authority 介面操作名稱。</param>
/// <param name="blockers">結構差異與權威 owner 缺件，不包含資料列識別或 LINE 帳號。</param>
internal sealed class D365CareDispatchAuthorityUnavailableException(string operation, IEnumerable<string> blockers)
    : InvalidOperationException($"Care dispatch {operation} 已 fail closed：{string.Join("；", blockers)}")
{
    /// <summary>供離線驗收使用的固定操作名稱。</summary>
    internal string Operation { get; } = operation;

    /// <summary>不含事件內容、收件者或 SDK 例外本文的不可變阻斷摘要。</summary>
    internal IReadOnlyList<string> Blockers { get; } = Array.AsReadOnly(blockers.ToArray());
}
