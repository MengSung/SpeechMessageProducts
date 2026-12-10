/*
檔案整體說明
目的與定位：G2-1 代禱提交的 Core 接點，提供同組織、教會、本人及同一原操作的重送範圍。
主要功能與流程：只接伺服器已授權的會友範圍與已驗 webhook 原 Channel／LINE 主體／事件識別，或 F6 已核發的 LIFF 原作業票證；同一 UTC 時鐘快照建立滑動十分鐘窗口。
正式資料擁有者在同次交易核對原操作與範圍內相同文字的近期提交，既有案例不重新計算成立時間。
使用邊界與維護：本文、原始 Channel、LINE 主體與票證識別只在當次操作傳給受權交易，不保留跨請求快取、背景程序或記錄內容；ToString 不回顯這些欄位。
此處借用時鐘與資料服務，交易、租約、本文保留及未知查回由寫入器擁有，取消直接沿操作傳遞。
離線案例驗跨整十分鐘刻度重送、同組織跨教會、窗口之外的新案與原重送不重寫。
*/
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.CheckIn;

/// <summary>已核對會友範圍及原始簽章事件的操作純值。身份及本文只供本次業務寫入，禁止輸出至診斷。</summary>
/// <param name="Scope">固定組織及已驗證教會。</param>
/// <param name="ContactId">本次已核對的正式會友。</param>
/// <param name="OperationId">伺服器為此意圖持久保留的唯一操作鍵。</param>
/// <param name="Body">當次明確提交的有界代禱本文。</param>
/// <param name="SubmittedAtUtc">由伺服器時鐘取得的 UTC 時間。</param>
/// <param name="Origin">由驗簽 webhook 或 F6 LIFF 一次性票證建立的原來源範圍。</param>
public sealed record PrayerSubmission(AttendanceScope Scope, Guid ContactId, Guid OperationId, string Body,
    DateTimeOffset SubmittedAtUtc, PrayerSubmissionOrigin Origin)
{
    /// <summary>診斷只交型別，避免記下姓名、代禱正文或識別值。</summary>
    public override string ToString() => nameof(PrayerSubmission);
}

/// <summary>原簽章 webhook 或已驗 F6 LIFF 的來源範圍純值，僅供同次交易重新核對目前綁定。</summary>
/// <param name="ChannelId">驗簽事件的公開 Messaging Channel ID。</param>
/// <param name="LineUserId">Webhook 來源的已驗 userId；LIFF 來源為空，正式 Contact 由 F6 actor 提供。</param>
/// <param name="OperationId">伺服器衍生或 LIFF 票證中保護的原操作鍵。</param>
/// <param name="WebhookEventId">Webhook 原事件識別；LIFF 來源為空。</param>
public sealed record PrayerSubmissionOrigin(string ChannelId, string? LineUserId, Guid OperationId,
    string? WebhookEventId)
{
    /// <summary>診斷只交固定型別名稱，不輸出 Channel、LINE 主體或事件識別。</summary>
    public override string ToString() => nameof(PrayerSubmissionOrigin);

    /// <summary>拒絕缺漏或非正式來源形狀，避免寫入器退化為只憑 Contact／教會授權。</summary>
    public void Validate(Guid organizationId)
    {
        if (ChannelId is not { Length: > 0 and <= 20 } || !ChannelId.All(IsAsciiDigit) || OperationId == Guid.Empty)
            throw InvalidOrigin();
        if (WebhookEventId is null)
        {
            if (LineUserId is not null)
                throw InvalidOrigin();
            return;
        }
        if (LineUserId is not { Length: 33 } || LineUserId[0] != 'U' || !HasLowerHexUserSuffix(LineUserId) ||
            WebhookEventId is not { Length: > 0 and <= 64 } ||
            WebhookEventId.Any(character => !IsAsciiLetterOrDigit(character) && character is not '-' and not '_' and not '.') ||
            OperationId != DeterministicGuid.Create("Gs2.Prayer.Webhook.v1", organizationId, ChannelId, WebhookEventId))
            throw InvalidOrigin();
    }

    /// <summary>從已驗 webhook 原事件建立穩定操作，改綁／換教會重送仍需以原鍵拒絕範圍漂移。</summary>
    public static PrayerSubmissionOrigin FromWebhook(Guid organizationId, string channelId, string lineUserId,
        string webhookEventId) => new(channelId, lineUserId,
        DeterministicGuid.Create("Gs2.Prayer.Webhook.v1", organizationId, channelId, webhookEventId), webhookEventId);

    /// <summary>
    /// 從 Web Host 已用 DailyPrayerTickets.Read 核對的原 LIFF 票證建立來源。此 factory 不驗票證；
    /// 外部 request 不得直接構造此值，寫入器仍須核對固定部署、當前 F6 actor 與原 operation。
    /// </summary>
    public static PrayerSubmissionOrigin FromLiff(string channelId, Guid operationId) =>
        new(channelId, null, operationId, null);

    /// <summary>明確限制 ASCII 字元，保持 .NET Framework 4.6.2 相容。</summary>
    private static bool IsAsciiDigit(char value) => value is >= '0' and <= '9';

    private static bool IsAsciiLetterOrDigit(char value) =>
        value is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    /// <summary>固定範圍錯誤不包含 Channel、LINE 主體或事件識別。</summary>
    private static InvalidOperationException InvalidOrigin() => new("代禱原始驗簽事件範圍無效。");
    /// <summary>符合 webhook user source 的固定 U 前綴與 32 位小寫十六進位形狀。</summary>
    private static bool HasLowerHexUserSuffix(string value)
    {
        for (var index = 1; index < value.Length; index++)
            if (value[index] is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }
}

/// <summary>依權威會友與教會存取代禱的專用持久交易契約。</summary>
public interface IPrayerSubmissionWriter
{
    /// <summary>
    /// 同鍵命中必須比對原本文、原事件及範圍；不同操作鍵只在同人、同教會、相同本文和滑動時間窗內去重。
    /// Webhook 來源的實作者必須於資料列交易內核對原 Channel／LINE 主體仍綁定至 ContactId；
    /// LIFF 來源須核對固定 Channel、F6 actor、票證原鍵及 Contact。交易前 F6 查詢不足以授權。
    /// 成功返回真、已持久的重送返回假。身分漂移及同鍵異內容拒絕，未知原意圖先讀回。
    /// </summary>
    Task<bool> TrySubmitAsync(PrayerSubmission submission, DateTimeOffset replayFromUtc, CancellationToken cancellationToken);
}

/// <summary>為已授權的代禱候選建立滑動時間窗，避免以固定時間桶截斷重送。</summary>
public sealed class PrayerService
{
    private readonly IChurchClock clock;
    private readonly IPrayerSubmissionWriter writer;

    /// <summary>使用其呼叫方擁有的時鐘及原子服務，閘門以當次 UTC 一次算出。</summary>
    public PrayerService(IChurchClock clock, IPrayerSubmissionWriter writer)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    /// <summary>以伺服器取得的原始驗簽事件衍生穩定鍵再提交，保留原正文並由持久層處理重送與保存。</summary>
    public Task<bool> SubmitAsync(AttendanceScope scope, Guid contactId, PrayerSubmissionOrigin origin, string body,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Validate();
        if (contactId == Guid.Empty || origin is null || string.IsNullOrWhiteSpace(body) || body.Length > 2000)
            throw new ArgumentException("代禱正式識別或文字無效。");
        origin.Validate(scope.OrganizationId);
        var now = clock.UtcNow.ToUniversalTime();
        return writer.TrySubmitAsync(new PrayerSubmission(scope, contactId, origin.OperationId, body, now, origin),
            now.AddMinutes(-10), cancellationToken);
    }
}
