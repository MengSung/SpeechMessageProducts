/*
檔案整體說明
目的與定位：G3-1 逾期提醒與立即停課通知的單人派送協調，供 F4 的既有有界工作及 F5 權威閘道使用。
主要功能與流程：按十五分鐘 UTC 視窗收齊本人提醒，驗證正式識別與完整批次後原子保留；只許取得首次投遞
資格的交易送出。已保留批次只讀原權威發送紀錄，不追加收件人、事件或新鍵。已知結果用獨立有限期限保存。
使用邊界與維護：外借來源、交易和 F5 接點由 Host 擁有，在同一範圍重新驗證現在可見、目前綁定及原名額。
保留批次包含原已授權途徑及全部正式提醒；未確認或取消後須沿原鍵查回，不用新組織、教會、Channel 或收件人。
每操作暫存至多兩百個脫離資料端的提醒，所有 await 都完成後排空，回寫的 CTS 在本次 using 釋放。
沒有自建計時器、背景佇列、SDK、連線或跨呼叫快取。未知及異常不改成成功；雙目標測試以替身驗證而不聲稱實機送達。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Calendar;

/// <summary>單人單窗口或單個立即事件的正式派送地址；時區不改變已保留批次的身分。</summary>
/// <param name="Scope">已核對的組織、教會與本人。</param>
/// <param name="ThroughUtc">通常為 15 分鐘窗口右端點，停課時為權威原提交瞬間。</param>
/// <param name="ImmediateEventId">一般批次為空，立即強制通知只包含該正式事件。</param>
public readonly record struct ReminderDeliveryKey(CalendarScope Scope, DateTimeOffset ThroughUtc, Guid? ImmediateEventId = null)
{
    /// <summary>取固定批次 ID。立即事件另外鎖定同人同事件；變更提交時間不會製造第二筆發送。</summary>
    public Guid GetBatchId()
    {
        Scope.Validate();
        if (ThroughUtc == default || ThroughUtc.Offset != TimeSpan.Zero || ImmediateEventId == Guid.Empty)
            throw new ArgumentException("提醒批次缺正式時間或事件。");

        return ImmediateEventId is { } immediate
            ? DeterministicGuid.Create("Gs2.Calendar.ReminderImmediate.v1", Scope.OrganizationId, Scope.ChurchId, Scope.ContactId, immediate)
            : DeterministicGuid.Create("Gs2.Calendar.ReminderSlot.v1", Scope.OrganizationId, Scope.ChurchId, Scope.ContactId, ThroughUtc.UtcDateTime);
    }
}

/// <summary>權威來源於固定窗口回傳的段落與排程截止點；若截斷須明確標記。</summary>
/// <param name="Scope">權威核對後的組織、教會、本人與 IANA。</param>
/// <param name="ThroughUtc">本快照計算的原右端點。</param>
/// <param name="Occurrences">完整分離的已授權提醒，不可在評估期間被改動。</param>
/// <param name="HasMore">有未讀取或截斷資料時為真，整批不可發布。</param>
public sealed record ReminderDueSnapshot(CalendarScope Scope, DateTimeOffset ThroughUtc,
    IReadOnlyList<ReminderOccurrence> Occurrences, bool HasMore);

/// <summary>已封存的原單人批次。正式 store 另外保留不可替換的原派送 Channel 及傳輸識別。</summary>
/// <param name="Key">派送固定範圍及業務事件。</param>
/// <param name="Occurrences">完整唯一、有界且穩定排序的原提醒清冊。</param>
public sealed record ReminderDeliveryBatch(ReminderDeliveryKey Key, IReadOnlyList<ReminderOccurrence> Occurrences);

/// <summary>持久保留的正式批次狀態，沒有以逾時重新取得投遞資格的狀態。</summary>
public enum ReminderReservationState
{
    /// <summary>原批次已有保留但未確認平台終態；後續只查證。</summary>
    Pending = 1,
    /// <summary>F5 已證實平台接受。</summary>
    Sent = 2,
    /// <summary>已有權威未送或拒絕終態。</summary>
    NotSent = 3
}

/// <summary>原子保留後的不可變回執，只有送交 ReserveAsync 的當次首次提交可發送。</summary>
/// <param name="Batch">持久化的原批次內容。</param>
/// <param name="State">已保存的原狀態。</param>
/// <param name="Created">本次唯一取得首次投遞資格時為真；普通查詢不可回真。</param>
public readonly record struct ReminderReservation(ReminderDeliveryBatch Batch, ReminderReservationState State, bool Created);

/// <summary>F5 原事件讀回的確定狀態，缺回執或未確證時維持未知。</summary>
public enum ReminderGatewayOutcome
{
    /// <summary>未證實原事件結果，不能自動用新或同鍵重送。</summary>
    Unknown = 0,
    /// <summary>同原批次已獲平台接受。</summary>
    Accepted = 1,
    /// <summary>已確證阻擋、拒絕或未送，且該事件已判定終態。</summary>
    NotSent = 2
}

/// <summary>統一回報 F4 或立即事件派送 owner 的處理結果。</summary>
public enum ReminderDispatchOutcome
{
    /// <summary>當前沒有符合的正式提醒或無權。</summary>
    NoWork = 0,
    /// <summary>原固定批次已獲平台接受。</summary>
    Sent = 1,
    /// <summary>原事件有確定拒絕或未送結果。</summary>
    NotSent = 2,
    /// <summary>保留原事件，需要沿同一持久識別繼續查證。</summary>
    ReconciliationRequired = 3
}

/// <summary>有界快照及保留批次的單一權威持久邊界，實作需核對版本、授權、唯一鍵與原傳輸範圍。</summary>
public interface IReminderDeliveryStore
{
    /// <summary>讀取同一人的完整權威提醒，時間區間左開右閉；來源故障保持原例外，不回空集合冒充無待辦。</summary>
    ValueTask<ReminderDueSnapshot> ReadDueAsync(CalendarScope scope, DateTimeOffset afterUtc, DateTimeOffset throughUtc,
        int maximum, CancellationToken ct);

    /// <summary>只在 scope 驗證通過後查原批次。已保留時不因新事件或角色變動重建批次。</summary>
    ValueTask<ReminderReservation?> FindAsync(ReminderDeliveryKey key, CancellationToken ct);

    /// <summary>同一次交易核對本人受眾、原事件列、待送集合、原 F5 路徑及資料庫唯一鍵；只一個操作取得首次發送資格。</summary>
    ValueTask<ReminderReservation> ReserveAsync(ReminderDeliveryBatch batch, CancellationToken ct);

    /// <summary>原批次用正式版本及同鍵原子完成。不明結果保留原資料，已完成的相同狀態可重播，不覆蓋不同終態。</summary>
    ValueTask CompleteAsync(ReminderDeliveryKey key, ReminderReservationState state, CancellationToken ct);
}

/// <summary>原派送的 F5 邊界。查證與新派送分開，避免透過 Send 來替未知結果讀回。</summary>
public interface IReminderDeliveryGateway
{
    /// <summary>首次保留專用，依原正式 scope 與 Channel 對本人驗權後只發一張；收件名單不得改寫。</summary>
    ValueTask<ReminderGatewayOutcome> SendAsync(ReminderDeliveryBatch batch, CancellationToken ct);

    /// <summary>只讀同原 F5 事件的權威回執，無權不得回他人內容，未知維持待查且不觸發傳輸。</summary>
    ValueTask<ReminderGatewayOutcome> ReconcileAsync(ReminderDeliveryBatch batch, CancellationToken ct);
}

/// <summary>單次 F4 個人窗口的協調器。F4 每十五分鐘發現應執行範圍，Core 只接當次確定的本人及窗口。</summary>
/// <param name="clock">Host 擁有的共用 UTC 時鐘。</param>
/// <param name="store">Host 擁有的有界交易來源與原記錄。</param>
/// <param name="gateway">Host 擁有的 F5 發送與原事件查證。</param>
public sealed class ReminderDispatchJob(IChurchClock clock, IReminderDeliveryStore store, IReminderDeliveryGateway gateway)
{
    private const int MaximumBatch = 200;
    private static readonly TimeSpan SlotLength = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FinalizationBudget = TimeSpan.FromSeconds(10);
    private readonly IChurchClock clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IReminderDeliveryStore store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IReminderDeliveryGateway gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    /// <summary>依原 UTC 對齊時間結算一個收件人，先查既有批次再讀本窗口完整權威資料。</summary>
    public async Task<ReminderDispatchOutcome> DispatchSlotAsync(CalendarScope scope, DateTimeOffset throughUtc,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        scope.Validate();
        if (throughUtc.Offset != TimeSpan.Zero || throughUtc.Ticks < SlotLength.Ticks ||
            throughUtc.Ticks % SlotLength.Ticks != 0 || throughUtc > clock.UtcNow)
            throw new ArgumentException("提醒批次必須使用已完成的 UTC 十五分鐘原定時段。", nameof(throughUtc));

        var key = new ReminderDeliveryKey(scope, throughUtc);
        if (await store.FindAsync(key, ct).ConfigureAwait(false) is { } prior)
            return await ResumeAsync(key, prior, ct).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();
        var snapshot = await store.ReadDueAsync(scope, throughUtc.Subtract(SlotLength), throughUtc, MaximumBatch, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (snapshot is null || snapshot.Scope != scope || snapshot.ThroughUtc.Offset != TimeSpan.Zero ||
            snapshot.ThroughUtc != throughUtc || snapshot.HasMore)
            throw new InvalidOperationException("提醒來源未回完整且相符的權威時段。");

        var batch = BuildBatch(key, snapshot.Occurrences, true, ct);
        return batch.Occurrences.Count == 0 ? ReminderDispatchOutcome.NoWork : await ReserveAndSendAsync(batch, ct).ConfigureAwait(false);
    }

    /// <summary>停課的原正式事件立即發送，不等待一般排程窗口，也不讀一般提醒集合。</summary>
    internal async Task<ReminderDispatchOutcome> DispatchImmediateAsync(ReminderOccurrence occurrence, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!occurrence.IsMandatory || occurrence.DueAtUtc > clock.UtcNow)
            throw new ArgumentException("強制提醒必須使用已提交的原停課事件。", nameof(occurrence));

        var key = new ReminderDeliveryKey(occurrence.Scope, occurrence.DueAtUtc, occurrence.EventId);
        if (await store.FindAsync(key, ct).ConfigureAwait(false) is { } prior)
            return await ResumeAsync(key, prior, ct).ConfigureAwait(false);

        var batch = BuildBatch(key, new[] { occurrence }, false, ct);
        return await ReserveAndSendAsync(batch, ct).ConfigureAwait(false);
    }

    /// <summary>確認本次原子保留回相同快照後才能送；若撞同鍵，查原已封存內容而不重建。</summary>
    private async Task<ReminderDispatchOutcome> ReserveAndSendAsync(ReminderDeliveryBatch batch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var reserved = await store.ReserveAsync(batch, ct).ConfigureAwait(false);
        if (!reserved.Created)
            return await ResumeAsync(batch.Key, reserved, ct).ConfigureAwait(false);

        var original = ValidateReservation(batch.Key, reserved, ct);
        if (reserved.State != ReminderReservationState.Pending || original.Occurrences.Count != batch.Occurrences.Count)
            throw new InvalidOperationException("提醒首次保留未回傳同一批次。");
        for (var i = 0; i < original.Occurrences.Count; i++)
        {
            if (original.Occurrences[i] != batch.Occurrences[i])
                throw new InvalidOperationException("提醒首次保留內容與原候選不同。");
        }

        ct.ThrowIfCancellationRequested();
        var result = await gateway.SendAsync(original, ct).ConfigureAwait(false);
        return await FinalizeAsync(original.Key, result).ConfigureAwait(false);
    }

    /// <summary>舊批次無首次派送資格，原終態直接回傳，未確定狀態使用只讀對帳。</summary>
    private async Task<ReminderDispatchOutcome> ResumeAsync(ReminderDeliveryKey key, ReminderReservation prior, CancellationToken ct)
    {
        if (prior.Created)
            throw new InvalidOperationException("讀回的舊提醒不能再次取得發送資格。");

        var original = ValidateReservation(key, prior, ct);
        if (prior.State == ReminderReservationState.Sent) return ReminderDispatchOutcome.Sent;
        if (prior.State == ReminderReservationState.NotSent) return ReminderDispatchOutcome.NotSent;

        ct.ThrowIfCancellationRequested();
        var result = await gateway.ReconcileAsync(original, ct).ConfigureAwait(false);
        return await FinalizeAsync(original.Key, result).ConfigureAwait(false);
    }

    /// <summary>持久保留的資料也要核對 scope、批次、正式識別、型別及完整性，不能把其他批次當本案對帳。</summary>
    private static ReminderDeliveryBatch ValidateReservation(ReminderDeliveryKey key, ReminderReservation reservation, CancellationToken ct)
    {
        if (reservation.Batch is not { } batch || batch.Key != key ||
            reservation.State is < ReminderReservationState.Pending or > ReminderReservationState.NotSent)
            throw new InvalidOperationException("提醒原批次讀回範圍或狀態不符。");

        return BuildBatch(key, batch.Occurrences, false, ct);
    }

    /// <summary>整批先完成範圍、重複正式鍵、時段及取消核對；只發布分離、按時點和主鍵排序的清單。</summary>
    private static ReminderDeliveryBatch BuildBatch(ReminderDeliveryKey key, IReadOnlyList<ReminderOccurrence> rows,
        bool allowEmpty, CancellationToken ct)
    {
        if (rows is null || rows.Count is < 0 or > MaximumBatch || (!allowEmpty && rows.Count == 0) ||
            (key.ImmediateEventId.HasValue && rows.Count != 1))
            throw new InvalidOperationException("提醒批次超出完整候選範圍。");

        var copy = new ReminderOccurrence[rows.Count];
        var ids = new HashSet<Guid>();
        var after = key.ImmediateEventId.HasValue ? key.ThroughUtc : key.ThroughUtc.Subtract(SlotLength);
        for (var i = 0; i < copy.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var occurrence = rows[i];
            if (occurrence is null || occurrence.Scope != key.Scope || !ids.Add(occurrence.Id) ||
                (key.ImmediateEventId is { } immediate
                    ? !occurrence.IsMandatory || occurrence.EventId != immediate || occurrence.DueAtUtc != key.ThroughUtc
                    : occurrence.IsMandatory || occurrence.DueAtUtc <= after || occurrence.DueAtUtc > key.ThroughUtc))
                throw new InvalidOperationException("提醒批次含重複鍵、異範圍或不屬同一窗口的事件。");

            occurrence.Validate();
            copy[i] = occurrence;
        }
        if (copy.Length != rows.Count)
            throw new InvalidOperationException("提醒來源在批次驗證期間變更。");

        Array.Sort(copy, static (first, second) =>
        {
            var time = first.DueAtUtc.CompareTo(second.DueAtUtc);
            return time != 0 ? time : first.Id.CompareTo(second.Id);
        });
        return new ReminderDeliveryBatch(key, Array.AsReadOnly(copy));
    }

    /// <summary>平台結果已確認時再用短期獨立期限回寫；未確認則保持原保留狀態，只供後續讀回。</summary>
    private async Task<ReminderDispatchOutcome> FinalizeAsync(ReminderDeliveryKey key, ReminderGatewayOutcome result)
    {
        if (result == ReminderGatewayOutcome.Unknown) return ReminderDispatchOutcome.ReconciliationRequired;
        var state = result switch
        {
            ReminderGatewayOutcome.Accepted => ReminderReservationState.Sent,
            ReminderGatewayOutcome.NotSent => ReminderReservationState.NotSent,
            _ => throw new InvalidOperationException("提醒發送回執不支援。")
        };

        using var deadline = new CancellationTokenSource(FinalizationBudget);
        await store.CompleteAsync(key, state, deadline.Token).ConfigureAwait(false);
        return state == ReminderReservationState.Sent ? ReminderDispatchOutcome.Sent : ReminderDispatchOutcome.NotSent;
    }
}
