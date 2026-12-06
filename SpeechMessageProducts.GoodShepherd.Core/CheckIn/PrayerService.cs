/*
檔案整體說明
目的與定位：G2-1 代禱提交的 Core 接點，提供同組織、教會、本人及同一原操作的重送範圍。
主要功能與流程：只接伺服器已授權的會友與作業鍵，從同一 UTC 時鐘快照產生滑動十分鐘窗口。
正式資料擁有者在同次交易核對原操作與範圍內相同文字的近期提交，既有案例不重新計算成立時間。
使用邊界與維護：本文只在當次操作傳給受權交易，不保留跨請求快取、背景程序或記錄內容。
此處借用時鐘與資料服務，交易、租約、本文保留及未知查回由寫入器擁有，取消直接沿操作傳遞。
離線案例驗跨整十分鐘刻度重送、同組織跨教會、窗口之外的新案與原重送不重寫。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.CheckIn;

/// <summary>已核對會友範圍的操作純值。本文只供本次業務寫入，禁止輸出至診斷。</summary>
/// <param name="Scope">固定組織及已驗證教會。</param>
/// <param name="ContactId">本次已核對的正式會友。</param>
/// <param name="OperationId">伺服器為此意圖持久保留的唯一操作鍵。</param>
/// <param name="Body">當次明確提交的有界代禱本文。</param>
/// <param name="SubmittedAtUtc">由伺服器時鐘取得的 UTC 時間。</param>
public sealed record PrayerSubmission(AttendanceScope Scope, Guid ContactId, Guid OperationId, string Body,
    DateTimeOffset SubmittedAtUtc)
{
    /// <summary>診斷只交型別，避免記下姓名、代禱正文或識別值。</summary>
    public override string ToString() => nameof(PrayerSubmission);
}

/// <summary>依權威會友與教會存取代禱的專用持久交易契約。</summary>
public interface IPrayerSubmissionWriter
{
    /// <summary>
    /// 同鍵命中必須比對原本文與範圍；不同操作鍵只在同人、同教會、相同本文和滑動時間窗內去重。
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

    /// <summary>檢查界線再提交。保留有效正文，重送比對與敏感內容留存由持久層統一處理。</summary>
    public Task<bool> SubmitAsync(AttendanceScope scope, Guid contactId, Guid operationId, string body,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Validate();
        if (contactId == Guid.Empty || operationId == Guid.Empty || string.IsNullOrWhiteSpace(body) || body.Length > 2000)
            throw new ArgumentException("代禱正式識別或文字無效。");
        var now = clock.UtcNow.ToUniversalTime();
        return writer.TrySubmitAsync(new PrayerSubmission(scope, contactId, operationId, body, now),
            now.AddMinutes(-10), cancellationToken);
    }
}
