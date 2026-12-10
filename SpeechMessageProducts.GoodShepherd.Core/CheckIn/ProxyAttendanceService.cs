/*
檔案整體說明
目的與定位：G2-1 小組長代登的核心週界驗證，只允許當週與前兩週的本產品小組出席。
主要功能與流程：由同一台北時鐘算既有週鍵，檢查有效時間與正式對象，並把固定部署的 Messaging Channel 隨原出席鍵交同交易 owner。
使用邊界與維護：入口先核身，資料擁有者必須在同次交易確認小組長目前仍可在該 Channel 為該教會、該小組成員代登。
只有合法時間送出候選。結果未知由持久層依原鍵查回。純核心不持有 SDK、跨請求狀態、暫存、計時器或 I/O；
借用的時鐘及寫入器由 Host 持有，取消直接交寫入器，不在回傳後啟動工作。雙目標以固定時鐘驗窗邊界。
*/
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.CheckIn;

/// <summary>擁有受權小組代登的持久交易，所有權威驗證及寫入發生於同次操作。</summary>
public interface IProxyAttendanceWriter
{
    /// <summary>
    /// 重驗固定 Messaging Channel、正式小組長與同教會小組成員，沿原簽到 ID 只建立一次並同交易留代登稽核。
    /// Channel 必須來自 Host 部署映射，不能使用 request 輸入；提交結果未知時只依原簽到 ID 查回。
    /// </summary>
    Task<bool> TryRecordAsync(string channelId, Guid leaderId, AttendanceRecord record,
        CancellationToken cancellationToken);
}

/// <summary>計算固定補登窗口，資料擁有者仍須重驗完整角色及正式範圍。</summary>
public sealed class ProxyAttendanceService
{
    private readonly IChurchClock clock;
    private readonly IProxyAttendanceWriter writer;

    /// <summary>借用同一時鐘語意及具備交易授權的寫入器，呼叫端擁有生命週期。</summary>
    public ProxyAttendanceService(IChurchClock clock, IProxyAttendanceWriter writer)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    /// <summary>僅向資料擁有者提交已固定的 Channel 及合法星期日鍵，超過兩週或未來週一律拒絕。</summary>
    public Task<bool> TryBackfillAsync(AttendanceScope scope, string channelId, Guid leaderId, Guid memberId,
        Guid groupId, DateTime localSunday, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Validate();
        CheckInService.ValidateWeek(localSunday);
        if (!IsValidChannelId(channelId) || leaderId == Guid.Empty || memberId == Guid.Empty || groupId == Guid.Empty)
            throw new ArgumentException("小組代登缺正式識別。");
        var now = clock.UtcNow.ToUniversalTime();
        var current = CheckInService.LocalSunday(clock, now);
        var days = (current - localSunday).TotalDays;
        if (days is < 0 or > 14)
            return Task.FromResult(false);

        const AttendanceMeeting meeting = AttendanceMeeting.SmallGroup;
        var id = CheckInService.RecordId(scope, memberId, meeting, localSunday);
        return writer.TryRecordAsync(channelId,
            leaderId, new AttendanceRecord(id, scope, memberId, groupId, meeting, localSunday, now), cancellationToken);
    }

    /// <summary>只接受 LIFF Host 使用的有界 ASCII Messaging Channel ID，拒絕空值及混淆輸入。</summary>
    private static bool IsValidChannelId(string channelId) =>
        channelId is { Length: > 0 and <= 32 } && channelId.All(character => character is >= '0' and <= '9');
}
