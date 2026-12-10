/*
 * 檔案整體說明
 *
 * 目的與定位：界定 G4-0 第 12 階段的三測試組織平台層，並將好牧人產品的
 * account 生命週期與平台七表的離線套用各自守門。兩種邏輯範圍各參與結構雜湊。
 * 主要功能與流程：清單載入後驗七張新表、教會查閱、五份公用檢視及所有新鍵。
 * 規劃前驗已知複本 GUID、既有未受控方案、跨表查閱依賴及好牧人的 G3 先行結構。
 * 產品計畫只允許在原欄追加兩個選項。平台候選限指定複本首批七張新表、五個新檢視及必要元件；
 * 前後比較保留所有前期投影，既有目標的雙端關聯另由完整 SDK 護欄精確驗證。
 * 精確欄位讀回使用同一原欄 ID，數值須與完整快照相同，每個存在的選項均核對唯一 LCID 1028 標籤。
 * 隔離與生命週期：本檔只接受單次命令的清單和中繼資料純值，不持有 SDK、憑證、
 * 可變靜態集合、租戶列或背景資源。異組織、未放行前置或既有條件漂移即拒絕整份計畫。
 * 維護與驗證：測試以獨立的規劃書值、三個複本識別、缺少索引或查閱目標以及錯誤選項驗失敗。
 * 純值候選不代表套用、索引已啟用、供應商交易或測試環境已驗收。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>G4 平台七表及產品生命週期的精確權威範圍與各自的離線套用守門。</summary>
internal static class G4ProductPhase
{
    /// <summary>平台結構批次的固定數值，前期與其他作用範圍不得共用。</summary>
    internal const int Number = 12;

    /// <summary>平台清單的雜湊範圍，其下七表在三測試組織共用。</summary>
    internal const string PlatformScope = "12-platform";

    /// <summary>產品清單的雜湊範圍，僅允許好牧人的既有選項新增。</summary>
    internal const string LifecycleScope = "12-lifecycle";

    /// <summary>CR-A-015 試用 claim 與續作帳本的隔離產品層範圍，只在 goodshepherd20。</summary>
    internal const string LifecyclePersistenceScope = "12-lifecycle-persistence";

    /// <summary>七張平台表首次套用的受限命令列範圍，只能進入 goodshepherd20 和單次送出標記。</summary>
    internal const string PlatformFirstOption = "12-platform-first";

    /// <summary>供專屬載入器明確選取。前期平台資料夾的預設列舉會略過此檔。</summary>
    internal const string PlatformFile = "gs2-g4-billing.schema.json";

    /// <summary>五份公用檢視的隔離分組，不能被一般組織層當成 schema 層選取。</summary>
    internal const string ViewLayer = "platform-phase12";

    /// <summary>目前候選只接受三個已知測試複本，其他名稱在讀取清單前拒絕。</summary>
    internal static bool IsPlatformOrganization(string organization) =>
        organization is "goodshepherd20" or "construction" or "association";

    /// <summary>平台批次只讀取 G1 已存在的查閱目標，不將它們新增、納入或重新定義。</summary>
    internal static bool IsExistingTarget(string entity) => entity is "account" or "contact" or "new_linechannel";

    /// <summary>CR-A-015 lookup 可指向既有 G1 宮格表，但一般 G4 平台 scope 不因此擴大。</summary>
    internal static bool IsLifecyclePersistenceTarget(string entity) => entity is "account" or "new_linechannel" or "new_menuset";

    /// <summary>CR-A-015 只建立五張明列的試用維護、資源清理、換版、排程及異常旁表。</summary>
    internal static bool IsLifecyclePersistenceTable(string entity) => entity is
        "new_gs2trialclaim" or "new_gs2cleanupresource" or "new_gs2menuswap" or "new_gs2trialjob" or "new_gs2lifecycleincident";

    /// <summary>每次回傳固定欄位清單，避免共用可變容器承載部署白名單。</summary>
    private static string[] LifecyclePersistenceFields(string entity) => entity switch
    {
        "new_gs2trialclaim" => ["new_name", "new_tenantid", "new_trialid", "new_generation", "new_operationid",
            "new_action", "new_claimstatus", "new_fence", "new_claimedon", "new_leaseexpireson",
            "new_providerstatus", "new_providercode", "new_providermessage"],
        "new_gs2cleanupresource" => ["new_name", "new_tenantid", "new_trialid", "new_generation", "new_operationid",
            "new_fence", "new_leaseexpireson", "new_resourcekind", "new_entitylogicalname", "new_resourceid",
            "new_cleanupstatus", "new_completedon"],
        "new_gs2menuswap" => ["new_name", "new_tenantid", "new_trialid", "new_generation", "new_operationid",
            "new_fence", "new_leaseexpireson", "new_originalchannelid", "new_targetchannelid", "new_originalmenusetid",
            "new_targetmenusetid", "new_swapstatus", "new_preparedon", "new_linkedon", "new_verifiedon", "new_retiredon"],
        "new_gs2trialjob" => ["new_name", "new_tenantid", "new_trialid", "new_generation", "new_jobkey", "new_jobkind",
            "new_operationid", "new_dueon", "new_jobstatus"],
        "new_gs2lifecycleincident" => ["new_name", "new_tenantid", "new_trialid", "new_generation", "new_operationid",
            "new_incidentkey", "new_incidentkind", "new_resourcekey", "new_incidentstatus", "new_notificationintent", "new_createdonutc"],
        _ => []
    };

    /// <summary>完整範圍的結構白名單。行事曆及教會特有產品表不得進入平台候選。</summary>
    internal static bool IsPlatformTable(string entity) =>
        entity is "new_billingperiod" or "new_billingcharge" or "new_billingcontact" or "new_paymentattempt" or
            "new_quotamonth" or "new_quotaledger" or "new_platformquotasnapshot";

    /// <summary>六值局部選項補值只適用最初建立的帳期狀態。其他表欄不可引用六值參照。</summary>
    internal static bool HasSixOptionWireReference(string entity, string field) =>
        entity == "new_billingperiod" && field == "new_periodstatus";

    /// <summary>檢查平台候選只含七張新表與五份非預設檢視，並保護教會識別。</summary>
    internal static void RequirePlatformScope(SchemaDefinition definition)
    {
        if (definition.ActivePhase != Number || definition.Entities.Count != 7 || definition.Forms.Count != 0 ||
            definition.Views is not { Count: 5 } ||
            definition.Views.Any(view => view is null || view.IsDefault ||
                view.Entity is not ("new_billingperiod" or "new_paymentattempt" or "new_platformquotasnapshot"
                    or "new_billingcontact" or "new_quotamonth")) ||
            definition.Views.Select(view => view.Entity).Distinct(StringComparer.Ordinal).Count() != 5 ||
            definition.Entities.Any(entity => !entity.IsNew || !IsPlatformTable(entity.LogicalName) ||
                entity.OwnershipType != (entity.LogicalName is "new_billingcontact" or "new_quotamonth" ? "UserOwned" : "OrganizationOwned") ||
                entity.Fields.Any(field => field.Type == "lookup" && field.CascadeMerge is null) ||
                entity.LogicalName != "new_paymentattempt" && entity.Keys.Count != 1 ||
                entity.Keys.SelectMany(key => key.Attributes).Any(attribute =>
                    !entity.Fields.Any(field => field.LogicalName == attribute && field.Required)) ||
                (entity.LogicalName == "new_platformquotasnapshot"
                    ? entity.Fields.Any(field => field.LogicalName == "new_tenantid")
                    : !entity.Audit || !entity.Fields.Any(field => field is
                        { LogicalName: "new_tenantid", Target: "account", Type: "lookup", CascadeMerge: "Cascade", Required: true }))))
            throw new InvalidDataException("G4 platform scope requires the seven approved tables and five new views.");

        var keys = definition.Entities.Single(entity => entity.LogicalName == "new_paymentattempt").Keys;
        if (keys.Count != 2 ||
            !keys.Any(key => key.Attributes is ["new_merchantorderno"]) ||
            !keys.Any(key => key.Attributes is ["new_billingperiodid", "new_attemptno"]))
            throw new InvalidDataException("G4 payment attempts require both independent alternate keys.");
    }

    /// <summary>限定離線首批七表的操作及 UI。任何表已存在時必須另行盤點，不能補欄或重跑部分結果。</summary>
    internal static void RequirePlatformAddOnly(SchemaPlan plan, SchemaSnapshot before)
    {
        if (before.Organization != "goodshepherd20" || before.LanguageCode != 1028 ||
            plan.Organization != before.Organization || plan.OrganizationId != before.OrganizationId ||
            before.Entities.Any(entity => IsPlatformTable(entity.LogicalName)) || plan.PendingKeys.Count != 0 ||
            plan.Operations.Count(operation => operation.Kind == "CreateEntity") != 7 ||
            plan.Operations.Where(operation => operation.Kind == "CreateEntity").Select(operation => operation.Entity)
                .Distinct(StringComparer.Ordinal).Count() != 7 ||
            plan.Operations.Any(operation => !IsPlatformTable(operation.Entity) || operation.Id != Guid.Empty ||
                operation.Kind is not ("CreateEntity" or "CreateAttribute" or "CreateLookup" or "CreateKey"
                    or "IncludeEntity" or "IncludeAttribute" or "IncludeKey")) ||
            plan.Ui is not { Changes: 15, Views.Count: 5, EntityShells.Count: 5, Forms: null } ui ||
            ui.SolutionId == Guid.Empty ||
            ui.Views.Any(view => view.Id != Guid.Empty || !view.NeedsWrite || view.Included) ||
            ui.EntityShells.Any(shell => !shell.NeedsInclude || shell.EntityId != Guid.Empty || shell.ComponentId != Guid.Empty))
            throw new InvalidDataException("G4 platform apply permits only its seven first-time tables, new views and necessary components.");
    }

    /// <summary>
    /// 只以同租約完整雙來源的純值綁定 CreateEntity 當次正式 ID 與物件型別碼。輕量投影及全域差集不作型別碼來源。
    /// </summary>
    internal static G4PlatformNativeAdditions.CreatedTable ReadCreatedPlatformTable(UiMetadataPublicationGuard.Snapshot wire,
        string logicalName, Guid entityId)
    {
        if (entityId == Guid.Empty ||
            wire.Values.GetValueOrDefault(logicalName + ".MetadataId") is not { Type: "System.Guid", Value: Guid observedId } ||
            observedId != entityId ||
            wire.Values.GetValueOrDefault(logicalName + ".ObjectTypeCode") is not { Type: "System.Int32", Value: int code } ||
            code < 10_000)
            throw new InvalidDataException("G4 platform apply could not bind the created table identity and object type code.");
        return new(logicalName, entityId, code);
    }

    /// <summary>發布前後沿用首讀的正式表收據，先驗完整純值基準再複驗同一張表與型別碼。</summary>
    internal static void RequireSameCreatedPlatformTables(UiMetadataPublicationGuard.Snapshot wire,
        IReadOnlyCollection<G4PlatformNativeAdditions.CreatedTable> tables, CancellationToken ct)
    {
        foreach (var table in tables)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadCreatedPlatformTable(wire, table.LogicalName, table.EntityId) != table)
                throw new InvalidDataException("G4 platform apply detected a change to a created table identity or object type code.");
        }
    }

    /// <summary>
    /// 在工作版本及發布版本先逆轉具名原生增量，再比對所有既有表及 Core 元件。只接受本輪正式回應識別，
    /// 不移除原元件列。明列的子元件若帶根，須指向其本輪實體；根已包含子元件時可省略子列。
    /// </summary>
    internal static void RequirePlatformExistingUnchanged(SchemaSnapshot before, SchemaSnapshot after,
        IReadOnlyCollection<G4PlatformNativeAdditions.CreatedTable> tables,
        IReadOnlyDictionary<(int Type, Guid ObjectId), Guid> allowedComponents, CancellationToken ct, bool survey = false)
    {
        var normalized = survey
            ? G4PlatformNativeAdditions.NormalizePhase13(before, after, tables, ct)
            : G4PlatformNativeAdditions.Normalize(before, after, tables, ct);
        var priorIds = before.Components.Select(component => component.Id).ToHashSet();
        var roots = normalized.Components.Where(component => component.Type == 1 && component.RootId is null)
            .ToDictionary(component => component.Id, component => component.ObjectId);
        var remainingComponents = new List<SchemaComponentState>();
        foreach (var component in normalized.Components)
        {
            ct.ThrowIfCancellationRequested();
            if (priorIds.Contains(component.Id) ||
                !allowedComponents.TryGetValue((component.Type, component.ObjectId), out var owningTable))
            {
                remainingComponents.Add(component);
                continue;
            }
            // 只承認 Core 的新表根及核准的欄、鍵或當次 CreateOneToMany 回應關聯。
            if (component.Type == 1 && (component.RootId is not null || component.RootBehavior == 2) ||
                component.RootId is { } rootId && roots.GetValueOrDefault(rootId) != owningTable ||
                component.Type == 10 && (component.RootId is null || component.RootBehavior != 0))
                throw new InvalidDataException("G4 platform apply detected unexpected ownership of a created solution component.");
        }
        var priorShape = normalized with
        {
            Entities = normalized.Entities.Where(entity =>
                !(survey ? G5ProductPhase.IsSurveyTable(entity.LogicalName) : IsPlatformTable(entity.LogicalName))).ToArray(),
            Components = remainingComponents
        };
        if (SchemaFiles.HashValue(before) != SchemaFiles.HashValue(priorShape))
            throw new InvalidDataException("G4 platform apply detected changes to existing schema or unrelated components.");
    }

    /// <summary>確認只描述固定既有 account 欄、不加欄或表，其九個名稱和值完整一致。</summary>
    internal static void RequireLifecycleScope(SchemaDefinition definition)
    {
        if (definition.ActivePhase != Number || definition.Views.Count != 0 || definition.Forms.Count != 0 ||
            definition.Entities is not [{ LogicalName: "account", IsNew: false, Keys.Count: 0, Fields: [var field] }] ||
            field is not { LogicalName: "new_lifecyclestatus", Type: "choice", Required: false, Secured: false } ||
            !LifecycleOptions().SequenceEqual(field.Options))
            throw new InvalidDataException("G4 lifecycle scope requires the approved existing field and its nine option values.");
    }

    /// <summary>精確限制 CR-A-015；不得藉新 phase 修改原七表、帳戶其他欄位或 G4-0 的選項範圍。</summary>
    internal static void RequireLifecyclePersistenceScope(SchemaDefinition definition)
    {
        if (definition.ActivePhase != Number || definition.Views.Count != 0 || definition.Forms.Count != 0 ||
            definition.Entities.Count != 6 ||
            definition.Entities.SingleOrDefault(entity => entity.LogicalName == "account") is not
                { IsNew: false, Keys.Count: 0, Fields: [{ LogicalName: "new_trialgeneration", Type: "string", MaxLength: 19, Required: false }] } ||
            definition.Entities.Where(entity => entity.IsNew).Count() != 5 ||
            definition.Entities.Where(entity => entity.IsNew).Any(entity => !IsLifecyclePersistenceTable(entity.LogicalName)) ||
            definition.Entities.Where(entity => entity.IsNew).Any(entity =>
                !entity.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal)
                    .SequenceEqual(LifecyclePersistenceFields(entity.LogicalName).Order(StringComparer.Ordinal), StringComparer.Ordinal)))
            throw new InvalidDataException("G4 lifecycle persistence scope requires the approved account generation and five lifecycle tables.");

        var tables = definition.Entities.Where(entity => entity.IsNew).ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        RequireLifecycleTable(tables["new_gs2trialclaim"], "new_gs2trialclaimid", "new_ak_gs2trialclaim_scope",
            ["new_tenantid", "new_trialid", "new_generation"], "new_ak_gs2trialclaim_operation",
            ["new_tenantid", "new_operationid"]);
        RequireLifecycleTable(tables["new_gs2cleanupresource"], "new_gs2cleanupresourceid",
            "new_ak_gs2cleanupresource_resource",
            ["new_tenantid", "new_trialid", "new_generation", "new_resourcekind", "new_entitylogicalname", "new_resourceid"]);
        RequireLifecycleTable(tables["new_gs2menuswap"], "new_gs2menuswapid",
            "new_ak_gs2menuswap_trialgeneration", ["new_tenantid", "new_trialid", "new_generation"],
            "new_ak_gs2menuswap_operation", ["new_tenantid", "new_operationid"]);
        RequireLifecycleTable(tables["new_gs2trialjob"], "new_gs2trialjobid", "new_ak_gs2trialjob_scope",
            ["new_tenantid", "new_trialid", "new_generation", "new_jobkind"], "new_ak_gs2trialjob_jobkey",
            ["new_tenantid", "new_jobkey"]);
        RequireLifecycleTable(tables["new_gs2lifecycleincident"], "new_gs2lifecycleincidentid",
            "new_ak_gs2lifecycleincident_key", ["new_tenantid", "new_incidentkey"]);

        foreach (var field in tables.Values.SelectMany(entity => entity.Fields).Where(field => field.Type == "lookup"))
        {
            if (field.CascadeMerge != (field.Target == "account" ? "Cascade" : "NoCascade"))
                throw new InvalidDataException("G4 lifecycle lookup merge policy is incomplete.");
        }
    }

    /// <summary>將 CR-A-015 plan 綁定 goodshepherd20 當次快照與固定定義，僅接受五表及 Account 世代欄的新增操作。</summary>
    internal static void RequireLifecyclePersistencePlan(SchemaPlan plan, SchemaSnapshot snapshot,
        SchemaDefinition definition)
    {
        if (snapshot.Organization != "goodshepherd20" ||
            snapshot.OrganizationId != Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            definition.PhaseScope != LifecyclePersistenceScope ||
            plan.Organization != snapshot.Organization || plan.OrganizationId != snapshot.OrganizationId ||
            plan.Fingerprint != SchemaFiles.HashValue(snapshot) || plan.SchemaHash != SchemaFiles.Hash(definition) ||
            plan.Ui is not null || plan.PendingKeys.Count != 0 ||
            plan.Operations.Select(OperationIdentity).Distinct(StringComparer.Ordinal).Count() != plan.Operations.Count ||
            plan.Operations.Any(operation => !IsLifecyclePersistenceOperation(operation, definition)))
            throw new InvalidDataException("G4 lifecycle persistence plan exceeds its fixed goodshepherd20 add-only scope.");
    }

    /// <summary>只允許核定旁表與世代欄之 Create／Include 操作，不承認更新、刪除、方案建立或其他 phase。</summary>
    private static bool IsLifecyclePersistenceOperation(SchemaOperation operation, SchemaDefinition definition)
    {
        var entity = definition.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity);
        if (entity is null || operation.Entity != "account" && !entity.IsNew)
            return false;

        if (operation.Kind == "CreateEntity")
            return entity.IsNew && operation.Name == entity.PrimaryName;
        if (operation.Kind == "IncludeEntity")
            return entity.IsNew && operation.Name == entity.LogicalName;
        if (operation.Kind is "CreateAttribute" or "CreateLookup" or "IncludeAttribute")
        {
            var field = entity.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
            if (field is null)
                return false;
            if ((operation.Kind == "CreateAttribute" || operation.Kind == "CreateLookup") &&
                (operation.Kind == "CreateLookup") != (field.Type == "lookup"))
                return false;
            return entity.IsNew || field.LogicalName == "new_trialgeneration";
        }
        if (operation.Kind is "CreateKey" or "IncludeKey")
            return entity.IsNew && entity.Keys.Any(key => key.LogicalName == operation.Name);
        return false;
    }

    /// <summary>以操作類型、實體與元件名稱辨識重複 plan 項目。</summary>
    private static string OperationIdentity(SchemaOperation operation) =>
        operation.Kind + ":" + operation.Entity + ":" + operation.Name;

    /// <summary>核對每張 CR-A-015 旁表的 owner、稽核、樂觀並行、primary ID 與完整唯一鍵契約。</summary>
    private static void RequireLifecycleTable(SchemaEntity entity, string primaryId, string firstKey,
        string[] firstAttributes, string? secondKey = null, string[]? secondAttributes = null)
    {
        if (entity.OwnershipType != "UserOwned" || !entity.Audit || entity.OptimisticConcurrency != true ||
            entity.PrimaryName != "new_name" || !entity.Fields.Any(field => field.LogicalName == entity.PrimaryName && field.Type == "string" && field.Required) ||
            primaryId != entity.LogicalName + "id" ||
            entity.Keys.Count != (secondKey is null ? 1 : 2) ||
            !entity.Keys.Select(key => key.LogicalName).ToHashSet(StringComparer.Ordinal)
                .SetEquals(secondKey is null ? [firstKey] : [firstKey, secondKey]))
            throw new InvalidDataException("G4 lifecycle table owner, audit, concurrency, or identity contract is incomplete.");
        RequireKey(entity, firstKey, firstAttributes);
        if (secondKey is not null)
            RequireKey(entity, secondKey, secondAttributes ?? throw new InvalidDataException("Lifecycle secondary key is incomplete."));
    }

    /// <summary>Alternate key 屬性順序是唯一識別契約，所有 key 欄位都必須存在且必填。</summary>
    private static void RequireKey(SchemaEntity entity, string name, string[] attributes)
    {
        var key = entity.Keys.SingleOrDefault(item => item.LogicalName == name);
        if (key is null || !key.Attributes.SequenceEqual(attributes, StringComparer.Ordinal) ||
            key.Attributes.Any(attribute => !entity.Fields.Any(field => field.LogicalName == attribute && field.Required)))
            throw new InvalidDataException("G4 lifecycle active key contract is incomplete.");
    }

    /// <summary>核對既有測試複本、前期方案與參照目標。好牧人的第 11 階段所有產品表均須存在。</summary>
    internal static void RequireBaseline(SchemaDefinition definition, SchemaSnapshot snapshot)
    {
        var expectedId = snapshot.Organization switch
        {
            "goodshepherd20" => new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            "construction" => new Guid("9fec0fec-d8e7-f111-8cce-00155d007916"),
            "association" => new Guid("8b55234c-f7e7-f111-8cce-00155d007916"),
            _ => Guid.Empty
        };
        if (expectedId == Guid.Empty || snapshot.OrganizationId != expectedId ||
            snapshot.Solutions is not [{ Name: "SpeechMessageCore", Managed: false }])
            throw new InvalidDataException("G4 phase requires the approved test copy and existing schema solution.");

        if (definition.PhaseScope == PlatformScope)
        {
            if (snapshot.Entities.Count(entity => IsExistingTarget(entity.LogicalName)) != 3 ||
                snapshot.Organization == "goodshepherd20" &&
                snapshot.Entities.Count(entity => G3ProductPhase.IsNewTable(entity.LogicalName)) != 22)
                throw new InvalidDataException("G4 platform phase requires existing lookup targets and prior product tables.");
            return;
        }

        var field = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == "account")?.Fields
            .SingleOrDefault(item => item.LogicalName == "new_lifecyclestatus");
        if (definition.PhaseScope == LifecyclePersistenceScope)
        {
            if (snapshot.Organization != "goodshepherd20" ||
                snapshot.Entities.Count(entity => IsExistingTarget(entity.LogicalName)) != 3 ||
                snapshot.Entities.Count(entity => G3ProductPhase.IsNewTable(entity.LogicalName)) != 22 || field is not
                { Type: "choice", ChoiceIsGlobal: false, Managed: false, Secured: false } ||
                !Enumerable.Range(100000000, 9).All(field.Options.Contains) || field.Options.Count != 9 ||
                snapshot.Entities.Count(entity => entity.LogicalName == "new_menuset") != 1)
                throw new InvalidDataException("G4 lifecycle persistence requires the fixed goodshepherd20 G4 baseline.");
            return;
        }
        if (snapshot.Organization != "goodshepherd20" ||
            field is not { Type: "choice", ChoiceIsGlobal: false, Managed: false, Secured: false } ||
            !Enumerable.Range(100000000, 7).All(field.Options.Contains) ||
            field.Options.Any(value => value < 100000000 || value > 100000008) ||
            field.Options.Count != field.Options.Distinct().Count())
            throw new InvalidDataException("G4 lifecycle phase requires the existing seven local option values.");
    }

    /// <summary>
    /// 完整快照只有數值。獨立欄位讀回必須屬原正式欄與同一發布來源，且每個存在的值
    /// 具有唯一正確的繁中標籤。規劃可見待發布選項，驗收只能由呼叫端提供已發布來源。
    /// </summary>
    /// <param name="snapshot">已通過 G4 生命週期基線及候選規劃的完整快照。</param>
    /// <param name="metadata">從同一組織租約及同一發布模式讀回的單欄中繼資料。</param>
    internal static void RequireLifecycleLabels(SchemaSnapshot snapshot, AttributeMetadata metadata)
    {
        var expectedField = LifecycleField(snapshot);
        if (metadata is not PicklistAttributeMetadata
            {
                LogicalName: "new_lifecyclestatus", OptionSet: { IsGlobal: false, Options: { } options }
            } || metadata.MetadataId != expectedField.Id || options.Count != expectedField.Options.Count ||
            !options.Select(option => option.Value).ToHashSet().SetEquals(expectedField.Options.Select(value => (int?)value)))
            throw new InvalidDataException("G4 lifecycle column identity or option set changed between reads.");

        foreach (var expected in LifecycleOptions().Where(option => expectedField.Options.Contains(option.Value)))
        {
            var observed = options.Single(option => option.Value == expected.Value);
            var localized = observed.Label?.LocalizedLabels.Where(label => label.LanguageCode == 1028).Take(2).ToArray();
            if (localized is not [{ Label: var label }] || !string.Equals(label, expected.Label, StringComparison.Ordinal))
                throw new InvalidDataException("G4 lifecycle option is missing its exact Traditional Chinese label.");
        }
    }

    /// <summary>只允許新增兩個固定數值。即使一般規劃器可新增欄或方案成員，本產品範圍遇到這類操作就停止。</summary>
    internal static void RequireLifecycleOperations(SchemaPlan plan)
    {
        if (plan.Operations.Count > 2 || plan.Operations.Select(operation => operation.OptionValue).Distinct().Count() != plan.Operations.Count ||
            plan.Operations.Any(operation => operation is not
            { Kind: "AddOptionValue", Entity: "account", Name: "new_lifecyclestatus" } ||
            operation.OptionValue is not (100000007 or 100000008) ||
            operation.OptionLabel != (operation.OptionValue == 100000007 ? "欠費" : "暫停")))
            throw new InvalidDataException("G4 lifecycle phase can only add the two approved choices.");
    }

    /// <summary>套用候選必須使用組織基礎語言 1028 與正式欄 ID，不能以另一語系建立保留值。</summary>
    internal static void RequireLifecycleApply(SchemaPlan plan, SchemaSnapshot before)
    {
        RequireLifecycleOperations(plan);
        var field = LifecycleField(before);
        if (before.LanguageCode != 1028 || field.Id == Guid.Empty || plan.Ui is not null ||
            plan.PendingKeys.Count != 0 || plan.Operations.Any(operation => operation.Id != field.Id))
            throw new InvalidDataException("G4 lifecycle apply requires the original LCID 1028 field and only approved option additions.");
    }

    /// <summary>以完整來源各自的寫前快照加上計畫數值產生預期，拒絕方案身分或任何其他欄位與關聯漂移。</summary>
    internal static void RequireLifecycleDelta(SchemaSnapshot before, SchemaSnapshot after, SchemaPlan plan)
    {
        var field = LifecycleField(before);
        var expectedOptions = field.Options.Concat(plan.Operations.Select(operation => operation.OptionValue!.Value))
            .Order().ToArray();
        var expected = before with
        {
            Entities = before.Entities.Select(entity => entity.LogicalName == "account"
                ? entity with { Fields = entity.Fields.Select(attribute => attribute.Id == field.Id
                    ? attribute with { Options = expectedOptions } : attribute).ToArray() }
                : entity).ToArray()
        };
        if (SchemaFiles.HashValue(expected) != SchemaFiles.HashValue(after))
            throw new InvalidDataException("G4 lifecycle apply detected metadata outside the exact option delta.");
    }

    /// <summary>只使用已驗完整快照中的既有正式單欄，所有讀回與差分沿同一識別。</summary>
    private static SchemaFieldState LifecycleField(SchemaSnapshot snapshot) =>
        snapshot.Entities.Single(entity => entity.LogicalName == "account")
            .Fields.Single(field => field.LogicalName == "new_lifecyclestatus");

    /// <summary>每次回傳一份核定選項副本，保留既有標籤與新增選項的繁體中文正式值。</summary>
    private static SchemaOption[] LifecycleOptions() =>
    [
        new(100000000, "申請中"), new(100000001, "待啟用"), new(100000002, "試用中"),
        new(100000003, "進行中"), new(100000004, "待配發名額"), new(100000005, "保留中"),
        new(100000006, "已結束"), new(100000007, "欠費"), new(100000008, "暫停")
    ];
}
