/*
檔案整體說明
目的與定位：將 G2-4 教會祝福規劃和發送接上唯一 F4 Host。組合入口只接受固定 GoodShepherd2 產品與 goodshepherd20 組織，
且需正式的組織權威、額度交易與 F5 綁定服務都已提供才發布工作 handler；目前未提供任何 D365 adapter。
主要功能與流程：核對固定部署、台北 03:00 原定瞬間與分頁順序，按正式 Contact 唯一鍵分頁安排未來七日的候選；
每次用同一個教會及原定週期鍵，先保留次日排程再查本輪。派送工作重建原候選交純業務服務，未明結果保留原意圖並交 F4。
使用邊界與維護：無前台呼叫途徑。Host 只有排程設定固定為核定產品與測試組織，且資料、交易與派送權威到齊時才組裝；
設定缺失、錯產品、錯組織或缺任何 owner 均不註冊核心服務與 F4 handler。本檔不呼叫 LINE 或直接寫 D365。
用途限定的 F4 JSON 最長 512 字元，不帶姓名、原出生／婚姻日期、憑證或 LINE 帳號。來源每次交回已釋放租約的同教會快照。
每頁至多 500 筆，依正式主鍵單向讀取，不保存前頁或其他教會結果。取消時完整等待單次所借工作結束。唯一排程、租約與診斷由 Host 負責。
離線測試核對跨教會、順序、固定鍵、排程與未知對帳，正式來源與平台送達須另由測試站讀回。
*/
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;

namespace SpeechMessageProducts.GoodShepherd2.Web.Greeting;

/// <summary>按正式 Contact 主鍵逐頁讀取固定範圍的已驗資料；權威來源須在回交頁面前歸還所持租約。</summary>
internal interface IGreetingPlanAuthority
{
    /// <summary>以 Guid.CompareTo 同序取得嚴格大於游標的完整一頁。教會停用回空，查詢失敗向 F4 保留原例外。</summary>
    Task<GreetingPlanPage?> ReadPageAsync(GreetingScope scope, DateTimeOffset scheduledUtc, Guid afterContactId,
        int maximumRows, CancellationToken ct);
}

/// <summary>原時點與單教會有界快照，SendAt 為台北當地時間；HasMore 指權威已確認有後頁。</summary>
internal sealed record GreetingPlanPage(GreetingScope Scope, DateTimeOffset ScheduledUtc, TimeSpan SendAt,
    IReadOnlyList<GreetingContact> Contacts, bool HasMore);

/// <summary>線 B 在既有部署組織註冊規劃與派送。缺正式交易或權威時維持停用，沒有記憶體後備。</summary>
internal static class GreetingHosting
{
    /// <summary>讓 F4 各次建立 scope 後解析同一組固定處理器；首次登記由已核對教會權威明確呼叫。</summary>
    internal static void Add(IServiceCollection services)
    {
        var approvedDeployment = services.Any(item => item.ServiceType == typeof(SchedulingOptions) &&
            item.ImplementationInstance is SchedulingOptions deployment &&
            deployment.Product == GoodShepherd2Product.Name &&
            deployment.OrganizationId == D365GreetingSchemaCapability.GoodsShepherd20Organization);
        bool Has<T>() => services.Any(item => item.ServiceType == typeof(T));
        if (!approvedDeployment || !Has<IJobScheduler>() || !Has<IChurchClock>() ||
            !Has<IGreetingPlanAuthority>() || !Has<IGreetingAuthority>() || !Has<IGreetingCapStore>() ||
            !Has<IGreetingDelivery>())
            return;

        services.AddScoped<GreetingPlanner>();
        services.AddScoped<GreetingCap>();
        services.AddScoped<GreetingJob>();
        services.AddScoped(provider => new GreetingPlanSchedule(
            provider.GetRequiredService<SchedulingOptions>().OrganizationId,
            provider.GetRequiredService<IChurchClock>(), provider.GetRequiredService<IJobScheduler>()));
        services.AddScoped<IScheduledJobHandler, GreetingPlanHandler>();
        services.AddScoped<IScheduledJobHandler, GreetingDispatchHandler>();
    }
}

/// <summary>確認 F4 正式範圍並交付原定台北 03:00 期次，時鐘和排程借用自本次執行範圍。</summary>
internal sealed class GreetingPlanSchedule(Guid organizationId, IChurchClock clock, IJobScheduler scheduler)
{
    /// <summary>台北實作計畫的時區，不採工作機的本地設定。</summary>
    internal const string Zone = "Asia/Taipei";

    /// <summary>單教會同一台北日只排同一鍵。遲到仍以原日對應的 UTC 瞬間作週期，不改業務鍵。</summary>
    internal Task ScheduleAsync(JobScope scope, DateTimeOffset originalUtc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var partition = RequireScope(scope);
        var date = RequireScheduledDate(originalUtc);
        var key = new JobKey(GoodShepherd2Product.Name, GreetingPlanHandler.HandlerName,
            FormattableString.Invariant($"{partition.ChurchId:N}.{date:yyyyMMdd}"));
        return scheduler.ScheduleAsync(key, originalUtc, scope, GreetingWorkPayload.Write(new GreetingPlanRequest(originalUtc)), ct);
    }

    /// <summary>轉換已核對的下一個台北工作日。IANA 解析與 DST 決定沿共用時鐘。</summary>
    internal DateTimeOffset AtThree(DateTime date) => new(clock.ToUtc(new LocalDateTimeOfChurch(date.Date.AddHours(3), Zone)));

    /// <summary>由部署而非工作本文提供組織及產品，並要求教會正式識別。</summary>
    internal GreetingScope RequireScope(JobScope scope)
    {
        if (scope is null || scope.Product != GoodShepherd2Product.Name || organizationId == Guid.Empty ||
            scope.OrganizationId != organizationId || scope.TenantId is not { } church || church == Guid.Empty)
            throw new InvalidOperationException("祝福工作的部署與教會範圍無效。");

        return new GreetingScope(organizationId, church);
    }

    /// <summary>只接受原定台北整點，避免用 F4 實際開始時間代表應發期次。</summary>
    internal DateTime RequireScheduledDate(DateTimeOffset utc)
    {
        var local = clock.ToChurchTime(utc.UtcDateTime, Zone);
        if (utc.Offset != TimeSpan.Zero || local.TimeOfDay != TimeSpan.FromHours(3))
            throw new InvalidOperationException("祝福規劃必須使用台北 03:00 的原定 UTC 瞬間。");

        return local.Date;
    }
}

/// <summary>一次 F4 規劃僅帶原定 UTC 時點，組織與教會在 JobScope 取用。</summary>
internal readonly record struct GreetingPlanRequest(DateTimeOffset ScheduledUtc);

/// <summary>一次 F4 派送只保存可重驗候選，原日期與 LINE 帳號仍留在正式來源。</summary>
internal readonly record struct GreetingDispatchRequest(Guid ContactId, GreetingEventKind Kind, DateTime OccurrenceDate,
    Guid DateVersion, DateTimeOffset RunAtUtc, string BusinessKey);

/// <summary>限定排程 JSON 的完整固定欄位與長度。解析失敗不回顯本文，保留原錯誤供 Host 排查。</summary>
internal static class GreetingWorkPayload
{
    private const int MaximumPayloadLength = 512;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 2,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>產生預期的固定欄名與 UTC 純值。派送輸入由已驗規劃器提供。</summary>
    internal static string Write<T>(T value) where T : struct => JsonSerializer.Serialize(value, Json);

    /// <summary>拒絕大於工作契約的本文、未宣告欄位、重複欄位及不完整資料。</summary>
    internal static T Read<T>(string payload) where T : struct
    {
        if (payload is not { Length: > 0 and <= MaximumPayloadLength })
            throw new InvalidOperationException("祝福排程資料超出範圍。");

        try { return JsonSerializer.Deserialize<T>(payload, Json); }
        catch (JsonException error) { throw new InvalidOperationException("祝福排程資料格式無效。", error); }
    }
}

/// <summary>用每頁上限與唯一游標規劃一間教會的七日工作。重送沿各自原工作鍵，不轉移舊教會或發送日。</summary>
internal sealed class GreetingPlanHandler(GreetingPlanSchedule schedule, IChurchClock clock, IGreetingPlanAuthority authority,
    GreetingPlanner planner, IJobScheduler scheduler) : IScheduledJobHandler
{
    /// <summary>固定的 F4 指派名稱。</summary>
    internal const string HandlerName = "greeting-plan";
    private const int PageSize = 500;
    private const int MaximumPages = 256;

    /// <summary>F4 固定查路由。</summary>
    public string Name => HandlerName;

    /// <summary>重查原週期的正式來源，逐頁把已完整驗證的候選交 F4，取消後不再開新頁。</summary>
    public async Task ExecuteAsync(JobScope job, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var scope = schedule.RequireScope(job);
        var scheduled = GreetingWorkPayload.Read<GreetingPlanRequest>(payloadJson).ScheduledUtc;
        var local = schedule.RequireScheduledDate(scheduled);
        var now = clock.UtcNow;
        if (scheduled > now)
            throw new InvalidOperationException("祝福規劃尚未到原定執行時點。");

        var today = clock.ToChurchTime(now.UtcDateTime, GreetingPlanSchedule.Zone).Date;
        // 長期停機只回到今日未經過的 03:00 或明日，避免補排數百個錯過的期次。
        var next = schedule.AtThree(local.AddDays(1));
        if (next < now)
        {
            next = schedule.AtThree(today);
            if (next < now)
                next = schedule.AtThree(today.AddDays(1));
        }
        await schedule.ScheduleAsync(job, next, ct).ConfigureAwait(false);
        if (local != today)
            return;

        var cursor = Guid.Empty;
        TimeSpan? sendAt = null;
        for (var pageNumber = 0; pageNumber < MaximumPages; pageNumber++)
        {
            ct.ThrowIfCancellationRequested();
            var page = await authority.ReadPageAsync(scope, scheduled, cursor, PageSize, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (page is null && pageNumber == 0) return;
            if (page is null || page.Scope != scope || page.ScheduledUtc.Offset != TimeSpan.Zero ||
                page.ScheduledUtc != scheduled || page.Contacts is null || page.Contacts.Count is < 0 or > PageSize ||
                page.Contacts.Count == 0 && page.HasMore || sendAt.HasValue && page.SendAt != sendAt.Value)
                throw new InvalidOperationException("祝福規劃的正式分頁或政策範圍不完整。");

            sendAt = page.SendAt;
            foreach (var contact in page.Contacts)
            {
                ct.ThrowIfCancellationRequested();
                if (contact.ContactId.CompareTo(cursor) <= 0)
                    throw new InvalidOperationException("祝福規劃的正式主鍵游標並未前進。");
                cursor = contact.ContactId;
            }

            foreach (var candidate in planner.PlanPage(scope, scheduled, page.SendAt, page.Contacts, ct))
            {
                ct.ThrowIfCancellationRequested();
                var key = new JobKey(GoodShepherd2Product.Name, GreetingDispatchHandler.HandlerName, candidate.BusinessKey);
                var request = new GreetingDispatchRequest(candidate.ContactId, candidate.Kind, candidate.OccurrenceDate,
                    candidate.DateVersion, candidate.RunAtUtc, candidate.BusinessKey);
                await scheduler.ScheduleAsync(key, candidate.RunAtUtc, job, GreetingWorkPayload.Write(request), ct)
                    .ConfigureAwait(false);
            }

            if (!page.HasMore)
                return;
        }

        throw new InvalidOperationException("祝福規劃超過單輪核定分頁上限。");
    }
}

/// <summary>重新套用已驗範圍，交純核心處理既有年度意圖。未知顯式交由 F4 保留，避免假完成。</summary>
internal sealed class GreetingDispatchHandler(GreetingPlanSchedule schedule, GreetingJob job) : IScheduledJobHandler
{
    /// <summary>F4 固定派送路由。</summary>
    internal const string HandlerName = "greeting-dispatch";

    /// <summary>處理器名稱固定，不由工作本文指定。</summary>
    public string Name => HandlerName;

    /// <summary>重建原候選。正式未知與明確拒絕各給 F4 固定狀態訊號，不用新的業務鍵重送。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var partition = schedule.RequireScope(scope);
        var request = GreetingWorkPayload.Read<GreetingDispatchRequest>(payloadJson);
        var candidate = new GreetingScheduleCandidate(partition, request.ContactId, request.Kind, request.OccurrenceDate,
            request.DateVersion, request.RunAtUtc, request.BusinessKey);
        var result = await job.ExecuteAsync(candidate, ct).ConfigureAwait(false);
        if (result is GreetingJobOutcome.ReconciliationRequired or GreetingJobOutcome.Failed)
            throw new InvalidOperationException(result == GreetingJobOutcome.ReconciliationRequired
                ? "祝福原意圖尚待對帳。" : "祝福原意圖未獲接受。");
    }
}
