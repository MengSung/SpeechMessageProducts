/*
檔案整體說明
目的與定位：G2-5 會友課程 API 的 F3 scope adapter，將已通過 F6 的 Actor 解析為教會、Channel 與 Contact 三元範圍。
主要功能與流程：先要求固定 GoodShepherd2 產品與非空正式主鍵，再委派 MenuJobChannelAuthority 依 goodshepherd20 當前配發讀回 Channel，
成功才建立脫離式 CourseMemberScope。此流程不接受瀏覽器傳入的教會或 Channel，也不使用 Contact 名稱推導歸屬。
使用邊界與維護：Actor 必須由既有 LIFF authentication filter 產生；課程端點會再次比較回傳教會與 Contact。每次查詢由 authority 借用新的 Dataverse lease，
本 adapter 不持有連線、身份快照、快取或跨請求狀態。無有效測試 Channel 時回 null，SDK 故障沿 authority 的共用錯誤路徑傳遞。
驗證方式：課程 endpoint 的 Program-backed Host 使用各自注入的合成 scope resolver；LiveGS2 配發讀回仍須依 G2-5 實機步驟驗證。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>以已驗 Actor 和 F3 權威 Channel 配發解析當次課程會員範圍，不保存租戶資料。</summary>
internal sealed class CourseScopeResolver(MenuJobChannelAuthority channels) : ICourseScopeResolver
{
    /// <summary>只回傳固定產品、有效教會及正式 Contact 的當次課程範圍。</summary>
    /// <param name="actor">由 F6 filter 驗證的當前使用者，不接受呼叫端自行組裝的 Actor。</param>
    /// <param name="ct">本次 HTTP 請求取消權杖，傳遞至 F3 權威讀取。</param>
    /// <returns>已從權威服務讀回 Channel 的會員範圍，查無或不符時為空。</returns>
    public Task<CourseMemberScope?> ReadAsync(Actor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ct.ThrowIfCancellationRequested();
        if (actor.Product != GoodShepherd2Product.Name || actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty)
            return Task.FromResult<CourseMemberScope?>(null);

        var job = new JobScope(GoodShepherd2Product.Name,
            D365TenantApplicationAccountLookup.TestOrganizationId, actor.TenantId);
        var channel = channels.ResolveCurrent(job, ct);
        return Task.FromResult(channel is { } current && current.Id != Guid.Empty
            ? new CourseMemberScope(actor.TenantId, current.Id, actor.ContactId)
            : null);
    }
}
