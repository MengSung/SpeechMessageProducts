/*
檔案整體說明

目的與定位：提供 G1-4 `IMenuSetService` 的線 B Web 實作，將經伺服器授權的建立、換版、單人切換
與清理命令持久排入共用 F4。此檔只建立工作，不直接讀寫 D365、建立 RichMenu、連接 LINE 或修改
Channel 狀態；後續單次 `menu-build` handler 依 payload 從權威來源重建操作。

主要功能與流程：使用固定 GoodShepherd2 產品與排程部署組織，將 Church 放進 `JobScope.TenantId`，
以伺服器冪等鍵組成穩定 `JobKey.BusinessKey`，並把 Channel 與必要 Contact／MenuRole 純值序列化為
小型版本化 JSON。相同 scope 與冪等鍵重試會沿用 F4 工作鍵；不同 scope 搶用同鍵由 F4 ownership
檢查拒絕。成功排入後回傳同一伺服器 operation GUID。

信任邊界與生命週期：Channel、Church、Contact、MenuRole 與 IdempotencyKey 必須由呼叫端在 F6／F8
伺服器授權後建立，純值型別不構成授權。payload 不含 userId、token、Cookie、圖片、HttpContext、
組態或連線，只保留工作重建所需的穩定識別。`IJobScheduler`、Options、SchedulingOptions 與
TimeProvider 均由 Host／DI 擁有，本服務不處置它們；每次呼叫只 await 單一 SQL 排程工作，不留下
背景 task、Session、timer、暫存集合或長存租戶參照。Host 未配置 F4 時不註冊此服務，也不以記憶體
假工作冒稱持久化成功。
*/
#nullable enable
using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>F4 `menu-build` handler 讀取的版本化純值命令；不含使用者識別或供應商憑證。</summary>
/// <param name="Version">payload 契約版本，供未來 handler 變更時拒絕未知格式。</param>
/// <param name="Operation">固定建立、換版、單人切換或清理命令字串。</param>
/// <param name="ChannelId">伺服器核對後的 Channel GUID N 格式。</param>
/// <param name="IdempotencyKey">伺服器作業識別 N 格式，持久預留及外部重試沿用。</param>
/// <param name="ContactId">單人切換時的正式 Contact GUID N 格式，其他命令為 null。</param>
/// <param name="Role">單人切換時伺服器判定的 MenuRole，其他命令為 null。</param>
internal sealed record MenuSetJobPayload(
    int Version,
    string Operation,
    string ChannelId,
    string IdempotencyKey,
    string? ContactId,
    MenuRole? Role);

/// <summary>以 F4 SQL 排程器持久化租戶宮格操作並維持同一業務意圖的冪等工作鍵。</summary>
internal class MenuSetService : IMenuSetService
{
    /// <summary>所有 G1-4 建立／換版／切換／清理工作共用的固定 handler 名稱。</summary>
    internal const string HandlerName = "menu-build";

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);
    private readonly IJobScheduler _scheduler;
    private readonly SchedulingOptions _scheduling;
    private readonly TimeProvider _timeProvider;

    /// <summary>建立 F4 enqueue adapter；所有相依均由同一 Host DI 擁有並借用。</summary>
    /// <param name="scheduler">固定部署的 SQL／Hangfire F4 排程器。</param>
    /// <param name="scheduling">已驗證產品與組織部署快照，不含租戶狀態。</param>
    /// <param name="timeProvider">Host 擁有的 UTC 時間提供者。</param>
    /// <exception cref="ArgumentNullException">任一相依為 null。</exception>
    public MenuSetService(IJobScheduler scheduler, SchedulingOptions scheduling, TimeProvider timeProvider)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _scheduling = scheduling ?? throw new ArgumentNullException(nameof(scheduling));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>以 Channel／教會與伺服器冪等鍵排入完整宮格建立工作。</summary>
    /// <param name="request">由已授權呼叫端建立的 Channel、Church 與冪等識別純值。</param>
    /// <param name="cancellationToken">由目前呼叫端提供並傳遞至 F4 SQL 排程的取消權杖。</param>
    /// <returns>本業務意圖的穩定作業 GUID；重試仍回傳相同識別。</returns>
    public Task<Guid> BuildForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        ScheduleAsync(request, "build", null, null, cancellationToken);

    /// <summary>以同一 scope 與 operation key 排入先建新版再完成使用者換版的持久工作。</summary>
    /// <param name="request">由已授權呼叫端建立的 Channel、Church 與冪等識別純值。</param>
    /// <param name="cancellationToken">由目前呼叫端提供並傳遞至 F4 SQL 排程的取消權杖。</param>
    /// <returns>本業務意圖的穩定作業 GUID；重試仍回傳相同識別。</returns>
    public Task<Guid> SwapForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        ScheduleAsync(request, "swap", null, null, cancellationToken);

    /// <summary>以已由伺服器授權的 Contact GUID 與角色排入單人宮格同步工作。</summary>
    /// <param name="request">包含已核對 Channel、Church、Contact、MenuRole 與冪等識別的純值命令。</param>
    /// <param name="cancellationToken">由目前呼叫端提供並傳遞至 F4 SQL 排程的取消權杖。</param>
    /// <returns>本業務意圖的穩定作業 GUID；重試仍回傳相同識別。</returns>
    public async Task<Guid> SwitchMemberMenuAsync(MenuSetMemberSwitchRequest request,
        CancellationToken cancellationToken)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(request);
#else
        if (request is null) throw new ArgumentNullException(nameof(request));
#endif
        return await ScheduleAsync(new MenuSetOperationRequest(request.ChannelId, request.ChurchId,
            request.IdempotencyKey), "switch-member", request.ContactId, request.MenuRole,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>以 Church scope 排入解除該教會自有 alias／RichMenu 的持久清理工作。</summary>
    /// <param name="request">由已授權呼叫端建立的 Channel、Church 與冪等識別純值。</param>
    /// <param name="cancellationToken">由目前呼叫端提供並傳遞至 F4 SQL 排程的取消權杖。</param>
    /// <returns>本業務意圖的穩定作業 GUID；重試仍回傳相同識別。</returns>
    public Task<Guid> CleanupChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        ScheduleAsync(request, "cleanup", null, null, cancellationToken);

    private async Task<Guid> ScheduleAsync(MenuSetOperationRequest request, string operation,
        Guid? contactId, MenuRole? role, CancellationToken cancellationToken)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(request);
#else
        if (request is null) throw new ArgumentNullException(nameof(request));
#endif
        cancellationToken.ThrowIfCancellationRequested();
        var channelKey = request.ChannelId.ToString("N");
        var businessKey = channelKey + "-" + operation + "-" + request.IdempotencyKey.ToString("N");
        var key = new JobKey(GoodShepherd2Product.Name, HandlerName, businessKey);
        var scope = new JobScope(GoodShepherd2Product.Name, _scheduling.OrganizationId, request.ChurchId);
        var payload = JsonSerializer.Serialize(new MenuSetJobPayload(1, operation,
            channelKey, request.IdempotencyKey.ToString("N"), contactId?.ToString("N"), role), PayloadOptions);
        await _scheduler.ScheduleAsync(key, _timeProvider.GetUtcNow(), scope, payload, cancellationToken)
            .ConfigureAwait(false);
        return request.IdempotencyKey;
    }
}

/// <summary>F4 未部署時的明確拒絕插槽；不回傳作業識別、不保存工作或在記憶體中假裝持久化。</summary>
internal sealed class UnconfiguredMenuSetService : IMenuSetService
{
    /// <summary>取消優先，否則以固定組態錯誤拒絕建立，不留下跨請求狀態。</summary>
    public Task<Guid> BuildForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        Refuse(cancellationToken);

    /// <summary>未配置 F4 時不接受換版，防止服務端沒有可觀察的持久工作 owner。</summary>
    public Task<Guid> SwapForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        Refuse(cancellationToken);

    /// <summary>未配置 F4 時不接受會員切換，不建立不具持久重試／隔離保證的背景工作。</summary>
    public Task<Guid> SwitchMemberMenuAsync(MenuSetMemberSwitchRequest request,
        CancellationToken cancellationToken) => Refuse(cancellationToken);

    /// <summary>未配置 F4 時不接受清理，避免回報未執行的租戶資源移除。</summary>
    public Task<Guid> CleanupChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken) =>
        Refuse(cancellationToken);

    private static Task<Guid> Refuse(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("GoodShepherd2 menu scheduling is not configured.");
    }
}
