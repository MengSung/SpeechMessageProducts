/*
檔案整體說明
目的與定位：G2-4 每次 F4 祝福通知的 Core 流程。重驗候選與本人授權，取得同日限額槽位才委派 F5。
主要功能與流程：同教會、同人、同類型、同年只用一個原意圖。既有在途或未知只查原鍵，即使過日或
換日期也不開新意圖。真正新案才重讀同一 Contact 的原日期、當天、個人明確開啟、適用同意、角色、
教會開關及有效綁定，選與上次不同的卡，再以原子保留取得唯一發送權。只有已確認接受才計送出。
使用邊界與維護：真正 F4、權威資料、額度交易與 F5 由部署擁有，Core 只保存借用介面，不持有連線、
識別快取、token、計時器或背景工作。資料在當次呼叫使用，既有原案只以已驗正式範圍查回。
保留、最後送前重驗授權、外部結論與原鍵查回，各由相應 adapter 實作其原子性、逾時及資源排空。
發送例外會保留單一 claim 和額度，不把不明結果當成失敗。回執確認後由持久端使用獨立有界期限完成，
避免 caller 的晚到取消抹去已知結果。合成測試保護撤權、並行、未知與跨教會。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.Greeting;

/// <summary>CR-B-004 的逐會友三態。只有已證實來源的 Enabled 允許進入下一重驗。</summary>
public enum GreetingPreference
{
    /// <summary>歷史原值未設定，不回填，不推播。</summary>
    Unset = 0,
    /// <summary>本人已明確關閉，不推播。</summary>
    Disabled = 1,
    /// <summary>本人已明確開啟，仍需通過全部其他條件。</summary>
    Enabled = 2
}

/// <summary>一次已驗、完整且不含聯絡欄位的發送授權投影。來源必須逐次縱向核對組織、教會及 Contact。</summary>
/// <param name="Scope">以固定部署和實際關聯驗證的教會。</param>
/// <param name="ContactId">候選正式識別，回讀端不可代入其他人的結果。</param>
/// <param name="OriginalDate">該類型原日期，不以目前排程反推。</param>
/// <param name="Preference">明確三態偏好，未知格式應由 adapter 阻擋。</param>
/// <param name="ChurchEnabled">教會曾核定允許該類祝福。</param>
/// <param name="HasApplicableConsent">本次目的適用的正式同意仍然有效。</param>
/// <param name="HasActiveBinding">本人在同一有效教會 Channel 的綁定目前有效。</param>
/// <param name="RoleLevel">正式角色權威映射 10 到 80。無可證明等級時為空。</param>
/// <param name="MinimumRoleLevel">教會分項政策的最低角色等級。</param>
/// <param name="MaximumPerDay">同一教會當日上限，空值只代表權威已設定不限。</param>
/// <param name="PolicyVersion">原子額度與發送時重新核對的教會政策版本。</param>
/// <param name="CardCodes">該教會及事件的核定卡片已驗清冊。</param>
/// <param name="PreviousAcceptedCard">同一正式年意圖的前一年已送牌卡，成功查無時才可以空。</param>
public readonly record struct GreetingAuthorization(GreetingScope Scope, Guid ContactId, DateTime? OriginalDate,
    GreetingPreference Preference, bool ChurchEnabled, bool HasApplicableConsent, bool HasActiveBinding,
    int? RoleLevel, int MinimumRoleLevel, int? MaximumPerDay, int PolicyVersion,
    IReadOnlyList<string> CardCodes, string? PreviousAcceptedCard)
{
    /// <summary>不要將原生日、使用者資格或資料鍵隨一般格式化外洩。</summary>
    public override string ToString() => nameof(GreetingAuthorization);
}

/// <summary>仍由正式資料服務授權的最新純值讀回。沒有可授權的會友或政策才能返回空，故障須拋出。</summary>
public interface IGreetingAuthority
{
    /// <summary>正式組織、當下教會與 Contact 歸屬、同意、綁定、角色與卡片來源須重新驗證後交付。</summary>
    Task<GreetingAuthorization?> ReadAsync(GreetingScheduleCandidate candidate, CancellationToken ct);
}

/// <summary>可交部署 F5 adapter 的原操作。沒有 token 或收件人值，應由最後一刻的權威查證取得。</summary>
/// <param name="Claim">只由當次原子額度勝者取得，可導出固定 F5 鍵。</param>
/// <param name="Schedule">原排程資料，送前必須再核對正式綁定與日期版次並確認台北當天。</param>
/// <param name="PolicyVersion">送前須重新核對的教會政策版本。</param>
public readonly record struct GreetingDeliveryCommand(GreetingClaim Claim, GreetingScheduleCandidate Schedule, int PolicyVersion);

/// <summary>只有具權威結論才允許更新持久額度、已送計數或略過結果。</summary>
public enum GreetingDeliveryOutcome
{
    /// <summary>送達狀態未確認。保留原槽及原發送鍵。</summary>
    Unknown = 0,
    /// <summary>已確認 LINE 接受該原操作，不能解讀為實際手機送達。</summary>
    Accepted,
    /// <summary>具可靠證據證明未接受，可釋放原保留槽。</summary>
    RejectedBeforeAcceptance,
    /// <summary>送前已明確撤權且未發送，可釋放原保留槽。</summary>
    AuthorizationRevoked
}

/// <summary>部署借用現有 F5 發送與權威同鍵查回，各自完整排空。</summary>
public interface IGreetingDelivery
{
    /// <summary>只接受原保留擁有者，在正式輸出前重新驗當下政策、本人開啟、同意、角色、日期版次、
    /// 綁定及配發。使用原年意圖鍵，重新核對後不能改送其他人。競爭下無法保證撤權邊界時須停用。</summary>
    Task<GreetingDeliveryOutcome> SendAuthorizedAsync(GreetingDeliveryCommand command, CancellationToken ct);

    /// <summary>依原意圖純查具權威的 F5 或原回執狀態。查無不是未接受，可能在途，必須留 Unknown。
    /// 不得呼叫新的 Send、改鍵、換卡或依當下綁定把舊操作重新定向。</summary>
    Task<GreetingDeliveryOutcome> ReconcileAsync(GreetingClaim claim, CancellationToken ct);
}

/// <summary>提供 F4 轉接可觀察的 Core 決策，所有值只依正式持久狀態或明確無新工作。</summary>
public enum GreetingJobOutcome
{
    /// <summary>本次不應發送，或持久記錄確認略過。</summary>
    Skipped,
    /// <summary>新完成或查回 LINE 已接受原案。</summary>
    Accepted,
    /// <summary>原年意圖已記錄接受，本次沒有第二次發送。</summary>
    AlreadyRecorded,
    /// <summary>原案尚未知，必須維持同鍵對帳。</summary>
    ReconciliationRequired,
    /// <summary>權威已確認發送失敗且沒有接受。</summary>
    Failed
}

/// <summary>發送工作只借用時鐘、權威與持久擁有者，不保存 Contact 或尚未提交的共享狀態。</summary>
/// <param name="clock">既有 Host 擁有的教會時鐘。執行時計算台北本地日。</param>
/// <param name="authority">與現行組織、教會、角色與本人綁定相符的權威讀回。</param>
/// <param name="cap">唯一原子額度及年意圖擁有者的純值守門。</param>
/// <param name="delivery">由部署實作，提供最後重驗、固定 F5 原鍵與純讀對帳。</param>
public sealed class GreetingJob(IChurchClock clock, IGreetingAuthority authority, GreetingCap cap, IGreetingDelivery delivery)
{
    /// <summary>重驗原候選、授權與唯一年度意圖。已存在的未知列只查原鍵，新的工作必須持有原子額度。</summary>
    public async Task<GreetingJobOutcome> ExecuteAsync(GreetingScheduleCandidate candidate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var date = candidate.OccurrenceDate;
        var intent = new GreetingIntent(candidate.Scope, candidate.ContactId, candidate.Kind, date.Year);
        _ = intent.GetRetryKey();
        if (date.Kind != DateTimeKind.Unspecified || date.TimeOfDay != TimeSpan.Zero ||
            candidate.RunAtUtc.Offset != TimeSpan.Zero || candidate.DateVersion == Guid.Empty ||
            candidate.BusinessKey != GreetingPlanner.BusinessKey(candidate.DateVersion, date) ||
            clock.ToChurchTime(candidate.RunAtUtc.UtcDateTime, "Asia/Taipei").Date != date)
            throw new ArgumentException("祝福工作候選的日期或原鍵不符。", nameof(candidate));

        // 已在途的年意圖即使改日期也只查回原鍵，新的日期版次不能發出另一則同年度祝福。
        var existing = await cap.ReadAsync(intent, ct).ConfigureAwait(false);
        if (existing is { } reservation)
            return await ResolveExistingAsync(reservation, ct).ConfigureAwait(false);

        var now = clock.UtcNow;
        if (now < candidate.RunAtUtc || clock.ToChurchTime(now.UtcDateTime, "Asia/Taipei").Date != date)
            return GreetingJobOutcome.Skipped;

        var read = await authority.ReadAsync(candidate, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (read is not { } accepted)
            return GreetingJobOutcome.Skipped;
        if (accepted.Scope != intent.Scope || accepted.ContactId != intent.ContactId ||
            accepted.MinimumRoleLevel is < 10 or > 80 || accepted.MaximumPerDay is <= 0 ||
            accepted.PolicyVersion <= 0 || accepted.RoleLevel is < 10 or > 80 ||
            accepted.Preference is < GreetingPreference.Unset or > GreetingPreference.Enabled)
            throw new InvalidOperationException("祝福權威資料的範圍或政策不符。");

        if (!accepted.ChurchEnabled || accepted.Preference != GreetingPreference.Enabled ||
            !accepted.HasApplicableConsent || !accepted.HasActiveBinding || accepted.RoleLevel is not { } role ||
            role < accepted.MinimumRoleLevel ||
            GreetingPlanner.DateVersion(intent.Scope, intent.ContactId, intent.Kind, accepted.OriginalDate) != candidate.DateVersion ||
            GreetingPlanner.InYear(accepted.OriginalDate.GetValueOrDefault(), intent.Year) != date)
            return GreetingJobOutcome.Skipped;

        var card = GreetingCardPicker.Pick(accepted.CardCodes, accepted.PreviousAcceptedCard);
        if (card is null)
            return GreetingJobOutcome.Skipped;

        var request = new GreetingReserveRequest(intent, date, card, accepted.MaximumPerDay, accepted.PolicyVersion);
        var claimed = await cap.ReserveAsync(request, ct).ConfigureAwait(false);
        if (claimed.State != GreetingReservationState.Acquired)
            return await ResolveExistingAsync(claimed, ct).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();
        var result = await delivery.SendAuthorizedAsync(new GreetingDeliveryCommand(claimed.Claim,
            candidate, accepted.PolicyVersion), ct).ConfigureAwait(false);
        return await FinishAsync(claimed.Claim, result).ConfigureAwait(false);
    }

    /// <summary>未知的既有列只向部署權威查原鍵，終態直接交同一固定分類。</summary>
    private async Task<GreetingJobOutcome> ResolveExistingAsync(GreetingReservation reservation, CancellationToken ct)
    {
        switch (reservation.State)
        {
            case GreetingReservationState.Accepted:
                return GreetingJobOutcome.AlreadyRecorded;
            case GreetingReservationState.Skipped:
                return GreetingJobOutcome.Skipped;
            case GreetingReservationState.Failed:
                return GreetingJobOutcome.Failed;
            case GreetingReservationState.Pending:
                ct.ThrowIfCancellationRequested();
                var outcome = await delivery.ReconcileAsync(reservation.Claim, ct).ConfigureAwait(false);
                return await FinishAsync(reservation.Claim, outcome).ConfigureAwait(false);
            default:
                throw new InvalidOperationException("不允許重新取得既有的祝福原意圖。");
        }
    }

    /// <summary>未明狀態保留原始保留槽，只有已證實終態才交同一 claim 完成。</summary>
    private async Task<GreetingJobOutcome> FinishAsync(GreetingClaim claim, GreetingDeliveryOutcome outcome)
    {
        var result = outcome switch
        {
            GreetingDeliveryOutcome.Unknown => GreetingJobOutcome.ReconciliationRequired,
            GreetingDeliveryOutcome.Accepted => GreetingJobOutcome.Accepted,
            GreetingDeliveryOutcome.RejectedBeforeAcceptance => GreetingJobOutcome.Failed,
            GreetingDeliveryOutcome.AuthorizationRevoked => GreetingJobOutcome.Skipped,
            _ => throw new InvalidOperationException("祝福傳輸回執超出已核定狀態。")
        };
        if (outcome != GreetingDeliveryOutcome.Unknown)
            await cap.CompleteAsync(claim, outcome).ConfigureAwait(false);
        return result;
    }
}
