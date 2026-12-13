/*
檔案整體說明
目的與定位：G3-1 D365 寫入 adapter 的已發布結構前置守門，供行事曆事件、無法服事日及提醒持久化能力共用。
主要功能與流程：在任何資料列 Retrieve、Create、Update 或 ExecuteTransaction 前，逐表以 RetrieveAsIfPublished=false
讀取 `new_calendarevent`、`new_blockeddate`、`new_eventreminder` 與暫定 `new_reminderdispatch` metadata，轉成呼叫區域形狀並檢查主鍵、欄位型別、封鎖日鍵必填、UserLocal／DateOnly 行為、RowVersion、Active alternate key 及精確鍵欄序。SDK 實體回應未附指定鍵時，按邏輯名稱補讀該已發布鍵。缺表、缺欄、欄型、行為、並行能力或索引狀態不符時固定拒絕。
使用邊界與維護：本檔只讀 metadata，不保存組織、教會、Contact、連線、授權結果或 schema cache；固定 goodshepherd20 身分由外層單次 CRM lease 先以 WhoAmI 核對。metadata 通過僅代表資料形狀具備，呼叫端仍須在正式交易 owner 內重驗來源、教會、本人、受眾、來源版次與列版次。投影只讀前兩表，完整派送檢查涵蓋四表。
資源與驗證：同步 SDK metadata 呼叫必須在同一短期 lease 內完成並排空；lease 的 fault、Dispose 與 manager 所有權由呼叫端負責。本檔不建立工作、計時器、快取或背景執行。合成 SDK 測試注入缺欄、錯型、錯鍵、未啟用鍵及取消，斷言不發出任何資料列請求；測試不代表 goodshepherd20 新鮮讀回。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>讀回指定 G3-1 實體的已發布 metadata；本結果只對本次 lease 有效。</summary>
internal static class D365CalendarWriteCapability
{
    private static readonly string[] ProjectionEntities =
    [
        "new_calendarevent",
        "new_blockeddate"
    ];

    private static readonly string[] RequiredEntities =
    [
        .. ProjectionEntities,
        "new_eventreminder",
        "new_reminderdispatch"
    ];

    /// <summary>檢查行事曆寫入及提醒對帳所依賴的全部已發布結構；缺項時不讀寫任何資料列。</summary>
    /// <param name="service">由固定組織 lease 借入的 SDK，呼叫期間獨占。</param>
    /// <param name="cancellationToken">當次取消訊號，metadata SDK 返回後立即重新檢查。</param>
    /// <returns>所有實體及鍵完整符合暫定契約時的空缺項清單。</returns>
    internal static IReadOnlyList<string> FindMissing(IOrganizationService service, CancellationToken cancellationToken) =>
        Inspect(service, includeDispatch: true, cancellationToken);

    /// <summary>純來源投影檢查要求兩表的完整已發布條件，派送須另外通過四表檢查。</summary>
    internal static IReadOnlyList<string> FindProjectionGaps(IOrganizationService service, CancellationToken cancellationToken) =>
        Inspect(service, includeDispatch: false, cancellationToken);

    private static System.Collections.ObjectModel.ReadOnlyCollection<string> Inspect(
        IOrganizationService service, bool includeDispatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        cancellationToken.ThrowIfCancellationRequested();
        var entities = new Dictionary<string, D365CalendarEntityShape>(StringComparer.Ordinal);
        var metadataByEntity = new Dictionary<string, EntityMetadata>(StringComparer.Ordinal);
        foreach (var logicalName in includeDispatch ? RequiredEntities : ProjectionEntities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = service.Execute(new RetrieveEntityRequest
            {
                LogicalName = logicalName,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
                RetrieveAsIfPublished = false
            });
            cancellationToken.ThrowIfCancellationRequested();
            if (response is not RetrieveEntityResponse { EntityMetadata: { } metadata } ||
                !string.Equals(metadata.LogicalName, logicalName, StringComparison.Ordinal))
                continue;

            entities.Add(logicalName, ProjectShape(metadata, ReadPublishedKeys(service, metadata, logicalName, cancellationToken)));
            metadataByEntity.Add(logicalName, metadata);
        }

        var missing = new List<string>(includeDispatch
            ? D365CalendarSchemaCandidate.FindMissing(entities)
            : D365CalendarSchemaCandidate.FindProjectionGaps(entities));
        foreach (var pair in ExpectedPrimaryIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!metadataByEntity.TryGetValue(pair.Key, out var metadata))
                continue;
            if (!string.Equals(metadata.PrimaryIdAttribute, pair.Value, StringComparison.Ordinal))
                missing.Add($"{pair.Key}:primary-id");
            if (!string.Equals(metadata.PrimaryNameAttribute, "new_name", StringComparison.Ordinal))
                missing.Add($"{pair.Key}:primary-name");
            if (metadata.OwnershipType != OwnershipTypes.UserOwned)
                missing.Add($"{pair.Key}:ownership");
            if (metadata.IsAuditEnabled?.Value != true)
                missing.Add($"{pair.Key}:audit");
            CheckLookup(metadata, "new_tenantid", "account", missing);
        }

        CheckLookup(metadataByEntity.GetValueOrDefault("new_calendarevent"), "new_audiencelistid", "list", missing);
        CheckLookup(metadataByEntity.GetValueOrDefault("new_calendarevent"), "new_contactid", "contact", missing);
        CheckLookup(metadataByEntity.GetValueOrDefault("new_eventreminder"), "new_eventid", "new_calendarevent", missing);
        CheckLookup(metadataByEntity.GetValueOrDefault("new_eventreminder"), "new_contactid", "contact", missing);
        if (metadataByEntity.TryGetValue("new_blockeddate", out var blockedDate))
        {
            CheckLookup(blockedDate, "new_contactid", "contact", missing);
            var key = blockedDate.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == "new_blockeddatekey");
            if (key?.RequiredLevel?.Value is not (AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired))
                missing.Add("new_blockeddate.new_blockeddatekey:required");
        }
        CheckLookup(metadataByEntity.GetValueOrDefault("new_reminderdispatch"), "new_contactid", "contact", missing);
        CheckDateBehavior(metadataByEntity.GetValueOrDefault("new_calendarevent"), "new_starton", "UserLocal", missing);
        CheckDateBehavior(metadataByEntity.GetValueOrDefault("new_calendarevent"), "new_endon", "UserLocal", missing);
        CheckDateBehavior(metadataByEntity.GetValueOrDefault("new_eventreminder"), "new_remindon", "UserLocal", missing);
        CheckDateBehavior(metadataByEntity.GetValueOrDefault("new_blockeddate"), "new_startdate", "DateOnly", missing);
        CheckDateBehavior(metadataByEntity.GetValueOrDefault("new_blockeddate"), "new_enddate", "DateOnly", missing);
        CheckDateBehavior(metadataByEntity.GetValueOrDefault("new_reminderdispatch"), "new_throughon", "UserLocal", missing);
        return Array.AsReadOnly(missing.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray());
    }

    private static readonly IReadOnlyDictionary<string, string> ExpectedPrimaryIds =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["new_calendarevent"] = "new_calendareventid",
            ["new_blockeddate"] = "new_blockeddateid",
            ["new_eventreminder"] = "new_eventreminderid",
            ["new_reminderdispatch"] = "new_reminderdispatchid"
        };

    /// <summary>核對正式 lookup 目標，只有欄位同名不足以證明跨實體資料範圍。</summary>
    private static void CheckLookup(EntityMetadata? metadata, string name, string target, List<string> missing)
    {
        if (metadata is null)
            return;
        if (metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == name) is not
            LookupAttributeMetadata { Targets: { Length: 1 } targets } || targets[0] != target)
            missing.Add($"{metadata.LogicalName}.{name}:target:{target}");
    }

    /// <summary>核對已發布 DateTime 行為，避免主機時區轉換把教會純日期移日。</summary>
    private static void CheckDateBehavior(EntityMetadata? metadata, string name, string behavior, List<string> missing)
    {
        if (metadata is null)
            return;
        if (metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == name) is not
            DateTimeAttributeMetadata { DateTimeBehavior: { Value: var actual } } || actual != behavior)
            missing.Add($"{metadata.LogicalName}.{name}:behavior:{behavior}");
    }

    /// <summary>沿已知邏輯名稱補讀實體回應沒有附的 Active key，保留 SDK 的真實欄序，不從方案推定。</summary>
    private static List<EntityKeyMetadata> ReadPublishedKeys(IOrganizationService service,
        EntityMetadata metadata, string table, CancellationToken ct)
    {
        var keys = new List<EntityKeyMetadata>(metadata.Keys ?? []);
        var required = table switch
        {
            "new_calendarevent" => "new_ak_calendarevent",
            "new_blockeddate" => "new_ak_blockeddate",
            "new_eventreminder" => "new_ak_eventreminder",
            "new_reminderdispatch" => "new_ak_reminderdispatch",
            _ => null
        };
        if (required is null || keys.Any(key => key.LogicalName == required))
            return keys;

        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityKeyRequest
        {
            EntityLogicalName = table,
            LogicalName = required,
            RetrieveAsIfPublished = false
        });
        ct.ThrowIfCancellationRequested();
        if (response is RetrieveEntityKeyResponse { EntityKeyMetadata: { } recovered } && recovered.LogicalName == required)
            keys.Add(recovered);
        return keys;
    }

    /// <summary>將一份 SDK metadata 投影成不持有 SDK 物件的本次唯讀形狀。</summary>
    private static D365CalendarEntityShape ProjectShape(EntityMetadata metadata, List<EntityKeyMetadata> publishedKeys)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var stringLengths = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var attribute in metadata.Attributes ?? [])
        {
            if (attribute.LogicalName is not { Length: > 0 } name)
                continue;
            attributes.Add(name, AttributeType(attribute));
            if (attribute is StringAttributeMetadata { MaxLength: > 0 } text)
                stringLengths.Add(name, text.MaxLength!.Value);
        }

        var keys = new List<D365CalendarAlternateKeyShape>();
        foreach (var key in publishedKeys)
        {
            if (key.LogicalName is not { Length: > 0 } name)
                continue;
            keys.Add(new D365CalendarAlternateKeyShape(name,
                Array.AsReadOnly(key.KeyAttributes ?? []), key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active));
        }

        return new D365CalendarEntityShape(metadata.LogicalName!, attributes, Array.AsReadOnly(keys.ToArray()),
            metadata.IsOptimisticConcurrencyEnabled == true, stringLengths);
    }

    /// <summary>GUID 依 SDK 型別碼辨認，其餘依具體欄位類別映射，未知欄型不會和候選欄位混淆。</summary>
    private static string AttributeType(AttributeMetadata attribute) => attribute switch
    {
        LookupAttributeMetadata => "Lookup",
        MemoAttributeMetadata => "Memo",
        StringAttributeMetadata => "String",
        PicklistAttributeMetadata => "Picklist",
        DateTimeAttributeMetadata => "DateTime",
        { AttributeType: AttributeTypeCode.Uniqueidentifier } => "Uniqueidentifier",
        BigIntAttributeMetadata => "BigInt",
        _ => "Unknown"
    };
}
