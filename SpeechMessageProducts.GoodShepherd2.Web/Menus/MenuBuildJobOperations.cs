/*
檔案整體說明
目的與定位：將 G1-4 的 F4 建立、換版及清理轉接到好牧人 Host 的權威讀回、圖面與單次 LINE client。
主要功能與流程：由即時租約讀回同組織及教會的 Channel，僅在正式鍵一致後取得 LINE client。
建立及換版使用當前權威品牌與持久作業版本。換版借用既有會友名單並要求供應商舊引用確認；
獨立清理沿用 C-012 綁定的原作業，歷史查證前後均重驗目前會員與連結，確認該版無引用才可刪除。
使用邊界與維護：固定產品、教會及 Channel 由 D365 核對，工作提示只能比對。沒有快取、背景程序
或跨工作憑證。只有開啟成功才把 LINE 租約交給工作；失敗立即歸還，工作完成在閘門內排空並釋放。
單人切換先逐筆重驗 Contact 及教會選擇。切到教會宮格時從 C-012 活動版核對 D365 整組，通過後才借 LINE 租約。
下游重驗即時角色，只有角色與已核對目標相符才掛載。Channel 共用宮格及解除由下游另行讀回權威歸屬。
供應商轉接須提供固定測試部署的短租約及歷史查證，不能以空結果代替。
*/
using Line.Messaging;
using Microsoft.Extensions.Options;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>從已驗證的同教會 Channel 借用供應商 client，掌握關閉及舊引用查證能力。</summary>
internal interface IMenuJobLineLease : IAsyncDisposable
{
    /// <summary>短租約對應的正式 Channel，開啟後須比對權威投影。</summary>
    MenuJobChannel Channel { get; }
    /// <summary>租約內穩定的同一 client，借用到工作排空為止，由租約唯一處置。</summary>
    ILineMessagingClient Client { get; }
    /// <summary>僅可處理已驗證的原版本目標。無法證實全部已解除時必須失敗。</summary>
    Task ConfirmNoReferencesAsync(Guid originalOperation, IReadOnlySet<string> ids, CancellationToken ct);
}

/// <summary>由 Host 擁有的短期 LINE client 工廠。正式實作只接受核定的 F3 憑證來源。</summary>
internal interface IMenuJobLineLeaseFactory
{
    /// <summary>驗證同產品、組織、教會與 Channel 後借出一個獨立的有界 owner。</summary>
    Task<IMenuJobLineLease> OpenAsync(JobScope scope, MenuJobChannel channel, CancellationToken ct);
}

/// <summary>由 Host 的單人切換操作重新讀取正式 Contact、教會選擇、角色與可用版本。</summary>
internal interface IMenuMemberSwitchOperation
{
    /// <summary>只對權威投影的 LINE 主體操作。寫入前再核對有效角色與版本，停用解除前還須確認連結屬於同教會。</summary>
    Task ExecuteAsync(JobScope scope, MenuJobChannel channel, MenuJobCommand command, MenuJobSwitchMember member,
        string? tenantMenuId, ILineMessagingClient line, CancellationToken ct);
}

/// <summary>串接開啟會友宮格工作的固定 Host 依賴，每個子作業各自取得並釋放資源。</summary>
internal sealed class MenuBuildJobOperations(MenuJobChannelAuthority authority, MenuLogoJobPreparation preparation,
    MenuJobMemberRoster members, IMenuJobLineLeaseFactory lineFactory, IMenuMemberSwitchOperation memberSwitch,
    IOptions<MenuSetBudgetOptions> budget) : IMenuBuildJobOperations
{
    /// <summary>以權威來源確認現行 Channel，異範圍時回空且不啟動 LINE I/O。</summary>
    public Task<Guid?> ResolveChannelAsync(JobScope scope, MenuJobCommand command, CancellationToken ct)
    {
        var channel = authority.ResolveCurrent(scope, ct);
        return Task.FromResult(channel?.Id == command.ChannelId ? channel?.Id : null);
    }

    /// <summary>讀回已提交的首次品牌，只有整組圖面開啟成功才將租約移交給工作。</summary>
    public async Task<IMenuBuildSession> OpenBuildAsync(JobScope scope, MenuJobCommand command, CancellationToken ct)
    {
        var brand = authority.ReadInitialBrand(scope, command.ChannelId, command.IdempotencyKey, ct)
            ?? throw InvalidScope();
        return await OpenCandidateAsync(scope, brand, NewLedger(scope, brand.Channel, command.IdempotencyKey),
            null, ct).ConfigureAwait(false);
    }

    /// <summary>將 C-012 決定的前版與同意圖的新版串接，使用同一租約完成會友換版及舊引用查證。</summary>
    public async Task<IMenuSwapSession> OpenSwapAsync(JobScope scope, MenuJobCommand command, Guid previousOperationId,
        CancellationToken ct)
    {
        var brand = authority.ReadLogoSwapBrand(scope, command.ChannelId, command.IdempotencyKey, ct)
            ?? throw InvalidScope();
        var previous = NewLedger(scope, brand.Channel, previousOperationId);
        var replacement = NewLedger(scope, brand.Channel, command.IdempotencyKey);
        var snapshot = ((IMenuCleanupLedger)previous).Read(ct);
        var batchSize = budget.Value.BulkLinkBatchSize;
        var build = await OpenCandidateAsync(scope, brand, replacement, (previousOperationId, snapshot), ct)
            .ConfigureAwait(false);
        var line = build.OwnedLine;
        return new MenuSwapSession(build, previousOperationId, command.IdempotencyKey, previous, replacement,
            line.Client, token => members.ReadAsync(scope, brand.Channel, token), batchSize,
            (ids, token) => line.ConfirmNoReferencesAsync(previousOperationId, ids, token));
    }

    /// <summary>清理只開啟由容量帳先選定的原作業，原組完整性與歸屬由清理工作再核對。</summary>
    public async Task<IMenuCleanupSession> OpenCleanupAsync(JobScope scope, MenuJobCommand command, Guid targetOperationId,
        CancellationToken ct)
    {
        var current = RequireChannel(scope, command, ct);
        var ledger = NewLedger(scope, current, targetOperationId);
        var line = await OpenLineAsync(scope, current, ct).ConfigureAwait(false);
        try
        {
            return new MenuCleanupSession(current.Id, scope.TenantId!.Value, targetOperationId, ledger, line.Client,
                (ids, token) => MenuSwapSession.ConfirmUnlinkScopeAsync(line.Client,
                    cancel => members.ReadAsync(scope, current, cancel), ((IMenuCleanupLedger)ledger).VerifyChannel, ids,
                    (older, cancel) => line.ConfirmNoReferencesAsync(targetOperationId, older, cancel), token), ownedLine: line);
        }
        catch (Exception original)
        {
            await ReleaseAfterFailureAsync(line, original).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>先核對單人身分與選擇，才借用經核對的同 Channel client。切換返回後歸還 LINE 租約。</summary>
    public async Task ExecuteExistingAsync(JobScope scope, MenuJobCommand command, MenuSwitchCapacityTarget? target,
        CancellationToken ct)
    {
        if (command.Operation != MenuJobOperation.SwitchMember || command.ContactId is not Guid contactId ||
            contactId == Guid.Empty || command.Role is not { } role || !Enum.IsDefined(role))
            throw InvalidScope();
        var current = RequireChannel(scope, command, ct);
        var member = await members.ReadSwitchMemberAsync(scope, current, contactId, ct).ConfigureAwait(false);
        string? tenantMenuId = null;
        if (role is >= MenuRole.RegistrationReview and <= MenuRole.TrialGroupLeaderAdministration)
        {
            if (!member.Enabled || target is not { OperationId: var active, Quantity: > 0 and <= 12 } version ||
                active == Guid.Empty)
                throw InvalidScope();
            var ledger = (IMenuCleanupLedger)NewLedger(scope, current, active);
            var menus = ledger.Read(ct);
            if (menus.Count != version.Quantity)
                throw InvalidScope();
            // 同版換版也用這個檢查，確保正式 ID 唯一且整組都是就緒狀態。
            _ = MenuBuildSession.ReadVersionAliases(scope.TenantId!.Value, current.Id, (active, menus),
                allowCleanupStates: false);
            var code = MenuBuildSession.RoleCode(role);
            tenantMenuId = menus.SingleOrDefault(menu => menu.RoleCode == code)?.RichMenuId ?? throw InvalidScope();
        }
        await using var line = await OpenLineAsync(scope, current, ct).ConfigureAwait(false);
        await memberSwitch.ExecuteAsync(scope, current, command, member, tenantMenuId, line.Client, ct).ConfigureAwait(false);
    }

    /// <summary>初始化候選前取得獨立 LINE owner，失敗歸還，成功將唯一所有權交給建置工作。</summary>
    private async Task<MenuBuildSession> OpenCandidateAsync(JobScope scope, MenuJobBrand brand, D365MenuBuildLedger ledger,
        (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus)? previous, CancellationToken ct)
    {
        var line = await OpenLineAsync(scope, brand.Channel, ct).ConfigureAwait(false);
        MenuBuildSession? session = null;
        try
        {
            session = await preparation.OpenAsync(brand, budget.Value.PerChurchLimit, ledger, line.Client, previous, ct)
                .ConfigureAwait(false);
            session.AdoptLine(line);
            return session;
        }
        catch (Exception original)
        {
            try
            {
                if (session is not null)
                    await session.DisposeAsync().ConfigureAwait(false);
            }
            finally { await ReleaseAfterFailureAsync(line, original).ConfigureAwait(false); }
            throw;
        }
    }

    /// <summary>租約取得後核對同一公開鍵及正式 Channel，錯誤或取消均在返回前釋放。</summary>
    private async Task<IMenuJobLineLease> OpenLineAsync(JobScope scope, MenuJobChannel channel, CancellationToken ct)
    {
        var line = await lineFactory.OpenAsync(scope, channel, ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (line.Channel != channel)
                throw InvalidScope();
            return line;
        }
        catch (Exception original)
        {
            await ReleaseAfterFailureAsync(line, original).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>同時保留開啟錯誤和釋放錯誤，不以清理錯誤遮掉原始問題。</summary>
    private static async Task ReleaseAfterFailureAsync(IMenuJobLineLease line, Exception original)
    {
        try { await line.DisposeAsync().ConfigureAwait(false); }
        catch (Exception cleanup) { throw new AggregateException("LINE lease failed to open and release.", original, cleanup); }
    }

    /// <summary>所有清理及單人動作重新確認目前教會權威 Channel。</summary>
    private MenuJobChannel RequireChannel(JobScope scope, MenuJobCommand command, CancellationToken ct) =>
        authority.ResolveCurrent(scope, ct) is { } current && current.Id == command.ChannelId
            ? current : throw InvalidScope();

    /// <summary>建立已綁定原作業的資料帳，每次資料存取仍重新借出及驗證租約。</summary>
    private D365MenuBuildLedger NewLedger(JobScope scope, MenuJobChannel channel, Guid operation) =>
        new(authority, scope, channel, operation);

    /// <summary>診斷僅描述權威失配，避免回傳教會或憑證資訊。</summary>
    private static InvalidOperationException InvalidScope() => new("The church menu operation is outside the authorized scope.");
}
