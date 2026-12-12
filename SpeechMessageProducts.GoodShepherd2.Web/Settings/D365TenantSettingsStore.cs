/*
檔案整體說明

目的與定位：讀取 G1-6 已驗教會的指定設定卡，並把候選轉成包含 F8 稽核的 Dataverse 交易。
只消費既有已發布的結構，資料寫入層不匯入、更新或發布任何 D365 中繼資料。

主要功能與流程：每次核對測試組織的已發布替代鍵與更新版本能力，實體中繼資料未附具名鍵時另向同一組織查已發布鍵，再重驗操作者資料的教會
歸屬，讀取最多兩筆候選並拒絕重複或範圍衝突。編輯轉換只在版本吻合後取得當次現況；
版本準備交給 Core。更新以 RowVersion
條件提交，新增由主鍵及替代鍵保護。設定與稽核同一筆交易。Logo 異動再以該次帳戶版本
更新 F5 權威圖示欄。更新前以同一租約核對帳戶產品及測試旗標，未知提交不重送。牧養樹以相同設定版本及鍵驗證建立其交易的世代條件。

使用邊界與維護：Host 必須先驗 F8 管理權限並持有經 WhoAmI 驗證的短期組織租約，關閉
前須等同步 SDK 返回。此類別只借用服務，不保留 SDK、憑證、租戶資料或背景工作。取消在
各次 I/O 之前檢查，成功交易返回後如實回報結果。真正故障保留供 Host 共用告警。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>借用同一權威組織 SDK 完成設定與稽核的有條件單筆交易。</summary>
internal static class D365TenantSettingsStore
{
    /// <summary>線 C 管理的教會設定表；本類別只讀取中繼資料及操作業務列。</summary>
    internal const string EntityName = "new_tenantsetting";

    /// <summary>在已驗組織的租約內讀取單一教會識別卡，僅發布表單需要的已驗證欄位。</summary>
    /// <param name="service">本次經組織核對的短期 SDK。</param>
    /// <param name="organizationId">伺服器核對的組織 GUID。</param>
    /// <param name="actor">通過 F8 教會級讀取權限的主體。</param>
    /// <param name="cancellationToken">當次操作取消訊號。</param>
    /// <returns>既有識別卡的編輯值，確認尚無設定時版號為零。</returns>
    internal static ChurchIdentityView ReadChurchIdentity(IOrganizationService service, Guid organizationId, Actor actor,
        CancellationToken cancellationToken)
    {
        var value = ReadChurchIdentityValue(service, organizationId, actor, cancellationToken);
        if (value is null)
            return new ChurchIdentityView(0, null, null);

        var identity = TenantSettingsService.Project(organizationId, new AuthorizedChurch(actor.TenantId),
            value.Version, [value]);
        return new ChurchIdentityView(value.Version, identity.ChurchName, identity.ThemeColor);
    }

    /// <summary>在已驗組織的租約內重驗操作者及目前識別設定，供編輯與換版讀回使用。</summary>
    /// <param name="service">本次經組織核對的短期 SDK。</param>
    /// <param name="organizationId">伺服器核對的組織 GUID。</param>
    /// <param name="actor">通過該次 F8 操作權限的主體。</param>
    /// <param name="cancellationToken">當次操作取消訊號。</param>
    /// <returns>離開租約後可使用的同教會設定原值，無資料時為空值。</returns>
    internal static TenantSettingValue? ReadChurchIdentityValue(IOrganizationService service, Guid organizationId, Actor actor,
        CancellationToken cancellationToken) =>
        ReadSettingValue(service, organizationId, actor, SettingKeys.ChurchIdentity, cancellationToken);

    /// <summary>按同次權威教會與伺服器選定的設定鍵讀取唯一列，重驗操作者並釋放前轉為純值。</summary>
    internal static TenantSettingValue? ReadSettingValue(IOrganizationService service, Guid organizationId, Actor actor,
        string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyPublishedKey(service, EntityName, "new_ak_tenantsetting", "new_settingkey", requireConcurrency: false);
        cancellationToken.ThrowIfCancellationRequested();
        var row = ReadCurrent(service, actor.TenantId, key);
        cancellationToken.ThrowIfCancellationRequested();
        return row is null ? null : ReadValue(row, organizationId, actor.TenantId, key);
    }

    /// <summary>以已驗證的 F8 操作者及同一編輯版本建立或更新設定，稽核與設定一起提交。</summary>
    /// <param name="service">由 Host 借用的已驗組織 SDK，生命週期仍屬外層租約。</param>
    /// <param name="organizationId">該租約經 WhoAmI 核對的正式組織識別。</param>
    /// <param name="actor">已通過 F8 管理權限的當次登入者，資料歸屬會重新核對。</param>
    /// <param name="key">產品固定的設定鍵。</param>
    /// <param name="payloadJson">依卡片規則驗證的候選值。</param>
    /// <param name="expectedVersion">編輯起點的正整數版本，確認新增時使用 0。</param>
    /// <param name="eventId">伺服器該次業務操作的正式事件識別。</param>
    /// <param name="at">一次操作的權威時間。</param>
    /// <param name="cancellationToken">由 Host 傳入的取消訊號，SDK 同步呼叫必須先返回。</param>
    /// <returns>Dataverse 確認交易結果後的不可變設定版本。</returns>
    internal static TenantSettingValue Save(IOrganizationService service, Guid organizationId, Actor actor, string key,
        string payloadJson, int expectedVersion, Guid eventId, DateTimeOffset at, CancellationToken cancellationToken) =>
        Save(service, organizationId, actor, key, _ => payloadJson, expectedVersion, eventId, at, cancellationToken);

    /// <summary>以同版現況建立完整候選，供只修改卡片特定欄位的操作保留其餘權威值。</summary>
    /// <param name="service">本次已驗組織的借用 SDK。</param>
    /// <param name="organizationId">權威組織 ID。</param>
    /// <param name="actor">通過管理權限的主體。</param>
    /// <param name="key">產品固定設定鍵。</param>
    /// <param name="preparePayload">單次純資料轉換，不自行讀寫外部資源。</param>
    /// <param name="expectedVersion">預期列版本，初次建立為零。</param>
    /// <param name="eventId">本次事件的伺服器識別。</param>
    /// <param name="at">本次稽核時間。</param>
    /// <param name="cancellationToken">當次取消訊號。</param>
    /// <param name="logo">已驗證的同次 Logo 異動純值。存在時與設定及稽核共同更新 F5 圖示欄。</param>
    /// <returns>設定及稽核已確認提交的候選。</returns>
    internal static TenantSettingValue Save(IOrganizationService service, Guid organizationId, Actor actor, string key,
        Func<TenantSettingValue?, string> preparePayload, int expectedVersion, Guid eventId, DateTimeOffset at,
        CancellationToken cancellationToken, ChurchLogoRevision? logo = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(actor);
        if (organizationId == Guid.Empty || actor.Product != GoodShepherd2Product.Name
            || actor.ContactId == Guid.Empty || actor.TenantId == Guid.Empty)
            throw new UnauthorizedAccessException("教會設定的操作者範圍無效。");
        if (!SettingKeys.IsSupported(key) || eventId == Guid.Empty || at.UtcDateTime.Year < 1753)
            throw new ArgumentException("教會設定的鍵或事件無效。");

        cancellationToken.ThrowIfCancellationRequested();
        VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyPublishedKey(service, EntityName, "new_ak_tenantsetting", "new_settingkey", requireConcurrency: true);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyPublishedKey(service, "new_auditentry", "new_ak_auditevent", "new_eventid", requireConcurrency: false);
        cancellationToken.ThrowIfCancellationRequested();
        var row = ReadCurrent(service, actor.TenantId, key);
        var current = row is null ? null : ReadValue(row, organizationId, actor.TenantId, key);
        if (expectedVersion != (current?.Version ?? 0) || expectedVersion == int.MaxValue)
            throw new TenantSettingVersionConflictException();
        var candidate = TenantSettingsService.PrepareWrite(organizationId, new AuthorizedChurch(actor.TenantId),
            key, preparePayload(current), expectedVersion, current);
        var write = PrepareSettingRequest(row, candidate, out var recordId);
        var audit = SettingsAuditWriter.Prepare(actor, eventId, at, recordId, current, candidate);
        var requests = new OrganizationRequestCollection { write, audit };
        if (logo is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            requests.Add(PrepareLogoAccountUpdate(service, actor.TenantId, logo));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest
        {
            ReturnResponses = false,
            Requests = requests
        }) is not ExecuteTransactionResponse)
            throw new InvalidOperationException("缺少教會設定交易的確認結果。");
        return candidate;
    }

    /// <summary>使用來源版本或已發布替代鍵，建立可與其他業務請求同筆提交的設定寫入。</summary>
    /// <param name="row">同租約讀回且已驗證的現況，確定未建立時為空值。</param>
    /// <param name="candidate">Core 已核對設定鍵、範圍及版本的完整候選。</param>
    /// <param name="recordId">設定列的正式識別，用於同筆稽核。</param>
    /// <returns>獨立的 SDK 條件更新或首次建立請求。</returns>
    internal static OrganizationRequest PrepareSettingRequest(Entity? row, TenantSettingValue candidate, out Guid recordId)
    {
        recordId = row?.Id ?? Guid.NewGuid();
        var target = new Entity(EntityName, recordId)
        {
            ["new_value"] = candidate.Json,
            ["new_settingversion"] = candidate.Version
        };
        if (row is null)
        {
            target["new_name"] = candidate.Key;
            target["new_tenantid"] = new EntityReference("account", candidate.ChurchId);
            target["new_settingkey"] = candidate.Key;
            return new CreateRequest { Target = target };
        }

        target.RowVersion = row.RowVersion;
        return new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>重驗正式帳戶屬於本產品和已授權的測試教會，再以讀回的列版本更新 F5 標誌欄位。</summary>
    /// <param name="service">與設定操作相同且經 WhoAmI 驗證的借用 SDK。</param>
    /// <param name="tenantId">當次 F8 驗證通過的教會識別。</param>
    /// <param name="logo">已驗證為該教會所有的 F7 素材及換版意圖。</param>
    /// <returns>只更新標誌欄位並啟用條件比對的交易成員。</returns>
    private static UpdateRequest PrepareLogoAccountUpdate(IOrganizationService service, Guid tenantId, ChurchLogoRevision logo)
        => new()
        {
            Target = new Entity("account", tenantId)
            {
                RowVersion = ReadLogoAccountVersion(service, tenantId),
                ["new_logourl"] = logo.PublicUrl
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };

    /// <summary>在素材登記前及提交前各讀一次帳戶。要求有效的本產品測試教會及可用的條件更新版本。</summary>
    internal static string ReadLogoAccountVersion(IOrganizationService service, Guid tenantId)
    {
        const int yes = 100000001;
        var account = service.Retrieve("account", tenantId,
            new ColumnSet("statecode", "new_istenant", "new_istesttenant", "new_product", "versionnumber"));
        if (account is not { LogicalName: "account" } || account.Id != tenantId
            || account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0
            || account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != yes
            || account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != yes
            || !account.Attributes.TryGetValue("new_product", out var product)
            || product is not string productName || !string.Equals(productName, GoodShepherd2Product.Name, StringComparison.Ordinal)
            || account.RowVersion is not { Length: >= 1 and <= 20 } version || version[0] == '0'
            || !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new InvalidOperationException("Logo 帳戶範圍或版本無法確認。");

        return version;
    }

    /// <summary>將剛完成正式主鍵、範圍及版本驗證的 SDK 資料列轉為脫離租約的純值。</summary>
    internal static TenantSettingValue ReadValue(Entity row, Guid organizationId, Guid churchId, string key) =>
        new(organizationId, churchId, key, row.GetAttributeValue<int>("new_settingversion"),
            row.GetAttributeValue<string>("new_value"));

    /// <summary>在同一租約重驗有效 Contact 的正式主鍵及直接教會歸屬。</summary>
    internal static void VerifyActor(IOrganizationService service, Actor actor)
    {
        var contact = service.Retrieve("contact", actor.ContactId, new ColumnSet("statecode", "parentcustomerid"));
        if (contact is null || contact.LogicalName != "contact" || contact.Id != actor.ContactId
            || contact.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0
            || contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } church
            || church.Id != actor.TenantId)
            throw new TenantSettingsPermissionDeniedException();
    }

    /// <summary>
    /// 檢查已發布實體、並行能力及指定雙欄 Active 鍵。實體投影未附具名鍵時，使用同一組織服務
    /// 依實體與鍵名單獨讀回已發布鍵。已看到重複或非 Active 鍵時直接拒絕，避免以另一份查詢掩蓋衝突。
    /// </summary>
    internal static EntityKeyMetadata VerifyPublishedKey(IOrganizationService service, string entityName, string keyName,
        string keyField, bool requireConcurrency, string scopeField = "new_tenantid")
    {
        const string error = "教會設定或稽核的已發布鍵與版本契約無效。";
        if (service.Execute(new RetrieveEntityRequest
        {
            LogicalName = entityName,
            EntityFilters = EntityFilters.Entity,
            RetrieveAsIfPublished = false
        }) is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.LogicalName != entityName
            || (requireConcurrency && metadata.IsOptimisticConcurrencyEnabled != true))
            throw new InvalidOperationException(error);

        var matches = metadata.Keys?.Where(key => key?.LogicalName == keyName).Take(2).ToArray();
        if (matches is { Length: > 1 })
            throw new InvalidOperationException(error);

        var publishedKey = matches is [{ } key] ? key : (service.Execute(new RetrieveEntityKeyRequest
        {
            EntityLogicalName = entityName,
            LogicalName = keyName,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityKeyResponse)?.EntityKeyMetadata;
        if (publishedKey is not
            { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { Length: 2 } attributes }
            || publishedKey.LogicalName != keyName
            || !attributes.Contains(scopeField, StringComparer.Ordinal) || !attributes.Contains(keyField, StringComparer.Ordinal))
            throw new InvalidOperationException(error);
        return publishedKey;
    }

    /// <summary>依權威教會與鍵讀取現況。查詢條件不取代逐欄範圍檢查，重複列不得覆蓋。</summary>
    internal static Entity? ReadCurrent(IOrganizationService service, Guid churchId, string key)
    {
        var query = new QueryExpression(EntityName)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_settingkey", "new_settingversion", "new_value", "versionnumber", "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition("new_settingkey", ConditionOperator.Equal, key);
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("教會設定回傳重複或不完整的結果。");
        if (result.Entities.Count == 0)
            return null;

        var row = result.Entities[0];
        if (row is null || row.LogicalName != EntityName || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.RowVersion)
            || row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } church
            || church.Id != churchId || row.GetAttributeValue<string>("new_settingkey") != key
            || row.GetAttributeValue<int>("new_settingversion") <= 0
            || string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("new_value")))
            throw new InvalidOperationException("教會設定列的正式識別、歸屬或版本無效。");
        return row;
    }
}
