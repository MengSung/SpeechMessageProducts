/*
 * 檔案整體說明
 *
 * 目的與定位：本檔是結構部署的只讀SDK邊界，將單一已連線組織的完整定義轉成不帶SDK參照的SchemaSnapshot。
 * 主要流程：取得實際組織ID／uniqueName／版本與基礎語言，讀完整entity metadata，再讀受管solution及publisher、component、filters、steps。
 * choice保留局部／全域／未知政策供AddOptionValue守門；標籤不讀入快照，新選項label只取核定schema。
 * 欄位投影保留型別（含實體欄位白名單限定的 BigInt，以及 CR-A-011 明列的 UniqueIdentifier）、長度、required/security/audit、lookup目標、日期behavior/format、choice正式值、核定 Integer 上下限與key建置狀態。
 * Integer上下限只投影 CR-B-008 的動作與狀態、G3／G5／CR-A-011 及 CR-A-012 的 new_leaveoutbox.new_payloadversion／new_attemptcount、new_leaveattachment.new_bytelength 與 CX-034 三表的固定整數欄，不能從缺失值推論為不設限。
 * 共用變更單驗收逐一比對已發布的查閱雙端及 cascade，欄位快照不能代替關聯證據。
 * R2-C-024 的單一唯讀關聯命令額外讀已發布 new_present_record→週報 Lookup relationship 與 Cascade Delete/Merge，獨立於一般欄位快照格式。
 * Solution元件另保留根包含政策0/1/2及Guid根ID；缺值不猜包含、非法型別或數值整份拒絕，避免誤報新表子元件缺漏。
 * 只讀範圍：只查metadata及組織languagecode，不查業務實體值，也不讀步驟secure/unsecure設定或trace本文；沒有Create/Update/Delete。
 * 有界與完整性：最多4096實體／100000屬性；多型lookup沿用4096目標預算，不能靜默丟掉D365合法的數百目標。
 * 註冊metadata使用Core單頁身份守門再作專屬十頁／五萬列聚合，跨頁重複ID、壞cookie、空續頁或超量整體拒絕，Core業務5000限制不變。
 * 擁有權與取消：SDK由命令lease擁有，本檔僅借用；每次同步I/O前後檢查caller取消，已入場呼叫返回才允許外層歸還lease。
 * 沒有全域結果cache、背景Task、timer或跨組織共享候選；全部I/O與驗證完成才回快照，任一步失敗保留原Exception交外層共用告警。
 * 維護驗證：SchemaMetadataTests保護scope／正式ID／全頁／mutation隔離、實測多型lookup、核定 G3／G5／CR-A-011 Integer 範圍、內建publisher、千次A/B及百快照弱參照回收。
 * 唯讀真機證據與合成SDK測試分開；不得以成功投影推論環境已隔離、已有備份或獲准寫入。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ToolUtilityNameSpace.Extensions;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>只讀結構投影器；所有資料先在本次候選完成且驗證正式ID，才發布純值snapshot。借用單命令SDK，不接管或保留連線。</summary>
internal static class SchemaMetadata
{
    /// <summary>只含固定週報出席 Lookup 關聯身份與刪除／合併級聯政策的唯讀結果。</summary>
    internal sealed record WeeklyReportAttendanceRelationshipReadback(Guid MetadataId, string SchemaName,
        string ReferencingEntity, string ReferencingAttribute, string ReferencedEntity, string ReferencedAttribute,
        string DeleteBehavior, string MergeBehavior);

    /// <summary>以發布中繼資料精確讀回既有出席列指向週報的唯一多對一關聯。</summary>
    internal static WeeklyReportAttendanceRelationshipReadback ReadWeeklyReportAttendanceRelationship(
        IOrganizationService service, OrganizationDefinition target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (target is not { Name: "goodshepherd20", Kind: "test" })
            throw new InvalidDataException("Weekly attendance relationship readback is restricted to goodshepherd20.");
        cancellationToken.ThrowIfCancellationRequested();
        var response = Execute<RetrieveAllEntitiesResponse>(service, new RetrieveAllEntitiesRequest
        {
            EntityFilters = EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var entity = response.EntityMetadata?.SingleOrDefault(item => item?.LogicalName == "new_present_record")
            ?? throw new InvalidDataException("Published weekly attendance entity metadata is missing.");
        return ProjectWeeklyReportAttendanceRelationship(entity);
    }

    /// <summary>純函式核對唯一正式來源／目標、欄位及 Cascade 設定，不以 Lookup 欄位存在推論關聯政策。</summary>
    internal static WeeklyReportAttendanceRelationshipReadback ProjectWeeklyReportAttendanceRelationship(EntityMetadata entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (entity.LogicalName != "new_present_record" || entity.ManyToOneRelationships is null)
            throw new InvalidDataException("Published weekly attendance relationship metadata is incomplete.");
        var matches = entity.ManyToOneRelationships.Where(item => item is not null &&
            item.ReferencingEntity == "new_present_record" &&
            item.ReferencingAttribute == "new_group_present_weekly_report_prese" &&
            item.ReferencedEntity == "new_group_present_weekly_report" &&
            item.ReferencedAttribute == "new_group_present_weekly_reportid").ToArray();
        if (matches.Length != 1 || matches[0].MetadataId is not Guid id || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(matches[0].SchemaName) || matches[0].CascadeConfiguration is not { } cascade)
            throw new InvalidDataException("Published weekly attendance relationship identity or cascade policy is ambiguous.");
        var deleteBehavior = cascade.Delete?.ToString();
        var mergeBehavior = cascade.Merge?.ToString();
        if (string.IsNullOrWhiteSpace(deleteBehavior) || string.IsNullOrWhiteSpace(mergeBehavior))
            throw new InvalidDataException("Published weekly attendance relationship delete/merge policy is incomplete.");
        return new WeeklyReportAttendanceRelationshipReadback(id, matches[0].SchemaName,
            matches[0].ReferencingEntity, matches[0].ReferencingAttribute,
            matches[0].ReferencedEntity, matches[0].ReferencedAttribute,
            deleteBehavior, mergeBehavior);
    }

    /// <summary>
    /// 依清冊與已發布快照逐一核對查閱的雙端正式身份及 cascade，任何缺漏或額外關聯同名衝突均拒絕。
    /// 只借用同命令 SDK，資料存於方法區域，所有同步讀取完成或取消後由呼叫者釋放租約。
    /// </summary>
    internal static void RequirePublishedChangeOrderRelationships(IOrganizationService service, SchemaDefinition definition,
        SchemaSnapshot snapshot, CancellationToken ct)
    {
        SchemaAddOnlyScope.RequireDefinition(definition);
        if (snapshot.Organization != definition.Organization || snapshot.OrganizationId != definition.OrganizationId)
            throw new InvalidDataException("Published change-order organization identity is inconsistent.");
        var lookups = definition.Entities.SelectMany(entity => entity.Fields
            .Where(field => field.Type == "lookup").Select(field => (entity.LogicalName, Field: field))).ToArray();
        if (ReadPublishedChangeOrderRelationships(service, snapshot, lookups, ct).Values.Any(id => id is null))
            throw new InvalidDataException("Published change-order lookup relationship conflicts with the definition.");
    }

    /// <summary>
    /// 以同一次已發布快照及租約核對各端點，只讀一次同名端點，逐欄輸出正式關聯 ID；衝突欄位輸出空值。
    /// 端點組織／中繼資料身分不一致時，整組證據無效，讓呼叫端停止。
    /// </summary>
    internal static IReadOnlyDictionary<(string Entity, string Name), Guid?> ReadPublishedChangeOrderRelationships(
        IOrganizationService service, SchemaSnapshot snapshot, IReadOnlyList<(string LogicalName, SchemaField Field)> lookups,
        CancellationToken ct)
    {
        var result = new Dictionary<(string Entity, string Name), Guid?>();
        var tables = snapshot.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var endpoints = new Dictionary<string, EntityMetadata>(StringComparer.Ordinal);
        foreach (var name in lookups.SelectMany(lookup => new[] { lookup.LogicalName, lookup.Field.Target }).Distinct(StringComparer.Ordinal))
        {
            var entity = Execute<RetrieveEntityResponse>(service, new RetrieveEntityRequest
            { LogicalName = name, EntityFilters = EntityFilters.All, RetrieveAsIfPublished = false }, ct).EntityMetadata;
            if (entity is null || entity.LogicalName != name || entity.MetadataId !=
                tables[name].Id)
                throw new InvalidDataException("Published change-order lookup endpoint identity is inconsistent.");
            endpoints.Add(name, entity);
        }
        foreach (var (name, field) in lookups)
        {
            ct.ThrowIfCancellationRequested();
            var target = endpoints[field.Target];
            var relationName = "new_" + name + "_" + field.LogicalName;
            var referencing = endpoints[name].ManyToOneRelationships?.Where(relation =>
                relation.ReferencingAttribute == field.LogicalName).ToArray();
            var referenced = target.OneToManyRelationships?.Where(relation =>
                relation.SchemaName == relationName ||
                relation.ReferencingEntity == name && relation.ReferencingAttribute == field.LogicalName).ToArray();
            var merge = field.CascadeMerge == "Cascade" ? CascadeType.Cascade : CascadeType.NoCascade;
            result.Add((name, field.LogicalName), referencing is [var parent] && referenced is [var reverse] &&
                parent.MetadataId is Guid id && id != Guid.Empty && reverse.MetadataId == id &&
                Matches(parent) && Matches(reverse) ? id : null);

            bool Matches(OneToManyRelationshipMetadata relation) =>
                relation.SchemaName == relationName &&
                relation.ReferencingEntity == name && relation.ReferencingAttribute == field.LogicalName &&
                relation.ReferencedEntity == field.Target && relation.ReferencedAttribute == target.PrimaryIdAttribute &&
                relation.CascadeConfiguration is
                {
                    Delete: CascadeType.Restrict, Assign: CascadeType.NoCascade, Reparent: CascadeType.NoCascade,
                    Share: CascadeType.NoCascade, Unshare: CascadeType.NoCascade
                } cascade && cascade.Merge == merge;
        }
        return result;
    }

    /// <summary>
    /// 保留舊測試專用讀取入口，明確沿用 goodshepherdback 的歷史測試組織。
    /// 這個入口不是新的組織選擇器；多測試組織命令必須經共同CLI傳入明確 target，
    /// 以免因catalog擴充而把舊無參數呼叫靜默改到另一個組織。
    /// </summary>
    internal static SchemaSnapshot Read(IOrganizationService service, CancellationToken cancellationToken, bool retrieveAsIfPublished = true) =>
        Read(service, OrganizationCatalog.LoadDefault().GetTest("goodshepherdback"), cancellationToken, retrieveAsIfPublished);
    /// <summary>一次只讀完整metadata與註冊定義；SDK同步I/O前後驗caller取消，不建立未觀測Task或提前歸還正在入場的client。</summary>
    /// <param name="service">由命令lease擁有且有transport timeout的獨占服務。</param>
    /// <param name="target">共同入口核定的組織，server uniqueName必須一致，不能僅要求也在catalog內。</param>
    /// <param name="cancellationToken">命令owner取消訊號。</param>
    /// <param name="retrieveAsIfPublished">true盤點含未發布候選；false核對已發布結構，避免apply順便發布其他變更或把未發布當完成。</param>
    /// <returns>最多4096實體／100000欄、各註冊metadata集合50000列的純值完整快照；業務Core的5000限制不變。</returns>
    internal static SchemaSnapshot Read(IOrganizationService service, OrganizationDefinition target, CancellationToken cancellationToken, bool retrieveAsIfPublished = true)
    {
        ArgumentNullException.ThrowIfNull(service);
        cancellationToken.ThrowIfCancellationRequested();
        var current = Execute<RetrieveCurrentOrganizationResponse>(service,
            new RetrieveCurrentOrganizationRequest { AccessType = EndpointAccessType.Default }, cancellationToken).Detail;
        if (current is null || current.OrganizationId == Guid.Empty
            || !string.Equals(current.UniqueName, target.Name, StringComparison.OrdinalIgnoreCase)
            || !Version.TryParse(current.OrganizationVersion, out _))
            throw new InvalidDataException("Organization metadata does not match the authorized deployment.");
        var organization = service.Retrieve("organization", current.OrganizationId, new ColumnSet("languagecode"));
        cancellationToken.ThrowIfCancellationRequested();
        if (organization is null || organization.Id != current.OrganizationId || organization.LogicalName != "organization"
            || !organization.Attributes.TryGetValue("languagecode", out var rawLanguage) || rawLanguage is not int language || language is <= 0 or > 65535)
            throw new InvalidDataException("Organization language metadata is incomplete.");
        var metadata = Execute<RetrieveAllEntitiesResponse>(service,
            new RetrieveAllEntitiesRequest { EntityFilters = EntityFilters.All, RetrieveAsIfPublished = retrieveAsIfPublished }, cancellationToken).EntityMetadata;
        if (metadata is null || metadata.Length is < 1 or > 4096)
            throw new InvalidDataException("Entity metadata is incomplete or exceeds its bounded budget.");
        var entities = new List<SchemaEntityState>(metadata.Length);
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var attributeCount = 0;
        foreach (var entity in metadata)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entity is null || !Identity(entity.MetadataId, entity.LogicalName, ids, names)
                || entity.Attributes is null || entity.Attributes.Length > 2048 || entity.Keys?.Length > 32)
                throw new InvalidDataException("Entity metadata identity or budget is invalid.");
            attributeCount = checked(attributeCount + entity.Attributes.Length);
            if (attributeCount > 100_000) throw new InvalidDataException("Attribute metadata exceeds its total budget.");
            var fieldIds = new HashSet<Guid>();
            var fieldNames = new HashSet<string>(StringComparer.Ordinal);
            var fields = new List<SchemaFieldState>(entity.Attributes.Length);
            foreach (var attribute in entity.Attributes)
            {
                if (attribute is null || !Identity(attribute.MetadataId, attribute.LogicalName, fieldIds, fieldNames))
                    throw new InvalidDataException("Attribute metadata identity is invalid.");
                fields.Add(ProjectField(entity.LogicalName, attribute));
            }
            var keys = new List<SchemaKeyState>();
            var keyIds = new HashSet<Guid>();
            var keyNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in entity.Keys ?? Array.Empty<EntityKeyMetadata>())
            {
                if (key is null || !Identity(key.MetadataId, key.LogicalName, keyIds, keyNames)
                    || key.KeyAttributes is null || key.KeyAttributes.Length is < 1 or > 16
                    || key.KeyAttributes.Distinct(StringComparer.Ordinal).Count() != key.KeyAttributes.Length
                    || key.KeyAttributes.Any(name => !fieldNames.Contains(name)))
                    throw new InvalidDataException("Alternate key metadata identity is invalid.");
                keys.Add(new SchemaKeyState(key.MetadataId!.Value, key.LogicalName,
                    Array.AsReadOnly(key.KeyAttributes.Order(StringComparer.Ordinal).ToArray()), key.EntityKeyIndexStatus.ToString()));
            }
            entities.Add(new SchemaEntityState(entity.MetadataId!.Value, entity.LogicalName,
                entity.PrimaryIdAttribute ?? "", entity.PrimaryNameAttribute ?? "", entity.OwnershipType?.ToString() ?? "Unknown",
                entity.IsAuditEnabled?.Value, entity.IsOptimisticConcurrencyEnabled, entity.IsManaged,
                Array.AsReadOnly(fields.OrderBy(field => field.LogicalName, StringComparer.Ordinal).ToArray()),
                Array.AsReadOnly(keys.OrderBy(key => key.LogicalName, StringComparer.Ordinal).ToArray())));
        }
        var solutions = ReadRows(service, "solution", new ColumnSet("solutionid", "uniquename", "ismanaged", "publisherid"), cancellationToken,
            query => query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, "SpeechMessageCore"))
            .Select(row => new SchemaSolutionState(row.Id, Text(row, "uniquename"), Required<bool>(row, "ismanaged"), Lookup(row, "publisherid"))).ToArray();
        if (solutions.Length > 1) throw new InvalidDataException("Solution identity is ambiguous.");
        var publishers = ReadRows(service, "publisher", new ColumnSet("publisherid", "uniquename", "customizationprefix"), cancellationToken)
            // 內建publisher可沒有自訂prefix；保留它的正式身份供唯讀盤點，planner仍只選明確new前綴，不把空值當符合。
            .Select(row => new SchemaPublisherState(row.Id, Text(row, "uniquename"), OptionalText(row, "customizationprefix"))).ToArray();
        if (publishers.Select(row => row.Name).Distinct(StringComparer.Ordinal).Count() != publishers.Length)
            throw new InvalidDataException("Publisher identity is ambiguous.");
        var components = solutions.Length == 0 ? Array.Empty<SchemaComponentState>()
            : ReadRows(service, "solutioncomponent", new ColumnSet("solutioncomponentid", "componenttype", "objectid", "rootcomponentbehavior", "rootsolutioncomponentid"), cancellationToken,
                query => query.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solutions[0].Id))
                .Select(ProjectComponent).ToArray();
        if (components.Any(component => component.ObjectId == Guid.Empty)
            || components.Select(component => (component.Type, component.ObjectId)).Distinct().Count() != components.Length)
            throw new InvalidDataException("Solution component identity is ambiguous.");
        var filters = ReadRows(service, "sdkmessagefilter", new ColumnSet("sdkmessagefilterid", "sdkmessageid", "primaryobjecttypecode", "secondaryobjecttypecode"), cancellationToken)
            .Select(row => new SchemaFilterState(row.Id, Lookup(row, "sdkmessageid"), OptionalText(row, "primaryobjecttypecode"), OptionalText(row, "secondaryobjecttypecode"))).ToArray();
        var steps = ReadRows(service, "sdkmessageprocessingstep", new ColumnSet("sdkmessageprocessingstepid", "sdkmessageid", "sdkmessagefilterid", "eventhandler", "stage", "mode", "rank", "statecode", "filteringattributes"), cancellationToken)
            .Select(row => new SchemaStepState(row.Id, Lookup(row, "sdkmessageid"), Lookup(row, "sdkmessagefilterid", optional: true),
                Lookup(row, "eventhandler"), Required<OptionSetValue>(row, "stage").Value, Required<OptionSetValue>(row, "mode").Value,
                Required<int>(row, "rank"), Required<OptionSetValue>(row, "statecode").Value, OptionalText(row, "filteringattributes"))).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new SchemaSnapshot
        {
            OrganizationId = current.OrganizationId, Organization = current.UniqueName, Version = current.OrganizationVersion, LanguageCode = language,
            Entities = Array.AsReadOnly(entities.OrderBy(entity => entity.LogicalName, StringComparer.Ordinal).ToArray()),
            Solutions = Array.AsReadOnly(solutions), Publishers = Array.AsReadOnly(publishers.OrderBy(publisher => publisher.Name, StringComparer.Ordinal).ToArray()),
            Components = Array.AsReadOnly(components.OrderBy(component => component.Type).ThenBy(component => component.ObjectId).ToArray()),
            Filters = Array.AsReadOnly(filters.OrderBy(filter => filter.Id).ToArray()), Steps = Array.AsReadOnly(steps.OrderBy(step => step.Id).ToArray())
        };
    }

    /// <summary>複製solution根包含政策；根ID官方型別為Guid。缺值保持未知，非法值拒絕，避免錯誤推論已包含子元件；不保留SDK參照。</summary>
    private static SchemaComponentState ProjectComponent(Entity row)
    {
        int? behavior = row.Attributes.ContainsKey("rootcomponentbehavior") ? Required<OptionSetValue>(row, "rootcomponentbehavior").Value : null;
        Guid? rootId = row.Attributes.ContainsKey("rootsolutioncomponentid") ? Required<Guid>(row, "rootsolutioncomponentid") : null;
        if (behavior is < 0 or > 2 || rootId == Guid.Empty) throw new InvalidDataException("Solution component root metadata is invalid.");
        return new SchemaComponentState(row.Id, Required<OptionSetValue>(row, "componenttype").Value, Required<Guid>(row, "objectid"))
        { RootBehavior = behavior, RootId = rootId };
    }

    /// <summary>只映射schema功能約束；未知型別保留其正式名稱供匯出，不能在plan中假裝等於任一支援型別。</summary>
    private static SchemaFieldState ProjectField(string entityName, AttributeMetadata field)
    {
        var type = field switch
        {
            StringAttributeMetadata => "string", MemoAttributeMetadata => "memo", IntegerAttributeMetadata => "integer",
            BigIntAttributeMetadata when entityName == "account" && field.LogicalName == "new_trialgeneration" ||
                entityName == "new_venuebooking" && field.LogicalName == "new_approvalversion" ||
                entityName == "new_venueintent" && field.LogicalName == "new_bookingversion" ||
                entityName == "new_gs2weeklysnapshot" && field.LogicalName == "new_version" => "bigint",
            UniqueIdentifierAttributeMetadata when entityName == "new_venuebooking" &&
                field.LogicalName == "new_originalrequestid" => "uniqueidentifier",
            BooleanAttributeMetadata => "boolean",
            LookupAttributeMetadata => "lookup", PicklistAttributeMetadata => "choice", DateTimeAttributeMetadata => "datetime",
            _ => field.AttributeType?.ToString() ?? "Unknown"
        };
        var targets = field is LookupAttributeMetadata lookup ? lookup.Targets ?? Array.Empty<string>() : Array.Empty<string>();
        var options = field switch
        {
            PicklistAttributeMetadata choice => choice.OptionSet?.Options.Select(option =>
                option.Value ?? throw new InvalidDataException("Option metadata has no stable identity.")).ToArray()
                ?? throw new InvalidDataException("Choice metadata is incomplete."),
            BooleanAttributeMetadata boolean when boolean.OptionSet?.TrueOption?.Value is 1 &&
                boolean.OptionSet.FalseOption?.Value is 0 => [0, 1],
            BooleanAttributeMetadata => Array.Empty<int>(),
            _ => Array.Empty<int>()
        };
        // 這是完整組織metadata而非P1單目標lookup清單。D365 regardingobjectid合法含數百表，
        // 唯讀實測379個目標；上限沿用全組織4096表預算，仍拒重複／非法名稱，不能靜默刪掉多型目標。
        if (options.Length > 4096 || options.Distinct().Count() != options.Length || targets.Length > 4096
            || targets.Any(target => string.IsNullOrWhiteSpace(target) || target.Length > 128)
            || targets.Distinct(StringComparer.Ordinal).Count() != targets.Length)
            throw new InvalidDataException("Attribute metadata contains duplicate identities or exceeds its budget.");
        // 只投影明確由 schema 候選驗收的整數上下限，供 planner 逐值核對；其他欄位維持舊快照指紋。
        var bounded = (entityName == G1SecondBatch.PaymentIntent && field.LogicalName == "new_amount" ||
            entityName == "new_serviceinvitationreceipt" && field.LogicalName is "new_action" or "new_slotstatus" ||
            entityName == "new_slotcandidate" && field.LogicalName is "new_rank" or "new_remindcount" ||
            entityName == G5ProductPhase.Survey && field.LogicalName == "new_minimumresponses" ||
            entityName == "new_venue" && field.LogicalName is "new_holdhours" or "new_beforebufferslots" or "new_afterbufferslots" or "new_maximumattendance" or "new_maximumquantity" ||
            entityName == "new_venuebooking" && field.LogicalName is "new_escalationstage" or "new_attendance" or "new_quantity" or "new_weeklyoccurrences" ||
            entityName == "new_leaveoutbox" && field.LogicalName is "new_payloadversion" or "new_attemptcount" ||
            entityName == "new_leaveattachment" && field.LogicalName == "new_bytelength" ||
            entityName == "new_f12reservation" && field.LogicalName is "new_generation" or "new_clockepoch" or
                "new_accounttestflag" or "new_createexpectedgeneration" or "new_confirmexpectedgeneration" or
                "new_confirmgeneration" or "new_cleanupexpectedgeneration" ||
            entityName == "new_f12roundgrant" && field.LogicalName is "new_reviewversion" or "new_retainbaseline" ||
            entityName == "new_f12clockauthority" && field.LogicalName is "new_epoch" or "new_maxwallskewms")
            ? field as IntegerAttributeMetadata : null;
        return new SchemaFieldState(field.MetadataId!.Value, field.LogicalName, type,
            field is StringAttributeMetadata text ? text.MaxLength : field is MemoAttributeMetadata memo ? memo.MaxLength : null,
            field.RequiredLevel?.Value.ToString() ?? "Unknown", field.IsSecured,
            Array.AsReadOnly(targets.OrderBy(target => target, StringComparer.Ordinal).ToArray()),
            field is DateTimeAttributeMetadata date ? date.DateTimeBehavior?.Value ?? "Unknown" : "",
            field is DateTimeAttributeMetadata formatted ? formatted.Format?.ToString() ?? "Unknown" : "",
            Array.AsReadOnly(options.Order().ToArray()), field.IsManaged, field.IsAuditEnabled?.Value)
        {
            ChoiceIsGlobal = field is PicklistAttributeMetadata picklist ? picklist.OptionSet?.IsGlobal : null,
            Minimum = bounded?.MinValue,
            Maximum = bounded?.MaxValue
        };
    }

    /// <summary>重用Core單頁／正式ID守門，metadata匯出另以十頁五萬列有界聚合；不改Core業務查詢5000列契約，不回傳部分定義。</summary>
    private static List<Entity> ReadRows(IOrganizationService service, string table, ColumnSet columns,
        CancellationToken cancellationToken, Action<QueryExpression>? configure = null)
    {
        var query = new QueryExpression(table) { ColumnSet = columns };
        query.AddOrder(table + "id", OrderType.Ascending);
        configure?.Invoke(query);
        var rows = new List<Entity>();
        var identities = new HashSet<Guid>();
        var cookies = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 1; page <= 10; page++)
        {
            query.PageInfo.PageNumber = page;
            query.PageInfo.Count = 5000;
            var result = service.RetrieveMultipleAsync(query, cancellationToken).GetAwaiter().GetResult();
            if (result.Entities.Count > 50_000 - rows.Count || result.MoreRecords && result.Entities.Count == 0)
                throw new InvalidDataException("Metadata collection exceeds its budget or contains an incomplete page.");
            foreach (var row in result.Entities)
            {
                if (!identities.Add(row.Id)) throw new InvalidDataException("Metadata collection contains duplicate database identities.");
                rows.Add(row);
            }
            if (!result.MoreRecords) return rows;
            var cookie = result.PagingCookie;
            if (cookie is null || cookie.Length is < 1 or > 65536 || !cookies.Add(cookie))
                throw new InvalidDataException("Metadata paging continuation is invalid.");
            query.PageInfo.PagingCookie = cookie;
        }
        throw new InvalidDataException("Metadata collection exceeds its page budget.");
    }

    /// <summary>SDKmessage前後檢查取消與強型別回應，不把錯型別回應當空成功。</summary>
    private static T Execute<T>(IOrganizationService service, OrganizationRequest request, CancellationToken cancellationToken) where T : OrganizationResponse
    {
        cancellationToken.ThrowIfCancellationRequested();
        var response = service.Execute(request);
        cancellationToken.ThrowIfCancellationRequested();
        return response as T ?? throw new InvalidDataException("Metadata message returned an unexpected response.");
    }

    /// <summary>正式metadata ID及邏輯身份都必須存在且在同一消費集合唯一；不同顯示名不是替代身份。</summary>
    private static bool Identity(Guid? id, string? name, HashSet<Guid> ids, HashSet<string> names) =>
        id is { } value && value != Guid.Empty && ids.Add(value) && !string.IsNullOrWhiteSpace(name) && name.Length <= 128 && names.Add(name);
    /// <summary>固定欄位型別缺失即拒絕，不以SDK預設false/0掩蓋不完整回應。</summary>
    private static T Required<T>(Entity row, string field) => row.Attributes.TryGetValue(field, out var raw) && raw is T value
        ? value : throw new InvalidDataException("Metadata record has a missing or invalid required attribute.");
    /// <summary>必填metadata純文字有界，不回顯錯值。</summary>
    private static string Text(Entity row, string field)
    {
        var value = Required<string>(row, field);
        return !string.IsNullOrWhiteSpace(value) && value.Length <= 256 ? value : throw new InvalidDataException("Metadata identity text is invalid.");
    }
    /// <summary>選填定義文字仍有限制，避免設定本文意外流入metadata快照。</summary>
    private static string OptionalText(Entity row, string field) => !row.Attributes.ContainsKey(field) ? ""
        : Required<string>(row, field) is { Length: <= 8192 } value ? value : throw new InvalidDataException("Metadata definition text exceeds its budget.");
    /// <summary>只複製lookup正式ID，不保存SDK EntityReference或DisplayName。</summary>
    private static Guid Lookup(Entity row, string field, bool optional = false)
    {
        if (optional && !row.Attributes.ContainsKey(field)) return Guid.Empty;
        var value = Required<EntityReference>(row, field).Id;
        return value != Guid.Empty ? value : throw new InvalidDataException("Metadata lookup identity is missing.");
    }
}
