/*
檔案整體說明
目的與定位：G2-3 以共用 F4 單次工作執行逾期升級及正式出席自動結案，保存原業務事件鍵。
主要功能與流程：排程本文只帶原事件 GUID，F4 先驗產品與教會，再由處理器要求來源查回同一事件、
任務與當前收件者或正式出席，交 Core 判定及原子交易。版本競爭或查詢結果不明交 F4 重試，沿原事件重新讀取。
使用邊界與維護：來源由工作 scope 借入，正式來源須驗測試教會並區分已確認不存在與傳輸失敗。
本文沒有會友、收件帳號或授權資料。工作等待來源及交易返回後才退出，沒有快取、SDK client 或定時器；
SQL 排程生命週期由 F4 管理。離線測試涵蓋原鍵、跨教會拒絕、重試與 Host 解析。
*/
using System.Text.Json;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>供 F4 依原事件續查且歸還所有租約的關懷工作來源；權威查詢失敗須保留例外。</summary>
internal interface ICareFollowUpWorkSource
{
    /// <summary>查同一教會原逾期事件、原層級及當前接手角色。已確認完成、查無或已取消才回空。</summary>
    Task<CareEscalationWork?> ReadEscalationAsync(AttendanceScope scope, Guid eventId, CancellationToken ct);

    /// <summary>查同一教會原出席事件、實際聚會時間及原任務，已確定查無或已取消才回空。</summary>
    Task<CareAutoCloseWork?> ReadAutoCloseAsync(AttendanceScope scope, Guid eventId, CancellationToken ct);
}

/// <summary>受權來源讀回的原逾期工作，候選接手者與原期限仍須由交易重驗。</summary>
/// <param name="EventId">F4 所續作的原事件。</param>
/// <param name="OriginalLevel">耐久事件原本要處理的層級，重播不得接著處理下一階段。</param>
/// <param name="Task">目前同案任務，含權威列版本。</param>
/// <param name="Recipient">同組的下一層受權角色。</param>
/// <param name="AreaFollowUpWindow">讀回的區長層級期限設定。</param>
internal readonly record struct CareEscalationWork(Guid EventId, CareEscalationLevel OriginalLevel, CareTaskSnapshot Task, CareWorker Recipient,
    TimeSpan AreaFollowUpWindow);

/// <summary>受權來源讀回的原出席與正要考慮結案的同案任務。</summary>
/// <param name="EventId">F4 所續作的原事件。</param>
/// <param name="Task">與正式出席對應的原任務。</param>
/// <param name="Attendance">正式出席列與實際聚會瞬間。</param>
internal readonly record struct CareAutoCloseWork(Guid EventId, CareTaskSnapshot Task, CareConfirmedAttendance Attendance);

/// <summary>用教會與原事件建立 F4 一次性工作，呼叫端須先取得同交易寫下的原事件。</summary>
internal sealed class CareFollowUpSchedule(Guid organizationId, IJobScheduler scheduler)
{
    /// <summary>登記原逾期事件，不會以本輪執行時間或現任指派者組鍵。</summary>
    internal Task ScheduleEscalationAsync(JobScope scope, Guid eventId, DateTimeOffset runAtUtc, CancellationToken ct) =>
        ScheduleAsync(scope, eventId, runAtUtc, CareEscalationF4Handler.HandlerName, ct);

    /// <summary>登記原出席事件，重送使用同一工作鍵與本文。</summary>
    internal Task ScheduleAutoCloseAsync(JobScope scope, Guid eventId, DateTimeOffset runAtUtc, CancellationToken ct) =>
        ScheduleAsync(scope, eventId, runAtUtc, CareAutoCloseF4Handler.HandlerName, ct);

    /// <summary>先確認固定組織及有界原事件身分，再完整等待 F4 保存單次工作。</summary>
    private Task ScheduleAsync(JobScope scope, Guid eventId, DateTimeOffset runAtUtc, string handler, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = CareFollowUpJobEnvelope.RequireScope(scope, organizationId);
        if (eventId == Guid.Empty || runAtUtc == default || runAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("關懷後續工作的原事件或 UTC 排程時間無效。");

        var key = new JobKey(scope.Product, handler, $"{church.ChurchId:N}.{eventId:N}");
        return scheduler.ScheduleAsync(key, runAtUtc, scope, CareFollowUpJobEnvelope.WriteEvent(eventId), ct);
    }
}

/// <summary>把原逾期事件交既有 Core 層級判定與交易，每次重跑重新讀回原鍵。</summary>
internal sealed class CareEscalationF4Handler(Guid organizationId, ICareFollowUpWorkSource source,
    CareEscalationJob escalation) : IScheduledJobHandler
{
    /// <summary>供固定 F4 路由及排程命令使用的名稱。</summary>
    internal const string HandlerName = "care-escalation";

    /// <summary>回傳與排程鍵一致的固定名稱。</summary>
    public string Name => HandlerName;

    /// <summary>查回同教會同事件後才升級；發現版本競爭時由 F4 續查原案。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = CareFollowUpJobEnvelope.RequireScope(scope, organizationId);
        var eventId = CareFollowUpJobEnvelope.ReadEvent(payloadJson);
        var work = await source.ReadEscalationAsync(church, eventId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (work is not { } original)
            return;
        CareFollowUpJobEnvelope.RequireOriginal(church, eventId, original.EventId, original.Task);
        if (original.OriginalLevel is not (CareEscalationLevel.Group or CareEscalationLevel.Area) ||
            original.Task.Level != original.OriginalLevel ||
            original.Recipient.Scope != church || original.Recipient.GroupId != original.Task.GroupId)
            throw new InvalidOperationException("關懷升級受眾與原工作範圍不符。");

        var result = await escalation.TryEscalateAsync(original.Task, original.Recipient, original.AreaFollowUpWindow, ct)
            .ConfigureAwait(false);
        CareFollowUpJobEnvelope.RequireKnownOutcome(result);
    }
}

/// <summary>將原出席事件交 Core 以正式聚會時點判斷是否可結案，避免拿補登時間代替實際出席。</summary>
internal sealed class CareAutoCloseF4Handler(Guid organizationId, ICareFollowUpWorkSource source,
    CareAutoCloseHandler autoClose) : IScheduledJobHandler
{
    /// <summary>供固定 F4 路由及排程命令使用的名稱。</summary>
    internal const string HandlerName = "care-auto-close";

    /// <summary>回傳與排程鍵一致的固定名稱。</summary>
    public string Name => HandlerName;

    /// <summary>查回同教會同事件後才尋求結案；拒收無正式身分或屬於其他教會的來源。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = CareFollowUpJobEnvelope.RequireScope(scope, organizationId);
        var eventId = CareFollowUpJobEnvelope.ReadEvent(payloadJson);
        var work = await source.ReadAutoCloseAsync(church, eventId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (work is not { } original)
            return;
        CareFollowUpJobEnvelope.RequireOriginal(church, eventId, original.EventId, original.Task);

        var result = await autoClose.TryCloseAsync(original.Task, original.Attendance, ct).ConfigureAwait(false);
        CareFollowUpJobEnvelope.RequireKnownOutcome(result);
    }
}

/// <summary>共用原事件格式與範圍檢查，不保存查詢或工作狀態。</summary>
internal static class CareFollowUpJobEnvelope
{
    /// <summary>由 Host 核定組織及 F4 租戶範圍轉成工作來源使用的純值。</summary>
    internal static AttendanceScope RequireScope(JobScope scope, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Product != GoodShepherd2Product.Name || organizationId != D365CareSchemaCapability.GoodsShepherd20Organization ||
            scope.OrganizationId != organizationId || scope.TenantId is not { } tenantId || tenantId == Guid.Empty)
            throw new InvalidOperationException("關懷後續工作超出固定部署或教會範圍。");
        return new AttendanceScope(organizationId, tenantId);
    }

    /// <summary>寫入固定形狀且不含會友資料的 JSON 字串。</summary>
    internal static string WriteEvent(Guid eventId) => JsonSerializer.Serialize(eventId);

    /// <summary>只接受同一序列化格式的原事件，空、額外本文與不規範 GUID 皆拒絕。</summary>
    internal static Guid ReadEvent(string payloadJson)
    {
        if (payloadJson is not { Length: 38 } || payloadJson[0] != '"' || payloadJson[^1] != '"' ||
            !Guid.TryParseExact(payloadJson.AsSpan(1, 36), "D", out var eventId) || eventId == Guid.Empty ||
            !string.Equals(payloadJson, WriteEvent(eventId), StringComparison.Ordinal))
            throw new InvalidOperationException("關懷後續工作原事件本文格式無效。");
        return eventId;
    }

    /// <summary>限定查回的是原教會、原事件及正式工作任務，禁止權威來源錯接另一教會。</summary>
    internal static void RequireOriginal(AttendanceScope scope, Guid expectedEvent, Guid actualEvent, CareTaskSnapshot task)
    {
        if (actualEvent != expectedEvent || task.Key.Scope != scope || task.Id != task.Key.GetTaskId())
            throw new InvalidOperationException("關懷後續工作讀回與原事件不符。");
    }

    /// <summary>已知完成、已完成重播或確認無變更可結束；版本競爭讓 F4 沿原事件重驗。</summary>
    internal static void RequireKnownOutcome(CareMutationResult result)
    {
        if (result is not (CareMutationResult.Applied or CareMutationResult.AlreadyApplied or CareMutationResult.NoChange))
            throw new InvalidOperationException("關懷後續工作須沿原事件重新讀回。");
    }
}
