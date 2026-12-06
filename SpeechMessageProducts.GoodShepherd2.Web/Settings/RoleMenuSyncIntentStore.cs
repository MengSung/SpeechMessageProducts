/*
檔案整體說明
目的與定位：供 G1-6 宮格同步工作從既有教會設定表取件，並以取件時的版本確認完成。
主要功能與流程：按已驗教會查詢至多一頁啟用意圖，逐列核對教會、正式識別、會友鍵與版本化內容，
整頁通過才交付不可變資料。原操作續派在同教會、同會友的唯一設定列核對原事件仍啟用。
週期恢復則以有界分頁讀取已配置的測試教會，逐列核對產品、測試旗標、教會 Lookup 及正式事件。
完成只條件停用原列，保留資料供後續異動重新啟用。
使用邊界與維護：呼叫端擁有固定組織的 SDK 租約、當前身分與配發驗證，且須先確認實際切換的結果。
本類只借用 SDK，僅保留單次有界快照，不保存憑證、角色、跨教會資料或工作程序。同步呼叫返回後由
呼叫端排空並歸還租約。取消和未知提交不重送，版本競爭不准以舊意圖覆蓋新資料。
*/
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>已核對的單次待辦資料，完成前由呼叫端保持與原組織及教會相同的操作邊界。</summary>
/// <param name="RowId">正式設定列識別。</param>
/// <param name="ChurchId">來源設定列的權威教會。</param>
/// <param name="ContactId">須重新評估宮格的正式會友。</param>
/// <param name="EventId">伺服器的原角色異動事件。</param>
/// <param name="RowVersion">取件當下的列版本，禁止用其他來源替換。</param>
internal sealed record RoleMenuSyncIntent(Guid RowId, Guid ChurchId, Guid ContactId, Guid EventId, string RowVersion);

/// <summary>在已驗組織的短期租約內取件及標記原版本完成。</summary>
internal static class RoleMenuSyncIntentStore
{
    private const string Prefix = "role-menu-sync-";
    private const int MaximumBatch = 64;
    private const int MaximumRecoveryPages = 8;
    private const int Yes = 100000001;

    /// <summary>一位會友在同教會只有一個待辦位置，由既有替代鍵維護。</summary>
    internal static string SettingKey(Guid contactId) => $"{Prefix}{contactId:N}";

    /// <summary>安全重送時核對唯一的正式意圖。只接受同一事件仍啟用，其他事件或停用列由原工作生命週期處理。</summary>
    internal static bool IsPendingEvent(IOrganizationService service, Guid churchId, Guid contactId, Guid eventId, CancellationToken ct) =>
        ReadPendingEvent(service, churchId, contactId, eventId, ct) is not null;

    /// <summary>只投影本次教會的唯一會友列，仍啟用且事件相同才交付正式列版本。完成或被取代的事件回空值。</summary>
    internal static RoleMenuSyncIntent? ReadPendingEvent(IOrganizationService service, Guid churchId, Guid contactId, Guid eventId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = D365TenantSettingsStore.ReadCurrent(service, churchId, SettingKey(contactId));
        ct.ThrowIfCancellationRequested();
        if (row is null)
            return null;
        var intent = Parse(row, churchId);
        return row.GetAttributeValue<OptionSetValue>("statecode") switch
        {
            { Value: 0 } => intent.ContactId == contactId && intent.EventId == eventId ? intent : null,
            { Value: 1 } => null,
            _ => throw InvalidIntent()
        };
    }

    /// <summary>
    /// 借用組織已驗短租約，按主鍵取有限頁面。完整驗證後才回傳純值，分頁飽和或關聯不符時不派出部分工作。
    /// </summary>
    internal static IReadOnlyList<RoleMenuSyncIntent> ReadRecoveryCandidates(IOrganizationService service, CancellationToken ct)
    {
        var query = new QueryExpression(D365TenantSettingsStore.EntityName)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_settingkey", "new_settingversion", "new_value", "statecode", "versionnumber"),
            PageInfo = new PagingInfo { Count = MaximumBatch, PageNumber = 1 }
        };
        query.Criteria.AddCondition("new_settingkey", ConditionOperator.BeginsWith, Prefix);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("new_tenantsettingid", OrderType.Ascending);
        var account = query.AddLink("account", "new_tenantid", "accountid");
        account.EntityAlias = "church";
        account.Columns = new ColumnSet("accountid", "new_istenant", "new_istesttenant", "new_product", "statecode");
        account.LinkCriteria.AddCondition("new_istenant", ConditionOperator.Equal, Yes);
        account.LinkCriteria.AddCondition("new_istesttenant", ConditionOperator.Equal, Yes);
        account.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        account.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);

        var rows = new HashSet<Guid>();
        var members = new HashSet<(Guid Church, Guid Contact)>();
        var events = new HashSet<(Guid Church, Guid Event)>();
        var cookies = new HashSet<string>(StringComparer.Ordinal);
        var pending = new List<RoleMenuSyncIntent>();
        for (;;)
        {
            ct.ThrowIfCancellationRequested();
            var page = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (page is null || page.Entities.Count > MaximumBatch)
                throw InvalidIntent();
            foreach (var row in page.Entities)
            {
                if (row?.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                    LinkedAccountValue(row, "accountid") is not Guid church || church == Guid.Empty ||
                    LinkedAccountValue(row, "new_istenant") is not OptionSetValue { Value: Yes } ||
                    LinkedAccountValue(row, "new_istesttenant") is not OptionSetValue { Value: Yes } ||
                    !Equals(LinkedAccountValue(row, "new_product"), GoodShepherd2Product.Name) ||
                    LinkedAccountValue(row, "statecode") is not OptionSetValue { Value: 0 })
                    throw InvalidIntent();
                var intent = Parse(row, church);
                if (!rows.Add(intent.RowId) || !members.Add((church, intent.ContactId)) || !events.Add((church, intent.EventId)))
                    throw InvalidIntent();
                pending.Add(intent);
            }
            if (!page.MoreRecords)
                return pending.AsReadOnly();
            if (query.PageInfo.PageNumber == MaximumRecoveryPages || page.Entities.Count == 0 ||
                page.PagingCookie is not { Length: > 0 and <= 32768 } cookie || !cookies.Add(cookie))
                throw InvalidIntent();
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = cookie;
        }
    }

    /// <summary>只接受資料服務明確證明源自同一連結實體及欄位的純值。</summary>
    private static object? LinkedAccountValue(Entity row, string field) =>
        row.GetAttributeValue<AliasedValue>($"church.{field}") is { EntityLogicalName: "account" } value &&
        value.AttributeLogicalName == field ? value.Value : null;

    /// <summary>一次讀取同一教會至多 64 筆待辦，不在此處持有或延伸 SDK 分頁游標。</summary>
    internal static IReadOnlyList<RoleMenuSyncIntent> ReadPending(IOrganizationService service, Guid churchId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfEqual(churchId, Guid.Empty);
        var query = new QueryExpression(D365TenantSettingsStore.EntityName)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_settingkey", "new_settingversion", "new_value", "statecode", "versionnumber"),
            PageInfo = new PagingInfo { Count = MaximumBatch, PageNumber = 1 }
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition("new_settingkey", ConditionOperator.BeginsWith, Prefix);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("new_tenantsettingid", OrderType.Ascending);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.Entities.Count > MaximumBatch)
            throw InvalidIntent();

        var rows = new HashSet<Guid>();
        var contacts = new HashSet<Guid>();
        var pending = new List<RoleMenuSyncIntent>(result.Entities.Count);
        foreach (var row in result.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row?.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
                throw InvalidIntent();
            var intent = Parse(row, churchId);
            if (!rows.Add(intent.RowId) || !contacts.Add(intent.ContactId))
                throw InvalidIntent();
            pending.Add(intent);
        }
        return pending.AsReadOnly();
    }

    /// <summary>進入 Channel 閘門後重讀原列。較新事件或已完成列不會執行舊工作。</summary>
    internal static bool IsCurrent(IOrganizationService service, RoleMenuSyncIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve(D365TenantSettingsStore.EntityName, intent.RowId,
            new ColumnSet("new_tenantid", "new_settingkey", "new_settingversion", "new_value", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: D365TenantSettingsStore.EntityName } || row.Id != intent.RowId ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var church } ||
            church != intent.ChurchId || row.GetAttributeValue<string>("new_settingkey") != SettingKey(intent.ContactId))
            throw InvalidIntent();
        return row.GetAttributeValue<OptionSetValue>("statecode") switch
        {
            { Value: 0 } => Parse(row, church) == intent,
            { Value: 1 } => false,
            _ => throw InvalidIntent()
        };
    }

    /// <summary>
    /// 確認切換已成功後，以取件的列版本停用同一筆意圖。若較新的角色事件已到達，
    /// 純粹回傳 SDK 版本衝突，呼叫端不得拿新版本重送這次完成。
    /// </summary>
    internal static void Complete(IOrganizationService service, RoleMenuSyncIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (intent.RowId == Guid.Empty || !ValidVersion(intent.RowVersion))
            throw InvalidIntent();
        if (service.Execute(new UpdateRequest
        {
            Target = new Entity(D365TenantSettingsStore.EntityName, intent.RowId)
            {
                RowVersion = intent.RowVersion,
                ["statecode"] = new OptionSetValue(1),
                ["statuscode"] = new OptionSetValue(-1)
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        }) is not UpdateResponse)
            throw InvalidIntent();
    }

    /// <summary>覆寫待辦前使用同一套範圍與內容檢查。原列可啟用或已完成，異動一律依原列版本重新啟用。</summary>
    internal static int ValidateForReplacement(Entity row, Guid churchId)
    {
        _ = Parse(row, churchId);
        return row.GetAttributeValue<int>("new_settingversion");
    }

    /// <summary>確認投影的教會及正式主鍵，並比對 JSON 版本與會友鍵。無法證實就拒絕全批。</summary>
    private static RoleMenuSyncIntent Parse(Entity row, Guid churchId)
    {
        if (row is not { LogicalName: D365TenantSettingsStore.EntityName } || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != churchId ||
            row.GetAttributeValue<string>("new_settingkey") is not { } key || !ValidVersion(row.RowVersion) ||
            row.GetAttributeValue<int>("new_settingversion") is not (> 0) ||
            row.GetAttributeValue<string>("new_value") is not { Length: > 0 and <= 4000 } json)
            throw InvalidIntent();

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 3 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != row.GetAttributeValue<int>("new_settingversion") ||
                !root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object ||
                value.EnumerateObject().Count() != 2 ||
                !value.TryGetProperty("contactId", out var contact) || contact.ValueKind != JsonValueKind.String ||
                !contact.TryGetGuid(out var contactId) || contactId == Guid.Empty || key != SettingKey(contactId) ||
                !value.TryGetProperty("eventId", out var id) || id.ValueKind != JsonValueKind.String ||
                !id.TryGetGuid(out var eventId) || eventId == Guid.Empty)
                throw InvalidIntent();
            return new RoleMenuSyncIntent(row.Id, churchId, contactId, eventId, row.RowVersion);
        }
        catch (JsonException)
        {
            throw InvalidIntent();
        }
    }

    /// <summary>只接受 D365 回傳的非零正式版本。</summary>
    private static bool ValidVersion(string? version) => version is { Length: >= 1 and <= 20 } && version[0] != '0' &&
        ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    /// <summary>固定診斷不包含教會、會友與設定內容。</summary>
    private static InvalidOperationException InvalidIntent() => new("無法確認宮格同步意圖的範圍或版本。");
}
