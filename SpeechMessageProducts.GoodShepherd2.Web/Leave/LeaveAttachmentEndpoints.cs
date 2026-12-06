/*
 * 檔案整體說明
 * 目的與定位：G3-4 私有醫療附件的 HTTP 邊界；檔案不在 wwwroot，讀取只限當前有效簽核人。
 * 主要功能與流程：上傳只接單一有界 raw stream，權威先建立原附件鍵並重驗本人與狀態，然後才寫 blob。
 * 下載由 F6 已驗教會及同工、同案 metadata 與 F9 有效授權確認，返回下載串流而非公開連結。
 * 使用邊界與維護：不採瀏覽器檔名或精確媒體型別當儲存路徑。結果皆禁快取，禁止 MIME sniff 及範圍探測。
 * 資源與清理：Host 擁有輸入；結果 writer 擁有成功返回的可讀串流並在傳輸／取消後釋放。錯誤不自行刪可能已提交的附件，
 * 權威以原鍵查回狀態並由 F4 精確清理。合成測試使用臨時資料及可核對的當次授權。
 */
using Microsoft.Net.Http.Headers;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Leave;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>只處理屬同一已驗教會及請假單的限定附件操作。</summary>
internal static class LeaveAttachmentEndpoints
{
    /// <summary>本人上傳需通過 F8、尺寸及固定媒體型別，權威先確定原案及唯一鍵才允許持久化。</summary>
    internal static async Task<IResult> UploadAsync(Guid id, HttpContext context)
    {
        if (LeaveEndpoints.ReadScope(context) is not { } scope ||
            !await LeaveEndpoints.AuthorizeAsync(context, scope, LeaveEndpoints.ApplyFeature, AccessOperation.Update,
                forSelf: true).ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<ILeaveAttachmentUpload>() is not { } upload)
            return LeaveEndpoints.Unavailable();
        if (context.Request.ContentLength > FileSystemPrivateAttachmentStore.DefaultMaximumBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var media) ||
            media.MediaType.Value is not ("application/octet-stream" or "application/pdf" or "image/jpeg" or "image/png"))
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);

        LeaveAttachmentKey? key;
        try
        {
            key = await upload.SaveForApplicantAsync(scope, id, context.Request.Body, context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (PrivateAttachmentContentException fault)
        {
            return fault.IsTooLarge ? Results.StatusCode(StatusCodes.Status413PayloadTooLarge) : Results.BadRequest();
        }
        if (key is not { } saved) return Results.NotFound();
        if (saved.TenantId != scope.TenantId || saved.RequestId != id || saved.AttachmentId == Guid.Empty)
            throw new InvalidOperationException("The private attachment result is out of scope.");
        return Results.Ok(new { attachmentId = saved.AttachmentId });
    }

    /// <summary>讀取由當前 F9 簽核授權兩次檢查保護的私有檔案，無授權或無資料同回 404。</summary>
    internal static async Task<IResult> DownloadAsync(Guid id, Guid attachmentId, HttpContext context)
    {
        if (LeaveEndpoints.ReadScope(context) is not { } scope)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id == Guid.Empty || attachmentId == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<LeaveAttachmentAccessService>() is not { } access)
            return LeaveEndpoints.Unavailable();

        var owned = await access.OpenReadAsync(new LeaveAttachmentKey(scope.TenantId, id, attachmentId),
            scope.ContactId, context.RequestAborted).ConfigureAwait(false);
        if (owned is null) return Results.NotFound();
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(owned, "application/octet-stream", "leave-attachment", enableRangeProcessing: false);
    }
}

/// <summary>由權威依本人及實際工單保留精確附件鍵，處理同案回覆遺失與恢復的唯一寫入 owner。</summary>
internal interface ILeaveAttachmentUpload
{
    /// <summary>使用權威附件預留、檔案原子寫入與 metadata 確認。輸入流由 HTTP 擁有且上傳大小須受界。</summary>
    Task<LeaveAttachmentKey?> SaveForApplicantAsync(LeaveActorScope applicant, Guid requestId, Stream content,
        CancellationToken cancellationToken);
}
