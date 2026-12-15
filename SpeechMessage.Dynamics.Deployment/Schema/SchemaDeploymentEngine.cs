/*
 * 檔案整體說明
 *
 * 目的與定位：本檔在單命令SDK租約內執行結構plan、唯讀export與只新增apply，是純規劃器和實際SDK metadata message之間的協調者。
 * 合批稽核續辦僅採原始清冊、建立前證據、歷史 Published ID 與當次雙側查閱屬性，禁止連帶發布或套用剩餘操作。
 * 查閱欄建立後逐欄核對清冊的RequiredLevel、目標與稽核。使用者核定的例外適用 goodshepherd20 同一 2.0 變更單原始plan證明本輪新建、Published Audit=false 的欄位；唯一 UpdateAttributeRequest 只送正式欄位 ID／名稱與 IsAuditEnabled=true。
 * CX-017 限離線計畫，寫入口在 SDK 呼叫和檔案輸出前拒絕；純欄位 builder 仍可離線驗證明示稽核。
 * G2 完整批次於規劃與套用前沿用六欄唯讀盤點，空值或衝突停止，驗收仍讀已發布中繼資料與索引。
 * 輸入與依賴：借用Host授權的IOrganizationService、固定操作目錄及TimeProvider；CLI已先驗白名單／路徑，apply必須持同組織寫鎖。
 * 主要流程：重新讀完整server metadata→重驗schema/plan/fingerprint→核對涉及表的published/unpublished功能約束→before快照成功flush/close→依序新增。
 * 合批在規劃與首寫前核對工作及已發布端的既有欄與標籤，發布及獨立驗證時再按正式欄識別逐值讀回。
 * AddOptionValue只使用受審正式值與基礎語言label，補缺值後定向發布，不刪多餘選項或改既有label。
 * 一般plan只建立publisher/solution/entity/attribute/lookup/key與AddSolutionComponent；欄位依ActivePhase上限選取，主要名稱與key仍限制phase 1。
 * 新實體表單與公用檢視共用同一個UI plan／apply階段；表單只依核准manifest新增並以systemform正式ID綁定，不更新既有元件。
 * 日期依清冊分別保留時區行為與顯示格式，含祝福預約日 UserLocal/DateOnly，加密欄啟用field security，稽核包含欄位層級。
 * D365 9.1 忽略新欄位稽核時，只對本次 Create 回傳 ID 補 IsAuditEnabled=true；部分完成的接續另須原 plan／before 完整核對，其他屬性仍由嚴格 schema gate 驗證，不得變成一般 metadata 更新。
 * 新custom表樂觀並行依server預設，outbound必須重讀確認true；產品不反射寫入SDK的唯讀回應屬性，也不修改角色或舊欄位。
 * 發布與驗證：schema與UI-only修改共同決定PublishXml實體邊界；保留原schema投影守門，另於before前完整核對所有發布範圍內的既有表metadata。
 * 平台 UI 方案根的補建／原位修正只加入完整 metadata 基準核對，不把實體加入 PublishXml；寫後對照原基準。
 * 即使沒有views或forms仍於首寫前與發布前盤點systemform／savedquery，兩來源各對初始UI基準比較；新表只納入建立後立即捕捉的原生UI。
 * G4 平台套用另以當次 CreateEntity 的正式 ID 和完整雙來源型別碼保存新表收據，在工作與已發布投影各證明原生增量，
 * 同時保留完整原始中繼資料與 UI 校驗。Core 只接受正式回應識別及所屬根可追溯的新元件。
 * 共用變更單透過同一套新表／既有表完整發布護欄。補開資格以組織ID、原單號、原plan、完整before、SDK正式欄位 ID及Published shape共同判定，不設固定CR或欄位清單；合成續作只完成補開並回傳剩餘核定add-only plan，CLI保存後須fresh plan/apply Active key。單獨 verify 另逐欄核對已發布雙端關聯。
 * 合批中斷後可以原計畫及原快照重驗，只讀 Published 投影和雙端關聯，不重送操作或推斷失敗原因。
 * CR-A-012 只捕捉其固定差勤表的 wire metadata，專用 apply 範圍及寫鎖仍由 CLI 與 planner 在連線前／首寫前守門。
 * 所有發布範圍內的既有表保存命令區域純值基準，並在首寫前完整落檔、flush／關閉及SHA讀回驗證；Publish前重驗兩來源及基準；新表尚不存在，不送RetrieveEntity。
 * 同表欄位／雙端關聯／鍵／局部選項只允許寫前SDK請求的完整wire候選加正式回應ID，保留所有舊metadata及新欄成員比較，不將寫後來源改認為核准基準。
 * 本次新鍵只容許Pending／InProgress／Active；本計畫新lookup僅依22:05決策接受固定補值白名單，其他server額外預設保守拒絕，須另行明確核定，不能略過整表或任意新子樹。
 * G3 固定續作重驗原件、雙來源、方案 UI、同輪剩餘計畫與寫後比較所需參照，再於首寫前保全不可覆寫送出標記。
 * G4 生命週期核對原欄與 LCID 1028 標籤。平台七表的專用離線入口先驗已發布 G3 與生命週期，
 * 沿用新表完整發布護欄。只有 G3 啟用原已查證的預設白名單，平台未知預設保持拒絕。
 * G5 問卷首批另重驗 G3／G4。中斷續作比對原送出標記、兩個外殼的雙來源身分及原始寫前基準，
 * 只送仍未存在的操作；續作使用新的非覆寫標記，發布前後仍以初次基準核對全部三表及原生增量。
 * CR-A-015 lifecycle-persistence phase 僅允許固定 String(19) 版次候選；該 phase 的 CLI apply 在連線前拒絕，沒有新增套用授權。
 * 再讀已發布metadata及key狀態；仍有新增差異拋錯，pending key交CLI回不完整結果。最後核對與發布間仍須由外層維持獨占，SDK不提供原子比較發布。
 * 合批只限固定 goodshepherd20 身分；原清冊逐項提供 schema 與查閱稽核授權，使用同一 SDK 租約及寫後快照。
 * 僅對明確的 SDK 定義容量／型別拒絕跳過原操作與相依結構，完整發布基準仍需比對。其他故障保留來源與原始證據並往上拋。
 * 資源與失敗：SDK由外層lease擁有；本類不Dispose它。同步I/O前後尊重caller取消，不建立背景排程；部分失敗保留before證據與原Exception，不自動刪元件或還原VM。Apply 可借用單次失敗觀察器保存request類型及遮罩後fault detail，觀察器只在命令期間存活，保存失敗會與原fault聚合回報。
 * 隔離與限制：所有新ID只能取SDK正式回應，候選與created對照只存活本次apply；metadata備份不是組織資料庫備份，呼叫方法不等於環境獲准寫入。
 * 維護驗證：SchemaEngineTests以真引擎對合成metadata資料庫往返，驗before先落檔、具體SDK參數、原表ID、第二次零寫入、竄改／故障／未發布變更拒絕。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>單命令借用SDK的只新增引擎；不持有跨命令資料、client所有權或機密，所有檔案在操作內flush/close，原錯誤往共用終端傳遞。</summary>
internal sealed class SchemaDeploymentEngine
{
    private readonly OrganizationDefinition target;
    private readonly OrganizationCatalog catalog;
    private readonly IOrganizationService service;
    private readonly string directory;
    private readonly TimeProvider clock;
    private readonly Action<OrganizationRequest, Exception>? failedRequestObserver;
    /// <summary>
    /// 使用既有命令lease與固定輸出根，不自建client或服務容器；caller必須先取得同組織寫鎖與合法授權。
    /// 舊無 target 的測試入口明確固定 goodshepherdback，不能因catalog新增測試組織而隱含選擇。
    /// </summary>
    internal SchemaDeploymentEngine(IOrganizationService service, string directory, TimeProvider clock)
        : this(service, directory, clock,
            OrganizationCatalog.LoadDefault().GetTest("goodshepherdback"),
            OrganizationCatalog.LoadDefault()) { }
    /// <summary>正式及測試命令共同使用顯式核定目標與catalog；不以server回傳名稱自行改目標，SDK仍由外層租約唯一擁有。可選失敗觀察器只屬單次apply命令。</summary>
    /// <param name="service">由本次 CLI 命令租約借用的同步 SDK 服務。</param>
    /// <param name="directory">本次操作的唯一 artifacts 目錄。</param>
    /// <param name="clock">命令時鐘，僅供 plan 時間戳與回執時間。</param>
    /// <param name="target">已由固定組織 catalog 核准的組織描述。</param>
    /// <param name="catalog">本次操作使用的唯讀組織白名單。</param>
    /// <param name="failedRequestObserver">僅供 apply 使用的單次失敗 request／exception 回執 observer，不得保存到共享狀態。</param>
    internal SchemaDeploymentEngine(IOrganizationService service, string directory, TimeProvider clock, OrganizationDefinition target,
        OrganizationCatalog catalog, Action<OrganizationRequest, Exception>? failedRequestObserver = null)
    {
        this.catalog = catalog;
        this.target = catalog.Get(target.Name);

        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.directory = Path.GetFullPath(directory);
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.failedRequestObserver = failedRequestObserver;
    }

    /// <summary>完整讀取結構後交純規劃器；G2 完整批次另以同一次租約唯讀確認六個既有表的鍵欄資格。</summary>
    internal SchemaPlan Plan(SchemaDefinition definition, CancellationToken cancellationToken)
    {
        var snapshot = SchemaMetadata.Read(service, target, cancellationToken);
        if (definition.PhaseScope == G2ProductPhase.Option)
        {
            G2ProductPhase.RequireBaseline(snapshot);
            G2ProductPhase.RequirePreparedRows(service, cancellationToken);
        }
        return CreatePlan(definition, snapshot, cancellationToken);
    }

    /// <summary>借用本輪唯讀 SDK 租約，保存所有來源共用的工作 metadata 作為 live plan 原件。</summary>
    internal SchemaPlan PlanChangeOrderBatch(IReadOnlyList<SchemaDefinition> definitions, CancellationToken ct)
    {
        RequireBatchTarget();
        var before = SchemaMetadata.Read(service, target, ct);
        var plan = SchemaChangeOrderBatch.Create(definitions, before, clock.GetUtcNow(), catalog);
        RequireBatchChoiceBaseline(definitions, before, ct);
        _ = SchemaFiles.WriteNew(directory, "schema-change-order-batch-before.json", before);
        return plan;
    }

    /// <summary>
    /// 合批中斷後以原始清冊和操作雜湊重驗。僅核對目前已發布結構，不採用工作候選或補寫缺項。
    /// 保存本輪獨立快照，便於與原始 before 及套用故障交叉查核；租約由命令端持有。
    /// </summary>
    internal SchemaChangeOrderBatchReadback VerifyChangeOrderBatch(SchemaPlan plan,
        IReadOnlyList<SchemaDefinition> definitions, SchemaSnapshot before, CancellationToken ct)
    {
        RequireBatchTarget();
        ct.ThrowIfCancellationRequested();
        if (plan.CreatedUtc == DateTimeOffset.UnixEpoch)
            throw new InvalidDataException("Batch verification requires the original online plan.");
        SchemaChangeOrderBatch.ValidatePlan(plan, definitions, before, catalog);
        var after = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        _ = SchemaFiles.WriteNew(directory, "after-metadata.json", after);
        return SaveBatchReadback(plan, definitions, before, after, null, ct);
    }

    /// <summary>
    /// 規劃及套用的寫前檢查共用工作投影，兩側均須有相同值、欄位 ID 和完整中文標籤。
    /// 即使某欄已補齊而計畫為零項，仍須核對所有既有值。服務租約及取消權由命令持有。
    /// </summary>
    private void RequireBatchChoiceBaseline(IReadOnlyList<SchemaDefinition> definitions, SchemaSnapshot before, CancellationToken ct)
    {
        if (ReadBatchChoiceLabels(definitions, before, true, ct).Count != 0)
            _ = ReadBatchChoiceLabels(definitions, before, false, ct);
    }

    /// <summary>按已驗清冊尋找至多兩個目標欄，同一模式讀回所有 1028 標籤後只傳回本輪合格的欄位正式識別。</summary>
    private HashSet<Guid> ReadBatchChoiceLabels(IReadOnlyList<SchemaDefinition> definitions, SchemaSnapshot snapshot,
        bool asIfPublished, CancellationToken ct)
    {
        var verified = new HashSet<Guid>();
        foreach (var source in definitions)
        foreach (var entity in source.Entities)
        foreach (var field in entity.Fields)
        {
            if (!BatchChoiceExpansion.IsTarget(source, entity.LogicalName, field.LogicalName)) continue;
            var table = snapshot.Entities.Single(item => item.LogicalName == entity.LogicalName);
            var actual = table.Fields.Single(item => item.LogicalName == field.LogicalName);
            BatchChoiceExpansion.RequireBaseline(snapshot, table, field, actual);
            var response = Execute<RetrieveAttributeResponse>(new RetrieveAttributeRequest
            {
                EntityLogicalName = entity.LogicalName, LogicalName = field.LogicalName, RetrieveAsIfPublished = asIfPublished
            }, ct);
            BatchChoiceExpansion.RequireLabels(field, actual, response.AttributeMetadata);
            if (!verified.Add(actual.Id)) throw new InvalidDataException("Ambiguous batch choice attribute identity.");
        }
        return verified;
    }

    /// <summary>套用與唯讀重驗共用已發布關聯和原來源檢查。只記錄當次確實觀察的失敗，回執不覆蓋前輪證據。</summary>
    private SchemaChangeOrderBatchReadback SaveBatchReadback(SchemaPlan plan, IReadOnlyList<SchemaDefinition> definitions,
        SchemaSnapshot before, SchemaSnapshot after, Func<SchemaOperation, string?>? applyStatus, CancellationToken cancellationToken)
    {
        var publishedTables = after.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var lookups = definitions.SelectMany(source => source.Entities.SelectMany(entity => entity.Fields
            .Where(field => field.Type == "lookup" && field.Phase <= source.ActivePhase &&
                publishedTables.TryGetValue(entity.LogicalName, out var actual) &&
                actual.Fields.Any(column => column.LogicalName == field.LogicalName) &&
                publishedTables.ContainsKey(field.Target))
            .Select(field => (entity.LogicalName, Field: field))))
            .DistinctBy(lookup => (lookup.LogicalName, lookup.Field.LogicalName)).ToArray();
        var relationships = SchemaMetadata.ReadPublishedChangeOrderRelationships(service, after, lookups, cancellationToken);
        var readback = SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, after,
            clock.GetUtcNow(), catalog, applyStatus, relationships, ReadBatchChoiceLabels(definitions, after, false, cancellationToken));
        _ = SchemaFiles.WriteNew(directory, "schema-change-order-batch-readback.json", readback);
        _ = SchemaFiles.WriteChangeOrderBatchReadbackMarkdown(directory, readback);
        return readback;
    }

    /// <summary>在同一測試組織租約重驗合批、定向發布與讀回，逐項保存原單、失敗與未完成結果。</summary>
    internal SchemaChangeOrderBatchReadback ApplyChangeOrderBatch(SchemaPlan plan,
        IReadOnlyList<SchemaDefinition> definitions, CancellationToken ct, Action<Exception>? report = null)
    {
        RequireBatchTarget();
        if (plan.CreatedUtc == DateTimeOffset.UnixEpoch || definitions.Count is < 1 or > SchemaChangeOrderBatch.MaximumSources)
            throw new InvalidDataException("A live change-order batch requires its original server plan.");
        var batch = new ChangeOrderBatchExecution(definitions, new SchemaBatchFailures(directory, clock, report ?? (_ => { })));
        _ = ApplyCore(plan, definitions[0], null, ct, batch: batch);
        return batch.Readback ?? throw new InvalidDataException("Change-order batch produced no published readback.");
    }

    /// <summary>
    /// 中斷後僅以原合批 CreateAttribute/CreateLookup、相鄰 before 與操作後歷史 Published 識別交集補開稽核。
    /// 呼叫端持有兩層寫鎖及 SDK 租約。先核對全部來源與現場，再由既有單欄路由落檔、
    /// 設定稽核及重讀工作／發布兩側。任何中斷保留逐欄回執，已成功者續跑跳過。
    /// </summary>
    internal int CompleteBatchCreatedAudits(SchemaPlan plan, IReadOnlyList<SchemaDefinition> definitions,
        SchemaSnapshot before, SchemaSnapshot historical, CancellationToken ct)
    {
        RequireBatchTarget();
        ct.ThrowIfCancellationRequested();
        if (plan.CreatedUtc == DateTimeOffset.UnixEpoch || historical.Organization != target.Name ||
            historical.OrganizationId != SchemaChangeOrderBatch.TestOrganizationId)
            throw new InvalidDataException("Invalid batch audit evidence.");
        SchemaChangeOrderBatch.ValidatePlan(plan, definitions, before, catalog);
        var detail = Execute<RetrieveCurrentOrganizationResponse>(new RetrieveCurrentOrganizationRequest
        {
            AccessType = Microsoft.Xrm.Sdk.Organization.EndpointAccessType.Default
        }, ct).Detail;
        if (detail?.OrganizationId != historical.OrganizationId || detail.UniqueName != target.Name)
            throw new InvalidDataException("Batch audit organization mismatch.");

        var eligible = new List<(SchemaDefinition Source, string Entity, SchemaField Field, Guid Id)>();
        foreach (var operation in plan.Operations.Where(item => item.Kind is "CreateEntity" or "CreateAttribute" or "CreateLookup"))
        {
            var entityName = operation.Entity;
            var source = definitions.Single(item => item.ChangeOrderId == operation.ChangeOrderId);
            var contract = source.Entities.Single(item => item.LogicalName == entityName);
            var name = operation.Name;
            var fieldName = operation.Kind == "CreateEntity" ? contract.PrimaryName : name;
            var prior = historical.Entities.SingleOrDefault(item => item.LogicalName == entityName)?
                .Fields.SingleOrDefault(item => item.LogicalName == fieldName);
            if (prior is null) continue;
            var field = contract.Fields.Single(item => item.LogicalName == fieldName);
            var id = RequireId(prior.Id);
            var expectedOperation = operation.Kind == "CreateEntity" ? "CreateEntity" :
                field.Type == "lookup" ? "CreateLookup" : "CreateAttribute";
            if (operation.Kind != expectedOperation || operation.Name != fieldName ||
                !WasCreatedByChangeOrder(plan, source, before, entityName, fieldName, id, operation.Kind) ||
                !SchemaPlanner.Matches(field, prior with { Audit = true }, requireAudit: true) ||
                field.Type == "choice" && !SchemaPlanner.MatchesLocalChoices(field, prior))
                throw CreatedLookupAuditInvalid(entityName, fieldName);
            if (prior.Audit == false) eligible.Add((source, entityName, field, id));
        }

        if (eligible.Count == 0) return 0;
        var current = SchemaMetadata.Read(service, target, ct);
        var publishedNow = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        if (current.OrganizationId != historical.OrganizationId || publishedNow.OrganizationId != historical.OrganizationId)
            throw new InvalidDataException("Batch audit organization mismatch.");

        foreach (var entityName in eligible.Select(item => item.Entity).Distinct(StringComparer.Ordinal))
        {
            var historicalEntity = historical.Entities.Single(item => item.LogicalName == entityName);
            var currentEntity = current.Entities.SingleOrDefault(item => item.LogicalName == entityName);
            var publishedEntity = publishedNow.Entities.SingleOrDefault(item => item.LogicalName == entityName);
            if (currentEntity is null || publishedEntity is null)
                throw new InvalidDataException("Batch audit entity is missing from current metadata.");
            foreach (var item in eligible.Where(item => item.Entity == entityName))
            {
                var currentField = currentEntity.Fields.SingleOrDefault(field => field.LogicalName == item.Field.LogicalName);
                var publishedField = publishedEntity.Fields.SingleOrDefault(field => field.LogicalName == item.Field.LogicalName);
                if (currentField is null || publishedField is null || currentField.Id != item.Id || publishedField.Id != item.Id ||
                    currentField.Audit is null || publishedField.Audit != currentField.Audit ||
                    !SchemaPlanner.Matches(item.Field, currentField with { Audit = true }, requireAudit: true) ||
                    item.Field.Type == "choice" && !SchemaPlanner.MatchesLocalChoices(item.Field, currentField))
                    throw CreatedLookupAuditInvalid(entityName, item.Field.LogicalName);
            }

            // 同表可能已有後續核准新增，歷史只錨定原表與原欄，當次工作與已發布則須全表一致。
            if (currentEntity.Id != historicalEntity.Id || SchemaFiles.HashValue(currentEntity) != SchemaFiles.HashValue(publishedEntity))
                throw new InvalidDataException("Unapproved metadata changes prevent audit-only completion.");
        }

        var pending = eligible.Where(item => publishedNow.Entities.Single(entity => entity.LogicalName == item.Entity)
            .Fields.Single(field => field.LogicalName == item.Field.LogicalName).Audit == false).ToArray();
        if (pending.Length == 0) return 0;
        _ = SchemaFiles.WriteNew(directory, "audit-completion-plan.json", new
        {
            plan.OrganizationId, plan.Sha256, plan.Fingerprint, HistoricalHash = SchemaFiles.HashValue(historical),
            Fields = pending.Select(item => new
            {
                item.Source.ChangeOrderId, item.Entity, Field = item.Field.LogicalName, item.Id, EnableAudit = true
            }).ToArray()
        });
        foreach (var item in pending)
        {
            RequirePublishedCreatedFieldAuditFalse(item.Source, plan, before, item.Entity, item.Field, item.Id, ct);
            EnableCreatedAttributeAudit(item.Entity, item.Field.LogicalName, item.Field.Type, item.Id,
                item.Source.Solution, ct);
            if (ReadAuditAttribute(item.Entity, item.Field.LogicalName, item.Id, item.Field, true, ct).IsAuditEnabled.Value != true)
                throw CreatedLookupAuditInvalid(item.Entity, item.Field.LogicalName);
        }

        var xml = new XElement("importexportxml", new XElement("entities", pending.Select(item => item.Entity)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name => new XElement("entity", name))));
        _ = Execute<PublishXmlResponse>(new PublishXmlRequest { ParameterXml = xml.ToString(SaveOptions.DisableFormatting) }, ct);
        var after = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        _ = SchemaFiles.WriteNew(directory, "after-audit-completion.json", after);
        foreach (var entityName in pending.Select(item => item.Entity).Distinct(StringComparer.Ordinal))
        {
            var beforePublish = publishedNow.Entities.Single(entity => entity.LogicalName == entityName);
            var expectedAfter = beforePublish with
            {
                Fields = Array.AsReadOnly(beforePublish.Fields.Select(field => pending.Any(item => item.Entity == entityName &&
                    item.Field.LogicalName == field.LogicalName) ? field with { Audit = true } : field).ToArray())
            };
            var actualAfter = after.Entities.SingleOrDefault(entity => entity.LogicalName == entityName);
            if (actualAfter is null || SchemaFiles.HashValue(expectedAfter) != SchemaFiles.HashValue(actualAfter))
                throw new InvalidDataException("Published metadata differs beyond the approved audit flags.");
        }
        foreach (var item in pending)
        {
            var afterField = after.Entities.Single(entity => entity.LogicalName == item.Entity).Fields
                .Single(field => field.LogicalName == item.Field.LogicalName);
            if (afterField.Audit != true || !SchemaPlanner.Matches(item.Field, afterField, requireAudit: true) ||
                item.Field.Type == "choice" && !SchemaPlanner.MatchesLocalChoices(item.Field, afterField))
                throw CreatedLookupAuditInvalid(item.Entity, item.Field.LogicalName);
        }
        return pending.Length;
    }

    /// <summary>即使由內部服務直接構造引擎，也必須在任何 SDK 呼叫前驗目標是專用測試組織。</summary>
    private void RequireBatchTarget()
    {
        if (target.Kind != "test" || target.Name != "goodshepherd20")
            throw new InvalidDataException("Change-order batches require the goodshepherd20 test organization.");
    }

    /// <summary>一次套用共用的來源清冊、SDK 失敗證據及 Published 回執，生命週期止於當次 ApplyCore。</summary>
    private sealed class ChangeOrderBatchExecution(IReadOnlyList<SchemaDefinition> definitions, SchemaBatchFailures failures)
    {
        /// <summary>用於獨立重驗 plan 與發布護欄的完整來源集合。</summary>
        internal IReadOnlyList<SchemaDefinition> Definitions { get; } = definitions;
        /// <summary>依原計畫唯一來源選擇操作約束，禁止以合成變更單取代原始授權。</summary>
        internal Dictionary<string, SchemaDefinition> Sources { get; } =
            definitions.ToDictionary(definition => definition.ChangeOrderId!, StringComparer.Ordinal);
        /// <summary>命令區域的逐項失敗及相依紀錄。</summary>
        internal SchemaBatchFailures Failures { get; } = failures;
        /// <summary>完成後保存的 Published 回執，供 CLI 決定成功或部分完成。</summary>
        internal SchemaChangeOrderBatchReadback? Readback { get; set; }
    }

    /// <summary>驗收只能比對已發布結構；未發布候選即使完整也不能供實際應用使用，故必須與plan的盤點模式分開。只讀且沿用本命令SDK租約。</summary>
    /// <param name="definition">正式唯一結構清單。</param><param name="cancellationToken">命令owner取消，已入場同步SDK必須返回後才能釋放。</param>
    /// <returns>已發布metadata的完整差異及未Active索引鍵；呼叫端依兩者判定結果，不隱式發布或寫入。</returns>
    internal SchemaPlan Verify(SchemaDefinition definition, CancellationToken cancellationToken)
    {
        var snapshot = SchemaMetadata.Read(service, target, cancellationToken, retrieveAsIfPublished: false);
        var plan = CreatePlan(definition, snapshot, cancellationToken, publishedOnly: true, standaloneVerify: true);
        if (definition.PhaseScope == SchemaAddOnlyScope.Option && plan.Operations.Count == 0)
            SchemaMetadata.RequirePublishedChangeOrderRelationships(service, definition, snapshot, cancellationToken);
        return plan;
    }

    /// <summary>在同一命令內重驗核定選項標籤，再把 metadata 與完整 UI 指紋綁入計畫；沒有 views／forms 時完全省略 UI 欄位。</summary>
    private SchemaPlan CreatePlan(SchemaDefinition definition, SchemaSnapshot snapshot, CancellationToken ct,
        bool publishedOnly = false, bool includeG4ViewRoots = false, bool standaloneVerify = false)
    {
        ValidateMergePolicy(definition, target.Name);
        var plan = SchemaPlanner.Create(definition, snapshot, clock.GetUtcNow(), catalog);
        if (definition.PhaseScope == G1SecondBatch.Option) G1SecondBatch.RequireApproved(plan);
        if (definition.PhaseScope == G1SecondBatch.TrialStageOption) G1SecondBatch.RequireTrialStageAdditions(plan);
        if (definition.PhaseScope == G4ProductPhase.LifecycleScope) RequireLifecycleLabels(snapshot, publishedOnly, ct);
        if (definition.Views.Count == 0 && definition.Forms.Count == 0) return plan;
        plan = plan with { Ui = UiViewDeployment.Plan(service, definition, snapshot, ct, publishedOnly, includeG4ViewRoots, standaloneVerify: standaloneVerify), Sha256 = "" };
        return plan with { Sha256 = SchemaFiles.HashValue(plan) };
    }

    /// <summary>以相同發布模式讀回精確正式欄，與完整快照比對選項值及 LCID 1028 標籤。</summary>
    private void RequireLifecycleLabels(SchemaSnapshot snapshot, bool publishedOnly, CancellationToken ct)
    {
        var response = Execute<RetrieveAttributeResponse>(new RetrieveAttributeRequest
        {
            EntityLogicalName = "account", LogicalName = "new_lifecyclestatus", RetrieveAsIfPublished = !publishedOnly
        }, ct);
        G4ProductPhase.RequireLifecycleLabels(snapshot, response.AttributeMetadata);
    }

    /// <summary>
    /// 僅承認場地原單的寫前快照與計畫。重算全部操作後仍要符合保全原件的內部雜湊，
    /// 防止改填相同變更單代號或借用新快照取得既有欄位的修改能力。
    /// </summary>
    internal static void RequireVenueCreation(SchemaDefinition definition, SchemaPlan original, SchemaSnapshot before,
        OrganizationCatalog catalog)
    {
        if (definition.ChangeOrderId != "CR-A-011" || definition.Organization != "goodshepherd20" ||
            original.Sha256 != "6F4611F8D664D88C0B318C28200C4ADC4F9D6DF1B0CC2AB3A47555BF659942FF" ||
            original.Fingerprint != "7781EEC0EA390CF3A1E64B6F093088C439DC25A3D357900843463A5617531FA4" ||
            before.Entities.Any(entity => entity.LogicalName == "new_venueintent") ||
            !original.Operations.Contains(new SchemaOperation("CreateLookup", "new_venueintent", "new_tenantid", Guid.Empty)))
            throw new InvalidDataException("Venue lookup creation evidence is not the approved original.");
        // 原檔早於逐項來源編號。先確認原內部雜湊及當時的無來源格式，再將身分補到
        // 記憶體中的驗證投影，由現行嚴格規則重算。保存的原件與通用套用入口均不變。
        if (original.Sha256 != SchemaFiles.HashValue(original with { Sha256 = "" }) ||
            original.Operations.Any(operation => operation.ChangeOrderId is not null))
            throw new InvalidDataException("Venue lookup creation evidence has been modified.");
        var validation = original with
        {
            Operations = Array.AsReadOnly(original.Operations.Select(operation =>
                operation with { ChangeOrderId = definition.ChangeOrderId }).ToArray()),
            Sha256 = ""
        };
        validation = validation with { Sha256 = SchemaFiles.HashValue(validation) };
        SchemaAddOnlyScope.RequireOnlyAdditions(validation, definition);
        SchemaPlanner.ValidatePlan(validation, definition, before, catalog);
    }

    /// <summary>
    /// 以原案兩份已發布快照共同確認的正式表與欄位識別限制補正。僅補開教會查閱稽核，
    /// 工作與發布來源須相符。原計畫只供證明，餘下場地查閱及鍵須另產新計畫。
    /// </summary>
    internal void CompleteVenueLookupAudit(SchemaDefinition definition, SchemaPlan original, SchemaSnapshot before,
        CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != "goodshepherd20")
            throw new InvalidDataException("Invalid venue audit target.");
        RequireVenueCreation(definition, original, before, catalog);
        const string table = "new_venueintent";
        const string name = "new_tenantid";
        var current = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        var corrected = ProjectVenueAudit(definition, original, current, catalog);
        var id = corrected.Fields.Single(field => field.LogicalName == name).Id;
        var baseline = UiMetadataPublicationGuard.Check(service, [table], ct);
        UiMetadataBaselineFile.Persist(directory, baseline, original, ct);
        _ = SchemaFiles.WriteNew(directory, "before-audit-completion.json", current);
        _ = SchemaFiles.WriteNew(directory, "audit-completion-plan.json", new
        {
            original.Sha256, current.OrganizationId, Entity = table, Field = name, MetadataId = id, EnableAudit = true
        });
        EnableCreatedLookupAudit(table, name, id, definition.Solution, ct);
        var after = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        _ = SchemaFiles.WriteNew(directory, "after-audit-completion.json", after);
        if (after.OrganizationId != current.OrganizationId ||
            SchemaFiles.HashValue(after.Entities.Single(item => item.LogicalName == table)) != SchemaFiles.HashValue(corrected))
            throw new InvalidDataException("Published venue lookup audit completion differs from the expected delta.");
        _ = UiMetadataPublicationGuard.Check(service, [table], ct);
    }

    /// <summary>重播原案已發布結構，固定表欄識別並以只改稽核的獨立投影驗證所有剩餘新增操作。</summary>
    internal static SchemaEntityState ProjectVenueAudit(SchemaDefinition definition, SchemaPlan original,
        SchemaSnapshot current, OrganizationCatalog catalog)
    {
        const string table = "new_venueintent";
        const string name = "new_tenantid";
        var id = new Guid("8dfe1cc3-7652-413f-963b-92b784bda18f");
        var expected = definition.Entities.Single().Fields.Single(field => field.LogicalName == name);
        var entity = current.Entities.Single(item => item.LogicalName == table);
        var column = entity.Fields.Single(item => item.LogicalName == name);
        if (current.OrganizationId != original.OrganizationId ||
            entity.Id != new Guid("7d6eabe8-eef5-f111-8cd5-00155d007916") || column.Id != id ||
            column.Audit != false || !SchemaPlanner.Matches(expected, column with { Audit = true }, true))
            throw new InvalidDataException("Published venue lookup does not match the original creation.");
        var corrected = entity with
        {
            Fields = entity.Fields.Select(item => item.Id == id ? item with { Audit = true } : item).ToArray()
        };
        var projection = current with
        {
            Entities = current.Entities.Select(item => item.Id == entity.Id ? corrected : item).ToArray()
        };
        var remaining = SchemaPlanner.Create(definition, projection, DateTimeOffset.UnixEpoch, catalog);
        SchemaAddOnlyScope.RequireOnlyAdditions(remaining, definition);
        if (!remaining.Operations.SequenceEqual(new SchemaOperation[]
        {
            new("CreateLookup", table, "new_bookingid", Guid.Empty),
            new("CreateKey", table, "new_ak_venueintent", Guid.Empty),
            new("IncludeAttribute", table, "new_bookingid", Guid.Empty),
            new("IncludeKey", table, "new_ak_venueintent", Guid.Empty)
        }.Select(operation => operation with { ChangeOrderId = definition.ChangeOrderId })))
            throw new InvalidDataException("Unexpected remaining venue components.");
        return corrected;
    }

    /// <summary>以原始plan、完整before與伺服器Published欄位ID證明欄位由同一goodshepherd20變更單新建後，才補開唯一核准的IsAuditEnabled旗標。欄位型別、RequiredLevel、目標與安全屬性均逐值驗證，剩餘核定新增項目回傳供操作者重新plan/apply，不能以補稽核取代變更單範圍檢查。</summary>
    internal SchemaPlan CompleteCreatedAudits(SchemaPlan original, SchemaSnapshot before, SchemaDefinition definition, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        G1BindingInvitePhase.RejectAuditRepair(definition);
        if (definition.PhaseScope == G3ProductPhase.Option)
            throw new InvalidDataException("This phase requires its scoped created-lookup audit completion route.");
        RejectReadOnlyCandidateWrite(definition);
        SchemaPlanner.ValidatePlan(original, definition, before, catalog);
        var changeOrderScope = definition.PhaseScope == SchemaAddOnlyScope.Option && definition.ChangeOrderId is not null;
        if (changeOrderScope)
            SchemaAddOnlyScope.RequireOnlyAdditions(original, definition, requireOperations: false, allowPendingKeys: true);
        var current = SchemaMetadata.Read(service, target, cancellationToken);
        if (current.OrganizationId != before.OrganizationId) throw new InvalidDataException("Creation evidence belongs to another server organization.");
        var targets = new List<(string Entity, string Field, Guid Id)>();
        var correctedEntities = current.Entities.Select(entity =>
        {
            var expected = definition.Entities.SingleOrDefault(item => item.LogicalName == entity.LogicalName);
            if (expected is null || !changeOrderScope && (!expected.IsNew || !expected.Audit)) return entity;
            var previous = before.Entities.SingleOrDefault(item => item.LogicalName == entity.LogicalName);
            var fields = entity.Fields.Select(field =>
            {
                var expectedField = expected.Fields.SingleOrDefault(item => item.LogicalName == field.LogicalName &&
                    item.Phase <= definition.ActivePhase && (changeOrderScope || item.Type == "lookup"));
                if (expectedField is null) return field;
                var createKind = expected.IsNew && expectedField.LogicalName == expected.PrimaryName &&
                    original.Operations.Any(operation => operation.Kind == "CreateEntity" && operation.Entity == entity.LogicalName)
                    ? "CreateEntity"
                    : expectedField.Type == "lookup" ? "CreateLookup" : "CreateAttribute";
                var createdByOriginal = changeOrderScope
                    ? WasCreatedByChangeOrder(original, definition, before, entity.LogicalName, field.LogicalName, field.Id, createKind)
                    : original.Operations.Any(operation => operation.Kind == "CreateLookup" && operation.Entity == entity.LogicalName &&
                        operation.Name == field.LogicalName);
                if (!createdByOriginal) return field;
                if (previous?.Fields.Any(item => item.LogicalName == field.LogicalName) == true ||
                    !original.Operations.Any(operation => operation.Kind == createKind && operation.Entity == entity.LogicalName &&
                        operation.Name == field.LogicalName && (!changeOrderScope || operation.ChangeOrderId == definition.ChangeOrderId)))
                    throw new InvalidDataException("Audit completion cannot modify a field that predates the approved creation plan.");
                if (changeOrderScope)
                {
                    var metadataId = RequireId(field.Id);
                    var published = ReadAuditAttribute(entity.LogicalName, field.LogicalName, metadataId, expectedField,
                        working: false, cancellationToken);
                    var working = ReadAuditAttribute(entity.LogicalName, field.LogicalName, metadataId, expectedField,
                        working: true, cancellationToken);
                    if (!SchemaPlanner.Matches(expectedField, field with { Audit = true }, requireAudit: true) ||
                        expectedField.Type == "choice" && !SchemaPlanner.MatchesLocalChoices(expectedField, field))
                        throw CreatedLookupAuditInvalid(entity.LogicalName, field.LogicalName);
                    if (published.IsAuditEnabled?.Value == false && working.IsAuditEnabled?.Value == false)
                    {
                        targets.Add((entity.LogicalName, field.LogicalName, metadataId));
                        return field with { Audit = true };
                    }
                    if (published.IsAuditEnabled?.Value != true || working.IsAuditEnabled?.Value != true || field.Audit != true)
                        throw CreatedLookupAuditInvalid(entity.LogicalName, field.LogicalName);
                    return field;
                }
                if (field.Audit != false) return field;
                targets.Add((entity.LogicalName, field.LogicalName, RequireId(field.Id)));
                return field with { Audit = true };
            }).ToArray();
            return entity with { Fields = Array.AsReadOnly(fields) };
        }).ToArray();
        // 先證明唯一差異就是這些新查閱稽核；其他型別、安全、長度、元件缺漏或key失敗仍由同一planner完整拒絕。
        var candidate = SchemaPlanner.Create(definition, current with { Entities = Array.AsReadOnly(correctedEntities) }, clock.GetUtcNow(), catalog);
        if (changeOrderScope)
            SchemaAddOnlyScope.RequireOnlyAdditions(candidate, definition, requireOperations: false, allowPendingKeys: true);
        var targetLimit = changeOrderScope ? definition.Entities.Sum(entity => entity.Fields.Count) : 8;
        if (targets.Count > targetLimit) throw new InvalidDataException("Creation completion exceeds its bounded scope.");
        if (targets.Count == 0) return candidate;
        var published = SchemaMetadata.Read(service, target, cancellationToken, retrieveAsIfPublished: false);
        foreach (var entity in current.Entities.Where(entity => targets.Any(target => target.Entity == entity.LogicalName)))
        {
            var publishedEntity = published.Entities.SingleOrDefault(item => item.Id == entity.Id);
            var expectedEntity = changeOrderScope
                ? entity with
                {
                    Fields = Array.AsReadOnly(entity.Fields.Select(field => targets.Any(item => item.Entity == entity.LogicalName &&
                        item.Field == field.LogicalName) ? field with { Audit = false } : field).ToArray())
                }
                : entity;
            if (SchemaFiles.HashValue(publishedEntity) != SchemaFiles.HashValue(expectedEntity))
                throw new InvalidDataException("Unpublished changes prevent narrowly scoped audit completion.");
        }
        _ = SchemaFiles.WriteNew(directory, "before-audit-completion.json", current);
        _ = SchemaFiles.WriteNew(directory, "audit-completion-plan.json", new
        {
            OriginalPlanHash = original.Sha256, BaselineFingerprint = original.Fingerprint,
            CurrentFingerprint = SchemaFiles.HashValue(current), OrganizationId = current.OrganizationId,
            Fields = targets.Select(target => new { target.Entity, target.Field, target.Id, EnableAudit = true }).ToArray()
        });
        foreach (var target in targets)
        {
            var expectedEntity = definition.Entities.Single(item => item.LogicalName == target.Entity);
            var expected = expectedEntity.Fields.Single(item => item.LogicalName == target.Field);
            if (changeOrderScope)
                RequirePublishedCreatedFieldAuditFalse(definition, original, before, target.Entity, expected, target.Id,
                    cancellationToken);
            EnableCreatedAttributeAudit(target.Entity, target.Field, expected.Type, target.Id, definition.Solution, cancellationToken);
            if (changeOrderScope)
                RequireCreatedFieldAuditTrue(target.Entity, target.Field, target.Id, expected, cancellationToken);
        }
        var xml = new XElement("importexportxml", new XElement("entities", targets.Select(target => target.Entity).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name => new XElement("entity", name))));
        _ = Execute<PublishXmlResponse>(new PublishXmlRequest { ParameterXml = xml.ToString(SaveOptions.DisableFormatting) }, cancellationToken);
        var after = SchemaMetadata.Read(service, target, cancellationToken, retrieveAsIfPublished: false);
        _ = SchemaFiles.WriteNew(directory, "after-audit-completion.json", after);
        foreach (var item in targets)
        {
            var expected = definition.Entities.Single(entity => entity.LogicalName == item.Entity).Fields
                .Single(field => field.LogicalName == item.Field);
            var actual = after.Entities.Single(entity => entity.LogicalName == item.Entity).Fields
                .Single(field => field.LogicalName == item.Field);
            if (actual.Id != item.Id || actual.Audit != true ||
                !SchemaPlanner.Matches(expected, actual, requireAudit: true) ||
                expected.Type == "choice" && !SchemaPlanner.MatchesLocalChoices(expected, actual))
                throw CreatedLookupAuditInvalid(item.Entity, item.Field);
        }
        var result = SchemaPlanner.Create(definition, after, clock.GetUtcNow(), catalog);
        if (changeOrderScope)
        {
            SchemaAddOnlyScope.RequireOnlyAdditions(result, definition, requireOperations: false, allowPendingKeys: true);
        }
        else if (result.Operations.Count != 0)
        {
            throw new InvalidDataException("Created lookup audit completion left metadata differences.");
        }
        return result;
    }

    /// <summary>只輸出完整metadata候選，以CreateNew防覆寫，不把此結構snapshot冒稱組織資料庫備份。</summary>
    internal string Export(CancellationToken cancellationToken) =>
        SchemaFiles.WriteNew(directory, "metadata.json", SchemaMetadata.Read(service, target, cancellationToken));

    /// <summary>
    /// 先重驗全部plan、原schema投影及全部發布範圍既有表的完整metadata，before成功flush才新增。
    /// 所有發布範圍既有表發布前另與命令區域純值基準重驗；同表核定欄位／雙端關聯／鍵／局部選項以寫前wire候選
    /// 及SDK正式回應ID表達精確增量，其餘差異一律拒絕，不放寬原投影守門。中途故障／取消保留before及原例外，
    /// SDK與寫鎖仍由caller唯一擁有，局部基準不存SDK物件、不跨命令保留或交背景工作。
    /// G3 額外保留新表建立後的完整基線，只允許核定的本輪新欄、查閱、鍵與新檢視，未知差異停止發布。
    /// 直接呼叫一般入口仍拒絕 G4-0；兩個專用入口各自核對定義與發布前置。
    /// </summary>
    /// <param name="plan">已審核plan，不能以呼叫此方法取代環境隔離/備份授權。</param><param name="definition">本次SSOT。</param>
    /// <param name="cancellationToken">命令owner取消，已入場同步I/O回來後才釋放lease。</param>
    /// <returns>寫後重新讀取的計畫；pending key仍須verify，不表示索引已Active。</returns>
    internal SchemaPlan Apply(SchemaPlan plan, SchemaDefinition definition, CancellationToken cancellationToken) =>
        ApplyGeneral(plan, definition, continuationJournal: null, cancellationToken);

    /// <summary>
    /// 只為 goodshepherd20 的 pinned G3 取樣回執套用剩餘清單。先同租約讀回雙來源、樣本 UI，
    /// 以原件和核定剩餘計畫重新比對，再由現有 ApplyCore 執行完整 before、只新增、發布及讀回守門。
    /// 一般 Apply 無法選取此模式；CLI 呼叫端仍須先持外部 test-env-d365.lock 與機器組織鎖。
    /// </summary>
    internal SchemaPlan ApplyG3ObservedRemaining(SchemaPlanner.G3ObservedRemainingPlan approvedRemaining,
        G3SamplingRecovery.ColumnObservation originalEvidence, string repositoryRoot, string continuationJournal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approvedRemaining);
        ArgumentNullException.ThrowIfNull(originalEvidence);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(continuationJournal);
        if (target is not { Name: "goodshepherd20", Kind: "test" })
            throw new InvalidDataException("G3 continuation is restricted to goodshepherd20.");

        var definition = SchemaFiles.LoadG3ProductPhase(repositoryRoot);
        var current = G3SamplingSdk.ReadCurrentObservation(service, target,
            originalEvidence.Approval.Selection.OrganizationId, cancellationToken);
        var remaining = SchemaPlanner.CreateG3CurrentObservedRemaining(repositoryRoot, originalEvidence,
            current, approvedRemaining.MetadataPlan.CreatedUtc, cancellationToken);
        if (SchemaFiles.HashValue(remaining) != SchemaFiles.HashValue(approvedRemaining) ||
            remaining.MetadataPlan.Operations.Count != 371 || remaining.PendingViews.Count != 6 ||
            remaining.HasCompletedWriteCheckpoint)
            throw new InvalidDataException("G3 continuation plan or current readbacks no longer match the approved evidence.");

        var before = current.Metadata.Working.Metadata;
        var uiPlan = PlanG3ContinuationViews(service, definition, before, originalEvidence.Approval.Plan.Ui, cancellationToken);
        var plan = remaining.MetadataPlan with { Ui = uiPlan, Sha256 = "" };
        plan = plan with { Sha256 = SchemaFiles.HashValue(plan) };
        SchemaPlanner.ValidateG3ContinuationPlan(plan, definition, before, catalog);
        G3ProductPhase.RequireContinuationWriteEvidence(plan, definition, before);
        return ApplyGeneral(plan, definition, continuationJournal, cancellationToken);
    }

    /// <summary>先重驗取樣前的 UI 範圍，再從目前範圍計畫六份新增檢視。呼叫者先驗雙來源樣本 UI 雜湊。</summary>
    internal static UiViewPlan PlanG3ContinuationViews(IOrganizationService service, SchemaDefinition definition,
        SchemaSnapshot current, UiViewPlan? originalPlan, CancellationToken ct)
    {
        // 原核定 UI 計畫早於樣本表建立。僅在重播原計畫的比較副本排除樣本表，
        // 現況新計畫仍以完整資料核對，發布前的原生 UI 基線也包含樣本表。
        var beforeSample = current with
        {
            Entities = current.Entities.Where(entity => entity.LogicalName != G3DateOnlySampling.Table).ToArray()
        };
        UiViewDeployment.Validate(service, definition, beforeSample, originalPlan, ct);
        var plan = UiViewDeployment.Plan(service, definition, current, ct);
        if (plan.Views.Count != 6 || plan.Views.Any(view => view.Id != Guid.Empty || !view.NeedsWrite || view.Included) ||
            SchemaFiles.HashValue(plan.Views) != SchemaFiles.HashValue(originalPlan!.Views) ||
            !plan.EntityShells.SequenceEqual(originalPlan.EntityShells))
            throw new InvalidDataException("G3 continuation requires the original six unregistered views and identical component targets.");
        return plan;
    }

    /// <summary>
    /// 以已驗證的同輪行事曆正式表 ID 綁定原待建 UI 外殼。原 DateOnly 取證仍保持原樣，
    /// 六個檢視、方案正式身分、其餘五個外殼及計畫變更數均與原案逐項相同。
    /// </summary>
    internal static UiViewPlan PlanG3CalendarContinuationViews(IOrganizationService service, SchemaDefinition definition,
        SchemaSnapshot current, UiViewPlan originalPlan, Guid calendarTableId, CancellationToken ct)
    {
        if (definition.PhaseScope != G3ProductPhase.Option || calendarTableId == Guid.Empty ||
            current.Entities.SingleOrDefault(entity => entity.LogicalName == G3CalendarSamplingPlan.Table)?.Id != calendarTableId)
            throw new InvalidDataException("G3 calendar UI shell requires its same-run entity identity.");
        var start = current with
        {
            Entities = current.Entities.Where(entity => entity.LogicalName != G3DateOnlySampling.Table &&
                entity.LogicalName != G3CalendarSamplingPlan.Table).ToArray()
        };
        UiViewDeployment.Validate(service, definition, start, originalPlan, ct);
        var plan = UiViewDeployment.Plan(service, definition, current, ct, g3CalendarSampleId: calendarTableId);
        var originalShell = new UiEntityShell(G3CalendarSamplingPlan.Table, Guid.Empty, Guid.Empty, null);
        var expectedShells = originalPlan.EntityShells.Select(shell =>
            shell == originalShell ? shell with { EntityId = calendarTableId } : shell).ToArray();
        if (originalPlan.EntityShells.Count(shell => shell == originalShell) != 1 ||
            plan.EntityShells.Count != 6 || !plan.EntityShells.SequenceEqual(expectedShells) ||
            plan.Views.Count != 6 || plan.Views.Any(view => view.Id != Guid.Empty || !view.NeedsWrite || view.Included) ||
            SchemaFiles.HashValue(plan.Views) != SchemaFiles.HashValue(originalPlan.Views) ||
            plan.Forms is not null || originalPlan.Forms is not null || plan.SolutionId != originalPlan.SolutionId ||
            plan.Solution != originalPlan.Solution || plan.Version != originalPlan.Version ||
            plan.Product != originalPlan.Product || plan.Changes != originalPlan.Changes)
            throw new InvalidDataException("G3 calendar continuation requires the original six new views and authorized shells.");
        return plan;
    }

    /// <summary>
    /// 持同一環境／組織鎖及 SDK 租約，重算兩次行事曆 Create 的正式回執與當次 366 筆計畫。
    /// plan 只讀，apply 另需已審查且與當輪 UI／結構完全等值的計畫及一次性的送出標記。
    /// </summary>
    internal SchemaPlan RunG3CalendarContinuation(string repositoryRoot, string sharedLockDirectory, SchemaPlan? approvedPlan,
        CancellationToken ct)
    {
        if (target is not { Name: "goodshepherd20", Kind: "test" })
            throw new InvalidDataException("G3 calendar continuation requires goodshepherd20.");
        var definition = SchemaFiles.LoadG3ProductPhase(repositoryRoot);
        var journal = Path.Combine(sharedLockDirectory, "g3-calendar-continuation-goodshepherd20");
        SchemaDeploymentCli.EnsureNoLinks(journal);
        if (File.Exists(Path.Combine(journal, "in-flight.json")))
            throw new InvalidDataException("G3 calendar continuation has a prior send. Reconcile the environment before any retry.");

        SchemaSnapshot? readback = null;
        var sample = G3CalendarSamplingExecution.ReplayCompleted(repositoryRoot, sharedLockDirectory, catalog, approval =>
        {
            var probe = G3SamplingSdk.CreateCalendarTransport(service, target, repositoryRoot, approval.OriginalUi, () => { });
            // 本回合重播已持同一 SDK；外層仍須從同租約再驗 UI 型別、方案及計畫。
            return new G3SamplingExecution.Transport(token =>
            {
                var current = probe.Read(token);
                readback = current.Working.Metadata;
                return current;
            }, (_, _, _) => throw new InvalidDataException("Replay cannot send."), probe.Dispose, captureUi: probe.CaptureUi);
        }, ct);
        var before = readback ?? throw new InvalidDataException("G3 calendar continuation requires fresh metadata.");
        var approval = G3CalendarSamplingExecution.ReadApproval(repositoryRoot, sharedLockDirectory, ct);
        var ui = PlanG3CalendarContinuationViews(service, definition, before, approval.OriginalUi, sample.EntityId, ct);
        var plan = sample.RemainingPlan with { Ui = ui, Sha256 = "" };
        plan = plan with { Sha256 = SchemaFiles.HashValue(plan) };
        G3ProductPhase.RequireContinuationWriteEvidence(plan, definition, before, sample.ChoiceReference);
        if (approvedPlan is null) return plan;

        if (plan.Sha256 != approvedPlan.Sha256 || SchemaFiles.HashValue(approvedPlan with { Sha256 = "" }) != plan.Sha256)
            throw new InvalidDataException("G3 calendar continuation approved plan does not match the same-run receipt.");
        return ApplyCore(plan, definition, journal, ct, sample);
    }

    /// <summary>一般部署拒絕只可經專用契約執行的階段；續作標記由持有組織鎖的命令指定。</summary>
    private SchemaPlan ApplyGeneral(SchemaPlan plan, SchemaDefinition definition, string? continuationJournal,
        CancellationToken cancellationToken)
    {
        if (definition.PhaseScope == F12ReservationSchema.Option)
            throw new InvalidDataException("F12 reservation schema is read-only until the action and write guards are proven.");
        RejectReadOnlyCandidateWrite(definition);
        return ApplyCore(plan, definition, continuationJournal, cancellationToken);
    }

    /// <summary>
    /// 專用生命週期套用。由同一 SDK 租約重算已發布 G3 清單、檢視及 Active 鍵，全部完成才進入既有只新增引擎。
    /// 正式 CLI 持同組織獨占鎖及單一同步 SDK 租約。程序取消由原命令擁有，失敗即停止且保留取證。
    /// </summary>
    internal SchemaPlan ApplyLifecycle(SchemaPlan plan, SchemaDefinition definition, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target.Name != "goodshepherd20" || definition.PhaseScope != G4ProductPhase.LifecycleScope)
            throw new InvalidDataException("G4 lifecycle candidate requires its fixed test organization and phase.");
        var root = DeploymentCli.FindRepositoryRoot();
        if (SchemaFiles.Hash(definition) != SchemaFiles.Hash(SchemaFiles.LoadG4LifecyclePhase(root, target.Name)))
            throw new InvalidDataException("G4 lifecycle candidate requires the checked-in lifecycle definition.");

        var prerequisite = Verify(SchemaFiles.LoadG3ProductPhase(root), ct);
        if (prerequisite.Operations.Count != 0 || prerequisite.PendingKeys.Count != 0 ||
            prerequisite.Ui is not { Changes: 0 })
            throw new InvalidDataException("G4 lifecycle apply requires the complete published G3 schema, Active keys and views.");
        return ApplyCore(plan, definition, continuationJournal: null, ct);
    }

    /// <summary>在固定複本產生限定三表的 G5 只新增計畫，必須已有已發布 G3 和完整 G4。</summary>
    internal SchemaPlan PlanG5Additions(SchemaDefinition definition, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var root = DeploymentCli.FindRepositoryRoot();
        if (target.Name != "goodshepherd20" || definition.PhaseScope != G5ProductPhase.Option ||
            SchemaFiles.Hash(definition) != SchemaFiles.Hash(SchemaFiles.LoadG5ProductPhase(root)))
            throw new InvalidDataException("G5 first plan requires its fixed organization and checked-in definition.");

        var before = SchemaMetadata.Read(service, target, ct);
        _ = CheckPlatformPrerequisites(before, ct, platformInstalled: true);
        var plan = CreatePlan(definition, before, ct);
        G5ProductPhase.RequireFirstAdditions(plan, before);
        return plan;
    }

    /// <summary>用同一租約已發布的 G3、生命週期與先行 UI 產生離線七表首批候選，未接 CLI。</summary>
    internal SchemaPlan PlanPlatform(SchemaDefinition definition, CancellationToken ct)
    {
        RequirePlatformDefinition(definition, ct);
        var before = SchemaMetadata.Read(service, target, ct);
        _ = CheckPlatformPrerequisites(before, ct);
        var plan = CreatePlan(definition, before, ct);
        G4ProductPhase.RequirePlatformAddOnly(plan, before);
        return plan;
    }

    /// <summary>專用入口保留既有只新增引擎，傳入正式標記時在全部寫前守門通過後持久化送出意圖。</summary>
    internal SchemaPlan ApplyPlatform(SchemaPlan plan, SchemaDefinition definition, CancellationToken ct, string? platformJournal = null)
    {
        RequirePlatformDefinition(definition, ct);
        return ApplyCore(plan, definition, continuationJournal: null, ct, platformJournal: platformJournal);
    }

    /// <summary>問卷首批只新增三表。寫前重驗已發布 G3／G4、匿名隔離和版控肯定的計畫。</summary>
    internal SchemaPlan ApplySurvey(SchemaPlan plan, SchemaDefinition definition, CancellationToken ct, string? firstWriteJournal = null)
    {
        RequireSurveyDefinition(definition, ct);
        return ApplyCore(plan, definition, continuationJournal: null, ct, platformJournal: firstWriteJournal);
    }

    /// <summary>續作須由已驗核身及鎖的 CLI 帶入初次寫前基準。再次讀取即時來源，以既有只新增與發布守門執行。</summary>
    internal SchemaPlan ApplySurveyRecovery(SchemaPlan plan, SchemaDefinition definition, G5SurveyRecovery.Approval approval,
        string journal, CancellationToken ct)
    {
        RequireSurveyDefinition(definition, ct);
        if (plan.Sha256 != G5SurveyRecovery.RemainingSha256 || plan.Sha256 != approval.Expected.RemainingPlanSha256)
            throw new InvalidDataException("G5 survey recovery cannot adopt a different plan.");
        return ApplyCore(plan, definition, continuationJournal: null, ct, platformJournal: journal, surveyRecovery: approval);
    }

    /// <summary>兩個問卷寫入入口共用固定組織及原始版控清單，其他路由無法切換到本批。</summary>
    private void RequireSurveyDefinition(SchemaDefinition definition, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: "goodshepherd20", Kind: "test" } || definition.PhaseScope != G5ProductPhase.Option ||
            SchemaFiles.Hash(definition) != SchemaFiles.Hash(SchemaFiles.LoadG5ProductPhase(DeploymentCli.FindRepositoryRoot())))
            throw new InvalidDataException("G5 survey candidate requires its fixed organization and checked-in definition.");
    }

    /// <summary>組織與候選來源在任何 SDK 讀寫前固定；一般 CLI 不會選擇此接點。</summary>
    private void RequirePlatformDefinition(SchemaDefinition definition, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target.Name != "goodshepherd20" || definition.PhaseScope != G4ProductPhase.PlatformScope ||
            SchemaFiles.Hash(definition) != SchemaFiles.Hash(SchemaFiles.LoadG4PlatformPhase(
                DeploymentCli.FindRepositoryRoot(), target.Name)))
            throw new InvalidDataException("G4 platform candidate requires its fixed organization and checked-in definition.");
    }

    /// <summary>重驗同一份已發布純值和兩來源 UI。生命週期另外讀取原欄的正式繁中標籤。</summary>
    private (UiViewScope Ui, UiMetadataPublicationGuard.Snapshot Metadata) CheckPlatformPrerequisites(
        SchemaSnapshot before, CancellationToken ct, bool platformInstalled = false)
    {
        var published = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        if (SchemaFiles.HashValue(before) != SchemaFiles.HashValue(published))
            throw new InvalidDataException("G4 platform candidate found pending existing schema changes.");

        var root = DeploymentCli.FindRepositoryRoot();
        var g3 = CreatePlan(SchemaFiles.LoadG3ProductPhase(root), published, ct,
            publishedOnly: true, includeG4ViewRoots: platformInstalled);
        if (g3.Operations.Count != 0 || g3.PendingKeys.Count != 0 || g3.Ui is not { Changes: 0 })
            throw new InvalidDataException("G4 platform candidate requires published G3 schema, Active keys and all six views.");

        var lifecycle = CreatePlan(SchemaFiles.LoadG4LifecyclePhase(root, target.Name), published, ct, publishedOnly: true);
        if (lifecycle.Operations.Count != 0 || lifecycle.PendingKeys.Count != 0)
            throw new InvalidDataException("G4 platform candidate requires both published lifecycle options.");
        RequireLifecycleLabels(before, false, ct);

        var priorNames = PlatformPriorNames(before);
        if (platformInstalled)
        {
            var platform = CreatePlan(SchemaFiles.LoadG4PlatformPhase(root, target.Name), published, ct, publishedOnly: true);
            if (platform.Operations.Count != 0 || platform.PendingKeys.Count != 0 || platform.Ui is not { Changes: 0 })
                throw new InvalidDataException("G5 first plan requires published G4 platform schema, Active keys and all five views.");
            priorNames = priorNames.Concat(before.Entities.Select(entity => entity.LogicalName).Where(G4ProductPhase.IsPlatformTable));
        }
        var names = priorNames.ToArray();
        var priorUi = UiViewDeployment.ReadPublicationScope(service, names, ct);
        UiPublishScope.Check(UiViewDeployment.Pending(priorUi), Array.Empty<Guid>());
        return (priorUi, UiMetadataPublicationGuard.Check(service, names, ct));
    }

    /// <summary>G3 與既有查閱端點的 UI 須保留原始版本，先行表並未因此取得發布範圍。</summary>
    private static IEnumerable<string> PlatformPriorNames(SchemaSnapshot snapshot) => snapshot.Entities
        .Select(entity => entity.LogicalName).Where(name => G3ProductPhase.IsNewTable(name) || G4ProductPhase.IsExistingTarget(name));

    /// <summary>兩種 G4 套用都只能從各自已通過固定範圍守門的入口到達。</summary>
    private SchemaPlan ApplyCore(SchemaPlan plan, SchemaDefinition definition, string? continuationJournal, CancellationToken cancellationToken,
        G3CalendarSamplingExecution.Completed? calendarSample = null, string? platformJournal = null,
        G5SurveyRecovery.Approval? surveyRecovery = null, ChangeOrderBatchExecution? batch = null)
    {
        var g3 = definition.PhaseScope == G3ProductPhase.Option;
        var crA011 = definition.PhaseScope == G3VenueBookingChangeOrder.Scope;
        var crA012 = definition.PhaseScope == G3LeaveChangeOrder.Scope;
        var g4Lifecycle = definition.PhaseScope == G4ProductPhase.LifecycleScope;
        var g4Platform = definition.PhaseScope == G4ProductPhase.PlatformScope;
        var g5 = definition.PhaseScope == G5ProductPhase.Option;
        var platformScope = g4Platform || g5;
        var changeOrder = definition.PhaseScope == SchemaAddOnlyScope.Option;
        if (changeOrder)
        {
            if (target.Kind != "test" || target.Name != definition.Organization)
                throw new InvalidDataException("Change orders require their designated test organization.");
            if (batch is null) SchemaAddOnlyScope.RequireOnlyAdditions(plan, definition);
        }
        SchemaDefinition Source(SchemaOperation operation) =>
            batch is null ? definition : batch.Sources[operation.ChangeOrderId!];
        var captureNewTables = g3 || platformScope || crA011 || crA012 || changeOrder;
        ValidateMergePolicy(definition, target.Name);
        var before = SchemaMetadata.Read(service, target, cancellationToken);
        // 封存四表快照只用於歷史規劃，不能讓同一舊狀態在現場取得寫入資格。
        if (g3) G3ProductPhase.RequireBaseline(before);
        if (calendarSample is not null)
        {
            if (continuationJournal is null || definition.PhaseScope != G3ProductPhase.Option ||
                SchemaFiles.HashValue(before) != calendarSample.RemainingPlan.Fingerprint ||
                plan.Fingerprint != calendarSample.RemainingPlan.Fingerprint ||
                !plan.Operations.SequenceEqual(calendarSample.RemainingPlan.Operations) || plan.Operations.Count != 366 ||
                plan.Ui?.EntityShells.SingleOrDefault(shell => shell.Entity == G3CalendarSamplingPlan.Table)?.EntityId != calendarSample.EntityId)
                throw new InvalidDataException("G3 calendar continuation changed after its verified receipt.");
        }
        else if (continuationJournal is not null)
        {
            if (definition.PhaseScope != G3ProductPhase.Option)
                throw new InvalidDataException("G3 continuation requires the fixed phase 11 definition.");
            SchemaPlanner.ValidateG3ContinuationPlan(plan, definition, before, catalog);
        }
        else if (batch is null)
        {
            SchemaPlanner.ValidatePlan(plan, definition, before, catalog);
        }
        else
        {
            SchemaChangeOrderBatch.ValidatePlan(plan, batch.Definitions, before, catalog);
            foreach (var source in batch.Definitions) ValidateMergePolicy(source, target.Name);
            RequireBatchChoiceBaseline(batch.Definitions, before, cancellationToken);
        }
        (UiViewScope Ui, UiMetadataPublicationGuard.Snapshot Metadata)? platformPrior = null;
        if (g4Platform)
        {
            G4ProductPhase.RequirePlatformAddOnly(plan, before);
            platformPrior = CheckPlatformPrerequisites(before, cancellationToken);
        }
        G5SurveyRecovery.Confirmed? confirmed = null;
        if (g5)
        {
            if (surveyRecovery is null)
                G5ProductPhase.RequireFirstAdditions(plan, before);
            else
                confirmed = G5SurveyRecovery.ValidateReadback(service, target, definition, surveyRecovery, before, cancellationToken);
            platformPrior = CheckPlatformPrerequisites(before, cancellationToken, platformInstalled: true);
        }
        if (g4Lifecycle) G4ProductPhase.RequireLifecycleApply(plan, before);
        if (definition.PhaseScope == G1SecondBatch.Option) G1SecondBatch.RequireApproved(plan);
        if (definition.PhaseScope == G1SecondBatch.TrialStageOption) G1SecondBatch.RequireTrialStageAdditions(plan);
        if (definition.PhaseScope == G2ProductPhase.Option)
            G2ProductPhase.RequirePreparedRows(service, cancellationToken);
        if (definition.Views.Count != 0 || definition.Forms.Count != 0)
            UiViewDeployment.Validate(service, definition, before, plan.Ui, cancellationToken, calendarSample?.EntityId);
        else if (plan.Ui is not null)
            throw new InvalidDataException("Legacy schema plans cannot contain unrequested UI operations.");
        var schemaPublishing = plan.Operations.Where(operation => operation.Kind is "CreateEntity" or "CreateAttribute" or "CreateLookup" or "CreateKey" or "AddOptionValue")
            .Select(operation => operation.Entity).ToHashSet(StringComparer.Ordinal);
        var uiPublishing = new HashSet<string>(StringComparer.Ordinal);
        if (plan.Ui is { } plannedUi)
        {
            foreach (var view in plannedUi.Views.Where(view => view.NeedsWrite))
                uiPublishing.Add(view.Definition.Entity);
            foreach (var form in plannedUi.Forms ?? Array.Empty<UiFormTarget>())
                if (form.NeedsWrite)
                    uiPublishing.Add(form.Manifest.Entity);
        }
        var publishing = schemaPublishing.Concat(uiPublishing).ToHashSet(StringComparer.Ordinal);
        // 查閱的 referenced 端也會新增關聯；即使該端沒有 view 或其他 schema 操作仍需完整保護。
        foreach (var operation in plan.Operations.Where(operation => operation.Kind == "CreateLookup"))
            publishing.Add(Source(operation).Entities.Single(entity => entity.LogicalName == operation.Entity).Fields
                .Single(field => field.LogicalName == operation.Name).Target!);
        // 方案根修補不需要 PublishXml，但仍把完整既有表 metadata 在首寫前落檔，
        // 並在寫後比較原基準；核對範圍不能轉成新的發布授權。
        var guarded = new HashSet<string>(publishing, StringComparer.Ordinal);
        if (plan.Ui is { } uiPlan)
            guarded.UnionWith(uiPlan.EntityShells.Where(shell => shell.NeedsInclude).Select(shell => shell.Entity));
        var existingGuarded = before.Entities.Where(entity => guarded.Contains(entity.LogicalName))
            .Select(entity => entity.LogicalName).ToArray();
        SchemaSnapshot? lifecyclePublishedBefore = null;
        if (g4Lifecycle)
        {
            lifecyclePublishedBefore = SchemaMetadata.Read(service, target, cancellationToken, retrieveAsIfPublished: false);
            G4ProductPhase.RequireBaseline(definition, lifecyclePublishedBefore);
            RequireLifecycleLabels(before, false, cancellationToken);
            RequireLifecycleLabels(lifecyclePublishedBefore, true, cancellationToken);
        }
        UiMetadataPublicationGuard.Snapshot? uiMetadataBaseline = null;
        if (existingGuarded.Length != 0)
        {
            // PublishXml以表為粒度；即使只有UI修改也會發布同表metadata，
            // 因此先保留涉及既有表的原schema規劃投影守門，且早於before與第一個寫入。
            var published = lifecyclePublishedBefore ??
                SchemaMetadata.Read(service, target, cancellationToken, retrieveAsIfPublished: false);
            foreach (var entity in before.Entities.Where(entity => guarded.Contains(entity.LogicalName)))
            {
                var old = published.Entities.SingleOrDefault(item => item.Id == entity.Id);
                if (old is null || SchemaFiles.HashValue(old) != SchemaFiles.HashValue(entity))
                    throw new InvalidDataException("Unpublished metadata changes require separate review before schema apply.");
            }
            // 完整DataMember檢查補足規劃投影未涵蓋的label、description及cascade，且早於before及任何寫入。
            // 所有發布範圍既有表都保存完整基準；沒有UI操作的schema-only亦不得繞過完整比較。
            uiMetadataBaseline = UiMetadataPublicationGuard.Check(service, existingGuarded, cancellationToken);
        }
        if (surveyRecovery is not null)
            UiMetadataBaselineFile.RequireSurveyOriginalTargets(uiMetadataBaseline, surveyRecovery.FirstPlan, cancellationToken);
        UiViewScope? schemaUiBaseline = null;
        if ((captureNewTables || plan.Ui is null) && publishing.Count != 0)
        {
            schemaUiBaseline = UiViewDeployment.ReadPublicationScope(service, existingGuarded, cancellationToken);
            UiPublishScope.Check(UiViewDeployment.Pending(schemaUiBaseline), Array.Empty<Guid>());
        }
        _ = SchemaFiles.WriteNew(directory, "before-metadata.json", before);
        // 完整wire基準不是planner投影；必須首寫前CreateNew、flush、關閉並與寫前序列化SHA讀回比對。
        // 沒有既有發布端點時保存明確空基準，絕不宣稱新表原先已有完整metadata。
        UiMetadataBaselineFile.Persist(directory, uiMetadataBaseline, plan, cancellationToken);
        if (plan.Ui is not null) _ = SchemaFiles.WriteNew(directory, "before-ui-plan.json", plan.Ui);
        var newTableBaselines = new List<UiMetadataPublicationGuard.Snapshot>();
        var baselineBytes = uiMetadataBaseline?.CapturedBytes ?? 0;
        var baselineNodes = uiMetadataBaseline?.Values.Count ?? 0;
        var publisherId = plan.PublisherId;
        var created = new Dictionary<(string Entity, string Name), Guid>();
        var platformTables = new List<G4PlatformNativeAdditions.CreatedTable>();
        var platformComponents = new Dictionary<(int Type, Guid ObjectId), Guid>();
        if (confirmed is not null)
        {
            // 兩張原生外殼的正式 ID 現已驗過，只作為本輪新增欄位與方案元件的父層。
            foreach (var shell in confirmed.Shells)
            {
                created.Add((shell.LogicalName, ""), shell.EntityId);
                platformTables.Add(shell.Owner);
                platformComponents.Add((1, shell.EntityId), shell.EntityId);
            }
        }
        var originalBefore = surveyRecovery?.Before ?? before;
        var metadataAdditions = new UiMetadataPublicationGuard.SchemaDelta(
            definition.PhaseScope == G2ProductPhase.Option, definition.PhaseScope == G1SecondBatch.TrialStageOption,
            definition.PhaseScope == G1BindingInvitePhase.Option, g3 ? definition : null, calendarSample?.ChoiceReference,
            g4Definition: g4Platform ? definition : null, g5Definition: g5 ? definition : null,
            crA011Definition: crA011 ? definition : null, crA012Definition: crA012 ? definition : null,
            changeOrderDefinitions: batch?.Definitions ?? (changeOrder ? [definition] : null), changeOrderBefore: changeOrder ? before : null);
        cancellationToken.ThrowIfCancellationRequested();
        if (continuationJournal is not null)
            PersistG3ContinuationAttempt(continuationJournal, plan);
        if (platformJournal is not null)
        {
            if (surveyRecovery is null)
                PersistG3ContinuationAttempt(platformJournal, plan);
            else
                G5SurveyRecovery.PersistAttempt(platformJournal, plan, surveyRecovery.FirstPlan);
        }
        foreach (var operation in plan.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Source(operation);
            if (batch?.Failures.SkipDependent(operation, source) == true) continue;
            switch (operation.Kind)
            {
                case "CreatePublisher":
                    publisherId = RequireId(service.Create(new Entity("publisher")
                    {
                        ["uniquename"] = definition.Publisher, ["friendlyname"] = definition.Publisher,
                        ["customizationprefix"] = definition.Prefix, ["customizationoptionvalueprefix"] = 10000
                    }));
                    break;
                case "CreateSolution":
                    _ = RequireId(service.Create(new Entity("solution")
                    {
                        ["uniquename"] = definition.Solution, ["friendlyname"] = definition.Solution,
                        ["version"] = "1.0.0.0", ["publisherid"] = new EntityReference("publisher", RequireId(publisherId))
                    }));
                    break;
                case "CreateEntity":
                {
                    var entity = source.Entities.Single(entity => entity.LogicalName == operation.Entity);
                    var primary = (StringAttributeMetadata)Attribute(entity.Fields.Single(field => field.LogicalName == entity.PrimaryName), entity.Audit, before.LanguageCode);
                    var response = ExecuteOperation<CreateEntityResponse>(operation, batch?.Failures, new CreateEntityRequest
                    {
                        SolutionUniqueName = definition.Solution, HasActivities = false, HasNotes = false,
                        Entity = new EntityMetadata
                        {
                            SchemaName = entity.LogicalName, DisplayName = new Label(entity.DisplayName, before.LanguageCode),
                            DisplayCollectionName = new Label(entity.PluralName, before.LanguageCode),
                            OwnershipType = entity.OwnershipType switch
                            {
                                "UserOwned" => OwnershipTypes.UserOwned,
                                "OrganizationOwned" => OwnershipTypes.OrganizationOwned,
                                // 舊單檔 schema 的 canonical hash 尚未包含 ownershipType；
                                // 分層載入器會在候選邊界拒絕新表缺值，只有 legacy 入口保留既有
                                // OrganizationOwned 預設，避免回溯部署因新增欄位而改變歷史語意。
                                _ => OwnershipTypes.OrganizationOwned
                            },
                            // 樂觀並行為server唯讀metadata；custom entity預設true，後續重新讀取必須核對outbound要求。
                            IsActivity = false, IsAuditEnabled = new BooleanManagedProperty(entity.Audit)
                        }, PrimaryAttribute = primary
                    }, cancellationToken);
                    if (response is null) break;
                    created.Add((entity.LogicalName, ""), RequireId(response.EntityId));
                    created.Add((entity.LogicalName, entity.PrimaryName), RequireId(response.AttributeId));
                    if (captureNewTables)
                    {
                        var newTable = UiMetadataPublicationGuard.Check(service, new[] { entity.LogicalName }, cancellationToken);
                        UiMetadataPublicationGuard.RequireCreatedTable(newTable, entity, response.EntityId, response.AttributeId);
                        if (platformScope)
                            platformTables.Add(G4ProductPhase.ReadCreatedPlatformTable(newTable, entity.LogicalName, response.EntityId));
                        if (newTable.CapturedBytes > 64L * 1024 * 1024 - baselineBytes ||
                            newTable.Values.Count > 500_000 - baselineNodes)
                            throw new InvalidDataException("New table baselines exceed the existing metadata publication budget.");
                        baselineBytes += newTable.CapturedBytes;
                        baselineNodes += newTable.Values.Count;
                        newTableBaselines.Add(newTable);
                    }
                    if (schemaUiBaseline is not null)
                    {
                        // 僅允許本次正式建立的新表原生 UI；立即捕捉，不到發布前才採信任意新列。
                        var native = UiViewDeployment.ReadPublicationScope(service, new[] { entity.LogicalName }, cancellationToken);
                        _ = UiViewDeployment.Pending(native);
                        schemaUiBaseline = UiViewDeployment.AppendPublicationScope(schemaUiBaseline, native);
                    }
                    break;
                }
                case "CreateAttribute":
                case "CreateLookup":
                {
                    var entity = source.Entities.Single(entity => entity.LogicalName == operation.Entity);
                    var field = entity.Fields.Single(field => field.LogicalName == operation.Name && field.Phase <= source.ActivePhase);
                    var attribute = Attribute(field, entity.IsNew && entity.Audit || source.ChangeOrderId is not null, before.LanguageCode);
                    // SDK可能修改request，必須在入場前脫離純值；只有本次一般欄的正式回應ID可綁定增量。
                    var addition = operation.Kind == "CreateAttribute" && (captureNewTables || existingGuarded.Contains(entity.LogicalName, StringComparer.Ordinal))
                        ? metadataAdditions.CaptureAttribute(entity.LogicalName, attribute, cancellationToken) : null;
                    Guid id;
                    if (operation.Kind == "CreateLookup")
                    {
                        var relationship = new OneToManyRelationshipMetadata
                        {
                            SchemaName = "new_" + entity.LogicalName + "_" + field.LogicalName,
                            ReferencedEntity = field.Target, ReferencedAttribute = field.Target + "id", ReferencingEntity = entity.LogicalName,
                            CascadeConfiguration = new CascadeConfiguration
                            {
                                Delete = CascadeType.Restrict, Assign = CascadeType.NoCascade,
                                Merge = field.CascadeMerge == "Cascade" ? CascadeType.Cascade : CascadeType.NoCascade,
                                Reparent = CascadeType.NoCascade, Share = CascadeType.NoCascade, Unshare = CascadeType.NoCascade
                            }
                        };
                        var lookupAddition = target.Name is "goodshepherd20" or "construction" or "association"
                            ? metadataAdditions.CapturePlannedLookup(entity.LogicalName, (LookupAttributeMetadata)attribute, relationship, cancellationToken)
                            : metadataAdditions.CaptureLookup(entity.LogicalName, (LookupAttributeMetadata)attribute, relationship, cancellationToken);
                        var response = ExecuteOperation<CreateOneToManyResponse>(operation, batch?.Failures, new CreateOneToManyRequest
                        {
                            SolutionUniqueName = definition.Solution, Lookup = (LookupAttributeMetadata)attribute,
                            OneToManyRelationship = relationship
                        }, cancellationToken);
                        if (response is null) break;
                        id = RequireId(response.AttributeId);
                        var relationshipId = RequireId(response.RelationshipId);
                        metadataAdditions.AddLookup(lookupAddition, id, relationshipId);
                        if (platformScope)
                            platformComponents.Add((10, relationshipId), created[(entity.LogicalName, "")]);
                        if (source.ChangeOrderId is not null)
                            RequireCreatedLookupAudit(plan, source, before, entity.LogicalName, field, id, cancellationToken);
                        else if (entity.IsNew && entity.Audit)
                        {
                            EnableCreatedLookupAudit(entity.LogicalName, field.LogicalName, id, definition.Solution, cancellationToken);
                        }
                    }
                    else
                    {
                        var response = ExecuteOperation<CreateAttributeResponse>(operation, batch?.Failures, new CreateAttributeRequest
                        { EntityName = entity.LogicalName, Attribute = attribute, SolutionUniqueName = definition.Solution }, cancellationToken);
                        if (response is null) break;
                        id = RequireId(response.AttributeId);
                        if (source.ChangeOrderId is not null)
                            RequireCreatedAttributeAudit(plan, source, before, entity.LogicalName, field, id, cancellationToken);
                    }
                    created.Add((entity.LogicalName, field.LogicalName), id);
                    if (addition is not null) metadataAdditions.Add(addition, id);
                    break;
                }
                case "AddOptionValue":
                {
                    var field = source.Entities.Single(entity => entity.LogicalName == operation.Entity).Fields
                        .Single(field => field.LogicalName == operation.Name && field.Type == "choice" && field.Phase <= source.ActivePhase);
                    var option = field.Options.Single(option => option.Value == operation.OptionValue && option.Label == operation.OptionLabel);
                    var label = new Label(option.Label, before.LanguageCode);
                    var optionAddition = metadataAdditions.CaptureOption(operation.Entity, operation.Name,
                        new OptionMetadata(label, option.Value), cancellationToken);
                    var response = ExecuteOperation<InsertOptionValueResponse>(operation, batch?.Failures, new InsertOptionValueRequest
                    {
                        EntityLogicalName = operation.Entity, AttributeLogicalName = operation.Name,
                        Value = option.Value, Label = label, SolutionUniqueName = definition.Solution
                    }, cancellationToken);
                    if (response is null) break;
                    if (response.NewOptionValue != option.Value) throw new InvalidDataException("Inserted option identity is inconsistent.");
                    metadataAdditions.AddOption(optionAddition);
                    break;
                }
                case "CreateKey":
                {
                    var entity = source.Entities.Single(entity => entity.LogicalName == operation.Entity);
                    var key = entity.Keys.Single(key => key.LogicalName == operation.Name);
                    var keyMetadata = new EntityKeyMetadata { SchemaName = key.LogicalName,
                        DisplayName = new Label(key.LogicalName, before.LanguageCode), KeyAttributes = key.Attributes.ToArray() };
                    var keyAddition = metadataAdditions.CaptureKey(entity.LogicalName, keyMetadata, cancellationToken);
                    var response = ExecuteOperation<CreateEntityKeyResponse>(operation, batch?.Failures, new CreateEntityKeyRequest
                    {
                        EntityName = entity.LogicalName, SolutionUniqueName = definition.Solution,
                        EntityKey = keyMetadata
                    }, cancellationToken);
                    if (response is null) break;
                    created.Add((entity.LogicalName, key.LogicalName), RequireId(response.EntityKeyId));
                    metadataAdditions.AddKey(keyAddition, response.EntityKeyId);
                    break;
                }
                case "IncludeEntity":
                case "IncludeAttribute":
                case "IncludeKey":
                {
                    var type = operation.Kind == "IncludeEntity" ? 1 : operation.Kind == "IncludeAttribute" ? 2 : 14;
                    var name = operation.Kind == "IncludeEntity" ? "" : operation.Name;
                    var id = operation.Id != Guid.Empty ? operation.Id : created[(operation.Entity, name)];
                    if (platformScope)
                        platformComponents.Add((type, id), created[(operation.Entity, "")]);
                    _ = ExecuteOperation<AddSolutionComponentResponse>(operation, batch?.Failures, new AddSolutionComponentRequest
                    {
                        ComponentType = type, ComponentId = RequireId(id), SolutionUniqueName = definition.Solution,
                        AddRequiredComponents = false, DoNotIncludeSubcomponents = true
                    }, cancellationToken);
                    break;
                }
                default: throw new InvalidDataException("Unsupported schema operation.");
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        var uiOwnedIds = Array.Empty<Guid>();
        var newViews = Array.Empty<Guid>();
        if (plan.Ui is not null)
        {
            var candidateMetadata = SchemaMetadata.Read(service, target, cancellationToken);
            var generatedScope = UiViewDeployment.ReadScope(service, definition, candidateMetadata, cancellationToken);
            var createdEntities = plan.Operations.Where(operation => operation.Kind == "CreateEntity")
                .Select(operation => operation.Entity).ToHashSet(StringComparer.Ordinal);
            // CreateEntity 會由 server 產生原生表單／預設檢視，僅納入本輪新表的正式子元件。
            // 舊表的未知 UI 永不藉此放行；來源停止後的其他新變更仍由發布前差異核對攔下。
            var nativeIds = generatedScope.Unpublished.Where(row => createdEntities.Contains(row.Entity)).Select(row => row.Id).ToArray();
            uiOwnedIds = UiViewDeployment.Apply(service, definition, candidateMetadata, plan.Ui, directory, cancellationToken).ToArray();
            var pendingScope = UiViewDeployment.ReadScope(service, definition, candidateMetadata, cancellationToken);
            UiViewDeployment.CheckBeforePublish(service, definition, candidateMetadata, plan.Ui, uiOwnedIds, pendingScope, cancellationToken);
            if (captureNewTables)
                newViews = plan.Ui.Views.Select((view, index) => (view, index)).Where(item => item.view.Id == Guid.Empty)
                    .Select(item => uiOwnedIds[item.index]).ToArray();
            UiPublishScope.Check(UiViewDeployment.Pending(pendingScope), uiOwnedIds.Concat(nativeIds).Distinct());
        }
        if (batch?.Failures.HasFailures == true)
        {
            // 只發布本輪成功寫入的元件涉及的實體。建表失敗時另外證明沒有殘留外殼；
            // 既有發布端點繼續受寫前護欄約束，並沿用完整的寫後比較。
            var failedTables = plan.Operations.Where(operation => operation.Kind == "CreateEntity" &&
                batch.Failures.Status(operation) is not null).Select(operation => operation.Entity).ToHashSet(StringComparer.Ordinal);
            if (failedTables.Count != 0 && SchemaMetadata.Read(service, target, cancellationToken).Entities
                    .Any(entity => failedTables.Contains(entity.LogicalName)))
                throw new InvalidDataException("A rejected table creation unexpectedly changed working metadata.");
            publishing.Clear();
            foreach (var operation in plan.Operations)
            {
                if (batch.Failures.Status(operation) is not null) continue;
                if (operation.Kind is not ("CreateEntity" or "CreateAttribute" or "CreateLookup" or "CreateKey" or "AddOptionValue")) continue;
                publishing.Add(operation.Entity);
                if (operation.Kind == "CreateLookup")
                    publishing.Add(Source(operation).Entities.Single(entity => entity.LogicalName == operation.Entity)
                        .Fields.Single(field => field.LogicalName == operation.Name).Target);
            }
            guarded.IntersectWith(existingGuarded.Concat(created.Keys.Where(key => key.Name == "").Select(key => key.Entity)));
        }
        var changedEntities = publishing.Order(StringComparer.Ordinal).ToArray();
        // 即使不需要發布，方案外殼寫入也不得改到基準結構；不讀取或採用任意寫後值作期望。
        var publicationMetadataBaseline = captureNewTables
            ? UiMetadataPublicationGuard.MergeCreatedBaselines(uiMetadataBaseline, newTableBaselines, cancellationToken)
            : uiMetadataBaseline;
        if (publicationMetadataBaseline is not null)
        {
            IEnumerable<string> checkedNames = captureNewTables ? guarded : existingGuarded;
            var currentWire = UiMetadataPublicationGuard.Check(service, checkedNames, cancellationToken, publicationMetadataBaseline, metadataAdditions);
            G4ProductPhase.RequireSameCreatedPlatformTables(currentWire, platformTables, cancellationToken);
        }
        if (changedEntities.Length != 0)
        {
            if (platformPrior is { } prior)
            {
                var current = SchemaMetadata.Read(service, target, cancellationToken);
                if (confirmed is not null) G5SurveyRecovery.RequireOriginalRoots(confirmed, current);
                G4ProductPhase.RequirePlatformExistingUnchanged(originalBefore, current, platformTables, platformComponents, cancellationToken, survey: g5);
                CheckPlatformPriorUnchanged(before, prior, metadataAdditions, false, cancellationToken, platformInstalled: g5);
            }
            if (schemaUiBaseline is not null)
                UiViewDeployment.CheckUnchangedPublicationScope(schemaUiBaseline,
                    UiViewDeployment.ReadPublicationScope(service, batch is null ? publishing : guarded, cancellationToken), cancellationToken,
                    captureNewTables ? newViews : null);
            if (lifecyclePublishedBefore is not null)
            {
                var current = SchemaMetadata.Read(service, target, cancellationToken);
                var currentPublished = SchemaMetadata.Read(service, target, cancellationToken, retrieveAsIfPublished: false);
                G4ProductPhase.RequireLifecycleDelta(before, current, plan);
                G4ProductPhase.RequireLifecycleDelta(lifecyclePublishedBefore, currentPublished, plan with { Operations = [] });
                RequireLifecycleLabels(current, false, cancellationToken);
                RequireLifecycleLabels(currentPublished, true, cancellationToken);
            }
            // RetrieveAsIfPublished只供衝突盤點，不能當已發布證據；僅定向發布本plan新增所涉表，不PublishAll其他產品變更。
            var xml = new XElement("importexportxml", new XElement("entities", changedEntities.Select(name => new XElement("entity", name))));
            _ = Execute<PublishXmlResponse>(new PublishXmlRequest { ParameterXml = xml.ToString(SaveOptions.DisableFormatting) }, cancellationToken);
        }
        var after = SchemaMetadata.Read(service, target, cancellationToken, retrieveAsIfPublished: false);
        if (captureNewTables || g4Lifecycle) _ = SchemaFiles.WriteNew(directory, "after-metadata.json", after);
        if (platformPrior is { } completedPrior)
        {
            if (confirmed is not null) G5SurveyRecovery.RequireOriginalRoots(confirmed, after);
            G4ProductPhase.RequirePlatformExistingUnchanged(originalBefore, after, platformTables, platformComponents, cancellationToken, survey: g5);
            CheckPlatformPriorUnchanged(before, completedPrior, metadataAdditions, true, cancellationToken, platformInstalled: g5);
        }
        if (lifecyclePublishedBefore is not null)
            G4ProductPhase.RequireLifecycleDelta(lifecyclePublishedBefore, after, plan);
        if ((captureNewTables || g4Lifecycle) && changedEntities.Length != 0)
        {
            if (publicationMetadataBaseline is null || schemaUiBaseline is null)
                throw new InvalidDataException("Scoped publication requires both complete baselines.");
            var publishedWire = UiMetadataPublicationGuard.Check(service, guarded, cancellationToken, publicationMetadataBaseline, metadataAdditions,
                requirePublishedAdditions: true);
            G4ProductPhase.RequireSameCreatedPlatformTables(publishedWire, platformTables, cancellationToken);
            UiViewDeployment.CheckUnchangedPublicationScope(schemaUiBaseline with { Published = schemaUiBaseline.Unpublished },
                UiViewDeployment.ReadPublicationScope(service, batch is null ? publishing : guarded, cancellationToken), cancellationToken, newViews);
        }
        if (batch is not null)
        {
            batch.Readback = SaveBatchReadback(plan, batch.Definitions, before, after, batch.Failures.Status, cancellationToken);
            return plan;
        }
        var remaining = CreatePlan(definition, after, cancellationToken, publishedOnly: true);
        if (!captureNewTables && !g4Lifecycle) _ = SchemaFiles.WriteNew(directory, "after-metadata.json", after);
        if (remaining.Operations.Count != 0 || remaining.Ui?.Changes > 0)
            throw new InvalidOperationException("Schema apply completed with missing metadata or published UI components.");
        return remaining;
    }

    /// <summary>在固定機器目錄保全首次送出意圖。中斷即保留標記供人工讀回，後續不得用原取樣路徑重送。</summary>
    internal static void PersistG3ContinuationAttempt(string continuationJournal, SchemaPlan plan)
    {
        SchemaDeploymentCli.EnsureNoLinks(continuationJournal);
        var receipt = new { plan.OrganizationId, PlanSha256 = plan.Sha256, MetadataFingerprint = plan.Fingerprint };
        _ = SchemaFiles.WriteNew(continuationJournal, "in-flight.json", receipt);
    }

    /// <summary>先行表及既有查閱目標在兩來源保持原貌，只承認本次的精確反向關聯增量。</summary>
    private void CheckPlatformPriorUnchanged(SchemaSnapshot before,
        (UiViewScope Ui, UiMetadataPublicationGuard.Snapshot Metadata) prior,
        UiMetadataPublicationGuard.SchemaDelta additions, bool published, CancellationToken ct, bool platformInstalled = false)
    {
        var priorNames = PlatformPriorNames(before);
        if (platformInstalled)
            priorNames = priorNames.Concat(before.Entities.Select(entity => entity.LogicalName).Where(G4ProductPhase.IsPlatformTable));
        var names = priorNames.ToArray();
        UiViewDeployment.CheckUnchangedPublicationScope(prior.Ui, UiViewDeployment.ReadPublicationScope(service, names, ct), ct);
        _ = UiMetadataPublicationGuard.Check(service, names, ct, prior.Metadata, additions,
            requirePublishedAdditions: published);
    }

    /// <summary>
    /// 本計畫三組織的正式plan/apply必須明列account/contact Merge=Cascade，早於任何SDK寫入拒絕缺漏。
    /// 歷史清單的純解析／hash仍可保留null供唯讀事件重建；它不能經本計畫寫入入口部署。
    /// </summary>
    internal static void ValidateMergePolicy(SchemaDefinition definition, string organization)
    {
        if (organization is "goodshepherd20" or "construction" or "association" &&
            definition.Entities.SelectMany(entity => entity.Fields).Any(field =>
                field.Type == "lookup" && field.Target is "account" or "contact" && field.CascadeMerge != "Cascade"))
            throw new InvalidDataException("Planned account/contact lookup requires explicit Cascade merge.");
    }

    /// <summary>G4 與 G5 候選即使持有計畫，也不能進入套用或查閱稽核補正的 SDK 路徑。</summary>
    private static void RejectReadOnlyCandidateWrite(SchemaDefinition definition)
    {
        if (definition.PhaseScope is G4ProductPhase.PlatformScope or G4ProductPhase.LifecycleScope or G4ProductPhase.LifecyclePersistenceScope)
            throw new InvalidDataException("G4 phase 12 remains a read-only candidate.");
        if (definition.PhaseScope == G5ProductPhase.Option)
            throw new InvalidDataException("G5 product schema remains a read-only candidate.");
    }

    /// <summary>依已驗證定義建構純 SDK 欄位。保留實體預設與核定的單欄稽核要求，不取用服務或修改既有欄位。</summary>
    internal static AttributeMetadata Attribute(SchemaField field, bool audit, int language)
    {
        if (field.Type is "bigint" or "uniqueidentifier")
            throw new InvalidDataException("Custom BigInt and UniqueIdentifier attributes are not supported. Use a bounded Integer or String field.");

        AttributeMetadata attribute = field.Type switch
        {
            "string" => new StringAttributeMetadata { MaxLength = field.MaxLength, Format = StringFormat.Text },
            "memo" => new MemoAttributeMetadata { MaxLength = field.MaxLength, Format = StringFormat.TextArea },
            "integer" => new IntegerAttributeMetadata { MinValue = field.Minimum ?? int.MinValue, MaxValue = field.Maximum ?? int.MaxValue, Format = IntegerFormat.None },
            "boolean" => new BooleanAttributeMetadata
            {
                OptionSet = BooleanOptions(field, language)
            },
            "datetime" when field is { Behavior: "DateOnly", Format: "DateOnly" } =>
                new DateTimeAttributeMetadata { DateTimeBehavior = DateTimeBehavior.DateOnly, Format = DateTimeFormat.DateOnly },
            "datetime" when field is { Behavior: "UserLocal", Format: "DateOnly" } =>
                new DateTimeAttributeMetadata { DateTimeBehavior = DateTimeBehavior.UserLocal, Format = DateTimeFormat.DateOnly },
            "datetime" => new DateTimeAttributeMetadata { DateTimeBehavior = DateTimeBehavior.UserLocal, Format = DateTimeFormat.DateAndTime },
            "lookup" => new LookupAttributeMetadata(),
            "choice" => new PicklistAttributeMetadata { OptionSet = Options(field, language) },
            _ => throw new InvalidDataException("Unsupported schema attribute.")
        };
        attribute.SchemaName = field.LogicalName;
        attribute.DisplayName = new Label(field.DisplayName, language);
        attribute.RequiredLevel = new AttributeRequiredLevelManagedProperty(field.Required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None);
        attribute.IsSecured = field.Secured;
        attribute.IsAuditEnabled = new BooleanManagedProperty(audit || field.RequiresAudit);
        return attribute;
    }

    /// <summary>只建立固定兩值 boolean 欄位，值與標籤都來自受限 schema 候選。</summary>
    private static BooleanOptionSetMetadata BooleanOptions(SchemaField field, int language)
    {
        var falseOption = field.Options.Single(option => option.Value == 0);
        var trueOption = field.Options.Single(option => option.Value == 1);
        return new BooleanOptionSetMetadata(
            new OptionMetadata(new Label(trueOption.Label, language), trueOption.Value),
            new OptionMetadata(new Label(falseOption.Label, language), falseOption.Value));
    }

    /// <summary>只建立本欄位局部選項，不產生或修改全域OptionSet；正式數值完全沿用清單。</summary>
    private static OptionSetMetadata Options(SchemaField field, int language)
    {
        var options = new OptionSetMetadata { IsGlobal = false, OptionSetType = OptionSetType.Picklist };
        foreach (var option in field.Options) options.Options.Add(new OptionMetadata(new Label(option.Label, language), option.Value));
        return options;
    }

    /// <summary>
    /// 僅由已重驗的建立回應或合批歷史正式識別進入。工作來源缺稽核時，先用已發布來源核對
    /// 同一正式身分、目標與原設定。補開前落檔，工作來源須立即生效，發布後另由完整 wire 護欄驗收。
    /// </summary>
    private void RequireCreatedLookupAudit(SchemaPlan original, SchemaDefinition definition, SchemaSnapshot before,
        string entity, SchemaField field, Guid id, CancellationToken ct)
    {
        var name = field.LogicalName;
        var current = ReadLookup(entity, name, id, field, working: true, ct);
        var published = ReadLookup(entity, name, id, field, working: false, ct);
        if (published.IsAuditEnabled?.Value == true)
        {
            if (current.IsAuditEnabled?.Value != true) throw CreatedLookupAuditInvalid(entity, name);
            return;
        }
        RequirePublishedLookupAuditFalse(definition, original, before, entity, field, id, current, ct);
        var receipt = new { definition.ChangeOrderId, before.OrganizationId, Entity = entity, Field = name, MetadataId = id };
        _ = SchemaFiles.WriteNew(directory, $"lookup-{id:N}-before.json", new { receipt, PublishedAudit = false });
        EnableCreatedLookupAudit(entity, name, id, definition.Solution, ct);
        RequireLookupAuditTrue(entity, name, id, field, ct);
        _ = SchemaFiles.WriteNew(directory, $"lookup-{id:N}-after.json", new { receipt, PublishedAudit = true });
    }

    /// <summary>只依同一變更單的原始建立操作、原始before缺欄及goodshepherd20正式組織身分授權補開；不依賴固定CR／欄位清單。</summary>
    private bool WasCreatedByChangeOrder(SchemaPlan plan, SchemaDefinition definition, SchemaSnapshot before,
        string entity, string field, Guid? metadataId, string creationKind = "CreateLookup") =>
        target.Kind == "test" && target.Name == "goodshepherd20" && definition.Organization == "goodshepherd20" &&
        definition.OrganizationId == SchemaChangeOrderBatch.TestOrganizationId &&
        definition.ChangeOrderId is not null && before.Organization == "goodshepherd20" &&
        before.OrganizationId == SchemaChangeOrderBatch.TestOrganizationId &&
        !before.Entities.Any(table => table.Fields.Any(column => column.Id == metadataId ||
            table.LogicalName == entity && column.LogicalName == field)) &&
        plan.Operations.Any(operation => operation.Kind == creationKind && operation.Entity == entity &&
            operation.Name == field && operation.ChangeOrderId == definition.ChangeOrderId);

    /// <summary>變更單新增一般欄後，僅按本輪 CreateAttribute 正式回傳 ID 補開稽核；呼叫端只持有目前租約，其他屬性由原始計畫與 Published gate 驗證。</summary>
    private void RequireCreatedAttributeAudit(SchemaPlan original, SchemaDefinition definition, SchemaSnapshot before,
        string entity, SchemaField field, Guid id, CancellationToken ct)
    {
        if (!WasCreatedByChangeOrder(original, definition, before, entity, field.LogicalName, id, "CreateAttribute"))
            throw CreatedLookupAuditInvalid(entity, field.LogicalName);
        var current = ReadAuditAttribute(entity, field.LogicalName, id, field, working: true, ct);
        if (current.IsAuditEnabled?.Value == true) return;
        RequirePublishedCreatedFieldAuditFalse(definition, original, before, entity, field, id, ct);
        _ = SchemaFiles.WriteNew(directory, $"attribute-{id:N}-before.json", new
        {
            definition.ChangeOrderId, Entity = entity, Field = field.LogicalName, MetadataId = id, PublishedAudit = false
        });
        EnableCreatedAttributeAudit(entity, field.LogicalName, field.Type, id, definition.Solution, ct);
        if (ReadAuditAttribute(entity, field.LogicalName, id, field, working: true, ct).IsAuditEnabled?.Value != true)
            throw CreatedLookupAuditInvalid(entity, field.LogicalName);
    }

    /// <summary>原 plan／before、工作中 metadata 與 Published metadata 必須共同證明這是同一變更單剛建立且唯一差異為 Audit=false 的欄。</summary>
    private void RequirePublishedCreatedFieldAuditFalse(SchemaDefinition definition, SchemaPlan plan, SchemaSnapshot before,
        string entity, SchemaField field, Guid id, CancellationToken ct)
    {
        var contract = definition.Entities.Single(table => table.LogicalName == entity);
        var createKind = contract.IsNew && contract.PrimaryName == field.LogicalName &&
            plan.Operations.Any(operation => operation.Kind == "CreateEntity" && operation.Entity == entity)
            ? "CreateEntity" : field.Type == "lookup" ? "CreateLookup" : "CreateAttribute";
        if (!WasCreatedByChangeOrder(plan, definition, before, entity, field.LogicalName, id, createKind))
            throw CreatedLookupAuditInvalid(entity, field.LogicalName);
        var published = ReadAuditAttribute(entity, field.LogicalName, id, field, working: false, ct);
        var working = ReadAuditAttribute(entity, field.LogicalName, id, field, working: true, ct);
        if (published.IsAuditEnabled?.Value != false || working.IsAuditEnabled?.Value != false)
            throw CreatedLookupAuditInvalid(entity, field.LogicalName);
    }

    /// <summary>以正式欄位 ID 再讀工作與 Published 兩側，要求稽核補開已生效且欄位具名／型別未漂移。</summary>
    private void RequireCreatedFieldAuditTrue(string entity, string fieldName, Guid id, SchemaField field, CancellationToken ct)
    {
        if (ReadAuditAttribute(entity, fieldName, id, field, working: true, ct).IsAuditEnabled?.Value != true ||
            ReadAuditAttribute(entity, fieldName, id, field, working: false, ct).IsAuditEnabled?.Value != true)
            throw CreatedLookupAuditInvalid(entity, fieldName);
    }

    /// <summary>精確讀取支援欄型並確認欄位身份、安全、必填與稽核 metadata；其餘型別屬性仍由完整 schema projection 比對。</summary>
    private AttributeMetadata ReadAuditAttribute(string entity, string fieldName, Guid id, SchemaField field, bool working, CancellationToken ct)
    {
        var value = Execute<RetrieveAttributeResponse>(new RetrieveAttributeRequest
        {
            EntityLogicalName = entity, LogicalName = fieldName, RetrieveAsIfPublished = working
        }, ct).AttributeMetadata;
        var requiredLevel = field.Required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None;
        var correctType = field.Type switch
        {
            "string" => value is StringAttributeMetadata text && text.MaxLength == field.MaxLength,
            "memo" => value is MemoAttributeMetadata memo && memo.MaxLength == field.MaxLength,
            "integer" => value is IntegerAttributeMetadata,
            "boolean" => value is BooleanAttributeMetadata,
            "datetime" => value is DateTimeAttributeMetadata,
            "lookup" => value is LookupAttributeMetadata lookup && lookup.Targets is [var destination] && destination == field.Target,
            "choice" => value is PicklistAttributeMetadata,
            _ => false
        };
        if (!correctType || value.MetadataId != id || value.LogicalName != fieldName || value.IsManaged != false ||
            value.IsSecured != field.Secured || value.RequiredLevel?.Value != requiredLevel ||
            value.IsAuditEnabled?.Value is not bool)
            throw CreatedLookupAuditInvalid(entity, fieldName);
        return value;
    }

    /// <summary>把已驗證欄型映射到其SDK metadata 子類，request僅設定身份及IsAuditEnabled，不攜帶其他可變屬性。</summary>
    private void EnableCreatedAttributeAudit(string entity, string field, string type, Guid id, string solution, CancellationToken ct)
    {
        AttributeMetadata attribute = type switch
        {
            "string" => new StringAttributeMetadata(),
            "memo" => new MemoAttributeMetadata(),
            "integer" => new IntegerAttributeMetadata(),
            "boolean" => new BooleanAttributeMetadata(),
            "datetime" => new DateTimeAttributeMetadata(),
            "lookup" => new LookupAttributeMetadata(),
            "choice" => new PicklistAttributeMetadata(),
            _ => throw new InvalidDataException("Unsupported created attribute audit type.")
        };
        attribute.MetadataId = RequireId(id);
        attribute.LogicalName = field;
        attribute.IsAuditEnabled = new BooleanManagedProperty(true);
        _ = Execute<UpdateAttributeResponse>(new UpdateAttributeRequest
        {
            EntityName = entity, SolutionUniqueName = solution, Attribute = attribute
        }, ct);
    }

    /// <summary>核對工作中與Published兩份原始Lookup形狀，僅允許Published稽核值由false轉true。</summary>
    private void RequirePublishedLookupAuditFalse(SchemaDefinition definition, SchemaPlan plan, SchemaSnapshot before,
        string entity, SchemaField field, Guid id, LookupAttributeMetadata currentField, CancellationToken ct)
    {
        if (!WasCreatedByChangeOrder(plan, definition, before, entity, field.LogicalName, id) ||
            currentField.MetadataId != id || currentField.LogicalName != field.LogicalName ||
            currentField.IsManaged != false || currentField.IsSecured != field.Secured ||
            currentField.RequiredLevel?.Value != (field.Required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None) ||
            currentField.Targets is not [var destination] || destination != field.Target)
            throw CreatedLookupAuditInvalid(entity, field.LogicalName);
        var published = ReadLookup(entity, field.LogicalName, id, field, working: false, ct);
        if (published.IsAuditEnabled?.Value != false) throw CreatedLookupAuditInvalid(entity, field.LogicalName);
    }

    /// <summary>以SDK精確讀回正式metadata ID、欄型、目標、安全、RequiredLevel與稽核屬性，避免把欄名相同的其他欄當成本次產物。</summary>
    private LookupAttributeMetadata ReadLookup(string entity, string fieldName, Guid id, SchemaField field, bool working, CancellationToken ct)
    {
        var value = Execute<RetrieveAttributeResponse>(new RetrieveAttributeRequest
        {
            EntityLogicalName = entity, LogicalName = fieldName, RetrieveAsIfPublished = working
        }, ct).AttributeMetadata;
        var requiredLevel = field.Required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None;
        if (value is not LookupAttributeMetadata lookup || lookup.MetadataId != id || lookup.LogicalName != fieldName ||
            lookup.Targets is not [var destination] || destination != field.Target || lookup.IsManaged != false ||
            lookup.IsSecured != field.Secured || lookup.RequiredLevel?.Value != requiredLevel ||
            lookup.IsAuditEnabled?.Value is not bool)
            throw CreatedLookupAuditInvalid(entity, fieldName);
        return lookup;
    }

    /// <summary>重新讀取工作與Published metadata，要求本次Lookup的兩個投影都明確為稽核開啟。</summary>
    private void RequireLookupAuditTrue(string entity, string fieldName, Guid id, SchemaField field, CancellationToken ct)
    {
        if (ReadLookup(entity, fieldName, id, field, working: true, ct).IsAuditEnabled?.Value != true ||
            ReadLookup(entity, fieldName, id, field, working: false, ct).IsAuditEnabled?.Value != true)
            throw CreatedLookupAuditInvalid(entity, fieldName);
    }

    /// <summary>以穩定錯誤類型拒絕任何證據或schema形狀不一致，不把欄位內容或敏感資料帶入診斷。</summary>
    private static InvalidDataException CreatedLookupAuditInvalid(string entity, string field) =>
        new("Created lookup audit evidence mismatch: " + entity + "." + field);

    /// <summary>D3659.1可能忽略CreateOneToMany的Lookup稽核旗標；只對本次Create剛取得的正式ID啟用稽核。僅傳身份與IsAuditEnabled，不改型別／安全／日期或既有欄位。</summary>
    private void EnableCreatedLookupAudit(string entity, string field, Guid id, string solution, CancellationToken cancellationToken)
    {
        _ = Execute<UpdateAttributeResponse>(new UpdateAttributeRequest
        {
            EntityName = entity, SolutionUniqueName = solution,
            Attribute = new LookupAttributeMetadata { MetadataId = RequireId(id), LogicalName = field, IsAuditEnabled = new BooleanManagedProperty(true) }
        }, cancellationToken);
    }

    /// <summary>
    /// 僅在批次直接 SDK 寫入且服務明確拒絕該請求時續做其他元件。輸送中斷、SQL 錯誤、
    /// 內層或未知錯誤與可能部分成功的後續檢查均保留原錯並停止交給原流程處理。
    /// </summary>
    private T? ExecuteOperation<T>(SchemaOperation operation, SchemaBatchFailures? failures, OrganizationRequest request,
        CancellationToken ct) where T : OrganizationResponse
    {
        if (failures is null) return Execute<T>(request, ct);
        ct.ThrowIfCancellationRequested();
        OrganizationResponse response;
        try
        {
            response = service.Execute(request);
        }
        catch (Exception exception)
        {
            var canContinue = !ct.IsCancellationRequested &&
                exception is FaultException<OrganizationServiceFault> { Detail: { InnerFault: null } fault } &&
                IsDefinitiveChangeOrderRejection(request, fault.ErrorCode);
            failures.Record(operation, request, exception, reportImmediately: canContinue);
            if (canContinue) return null;
            throw;
        }
        ct.ThrowIfCancellationRequested();
        return response as T ?? throw new InvalidDataException("Schema write returned an unexpected response.");
    }

    /// <summary>
    /// 使用固定 SDK 訊息與明確定義拒絕錯誤碼，不依錯誤翻譯、文字片段或呼叫者任意旗標推定可續作。
    /// </summary>
    internal static bool IsDefinitiveChangeOrderRejection(OrganizationRequest request, int errorCode) =>
        (request, unchecked((uint)errorCode)) switch
        {
            (CreateEntityRequest, 0x8004421C) => true, // EntityCountLimitExceeded
            (CreateAttributeRequest or CreateOneToManyRequest, 0x80044331 or 0x80044341) => true, // InvalidAttributeType / InvalidAttributeTypeBit
            (CreateEntityKeyRequest, 0x80060890 or 0x80060898 or 0x800608AD) => true, // 鍵欄型不支援、鍵數或欄數超出定義限制
            _ => false
        };

    /// <summary>每次寫入前後核對caller取消與強型別回應，保留SDK原故障，不作假成功或catch後靜默繼續。</summary>
    private T Execute<T>(OrganizationRequest request, CancellationToken cancellationToken) where T : OrganizationResponse
    {
        cancellationToken.ThrowIfCancellationRequested();
        OrganizationResponse response;
        try
        {
            response = service.Execute(request);
        }
        catch (Exception exception)
        {
            try { failedRequestObserver?.Invoke(request, exception); }
            catch (Exception evidenceFailure)
            {
                throw new AggregateException("Schema apply failed and its failure evidence could not be saved.", exception, evidenceFailure);
            }
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return response as T ?? throw new InvalidDataException("Schema write returned an unexpected response.");
    }
    /// <summary>所有新元件只能使用SDK正式ID，不能捏造Guid或用操作token代替資料庫身份。</summary>
    private static Guid RequireId(Guid value) => value != Guid.Empty ? value : throw new InvalidDataException("Schema write returned no stable identity.");
}
