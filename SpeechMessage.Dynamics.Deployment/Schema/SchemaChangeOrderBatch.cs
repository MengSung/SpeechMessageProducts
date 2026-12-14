/*
檔案整體說明

目的與定位：本檔將一張或多張已明確識別的 goodshepherd20 變更單，從同一份 metadata 快照規劃成單一、可稽核的離線合批計畫。
主要功能：每張來源清冊各自經 SchemaFiles、SchemaPlanner 與 SchemaAddOnlyScope 驗證，再將所有操作放入一份穩定排序的 SchemaPlan。CR-A-012 另以專用差勤 scope 重算並比對完整操作。每個結構操作有固定的執行責任單；同一既有表的方案納入只執行一次，並保留所有需要它的來源。其他重疊操作直接拒絕。
計畫與讀回：合批 plan 同時保存來源變更單編號、工作包、各自的 schema hash 與同快照原始 plan hash，且整組來源資料及逐項操作都納入 SHA-256。CreateReadback 先按原始快照重建完整計畫，再從同一份已發布 snapshot 逐項比對，輸出逐操作的已發布、缺件、待建鍵、衝突或缺關聯證據狀態；完成項目保留當次正式元件 ID。同欄多個選項以數值區分，已發布狀態須有當輪 SDK 標籤證據。離線只比對欄位投影；查閱欄及其相依 Active 鍵須具備當輪 SDK 雙端關聯證據才可判已發布。
信任邊界：輸入必須是已由固定 repo schema loader 讀取的單張清冊及當輪完整唯讀 snapshot；僅限 goodshepherd20。此類別不開 connector、不持有 SDK、檔案、憑證、操作鎖或資料列，也不提供 apply、verify 或 LiveGS2 入口。
失敗處理：拒絕正式組織、重複／缺漏來源單號、來源 plan 不同快照、未啟用索引、重複結構操作、錯誤變更單來源、跨組織或 SHA 不相符。呼叫端須移除失敗清冊並以同一份新鮮快照重新規劃，不可忽略錯誤後套用部分來源。
隔離與生命週期：純值及區域集合只在一次呼叫中存活，沒有靜態快取、非同步工作、連線或租約；方法返回後由呼叫端持有產生的不可變計畫。
驗證方式：離線測試使用 repo 清冊及合成 metadata，驗同快照來源、逐項來源標記、共用操作去重、重疊拒絕、正式組織拒絕及來源／操作竄改檢出。測試結果不代表計畫已套用或 D365 已讀回。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>只為 goodshepherd20 建立一張或多張變更單的單一離線結構計畫，逐項保留清冊來源及同快照計畫雜湊。</summary>
internal static class SchemaChangeOrderBatch
{
    /// <summary>限制每次合批的清冊數，讓 CLI 解析與重算共用相同的資源上限。</summary>
    internal const int MaximumSources = 32;
    /// <summary>合批入口與實機 SDK 共用的唯一核定測試組織 ID。</summary>
    internal static readonly Guid TestOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>
    /// 以同一 server snapshot 重算各來源清冊，再組成來源追溯完整的批次計畫。
    /// 此純函式不連線或寫入 D365，產物尚須經支援批次來源的 apply 路由驗證後才能操作。
    /// </summary>
    /// <param name="definitions">一至三十二份已載入並驗證的單張變更單清冊。排除缺件後只剩一張時沿用相同計畫與讀回格式。</param>
    /// <param name="snapshot">所有來源計畫共用的當輪 goodshepherd20 完整 metadata 快照。</param>
    /// <param name="createdUtc">呼叫端提供的 UTC 審核時間。</param>
    /// <param name="catalog">固定組織目錄；用來重新驗證每張來源 plan。</param>
    /// <returns>包含聯集操作及逐操作來源編號的一份帶 SHA-256 的計畫。</returns>
    internal static SchemaPlan Create(IReadOnlyList<SchemaDefinition> definitions, SchemaSnapshot snapshot,
        DateTimeOffset createdUtc, OrganizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(catalog);
        if (definitions.Count is < 1 or > MaximumSources || snapshot.Organization != "goodshepherd20" ||
            snapshot.OrganizationId != TestOrganizationId || createdUtc.Offset != TimeSpan.Zero ||
            snapshot.Solutions is not [var solution] || solution.Id == Guid.Empty || solution.PublisherId == Guid.Empty)
            throw Invalid();

        var orderedDefinitions = definitions.OrderBy(definition => definition?.ChangeOrderId, StringComparer.Ordinal).ToArray();
        if (orderedDefinitions.Any(definition => definition is null || definition.PhaseScope != SchemaAddOnlyScope.Option ||
                definition.Organization != "goodshepherd20" || definition.ChangeOrderId is null) ||
            orderedDefinitions.Select(definition => definition!.ChangeOrderId).Distinct(StringComparer.Ordinal).Count() != orderedDefinitions.Length)
            throw Invalid();

        foreach (var definition in orderedDefinitions)
        {
            SchemaAddOnlyScope.RequireDefinition(definition!);
            if (definition!.ChangeOrderId == G3LeaveChangeOrder.ChangeOrderId)
                _ = G3LeaveChangeOrder.RequireBatchDefinition(definition);
        }

        var first = orderedDefinitions[0]!;
        if (orderedDefinitions.Any(definition => definition!.OrganizationId != first.OrganizationId ||
                definition.Publisher != first.Publisher || definition.Prefix != first.Prefix || definition.Solution != first.Solution) ||
            snapshot.OrganizationId != first.OrganizationId)
            throw Invalid();

        var fingerprint = SchemaFiles.HashValue(snapshot);
        var sourcePlans = orderedDefinitions.Select(definition =>
        {
            var plan = SchemaPlanner.CreateChangeOrderSource(definition!, snapshot, createdUtc, catalog, fingerprint);
            // 零操作來源仍須留在來源清單與雜湊中，避免把已讀回或無變更的原單從本批追溯中省略。
            SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition!, requireOperations: false, batchSource: true);
            if (definition!.ChangeOrderId == G3LeaveChangeOrder.ChangeOrderId)
                G3LeaveChangeOrder.RequireBatchPlan(plan, definition, snapshot, catalog);
            if (plan.PendingKeys.Count != 0 || plan.Organization != "goodshepherd20" ||
                plan.OrganizationId != snapshot.OrganizationId || plan.Fingerprint != fingerprint ||
                plan.CreatedUtc != createdUtc || plan.Operations.Any(operation => operation.ChangeOrderId != definition!.ChangeOrderId))
                throw Invalid();
            return (Definition: definition!, Plan: plan);
        }).ToArray();

        var sourceOperations = new Dictionary<(string Kind, string Entity, string Name, int? Value), SchemaOperation>();
        foreach (var source in sourcePlans)
        {
            foreach (var operation in source.Plan.Operations)
            {
                var identity = (operation.Kind, operation.Entity, operation.Name, operation.OptionValue);
                if (!sourceOperations.TryGetValue(identity, out var existing))
                {
                    sourceOperations.Add(identity, operation);
                    continue;
                }

                if (operation.Kind != "IncludeEntity" || existing.Id == Guid.Empty || existing.Id != operation.Id)
                    throw Invalid();

                // 來源已依單號排序，執行責任仍歸第一張。同一請求的其餘來源須隨計畫、故障與讀回一併保存。
                sourceOperations[identity] = existing with
                {
                    AdditionalChangeOrderIds = Array.AsReadOnly(
                        (existing.AdditionalChangeOrderIds ?? []).Append(operation.ChangeOrderId!).ToArray())
                };
            }
        }

        var sources = sourcePlans.Select(source => new SchemaChangeOrderBatchSource(
            source.Definition.ChangeOrderId!, source.Definition.WorkPackage!, SchemaFiles.Hash(source.Definition), source.Plan.Sha256))
            .ToArray();
        var operations = sourceOperations.Values
            .OrderBy(operation => Order(operation.Kind))
            .ThenBy(operation => operation.Entity, StringComparer.Ordinal)
            .ThenBy(operation => operation.Name, StringComparer.Ordinal)
            .ThenBy(operation => operation.OptionValue)
            .ThenBy(operation => operation.ChangeOrderId, StringComparer.Ordinal)
            .ToArray();
        var batchSchemaHash = SchemaFiles.HashValue(sources.Select(source => new { source.ChangeOrderId, source.SchemaHash }).ToArray());
        var planResult = new SchemaPlan
        {
            Organization = "goodshepherd20",
            OrganizationId = snapshot.OrganizationId,
            PublisherId = sourcePlans[0].Plan.PublisherId,
            CreatedUtc = createdUtc,
            Fingerprint = fingerprint,
            SchemaHash = batchSchemaHash,
            Operations = Array.AsReadOnly(operations),
            ChangeOrderSources = Array.AsReadOnly(sources)
        };
        return planResult with { Sha256 = SchemaFiles.HashValue(planResult) };
    }

    /// <summary>以現況快照重建批次候選，確保來源集合、單張清冊、各操作歸屬及外層 plan SHA 都未漂移。</summary>
    /// <param name="plan">待驗證的合批計畫。</param>
    /// <param name="definitions">plan 所引用的單張來源清冊。</param>
    /// <param name="snapshot">apply 前讀取的同一組織完整 metadata 快照。</param>
    /// <param name="catalog">固定組織目錄。</param>
    internal static void ValidatePlan(SchemaPlan plan, IReadOnlyList<SchemaDefinition> definitions,
        SchemaSnapshot snapshot, OrganizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(definitions);
        if (plan.Operations is null || plan.PendingKeys is null || plan.ChangeOrderSources is null || plan.ChangeOrderSources.Count != definitions.Count ||
            plan.Sha256 != SchemaFiles.HashValue(plan with { Sha256 = "" }))
            throw Invalid();

        var expected = Create(definitions, snapshot, plan.CreatedUtc, catalog);
        // 兩份完整 canonical SHA 相符才接受，包含操作順序與共用來源陣列內容。JSON 往返後集合實例會不同。
        if (plan.Sha256 != expected.Sha256 || plan.SchemaHash != expected.SchemaHash ||
            plan.Organization != expected.Organization || plan.OrganizationId != expected.OrganizationId ||
            plan.PublisherId != expected.PublisherId || plan.Fingerprint != expected.Fingerprint ||
            !plan.PendingKeys.SequenceEqual(expected.PendingKeys) ||
            plan.ChangeOrderSources.Count != expected.ChangeOrderSources!.Count ||
            !plan.ChangeOrderSources.SequenceEqual(expected.ChangeOrderSources))
            throw Invalid();
    }

    /// <summary>
    /// 以一份已發布 metadata snapshot 一次重算所有來源清冊，產生逐操作、逐來源的讀回回執。
    /// 新元件的單項衝突只標記本項及相依元件。原有身分及契約漂移使整批證據無效。
    /// </summary>
    /// <param name="plan">含雜湊的合批前置計畫。</param>
    /// <param name="definitions">原計畫引用的來源清冊。</param>
    /// <param name="before">本次合批計畫建立時的原始完整快照，逐單重算後方可判定讀回結果。</param>
    /// <param name="publishedSnapshot">單次完整 RetrieveAsIfPublished=false 的唯讀快照。</param>
    /// <param name="verifiedUtc">呼叫端保存的讀回 UTC 時刻。</param>
    /// <param name="catalog">固定組織白名單。</param>
    /// <param name="applyStatus">本次 SDK 套用直接失敗或被相依阻斷的逐操作結果。離線重播留空。</param>
    /// <param name="relationships">同次已發布 SDK 雙端關聯證據。缺項代表未核對，已核對但無正式 ID 代表衝突。</param>
    /// <param name="verifiedChoices">當輪已發布 SDK 逐值比對通過的正式欄位 ID。離線快照沒有標籤，不能獨立驗收選項。</param>
    /// <returns>每個原 plan 操作均帶執行責任單及其他共用來源變更單編號的不可變讀回結果。</returns>
    internal static SchemaChangeOrderBatchReadback CreateReadback(SchemaPlan plan,
        IReadOnlyList<SchemaDefinition> definitions, SchemaSnapshot before, SchemaSnapshot publishedSnapshot,
        DateTimeOffset verifiedUtc, OrganizationCatalog catalog, Func<SchemaOperation, string?>? applyStatus = null,
        IReadOnlyDictionary<(string Entity, string Name), Guid?>? relationships = null,
        IReadOnlySet<Guid>? verifiedChoices = null)
    {
        ArgumentNullException.ThrowIfNull(publishedSnapshot);
        ValidatePlan(plan, definitions, before, catalog);
        if (publishedSnapshot.OrganizationId != plan.OrganizationId || publishedSnapshot.Organization != plan.Organization ||
            verifiedUtc.Offset != TimeSpan.Zero || verifiedUtc < plan.CreatedUtc)
            throw Invalid();

        RequireStableBaseline(definitions, before, publishedSnapshot);
        var definitionsById = definitions.ToDictionary(definition => definition.ChangeOrderId!, StringComparer.Ordinal);
        var publishedTables = publishedSnapshot.Entities.ToDictionary(table => table.LogicalName, StringComparer.Ordinal);
        var components = publishedSnapshot.Components.ToDictionary(component => (component.Type, component.ObjectId));
        var items = plan.Operations.Select(operation =>
        {
            var sourceId = operation.ChangeOrderId!;
            var definition = definitionsById[sourceId];
            var contract = definition.Entities.Single(entity => entity.LogicalName == operation.Entity);
            var table = publishedTables.GetValueOrDefault(operation.Entity);
            var status = applyStatus?.Invoke(operation) ??
                (table is null ? "Missing" : ReadStatus(operation, contract, table, publishedTables, components, relationships, verifiedChoices));
            var metadataId = status == "Published" && table is not null
                ? ReadMetadataId(operation, table) : Guid.Empty;
            if (status == "Published" && metadataId == Guid.Empty)
                status = "Conflict";
            var relationshipId = relationships?.GetValueOrDefault((operation.Entity, operation.Name));
            return new SchemaChangeOrderBatchReadbackItem(sourceId, operation.Kind, operation.Entity, operation.Name, status)
            {
                OptionValue = operation.OptionValue,
                OptionLabel = operation.OptionLabel,
                PublishedMetadataId = metadataId != Guid.Empty ? metadataId : null,
                RelationshipId = status == "Published" && operation.Kind is ("CreateLookup" or "IncludeAttribute") ? relationshipId : null,
                AdditionalChangeOrderIds = operation.AdditionalChangeOrderIds is { } ids ? Array.AsReadOnly(ids.ToArray()) : null
            };
        }).ToArray();
        var result = new SchemaChangeOrderBatchReadback
        {
            Organization = publishedSnapshot.Organization,
            OrganizationId = publishedSnapshot.OrganizationId,
            PlanSha256 = plan.Sha256,
            PublishedFingerprint = SchemaFiles.HashValue(publishedSnapshot),
            VerifiedUtc = verifiedUtc,
            Sources = Array.AsReadOnly(plan.ChangeOrderSources!.ToArray()),
            Items = Array.AsReadOnly(items)
        };
        return result with { Sha256 = SchemaFiles.HashValue(result) };
    }

    /// <summary>使用與逐項驗證相同的快照。方案納入保留所納入的元件 ID，供接手線直接比對正式欄鍵。</summary>
    private static Guid ReadMetadataId(SchemaOperation operation, SchemaEntityState table) => operation.Kind switch
    {
        "CreateEntity" or "IncludeEntity" => table.Id,
        "CreateAttribute" or "CreateLookup" or "IncludeAttribute" or "AddOptionValue" =>
            table.Fields.SingleOrDefault(field => field.LogicalName == operation.Name)?.Id ?? Guid.Empty,
        "CreateKey" or "IncludeKey" =>
            table.Keys.SingleOrDefault(key => key.LogicalName == operation.Name)?.Id ?? Guid.Empty,
        _ => throw Invalid()
    };

    /// <summary>
    /// 使用同一份已發布快照核對操作本身及必要依賴。一般欄衝突不影響同表其他欄，錯誤表外殼則不能證明其子元件。
    /// </summary>
    private static string ReadStatus(SchemaOperation operation, SchemaEntity contract, SchemaEntityState table,
        Dictionary<string, SchemaEntityState> tables,
        Dictionary<(int Type, Guid ObjectId), SchemaComponentState> components,
        IReadOnlyDictionary<(string Entity, string Name), Guid?>? relationships, IReadOnlySet<Guid>? verifiedChoices)
    {
        if (contract.IsNew && !SchemaPlanner.MatchesTable(contract, table))
            return "Conflict";
        var fields = table.Fields.ToDictionary(field => field.LogicalName, StringComparer.Ordinal);
        var includesChildren = components.GetValueOrDefault((1, table.Id)) is { RootBehavior: 0, RootId: null };
        string FieldStatus(SchemaField field)
        {
            if (!fields.TryGetValue(field.LogicalName, out var actual))
                return "Missing";
            if (!SchemaPlanner.Matches(field, actual, contract.IsNew && contract.Audit) ||
                field.Type == "choice" && !SchemaPlanner.MatchesLocalChoices(field, actual))
                return "Conflict";
            if (field.Type != "lookup") return "Published";
            if (!tables.ContainsKey(field.Target)) return "Missing";
            // 快照欄位包含 Target，並未保存反向關聯及級聯。缺少當輪雙端證據時不能驗收這個查閱欄。
            if (relationships is null || !relationships.TryGetValue((table.LogicalName, field.LogicalName), out var id))
                return "UnverifiedRelationship";
            return id is Guid relationshipId && relationshipId != Guid.Empty ? "Published" : "Conflict";
        }

        switch (operation.Kind)
        {
            case "AddOptionValue":
                if (!fields.TryGetValue(operation.Name, out var choice) ||
                    operation.OptionValue is not int value || !choice.Options.Contains(value))
                    return "Missing";
                return verifiedChoices?.Contains(choice.Id) == true ? "Published" : "UnverifiedLabel";
            case "CreateEntity":
                return fields.TryGetValue(contract.PrimaryName, out _)
                    ? FieldStatus(contract.Fields.Single(field => field.LogicalName == contract.PrimaryName)) : "Conflict";
            case "IncludeEntity":
                if (contract.IsNew && FieldStatus(contract.Fields.Single(field => field.LogicalName == contract.PrimaryName)) != "Published")
                    return "Conflict";
                return components.ContainsKey((1, table.Id)) ? "Published" : "Missing";
            case "CreateAttribute" or "CreateLookup" or "IncludeAttribute":
            {
                var status = FieldStatus(contract.Fields.Single(field => field.LogicalName == operation.Name));
                if (status == "Published" && operation.Kind == "IncludeAttribute" && !includesChildren &&
                    !components.ContainsKey((2, fields[operation.Name].Id)))
                    return "Missing";
                return status;
            }
            case "CreateKey" or "IncludeKey":
            {
                var expected = contract.Keys.Single(key => key.LogicalName == operation.Name);
                var key = table.Keys.SingleOrDefault(key => key.LogicalName == operation.Name);
                var fieldStatuses = expected.Attributes
                    .Select(name => contract.Fields.SingleOrDefault(field => field.LogicalName == name))
                    .Where(field => field is not null).Select(field => FieldStatus(field!)).ToArray();
                if (fieldStatuses.Contains("Conflict") || key is not null &&
                    (!SchemaPlanner.MatchesKey(expected, key) || key.Status is not ("Active" or "Pending" or "InProgress")))
                    return "Conflict";
                if (key is null || fieldStatuses.Contains("Missing"))
                    return "Missing";
                if (key.Status != "Active")
                    return "PendingIndex";
                if (fieldStatuses.Contains("UnverifiedRelationship"))
                    return "UnverifiedRelationship";
                return operation.Kind == "IncludeKey" && !includesChildren && !components.ContainsKey((14, key.Id))
                    ? "Missing" : "Published";
            }
            default:
                throw Invalid();
        }
    }

    /// <summary>
    /// 只比對來源清冊引用的實體、查閱目標及有效欄鍵。以正式 ID 阻擋同名替換，並保護先前已啟用的索引。
    /// 原本缺少的元件交給逐項結果處理，避免以合批前後差異消失推論所有既有元件仍健全。
    /// </summary>
    private static void RequireStableBaseline(IReadOnlyList<SchemaDefinition> definitions, SchemaSnapshot before,
        SchemaSnapshot published)
    {
        if (!before.Solutions.SequenceEqual(published.Solutions) ||
            before.Publishers.Single(publisher => publisher.Id == before.Solutions.Single().PublisherId) !=
            published.Publishers.SingleOrDefault(publisher => publisher.Id == before.Solutions.Single().PublisherId))
            throw Invalid();
        var publishedComponents = published.Components.Select(component => (component.Type, component.ObjectId)).ToHashSet();
        if (before.Components.Any(component => !publishedComponents.Contains((component.Type, component.ObjectId))))
            throw Invalid();

        var original = before.Entities.ToDictionary(table => table.LogicalName, StringComparer.Ordinal);
        var current = published.Entities.ToDictionary(table => table.LogicalName, StringComparer.Ordinal);
        foreach (var definition in definitions)
        foreach (var contract in definition.Entities)
        {
            var previous = original.GetValueOrDefault(contract.LogicalName);
            var table = current.GetValueOrDefault(contract.LogicalName);
            RequireIdentity(previous?.Id, table?.Id);
            if (previous is not null && contract.IsNew && !SchemaPlanner.MatchesTable(contract, table!))
                throw Invalid();
            foreach (var field in contract.Fields.Where(item => item.Phase <= definition.ActivePhase))
            {
                if (field.Type == "lookup")
                    RequireIdentity(original.GetValueOrDefault(field.Target)?.Id, current.GetValueOrDefault(field.Target)?.Id);
                var prior = previous?.Fields.SingleOrDefault(item => item.LogicalName == field.LogicalName);
                var actual = table?.Fields.SingleOrDefault(item => item.LogicalName == field.LogicalName);
                RequireIdentity(prior?.Id, actual?.Id);
                if (BatchChoiceExpansion.IsTarget(definition, contract.LogicalName, field.LogicalName))
                {
                    BatchChoiceExpansion.RequireBaseline(published, table, field, actual, prior);
                    continue;
                }
                if (prior is not null && (!SchemaPlanner.Matches(field, actual!, contract.IsNew && contract.Audit) ||
                    field.Type == "choice" && !SchemaPlanner.MatchesLocalChoices(field, actual!)))
                    throw Invalid();
            }
            foreach (var key in contract.Keys)
            {
                var prior = previous?.Keys.SingleOrDefault(item => item.LogicalName == key.LogicalName);
                var actual = table?.Keys.SingleOrDefault(item => item.LogicalName == key.LogicalName);
                RequireIdentity(prior?.Id, actual?.Id);
                if (prior is not null && (actual?.Status != "Active" || !SchemaPlanner.MatchesKey(key, actual)))
                    throw Invalid();
            }
        }

        static void RequireIdentity(Guid? prior, Guid? actual)
        {
            if (actual == Guid.Empty || prior.HasValue && prior != actual)
                throw Invalid();
        }
    }

    /// <summary>沿用部署依賴順序，所有結構新增先於方案納入。</summary>
    private static int Order(string kind) => kind switch
    {
        "CreateEntity" => 2,
        "CreateAttribute" => 3,
        "CreateLookup" => 4,
        "CreateKey" => 5,
        "AddOptionValue" => 6,
        "IncludeEntity" => 7,
        "IncludeAttribute" => 8,
        "IncludeKey" => 9,
        _ => throw Invalid()
    };

    private static InvalidDataException Invalid() => new("Change-order batch plan is outside the goodshepherd20 add-only scope.");
}
