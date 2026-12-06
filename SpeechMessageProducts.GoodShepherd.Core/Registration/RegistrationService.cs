/*
檔案整體說明
目的與定位：串接 G1-7 姓名電話註冊的候選比對與待審儲存，落實 GS-D4 的人工審核規則。
主要功能與流程：確認伺服器作業身分與資料形狀，在授權教會有界查詢。零筆、單筆或多筆命中
均提交同一類待審命令。只有儲存層確認原作業及範圍才回傳正式審核識別。
使用邊界與維護：產品及組織由 Host 綁定，教會、Channel 和 LINE 主體由伺服器驗證。
資料只在該次呼叫及儲存所需範圍使用，服務不記錄個資、不保存候選、不建立連線或背景工作。
儲存層擁有讀寫租約並在返回前排空。提交結果未明時按原作業查證，不由本服務自行重試。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;

namespace SpeechMessageProducts.GoodShepherd.Core.Registration;

/// <summary>已核身的註冊送審命令，僅姓名及電話取自表單。</summary>
/// <param name="Scope">伺服器確認的教會及正式 Channel。</param>
/// <param name="LineUserId">本次已驗事件或 LIFF 身分。</param>
/// <param name="OperationId">伺服器產生的穩定作業識別，重試沿用。</param>
/// <param name="Name">尚未核准的姓名。</param>
/// <param name="Phone">尚未核准的電話。</param>
public sealed record RegistrationRequest(InviteScope Scope, string LineUserId, Guid OperationId, string Name, string Phone)
{
    /// <summary>一般診斷只顯示型別名稱，避免輸出個資。</summary>
    public override string ToString() => nameof(RegistrationRequest);
}

/// <summary>權威資料來源的操作內候選批次，截斷時整批拒絕。</summary>
/// <param name="Records">來源在單次操作內提供且不再修改的授權範圍投影。</param>
/// <param name="HasMoreRecords">資料來源尚有未讀取結果。</param>
public sealed record RegistrationCandidateBatch(IReadOnlyList<RegistrationCandidate> Records, bool HasMoreRecords)
{
    /// <summary>診斷不展開原始候選集合。</summary>
    public override string ToString() => nameof(RegistrationCandidateBatch);
}

/// <summary>只供待審儲存的單次命令，候選身分只是提示，審核仍須重驗歸屬。</summary>
/// <param name="Scope">已驗證的教會及正式 Channel。</param>
/// <param name="LineUserId">原作業的已驗主體。</param>
/// <param name="OperationId">同一註冊意圖共用的穩定識別。</param>
/// <param name="Name">正規化姓名。</param>
/// <param name="Phone">正規化電話。</param>
/// <param name="CandidateContactIds">同教會符合條件的唯讀正式 Contact ID。</param>
public sealed record PendingRegistration(InviteScope Scope, string LineUserId, Guid OperationId, string Name, string Phone,
    IReadOnlyList<Guid> CandidateContactIds)
{
    /// <summary>一般插值不輸出個資或候選識別。</summary>
    public override string ToString() => nameof(PendingRegistration);
}

/// <summary>已保存的待審作業透過正式識別與原作業及範圍關聯。</summary>
/// <param name="Scope">權威儲存確認的範圍。</param>
/// <param name="OperationId">權威儲存確認的原作業。</param>
/// <param name="ReviewId">待審案件的正式主鍵。</param>
public sealed record RegistrationReviewReceipt(InviteScope Scope, Guid OperationId, Guid ReviewId);

/// <summary>以固定部署及已確認主體提供有界候選與持久送審。</summary>
public interface IRegistrationReviewStore
{
    /// <summary>只查已授權教會內符合查詢條件的 Contact，超出批次上限須回報截斷。</summary>
    Task<RegistrationCandidateBatch> ReadCandidatesAsync(InviteScope scope, string name, string phone,
        CancellationToken cancellationToken);

    /// <summary>
    /// 在持久邊界重驗教會、Channel、主體及候選。以伺服器作業識別建立或讀回同一待審案，
    /// 同鍵不符原提交範圍、主體或內容須拒絕，索引及待審意圖須共同保存。未知提交拋回原例外，
    /// 儲存端等候已開始的操作結束並歸還資源。此方法不授權任何 Contact 綁定。
    /// </summary>
    Task<RegistrationReviewReceipt> SavePendingAsync(PendingRegistration review, CancellationToken cancellationToken);
}

/// <summary>協調一次會員註冊送審。每次呼叫都使用原作業，服務只借用儲存依賴。</summary>
public sealed class RegistrationService(IRegistrationReviewStore store)
{
    /// <summary>零筆或多筆匹配均走待審。回執須符合原範圍及作業，呼叫端不會收到候選清單。</summary>
    public async Task<Guid> SubmitAsync(RegistrationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request is null || request.Scope.ChurchId == Guid.Empty || request.Scope.ChannelId == Guid.Empty ||
            request.OperationId == Guid.Empty || !IsLineUser(request.LineUserId))
            throw new ArgumentException("註冊送審範圍或作業識別無效。", nameof(request));

        var (name, phone) = CandidateMatcher.Normalize(request.Name, request.Phone);
        var batch = await store.ReadCandidatesAsync(request.Scope, name, phone, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("沒有會友候選讀回結果。");
        var candidates = CandidateMatcher.FindForReview(request.Scope.ChurchId, name, phone, batch.Records, batch.HasMoreRecords,
            cancellationToken);
        var review = new PendingRegistration(request.Scope, request.LineUserId, request.OperationId, name, phone, candidates);
        cancellationToken.ThrowIfCancellationRequested();
        var receipt = await store.SavePendingAsync(review, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (receipt is null || receipt.Scope != request.Scope || receipt.OperationId != request.OperationId ||
            receipt.ReviewId == Guid.Empty)
            throw new InvalidOperationException("註冊送審回執與原作業不符。");
        return receipt.ReviewId;
    }

    /// <summary>限制伺服器已驗 LINE 主體的形狀，授權仍須由呼叫端及儲存實作確認。</summary>
    private static bool IsLineUser(string? value)
    {
        if (value is not { Length: 33 } || value[0] != 'U')
            return false;
        for (var i = 1; i < value.Length; i++)
            if (value[i] is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }
}
