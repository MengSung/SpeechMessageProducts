/*
檔案整體說明
目的與定位：G1-7 固定測試組織的 F9 明選持久接點，實作 `IRegistrationReviewSelectionStore`。
主要功能與流程：以當次審核人、固定組織、教會與現行 Channel 驗證教會級 F8 Update，
再借用 MenuJobChannelAuthority 的單次 SDK 租約，使用 `D365RegistrationDraftStore` 核對原 F9、
原草稿、正式候選、明示新建及 RowVersion。唯一寫入是原草稿 `new_payload` 的 IfRowVersionMatches，
成功後在同租約讀回同一審核人及選擇版次，並在釋放租約後重查 F8 與 Channel。
使用邊界與維護：本類固定使用排程 Host 的 GoodShepherd2 組織，不接收客戶端組織或 Channel 作路由，
不建立 D365 結構、不建立 F9 決定、不綁定 Contact、不寫稽核，也不登記背景工作。SDK 租約由
`MenuJobChannelAuthority` 單次擁有並於 callback 返回後歸還。逾時或回覆遺失不更換草稿／作業鍵；
相同明選重送先讀原草稿，已保存時回原版次。這是明選保存，不授權後續決定；原 F9 決定由
`D365RegistrationReviewDecisionStore` 在固定 goodshepherd20 組態下另以 scoped 服務註冊，並將決定、Contact、稽核及草稿終態組成單一候選交易。離線組合測試只驗 Host 解析與合成 SDK request，LiveGS2 及新鮮已發布 metadata 讀回仍另行驗收。
*/
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>沿原草稿 RowVersion 保存已授權的明確 Contact 選擇或新建意圖。</summary>
/// <param name="access">Host 擁有的 F8 權限查詢，僅借用以重驗教會級 Update。</param>
/// <param name="authority">Host 擁有的固定組織／Channel SDK 租約 owner。</param>
/// <param name="deployment">不可由呼叫端變更的產品及 D365 組織。</param>
/// <param name="clock">Host 持有的 UTC 時鐘。</param>
internal sealed class D365RegistrationReviewSelectionStore(IAccessPolicy access,
    MenuJobChannelAuthority authority, SchedulingOptions deployment, TimeProvider clock)
    : IRegistrationReviewSelectionStore
{
    private readonly IAccessPolicy access = access ?? throw new ArgumentNullException(nameof(access));
    private readonly MenuJobChannelAuthority authority = authority ?? throw new ArgumentNullException(nameof(authority));
    private readonly SchedulingOptions deployment = deployment is not null &&
        deployment.Product == GoodShepherd2Product.Name && deployment.OrganizationId == VerseSeedImporter.TestOrganizationId
            ? deployment
            : throw new InvalidOperationException("明選資料層僅允許固定 goodshepherd20 測試部署。");
    private readonly TimeProvider clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>
    /// 驗證審核人及固定測試範圍，僅 CAS 寫入原草稿明選。重送讀回同一版次；此操作不提交原 F9 決定。
    /// </summary>
    /// <param name="actor">由已驗 LIFF 身分建立的當次操作者，不接受用戶端權限或教會欄位。</param>
    /// <param name="approvalId">由伺服器路由取得的原 F9 識別，僅用來查原案。</param>
    /// <param name="draftVersion">管理清單回傳的原草稿版本，必須在 callback 內再次核對。</param>
    /// <param name="selectedContactId">明選的既有教會 Contact；沒有候選時應為 null。</param>
    /// <param name="createNew">只有明確選取新建時為 true，不能以 null 代表預設核准。</param>
    /// <param name="ct">呼叫端取消訊號；同步 SDK 完整返回後才歸還租約。</param>
    /// <returns>已保存的原選擇版次；身份、範圍、原案或版本不符時回 null。</returns>
    public async Task<long?> SaveAsync(Actor actor, Guid approvalId, long draftVersion, Guid? selectedContactId,
        bool createNew, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor is null || actor.Product != GoodShepherd2Product.Name || actor.ContactId == Guid.Empty ||
            actor.TenantId == Guid.Empty || approvalId == Guid.Empty || draftVersion <= 0 ||
            deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId == Guid.Empty ||
            !await CanReviewAsync(actor, ct).ConfigureAwait(false))
            return null;

        var jobScope = new JobScope(GoodShepherd2Product.Name, deployment.OrganizationId, actor.TenantId);
        if (authority.ResolveCurrent(jobScope, ct) is not { } channel)
            return null;

        var result = authority.WithCurrentChannel(jobScope, channel.Id, (service, current, token) =>
        {
            if (current != channel)
                return null;

            var prepared = D365RegistrationDraftStore.PrepareSelectionWrite(service,
                new InviteScope(actor.TenantId, current.Id), approvalId, actor.ContactId, draftVersion,
                selectedContactId, createNew, clock.GetUtcNow(), token);
            if (prepared is null)
                return null;
            if (prepared.DraftUpdate is { } update && service.Execute(update) is not UpdateResponse)
                return null;

            var committed = D365RegistrationDraftStore.ReadDecisionSelection(service,
                new InviteScope(actor.TenantId, current.Id), approvalId, actor.ContactId,
                prepared.SelectionVersion, clock.GetUtcNow(), token);
            return committed is { } selection && selection.SelectionVersion == prepared.SelectionVersion &&
                selection.ContactId == selectedContactId
                ? new SelectionResult(selection.SelectionVersion, selection.ContactId)
                : null;
        }, ct);

        if (result is null || !await CanReviewAsync(actor, ct).ConfigureAwait(false))
            return null;
        return authority.ResolveCurrent(jobScope, ct) == channel ? result.Version : null;
    }

    /// <summary>只接受固定功能的教會級 Update，不能以較窄角色或其他產品權限讀寫選擇。</summary>
    private async Task<bool> CanReviewAsync(Actor actor, CancellationToken ct) =>
        await access.AuthorizeAsync(actor, RegistrationReviewHandler.Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false) is
            { Allowed: true, Scope: ScopeLevel.Tenant };

    /// <summary>由本次租約 callback 交回的已重讀版次，不包含 SDK 或權限狀態。</summary>
    private sealed record SelectionResult(long Version, Guid? ContactId);
}
