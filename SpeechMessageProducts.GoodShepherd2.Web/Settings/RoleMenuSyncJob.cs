/*
檔案整體說明
目的與定位：G1-6 的 F4 教會宮格同步工作，依持久意圖將已提交的角色異動交給宮格權威執行。
主要功能與流程：角色交易確認後以原事件及教會派送即時工作；同一事件重送沿用 F4 工作鍵。
處理器核對固定產品及組織，查明現行測試 Channel 後以正式會友鍵取指定原事件。既已排入的空本文工作仍可取單批。
逐筆進入同一 Channel 的
F4 閘門，重驗配發與工作版本。只有權威轉接完成實際切換並讀回後，才以原列版本標記完成。
權威轉接在同一閘門以 C-038 判定角色，再使用 C-012 活動版及 G1-4 的單人切換流程。
確認沒有可異動的綁定時不開 LINE 租約，原意圖同樣由工作以版本條件完成。
使用邊界與維護：F4 擁有工作及閘門。D365 短期租約由配發權威借還，外部會友切換在 D365 租約外等待，
本類無背景程序、額外連線、憑證或跨教會快照。取消、延期與供應商結果未明均保留待辦，
下一次仍需查當前角色與配發。合成替身驗證順序及隔離，正式轉接限已配置 G1-4 的部署。
*/
using System.Text.Json;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>在既有 Channel 閘門內重讀當前會友權限、配發及有效宮格，完成並確認一次同步。</summary>
internal interface IRoleMenuSyncSwitch
{
    /// <summary>
    /// 使用正式會友與原事件執行並讀回目前應套用的供應商狀態。遇到權威不足、取消或結果未知須保留原故障。
    /// 回傳前釋放所有借用資源，不重取外層閘門或委派未等待的背景工作。
    /// </summary>
    Task ApplyAndConfirmAsync(JobScope scope, MenuJobChannel channel, Guid contactId, Guid eventId, CancellationToken ct);
}

/// <summary>用同教會即時權威準備單人切換，借用既有 F4 閘門及 G1-4 的 LINE 工作路徑。</summary>
internal sealed class RoleMenuSyncSwitch(MenuJobMemberRoster roster, MenuMemberSwitchOperation memberSwitch,
    IMenuBuildCapacity capacity, IMenuBuildJobOperations operations) : IRoleMenuSyncSwitch
{
    /// <summary>確認綁定與目前角色後讀回活動版。實際變更及供應商讀回由既有工作完整等候並釋放租約。</summary>
    public async Task ApplyAndConfirmAsync(JobScope scope, MenuJobChannel channel, Guid contactId, Guid eventId,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(eventId, Guid.Empty);
        var member = await roster.ReadRoleSyncMemberAsync(scope, channel, contactId, ct).ConfigureAwait(false);
        if (member is null)
            return;

        var decision = memberSwitch.ReadDecision(scope, channel, member, ct);
        var target = await MenuSwitchCapacityTarget.ReadAsync(capacity, scope, channel.Id, decision.Role, ct)
            .ConfigureAwait(false);
        var command = new MenuJobCommand(MenuJobOperation.SwitchMember, channel.Id, eventId, contactId, decision.Role);
        await operations.ExecuteExistingAsync(scope, command, target, ct).ConfigureAwait(false);
    }
}

/// <summary>角色交易返回後使用正式教會及原事件向 F4 派工，借用既有排程器與時鐘，不持有資料租約。</summary>
internal sealed class RoleMenuSyncSchedule(IJobScheduler scheduler, TimeProvider clock)
{
    /// <summary>
    /// 將已確認的事件排入固定產品及組織。僅保存權威會友與事件識別，失敗保留原交易內意圖供續辦。
    /// </summary>
    internal Task EnqueueAsync(Guid organizationId, Guid churchId, Guid contactId, Guid eventId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(organizationId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(churchId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(contactId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(eventId, Guid.Empty);
        var scope = new JobScope(GoodShepherd2Product.Name, organizationId, churchId);
        return scheduler.ScheduleAsync(
            new JobKey(scope.Product, RoleMenuSyncJob.HandlerName, $"{churchId:N}-{eventId:N}"),
            clock.GetUtcNow(), scope, JsonSerializer.Serialize(new { ContactId = contactId, EventId = eventId }), ct);
    }
}

/// <summary>僅在同一個已驗教會範圍處理當次有界批次。</summary>
internal sealed class RoleMenuSyncJob(SchedulingOptions deployment, MenuJobChannelAuthority authority,
    IChannelJobGate gate, IRoleMenuSyncSwitch menuSwitch) : IScheduledJobHandler
{
    /// <summary>即時派工及工作註冊共用的唯一處理器名稱。</summary>
    internal const string HandlerName = "role-menu-sync";

    /// <summary>F4 用來定位此處理器的固定名稱。</summary>
    public string Name => HandlerName;

    /// <summary>逐筆使用短期閘門。F4 延期時立即結束，未處理意圖可由之後的工作重新取得。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.Product != deployment.Product ||
            scope.OrganizationId == Guid.Empty || scope.OrganizationId != deployment.OrganizationId ||
            scope.TenantId is not Guid church || church == Guid.Empty)
            throw InvalidScope();

        var target = ParsePayload(payloadJson);
        var channel = authority.ResolveCurrent(scope, ct) ?? throw InvalidScope();
        var pending = authority.WithCurrentChannel(scope, channel.Id, (service, current, token) =>
        {
            if (current != channel)
                throw InvalidScope();
            if (target is null)
                return RoleMenuSyncIntentStore.ReadPending(service, church, token);
            var intent = RoleMenuSyncIntentStore.ReadPendingEvent(service, church, target.Value.Contact, target.Value.Event, token);
            return intent is null ? [] : new[] { intent };
        }, ct)
            ?? throw InvalidScope();
        foreach (var intent in pending)
        {
            if (!await gate.RunAsync(scope, channel.Id, token => SyncAsync(scope, channel, intent, token), ct).ConfigureAwait(false))
                return;
        }
    }

    /// <summary>限制本文只包含兩個正式識別。空物件僅供舊版已排入的相容工作，其他形態在資料 I/O 前拒絕。</summary>
    private static (Guid Contact, Guid Event)? ParsePayload(string payload)
    {
        if (payload == "{}")
            return null;
        if (payload is null || payload.Length > 128)
            throw InvalidScope();
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 2 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
            !root.TryGetProperty("ContactId", out var contact) || contact.ValueKind != JsonValueKind.String ||
            !contact.TryGetGuid(out var contactId) || contactId == Guid.Empty ||
            !root.TryGetProperty("EventId", out var operation) || operation.ValueKind != JsonValueKind.String ||
            !operation.TryGetGuid(out var eventId) || eventId == Guid.Empty)
            throw InvalidScope();
        return (contactId, eventId);
    }

    /// <summary>
    /// 同一閘門內重讀原意圖，再等待權威切換。完成前重驗配發並以讀到的版本更新，
    /// 即使角色再次異動，也不會把新工作當成本次成功。
    /// </summary>
    private async Task SyncAsync(JobScope scope, MenuJobChannel channel, RoleMenuSyncIntent intent, CancellationToken ct)
    {
        var check = authority.WithCurrentChannel(scope, channel.Id, (service, current, token) =>
            current == channel ? new PendingCheck(RoleMenuSyncIntentStore.IsCurrent(service, intent, token)) : throw InvalidScope(), ct)
            ?? throw InvalidScope();
        if (!check.IsCurrent)
            return;

        await menuSwitch.ApplyAndConfirmAsync(scope, channel, intent.ContactId, intent.EventId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _ = authority.WithCurrentChannel(scope, channel.Id, (service, current, token) =>
        {
            if (current != channel)
                throw InvalidScope();
            RoleMenuSyncIntentStore.Complete(service, intent, token);
            return intent;
        }, ct) ?? throw InvalidScope();
    }

    /// <summary>配發成功時可分辨原意圖是否仍有效，缺配發由外層空值表示。</summary>
    private sealed record PendingCheck(bool IsCurrent);

    /// <summary>固定診斷不回顯資料列、教會或供應商識別。</summary>
    private static InvalidOperationException InvalidScope() => new("無法確認宮格同步工作的教會與 Channel。");
}
