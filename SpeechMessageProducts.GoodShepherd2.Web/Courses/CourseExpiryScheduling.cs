/*
 * 檔案整體說明
 * 目的與定位：將 G2-5 確定已保存的待付款報名交給 F4 單次到期工作。
 * 主要功能與流程：讀回同教會原報名及權威期限後由 F4 保存單一業務鍵，payload 只留正式報名 GUID。
 * 執行時先重驗固定部署與教會，再解析狹窄 payload、重讀原報名及當前狀態，委派 Core 做條件回補。
 * 使用邊界與維護：F4 與資料端各擁有自己的存取資源，本 handler 為單次 scoped 借用者，
 * 不啟動新執行緒、timer、快取或維持會友狀態。每次等待依賴排空並傳遞真實錯誤及取消。
 * 排程失敗由呼叫端呈現未確認，重送沿用同一已保存報名。未知付款保留原單、原報名及席次。
 * 合成案例核對原工作鍵、跨教會拒絕、到期前後及重播只回補一次。
 */
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>F4 以已驗教會及正式報名 ID 讀取原會友範圍。僅固定組織的有效新課程資料可回傳。</summary>
internal interface ICourseExpiryScopeReader
{
    /// <summary>驗證同教會正式報名、會友與目前配發，回應只供此工作重驗原資料。</summary>
    Task<CourseMemberScope?> ReadAsync(Guid churchId, Guid enrollmentId, CancellationToken ct);
}

/// <summary>以既有 F4 資源所有者排程，必要時從原業務鍵恢復到期操作。</summary>
internal sealed class CourseExpiryScheduling(IJobScheduler scheduler, ICoursePaymentStore payments,
    ICourseExpiryScopeReader scopes, IChurchClock clock) : IScheduledJobHandler
{
    private const string HandlerName = "course-unpaid-expiry";
    private static readonly Guid Organization = D365TenantApplicationAccountLookup.TestOrganizationId;

    /// <summary>唯一固定 F4 分派名稱，與持久 JobKey 相同。</summary>
    public string Name => HandlerName;

    /// <summary>重讀原報名的期限，僅付費未繳報名有到期工作。原期限不由 HTTP 資料決定。</summary>
    internal async Task ScheduleAsync(CourseEnrollment row, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (row.FeeTwd == 0 || row.Status != CourseEnrollmentStatus.Unpaid) return;
        var original = await payments.ReadForMemberAsync(row.Member, row.Id, ct).ConfigureAwait(false);
        if (original is null || original.Enrollment.Id != row.Id || original.Enrollment.Member != row.Member ||
            original.Enrollment.CourseId != row.CourseId || original.Enrollment.OrderNumber != row.OrderNumber ||
            original.DueAtUtc == default || original.DueAtUtc.Offset != TimeSpan.Zero)
            throw new InvalidOperationException("The saved course expiry could not be confirmed.");
        if (original.Enrollment.Status != CourseEnrollmentStatus.Unpaid) return;

        var key = new JobKey(GoodShepherd2Product.Name, HandlerName, row.Id.ToString("N"));
        var scope = new JobScope(GoodShepherd2Product.Name, Organization, row.Member.ChurchId);
        await scheduler.ScheduleAsync(key, original.DueAtUtc, scope, JsonSerializer.Serialize(row.Id.ToString("N")), ct)
            .ConfigureAwait(false);
    }

    /// <summary>驗權威工作範圍與正式報名後，以真正 UTC 現在重查付款，拒絕異教會或格式錯誤。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != Organization ||
            scope.TenantId is not { } church || church == Guid.Empty || payloadJson is not { Length: 34 } ||
            payloadJson[0] != '"' || payloadJson[^1] != '"' ||
            !Guid.TryParseExact(payloadJson.AsSpan(1, 32), "N", out var enrollment) ||
            enrollment == Guid.Empty || payloadJson.AsSpan(1, 32).SequenceEqual(enrollment.ToString("N")) is false)
            throw new InvalidOperationException("The course expiry job scope is invalid.");

        var member = await scopes.ReadAsync(church, enrollment, ct).ConfigureAwait(false);
        if (member is null) return;
        if (member.ChurchId != church || member.ChannelId == Guid.Empty || member.ContactId == Guid.Empty)
            throw new InvalidOperationException("The course expiry readback did not match its original scope.");
        await new UnpaidExpiryJob(payments).ExpireAsync(member, enrollment, clock.UtcNow, ct).ConfigureAwait(false);
    }

    /// <summary>容器須先有可重驗資料端與既有 F4，缺任何一項時保留功能關閉。</summary>
    internal static void Add(IServiceCollection services)
    {
        bool Contains<T>() => services.Any(descriptor => descriptor.ServiceType == typeof(T));
        if (!Contains<IJobScheduler>() || !Contains<ICoursePaymentStore>() || !Contains<ICourseExpiryScopeReader>()) return;
        services.TryAddScoped<CourseExpiryScheduling>();
        services.AddScoped<IScheduledJobHandler>(provider => provider.GetRequiredService<CourseExpiryScheduling>());
    }
}
