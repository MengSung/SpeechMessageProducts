/*
檔案整體說明
目的與定位：G2-4 固定 goodshepherd20 的 D365 adapter candidate，集中實作規劃、授權、日額度與 F5 介面邊界。
主要功能與流程：各操作先驗證純值範圍，再借用唯一 metadata gate 核對 Contact 與 new_greetinglog 已發布形狀；
即使現有欄位 gate 通過，缺少個人偏好、教會政策、同意、角色／Channel 綁定、原子日額度與 F5 原鍵 owner 時，
仍於任何業務資料列查詢／寫入或 LINE 呼叫前 fail closed。Host 可解析四個介面，但不因此啟用 Greeting F4。
使用邊界與維護：僅保存固定部署、Dataverse manager 與無狀態唯讀 gate 委派，不保留 Contact、政策、卡片、claim、
LINE ID、token、SDK service 或 lease。metadata lease 由共用 helper 在同步 SDK 返回時確定釋放；沒有 cache、timer 或工作。
此 candidate 明確不執行年意圖／額度交易與 F5，直到欄位及正式權威接點均已驗證；未知結果不能改鍵或視為失敗。
合成測試只驗組織隔離及缺權威在資料列 I/O 前拒絕，非 D365 發布讀回、原子性或 LiveGS2 驗收。
*/
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Greeting;

/// <summary>固定 goodshepherd20 的 fail-closed Greeting adapter candidate；不持久化業務資料或呼叫 F5。</summary>
internal sealed class D365GreetingAdapterCandidate : IGreetingPlanAuthority, IGreetingAuthority,
    IGreetingCapStore, IGreetingDelivery
{
    private static readonly IReadOnlyList<string> RuntimeBlockers = Array.AsReadOnly(new[]
    {
        "正式祝福權威與原子 D365／F5 交易尚未實作",
        "Contact 偏好、教會政策、同意、角色／Channel 綁定及核定卡片權威尚未讀回",
        "年度原意圖、跨程序日額度 CAS 與 F5 同鍵送出／對帳 owner 尚未就緒"
    });

    private readonly Func<CancellationToken, GreetingSchemaReadiness> readCapability;

    /// <summary>以固定服務端組態建立唯一測試組織 adapter。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，僅供唯讀 metadata gate 借用短期 lease。</param>
    /// <param name="deployment">啟動時固定的產品及組織設定。</param>
    public D365GreetingAdapterCandidate(IDataverseConnectionManager manager, SchedulingOptions deployment)
        : this(CreateCapabilityReader(manager, deployment), ValidateDeployment(deployment))
    {
    }

    /// <summary>建立可注入合成 metadata gate 的測試實例，不連線 D365 或保留每次工作狀態。</summary>
    /// <param name="readCapability">只回傳已發布結構能力與固定 blocker 的唯讀合成 gate。</param>
    /// <param name="organizationId">必須等於固定 goodshepherd20 組織。</param>
    internal D365GreetingAdapterCandidate(Func<CancellationToken, GreetingSchemaReadiness> readCapability,
        Guid organizationId)
    {
        this.readCapability = readCapability ?? throw new ArgumentNullException(nameof(readCapability));
        if (organizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("祝福 adapter 僅允許固定 goodshepherd20 組織。");
        OrganizationId = organizationId;
    }

    /// <summary>固定部署組織，不能由 F4 payload 或 LIFF request 指定。</summary>
    internal Guid OrganizationId { get; }

    /// <summary>檢查頁面範圍與上限後拒絕 Contact 分頁，避免尚未核定的 policy 被當成空結果。</summary>
    Task<GreetingPlanPage?> IGreetingPlanAuthority.ReadPageAsync(GreetingScope scope,
        DateTimeOffset scheduledUtc, Guid afterContactId, int maximumRows, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(scope);
        if (scheduledUtc.Offset != TimeSpan.Zero || maximumRows is < 1 or > 500)
            throw new ArgumentException("祝福規劃工作時點或分頁上限無效。", nameof(scheduledUtc));

        ThrowIfUnavailable(nameof(IGreetingPlanAuthority.ReadPageAsync), ct);
        throw new InvalidOperationException("祝福 Contact 頁面目前沒有權威讀回結果。");
    }

    /// <summary>拒絕對單一候選產生授權投影；缺政策時不能把 unknown 變成未同意或查無。</summary>
    Task<GreetingAuthorization?> IGreetingAuthority.ReadAsync(GreetingScheduleCandidate candidate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(candidate.Scope);
        if (candidate.ContactId == Guid.Empty || candidate.DateVersion == Guid.Empty ||
            candidate.Kind is not (GreetingEventKind.Birthday or GreetingEventKind.WeddingAnniversary) ||
            candidate.RunAtUtc.Offset != TimeSpan.Zero || string.IsNullOrWhiteSpace(candidate.BusinessKey) ||
            candidate.BusinessKey.Length > 64)
            throw new ArgumentException("祝福候選缺少正式識別或原排程範圍。", nameof(candidate));

        ThrowIfUnavailable(nameof(IGreetingAuthority.ReadAsync), ct);
        throw new InvalidOperationException("祝福授權目前沒有權威讀回結果。");
    }

    /// <summary>以原年意圖查詢；成功查無須由正式資料 owner 證明，目前保持 unknown 並拒絕。</summary>
    Task<GreetingReservation?> IGreetingCapStore.ReadAsync(GreetingIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateIntent(intent);
        ThrowIfUnavailable(nameof(IGreetingCapStore.ReadAsync), ct);
        throw new InvalidOperationException("祝福原年意圖目前沒有權威讀回結果。");
    }

    /// <summary>拒絕建立年度意圖或保留日額度，避免將兩個持久狀態拆成不可恢復的先後寫入。</summary>
    Task<GreetingReservation> IGreetingCapStore.ReserveAsync(GreetingReserveRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateIntent(request.Intent);
        if (request.LocalDate.Kind != DateTimeKind.Unspecified || request.LocalDate.TimeOfDay != TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(request.CardCode) || request.CardCode.Length > 50 ||
            request.MaximumPerDay is <= 0 || request.PolicyVersion <= 0)
            throw new ArgumentException("祝福保留指令的日期、卡片或政策版次無效。", nameof(request));

        ThrowIfUnavailable(nameof(IGreetingCapStore.ReserveAsync), ct);
        throw new InvalidOperationException("祝福年度意圖與當日日額度目前沒有同交易 owner。");
    }

    /// <summary>不接受分離完成 claim；未知傳輸或明確結論均須與年意圖及日槽原子提交。</summary>
    Task IGreetingCapStore.CompleteAsync(GreetingClaim claim, GreetingDeliveryOutcome result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateClaim(claim);
        if (result is < GreetingDeliveryOutcome.Unknown or > GreetingDeliveryOutcome.AuthorizationRevoked)
            throw new ArgumentOutOfRangeException(nameof(result));

        ThrowIfUnavailable(nameof(IGreetingCapStore.CompleteAsync), ct);
        throw new InvalidOperationException("祝福 claim 終態與額度目前沒有同交易 owner。");
    }

    /// <summary>不送 LINE；送前政策、綁定與原 F5 claim 尚未有可重驗的部署 owner。</summary>
    Task<GreetingDeliveryOutcome> IGreetingDelivery.SendAuthorizedAsync(GreetingDeliveryCommand command,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateClaim(command.Claim);
        if (command.PolicyVersion <= 0 || command.Schedule.ContactId != command.Claim.Intent.ContactId ||
            command.Schedule.Scope != command.Claim.Intent.Scope || command.Schedule.Kind != command.Claim.Intent.Kind ||
            command.Schedule.OccurrenceDate.Year != command.Claim.Intent.Year)
            throw new ArgumentException("祝福 F5 指令與原年意圖不符。", nameof(command));

        ThrowIfUnavailable(nameof(IGreetingDelivery.SendAuthorizedAsync), ct);
        throw new InvalidOperationException("祝福 F5 原鍵派送 owner 尚未就緒。");
    }

    /// <summary>只可沿原年意圖查回 F5；本 adapter 不會以新鍵重送。</summary>
    Task<GreetingDeliveryOutcome> IGreetingDelivery.ReconcileAsync(GreetingClaim claim, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateClaim(claim);
        ThrowIfUnavailable(nameof(IGreetingDelivery.ReconcileAsync), ct);
        throw new InvalidOperationException("祝福 F5 原鍵目前沒有權威對帳 owner。");
    }

    /// <summary>查唯讀結構並合併固定執行期缺項；絕不將 capability 通過解讀成資料權限或資料存在。</summary>
    private void ThrowIfUnavailable(string operation, CancellationToken ct)
    {
        var readiness = readCapability(ct);
        ct.ThrowIfCancellationRequested();
        var blockers = readiness.Blockers.Concat(RuntimeBlockers).Distinct(StringComparer.Ordinal).ToArray();
        throw new D365GreetingAdapterUnavailableException(operation, blockers);
    }

    /// <summary>驗證固定組織與教會識別，不把 caller payload 當作組織權威。</summary>
    private void ValidateScope(GreetingScope scope)
    {
        if (scope.OrganizationId != OrganizationId || scope.ChurchId == Guid.Empty)
            throw new ArgumentException("祝福資料範圍不屬於固定組織或缺少教會。", nameof(scope));
    }

    /// <summary>驗證唯一年度業務鍵可確定導出，且年月範圍有效。</summary>
    private void ValidateIntent(GreetingIntent intent)
    {
        ValidateScope(intent.Scope);
        _ = intent.GetRetryKey();
    }

    /// <summary>驗證原 claim 的識別、年鍵與卡片欄位完整，拒絕重建或替換 claim。</summary>
    private void ValidateClaim(GreetingClaim claim)
    {
        ValidateIntent(claim.Intent);
        if (claim.ReservationId == Guid.Empty || claim.LocalDate.Kind != DateTimeKind.Unspecified ||
            claim.LocalDate.TimeOfDay != TimeSpan.Zero || claim.LocalDate.Year != claim.Intent.Year ||
            string.IsNullOrWhiteSpace(claim.CardCode) || claim.CardCode.Length > 50)
            throw new ArgumentException("祝福原 claim 欄位不完整。", nameof(claim));
    }

    /// <summary>建立每次唯讀 metadata gate 的 closure，不捕捉 request 狀態或 lease。</summary>
    private static Func<CancellationToken, GreetingSchemaReadiness> CreateCapabilityReader(
        IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(manager);
        var organizationId = ValidateDeployment(deployment);
        return ct => D365GreetingSchemaCapability.Read(manager, organizationId, ct);
    }

    /// <summary>只接受啟動時固定的 GoodShepherd2 goodshepherd20 測試部署。</summary>
    private static Guid ValidateDeployment(SchedulingOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Product != GoodShepherd2Product.Name ||
            value.OrganizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("祝福 adapter 只能使用固定 goodshepherd20 部署。");
        return value.OrganizationId;
    }
}

/// <summary>Greeting D365 candidate 的固定 fail-closed 結果，不包含 Contact、claim 或 SDK 例外本文。</summary>
internal sealed class D365GreetingAdapterUnavailableException(string operation, IEnumerable<string> blockers)
    : InvalidOperationException($"Greeting D365 {operation} 已 fail closed：{string.Join("；", blockers)}")
{
    /// <summary>固定介面操作名稱。</summary>
    internal string Operation { get; } = operation;

    /// <summary>不含個人識別與資料列內容的不可變阻斷清單。</summary>
    internal IReadOnlyList<string> Blockers { get; } = Array.AsReadOnly(blockers.ToArray());
}
