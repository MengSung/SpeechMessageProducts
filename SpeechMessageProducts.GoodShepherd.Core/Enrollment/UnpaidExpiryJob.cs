/*
 * 檔案整體說明
 * 目的與定位：G2-5 的一次性逾期作業只取消確定未付款的報名並原子回補席位。
 * 主要流程：以原會友與報名主鍵重查權威付款及截止時間，確定未傳輸或銀行已明確拒絕才取消。
 * 使用邊界與維護：排程層須由固定產品的 F4 以已驗原報名建立唯一工作。本類別不啟動計時器、HTTP、
 * 背景或新交易，呼叫範圍內完整等待、傳遞取消。遇未知保留原席與原單供權威對帳，重播不重複釋放。
 * 合成測試覆蓋到期前界線、確定未付款、未知及同一作業重播。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Enrollment;

/// <summary>處理 F4 喚醒的原報名，資料端決定原子取消與回補。</summary>
public sealed class UnpaidExpiryJob(ICoursePaymentStore store)
{
    /// <summary>重查已保存的截止及付款狀態；沒有權威證據時保留座位。</summary>
    public async Task<CoursePaymentSnapshot?> ExpireAsync(CourseMemberScope member, Guid enrollmentId,
        DateTimeOffset utcNow, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (utcNow.Offset != TimeSpan.Zero)
            throw new ArgumentException("Use an authoritative UTC clock.", nameof(utcNow));
        var original = await store.ReadForMemberAsync(member, enrollmentId, ct).ConfigureAwait(false);
        if (original is null)
            return null;
        CoursePaymentService.RequireOriginal(original);
        if (original.Enrollment.Member != member || original.Enrollment.Id != enrollmentId)
            throw new InvalidOperationException("The expiry work did not match its original enrollment.");

        if (utcNow < original.DueAtUtc || original.Enrollment.Status != CourseEnrollmentStatus.Unpaid ||
            original.Stage is not (CoursePaymentStage.NotSubmitted or CoursePaymentStage.Rejected))
            return original;

        return await CoursePaymentService.UpdateAsync(store, original, CoursePaymentStage.Cancelled,
            CourseEnrollmentStatus.Cancelled, true, ct).ConfigureAwait(false);
    }
}
