/*
檔案整體說明
目的與定位：提供 G1-4 的 F4 宮格工作處理器，將已排入的建立、換版、單人切換及清理命令
轉成單次有界操作。資料存取與 LINE 動作由同一 Host 登錄的權威轉接器提供。
主要功能與流程：先核對固定部署範圍及有界 JSON，再按教會查核權威 Channel。只有工作提示與
權威關聯完全符合，才以該 Channel 進入 F4 閘門。閘門內再次核對關聯，建立時先取得整組
持久容量，再呼叫逐張建置流程。換版先保留暫存、備妥新版、切換並讀回會員，確認舊版清理才轉正；
換版與獨立清理在開啟 session 前先由 C-012 查回或綁定原作業，並以原作業張數核對完整舊版。
單人切到教會宮格時在閘門內讀取唯一可用的活動作業及張數，由 Host 與 D365 的已就緒版核對。
只有確認供應商資源消失才歸還容量。清理命令已綁定空帳或原作業已封存時，可直接結束。
耗盡 UTC 小時額度後沿用 F4 的延期狀態。
信任邊界與生命週期：工作內容含伺服器排入的識別提示，不能授權 Channel 或個人權限。轉接器
執行前必須核對組織、教會、Contact 與目前角色，每次工作保留穩定業務操作 ID 供資料庫冪等。
建立的短命工作資源由 await using 確定釋放，借用的閘門、排程、動作與批次服務由 scoped DI
持有。容量帳的連線與交易由其實作單次持有，已扣額度在取消或延期後保留以供重試。任何例外交 F4
共用告警，不留下背景工作，不寫 D365 結構或直接開啟外部連線。
*/
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>宮格工作支援的固定動作，任意 JSON 字串不能選擇其他執行路徑。</summary>
internal enum MenuJobOperation
{
    /// <summary>完整建立一組教會宮格。</summary>
    Build,
    /// <summary>保留舊版直到完成會員切換及讀回。</summary>
    Swap,
    /// <summary>重新查核後同步單一會友當下適用的宮格。</summary>
    SwitchMember,
    /// <summary>清理由權威狀態確認屬於該教會的資源。</summary>
    Cleanup
}

/// <summary>已解析的單次工作提示，必須與執行期權威資料比對。</summary>
/// <param name="Operation">固定工作種類。</param>
/// <param name="ChannelId">排入工作時的 Channel，執行前需要重新確認。</param>
/// <param name="IdempotencyKey">同一業務意圖重試沿用的伺服器識別。</param>
/// <param name="ContactId">單人同步要重新核對的正式 Contact 主鍵。</param>
/// <param name="Role">排入時的宮格預期角色，不能用作權限證明。</param>
internal readonly record struct MenuJobCommand(MenuJobOperation Operation, Guid ChannelId, Guid IdempotencyKey,
    Guid? ContactId, MenuRole? Role);

/// <summary>在同一 Channel 閘門中由 C-012 讀回的單人切換活動版，與排入的作業識別分開。</summary>
/// <param name="OperationId">目前唯一可用的原建立或換版作業。</param>
/// <param name="Quantity">需由同教會和 Channel 的完整 D365 版本核對的張數。</param>
internal readonly record struct MenuSwitchCapacityTarget(Guid OperationId, int Quantity)
{
    /// <summary>在呼叫端已持有的 Channel 閘門中查回活動版與張數。共用預設的解除流程不借用容量帳。</summary>
    internal static async Task<MenuSwitchCapacityTarget?> ReadAsync(IMenuBuildCapacity capacity, JobScope scope,
        Guid channel, MenuRole? role, CancellationToken ct)
    {
        if (role is not (>= MenuRole.RegistrationReview and <= MenuRole.TrialGroupLeaderAdministration))
            return null;

        var operation = await capacity.ReadSwitchTargetAsync(scope, channel, ct).ConfigureAwait(false);
        if (operation is not Guid active || active == Guid.Empty)
            throw new InvalidOperationException("The active menu operation is unavailable for member switch.");
        var count = await capacity.ReadActiveQuantityAsync(scope, channel, active, ct).ConfigureAwait(false);
        return new MenuSwitchCapacityTarget(active, count);
    }
}

/// <summary>建立候選與其操作資源的單次 owner，在批次成功、延期、取消或例外後釋放。</summary>
internal interface IMenuBuildSession : IMenuBuildRun, IAsyncDisposable
{
    /// <summary>驗證模板與 alias 所有權後備妥的完整候選，供處理器在首次寫入前計算整組容量。</summary>
    MenuSetCandidate Candidate { get; }
}

/// <summary>單次換版的權威工作資源。批次發布只代表備妥新版，會員連結須由明確的換版步驟切換。</summary>
internal interface IMenuSwapSession : IMenuBuildSession
{
    /// <summary>同一教會活動帳中被替換的作業 ID，每次重入仍須核對相同前版。</summary>
    Guid PreviousOperationId { get; }
    /// <summary>依持久候選更新本教會連結，再從權威來源確認會員全數切換。失敗時保留舊版。</summary>
    Task SwitchAndConfirmMembersAsync(int previousQuantity, CancellationToken cancellationToken);
    /// <summary>逐張取得 F4 刪除額度並清理舊版。完整讀回確認後才回 true，速率延期回 false。</summary>
    Task<bool> DeleteAndConfirmPreviousAsync(MenuBuildRateBudget rate, int previousQuantity, CancellationToken cancellationToken);
}

/// <summary>單次清理的權威工作資源，由工作處理器在 Channel 閘門內確定釋放。</summary>
internal interface IMenuCleanupSession : IAsyncDisposable
{
    /// <summary>權威重驗後的目標 Channel。</summary>
    Guid ChannelId { get; }
    /// <summary>權威重驗後的目標教會。</summary>
    Guid ChurchId { get; }
    /// <summary>權威資源帳內要釋放的建立或換版作業 ID，與排入的清理命令 ID 各自獨立。</summary>
    Guid TargetOperationId { get; }
    /// <summary>逐張取得 F4 刪除額度並清理。只在已讀回確認所有目標資源不存在時回 true。</summary>
    Task<bool> DeleteAndConfirmAsync(MenuBuildRateBudget rate, int expectedQuantity, CancellationToken cancellationToken);
}

/// <summary>持久容量帳可回報的既定結果，區分本次無法取得容量的原因。</summary>
internal enum MenuCapacityDecision
{
    /// <summary>整組容量不足，應停止並交由 F4 記錄故障。</summary>
    Exhausted = 0,
    /// <summary>整組容量已入帳，可開始或續跑宮格建立。</summary>
    Reserved = 1,
    /// <summary>作業已開始清理或完成封存，不再執行建立或發布。</summary>
    Retired = 2,
    /// <summary>同一換版已完成新舊版轉帳，可安全結束該次重送。</summary>
    Completed = 3
}

/// <summary>工作處理器借用的持久容量入口，同一作業重試沿用原預留，服務不保存當次工作或租戶狀態。</summary>
internal interface IMenuBuildCapacity
{
    /// <summary>以本次換版作業查回唯一原版，包含暫存與已轉正的重送。成功證明沒有前版才回 null。</summary>
    Task<Guid?> ReadSwapTargetAsync(JobScope scope, Guid channelId, Guid replacementOperationId, CancellationToken cancellationToken);

    /// <summary>在 Channel 閘門內讀取唯一未清理、未換版的活動作業。空值表示無可掛載的版本。</summary>
    Task<Guid?> ReadSwitchTargetAsync(JobScope scope, Guid channelId, CancellationToken cancellationToken);

    /// <summary>持久綁定清理命令與首次原作業，空帳同樣持久化。重送不能改選後來建立的資源。</summary>
    Task<Guid?> BindCleanupTargetAsync(JobScope scope, Guid channelId, Guid cleanupCommand, CancellationToken cancellationToken);

    /// <summary>讀取已綁定活動作業的原張數。缺列或衝突時拒絕，避免從不完整的宮格清單推估容量。</summary>
    Task<int> ReadActiveQuantityAsync(JobScope scope, Guid channelId, Guid operationId, CancellationToken cancellationToken);

    /// <summary>在已重新授權的範圍內原子預留整組張數，並回報耗盡、已預留或終止。</summary>
    Task<MenuCapacityDecision> ReserveForBuildAsync(JobScope scope, Guid channelId, Guid operationId, int quantity,
        CancellationToken cancellationToken);

    /// <summary>以同一次作業保留換版暫存與所需活動增額，辨識已完成轉正及已終止的重送。</summary>
    Task<MenuCapacityDecision> ReserveForSwapAsync(JobScope scope, Guid channelId, Guid previousOperationId,
        Guid replacementOperationId, int quantity, CancellationToken cancellationToken);

    /// <summary>已核對舊版清理後，把新版轉入活動帳並封存原作業。</summary>
    Task<bool> CompleteSwapAfterCleanupAsync(JobScope scope, Guid channelId, Guid previousOperationId,
        Guid replacementOperationId, CancellationToken cancellationToken);

    /// <summary>刪除前檢查活動帳並標記禁止重建，正在被換版使用的目標一律拒絕。</summary>
    Task<MenuCapacityDecision> BeginCleanupAsync(JobScope scope, Guid channelId, Guid operationId,
        CancellationToken cancellationToken);

    /// <summary>完整確認清理後歸還活動容量並封存作業。</summary>
    Task<bool> ReleaseAfterCleanupAsync(JobScope scope, Guid channelId, Guid operationId,
        CancellationToken cancellationToken);
}

/// <summary>產品端的權威資料與 LINE 動作組合，只在測試部署條件和 Gate 均齊備時接入。</summary>
internal interface IMenuBuildJobOperations
{
    /// <summary>以組織及教會正式主鍵重新查核工作要觸及的 Channel，未擁有時回 null。</summary>
    /// <remarks>換 Channel 的教會可能有待清除舊資源，清理只接受權威帳能證明仍屬本教會的 Channel。</remarks>
    Task<Guid?> ResolveChannelAsync(JobScope scope, MenuJobCommand command, CancellationToken cancellationToken);

    /// <summary>在獨占的 Channel 範圍中唯讀準備候選，失敗自行釋放已開啟資源。</summary>
    /// <remarks>只有工作處理器取得持久容量後才會透過 session 進行寫入。重入必須沿用原作業的建立紀錄。</remarks>
    Task<IMenuBuildSession> OpenBuildAsync(JobScope scope, MenuJobCommand command, CancellationToken cancellationToken);

    /// <summary>用 C-012 選定的原版唯讀重建換版工作，不能從其他資料列重選原作業。</summary>
    Task<IMenuSwapSession> OpenSwapAsync(JobScope scope, MenuJobCommand command, Guid previousOperationId,
        CancellationToken cancellationToken);

    /// <summary>以 C-012 已綁定的原作業唯讀開啟清理資源，不能因舊版已移除而改讀新活動版本。</summary>
    Task<IMenuCleanupSession> OpenCleanupAsync(JobScope scope, MenuJobCommand command, Guid targetOperationId,
        CancellationToken cancellationToken);

    /// <summary>在獨占 Channel 範圍執行單人切換，以目前 Contact 的教會與權限為準。</summary>
    Task ExecuteExistingAsync(JobScope scope, MenuJobCommand command, MenuSwitchCapacityTarget? target,
        CancellationToken cancellationToken);
}

/// <summary>在重新授權及 F4 Channel 閘門下，執行固定的宮格工作並遵守 F4 延期。</summary>
/// <param name="deployment">本 Host 固定部署快照，借用讀取組織身分。</param>
/// <param name="gate">F4 scoped 跨程序 Channel 閘門。</param>
/// <param name="batch">既有建立與續跑規則，借用本次 F4 預算。</param>
/// <param name="operations">Host 登錄的權威範圍及宮格動作轉接器。</param>
/// <param name="capacity">固定部署的持久容量帳，先於逐張建立和發布使用。</param>
/// <param name="rate">同一 F4 scope 的刪除額度入口，由短命清理工作逐張借用。</param>
internal sealed class MenuBuildJobs(SchedulingOptions deployment, IChannelJobGate gate, MenuBuildBatch batch,
    IMenuBuildJobOperations operations, IMenuBuildCapacity capacity, MenuBuildRateBudget rate) : IScheduledJobHandler
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 2
    };

    /// <summary>F4 唯一的宮格工作名稱，與 enqueue 使用同一常數。</summary>
    public string Name => MenuSetService.HandlerName;

    /// <summary>從固定部署及教會資料重驗 Channel 後在 F4 閘門內執行一次持久工作。</summary>
    /// <remarks>任何不相符會在取得閘門或 LINE 呼叫前拒絕。進入閘門後再次核對，避免等待期間的變更。</remarks>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.Product != deployment.Product ||
            scope.OrganizationId != deployment.OrganizationId || !scope.TenantId.HasValue ||
            scope.TenantId.Value == Guid.Empty)
            throw new InvalidOperationException("The menu job is outside the configured church scope.");

        var command = ReadCommand(payloadJson);
        var channel = await VerifyChannelAsync(scope, command, ct).ConfigureAwait(false);
        await gate.RunAsync(scope, channel, async gateToken =>
        {
            await VerifyChannelAsync(scope, command, gateToken).ConfigureAwait(false);
            if (command.Operation == MenuJobOperation.Build)
            {
                await using var session = await operations.OpenBuildAsync(scope, command, gateToken)
                    .ConfigureAwait(false);
                var candidate = VerifyCandidate(session, channel, scope.TenantId.Value);

                var decision = await capacity.ReserveForBuildAsync(scope, channel, command.IdempotencyKey,
                    candidate.Entries.Count, gateToken).ConfigureAwait(false);
                if (decision == MenuCapacityDecision.Retired)
                    return;
                if (decision != MenuCapacityDecision.Reserved)
                    throw new InvalidOperationException("The menu job cannot reserve capacity for the full candidate.");

                // 速率預算已由 F4 記錄延期，離開回呼以便釋放 Channel 並由 dispatcher 重排。
                await batch.RunAsync(candidate, session, gateToken).ConfigureAwait(false);
            }
            else if (command.Operation == MenuJobOperation.Swap)
            {
                await SwapAsync(scope, command, channel, gateToken).ConfigureAwait(false);
            }
            else if (command.Operation == MenuJobOperation.Cleanup)
            {
                await CleanupAsync(scope, command, channel, gateToken).ConfigureAwait(false);
            }
            else
            {
                var target = await MenuSwitchCapacityTarget.ReadAsync(capacity, scope, channel, command.Role, gateToken)
                    .ConfigureAwait(false);
                await operations.ExecuteExistingAsync(scope, command, target, gateToken).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
    }

    /// <summary>暫存後依序建新版、切換確認、刪舊版及轉正。任何失敗保留可續跑的持久帳。</summary>
    private async Task SwapAsync(JobScope scope, MenuJobCommand command, Guid channel, CancellationToken ct)
    {
        var target = await capacity.ReadSwapTargetAsync(scope, channel, command.IdempotencyKey, ct).ConfigureAwait(false);
        if (target is not { } previous || previous == Guid.Empty || previous == command.IdempotencyKey)
            throw new InvalidOperationException("The previous menu operation is missing or invalid.");

        await using var session = await operations.OpenSwapAsync(scope, command, previous, ct).ConfigureAwait(false);
        var candidate = VerifyCandidate(session, channel, scope.TenantId!.Value);
        if (session.PreviousOperationId != previous)
            throw new InvalidOperationException("The menu swap session does not match the capacity target.");

        var decision = await capacity.ReserveForSwapAsync(scope, channel, previous, command.IdempotencyKey,
            candidate.Entries.Count, ct).ConfigureAwait(false);
        if (decision is MenuCapacityDecision.Completed or MenuCapacityDecision.Retired)
            return;
        if (decision != MenuCapacityDecision.Reserved)
            throw new InvalidOperationException("The menu job cannot reserve capacity for the replacement.");

        var previousQuantity = await capacity.ReadActiveQuantityAsync(scope, channel, previous, ct).ConfigureAwait(false);
        if (!await batch.RunAsync(candidate, session, ct).ConfigureAwait(false))
            return;
        ct.ThrowIfCancellationRequested();
        await session.SwitchAndConfirmMembersAsync(previousQuantity, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!await session.DeleteAndConfirmPreviousAsync(rate, previousQuantity, ct).ConfigureAwait(false))
            return;
        ct.ThrowIfCancellationRequested();
        if (!await capacity.CompleteSwapAfterCleanupAsync(scope, channel, previous, command.IdempotencyKey, ct)
                .ConfigureAwait(false))
            throw new InvalidOperationException("The verified menu swap could not be committed to the capacity ledger.");
    }

    /// <summary>刪除前確認目標的活動帳，F4 延期時保留容量。完整讀回才歸還並封存。</summary>
    private async Task CleanupAsync(JobScope scope, MenuJobCommand command, Guid channel, CancellationToken ct)
    {
        var bound = await capacity.BindCleanupTargetAsync(scope, channel, command.IdempotencyKey, ct).ConfigureAwait(false);
        if (bound is not { } target)
            return;
        if (target == Guid.Empty || target == command.IdempotencyKey)
            throw new InvalidOperationException("The bound menu cleanup operation is invalid.");

        var decision = await capacity.BeginCleanupAsync(scope, channel, target, ct).ConfigureAwait(false);
        if (decision == MenuCapacityDecision.Retired)
            return;
        if (decision != MenuCapacityDecision.Reserved)
            throw new InvalidOperationException("The menu cleanup target is not eligible for deletion.");

        var quantity = await capacity.ReadActiveQuantityAsync(scope, channel, target, ct).ConfigureAwait(false);
        await using var session = await operations.OpenCleanupAsync(scope, command, target, ct).ConfigureAwait(false);
        if (session.ChannelId != channel || session.ChurchId != scope.TenantId || session.TargetOperationId != target)
            throw new InvalidOperationException("The menu cleanup session does not match the capacity target.");

        ct.ThrowIfCancellationRequested();
        if (!await session.DeleteAndConfirmAsync(rate, quantity, ct).ConfigureAwait(false))
            return;
        ct.ThrowIfCancellationRequested();
        if (!await capacity.ReleaseAfterCleanupAsync(scope, channel, target, ct).ConfigureAwait(false))
            throw new InvalidOperationException("The verified menu cleanup could not be committed to the capacity ledger.");
    }

    /// <summary>核對單次資源與完整候選均屬於當次 Channel／教會，拒絕任何不一致。</summary>
    private static MenuSetCandidate VerifyCandidate(IMenuBuildSession session, Guid channel, Guid tenant)
    {
        var candidate = session.Candidate;
        if (candidate.ChannelId != channel || candidate.ChurchId != tenant ||
            session.ChannelId != channel || session.ChurchId != tenant)
            throw new InvalidOperationException("The prepared menu candidate is outside the verified scope.");
        return candidate;
    }

    /// <summary>回傳本次從權威來源取得的 Channel。提示只用於比較，不用於取得鎖。</summary>
    private async Task<Guid> VerifyChannelAsync(JobScope scope, MenuJobCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var channel = await operations.ResolveChannelAsync(scope, command, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (channel is not Guid resolved || resolved != command.ChannelId)
            throw new InvalidOperationException("The menu job Channel assignment is missing or has changed.");
        return resolved;
    }

    /// <summary>只解讀 enqueue 已定義的必要欄位，拒絕額外欄位、重複欄位與失配的動作參數。</summary>
    private static MenuJobCommand ReadCommand(string payloadJson)
    {
        if (payloadJson is null || payloadJson.Length is 0 or > 512)
            throw new InvalidOperationException("The menu job payload size is invalid.");
        var payload = JsonSerializer.Deserialize<MenuSetJobPayload>(payloadJson, ReadOptions);
        if (payload is null || payload.Version != 1 ||
            !Guid.TryParseExact(payload.ChannelId, "N", out var channel) || channel == Guid.Empty ||
            !Guid.TryParseExact(payload.IdempotencyKey, "N", out var operationId) || operationId == Guid.Empty)
            throw new InvalidOperationException("The menu job command is invalid.");

        var operation = payload.Operation switch
        {
            "build" => MenuJobOperation.Build,
            "swap" => MenuJobOperation.Swap,
            "switch-member" => MenuJobOperation.SwitchMember,
            "cleanup" => MenuJobOperation.Cleanup,
            _ => throw new InvalidOperationException("The menu job operation is invalid.")
        };
        if (operation == MenuJobOperation.SwitchMember && payload.Role.HasValue &&
            Enum.IsDefined(payload.Role.Value) &&
            Guid.TryParseExact(payload.ContactId, "N", out var contact) && contact != Guid.Empty)
            return new MenuJobCommand(operation, channel, operationId, contact, payload.Role);
        if (operation == MenuJobOperation.SwitchMember || payload.ContactId is not null || payload.Role is not null)
            throw new InvalidOperationException("The menu job member arguments do not match the operation.");

        return new MenuJobCommand(operation, channel, operationId, null, null);
    }
}
