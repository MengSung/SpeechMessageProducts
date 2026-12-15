/*
 * 檔案整體說明
 *
 * 目的與定位：本檔是無I/O的結構差異與完整性核心，依正式SchemaDefinition的ActivePhase及一份完整server快照建立只新增計畫。
 * 主要功能：核對唯一組織、solution未受管理、publisher前綴、既有新表ownership/audit/concurrency，以及目前作用階段內欄位與索引的完整功能約束。
 * 合批局部選項只在兩張核定清冊允許補缺，須保有原值、稽核及既有欄位身分。
 * 局部choice只補缺值，server多餘選項保留、既有標籤不改；其他型別與安全約束仍逐項核對。
 * 所有衝突先停止整份候選；不得產生Update/Delete、改欄位型別、關閉安全或用新欄位掩蓋既有衝突。
 * 流程與輸出：新增依publisher→solution→所有表→一般欄→lookup→key排序，最後列需要加入solution的正式元件；獨立列出尚未Active的key。
 * 元件包含只承認精確正式ID的顯式列，或同表根明確Include Subcomponents；未知與外殼不得掩蓋缺漏，功能約束仍完整核對。
 * 以schema hash及包含server組織ID的metadata fingerprint建立plan hash；ValidatePlan重算即時完整預期，任何範圍、操作或定義漂移都拒絕。
 * 隔離與生命週期：只使用本次方法區域集合，不讀系統時鐘、不連SDK、不存credential／request、不持有背景工作或跨命令結果。
 * 重要限制：傳入快照必須由完整只讀投影取得；值物件、plan hash與白名單alias都不取代server授權、寫鎖或實機備份。
 * goodshepherd20 的兩張複製表另綁 F0 已觀察的正式組織及 metadata ID／owner，缺表或漂移拒絕；
 * 只保留既有不可變 owner，不重建、不改 owner，新組織仍依 UserOwned 建立；所有其他功能約束維持精確比對。
 * G2 補鍵前計畫須有原 solution。完整產品批次另檢查核定的複本 GUID、六個待建鍵欄與查閱目標。
 * CX-017 鎖定測試複本的正式中繼資料與只新增元件，既有 Contact 等值比對另要求新欄明確開啟稽核。
 * 純規劃允許比對固定歷史指紋及兩種核實原件的取樣子投影，不能由此取得目前寫入資格。
 * G3 單次續作先重播原取樣完成收據及雙來源，另產生供規劃審閱的剩餘工作與未驗 UI 定義。
 * G3 實測欄觀察另保留原未完成狀態。當輪證據在原件核對後須再驗相同完整雙來源與五表 UI，才輸出可審閱剩餘計畫。
 * CX-034 的唯讀及合批規劃都要求原帳戶雙鍵與並行能力，合批另核固定來源。
 * CR-A-012 另以專用 scope 驗 goodshepherd20 的 G3-4 baseline，並逐項拒絕未列欄鍵、更新或刪除操作；其同表 new_eventkind 只容許 CR-A-016 明列的三個已發布額外值，不把它們算入 CR-A-012 新增計畫。
 * 固定續作須重驗原件與本輪雙來源後才重算剩餘計畫，普通 CLI 的依據及守門保持獨立。
 * G5 問卷候選只針對同一測試複本與既有 G3/G4 先決條件，會拒絕匿名資料或其反向查閱漂移。
 * CR-A-015 lifecycle-persistence phase 將 String(19) 世代僅限於固定 goodshepherd20 候選，並把計畫操作限於 account 世代欄與五張旁表的新增／納入。
 * 維護驗證：SchemaPlannerTests逐一注入型別、長度、日期、安全、owner、audit、concurrency、key與managed衝突，並驗零差異、竄改與pending狀態。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>不含SDK或I/O的完整結構規劃；先檢查全部衝突再回傳候選，絕不產生Update/Delete來修補既有組織。</summary>
internal static class SchemaPlanner
{
    /// <summary>保留舊純planner簽章；只使用repo核定catalog，不以任意snapshot名稱擴權。</summary>
    internal static SchemaPlan Create(SchemaDefinition definition, SchemaSnapshot snapshot, DateTimeOffset createdUtc) =>
        Create(definition, snapshot, createdUtc, OrganizationCatalog.LoadDefault());
    /// <summary>舊驗證入口以同一repo白名單重算，不改歷史hash格式。</summary>
    internal static void ValidatePlan(SchemaPlan plan, SchemaDefinition definition, SchemaSnapshot snapshot) =>
        ValidatePlan(plan, definition, snapshot, OrganizationCatalog.LoadDefault());

    /// <summary>將已授權組織snapshot與正式schema作完整比較，產生依賴順序穩定的純新增計畫。</summary>
    /// <param name="definition">已完整驗證的SSOT定義。</param><param name="snapshot">本次server完整投影，不得代以其他組織。</param>
    /// <param name="createdUtc">Host提供明確UTC時刻，純函式不讀取系統時鐘。</param>
    /// <param name="catalog">命令區域完整驗證的核定組織清單，不含secret。</param>
    /// <returns>只含新增／加入solution及pending key的完整候選。</returns>
    internal static SchemaPlan Create(SchemaDefinition definition, SchemaSnapshot snapshot, DateTimeOffset createdUtc, OrganizationCatalog catalog) =>
        CreateCore(definition, snapshot, createdUtc, catalog, afterVerifiedG3Sample: false);

    /// <summary>
    /// 合批規劃的每張清冊只對同一份方法區域快照重算差異。共用已由呼叫端針對該快照計算的 SHA，
    /// 避免多單各自序列化完整中繼資料；所有對外計畫仍整份重算。
    /// </summary>
    internal static SchemaPlan CreateChangeOrderSource(SchemaDefinition definition, SchemaSnapshot snapshot,
        DateTimeOffset createdUtc, OrganizationCatalog catalog, string fingerprint)
    {
        SchemaAddOnlyScope.RequireDefinition(definition);
        return CreateCore(definition, snapshot, createdUtc, catalog, afterVerifiedG3Sample: false, fingerprint, batchSource: true);
    }

    /// <summary>
    /// 僅供離線審閱的剩餘結構及 UI 定義。原本取樣欄僅於工作來源存在時明確保留狀態，
    /// 所有檢視仍待新一輪 SDK 取證，此型別不能用於一般 CLI apply。
    /// </summary>
    internal sealed record G3RemainingPlan(SchemaPlan MetadataPlan, IReadOnlyList<SchemaView> PendingViews,
        Guid SampleOperationId, Guid SampleTableId, Guid SamplePrimaryId, Guid SampleColumnId, string SampleJournalSha256,
        bool PublishedContainsSampleColumn);

    /// <summary>
    /// 重播固定建表事件的原始審閱與完成欄回應，只在當前雙來源與欄後收據精確吻合時規劃。
    /// trustedJournalSha256 必須由呼叫端取自獨立保全的成功收據；這一層沒有連線、套用或發布入口。
    /// </summary>
    internal static G3RemainingPlan CreateG3Remaining(string repositoryRoot, G3SamplingRecovery.Approved original, Flow.Journal checkpoint,
        string trustedJournalSha256, Flow.Readback capturedColumn, Flow.Readback current, DateTimeOffset createdUtc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tableId = new Guid("cc628228-6bf1-f111-8cd3-00155d007916");
        var primaryId = new Guid("cd628228-6bf1-f111-8cd3-00155d007916");
        var operationId = new Guid("5bbd7278-477a-4bc0-a4c7-9182bae879e7");
        if (original.Plan.Sha256 != G3SamplingRecovery.PlanSha256 ||
            checkpoint.Before.OperationId != operationId ||
            checkpoint.Table is not { } completedTable || completedTable.EntityId != tableId || completedTable.PrimaryId != primaryId ||
            checkpoint.ColumnStatus != Flow.Status.Captured || checkpoint.Column is not { } column || column.Id == Guid.Empty ||
            SchemaFiles.HashValue(checkpoint) != trustedJournalSha256)
            throw InvalidG3Remaining();

        // 不能信任僅有相同工單或日期型別名稱。重驗釘選實測表、欄後未漂移的原生註冊以及完整新欄原子樹。
        G3SamplingRecovery.RequireCurrent(original.ObservedTable, ct);
        var verified = G3SamplingRecovery.VerifyColumn(repositoryRoot, original, capturedColumn, column.Id, ct);
        if (verified != checkpoint ||
            current.Published.Wire.CapturedBytes != capturedColumn.Published.Wire.CapturedBytes ||
            current.Working.Wire.CapturedBytes != capturedColumn.Working.Wire.CapturedBytes ||
            Flow.Fingerprint(current, ct) != Flow.Fingerprint(capturedColumn, ct))
            throw InvalidG3Remaining();

        var (remaining, pendingViews) = BuildG3Remaining(repositoryRoot, original, current.Working.Metadata, tableId, createdUtc);
        var published = current.Published.Metadata.Entities.Single(item => item.Id == tableId);
        return new(remaining, pendingViews, operationId, tableId, primaryId, column.Id,
            trustedJournalSha256, published.Fields.Any(field => field.Id == column.Id));
    }

    /// <summary>從正式的未完成取樣回應重播的審閱結果。沒有成功收據或可執行的 UI 計畫。</summary>
    internal sealed record G3ObservedRemainingPlan(SchemaPlan MetadataPlan, IReadOnlyList<SchemaView> PendingViews,
        Guid SampleOperationId, Guid SampleTableId, Guid SamplePrimaryId, Guid SampleColumnId,
        string UiSha256, bool HasCompletedWriteCheckpoint)
    {
        /// <summary>只有獨立的當輪雙來源與 UI 通過才附上摘要，純歷史離線命令省略此欄。</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public G3SamplingRecovery.CurrentObservationHashes? CurrentReadback { get; init; }
    }

    /// <summary>先重驗已釘選的欄證據，唯讀列出歷史觀察時尚缺的 371 筆。呼叫端不得拿來套用或宣稱原命令成功。</summary>
    internal static G3ObservedRemainingPlan CreateG3ObservedRemaining(string repositoryRoot, string evidenceDirectory,
        DateTimeOffset createdUtc, CancellationToken ct)
    {
        var evidence = G3SamplingRecovery.ReadColumnObservation(repositoryRoot, evidenceDirectory, ct);
        return CreateG3ObservationPlan(repositoryRoot, evidence, evidence.Observed.Working.Metadata, createdUtc);
    }

    /// <summary>核對這一輪取得的三組完整來源後，僅依當前結構規劃，不轉換原未完成狀態。</summary>
    internal static G3ObservedRemainingPlan CreateG3CurrentObservedRemaining(string repositoryRoot, G3SamplingRecovery.ColumnObservation evidence,
        G3SamplingSdk.CurrentObservation current, DateTimeOffset createdUtc, CancellationToken ct)
    {
        var hashes = G3SamplingRecovery.RequireCurrentObservation(evidence, current, ct);
        return CreateG3ObservationPlan(repositoryRoot, evidence, current.Metadata.Working.Metadata, createdUtc) with
        {
            CurrentReadback = hashes
        };
    }

    /// <summary>原件審閱與當輪重驗共用精確剩餘計畫輸出；UI 定義仍列待後續驗收。</summary>
    private static G3ObservedRemainingPlan CreateG3ObservationPlan(string repositoryRoot, G3SamplingRecovery.ColumnObservation evidence,
        SchemaSnapshot metadata, DateTimeOffset createdUtc)
    {
        var original = evidence.Approval;
        var table = original.Journal.Table ?? throw InvalidG3Remaining();
        var (remaining, pendingViews) = BuildG3Remaining(repositoryRoot, original, metadata, table.EntityId, createdUtc);
        return new(remaining, pendingViews, original.Journal.Before.OperationId, table.EntityId, table.PrimaryId, evidence.ColumnId,
            evidence.UiSha256, HasCompletedWriteCheckpoint: false);
    }

    /// <summary>純規劃原計畫的精確剩餘作業，呼叫端先完成各自證據驗證，UI 尚須另行核對。</summary>
    private static (SchemaPlan MetadataPlan, IReadOnlyList<SchemaView> PendingViews) BuildG3Remaining(string repositoryRoot,
        G3SamplingRecovery.Approved original, SchemaSnapshot metadata, Guid tableId, DateTimeOffset createdUtc)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(repositoryRoot);
        ValidatePlan(original.Plan, definition, original.Before.Working.Metadata);
        if (metadata.Entities.Where(item => G3ProductPhase.IsNewTable(item.LogicalName)).SingleOrDefault() is not { } sample ||
            sample.LogicalName != G3DateOnlySampling.Table || sample.Id != tableId)
            throw InvalidG3Remaining();

        var remaining = CreateCore(definition, metadata, createdUtc, OrganizationCatalog.LoadDefault(), afterVerifiedG3Sample: true, sampleSource: original.Plan);
        var originalRemaining = original.Plan.Operations.Where(operation => !SatisfiedByG3Sample(operation));
        if (remaining.PendingKeys.Count != 0 ||
            !remaining.Operations.OrderBy(OperationIdentity, StringComparer.Ordinal).SequenceEqual(originalRemaining.OrderBy(OperationIdentity, StringComparer.Ordinal)) ||
            original.Plan.Ui is not { Views.Count: 6 } originalUi ||
            originalUi.Views.Any(view => view.Id != Guid.Empty || !view.NeedsWrite || view.Included) ||
            originalUi.Forms?.Count > 0)
            throw InvalidG3Remaining();

        return (remaining, Array.AsReadOnly(definition.Views.ToArray()));
    }

    /// <summary>
    /// 對已逐項核對的行事曆取證讀回重新規劃。只允許原日期樣本和本次行事曆表兩個正式身分，
    /// 輸出仍供取證及續作審查，普通 Apply 與 UI 守門不會從此純值自動取得新授權。
    /// </summary>
    internal static SchemaPlan ReplanAfterG3CalendarSampling(SchemaDefinition definition, SchemaPlan original,
        SchemaSnapshot snapshot, Guid originalTableId, Guid calendarTableId, bool columnCaptured,
        OrganizationCatalog catalog, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var observed = snapshot.Entities.Where(entity => G3ProductPhase.IsNewTable(entity.LogicalName)).ToArray();
        if (definition.PhaseScope != G3ProductPhase.Option ||
            snapshot.OrganizationId != original.OrganizationId || snapshot.Organization != original.Organization ||
            observed.Length != 2 || originalTableId == Guid.Empty || calendarTableId == Guid.Empty ||
            originalTableId == calendarTableId ||
            !observed.Any(row => row.LogicalName == G3DateOnlySampling.Table && row.Id == originalTableId) ||
            !observed.Any(row => row.LogicalName == G3CalendarSamplingPlan.Table && row.Id == calendarTableId))
            throw InvalidG3Remaining();
        var root = snapshot.Components.SingleOrDefault(component => component.Type == 1 && component.ObjectId == calendarTableId)
            ?? throw InvalidG3Remaining();
        var expected = G3CalendarSamplingPlan.ExpectedRemaining(original, calendarTableId, root, columnCaptured);
        var actual = CreateCore(definition, snapshot, original.CreatedUtc, catalog, afterVerifiedG3Sample: true, sampleSource: original);
        if (actual.SchemaHash != original.SchemaHash || actual.PendingKeys.Count != 0 ||
            !actual.Operations.SequenceEqual(expected))
            throw InvalidG3Remaining();
        ct.ThrowIfCancellationRequested();
        return actual;
    }

    /// <summary>唯有原表、原主欄與本輪日期欄的方案根及身分已獲核對，不刪除任何其他元件的計畫工作。</summary>
    private static bool SatisfiedByG3Sample(SchemaOperation operation) => operation.Entity == G3DateOnlySampling.Table &&
        (operation is { Kind: "CreateEntity", Name: "new_name" } or
            { Kind: "IncludeEntity", Name: G3DateOnlySampling.Table } or
            { Kind: "IncludeAttribute", Name: "new_name" } or
            { Kind: "IncludeAttribute" or "CreateAttribute", Name: G3DateOnlySampling.Column });

    /// <summary>比較原計畫剩餘操作的正式身分，個別計畫的依賴順序仍由普通規劃器產生。</summary>
    private static string OperationIdentity(SchemaOperation operation) => operation.Kind + ":" + operation.Entity + ":" + operation.Name;

    /// <summary>只顯示剩餘規劃拒絕，不傳回未核定的欄值、SDK 回應或環境資訊。</summary>
    private static InvalidDataException InvalidG3Remaining() => new("G3 remaining planning requires the completed original sample and unchanged readbacks.");

    /// <summary>共用差分仍完整驗 schema 與正式元件。單次取樣接點另逐筆證明剩餘操作與原計畫相同。</summary>
    private static SchemaPlan CreateCore(SchemaDefinition definition, SchemaSnapshot snapshot, DateTimeOffset createdUtc,
        OrganizationCatalog catalog, bool afterVerifiedG3Sample, string? fingerprint = null, SchemaPlan? sampleSource = null, bool batchSource = false)
    {
        SchemaFiles.Validate(definition);
        ArgumentNullException.ThrowIfNull(snapshot);
        _ = catalog.Get(snapshot.Organization);
        if (definition.PhaseScope == SchemaAddOnlyScope.Option &&
            (definition.Organization != snapshot.Organization || definition.OrganizationId != snapshot.OrganizationId))
            throw new InvalidDataException("Change-order scope does not match the current organization identity.");
        if (definition.PhaseScope == G2KeyColumnPhase.Option &&
            (snapshot.Organization != G2KeyColumnPhase.Organization || snapshot.Solutions.Count != 1))
            throw new InvalidDataException("G2 key columns require the goodshepherd20 solution baseline.");
        if (definition.PhaseScope == G2ProductPhase.Option) G2ProductPhase.RequireBaseline(snapshot);
        if (definition.PhaseScope == F12ReservationSchema.Option || definition.ChangeOrderId == F12ReservationSchema.Source)
            F12ReservationSchema.RequireBaseline(snapshot);
        if (definition.PhaseScope == G3ProductPhase.Option) G3ProductPhase.RequirePlanningBaseline(snapshot, sampleSource);
        if (definition.PhaseScope == G3VenueBookingChangeOrder.Scope)
            G3VenueBookingChangeOrder.RequireBaseline(definition, snapshot);
        if (definition.PhaseScope == G3LeaveChangeOrder.Scope)
            G3LeaveChangeOrder.RequireBaseline(definition, snapshot);
        if (definition.PhaseScope is G4ProductPhase.PlatformScope or G4ProductPhase.LifecycleScope or G4ProductPhase.LifecyclePersistenceScope)
            G4ProductPhase.RequireBaseline(definition, snapshot);
        if (definition.PhaseScope == G5ProductPhase.Option) G5ProductPhase.RequireBaseline(snapshot);
        if (definition.PhaseScope == G1SecondBatch.TrialStageOption) G1SecondBatch.RequireTrialStageBaseline(snapshot);
        if (definition.PhaseScope == G1BindingInvitePhase.Option) G1BindingInvitePhase.RequireBaseline(snapshot);
        if (createdUtc.Offset != TimeSpan.Zero || snapshot.OrganizationId == Guid.Empty
            || snapshot.LanguageCode <= 0 || snapshot.Entities.Count > 4096)
            throw new InvalidDataException("Schema plan scope or UTC time is invalid.");
        var operations = new List<SchemaOperation>();
        var includes = new List<SchemaOperation>();
        var pending = new List<string>();
        var retainedOwnership = ValidateExistingOwnership(definition, snapshot);
        var solution = snapshot.Solutions.SingleOrDefault();
        if (solution is not null && (solution.Name != definition.Solution || solution.Managed)) Conflict("solution");
        var publisher = solution is not null ? snapshot.Publishers.SingleOrDefault(item => item.Id == solution.PublisherId)
            : snapshot.Publishers.SingleOrDefault(item => item.Name == definition.Publisher);
        if (solution is not null && publisher is null || publisher is not null && publisher.Prefix != definition.Prefix) Conflict("publisher");
        // prefix不是publisher正式身份：多個舊publisher可合法共用new。
        // 沒有本產品solution或清單指定名稱時，只規劃建立自己的publisher，不猜選任一舊產品發行者。
        if (publisher is null) operations.Add(new SchemaOperation("CreatePublisher", "publisher", definition.Publisher, Guid.Empty));
        if (solution is null) operations.Add(new SchemaOperation("CreateSolution", "solution", definition.Solution, Guid.Empty));
        var components = snapshot.Components.Select(item => (item.Type, item.ObjectId)).ToHashSet();
        if (components.Count != snapshot.Components.Count) Conflict("duplicate component identity");
        var entities = snapshot.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        if (definition.PhaseScope == SchemaAddOnlyScope.Option)
        {
            var newTables = definition.Entities.Where(entity => entity.IsNew)
                .Select(entity => entity.LogicalName).ToHashSet(StringComparer.Ordinal);
            foreach (var field in definition.Entities.SelectMany(entity => entity.Fields).Where(field => field.Type == "lookup"))
                if (!entities.ContainsKey(field.Target) && !newTables.Contains(field.Target))
                    Conflict(field.LogicalName + " lookup target");
        }
        foreach (var expected in definition.Entities)
        {
            entities.TryGetValue(expected.LogicalName, out var existing);
            if (existing is null)
            {
                if (!expected.IsNew) Conflict(expected.LogicalName);
                operations.Add(new SchemaOperation("CreateEntity", expected.LogicalName, expected.PrimaryName, Guid.Empty));
            }
            else if (expected.IsNew && !MatchesTable(expected, existing,
                retainedOwnership?.Any(item => item.Entity == expected.LogicalName && item.MetadataId == existing.Id) == true))
                Conflict(expected.LogicalName);
            if (existing is null || !components.Contains((1, existing.Id)))
                includes.Add(new SchemaOperation("IncludeEntity", expected.LogicalName, expected.LogicalName, existing?.Id ?? Guid.Empty));
            // D365新表根元件可包含所有子元件而沒有逐筆solutioncomponent列。
            // 只接受同一正式entity ID、確為根且官方值0；未知／不包含／僅外殼均仍要求精確子元件身份。
            var includesChildren = existing is not null && snapshot.Components.Any(component =>
                component.Type == 1 && component.ObjectId == existing.Id && component.RootBehavior == 0 && component.RootId is null);
            foreach (var field in expected.Fields.Where(field => field.Phase <= definition.ActivePhase))
            {
                var actual = existing?.Fields.SingleOrDefault(item => item.LogicalName == field.LogicalName);
                var expandChoice = BatchChoiceExpansion.IsTarget(definition, expected.LogicalName, field.LogicalName);
                if (expandChoice)
                {
                    if (!batchSource) Conflict("local choice expansion requires the change-order batch");
                    BatchChoiceExpansion.RequireBaseline(snapshot, existing, field, actual);
                }
                if (actual is null)
                {
                    if (existing is not null || field.LogicalName != expected.PrimaryName)
                        operations.Add(new SchemaOperation(field.Type == "lookup" ? "CreateLookup" : "CreateAttribute", expected.LogicalName, field.LogicalName, Guid.Empty));
                }
                else
                {
                    if (!Matches(field, actual, expected.IsNew && expected.Audit)) Conflict(expected.LogicalName + "." + field.LogicalName);
                    if (field.Type == "choice" &&
                        (definition.PhaseScope == SchemaAddOnlyScope.Option || definition.PhaseScope == G3LeaveChangeOrder.Scope) &&
                        !expandChoice && !MatchesLocalChoices(field, actual) &&
                        !G3LeaveChangeOrder.MatchesPublishedEventKindExpansion(expected, field, actual))
                        Conflict(expected.LogicalName + "." + field.LogicalName + " choice values");
                    if (field.Type == "choice")
                        foreach (var option in field.Options.Where(option => !actual.Options.Contains(option.Value)))
                        {
                            if (actual.ChoiceIsGlobal != false) Conflict(expected.LogicalName + "." + field.LogicalName + " choice scope");
                            operations.Add(new SchemaOperation("AddOptionValue", expected.LogicalName, field.LogicalName, actual.Id)
                            { OptionValue = option.Value, OptionLabel = option.Label });
                        }
                }
                if (actual is null || !includesChildren && !components.Contains((2, actual.Id)))
                    includes.Add(new SchemaOperation("IncludeAttribute", expected.LogicalName, field.LogicalName, actual?.Id ?? Guid.Empty));
            }
            foreach (var key in expected.Keys)
            {
                var actual = existing?.Keys.SingleOrDefault(item => item.LogicalName == key.LogicalName);
                if (actual is null)
                    operations.Add(new SchemaOperation("CreateKey", expected.LogicalName, key.LogicalName, Guid.Empty));
                else
                {
                    // 複合唯一鍵的語意是完整欄位集合；D3659.1會重排回應順序。排序後仍精確比較數量與每個名稱，缺欄／重複／替換不會通過。
                    if (!MatchesKey(key, actual) || actual.Status is not ("Active" or "Pending" or "InProgress"))
                        Conflict(expected.LogicalName + "." + key.LogicalName);
                    if (actual.Status != "Active") pending.Add(expected.LogicalName + "." + key.LogicalName);
                }
                if (actual is null || !includesChildren && !components.Contains((14, actual.Id)))
                    includes.Add(new SchemaOperation("IncludeKey", expected.LogicalName, key.LogicalName, actual?.Id ?? Guid.Empty));
            }
        }
        // 建立順序必須先所有表，再一般欄／lookup／key，最後納入solution；不靠JSON列順序碰巧滿足lookup依賴。
        var ordered = operations.OrderBy(operation => Order(operation.Kind)).Concat(includes)
            .Select(operation => definition.ChangeOrderId is null
                ? operation
                : operation with { ChangeOrderId = definition.ChangeOrderId })
            .ToArray();
        var plan = new SchemaPlan
        {
            OrganizationId = snapshot.OrganizationId, PublisherId = publisher?.Id ?? Guid.Empty, Organization = snapshot.Organization, CreatedUtc = createdUtc,
            Fingerprint = fingerprint ?? SchemaFiles.HashValue(snapshot), SchemaHash = SchemaFiles.Hash(definition),
            Operations = Array.AsReadOnly(ordered), PendingKeys = Array.AsReadOnly(pending.ToArray()),
            RetainedOwnership = retainedOwnership
        };
        if (definition.PhaseScope == G1BindingInvitePhase.Option) G1BindingInvitePhase.RequireAdditions(plan);
        if (definition.PhaseScope == F12ReservationSchema.Option || definition.ChangeOrderId == F12ReservationSchema.Source)
            F12ReservationSchema.RequireAdditions(plan);
        if (definition.PhaseScope == G3ProductPhase.Option && !afterVerifiedG3Sample) G3ProductPhase.RequireAddOnly(plan, snapshot);
        if (definition.PhaseScope == G3VenueBookingChangeOrder.Scope)
            G3VenueBookingChangeOrder.RequireOnlyAdditions(plan, snapshot, definition);
        if (definition.PhaseScope == G3LeaveChangeOrder.Scope)
            G3LeaveChangeOrder.RequireOnlyAdditions(plan, snapshot, definition);
        if (definition.PhaseScope == G4ProductPhase.LifecycleScope) G4ProductPhase.RequireLifecycleOperations(plan);
        if (definition.PhaseScope == G4ProductPhase.LifecyclePersistenceScope)
            G4ProductPhase.RequireLifecyclePersistencePlan(plan, snapshot, definition);
        return plan with { Sha256 = SchemaFiles.HashValue(plan) };
    }

    /// <summary>
    /// 精確沿用 F0 唯讀盤點的不可變 owner。只接受 goodshepherd20 的既定正式組織 ID，
    /// 並對每個已宣告候選逐一驗正式 metadata ID 與原 OrganizationOwned；表不存在也必須拒絕，
    /// 不能藉基線建立 OrganizationOwned 租戶表。新建定義仍須為 UserOwned，其他組織完全不套用。
    /// 結果只有本次命令的純值，無來源 snapshot、SDK、秘密或跨命令可變狀態參照。
    /// </summary>
    private static System.Collections.ObjectModel.ReadOnlyCollection<SchemaRetainedOwnership>? ValidateExistingOwnership(
        SchemaDefinition definition, SchemaSnapshot snapshot)
    {
        if (snapshot.Organization != "goodshepherd20") return null;
        var retained = new List<SchemaRetainedOwnership>();
        foreach (var baseline in new[]
        {
            new SchemaRetainedOwnership("new_localizedtext",
                Guid.Parse("f417a3e7-d3d9-f111-8cca-00155d007916"), "OrganizationOwned"),
            new SchemaRetainedOwnership("new_offeringcategory",
                Guid.Parse("8407cdf5-d3d9-f111-8cca-00155d007916"), "OrganizationOwned")
        })
        {
            var expected = definition.Entities.SingleOrDefault(entity => entity.LogicalName == baseline.Entity);
            if (expected is null) continue;
            var actual = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == baseline.Entity);
            if (snapshot.OrganizationId != Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916")
                || !expected.IsNew || expected.OwnershipType != "UserOwned" || actual is null
                || actual.Id != baseline.MetadataId || actual.Ownership != baseline.Ownership)
                Conflict(baseline.Entity + " F0 metadata baseline");
            retained.Add(baseline);
        }
        return retained.Count == 0 ? null : Array.AsReadOnly(retained.ToArray());
    }

    /// <summary>apply在備份／寫入之前重新讀server並重算完整預期計畫，拒絕任何欄位、操作、scope或hash漂移。</summary>
    internal static void ValidatePlan(SchemaPlan plan, SchemaDefinition definition, SchemaSnapshot snapshot, OrganizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.SchemaVersion != 1 || plan.Operations is null || plan.PendingKeys is null || plan.Operations.Count > 20_000
            || plan.Sha256 != SchemaFiles.HashValue(plan with { Sha256 = "" }))
            throw new InvalidDataException("Schema plan integrity validation failed.");
        if (definition.PhaseScope == G1BindingInvitePhase.Option) G1BindingInvitePhase.RequireAdditions(plan);
        var expected = Create(definition, snapshot, plan.CreatedUtc, catalog);
        // UI 的 SDK 現況由同一引擎在首次寫入前完整重驗；此處保留純 metadata 比較，
        // 並將 UI 候選納入外層完整性 hash，不能把 UI 增補誤當成 metadata 漂移。
        if (plan.Ui is not null)
            expected = expected with { Ui = plan.Ui, Sha256 = "" };
        if (plan.Ui is not null)
            expected = expected with { Sha256 = SchemaFiles.HashValue(expected) };
        if (plan.Sha256 != expected.Sha256) throw new InvalidDataException("Schema plan no longer matches the definition or organization metadata.");
    }

    /// <summary>
    /// 只驗證由固定 G3 取樣原件與同輪雙來源／UI 讀回先行確認的剩餘 plan。
    /// 呼叫端必須先以 CreateG3CurrentObservedRemaining 驗證原取樣回執；
    /// 本方法只允許原始完整計畫中仍未完成的新增操作，並在套用前以目前完整 metadata 重算。
    /// 一般 CLI apply 不呼叫此方法，亦不能藉此方法略過組織白名單、寫入鎖、before 證據或發布守門。
    /// </summary>
    /// <param name="plan">人工核對的 G3 剩餘計畫。</param>
    /// <param name="definition">固定的 phase 11 G3 定義。</param>
    /// <param name="snapshot">本次取得的 goodshepherd20 完整 metadata 快照。</param>
    /// <param name="catalog">部署工具的不可變組織白名單。</param>
    internal static void ValidateG3ContinuationPlan(SchemaPlan plan, SchemaDefinition definition,
        SchemaSnapshot snapshot, OrganizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(catalog);
        if (definition.PhaseScope != G3ProductPhase.Option || snapshot.Organization != "goodshepherd20" ||
            snapshot.OrganizationId != Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            plan.Organization != snapshot.Organization || plan.OrganizationId != snapshot.OrganizationId ||
            snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == G3DateOnlySampling.Table) is not
                { Id: var entityId } || entityId != Guid.Parse("cc628228-6bf1-f111-8cd3-00155d007916") ||
            snapshot.Entities.Single(entity => entity.LogicalName == G3DateOnlySampling.Table).Fields
                .SingleOrDefault(field => field.LogicalName == G3DateOnlySampling.Column) is not
                { Id: var columnId } || columnId != Guid.Parse("58b47917-6ef1-f111-8cd3-00155d007916") ||
            plan.SchemaVersion != 1 || plan.Operations is null || plan.PendingKeys is null || plan.Operations.Count > 20_000 ||
            plan.Sha256 != SchemaFiles.HashValue(plan with { Sha256 = "" }))
            throw InvalidG3Remaining();

        var expected = CreateCore(definition, snapshot, plan.CreatedUtc, catalog, afterVerifiedG3Sample: true);
        if (plan.Ui is not null)
            expected = expected with { Ui = plan.Ui, Sha256 = "" };
        if (plan.Ui is not null)
            expected = expected with { Sha256 = SchemaFiles.HashValue(expected) };
        if (plan.Sha256 != expected.Sha256)
            throw InvalidG3Remaining();
    }

    /// <summary>部署計畫與分階段唯讀驗收共用的功能約束；null 的伺服器政策不當 false，不能把受管理、未知安全或日期行為當相容。</summary>
    internal static bool Matches(SchemaField expected, SchemaFieldState actual, bool requireAudit) => actual.Type == expected.Type
        && actual.Managed == false && actual.Secured == expected.Secured
        && (!(requireAudit || expected.RequiresAudit) || actual.Audit == true)
        && actual.Required == (expected.Required ? "ApplicationRequired" : "None")
        && (expected.MaxLength == 0 || actual.MaxLength == expected.MaxLength)
        && (!expected.Minimum.HasValue || (actual.Minimum, actual.Maximum) == (expected.Minimum, expected.Maximum))
        && (expected.Type != "bigint" || actual.Minimum is null && actual.Maximum is null)
        && (expected.Type != "boolean" || actual.Options.SequenceEqual(expected.Options.Select(option => option.Value).Order()))
        && (expected.Type != "lookup" || actual.Targets.Count == 1 && actual.Targets[0] == expected.Target)
        && (expected.Type != "datetime" || actual.Behavior == expected.Behavior && actual.Format == expected.Format)
;

    /// <summary>固定operation依賴表；未知動詞拒絕，不能透過plan注入任意SDK操作。</summary>
    /// <summary>重用正式規劃的新表欄型核對，保留各階段對既有 ownership 例外的獨立授權。</summary>
    internal static bool MatchesTable(SchemaEntity expected, SchemaEntityState actual, bool retainedOwnership = false) =>
        (actual.Ownership == (expected.OwnershipType ?? "OrganizationOwned") || retainedOwnership) &&
        actual.PrimaryName == expected.PrimaryName && actual.Audit == expected.Audit &&
        (!expected.OptimisticConcurrency.HasValue || actual.OptimisticConcurrency == expected.OptimisticConcurrency) &&
        actual.Managed == false;

    /// <summary>只接受清冊中完整的局部選項集合，避免把多餘值或共用選項集當成已發布結果。</summary>
    internal static bool MatchesLocalChoices(SchemaField expected, SchemaFieldState actual) =>
        actual.ChoiceIsGlobal == false && actual.Options.Order().SequenceEqual(expected.Options.Select(option => option.Value).Order());

    /// <summary>沿用 SDK 鍵欄集合契約核對欄位，索引是否 Active 由呼叫者按計畫或讀回時機判定。</summary>
    internal static bool MatchesKey(SchemaKey expected, SchemaKeyState actual) =>
        actual.Attributes.Order(StringComparer.Ordinal).SequenceEqual(
            expected.Attributes.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static int Order(string kind) => kind switch
    {
        "CreatePublisher" => 0, "CreateSolution" => 1, "CreateEntity" => 2,
        "CreateAttribute" => 3, "CreateLookup" => 4, "CreateKey" => 5, "AddOptionValue" => 6,
        _ => throw new InvalidDataException("Unsupported schema operation.")
    };
    /// <summary>只輸出已驗證的schema身份，不帶SDK原始訊息、欄位本文或使用者資料；呼叫端必須停止整次寫入。</summary>
    private static void Conflict(string identity) => throw new InvalidDataException("Existing schema metadata conflicts with the definition: " + identity);
}
