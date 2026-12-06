/*
檔案整體說明

目的與定位：串接 G1-6 教會設定異動所需的 LIFF 主體、即時 F8 權限與已驗證的
Dataverse 組織。業務端點完成各卡欄位驗證後，透過本服務提交設定與稽核。

主要功能與流程：從當次已驗 LIFF 主體取得正式教會及 Contact，以固定產品及設定表
作為 F8 權限代碼。讀取、新增及修改分別檢查，須具整個教會範圍才借用 SDK。借入後先驗
WhoAmI 組織，同一租約內執行設定與稽核交易、牧養樹讀寫、角色查詢、授予或停用。無效權限及錯誤組織不交付資料。Logo 素材
沿用 C-036 平台登記的伺服器作業識別，與換版意圖、推播來源及稽核一起提交。續排須先讀回已提交版本，再在設定租約外核對 Channel 與排程。
追蹤發布前先授權 F8。發起後的恢復重新授權，透過 D365 唯讀查證取得同一作業及素材版本。
主題色派工核對已提交的原作業與色值，允許同一作業延續至其他設定更新後的版本。
角色交易的宮格意圖與稽核一併持久化；已配置同步處理器時，在歸還資料租約後才用原事件派工。

使用邊界與維護：固定組織來自受信任部署，角色名稱、路由與本文不構成授權。本服務
只借用容器擁有的 F8、時鐘和連線控制器，不保留主體、設定或權限結果。同步 SDK
完成後才歸還，取消不遺棄傳輸，未確認提交不重送。異常交既有 Host 共用診斷。
Logo 發布先以短期租約重驗同教會 Contact、帳戶產品與測試旗標，租約歸還後才進入 F7 素材登記。
*/
using System.Security.Cryptography;
using System.Text;
using SpeechMessage.Access;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>在即時 F8 授權與固定組織租約下執行單次教會設定儲存。</summary>
/// <param name="access">Host 既有 F8 授權服務，由容器擁有。</param>
/// <param name="manager">固定產品的 Dataverse 連線管理器，由 Host 擁有。</param>
/// <param name="clock">受信任時計，提供稽核時間。</param>
/// <param name="organizationId">受信任部署的正式組織 GUID，仍須和 WhoAmI 比對。</param>
/// <param name="roleMenuSchedule">僅在 Host 同時具備 F4 與權威宮格處理器時借用的立即派工服務。</param>
internal sealed class TenantSettingsHostService(IAccessPolicy access, IDataverseConnectionManager manager,
    TimeProvider clock, Guid organizationId, RoleMenuSyncSchedule? roleMenuSchedule = null)
{
    /// <summary>建立編輯比對標記，將既有表單綁定目前的部署組織、教會、登入主體與列版本。</summary>
    /// <param name="actor">目前已驗證的 LIFF 主體。</param>
    /// <param name="version">讀回或已提交的列版本。</param>
    /// <returns>有引號的 HTTP 實體標記。標記僅用於比對，寫入仍重新授權。</returns>
    internal string CreateEditTag(LiffActor actor, int version) => CreateEditTag(actor, version, SettingKeys.ChurchIdentity);

    /// <summary>產生牧養樹專用編輯標記，其他表單及使用者的標記不能用於此異動。</summary>
    internal string CreatePastoralEditTag(LiffActor actor, int version) => CreateEditTag(actor, version, SettingKeys.PastoralStructure);

    /// <summary>以獨立表單用途建立層名編輯標記，底層仍與節點交易使用同一牧養設定版號。</summary>
    internal string CreatePastoralLayerNamesEditTag(LiffActor actor, int version) => CreateEditTag(actor, version, "pastoral-layer-names");

    /// <summary>已核對即時 F8 與權威組織後，讀回目前層名及設定版本。</summary>
    internal async Task<PastoralLayerNamesView> ReadPastoralLayerNamesAsync(LiffActor liffActor, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Read, cancellationToken).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => PastoralLayerNamesView.FromStored(D365TenantSettingsStore.ReadSettingValue(
                service, organizationId, actor, SettingKeys.PastoralStructure, cancellationToken)), cancellationToken);
    }

    /// <summary>依權威教會及預期版本保存剛核對的層名，並與稽核同筆提交。</summary>
    internal Task<TenantSettingValue> SavePastoralLayerNamesAsync(LiffActor liffActor, PastoralLayerNamesEdit edit,
        CancellationToken cancellationToken)
    {
        if (!edit.IsValid())
            throw new ArgumentException("牧養層名輸入無效。", nameof(edit));
        return SaveAsync(liffActor, SettingKeys.PastoralStructure, edit.Merge, edit.ExpectedVersion, Guid.NewGuid(), cancellationToken);
    }

    /// <summary>產生綁定祝福設定卡、教會、主體與版本的編輯標記。</summary>
    internal string CreateBlessingEditTag(LiffActor actor, int version) => CreateEditTag(actor, version, SettingKeys.Blessing);

    /// <summary>以即時 F8 教會級角色查詢權限讀取完整角色清單，短期租約歸還後才返回。</summary>
    internal async Task<IReadOnlyList<RoleDirectoryEntry>> ReadRolesAsync(LiffActor liffActor, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Read, cancellationToken, D365RoleDirectory.EntityName)
            .ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365RoleDirectory.Read(service, actor, cancellationToken), cancellationToken);
    }

    /// <summary>以即時 F8 教會級指派讀取權限定位指定會友，回傳前核對兩端歸屬並歸還租約。</summary>
    internal async Task<IReadOnlyList<RoleAssignmentDirectoryEntry>> ReadRoleAssignmentsAsync(LiffActor liffActor,
        Guid contactId, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Read, cancellationToken, D365RoleDirectory.AssignmentEntityName)
            .ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365RoleDirectory.ReadAssignments(service, actor, contactId, cancellationToken), cancellationToken);
    }

    /// <summary>以當次 F8 教會級指派讀取權限查詢候選會友，歸還權威組織租約後才發布同教會純值。</summary>
    internal async Task<IReadOnlyList<RoleMemberSearchEntry>> SearchRoleMembersAsync(LiffActor liffActor,
        string name, CancellationToken ct)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Read, ct, D365RoleDirectory.AssignmentEntityName)
            .ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365RoleDirectory.SearchMembers(service, actor, name, ct), ct);
    }

    /// <summary>核發票證前驗證教會級 F8 權限並讀取固定組織的角色世代；提交時再核對權限及目標。</summary>
    internal async Task<int> ReadRoleChangeTicketRevisionAsync(LiffActor actor, RoleChangeOperation operation, CancellationToken ct)
    {
        var authority = await AuthorizeAsync(actor, operation.RequiredPermission, ct, D365RoleDirectory.AssignmentEntityName)
            .ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365RoleAssignmentStore.ReadRevisionForTicket(service, authority, ct), ct);
    }

    /// <summary>
    /// 首次授予使用 F8 教會級 Create，重新啟用使用 Update。透過固定組織租約驗證後執行同教會交易。
    /// 操作類型及事件由伺服器決定，短期資料租約歸還後才派出原事件。排程故障不會重送角色交易。
    /// </summary>
    internal async Task<Guid> GrantRoleAssignmentAsync(LiffActor liffActor, Guid memberId, Guid roleId,
        bool reactivate, Guid eventId, CancellationToken ct, int? expectedRevision = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(memberId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(roleId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(eventId, Guid.Empty);
        var operation = reactivate ? AccessOperation.Update : AccessOperation.Create;
        var actor = await AuthorizeAsync(liffActor, operation, ct, D365RoleDirectory.AssignmentEntityName)
            .ConfigureAwait(false);
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365RoleAssignmentStore.Grant(service, organizationId, actor, memberId, roleId, reactivate,
                eventId, clock.GetUtcNow(), ct, expectedRevision), ct);
        if (result.NeedsMenuSync && roleMenuSchedule is not null)
            await roleMenuSchedule.EnqueueAsync(organizationId, actor.TenantId, memberId, eventId, ct).ConfigureAwait(false);
        return result.AssignmentId;
    }

    /// <summary>
    /// 以即時 F8 教會級 Update 與 WhoAmI 確認範圍，再停用同教會指派及提交稽核。
    /// 原事件由伺服器配置，資料租約歸還後才派工。未知提交留待權威查證，不能未確認就向 F4 派工。
    /// </summary>
    internal async Task RevokeRoleAssignmentAsync(LiffActor liffActor, Guid assignmentId, Guid eventId, CancellationToken ct,
        int? expectedRevision = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(eventId, Guid.Empty);
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Update, ct, D365RoleDirectory.AssignmentEntityName)
            .ConfigureAwait(false);
        var pendingMember = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365RoleAssignmentStore.Revoke(service, organizationId, actor, assignmentId, eventId, clock.GetUtcNow(), ct,
                expectedRevision), ct);
        if (pendingMember is Guid memberId && roleMenuSchedule is not null)
            await roleMenuSchedule.EnqueueAsync(organizationId, actor.TenantId, memberId, eventId, ct).ConfigureAwait(false);
    }

    /// <summary>在即時 F8 與組織查核後讀回祝福表單，只在當次操作內解析設定資料。</summary>
    internal async Task<BlessingSettingsView> ReadBlessingAsync(LiffActor liffActor, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Read, cancellationToken).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => BlessingSettingsView.FromStored(D365TenantSettingsStore.ReadSettingValue(
                service, organizationId, actor, SettingKeys.Blessing, cancellationToken)), cancellationToken);
    }

    /// <summary>驗證當次新增或修改的權限，在同一教會的預期版本內保存祝福卡及稽核。</summary>
    internal Task<TenantSettingValue> SaveBlessingAsync(LiffActor liffActor, BlessingSettingsEdit edit,
        CancellationToken cancellationToken)
    {
        if (!edit.IsValid())
            throw new ArgumentException("祝福設定輸入無效。", nameof(edit));
        return SaveAsync(liffActor, SettingKeys.Blessing, edit.Merge, edit.ExpectedVersion, Guid.NewGuid(), cancellationToken);
    }

    /// <summary>在同一標記中繫結表單類型、部署組織、教會、主體與版本，不保存呼叫者資料。</summary>
    private string CreateEditTag(LiffActor actor, int version, string area)
    {
        var scope = FormattableString.Invariant($"{area}:{organizationId:D}:{actor.TenantId:D}:{actor.ContactId:D}:{version}");
        return "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope))) + "\"";
    }

    /// <summary>驗證當次 F8 讀取權及組織，取得所屬教會的識別卡編輯值。</summary>
    /// <param name="liffActor">共用 LIFF filter 驗證的當次主體。</param>
    /// <param name="cancellationToken">此操作的合作取消訊號。</param>
    /// <returns>短期租約已歸還後交付的可編輯欄位及來源列版本。</returns>
    internal async Task<ChurchIdentityView> ReadChurchIdentityAsync(LiffActor liffActor, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Read, cancellationToken).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365TenantSettingsStore.ReadChurchIdentity(service, organizationId, actor, cancellationToken),
            cancellationToken);
    }

    /// <summary>檢查牧養節點的整教會讀取權限，核對組織後交付完整樹，釋放租約後才返回。</summary>
    /// <param name="liffActor">由 LIFF 驗過的當次使用者與教會。</param>
    /// <param name="cancellationToken">當次合作式取消訊號。</param>
    /// <returns>通過租戶歸屬、正式識別與拓撲驗證的快照。</returns>
    internal async Task<PastoralTreeView> ReadPastoralTreeAsync(LiffActor liffActor, CancellationToken cancellationToken)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Read, cancellationToken, D365PastoralTreeStore.EntityName)
            .ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365PastoralTreeStore.Read(service, organizationId, actor, cancellationToken),
            cancellationToken);
    }

    /// <summary>即時檢查目標操作的整教會權限，配置新節點及稽核識別，再於已驗組織提交。</summary>
    /// <param name="liffActor">由 LIFF 驗過的當次主體與教會。</param>
    /// <param name="edit">已驗欄位的編輯要求。建立時無既有節點，搬移時有正式節點識別。</param>
    /// <param name="cancellationToken">當次合作式取消訊號，等待 SDK 返回後才歸還資源。</param>
    /// <returns>已確認結果的版本及節點正式識別。</returns>
    internal async Task<PastoralEditResult> EditPastoralTreeAsync(LiffActor liffActor, PastoralTreeEdit edit,
        CancellationToken cancellationToken)
    {
        var operation = edit.NodeId.HasValue ? AccessOperation.Update : AccessOperation.Create;
        var actor = await AuthorizeAsync(liffActor, operation, cancellationToken, D365PastoralTreeStore.EntityName)
            .ConfigureAwait(false);
        var nodeId = edit.NodeId ?? Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var at = clock.GetUtcNow();
        var version = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365PastoralTreeStore.Edit(service, organizationId, actor, nodeId,
                edit.Name, edit.ParentId, edit.ExpectedVersion, eventId, at, cancellationToken),
            cancellationToken);
        return new PastoralEditResult(version, nodeId);
    }

    /// <summary>依當次權威主體判定 F8 新增或修改權限，核對組織後交給設定交易。</summary>
    /// <param name="liffActor">共用 LIFF filter 在本次請求驗證的主體。</param>
    /// <param name="key">端點白名單確認的固定設定鍵。</param>
    /// <param name="payloadJson">端點完成各卡欄位驗證的設定內容。</param>
    /// <param name="expectedVersion">編輯起點的版本，確認新增時使用 0。</param>
    /// <param name="eventId">伺服器為同一操作配置的正式事件 ID。</param>
    /// <param name="cancellationToken">當次請求的取消訊號，不提前中止同步 SDK。</param>
    /// <returns>設定及稽核交易確認後的純值候選。</returns>
    internal Task<TenantSettingValue> SaveAsync(LiffActor liffActor, string key, string payloadJson,
        int expectedVersion, Guid eventId, CancellationToken cancellationToken) =>
        SaveAsync(liffActor, key, _ => payloadJson, expectedVersion, eventId, cancellationToken);

    /// <summary>只修改教會識別卡的名稱與主題色，同一版本已存的 Logo 及署名由伺服器保留。</summary>
    /// <param name="liffActor">當次驗證的主體。</param>
    /// <param name="edit">已解碼的欄位與預期版本。</param>
    /// <param name="cancellationToken">當次取消訊號。</param>
    /// <returns>已提交的設定版本。</returns>
    internal async Task<TenantSettingValue> SaveChurchIdentityAsync(LiffActor liffActor, ChurchIdentityEdit edit,
        CancellationToken cancellationToken)
    {
        // 先驗可編輯欄位，再檢查當次權限與版本。既有資料的故障仍交 Host 告警。
        try
        {
            TenantSettingsService.PrepareWrite(organizationId, new AuthorizedChurch(liffActor.TenantId),
                SettingKeys.ChurchIdentity, edit.Merge(null), 0, null);
        }
        catch (ArgumentException)
        {
            throw new ChurchIdentityInputException();
        }

        var operation = CreateThemeOperation(liffActor, edit);
        try
        {
            return await SaveAsync(liffActor, SettingKeys.ChurchIdentity, current => edit.Merge(current, operation),
                edit.ExpectedVersion, operation, cancellationToken).ConfigureAwait(false);
        }
        catch (TenantSettingVersionConflictException) when (edit.ExpectedVersion < int.MaxValue)
        {
            // 先前的設定提交可能成功而排程未確認。只允許同一主體的原送件讀回緊鄰的已提交版本。
            var actor = await AuthorizeAsync(liffActor, edit.ExpectedVersion == 0 ? AccessOperation.Create : AccessOperation.Update,
                cancellationToken).ConfigureAwait(false);
            var stored = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
                service => D365TenantSettingsStore.ReadChurchIdentityValue(service, organizationId, actor, cancellationToken),
                cancellationToken);
            if (stored?.Version == edit.ExpectedVersion + 1 && ChurchLogoRevision.ReadThemeOperation(stored) == operation)
                return stored;
            throw;
        }
    }

    /// <summary>將受信任的 F7 發布結果和同一次換版作業識別寫入既有教會識別版本。</summary>
    /// <param name="liffActor">當次 LIFF 主體，仍須重驗 F8 修改權限。</param>
    /// <param name="asset">已由 F7 發布的同教會素材。</param>
    /// <param name="operationId">上游從本次平台素材登記取得的伺服器作業識別，同時用於換版意圖與稽核。</param>
    /// <param name="expectedVersion">上傳前讀回的識別設定列版本。</param>
    /// <param name="cancellationToken">當次取消訊號。</param>
    /// <returns>素材及換版意圖已一同提交的設定列。</returns>
    internal Task<TenantSettingValue> SavePublishedLogoAsync(LiffActor liffActor, PublicAsset asset,
        Guid operationId, int expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedVersion);
        var revision = ChurchLogoRevision.FromPublished(liffActor.TenantId, asset, operationId);
        return SaveAsync(liffActor, SettingKeys.ChurchIdentity, revision.Merge, expectedVersion, operationId, cancellationToken, revision);
    }

    /// <summary>
    /// 先確認 LIFF 操作者與本產品測試教會仍屬同一權威範圍。歸還 SDK 租約後才登記與發布素材，
    /// 設定提交以新租約重驗，回覆未明時沿原作業唯讀查證。
    /// </summary>
    /// <param name="liffActor">伺服器已解析的 LIFF 主體，讀取來源前重驗 F8 修改權限。</param>
    /// <param name="operationId">伺服器核發並由上游於重試保留的唯一操作識別。</param>
    /// <param name="expectedVersion">首次設定提交須吻合的已授權識別卡版本。</param>
    /// <param name="source">由呼叫端擁有的單次可讀來源，已發起的原作業不再讀來源。</param>
    /// <param name="handler">借用 Host 的 F7 追蹤發布服務。</param>
    /// <param name="registry">固定平台 SQL 登記器，負責持久狀態及互斥。</param>
    /// <param name="authority">固定部署的唯讀權威查證。</param>
    /// <param name="ct">單次目標操作的取消訊號，已開始的操作須完整返回。</param>
    /// <returns>首次確認提交或權威讀回的同作業版本，宮格續排在互斥範圍外執行。</returns>
    internal async Task<TenantSettingValue> PublishChurchLogoAsync(LiffActor liffActor, Guid operationId, int expectedVersion,
        Stream source, LogoChangeHandler handler, SqlTrackedLogoRegistry registry, ChurchLogoReferenceAuthority authority,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedVersion);
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Update, ct).ConfigureAwait(false);
        _ = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, service =>
        {
            D365TenantSettingsStore.VerifyActor(service, actor);
            ct.ThrowIfCancellationRequested();
            return D365TenantSettingsStore.ReadLogoAccountVersion(service, actor.TenantId);
        }, ct);
        return await handler.PublishTrackedAsync(new AuthorizedChurch(actor.TenantId), operationId, source, registry,
            (asset, token) => SavePublishedLogoAsync(liffActor, asset, operationId, expectedVersion, token),
            (asset, token) => ReadPublishedLogoAsync(liffActor, operationId, asset, authority, token), ct)
            .ConfigureAwait(false);
    }

    /// <summary>以即時 F8 修改權限和正式 Contact 查回當前版號，供核發上傳票證前比對。</summary>
    internal async Task<bool> IsCurrentLogoEditAsync(LiffActor liffActor, int expectedVersion, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedVersion);
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Update, ct).ConfigureAwait(false);
        var current = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365TenantSettingsStore.ReadChurchIdentityValue(service, organizationId, actor, ct), ct);
        return current?.Version == expectedVersion;
    }

    /// <summary>以修改權限唯讀恢復已發起的同作業，角色或教會歸屬變更使查證中止。</summary>
    /// <param name="liffActor">等待原作業結果的當次 LIFF 主體。</param>
    /// <param name="operationId">本次登記的原作業識別。</param>
    /// <param name="asset">由平台登記及同教會原檔核對的素材。</param>
    /// <param name="authority">借用 Host 固定部署的唯讀權威來源。</param>
    /// <param name="ct">本次權威讀取的取消訊號。</param>
    /// <returns>原作業版本，無法證明同作業時回空。查詢故障原樣交由上游處理。</returns>
    internal async Task<TenantSettingValue?> ReadPublishedLogoAsync(LiffActor liffActor, Guid operationId, PublicAsset asset,
        ChurchLogoReferenceAuthority authority, CancellationToken ct)
    {
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Update, ct).ConfigureAwait(false);
        var scope = new JobScope(GoodShepherd2Product.Name, organizationId, actor.TenantId);
        return authority.ReadCommittedOperation(scope, actor, operationId, asset, ct);
    }

    /// <summary>由當前權威設定恢復換版排程。舊版不得代替新版，且執行期仍須由 F4 重驗。</summary>
    /// <param name="liffActor">可修改當前教會設定的 LIFF 主體。</param>
    /// <param name="expectedVersion">預計續排的已提交設定列版本。</param>
    /// <param name="channels">既有 F3 測試教會與 Channel 歸屬查核。</param>
    /// <param name="menus">既有 F4 宮格排程介面。</param>
    /// <param name="cancellationToken">當次取消訊號，不自動重試。</param>
    /// <returns>以原意圖 ID 排入的作業。</returns>
    internal async Task<Guid> QueueChurchLogoSwapAsync(LiffActor liffActor, int expectedVersion,
        MenuJobChannelAuthority channels, IMenuSetService menus, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedVersion);
        var actor = await AuthorizeAsync(liffActor, AccessOperation.Update, cancellationToken).ConfigureAwait(false);
        var value = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365TenantSettingsStore.ReadChurchIdentityValue(service, organizationId, actor, cancellationToken),
            cancellationToken);
        if (value is null || value.Version != expectedVersion)
            throw new TenantSettingVersionConflictException();

        var revision = ChurchLogoRevision.ReadCommitted(organizationId, actor.TenantId, value);
        var scope = new JobScope(GoodShepherd2Product.Name, organizationId, actor.TenantId);
        var channel = channels.ResolveCurrent(scope, cancellationToken)
            ?? throw new InvalidOperationException("教會尚無可換版的測試 Channel。");
        return await revision.EnqueueAsync(menus, channel.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 依當下教會配發與已提交的原換版意圖派送 F4。較新的設定列仍持有同一原作業及色值時可派送，
    /// 因為其他欄位更新不會取代該作業。若改派、換版作業被取代、色值不符或讀回版號倒退則停止。
    /// 權威 SDK 租約在派送前已歸還，F4 仍在執行時重驗配發及原作業。
    /// </summary>
    internal async Task QueueChurchThemeSwapAsync(LiffActor liffActor, ChurchIdentityEdit edit, TenantSettingValue stored,
        MenuJobChannelAuthority channels, IMenuSetService menus, CancellationToken ct)
    {
        var operation = CreateThemeOperation(liffActor, edit);
        if (ChurchLogoRevision.ReadThemeOperation(stored) != operation)
            return;

        var actor = await AuthorizeAsync(liffActor, edit.ExpectedVersion == 0 ? AccessOperation.Create : AccessOperation.Update, ct)
            .ConfigureAwait(false);
        var scope = new JobScope(GoodShepherd2Product.Name, organizationId, actor.TenantId);
        var channel = channels.ResolveCurrent(scope, ct)
            ?? throw new InvalidOperationException("教會尚無可換版的測試 Channel。");
        if (channels.ReadLogoSwapBrand(scope, channel.Id, operation, ct) is not { } latest ||
            latest.SettingsVersion < stored.Version ||
            !string.Equals(latest.ThemeColor, edit.ThemeColor, StringComparison.OrdinalIgnoreCase))
            throw new TenantSettingVersionConflictException();
        if (await menus.SwapForChurchAsync(new MenuSetOperationRequest(channel.Id, actor.TenantId, operation), ct)
                .ConfigureAwait(false) != operation)
            throw new InvalidOperationException("宮格排程回傳的作業識別不符。");
    }

    /// <summary>以固定部署、已驗主體及原表單產生穩定作業，只有對應的持久意圖能恢復送件。</summary>
    private Guid CreateThemeOperation(LiffActor actor, ChurchIdentityEdit edit)
    {
        var input = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            Purpose = "gs2-church-theme",
            Organization = organizationId,
            actor.TenantId,
            actor.ContactId,
            edit
        });
        return new Guid(SHA256.HashData(input).AsSpan(0, 16));
    }

    /// <summary>共用權限及短租約流程。欄位轉換在已驗組織的交易候選內執行。</summary>
    private async Task<TenantSettingValue> SaveAsync(LiffActor liffActor, string key,
        Func<TenantSettingValue?, string> preparePayload, int expectedVersion, Guid eventId, CancellationToken cancellationToken,
        ChurchLogoRevision? logo = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        if (!SettingKeys.IsSupported(key) || eventId == Guid.Empty)
            throw new ArgumentException("教會設定的鍵或事件無效。");

        var operation = expectedVersion == 0 ? AccessOperation.Create : AccessOperation.Update;
        var actor = await AuthorizeAsync(liffActor, operation, cancellationToken).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => D365TenantSettingsStore.Save(service, organizationId, actor, key, preparePayload, expectedVersion,
                eventId, clock.GetUtcNow(), cancellationToken, logo),
            cancellationToken);
    }

    /// <summary>以共用 F8 檢查當次主體與指定操作，只有教會級允許才能使用資料租約。</summary>
    private async Task<Actor> AuthorizeAsync(LiffActor liffActor, AccessOperation operation, CancellationToken cancellationToken,
        string feature = D365TenantSettingsStore.EntityName)
    {
        ArgumentNullException.ThrowIfNull(liffActor);
        if (organizationId == Guid.Empty)
            throw new InvalidOperationException("缺少教會設定的固定部署組織。");
        cancellationToken.ThrowIfCancellationRequested();
        var actor = new Actor(liffActor.ContactId, liffActor.TenantId, GoodShepherd2Product.Name);
        var scope = new DataScope(actor.TenantId, null, null);
        var decision = await access.AuthorizeAsync(actor, feature, operation, scope,
            cancellationToken).ConfigureAwait(false);
        if (decision is not { Allowed: true, Scope: ScopeLevel.Tenant })
            throw new TenantSettingsPermissionDeniedException();

        return actor;
    }
}
