/*
檔案整體說明
目的與定位：G3-3 new_serviceslot 的持久並行契約，讓邀請狀態、原事件稽核及出站意圖一起提交。
主要功能與流程：依原組織、教會、Channel、名額與原事件讀回，定位原版本後只嘗試一次 CAS。
提交不明時回讀同一原事件，回讀不到仍未知；版本衝突也先核對是否為同事件的人已提交。
使用邊界與維護：Host 先從已驗配發、身分與原邀請建構命令。持久端重驗最新角色、綁定、資格、
原邀請及期限，依 new_serviceslot 原版和唯一原事件鍵寫入。名額、原事件與出站必須同一交易，
禁止用進程鎖或事後補送代替資料層原子性。資料庫 SDK、連線與出站工作仍由 Host 的介接層擁有。
本檔只借用可並行的權威介面，單次指令隨操作結束釋放，無快取、計時器、訂閱或自行建立的背景工作。
如果取消發生於無法確認交易的時點，後續用原事件鍵重查。合成測試驗證一勝、跨範圍與未知結果。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Service;

/// <summary>正式名額與原始發送路徑的權威鍵，不以目前配發或介面篩選值取代。</summary>
/// <param name="OrganizationId">從當前部署驗證的組織。</param>
/// <param name="ChurchId">當前有權處理的本教會。</param>
/// <param name="ChannelId">原簽章事件或已驗配發對應的 Channel 主鍵。</param>
/// <param name="SlotId">正式名額主鍵。</param>
public readonly record struct ServiceSlotKey(Guid OrganizationId, Guid ChurchId, Guid ChannelId, Guid SlotId)
{
    /// <summary>空白範圍不可進入資料層。</summary>
    internal bool IsValid =>
        OrganizationId != Guid.Empty && ChurchId != Guid.Empty && ChannelId != Guid.Empty && SlotId != Guid.Empty;

    /// <summary>避免一般診斷輸出原 Channel 或教會。</summary>
    public override string ToString() => nameof(ServiceSlotKey);
}

/// <summary>唯一名額可以持有的狀態。</summary>
public enum ServiceSlotStatus
{
    /// <summary>尚未開啟本輪第一個邀請。</summary>
    Planned = 1,
    /// <summary>目前只有一筆有效待覆邀請。</summary>
    AwaitingReply = 2,
    /// <summary>本名額已由一位會友接受。</summary>
    Accepted = 3,
    /// <summary>原明選名單已耗盡，須由管理員處理。</summary>
    Gap = 4
}

/// <summary>一次原名額邀請上的權威操作。</summary>
public enum ServiceInvitationAction
{
    /// <summary>由已驗管理員開啟固定名單。</summary>
    Open = 1,
    /// <summary>由原邀請會友接受目前名額。</summary>
    Accept = 2,
    /// <summary>由原邀請會友婉拒目前名額。</summary>
    Decline = 3,
    /// <summary>已授權排程依原邀請到期時間續作。</summary>
    Expire = 4
}

/// <summary>會友可見值僅含本次邀請與期限，不能由其取得內部順位或其他 Contact。</summary>
/// <param name="Id">伺服器產生的唯一邀請識別。</param>
/// <param name="RespondByUtc">此邀請的 UTC 回覆期限。</param>
public readonly record struct VolunteerServiceInvitation(Guid Id, DateTimeOffset RespondByUtc)
{
    /// <summary>避免一般診斷輸出邀請鍵或收件人。</summary>
    public override string ToString() => nameof(VolunteerServiceInvitation);
}

/// <summary>目前仍有效的唯一邀請及其內部順位。</summary>
/// <param name="Rank">唯供交易及遞補運算使用的順位。</param>
/// <param name="RecipientContactId">目前唯一受邀的正式 Contact。</param>
/// <param name="Invitation">傳給會友的有限回覆值。</param>
public readonly record struct ActiveServiceInvitation(int Rank, Guid RecipientContactId,
    VolunteerServiceInvitation Invitation)
{
    /// <summary>避免一般診斷輸出私有順位及接收對象。</summary>
    public override string ToString() => nameof(ActiveServiceInvitation);
}

/// <summary>
/// 名額內不可變的正式三人候選及狀態。不包含教會成員目錄或可替換順位的外部來源。
/// </summary>
public sealed class ServiceSlotSnapshot
{
    private readonly Guid[] orderedCandidates;

    /// <summary>已由本次受權操作驗證的組織、教會、原 Channel 與名額。</summary>
    public ServiceSlotKey Key { get; }
    /// <summary>已核對的正式候選清單，最多三個獨立 Contact，順序即唯一遞補順序。</summary>
    public IReadOnlyList<Guid> OrderedCandidates => Array.AsReadOnly(orderedCandidates);
    /// <summary>資料層 RowVersion。提交端必須以此版本作原子條件。</summary>
    public long RowVersion { get; }
    /// <summary>原排班服務開始 UTC，過期或已開始後不可新邀或接受。</summary>
    public DateTimeOffset ServiceStartsAtUtc { get; }
    /// <summary>原服務回覆窗口。新邀請均在同一服務開始前截止。</summary>
    public TimeSpan ResponseWindow { get; }
    /// <summary>本名額唯一狀態。</summary>
    public ServiceSlotStatus Status { get; }
    /// <summary>目前僅一筆邀請可有值。</summary>
    public ActiveServiceInvitation? ActiveInvitation { get; }
    /// <summary>已接受者，其他邀請不能再次改寫。</summary>
    public Guid? AcceptedContactId { get; }
    /// <summary>拒絕或到期後已略過的原名單個數。</summary>
    public int SkippedCount { get; }

    /// <summary>建立正式快照。原名單被複製，輸入陣列之後異動不會更換邀請對象。</summary>
    public ServiceSlotSnapshot(ServiceSlotKey key, IReadOnlyList<Guid> orderedCandidates, long rowVersion,
        DateTimeOffset serviceStartsAtUtc, TimeSpan responseWindow, ServiceSlotStatus status = ServiceSlotStatus.Planned,
        ActiveServiceInvitation? activeInvitation = null, Guid? acceptedContactId = null, int skippedCount = 0)
    {
        if (!key.IsValid || orderedCandidates is null || orderedCandidates.Count is < 0 or > 3 ||
            rowVersion <= 0 || serviceStartsAtUtc.Offset != TimeSpan.Zero || serviceStartsAtUtc == default ||
            responseWindow <= TimeSpan.Zero || responseWindow > TimeSpan.FromDays(30) ||
            status is < ServiceSlotStatus.Planned or > ServiceSlotStatus.Gap || skippedCount < 0 ||
            skippedCount > orderedCandidates.Count || acceptedContactId == Guid.Empty)
            throw new ArgumentException("服事名額快照未通過範圍或狀態驗證。");
        var ids = new HashSet<Guid>();
        foreach (var id in orderedCandidates)
            if (id == Guid.Empty || !ids.Add(id))
                throw new ArgumentException("服事名額含空白或重複的正式 Contact。", nameof(orderedCandidates));
        this.orderedCandidates = new Guid[orderedCandidates.Count];
        for (var i = 0; i < orderedCandidates.Count; i++) this.orderedCandidates[i] = orderedCandidates[i];
        if (skippedCount + (acceptedContactId.HasValue ? 1 : 0) > this.orderedCandidates.Length)
            throw new ArgumentException("服事名額進度超過原候選名單。");
        if (status == ServiceSlotStatus.Accepted != acceptedContactId.HasValue ||
            (status == ServiceSlotStatus.AwaitingReply) != activeInvitation.HasValue ||
            (status == ServiceSlotStatus.AwaitingReply && skippedCount >= this.orderedCandidates.Length) ||
            (status == ServiceSlotStatus.Gap && (activeInvitation.HasValue || acceptedContactId.HasValue ||
                skippedCount != this.orderedCandidates.Length)) ||
            (status == ServiceSlotStatus.Planned && (activeInvitation.HasValue || acceptedContactId.HasValue || skippedCount != 0)))
            throw new ArgumentException("服事名額的狀態與目前邀請不相符。");
        if (activeInvitation is { } active &&
            (active.Rank != skippedCount + 1 || active.Rank > this.orderedCandidates.Length ||
                active.RecipientContactId != this.orderedCandidates[skippedCount] ||
                active.Invitation.Id == Guid.Empty || active.Invitation.RespondByUtc.Offset != TimeSpan.Zero ||
                active.Invitation.RespondByUtc == default))
            throw new ArgumentException("原邀請與下一位明選順位不相符。");
        Key = key;
        RowVersion = rowVersion;
        ServiceStartsAtUtc = serviceStartsAtUtc;
        ResponseWindow = responseWindow;
        Status = status;
        ActiveInvitation = activeInvitation;
        AcceptedContactId = acceptedContactId;
        SkippedCount = skippedCount;
    }

    /// <summary>將純規劃值轉成持久端第一個名額版本，保留正式名額及原排序。</summary>
    public static ServiceSlotSnapshot FromPlan(ServiceSlotKey key, ServiceCandidatePlan plan,
        DateTimeOffset serviceStartsAtUtc, TimeSpan responseWindow)
    {
        if (plan is null || plan.OrganizationId != key.OrganizationId || plan.ChurchId != key.ChurchId ||
            plan.SlotId != key.SlotId)
            throw new ArgumentException("候選規劃與新名額的正式識別或版次不符。", nameof(plan));
        var roster = new Guid[plan.Ranked.Count];
        for (var i = 0; i < roster.Length; i++) roster[i] = plan.Ranked[i].ContactId;
        return new ServiceSlotSnapshot(key, roster, plan.RowVersion ?? 1, serviceStartsAtUtc, responseWindow);
    }

    /// <summary>建立新列值時複製原名單，正式 RowVersion 由資料層指派。</summary>
    internal ServiceSlotSnapshot WithState(ServiceSlotStatus status, ActiveServiceInvitation? activeInvitation,
        Guid? acceptedContactId, int skippedCount) =>
        new(Key, orderedCandidates, RowVersion, ServiceStartsAtUtc, ResponseWindow,
            status, activeInvitation, acceptedContactId, skippedCount);

    /// <summary>診斷輸出不含教會、候選人、名單或邀請。</summary>
    public override string ToString() => nameof(ServiceSlotSnapshot);
}

/// <summary>伺服器從原簽章事件或專用到期工作組出的持久決定。</summary>
/// <param name="Key">原組織、教會、Channel 與名額。</param>
/// <param name="EventId">伺服器原事件鍵，重送沿用。</param>
/// <param name="ExpectedRowVersion">原權威名額 RowVersion。</param>
/// <param name="Action">開啟、接受、婉拒或到期。</param>
/// <param name="ActorContactId">原管理員或會友；只有專用到期工作為空。</param>
/// <param name="InvitationId">同一原邀請，管理員開啟時為空。</param>
public readonly record struct ServiceInvitationCommand(ServiceSlotKey Key, Guid EventId, long ExpectedRowVersion,
    ServiceInvitationAction Action, Guid ActorContactId, Guid InvitationId)
{
    /// <summary>驗證操作外形；正式資料授權由持久端重驗。</summary>
    internal bool IsValid => Key.IsValid && EventId != Guid.Empty && ExpectedRowVersion > 0 &&
        (Action switch
        {
            ServiceInvitationAction.Open => ActorContactId != Guid.Empty && InvitationId == Guid.Empty,
            ServiceInvitationAction.Accept or ServiceInvitationAction.Decline =>
                ActorContactId != Guid.Empty && InvitationId != Guid.Empty,
            ServiceInvitationAction.Expire => ActorContactId == Guid.Empty && InvitationId != Guid.Empty,
            _ => false
        });

    /// <summary>重播比對固定業務意圖，RowVersion 僅是初始提交前提。</summary>
    internal bool HasSameIntent(ServiceInvitationCommand other) => Key == other.Key && EventId == other.EventId &&
        Action == other.Action && ActorContactId == other.ActorContactId && InvitationId == other.InvitationId;

    /// <summary>診斷輸出不帶原 Channel 或人員。</summary>
    public override string ToString() => nameof(ServiceInvitationCommand);
}

/// <summary>正式名額、原事件與至多一筆新邀請意圖的同交易值。</summary>
public sealed record ServiceSlotMutation(ServiceInvitationCommand Command, DateTimeOffset EvaluatedAtUtc,
    ServiceSlotSnapshot Next, ServiceInviteIntent? Outbox)
{
    /// <summary>診斷不展開名單與發送意圖。</summary>
    public override string ToString() => nameof(ServiceSlotMutation);
}

/// <summary>交由外部 Host 有界派送器排入的同交易邀請意圖，沒有順位欄位。</summary>
public sealed record ServiceInviteIntent(ServiceSlotKey Key, Guid EventId, VolunteerServiceInvitation Invitation,
    Guid RecipientContactId, DateTimeOffset DispatchByUtc)
{
    /// <summary>同案邀請的固定原鍵。</summary>
    public Guid InvitationId => Invitation.Id;

    /// <summary>避免診斷序列化內部接收者。</summary>
    public override string ToString() => nameof(ServiceInviteIntent);
}

/// <summary>持久端原事件回執。</summary>
public sealed record ServiceInvitationReceipt(ServiceInvitationCommand Command, long RowVersion, ServiceSlotStatus Status)
{
    /// <summary>一般診斷不輸出原事件與當事人。</summary>
    public override string ToString() => nameof(ServiceInvitationReceipt);
}

/// <summary>權威端寫入回應。未能確認傳輸結果使用 Unknown。</summary>
public enum ServiceSlotCommitOutcome
{
    /// <summary>已確認提交。</summary>
    Applied = 1,
    /// <summary>既有事件或版本衝突，須用同一事件讀回。</summary>
    Conflict = 2,
    /// <summary>權威拒絕，未提交。</summary>
    Rejected = 3,
    /// <summary>此時無法證明是否已提交。</summary>
    Unknown = 4
}

/// <summary>回給呼叫端的有限結果，不包含明選名單或順位。</summary>
public enum ServiceInvitationOutcome
{
    /// <summary>同案交易已確認提交。</summary>
    Applied = 1,
    /// <summary>原事件已完成，沒有第二次寫入。</summary>
    Replayed = 2,
    /// <summary>RowVersion 競爭失敗，原事件未確認。</summary>
    Conflict = 3,
    /// <summary>範圍、身分、邀請、時間或狀態不符。</summary>
    Rejected = 4,
    /// <summary>提交結果未知，後續只能查同一原事件。</summary>
    Unknown = 5
}

/// <summary>
/// 由 Host 唯一擁有的持久端。所有存取都隔離於完整組織、教會、Channel 與名額。
/// 讀取和提交須重驗當前身分、配發、資格、邀請、期限及衝突；一次交易寫入名額、原事件、稽核與唯一 outbox。
/// 實作者獨自擁有 SDK、連線、逾時、取消、排空和 Dispose。本介面不保存請求狀態或背景工作。
/// </summary>
public interface IServiceSlotStore
{
    /// <summary>以原事件鍵查已授權的同名額回執。查詢故障保留原例外。</summary>
    Task<ServiceInvitationReceipt?> ReadReceiptAsync(ServiceInvitationCommand command, CancellationToken ct);

    /// <summary>讀取已驗名額與完整原排序。範圍外或未授權回空，來源未知不得假裝空白。</summary>
    Task<ServiceSlotSnapshot?> ReadSlotAsync(ServiceInvitationCommand command, CancellationToken ct);

    /// <summary>以 RowVersion 及原事件唯一鍵原子提交。衝突或未知由呼叫端只查原事件，不改名單。</summary>
    Task<ServiceSlotCommitOutcome> TryCommitAsync(ServiceSlotMutation mutation, CancellationToken ct);
}

/// <summary>共用同一名額單列 CAS，重播與未知結果皆從同一原事件讀回。</summary>
internal sealed class SlotConcurrency(IServiceSlotStore store)
{
    /// <summary>僅提出一次 CAS；任何衝突或未知提交最多補讀一次。</summary>
    internal async Task<ServiceInvitationOutcome> ApplyAsync(ServiceInvitationCommand command,
        Func<ServiceSlotSnapshot, ServiceSlotMutation?> decide, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!command.IsValid) return ServiceInvitationOutcome.Rejected;
        var prior = await store.ReadReceiptAsync(command, ct).ConfigureAwait(false);
        if (prior is not null) return ResolveReplay(command, prior);
        var slot = await store.ReadSlotAsync(command, ct).ConfigureAwait(false);
        if (slot is null || slot.Key != command.Key) return ServiceInvitationOutcome.Rejected;
        if (slot.RowVersion != command.ExpectedRowVersion)
            return await ReconcileAsync(command, ServiceInvitationOutcome.Conflict, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var mutation = decide(slot);
        if (mutation is null) return ServiceInvitationOutcome.Rejected;
        var result = await store.TryCommitAsync(mutation, ct).ConfigureAwait(false);
        return result switch
        {
            ServiceSlotCommitOutcome.Applied => ServiceInvitationOutcome.Applied,
            ServiceSlotCommitOutcome.Rejected => ServiceInvitationOutcome.Rejected,
            ServiceSlotCommitOutcome.Conflict =>
                await ReconcileAsync(command, ServiceInvitationOutcome.Conflict, ct).ConfigureAwait(false),
            _ => await ReconcileAsync(command, ServiceInvitationOutcome.Unknown, ct).ConfigureAwait(false)
        };
    }

    /// <summary>只接受同一原操作且提交列版次晚於命令版次的權威正向讀回。</summary>
    private static ServiceInvitationOutcome ResolveReplay(ServiceInvitationCommand command, ServiceInvitationReceipt receipt) =>
        receipt.Command.IsValid && receipt.Command.HasSameIntent(command) &&
        receipt.RowVersion > receipt.Command.ExpectedRowVersion &&
        (command.Action == ServiceInvitationAction.Accept
            ? receipt.Status == ServiceSlotStatus.Accepted
            : receipt.Status is ServiceSlotStatus.AwaitingReply or ServiceSlotStatus.Gap)
        ? ServiceInvitationOutcome.Replayed
        : ServiceInvitationOutcome.Rejected;

    /// <summary>不確定結果只讀同一原事件，查無仍未知。</summary>
    private async Task<ServiceInvitationOutcome> ReconcileAsync(ServiceInvitationCommand command,
        ServiceInvitationOutcome fallback, CancellationToken ct)
    {
        var receipt = await store.ReadReceiptAsync(command, ct).ConfigureAwait(false);
        return receipt is null ? fallback : ResolveReplay(command, receipt);
    }
}
