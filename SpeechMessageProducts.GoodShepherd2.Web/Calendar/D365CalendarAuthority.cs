/*
檔案整體說明
目的與定位：G3-1 本人日曆的唯讀 D365 viewer/read authority，固定服務 goodshepherd20，並由 F6 actor
重新確認 Contact 所屬教會與啟用測試租戶。
主要功能與流程：viewer 讀取在單次 WhoAmI 核對的 lease 中重驗 Contact、Account 及教會時區，成功後只回傳
CalendarScope 純值。Calendar read 先重驗當次 scope，再以 RetrieveAsIfPublished=false 讀三個已發布實體的
欄型、UserOwned／Audit／RowVersion 能力及 Active alternate key。來源 GUID 以 String(36) 標準 D 格式、來源版次以 String(19) 固定 D19 保存。若缺少能連回原業務來源的來源種類、原來源 ID、來源版本或本人擁有者欄，或缺少
經驗證的 audience authority，就拒絕清單且不執行任何事件資料列查詢。合法零筆必須由完整權威查詢證明，不能
以結構不足或來源缺席包裝成空行事曆。
使用邊界與維護：只接受部署固定的 GoodShepherd2 測試組織，不信任 request 的教會或本人欄。Viewer actor
僅對本次呼叫有效，不在服務欄位保存身份、SDK、租約或查詢結果。同步 SDK 由共用 lease helper 等待完成，失敗
先標記 fault 再釋放；SDK 不可越過委派存活。此 reader 不寫 D365、不查正式／候選欄以外的 guessed 欄、不呼叫
LINE，亦不建立快取、背景工作或計時器。合成測試只證明 scope 隔離、metadata fail-closed 與零資料列查詢。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>在既有 F6 身分之上，重新確認固定測試組織、Contact 教會及有效教會時區。</summary>
/// <param name="manager">Host 擁有的固定產品 Dataverse manager，只借用短期 lease。</param>
/// <param name="deployment">Host 的產品及組織部署快照。</param>
internal sealed class D365CalendarAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment)
    : ICalendarViewerAuthority, ICalendarReadAuthority
{
    private const string EventTable = "new_calendarevent";
    private const int Active = 0;
    private const int Yes = 100000001;
    private static readonly Guid Organization = D365CalendarSchemaCandidateGoodsShepherd2Organization;
    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));
    private readonly SchedulingOptions deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));

    /// <summary>線 B composition 與本權威共用的核定測試組織識別。</summary>
    internal static Guid GoodsShepherd20Organization => Organization;

    /// <summary>固定組織識別與 schema review 一致，避免從請求或部署偏移切換到其他 D365 組織。</summary>
    private static Guid D365CalendarSchemaCandidateGoodsShepherd2Organization =>
        Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>以本次 F6 actor 重驗有效 Contact 和本教會時區，任何 scope 不符都回空。</summary>
    /// <param name="actor">F6 已核身的單次 actor，不含可重用的 token 或 SDK 連線。</param>
    /// <param name="ct">本次 HTTP 請求取消訊號。</param>
    /// <returns>已核對 scope 純值；身份、教會或測試租戶失效時為空。</returns>
    public Task<CalendarScope?> ReadViewerAsync(LiffActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ct.ThrowIfCancellationRequested();
        if (!IsFixedDeployment())
            return Task.FromResult<CalendarScope?>(null);

        var scope = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
            service => ReadViewer(service, actor, ct), ct);
        return Task.FromResult(scope);
    }

    /// <summary>
    /// 重新驗證查詢 scope 後只讀已發布事件 metadata。目前讀回沒有來源種類、原來源主鍵與來源版本，
    /// 因此拒絕建立 CalendarAudienceSnapshot，不向 SDK 發出事件資料列查詢，也不把未知誤報成零筆。
    /// </summary>
    /// <param name="request">由上一個 F6 viewer call 核對的組織、教會、Contact 與 UTC 範圍。</param>
    /// <param name="maximumItems">核心允許的有限上限；超界拒絕，不以截斷結果發布。</param>
    /// <param name="ct">原呼叫取消訊號，沿 lease helper 排空同步 SDK。</param>
    /// <returns>只有未來具備完整原來源與 audience authority 時才能回傳完整快照。</returns>
    public Task<CalendarAudienceSnapshot?> ReadAsync(CalendarReadRequest request, int maximumItems,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsFixedDeployment() || request.Viewer.OrganizationId != Organization ||
            request.Viewer.ChurchId == Guid.Empty || request.Viewer.ContactId == Guid.Empty ||
            maximumItems is < 1 or > 500 || request.FromUtc.Offset != TimeSpan.Zero ||
            request.UntilUtc.Offset != TimeSpan.Zero || request.UntilUtc <= request.FromUtc ||
            request.UntilUtc - request.FromUtc > TimeSpan.FromDays(32))
            throw new ArgumentException("行事曆讀取的部署、授權範圍或查詢窗無效。", nameof(request));
        _ = new LocalDateTimeOfChurch(default, request.Viewer.IanaTimeZoneId);

        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
        {
            if (!IsCurrentViewer(service, request.Viewer, ct))
                return false;
            var eventMetadata = ReadPublishedMetadata(service, "new_calendarevent", ct);
            var reminderMetadata = ReadPublishedMetadata(service, "new_eventreminder", ct);
            var blockedDateMetadata = ReadPublishedMetadata(service, "new_blockeddate", ct);
            if (!HasCurrentPublishedEventShape(eventMetadata) ||
                !HasCurrentPublishedReminderShape(reminderMetadata) ||
                !HasCurrentPublishedBlockedDateShape(blockedDateMetadata))
                throw SourceNotReady();
            if (!HasOriginalSourceIdentity(eventMetadata))
                throw SourceNotReady();

            // 現行 Host 尚無把 Event Audience 對應回原業務授權來源的正式 resolver。
            throw AudienceAuthorityNotReady();
        }, ct);
        return Task.FromResult<CalendarAudienceSnapshot?>(null);
    }

    /// <summary>WhoAmI 已在 helper 核對後，再確認 Contact 與啟用 GoodShepherd2 測試教會。</summary>
    private CalendarScope? ReadViewer(IOrganizationService service, LiffActor actor, CancellationToken ct)
    {
        if (actor.ContactId == Guid.Empty || actor.TenantId == Guid.Empty)
            return null;
        var contact = service.Retrieve("contact", actor.ContactId,
            new ColumnSet("statecode", "parentcustomerid"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != actor.ContactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: "account", Id: var owner } || owner != actor.TenantId)
            return null;

        var account = service.Retrieve("account", actor.TenantId,
            new ColumnSet("statecode", "new_istenant", "new_istesttenant", "new_product", "new_timezone"));
        ct.ThrowIfCancellationRequested();
        if (!IsGoodshepherdTestChurch(account, actor.TenantId))
            return null;
        var timeZone = account!.GetAttributeValue<string>("new_timezone");
        if (string.IsNullOrWhiteSpace(timeZone))
            return null;
        try
        {
            _ = new LocalDateTimeOfChurch(default, timeZone);
        }
        catch (ArgumentException)
        {
            return null;
        }

        return new CalendarScope(Organization, actor.TenantId, actor.ContactId, timeZone);
    }

    /// <summary>每次 read 都重驗 viewer 仍屬該教會，避免前一請求的 scope 成為長效授權。</summary>
    private bool IsCurrentViewer(IOrganizationService service, CalendarScope scope, CancellationToken ct)
    {
        var contact = service.Retrieve("contact", scope.ContactId,
            new ColumnSet("statecode", "parentcustomerid"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != scope.ContactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: "account", Id: var owner } || owner != scope.ChurchId)
            return false;

        var account = service.Retrieve("account", scope.ChurchId,
            new ColumnSet("statecode", "new_istenant", "new_istesttenant", "new_product", "new_timezone"));
        ct.ThrowIfCancellationRequested();
        return IsGoodshepherdTestChurch(account, scope.ChurchId) &&
            string.Equals(account!.GetAttributeValue<string>("new_timezone"), scope.IanaTimeZoneId,
                StringComparison.Ordinal);
    }

    /// <summary>只接受啟用且標示為本產品測試租戶的正式 Account。</summary>
    private bool IsGoodshepherdTestChurch(Entity? account, Guid churchId) =>
        account is { LogicalName: "account" } && account.Id == churchId &&
        account.GetAttributeValue<OptionSetValue>("statecode") is { Value: Active } &&
        account.GetAttributeValue<OptionSetValue>("new_istenant") is { Value: Yes } &&
        account.GetAttributeValue<OptionSetValue>("new_istesttenant") is { Value: Yes } &&
        string.Equals(account.GetAttributeValue<string>("new_product"), deployment.Product,
            StringComparison.Ordinal);

    /// <summary>檢查部署只能指向固定產品及 goodshepherd20。</summary>
    private bool IsFixedDeployment() => deployment.Product == GoodShepherd2Product.Name &&
        deployment.OrganizationId == Organization;

    /// <summary>透過 SDK 已發布 metadata 讀取單一事件表；任何錯誤仍由 lease helper fault 並歸還。</summary>
    private static EntityMetadata ReadPublishedMetadata(IOrganizationService service, string logicalName,
        CancellationToken ct)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
            throw SourceNotReady();
        return metadata;
    }

    /// <summary>核對 12 月 8 日正式讀回已具備的欄名與型別，不依本機候選取代已發布 metadata。</summary>
    private static bool HasCurrentPublishedEventShape(EntityMetadata metadata) =>
        metadata.LogicalName == EventTable &&
        metadata.PrimaryIdAttribute == "new_calendareventid" &&
        HasRequiredTableSettings(metadata) &&
        HasAttribute<StringAttributeMetadata>(metadata, "new_name") &&
        HasLookup(metadata, "new_tenantid", "account") &&
        HasAttribute<PicklistAttributeMetadata>(metadata, "new_eventtype") &&
        HasDateTimeBehavior(metadata, "new_starton", "UserLocal") &&
        HasDateTimeBehavior(metadata, "new_endon", "UserLocal") &&
        HasAttribute<PicklistAttributeMetadata>(metadata, "new_audience") &&
        HasLookup(metadata, "new_audiencelistid", "list") &&
        HasAttribute<PicklistAttributeMetadata>(metadata, "new_ismandatory") &&
        HasAttribute<StringAttributeMetadata>(metadata, "new_eventkey") &&
        HasAttribute<PicklistAttributeMetadata>(metadata, "new_eventstatus") &&
        HasActiveEventKey(metadata);

    /// <summary>核對 phase11 提醒資料列，提醒唯一鍵只能識別提醒，不代表來源或寄送已完成。</summary>
    private static bool HasCurrentPublishedReminderShape(EntityMetadata metadata) =>
        metadata.LogicalName == "new_eventreminder" && metadata.PrimaryIdAttribute == "new_eventreminderid" &&
        HasRequiredTableSettings(metadata) &&
        HasAttribute<StringAttributeMetadata>(metadata, "new_name") &&
        HasLookup(metadata, "new_tenantid", "account") &&
        HasLookup(metadata, "new_eventid", EventTable) &&
        HasLookup(metadata, "new_contactid", "contact") &&
        HasDateTimeBehavior(metadata, "new_remindon", "UserLocal") &&
        HasAttribute<StringAttributeMetadata>(metadata, "new_reminderkey") &&
        HasAttribute<PicklistAttributeMetadata>(metadata, "new_reminderstatus") &&
        HasAttribute<StringAttributeMetadata>(metadata, "new_sendrecordkey") &&
        HasActiveReminderKey(metadata);

    /// <summary>核對 phase11 無法服事日的 DateOnly 欄及正式主鍵，不推定不存在的來源版本。</summary>
    private static bool HasCurrentPublishedBlockedDateShape(EntityMetadata metadata) =>
        metadata.LogicalName == "new_blockeddate" && metadata.PrimaryIdAttribute == "new_blockeddateid" &&
        HasRequiredTableSettings(metadata) &&
        HasAttribute<StringAttributeMetadata>(metadata, "new_name") &&
        HasLookup(metadata, "new_tenantid", "account") &&
        HasLookup(metadata, "new_contactid", "contact") &&
        HasDateTimeBehavior(metadata, "new_startdate", "DateOnly") &&
        HasDateTimeBehavior(metadata, "new_enddate", "DateOnly") &&
        HasAttribute<StringAttributeMetadata>(metadata, "new_reason");

    /// <summary>事件列必須能連回正式來源事件、來源種類與版本，個人事件另須有原 Contact 欄。</summary>
    private static bool HasOriginalSourceIdentity(EntityMetadata metadata) =>
        HasAttribute<PicklistAttributeMetadata>(metadata, "new_sourcekind") &&
        HasStringLength(metadata, "new_sourceid", 36) &&
        HasStringLength(metadata, "new_sourceversion", 19) &&
        HasLookup(metadata, "new_contactid", "contact");

    /// <summary>日曆持久表須保留個人擁有權、稽核及 RowVersion 條件更新能力，缺任一項即拒絕發布讀取結果。</summary>
    private static bool HasRequiredTableSettings(EntityMetadata metadata) =>
        metadata.OwnershipType == OwnershipTypes.UserOwned && metadata.IsAuditEnabled?.Value == true &&
        metadata.IsOptimisticConcurrencyEnabled == true;

    /// <summary>Lookup 必須只指向指定 entity，避免同名欄位把其他資料型別當作教會或受眾。</summary>
    private static bool HasLookup(EntityMetadata metadata, string field, string target) =>
        metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == field) is
            LookupAttributeMetadata { Targets: { Length: 1 } targets } && targets[0] == target;

    /// <summary>DateTime 欄須保持已讀回的 UserLocal 行為，不把 DateOnly 或伺服器時區混入時段。</summary>
    private static bool HasDateTimeBehavior(EntityMetadata metadata, string field, string behavior) =>
        metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == field) is
            DateTimeAttributeMetadata { DateTimeBehavior: { Value: var actual } } && actual == behavior;

    /// <summary>只接受與 phase11 讀回相同的 Active 鍵欄位集合，key metadata 順序不影響集合語意。</summary>
    private static bool HasActiveEventKey(EntityMetadata metadata)
    {
        var key = metadata.Keys?.SingleOrDefault(candidate => candidate.LogicalName == "new_ak_calendarevent");
        return key?.EntityKeyIndexStatus == EntityKeyIndexStatus.Active && key.KeyAttributes is { Length: 2 } actual &&
            actual.Contains("new_tenantid", StringComparer.Ordinal) &&
            actual.Contains("new_eventkey", StringComparer.Ordinal);
    }

    /// <summary>已發布提醒 key 使用單欄 new_reminderkey 且平台狀態為 Active。</summary>
    private static bool HasActiveReminderKey(EntityMetadata metadata)
    {
        var key = metadata.Keys?.SingleOrDefault(candidate => candidate.LogicalName == "new_ak_eventreminder");
        return key?.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            key.KeyAttributes is { Length: 1 } actual && actual[0] == "new_reminderkey";
    }

    /// <summary>確認 SDK 欄位型別與正式 metadata 精確吻合。</summary>
    private static bool HasAttribute<T>(EntityMetadata metadata, string field) where T : AttributeMetadata =>
        metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == field) is T;

    /// <summary>原來源識別欄位依部署工具限制核對固定 String 長度，不把自訂欄誤認為原生 GUID 或 BigInt。</summary>
    private static bool HasStringLength(EntityMetadata metadata, string field, int length) =>
        metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == field) is
            StringAttributeMetadata { MaxLength: var actual } && actual == length;

    /// <summary>缺少來源交易識別或受眾權威時不發布空結果，明確維持 fail-closed。</summary>
    private static InvalidOperationException SourceNotReady() =>
        new("行事曆已發布結構缺少原來源識別或版本，無法確認完整權威清單。");

    /// <summary>有事件受眾選項不代表目前登入者權限；Host 尚無正式 audience resolver 時拒絕清單。</summary>
    private static InvalidOperationException AudienceAuthorityNotReady() =>
        new("行事曆事件受眾尚無已驗證的原來源授權解析器。");
}
