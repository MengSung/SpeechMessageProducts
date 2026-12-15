/*
 * 檔案整體說明
 * 目的與定位：G4-2 將已入帳的轉正工作連到宮格換版權威，保留試用版直到正式版核對成功。
 * 主要流程：在固定測試組織讀回帳戶、名額、扣款終態及原排程，按操作與世代雙鍵識別換版。
 * 權威只讀選定同一 Channel 的兩個正式主鍵後，以同交易建立換版及遞增排程欄標；失效接手沿用原鍵。
 * 每階段再次核對租約，經權威確認才以原版本交易推進。回覆遺失只准按原操作復查，不自行補送。
 * 使用邊界與維護：外部授權由 Host 注入，未配置即拒絕，不能挪用品牌換版命令。資料庫租約由外層
 * 同步委派確定歸還後才等待外部權威，沒有常駐工作、憑證或跨租戶快取。取消與失敗由 Core 接手。
 * 離線測試核對階段次序、失效欄標、跨教會防護及交易競爭，不代表已實測 LINE 或 D365。
 */
using System.Globalization;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>經轉正資料端確認的原操作與配發。只供權威核對，不能單靠此值授予外部寫入權。</summary>
internal sealed record TrialMenuBinding(LifecycleScope Scope, Guid SlotId, Guid ChannelId, long Generation, Guid OperationId);

/// <summary>
/// Host 的轉正專用宮格授權。實作須在 Channel 閘門內重驗當前世代、持久欄標與期限，依原操作冪等續作，
/// 承擔外部預算、逾時、取消與資源釋放。一般品牌換版並未驗證試用操作，不能直接代用。
/// </summary>
internal interface ITrialMenuDestinationAuthority
{
    /// <summary>唯讀確認容量、試用版及可用的正式整組宮格，回傳兩版的穩定代表列主鍵，缺件須拒絕。</summary>
    Task<(Guid Original, Guid Destination)> ResolveAsync(TrialMenuBinding binding, CancellationToken cancellationToken);

    /// <summary>重驗兩版歸屬後連結並讀回全部 alias 與會員。只有完整核對才回真，延期回假，失敗拋出。</summary>
    Task<bool> LinkAndVerifyAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken);

    /// <summary>重驗已核對階段、正式版及原版零繫結，確認原版清理及容量轉帳才回真。延期保留原意圖。</summary>
    Task<bool> RetireOriginalAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken);
}

/// <summary>資料端只保存權威已確認的階段。占用及工作由原世代的交易建立，不從呼叫者重建。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    private readonly ITrialMenuDestinationAuthority? trialMenus;
    private const int MenuJobKind = 100000008;
    private const int MenuPrepared = 100000000;
    private const int MenuVerified = 100000002;
    private const int MenuRetired = 100000003;

    /// <summary>當次租約內的交易輸入，不將 SDK 列帶出同步操作。</summary>
    private sealed record MenuRows(TrialMenuBinding Binding, Entity Account, Entity Slot, Entity Claim, Entity Job,
        Entity? Swap, TrialMenuSwapPlan? Plan, int Stage, long Fence);

    /// <summary>已完成工作只讀回終態。其他工作先由權威讀取兩版，再比對同一操作及名額，以版本交易取得一分鐘租約。</summary>
    public async Task<TrialMenuSwapClaim> PrepareDestinationAsync(LifecycleScope scope, Guid trialId,
        CancellationToken cancellationToken)
    {
        var current = WithPublishedContract(scope, sdk =>
        {
            var rows = ReadMenuRows(sdk, scope, trialId, cancellationToken);
            return (rows.Binding, rows.Stage, rows.Plan, rows.Fence);
        }, cancellationToken, requireTrialJobs: true);
        if (current.Stage == MenuRetired) return new(TrialLifecycleOutcome.AlreadyApplied);
        if (current.Plan?.LeaseExpiresAtUtc > DateTimeOffset.UtcNow) return new(TrialLifecycleOutcome.Processing);
        var authority = trialMenus ?? throw new D365TrialLifecycleContractException();
        var pair = await authority.ResolveAsync(current.Binding, cancellationToken).ConfigureAwait(false);
        if (pair.Original == Guid.Empty || pair.Destination == Guid.Empty || pair.Original == pair.Destination)
            throw new D365TrialLifecycleContractException();

        return WithPublishedContract(scope, sdk =>
        {
            var rows = ReadMenuRows(sdk, scope, trialId, cancellationToken);
            if (rows.Binding != current.Binding || rows.Plan != current.Plan || rows.Stage != current.Stage ||
                rows.Fence != current.Fence || rows.Fence == long.MaxValue ||
                (rows.Plan != null && (rows.Plan.TrialMenuSetId != pair.Original || rows.Plan.ActiveMenuSetId != pair.Destination)))
                throw new D365TrialLifecycleContractException();
            RequireMenuOwner(sdk, rows.Binding, pair.Original, cancellationToken);
            RequireMenuOwner(sdk, rows.Binding, pair.Destination, cancellationToken);
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var plan = new TrialMenuSwapPlan(scope, trialId, rows.Slot.Id, rows.Binding.ChannelId,
                rows.Swap?.Id ?? Guid.NewGuid(), pair.Original, pair.Destination)
            {
                Generation = rows.Binding.Generation, OperationId = rows.Binding.OperationId,
                Fence = rows.Fence + 1, LeaseExpiresAtUtc = now.AddMinutes(1)
            };
            var requests = new OrganizationRequestCollection();
            var job = GuardMenuRows(requests, rows);
            job["new_jobstatus"] = new OptionSetValue(100000001);
            Entity swap;
            if (rows.Swap == null)
            {
                swap = new Entity(MenuSwap, plan.SwapId)
                {
                    ["new_name"] = plan.OperationId.ToString("D"), ["new_operationid"] = plan.OperationId.ToString("D"),
                    ["new_tenantid"] = rows.Account.ToEntityReference(), ["new_trialid"] = rows.Account.ToEntityReference(),
                    ["new_generation"] = plan.Generation.ToString("D19", CultureInfo.InvariantCulture),
                    ["new_originalchannelid"] = new EntityReference(LineChannel, plan.ChannelId),
                    ["new_targetchannelid"] = new EntityReference(LineChannel, plan.ChannelId),
                    ["new_originalmenusetid"] = new EntityReference(MenuSet, pair.Original),
                    ["new_targetmenusetid"] = new EntityReference(MenuSet, pair.Destination),
                    ["new_swapstatus"] = new OptionSetValue(MenuPrepared), ["new_preparedon"] = now.UtcDateTime
                };
                requests.Add(new CreateRequest { Target = swap });
            }
            else swap = AddGuard(requests, rows.Swap, "new_swapstatus");
            swap["new_fence"] = job["new_fence"] = plan.Fence.ToString("D19", CultureInfo.InvariantCulture);
            swap["new_leaseexpireson"] = job["new_leaseexpireson"] = plan.LeaseExpiresAtUtc.UtcDateTime;
            CommitMenu(sdk, requests, plan, cancellationToken);
            return new TrialMenuSwapClaim(TrialLifecycleOutcome.Processing, plan);
        }, cancellationToken, requireTrialJobs: true);
    }

    /// <summary>任何未確認的連結都不推進階段，已核對的同一租約可重播並進入退役前的獨立驗證。</summary>
    public Task<TrialLifecycleOutcome> LinkAndVerifyAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken) =>
        AdvanceMenuAsync(plan, false, cancellationToken);

    /// <summary>只允許同一已核對目的地的工作執行清理，完成時將原工作與換版同交易封存。</summary>
    public Task<TrialLifecycleOutcome> RetireOriginalAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken) =>
        AdvanceMenuAsync(plan, true, cancellationToken);

    /// <summary>外部 I/O 前後分別取得新鮮短租約。即使外部已成功，舊欄標也不能代替接手者提交。</summary>
    private async Task<TrialLifecycleOutcome> AdvanceMenuAsync(TrialMenuSwapPlan plan, bool retire, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(plan);
        var stage = WithPublishedContract(plan.Scope, sdk => CheckMenuPlan(sdk, plan, ct).Stage, ct, requireTrialJobs: true);
        if (stage == MenuRetired || (!retire && stage == MenuVerified)) return TrialLifecycleOutcome.AlreadyApplied;
        if (retire && stage != MenuVerified) throw new D365TrialLifecycleContractException();
        var authority = trialMenus ?? throw new D365TrialLifecycleContractException();
        bool confirmed = retire
            ? await authority.RetireOriginalAsync(plan, ct).ConfigureAwait(false)
            : await authority.LinkAndVerifyAsync(plan, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!confirmed) return TrialLifecycleOutcome.Processing;

        return WithPublishedContract(plan.Scope, sdk =>
        {
            var rows = CheckMenuPlan(sdk, plan, ct);
            if (rows.Stage != stage) throw new D365TrialLifecycleContractException();
            var requests = new OrganizationRequestCollection();
            var job = GuardMenuRows(requests, rows);
            var swap = AddGuard(requests, rows.Swap!, "new_swapstatus");
            swap["new_swapstatus"] = new OptionSetValue(retire ? MenuRetired : MenuVerified);
            if (retire)
            {
                swap["new_retiredon"] = DateTime.UtcNow;
                job["new_jobstatus"] = new OptionSetValue(100000002);
                job["new_leaseexpireson"] = null;
            }
            else swap["new_linkedon"] = swap["new_verifiedon"] = DateTime.UtcNow;
            CommitMenu(sdk, requests, plan, ct);
            return TrialLifecycleOutcome.Applied;
        }, ct, requireTrialJobs: true);
    }

    /// <summary>每次外部動作都以持久工作重新產生完整計畫，拒絕同 ID 但不同操作、世代、名額或租約的重播。</summary>
    private static MenuRows CheckMenuPlan(IOrganizationService sdk, TrialMenuSwapPlan plan, CancellationToken ct)
    {
        var rows = ReadMenuRows(sdk, plan.Scope, plan.TrialId, ct);
        if (rows.Plan != plan || plan.LeaseExpiresAtUtc.Offset != TimeSpan.Zero ||
            (rows.Stage != MenuRetired && plan.LeaseExpiresAtUtc <= DateTimeOffset.UtcNow))
            throw new D365TrialLifecycleContractException();
        return rows;
    }

    /// <summary>原帳戶與名額皆以 CAS 參與工作交易，避免讀回後發生轉租、停用或扣款狀態改變。</summary>
    private static Entity GuardMenuRows(OrganizationRequestCollection requests, MenuRows rows)
    {
        AddGuard(requests, rows.Account, TrialGeneration);
        AddGuard(requests, rows.Slot, "new_slotstatus");
        AddGuard(requests, rows.Claim, "new_claimstatus");
        return AddGuard(requests, rows.Job, "new_jobstatus");
    }

    /// <summary>取消或逾時不在本次租約補送。由下一次原鍵讀回判定交易是否已完成。</summary>
    private static void CommitMenu(IOrganizationService sdk, OrganizationRequestCollection requests,
        TrialMenuSwapPlan plan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (plan.LeaseExpiresAtUtc <= DateTimeOffset.UtcNow ||
            sdk.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                is not ExecuteTransactionResponse) throw new D365TrialLifecycleContractException();
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>權威選出的兩個主鍵仍需各自在 D365 證明同教會及 Channel，禁止使用共用預設。</summary>
    private static void RequireMenuOwner(IOrganizationService sdk, TrialMenuBinding binding, Guid id, CancellationToken ct)
    {
        var row = sdk.Retrieve(MenuSet, id, new ColumnSet("new_tenantid", "new_channelid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (row.LogicalName != MenuSet || row.Id != id || !Links(row, "new_tenantid", "account", binding.Scope.TenantId) ||
            !Links(row, "new_channelid", LineChannel, binding.ChannelId) || row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new D365TrialLifecycleContractException();
    }

    /// <summary>只允許同教會已入帳試用或轉正、有效配發及當期工作。換版與排程的欄標、期限、終態須成對一致。</summary>
    private static MenuRows ReadMenuRows(IOrganizationService sdk, LifecycleScope scope, Guid tenant, CancellationToken ct)
    {
        if (tenant != scope.TenantId) throw new D365TrialLifecycleContractException();
        var account = sdk.Retrieve("account", tenant, new ColumnSet("new_product", "new_istenant", "new_istesttenant",
            TrialGeneration, "new_lifecyclestatus", "new_channelslot", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (account.LogicalName != "account" || account.Id != tenant || string.IsNullOrWhiteSpace(account.RowVersion) ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value is not (100000002 or 100000003) ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: "new_channelslot" } link ||
            link.Id == Guid.Empty) throw new D365TrialLifecycleContractException();
        var version = account.GetAttributeValue<string>(TrialGeneration);
        long generation = ReadPositiveVersion(version);
        var slot = sdk.Retrieve("new_channelslot", link.Id,
            new ColumnSet("new_tenant", "new_channel", "new_slotstatus", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (slot.LogicalName != "new_channelslot" || slot.Id != link.Id || string.IsNullOrWhiteSpace(slot.RowVersion) ||
            !Links(slot, "new_tenant", "account", tenant) || slot.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            slot.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value != (int)SlotStatus.Allocated ||
            slot.GetAttributeValue<EntityReference>("new_channel") is not { LogicalName: LineChannel } channel ||
            channel.Id == Guid.Empty) throw new D365TrialLifecycleContractException();

        var claim = ReadMenuWork(sdk, TrialClaim, tenant, version, null, ct, "new_claimstatus", "new_action", "new_providerstatus");
        if (claim == null || claim.GetAttributeValue<OptionSetValue>("new_claimstatus")?.Value != 100000002 ||
            claim.GetAttributeValue<OptionSetValue>("new_action")?.Value != 100000000 ||
            claim.GetAttributeValue<string>("new_providerstatus") != "1C400" ||
            !Guid.TryParseExact(claim.GetAttributeValue<string>("new_operationid"), "D", out var operation) ||
            operation == Guid.Empty || !MatchesOperation(claim, tenant, version, operation))
            throw new D365TrialLifecycleContractException();
        var binding = new TrialMenuBinding(scope, slot.Id, channel.Id, generation, operation);
        var job = ReadMenuWork(sdk, TrialJob, tenant, version, operation, ct,
            "new_jobkind", "new_jobkey", "new_jobstatus", "new_dueon");
        if (job == null || job.GetAttributeValue<OptionSetValue>("new_jobkind")?.Value != MenuJobKind ||
            job.GetAttributeValue<string>("new_jobkey") != "trial-menu-swap-" + operation.ToString("D") ||
            ReadUtcInstant(job, "new_dueon") > DateTimeOffset.UtcNow) throw new D365TrialLifecycleContractException();
        var status = job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value;
        long fence = ReadPositiveVersion(job.GetAttributeValue<string>("new_fence"));
        long originalFence = ReadPositiveVersion(claim.GetAttributeValue<string>("new_fence"));
        var swap = ReadMenuWork(sdk, MenuSwap, tenant, version, operation, ct, "new_originalchannelid",
            "new_targetchannelid", "new_originalmenusetid", "new_targetmenusetid", "new_swapstatus",
            "new_preparedon", "new_verifiedon", "new_linkedon", "new_retiredon");
        if (swap == null)
        {
            if (status != 100000000 || fence != originalFence || job.Contains("new_leaseexpireson"))
                throw new D365TrialLifecycleContractException();
            return new(binding, account, slot, claim, job, null, null, MenuPrepared, fence);
        }
        var expiry = ReadUtcInstant(swap, "new_leaseexpireson");
        var stage = swap.GetAttributeValue<OptionSetValue>("new_swapstatus")?.Value;
        var prepared = ReadUtcInstant(swap, "new_preparedon");
        if (stage is not (MenuPrepared or MenuVerified or MenuRetired) || prepared >= expiry ||
            !Links(swap, "new_originalchannelid", LineChannel, channel.Id) ||
            !Links(swap, "new_targetchannelid", LineChannel, channel.Id) ||
            swap.GetAttributeValue<EntityReference>("new_originalmenusetid") is not { LogicalName: MenuSet } source ||
            swap.GetAttributeValue<EntityReference>("new_targetmenusetid") is not { LogicalName: MenuSet } destination ||
            source.Id == Guid.Empty || destination.Id == Guid.Empty || source.Id == destination.Id ||
            fence <= originalFence || ReadPositiveVersion(swap.GetAttributeValue<string>("new_fence")) != fence ||
            (stage == MenuRetired ? status != 100000002 || job.Contains("new_leaseexpireson")
                : status != 100000001 || expiry != ReadUtcInstant(job, "new_leaseexpireson")) ||
            (stage == MenuPrepared ? swap.Contains("new_verifiedon") || swap.Contains("new_linkedon")
                : ReadUtcInstant(swap, "new_linkedon") < prepared || ReadUtcInstant(swap, "new_verifiedon") < ReadUtcInstant(swap, "new_linkedon")) ||
            (stage == MenuRetired ? ReadUtcInstant(swap, "new_retiredon") < ReadUtcInstant(swap, "new_verifiedon")
                : swap.Contains("new_retiredon")))
            throw new D365TrialLifecycleContractException();
        var plan = new TrialMenuSwapPlan(scope, tenant, slot.Id, channel.Id, swap.Id, source.Id, destination.Id)
        {
            OperationId = operation, Generation = generation, Fence = fence, LeaseExpiresAtUtc = expiry
        };
        return new(binding, account, slot, claim, job, swap, plan, stage.Value, fence);
    }

    /// <summary>先以教會限制資料，兩把替代鍵的聯集最多取兩列。任何重複、錯配或失效都拒絕發布。</summary>
    private static Entity? ReadMenuWork(IOrganizationService sdk, string table, Guid tenant, string version,
        Guid? operation, CancellationToken ct, params string[] fields)
    {
        var query = new QueryExpression(table)
        {
            TopCount = 2, ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation",
                "new_operationid", "new_fence", "new_leaseexpireson", "statecode", "versionnumber")
        };
        query.ColumnSet.AddColumns(fields);
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        var either = query.Criteria.AddFilter(LogicalOperator.Or);
        var exact = either.AddFilter(LogicalOperator.And);
        exact.AddCondition("new_trialid", ConditionOperator.Equal, tenant);
        exact.AddCondition("new_generation", ConditionOperator.Equal, version);
        if (table == TrialJob) exact.AddCondition("new_jobkind", ConditionOperator.Equal, MenuJobKind);
        if (operation is Guid op)
        {
            if (table == TrialJob) either.AddCondition("new_jobkey", ConditionOperator.Equal, "trial-menu-swap-" + op.ToString("D"));
            else either.AddCondition("new_operationid", ConditionOperator.Equal, op.ToString("D"));
        }
        ct.ThrowIfCancellationRequested();
        var rows = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is { MoreRecords: false, Entities.Count: 0 }) return null;
        if (rows is not { MoreRecords: false, Entities.Count: 1 } || rows.Entities[0] is not { } row ||
            row.LogicalName != table || string.IsNullOrWhiteSpace(row.RowVersion) ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            (operation.HasValue && !MatchesOperation(row, tenant, version, operation.Value)))
            throw new D365TrialLifecycleContractException();
        return row;
    }
}
