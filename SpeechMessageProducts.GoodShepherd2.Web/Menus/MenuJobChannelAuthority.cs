/*
檔案整體說明
目的與定位：為 G1-4 宮格工作的現行 Channel 提供 F3 權威查詢，限制於固定測試部署及已配發的教會。現行會員的宮格候選以即時 F8、名單與牧養節點交叉驗證。
主要功能與流程：確認產品及部署組織，借用排程的短期 Dataverse 租約先核對 WhoAmI。以有界查詢讀出
教會、名額與 Channel 關聯，再比對正式主鍵、反向歸屬、測試租戶旗標、狀態及固定測試 Channel 公開鍵。
歸還租約後才回傳已驗證的純值。讀宮格帳時在同一租約重驗正式 Channel 並檢查已發布結構，
通過後借給同步宮格帳操作，完成前不歸還租約，回傳只允許脫離 SDK 的純值。
註冊票證、草稿與原邀請皆在當次配發租約核對教會產品與試用／啟用狀態。邀請以受控雜湊定位原始教會及頻道，不依既有綁定推定。停用或轉屬時不授權草稿操作，不讀宮格結構。
首次建立與 Logo 換版在同一權威範圍核對教會代碼、生命週期、識別設定與 F5 Logo 欄。換版另核對原排程意圖。C-052 首次無 Logo 時使用已驗教會名稱與固定預設色。
會友名單先在短期租約投影活躍 Contact，再於租約外讀取有多個教會候選的目前選擇。
單人切換讀指定 Contact 與同 LINE 主體的有效綁定。角色與實際宮格版本另依各自權威來源判定。
容量初始化只接受組織範圍，驗證固定測試 Channel 後有界盤點未清理宮格，包含歸屬缺漏的資料列，
只有全部列都符合反向名額、測試教會範圍與唯一已就緒版本，才將純值交給 LINE 比對。
信任邊界與生命週期：Channel 由權威資料重驗。不載入密文、token 或 Session，會友識別只保留至本次工作。
每次重驗使用新租約及新投影，查詢或歸還故障保留原例外交 F4。同步 SDK 呼叫遵守既有傳輸期限，
呼叫前後檢查取消並完整等候 SDK 返回。無跨工作快取、背景程序或額外連線 owner。合成 SDK 測試
覆蓋組織、正反歸屬、固定公開鍵、重複列及租約歸還，實機另依計畫驗收。
*/
using System.Collections.ObjectModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>同一次權威查詢的 Channel 正式 GUID 與公開 Messaging 鍵。僅供該次宮格工作使用。</summary>
internal readonly record struct MenuJobChannel(Guid Id, string MessagingKey);

/// <summary>同一教會配發及 Channel 的 D365 讀回，附上帳戶 RowVersion 作為 D1 綁定世代的一部分。</summary>
internal readonly record struct MenuJobChannelSnapshot(MenuJobChannel Channel, string AccountRowVersion);

/// <summary>同一租約核對的 Channel 和宮格狀態快照。資料列已脫離 SDK，無需由呼叫端釋放資源。</summary>
internal sealed record MenuJobInventory(MenuJobChannel Channel, IReadOnlyList<D365MenuSetRecord> Menus);

/// <summary>同次權威讀回的品牌純值，供建置及換版合成使用。公開素材描述不構成對外網路存取授權。</summary>
internal sealed record MenuJobBrand(Guid OrganizationId, Guid ChurchId, Guid OperationId, MenuJobChannel Channel,
    string TenantCode, string ChurchName, string ThemeColor, PublicAsset? Logo, int SettingsVersion,
    MenuSubscriptionStatus Subscription);

/// <summary>同次組織及 Channel 租約的脫離式目前會友候選，僅供本次換版授權。</summary>
internal sealed record MenuJobMemberCandidates(MenuJobChannel Channel,
    IReadOnlyList<MenuJobMember> Members, IReadOnlySet<string> MultipleCandidates);

/// <summary>同次租約內核對的正式邀請、教會、原頻道與列版本，只供本次同案兌換規劃。</summary>
internal sealed record InviteOrigin(InviteScope Scope, Guid InviteId, string RowVersion);

/// <summary>依固定部署重新授權現行 Channel。借用 Host 的 manager 與唯讀設定，資源由每次租約處理。</summary>
internal sealed class MenuJobChannelAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment,
    LiffOptions liff) : IInviteScopeVerifier
{
    private const int Yes = 100000001;
    private const int Assigned = 100000001;
    private const int ProductPool = 100000001;
    private const int TrialLifecycle = 100000002;
    private const int ActiveLifecycle = 100000003;
    private const string Account = "account";
    private const string Slot = "new_channelslot";
    private const string Channel = "new_linechannel";
    private const string SlotAlias = "slot";
    private const string ChannelAlias = "channel";

    /// <summary>
    /// 由 F4 重驗過的教會識別查詢現行名額對應的測試 Channel。未獲授權回 null，歸屬投影不唯一或租約故障則拋出。
    /// 不借出 SDK 或授權快照；工作在進入 Channel 閘門後須再次查詢。
    /// </summary>
    internal MenuJobChannel? ResolveCurrent(JobScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsDeploymentScope(scope) || scope.TenantId is not Guid tenant || tenant == Guid.Empty)
            return null;

        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
            service => ReadCurrent(service, tenant, cancellationToken), cancellationToken);
    }

    /// <summary>以教會代碼定位固定測試 Channel 的配發。查無、異 Channel、歧義或投影不符皆回空，租約歸還後只交付正式識別。</summary>
    internal InviteScope? ResolveRegistrationScope(string code,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!liff.IsConfigured || deployment.Product != GoodShepherd2Product.Name)
            return null;
        try { _ = MenuAliasNaming.BuildChurchAlias(code, MenuAliasRole.StaffMemberService); }
        catch (ArgumentException) { return null; }

        return GoodShepherd2SchedulingCrmLease.Execute<InviteScope?>(
            manager, deployment.OrganizationId, service =>
            {
                var account = ReadScopedAccount(service, null, includeBrand: false, ct,
                    registrationCode: code, requireRegistration: true);
                if (account is not { } current)
                    return null;
                return new InviteScope(current.Row.Id, current.Channel.Id);
            }, ct);
    }

    /// <summary>
    /// 從唯一邀請碼雜湊讀正式教會、原頻道與原邀請版次。固定同一租約比對現行配發，避免用登入選擇、
    /// 既有 Contact 或同頻道的其他教會推定歸屬。呼叫端只傳已驗簽的 Messaging 鍵與受控金鑰導出的雜湊。
    /// 資料列留在租約內。回傳是交易前定位，兌換須在寫入權威重驗原邀請、配發及版本。
    /// </summary>
    internal InviteOrigin? ReadInviteOrigin(string messagingChannelId, string codeDigest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!liff.IsConfigured || deployment.Product != GoodShepherd2Product.Name ||
            !string.Equals(messagingChannelId, liff.MessagingChannelKey, StringComparison.Ordinal) ||
            codeDigest is not { Length: 64 } || !codeDigest.All(Uri.IsHexDigit))
            return null;

        return GoodShepherd2SchedulingCrmLease.Execute<InviteOrigin?>(manager, deployment.OrganizationId, service =>
        {
            const string inviteTable = "new_memberinvite";
            var query = new QueryExpression(inviteTable)
            {
                ColumnSet = new ColumnSet("new_codehash", "new_tenantid", "new_channelid", "versionnumber"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_codehash", ConditionOperator.Equal, codeDigest);
            ct.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is not { MoreRecords: false } || rows.Entities.Count != 1 ||
                rows.Entities[0] is not { LogicalName: inviteTable, Id: var invite, RowVersion: { Length: > 0 } version } row ||
                invite == Guid.Empty || !string.Equals(row.GetAttributeValue<string>("new_codehash"), codeDigest, StringComparison.Ordinal) ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: Account, Id: var tenant } ||
                tenant == Guid.Empty ||
                row.GetAttributeValue<EntityReference>("new_channelid") is not { LogicalName: Channel, Id: var original } ||
                original == Guid.Empty ||
                ReadScopedAccount(service, tenant, includeBrand: false, ct, requireRegistration: true)?.Channel.Id != original)
                return null;

            return new InviteOrigin(new InviteScope(tenant, original), invite, version);
        }, ct);
    }

    /// <summary>同一租約重驗當次教會及正式 Channel，確認已發布結構後讀取宮格帳。</summary>
    /// <remarks>只回傳已脫離 SDK 的唯讀資料。租約與 store 都在查詢返回前結束。</remarks>
    internal MenuJobInventory? ReadPublished(JobScope scope, Guid expectedChannel, CancellationToken cancellationToken) =>
        WithPublishedStore(scope, expectedChannel, static (channel, store, ct) =>
            new MenuJobInventory(channel, store.ReadAll(ct)), cancellationToken);

    /// <summary>
    /// 為 C-012 初始化讀取整個固定測試 Channel 的 D365 帳。僅限部署維運的組織範圍，
    /// 呼叫端須在同一受控窗口阻止宮格及名額寫入，再與現場 LINE 及共用宮格帳完全比對。
    /// </summary>
    internal IReadOnlyList<MenuInventoryBinding> ReadInitializationMenus(JobScope scope, MenuJobChannel expected,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ct.ThrowIfCancellationRequested();
        if (!IsDeploymentScope(scope) || scope.TenantId is not null || expected.Id == Guid.Empty ||
            expected.MessagingKey != liff.MessagingChannelKey)
            throw InvalidInventory();

        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            VerifyInitializationChannel(service, expected, ct);
            return ReadInitializationRows(service, expected.Id, ct);
        }, ct);
    }

    /// <summary>即使宮格帳為空仍驗證 Channel。以固定產品與公開鍵查唯一正式列，呼叫端 GUID 只用來比對。</summary>
    private void VerifyInitializationChannel(IOrganizationService service, MenuJobChannel expected, CancellationToken ct)
    {
        var query = new QueryExpression(Channel)
        {
            ColumnSet = new ColumnSet("new_channelid", "new_product", "new_channeltype", "new_channelstatus", "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, deployment.Product);
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, liff.MessagingChannelKey);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count != 1 ||
            result.Entities[0] is not { LogicalName: Channel, Id: var id } row || id != expected.Id ||
            row.GetAttributeValue<string>("new_product") != deployment.Product ||
            row.GetAttributeValue<string>("new_channelid") != expected.MessagingKey ||
            row.GetAttributeValue<OptionSetValue>("new_channeltype") is not { Value: ProductPool } ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<OptionSetValue>("new_channelstatus") is not
                { Value: (int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full })
            throw InvalidInventory();
    }

    /// <summary>只省略已清理歷史列，其他狀態與缺欄仍須核對，不能把空值或中斷作業當作空帳。</summary>
    private static ReadOnlyCollection<MenuInventoryBinding> ReadInitializationRows(IOrganizationService service, Guid channelId,
        CancellationToken ct)
    {
        var states = D365MenuSetStore.ReadPublishedStates(service, ct);
        var byValue = states.ToDictionary(pair => pair.Value, pair => pair.Key);
        var query = new QueryExpression("new_menuset")
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_channelid", "new_menurole",
                "new_templateversion", "new_richmenuid", "new_aliasid", "new_imagehash", "new_menustate"),
            TopCount = MenuBudget.PlatformChannelLimit + 1
        };
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelId);
        var notCleaned = query.Criteria.AddFilter(LogicalOperator.Or);
        notCleaned.AddCondition("new_menustate", ConditionOperator.NotEqual, states[D365MenuSetState.Cleaned]);
        notCleaned.AddCondition("new_menustate", ConditionOperator.Null);

        // 外部聯結保留沒有教會或名額的列，使破損關聯能被拒絕。
        var account = query.AddLink(Account, "new_tenantid", "accountid", JoinOperator.LeftOuter);
        account.EntityAlias = "tenant";
        account.Columns = new ColumnSet("accountid", "new_istenant", "new_istesttenant", "statecode", "new_channelslot");
        var slot = account.AddLink(Slot, "new_channelslot", "new_channelslotid", JoinOperator.LeftOuter);
        slot.EntityAlias = SlotAlias;
        slot.Columns = new ColumnSet("new_channelslotid", "new_tenant", "new_channel", "new_slotstatus", "statecode");

        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MenuBudget.PlatformChannelLimit)
            throw InvalidInventory();
        var candidate = new List<MenuInventoryBinding>(rows.Entities.Count);
        var identities = new HashSet<Guid>();
        var roles = new HashSet<(Guid Tenant, string Role)>();
        var operations = new Dictionary<Guid, Guid>();
        foreach (var row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: "new_menuset", Id: var id } || id == Guid.Empty || !identities.Add(id) ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: Account, Id: var tenant } ||
                tenant == Guid.Empty || !HasInitializationOwner(row, tenant, channelId))
                throw InvalidInventory();
            var menu = D365MenuSetStore.ReadRecord(row, tenant, channelId, byValue);
            if (menu.State != D365MenuSetState.Ready || !MenuBuildSession.IsProviderId(menu.RichMenuId) ||
                !Guid.TryParseExact(menu.TemplateVersion, "N", out var operation) || operation == Guid.Empty ||
                menu.TemplateVersion != operation.ToString("N") || !roles.Add((tenant, menu.RoleCode)) ||
                (operations.TryGetValue(tenant, out var previous) && previous != operation))
                throw InvalidInventory();
            operations[tenant] = operation;
            candidate.Add(new MenuInventoryBinding(menu, operation));
        }
        return candidate.AsReadOnly();
    }

    /// <summary>以正反向 Lookup 核對正式教會、測試旗標與有效配發，不以聯結是否命中替代驗證。</summary>
    private static bool HasInitializationOwner(Entity row, Guid tenant, Guid channelId) =>
        Equals(Link(row, "tenant", Account, "accountid"), tenant) &&
        Link(row, "tenant", Account, "new_istenant") is OptionSetValue { Value: Yes } &&
        Link(row, "tenant", Account, "new_istesttenant") is OptionSetValue { Value: Yes } &&
        Link(row, "tenant", Account, "statecode") is OptionSetValue { Value: 0 } &&
        Link(row, "tenant", Account, "new_channelslot") is EntityReference { LogicalName: Slot, Id: var slot } &&
        slot != Guid.Empty && Equals(Link(row, SlotAlias, Slot, "new_channelslotid"), slot) &&
        Link(row, SlotAlias, Slot, "new_tenant") is EntityReference { LogicalName: Account, Id: var owner } &&
        owner == tenant && Link(row, SlotAlias, Slot, "new_slotstatus") is OptionSetValue { Value: Assigned } &&
        Link(row, SlotAlias, Slot, "statecode") is OptionSetValue { Value: 0 } &&
        Link(row, SlotAlias, Slot, "new_channel") is EntityReference { LogicalName: Channel, Id: var channel } &&
        channel == channelId;

    /// <summary>盤點錯誤只提供固定訊息，不公開其他教會或供應商識別。</summary>
    private static InvalidOperationException InvalidInventory() =>
        new("The published test Channel menu inventory is invalid or incomplete.");

    /// <summary>由當次權威教會與 Channel 讀出目前會友候選。拒絕時不以空名單表示成功。</summary>
    internal MenuJobMemberCandidates ReadMemberCandidates(JobScope scope, MenuJobChannel expected, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ct.ThrowIfCancellationRequested();
        if (!IsDeploymentScope(scope) || scope.TenantId is not Guid tenant || tenant == Guid.Empty)
            throw new InvalidOperationException("The menu job member scope is invalid.");

        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            if (ReadCurrent(service, tenant, ct) != expected)
                throw new InvalidOperationException("The menu job member Channel has changed.");
            return MenuJobMemberRoster.ReadCandidates(service, tenant, expected, ct);
        }, ct);
    }

    /// <summary>借短期租約核對現行 Channel 及指定 Contact。角色同步可明確允許無 LINE 綁定，租約歸還後才讀平台選擇。</summary>
    internal MenuJobSwitchCandidate? ReadSwitchCandidate(JobScope scope, MenuJobChannel expected, Guid contactId,
        bool allowUnbound, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsDeploymentScope(scope) || scope.TenantId is not Guid tenant || tenant == Guid.Empty || contactId == Guid.Empty)
            throw new InvalidOperationException("The menu job member scope is invalid.");

        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            if (ReadCurrent(service, tenant, ct) != expected)
                throw new InvalidOperationException("The menu job member Channel has changed.");
            return MenuJobMemberRoster.ReadSwitchCandidate(service, tenant, expected.Id, contactId, allowUnbound, ct);
        }, ct);
    }

    /// <summary>依 C-038 在同一已核對租約讀取角色、名單及牧養節點。小組角色代碼取自驗收的部署設定。</summary>
    internal MenuSyncFacts ReadActiveMemberMenuFacts(JobScope scope, MenuJobChannel expected, Guid contactId,
        string groupLeaderCode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(contactId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(groupLeaderCode);
        ct.ThrowIfCancellationRequested();
        if (!IsDeploymentScope(scope) || scope.TenantId is not Guid tenant || tenant == Guid.Empty)
            throw new InvalidOperationException("The member menu authorization scope is invalid.");

        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            if (ReadScopedAccount(service, tenant, includeBrand: true, ct) is not { } current || current.Channel != expected ||
                current.Row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value is not (TrialLifecycle or ActiveLifecycle))
                throw new InvalidOperationException("The member menu authorization scope changed.");

            var actor = new Actor(contactId, tenant, GoodShepherd2Product.Name);
            var (administrator, leaderRole) = D365RoleDirectory.ReadActiveMenuRoles(service, actor, groupLeaderCode, ct);
            var groupLeader = MenuGroupLeadership.Read(service, tenant, contactId, leaderRole, ct);
            D365TenantSettingsStore.VerifyActor(service, actor);
            ct.ThrowIfCancellationRequested();
            var subscription = current.Row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value == TrialLifecycle
                ? MenuSubscriptionStatus.Trial : MenuSubscriptionStatus.Regular;
            return new MenuSyncFacts(MenuChurchServiceStatus.Active, true, false, true, administrator, groupLeader, subscription);
        }, ct);
    }

    /// <summary>只讀取已提交且仍代表原 Logo 或主題色換版意圖的同教會品牌。資料缺席或排程已被取代時不交付可用候選。</summary>
    /// <remarks>只有 F4 在 Channel 閘門重驗後使用。任一資料衝突拒絕，租約釋放前將設定轉為純值。</remarks>
    internal MenuJobBrand? ReadLogoSwapBrand(JobScope scope, Guid expectedChannel, Guid operationId, CancellationToken ct)
        => ReadBrand(scope, expectedChannel, operationId, requireMatchingBrandIntent: true, ct);

    /// <summary>首次建置讀取已開通教會現有的已提交品牌。開通事件與 F7 素材事件各有獨立的正式識別，僅首次建立可使用中性預設。</summary>
    internal MenuJobBrand? ReadInitialBrand(JobScope scope, Guid expectedChannel, Guid operationId, CancellationToken ct)
        => ReadBrand(scope, expectedChannel, operationId, requireMatchingBrandIntent: false, ct);

    /// <summary>只讀權威教會和已發布的設定，所有 SDK 資源在回傳純值前歸還。</summary>
    private MenuJobBrand? ReadBrand(JobScope scope, Guid expectedChannel, Guid operationId,
        bool requireMatchingBrandIntent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfEqual(expectedChannel, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        ct.ThrowIfCancellationRequested();
        if (!IsDeploymentScope(scope) || scope.TenantId is not Guid tenant || tenant == Guid.Empty)
            return null;

        return GoodShepherd2SchedulingCrmLease.Execute<MenuJobBrand?>(manager, deployment.OrganizationId, service =>
        {
            if (ReadScopedAccount(service, tenant, includeBrand: true, ct) is not { } current ||
                current.Channel.Id != expectedChannel)
                return null;

            var lifecycle = current.Row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value;
            if (lifecycle is not (TrialLifecycle or ActiveLifecycle))
                return null;
            var subscription = lifecycle == TrialLifecycle ? MenuSubscriptionStatus.Trial : MenuSubscriptionStatus.Regular;

            var code = current.Row.GetAttributeValue<string>("new_tenantcode");
            _ = MenuAliasNaming.BuildChurchAlias(code ?? string.Empty, MenuAliasRole.StaffMemberService);
            ct.ThrowIfCancellationRequested();
            D365TenantSettingsStore.VerifyPublishedKey(service, D365TenantSettingsStore.EntityName,
                "new_ak_tenantsetting", "new_settingkey", requireConcurrency: false);
            ct.ThrowIfCancellationRequested();
            var row = D365TenantSettingsStore.ReadCurrent(service, tenant, SettingKeys.ChurchIdentity);
            ct.ThrowIfCancellationRequested();
            const string neutralColor = "#2F3C7E";
            var mirroredLogo = current.Row.GetAttributeValue<string>("new_logourl");
            if (row is null)
            {
                if (requireMatchingBrandIntent || mirroredLogo is not null ||
                    current.Row.GetAttributeValue<string>("name") is not { Length: > 0 and <= 96 } name ||
                    string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
                    new System.Globalization.StringInfo(name).LengthInTextElements > 12)
                    return null;
                return new MenuJobBrand(deployment.OrganizationId, tenant, operationId, current.Channel, code!, name,
                    neutralColor, null, 0, subscription);
            }

            var value = D365TenantSettingsStore.ReadValue(row, deployment.OrganizationId, tenant, SettingKeys.ChurchIdentity);
            var revision = ChurchLogoRevision.ReadCommittedOrAbsent(deployment.OrganizationId, tenant, value);
            var themeOperation = ChurchLogoRevision.ReadThemeOperation(value);
            if (requireMatchingBrandIntent && (themeOperation is { } theme
                ? theme != operationId
                : revision is null || !revision.IsOperation(operationId)))
                return null;
            if (mirroredLogo != revision?.PublicUrl)
                throw new InvalidOperationException("The committed church logo does not match the account asset.");

            var brand = TenantSettingsService.Project(deployment.OrganizationId, new AuthorizedChurch(tenant),
                value.Version, [value]);
            var color = revision is null && (!requireMatchingBrandIntent || themeOperation is null)
                ? neutralColor : brand.ThemeColor ?? neutralColor;
            return new MenuJobBrand(deployment.OrganizationId, tenant, operationId, current.Channel, code!, brand.ChurchName,
                color, revision?.Asset, value.Version, subscription);
        }, ct);
    }

    /// <summary>在已核對組織、教會、現行 Channel 及已發布結構的單次租約內執行宮格帳操作。</summary>
    /// <typeparam name="T">脫離 SDK 的結果型別，由呼叫端在租約內完成投影。</typeparam>
    /// <param name="scope">F4 驗證過的部署及教會範圍，仍會再次驗證歸屬。</param>
    /// <param name="expectedChannel">工作預期的正式 Channel 識別，不能取代權威讀回。</param>
    /// <param name="operation">同步完成的短生命週期操作，不自行開啟 LINE I/O，也不保留 store 或 SDK 參照。</param>
    /// <param name="cancellationToken">開始前與資料呼叫之間檢查取消，已送出的同步 SDK 由原租約等候返回。</param>
    /// <returns>權威重驗後完成的結果。若已無該範圍則回空值，且不執行操作。</returns>
    internal T? WithPublishedStore<T>(JobScope scope, Guid expectedChannel,
        Func<MenuJobChannel, D365MenuSetStore, CancellationToken, T> operation, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(operation);
        return WithCurrentChannel(scope, expectedChannel, (service, channel, ct) =>
        {
            var store = D365MenuSetStore.OpenPublished(service, scope.TenantId!.Value, channel.Id, ct);
            return operation(channel, store, ct);
        }, cancellationToken);
    }

    /// <summary>
    /// 以固定組織的租約查證測試教會與現行配發，完全符合預期 Channel 時才執行同步委派。
    /// 註冊可要求在同一投影重驗教會產品及可註冊狀態。拒絕時不執行委派。
    /// 委派須於返回前完成 SDK 工作，不得保留租約或 SDK 資源。
    /// </summary>
    internal T? WithCurrentChannel<T>(JobScope scope, Guid expectedChannel,
        Func<IOrganizationService, MenuJobChannel, CancellationToken, T?> operation, CancellationToken cancellationToken,
        bool requireRegistration = false)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentOutOfRangeException.ThrowIfEqual(expectedChannel, Guid.Empty);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsDeploymentScope(scope) || scope.TenantId is not Guid tenant || tenant == Guid.Empty)
            return null;

        return GoodShepherd2SchedulingCrmLease.Execute<T?>(manager, deployment.OrganizationId, service =>
        {
            if (ReadScopedAccount(service, tenant, includeBrand: false, cancellationToken,
                    requireRegistration: requireRegistration) is not { } current || current.Channel.Id != expectedChannel)
                return null;

            return operation(service, current.Channel, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>以固定組合設定排除非本產品、非本組織或未配置測試 Channel 的工作。</summary>
    private bool IsDeploymentScope(JobScope scope) =>
        scope.Product == GoodShepherd2Product.Name && scope.Product == deployment.Product &&
        scope.OrganizationId == deployment.OrganizationId && liff.IsConfigured;

    /// <summary>借用已核對組織的短期 SDK 租約，讀取同教會配發，檢查聯結來源及反向租戶關聯。本人資料與佈告入口須先核對當次操作者或配發範圍，返回只含配發純值。</summary>
    internal MenuJobChannel? ReadCurrent(IOrganizationService service, Guid tenant, CancellationToken cancellationToken) =>
        ReadScopedAccount(service, tenant, includeBrand: false, cancellationToken)?.Channel;

    /// <summary>在呼叫端已核身的同一 SDK 租約內重讀 Channel 配發及帳戶 RowVersion，不建立第二個租約。</summary>
    internal MenuJobChannelSnapshot? ReadCurrentSnapshot(IOrganizationService service, Guid tenant,
        CancellationToken cancellationToken)
    {
        var current = ReadScopedAccount(service, tenant, includeBrand: false, cancellationToken);
        return current is { } resolved && resolved.Row.RowVersion is { Length: > 0 and <= 20 } version
            ? new MenuJobChannelSnapshot(resolved.Channel, version) : null;
    }

    /// <summary>
    /// 邀請資料交易已依固定組織借入並驗 WhoAmI 的同一 SDK 時，重驗其教會仍配置於原 Channel。
    /// 僅回傳脫離 SDK 的布林候選，不自行開租約；呼叫端須在完成原子寫入前持續持有該租約。
    /// </summary>
    public bool IsCurrentScope(IOrganizationService service, InviteScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        cancellationToken.ThrowIfCancellationRequested();
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty ||
            deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId == Guid.Empty || !liff.IsConfigured)
            return false;
        return ReadScopedAccount(service, scope.ChurchId, includeBrand: false, cancellationToken,
            requireRegistration: true) is { } current && current.Channel.Id == scope.ChannelId;
    }

    /// <summary>在原租約內取回已驗證的帳戶列。只有品牌操作會讀取教會代碼和素材欄，資料列不得離開租約。</summary>
    private (MenuJobChannel Channel, Entity Row)? ReadScopedAccount(IOrganizationService service, Guid? tenant,
        bool includeBrand, CancellationToken cancellationToken, string? registrationCode = null, bool requireRegistration = false)
    {
        var query = new QueryExpression(Account)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_istenant", "new_istesttenant", "statecode", "new_channelslot", "versionnumber")
        };
        if (includeBrand)
            query.ColumnSet.AddColumns("name", "new_tenantcode", "new_logourl", "new_lifecyclestatus");
        if (requireRegistration)
            query.ColumnSet.AddColumns("new_product", "new_lifecyclestatus");
        if (registrationCode is null)
            query.Criteria.AddCondition("accountid", ConditionOperator.Equal, tenant.GetValueOrDefault());
        else
        {
            query.ColumnSet.AddColumn("new_tenantcode");
            query.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, registrationCode);
        }
        var slot = query.AddLink(Slot, "new_channelslot", "new_channelslotid", JoinOperator.Inner);
        slot.EntityAlias = SlotAlias;
        slot.Columns = new ColumnSet("new_channelslotid", "new_tenant", "new_channel", "new_slotstatus", "statecode");
        var channel = slot.AddLink(Channel, "new_channel", "new_linechannelid", JoinOperator.Inner);
        channel.EntityAlias = ChannelAlias;
        channel.Columns = new ColumnSet("new_linechannelid", "new_channelid", "new_product", "new_channeltype",
            "new_channelstatus", "statecode");
        cancellationToken.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
        {
            if (registrationCode is not null)
                return null;
            throw new InvalidOperationException("The menu job Channel projection is not unique.");
        }
        var row = rows.Entities.SingleOrDefault();
        if (row is null || row.LogicalName != Account || row.Id == Guid.Empty ||
            (registrationCode is null ? row.Id != tenant : row.GetAttributeValue<string>("new_tenantcode") != registrationCode) ||
            (requireRegistration && !CanRegister(row)) ||
            row.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            row.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes } ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: Slot, Id: var slotId } ||
            slotId == Guid.Empty || !Equals(Link(row, SlotAlias, Slot, "new_channelslotid"), slotId) ||
            Link(row, SlotAlias, Slot, "new_tenant") is not EntityReference { LogicalName: Account, Id: var slotTenant } ||
            slotTenant != row.Id || Link(row, SlotAlias, Slot, "new_slotstatus") is not OptionSetValue { Value: Assigned } ||
            Link(row, SlotAlias, Slot, "statecode") is not OptionSetValue { Value: 0 } ||
            Link(row, SlotAlias, Slot, "new_channel") is not EntityReference { LogicalName: Channel, Id: var channelId } ||
            channelId == Guid.Empty || !Equals(Link(row, ChannelAlias, Channel, "new_linechannelid"), channelId))
            return null;

        if (Link(row, ChannelAlias, Channel, "new_channelid") is not string key ||
            key != liff.MessagingChannelKey || !Equals(Link(row, ChannelAlias, Channel, "new_product"), deployment.Product) ||
            Link(row, ChannelAlias, Channel, "new_channeltype") is not OptionSetValue { Value: ProductPool } ||
            Link(row, ChannelAlias, Channel, "statecode") is not OptionSetValue { Value: 0 } ||
            Link(row, ChannelAlias, Channel, "new_channelstatus") is not OptionSetValue
            { Value: (int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full })
            return null;

        return (new MenuJobChannel(channelId, key), row);
    }

    /// <summary>註冊當次需有明確本產品及試用或啟用帳戶。欠缺或非預期型別視為無法確認。</summary>
    private static bool CanRegister(Entity row) =>
        row.Attributes.TryGetValue("new_product", out var product) && Equals(product, GoodShepherd2Product.Name) &&
        row.Attributes.TryGetValue("new_lifecyclestatus", out var lifecycle) &&
        lifecycle is OptionSetValue { Value: TrialLifecycle or ActiveLifecycle };

    /// <summary>投影的別名、來源實體和欄位須同時吻合，避免不同來源的同名欄位被接受。</summary>
    private static object? Link(Entity row, string alias, string entityName, string field) =>
        row.Attributes.TryGetValue(alias + "." + field, out var value) && value is AliasedValue projected &&
        projected.EntityLogicalName == entityName && projected.AttributeLogicalName == field ? projected.Value : null;
}
