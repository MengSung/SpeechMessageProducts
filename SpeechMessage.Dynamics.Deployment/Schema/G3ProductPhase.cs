/*
 * 檔案整體說明
 *
 * 目的與定位：界定 G3-0 第 11 階段的產品表、跨階段查閱及唯讀規劃前提。
 * 主要流程：SchemaFiles 將固定版控清單與專屬檢視組合後呼叫本檔，確認只包含
 * 22 張新表及 6 份非預設檢視。SchemaPlanner 先核對已知測試複本的 G2 結構，
 * 確保本階段不會替前期新增解決方案、表或查閱目標。一般 G3 批次需要完整五張 G2 表；
 * 獨立 CR-A-011 只依賴先前四張表及既有鍵，G2-2 週快照可存在或缺席。
 * 純規劃可重播週快照上線前四個完整投影指紋及已核對取樣的子投影，現場寫入前仍須獨立核對五表。
 * 輸入只含清單或唯讀純值快照。
 * 使用邊界與維護：結構只能變更本次新表。已有同名表需要寫入或補納入時停下並另行核對，
 * 不能把中斷作業原樣重送。已核定樣本續作另在首寫前核對每個欄的服務端參照形狀，
 * 七值局部選項必須符合固定表欄配對才可採用參照。資料列種子另有守門。
 * 本檔沒有資料列、憑證、SDK 租約、靜態可變集合或背景作業。規劃失敗即拒絕整份候選。
 * 驗證：以合成快照比對僅新增的操作與正式索引鍵，注入其他組織及缺漏前期結構，
 * 並生成獨立的檢視 XML，避免將離線通過當成已發布或索引已啟用。
 */
using System;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>G3-0 固定作用範圍，以單次清單和快照核對產品隔離。</summary>
internal static class G3ProductPhase
{
    /// <summary>此階段獨有的規劃身分，納入核准計畫的結構雜湊。</summary>
    internal const string Option = "11";

    /// <summary>相同候選的專用唯讀 CLI 別名，不能經由此別名套用。</summary>
    internal const string ReadOnlyOption = "11-readonly";

    /// <summary>第 11 階段只在完整 G3 產品候選啟用，其他入口仍以 10 為上限。</summary>
    internal const int Number = 11;

    /// <summary>固定隔離的公用檢視分組，禁止被任何預設組織層選取。</summary>
    internal const string ViewLayer = "goodshepherd-phase11";

    /// <summary>G1 已存在的查閱目標，僅供驗證參照，不加入本批要求寫入的定義。</summary>
    internal static bool IsExistingTarget(string entity) =>
        entity is "account" or "contact" or "list" or "new_approval";

    /// <summary>共用 UI 方案可辨識的六個 G3 檢視根。仍須由共同守門核對外殼的正式身分與模式。</summary>
    internal static bool IsViewRoot(string entity) => entity is
        "new_calendarevent" or "new_venuebooking" or "new_servicerole" or "new_serviceslot" or "new_leavetype" or "new_leaverequest";

    /// <summary>核對結構集合和租戶邊界，日期與每表欄位的通用契約仍需由 SchemaFiles 驗證。</summary>
    internal static void RequireScope(SchemaDefinition definition)
    {
        if (definition.ActivePhase != Number || definition.Entities.Count != 22 ||
            definition.Views is not { Count: 6 } || definition.Views.Any(view => view is null || view.IsDefault || !IsViewRoot(view.Entity)) ||
            definition.Views.Select(view => view.Entity).Distinct(System.StringComparer.Ordinal).Count() != 6 ||
            definition.Forms.Count != 0 ||
            definition.Entities.Any(entity => !IsNewTable(entity.LogicalName) || !entity.IsNew || !entity.Audit ||
                entity.OwnershipType != (entity.LogicalName == "new_venueslotlock" ? "OrganizationOwned" : "UserOwned") ||
                entity.Fields.Any(field => field.Type == "lookup" && field.CascadeMerge is null) ||
                entity.LogicalName != "new_venueslotlock" && !entity.Fields.Any(field =>
                    field is { LogicalName: "new_tenantid", Target: "account", Type: "lookup", CascadeMerge: "Cascade", Required: true }) ||
                entity.Keys.SelectMany(key => key.Attributes).Any(attribute => !entity.Fields.Any(field =>
                    field.LogicalName == attribute && field.Required))) ||
            definition.Entities.Single(entity => entity.LogicalName == "new_serviceslot").OptimisticConcurrency != true)
            throw new InvalidDataException("G3 scope requires only the approved new tables, tenant keys and six new views.");
    }

    /// <summary>
    /// 原已存在表不允許任何欄、選項或方案成員變更。只有由本輪建立的 G3 表可進入新增清單。
    /// 正常無差異重跑允許純讀回，中途狀態需保留原證據並人工核對，不能當作新表重送。
    /// </summary>
    internal static void RequireAddOnly(SchemaPlan plan, SchemaSnapshot before)
    {
        var existing = before.Entities.Select(entity => entity.LogicalName).ToHashSet(StringComparer.Ordinal);
        if (plan.Operations.Any(operation => !IsNewTable(operation.Entity) || existing.Contains(operation.Entity) ||
            operation.Id != Guid.Empty || operation.Kind is not ("CreateEntity" or "CreateAttribute" or "CreateLookup"
                or "CreateKey" or "IncludeEntity" or "IncludeAttribute" or "IncludeKey")))
            throw new InvalidDataException("G3 phase permits additions only to tables created in the same plan.");
    }

    /// <summary>
    /// 只有具正式參照的形狀可補值。日期行為與格式必須配對。既有 UI 捕捉入口已在本輪清單
    /// 首寫與實際補值均核對正式表欄配對；自訂目標的名稱長度另外依本批清單和首寫快照核對。
    /// </summary>
    internal static bool HasServerWireReference(SchemaField? field, string entity) =>
        field is { Type: "lookup", Target: "account" or "contact" } or
            { Type: "datetime", Behavior: "UserLocal", Format: "DateAndTime" } or
            { Type: "datetime", Behavior: "DateOnly", Format: "DateOnly" } or
            { Type: "integer" } or { Type: "string", MaxLength: > 0 and <= 4000 } or
            { Type: "choice", Options.Count: >= 2 and <= 5 } or
            { Type: "memo", MaxLength: > 0 and <= 4000 } ||
            field is { Type: "choice", Options.Count: 7 } && HasSevenOptionWireReference(entity, field.LogicalName);

    /// <summary>只接受完成重播的三個七值選項欄，實體及欄名須與正式配對一致。</summary>
    internal static bool HasSevenOptionWireReference(string entity, string field) => (entity, field) is
        ("new_venuebooking", "new_bookingstatus") or ("new_serviceslot", "new_slotstatus") or ("new_leaverequest", "new_requeststatus");

    /// <summary>
    /// 已發布三組雙來源只含單一名稱衍生欄。兩個既有目標接受固定長度，新表只容許版控宣告的 100 字主欄；
    /// 既有 Account／Contact 另有固定讀音欄規則。本方法不接受寫後 metadata 作預期長度。
    /// </summary>
    internal static int LookupNameLength(SchemaDefinition definition, SchemaField? field)
    {
        if (field is not { Type: "lookup", CascadeMerge: "NoCascade" }) return 0;
        if (!field.Required && field.Target is "list" or "new_approval") return field.Target == "list" ? 300 : 120;
        var target = definition.Entities.SingleOrDefault(entity => entity.IsNew && entity.LogicalName == field.Target);
        return target is not null && target.Fields.Any(primary => primary.LogicalName == target.PrimaryName &&
            primary is { Type: "string", MaxLength: 100 }) ? 100 : 0;
    }

    /// <summary>首寫前先驗每欄有複本的已驗參照。既有兩個目標的主欄必須同當輪重驗快照一致。</summary>
    internal static void RequireContinuationWriteEvidence(SchemaPlan plan, SchemaDefinition definition, SchemaSnapshot? before = null,
        G3EightChoiceColumnObservation.ServerTuple? g3EightChoiceReference = null)
    {
        if (definition.PhaseScope != Option || plan.Operations.Where(operation => operation.Kind is "CreateAttribute" or "CreateLookup")
            .Any(operation => !HasReference(operation)))
            throw new InvalidDataException("G3 continuation has missing server-wire references for planned fields. No additions were sent.");

        bool HasReference(SchemaOperation operation)
        {
            var field = definition.Entities.Single(entity => entity.LogicalName == operation.Entity)
                .Fields.Single(field => field.LogicalName == operation.Name);
            if (HasServerWireReference(field, operation.Entity)) return true;
            if (g3EightChoiceReference is not null && operation.Entity == "new_servicerole" &&
                field is { LogicalName: "new_category", Type: "choice", Options.Count: 8 }) return true;
            var length = LookupNameLength(definition, field);
            if (length == 0) return false;
            if (field.Target is not ("list" or "new_approval")) return true;
            var target = before?.Entities.SingleOrDefault(entity => entity.LogicalName == field.Target);
            return target is not null && target.Fields.Any(primary => primary.LogicalName == target.PrimaryName &&
                primary.Type == "string" && primary.MaxLength == length);
        }
    }

    /// <summary>
    /// 12 月 6 至 7 日的原案、日期欄取樣、行事曆建表及補欄投影早於週快照。
    /// 純規劃只辨識四個完整投影，或從已驗原計畫衍生的取樣結果。子投影仍須逐項比對剩餘操作。
    /// 一般驗收及現場寫入前仍走五表檢查。
    /// </summary>
    private static bool HistoricalProjection(string fingerprint) => fingerprint is
        "49722313E1D98DD90616DE12FFA403208AE9BCE57528D5C1EA8AB2FE4E113ABE" or
        "3DF0372EA51DB4DAE5DC0814498730CCD6663660A113DE896FCBE2FC7D0DA580" or
        "10480B6FD35DDE9C1F6B91EA3AAB9A291FE86D47F24A92BC93036396CFDC0448" or
        "58D4C78B50CAB4801907BC3DCFAF7C832EAF98881D5395A0C885A9B2158F238A";

    /// <summary>僅在取樣專用接點傳入原計畫，要求正式組織相同、摘要自洽且源自固定封存。</summary>
    internal static void RequirePlanningBaseline(SchemaSnapshot snapshot, SchemaPlan? source = null)
    {
        if (!snapshot.Entities.Any(entity => entity.LogicalName == "new_gs2weeklysnapshot") &&
            (HistoricalProjection(SchemaFiles.HashValue(snapshot)) ||
             source is not null && source.OrganizationId == snapshot.OrganizationId &&
             source.Organization == snapshot.Organization && HistoricalProjection(source.Fingerprint) &&
             source.Sha256 == SchemaFiles.HashValue(source with { Sha256 = "" })))
        {
            RequireBaseline(snapshot, requireWeeklySnapshot: false);
            return;
        }
        RequireBaseline(snapshot);
    }

    /// <summary>一般 G3 階段要求完整 G2 五表及 G3 查閱目標，維持工作包順序的前置條件。</summary>
    internal static void RequireBaseline(SchemaSnapshot snapshot) => RequireBaseline(snapshot, requireWeeklySnapshot: true);

    /// <summary>
    /// CR-A-011 只新增既有 G3 場地結構，僅依賴 phase 10 原有四張資料表。
    /// 週快照是獨立批次，其發布與索引狀態均不影響場地變更單的結構前置。
    /// </summary>
    internal static void RequireCrA011Baseline(SchemaSnapshot snapshot) => RequireBaseline(snapshot, requireWeeklySnapshot: false);

    /// <summary>共用測試組織、G2 先行欄及 Active 鍵檢查，依所屬批次判斷週快照前置。</summary>
    private static void RequireBaseline(SchemaSnapshot snapshot, bool requireWeeklySnapshot)
    {
        G2ProductPhase.RequireBaseline(snapshot);
        // 場地變更單只計入原四表；一般 G3 階段同時檢查週快照的表身分與 Active 鍵。
        var expectedG2TableCount = requireWeeklySnapshot ? 5 : 4;
        if (snapshot.Entities.Count(entity => G2ProductPhase.IsNewTable(entity.LogicalName) &&
                (requireWeeklySnapshot || entity.LogicalName != "new_gs2weeklysnapshot")) != expectedG2TableCount ||
            snapshot.Entities.Count(entity => IsExistingTarget(entity.LogicalName)) != 4)
            throw new InvalidDataException("G3 deployment requires its exact G2 table baseline and existing lookup targets.");

        string[] requiredG2Tables = ["new_caretask", "new_carelog", "new_greetinglog", "new_verse"];
        if (requiredG2Tables.Any(table => !snapshot.Entities.Any(entity => entity.LogicalName == table)) ||
            requireWeeklySnapshot && !snapshot.Entities.Any(entity => entity.LogicalName == "new_gs2weeklysnapshot"))
            throw new InvalidDataException("G3 deployment requires the expected G2 table identities.");

        // 保留 G2 完整批次的前置條件。索引正在建立或異表同名均不能視為通過。
        (string Table, string Key)[] keys =
        [
            ("new_caretask", "new_ak_caretask"), ("new_greetinglog", "new_ak_greetinglog"),
            ("new_verse", "new_ak_verse"),
            ("new_present_record", "new_ak_presentrecord_dedupe"),
            ("new_group_present_weekly_report", "new_ak_groupweekly_dedupe"),
            ("new_registration_form", "new_ak_registration_dedupe"), ("new_fee", "new_ak_fee_orderno"),
            ("new_dedication", "new_ak_dedication_orderno"),
            ("new_dedication_booking", "new_ak_dedicationbooking_orderno")
        ];
        foreach (var (table, key) in keys)
            if (snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == table)?.Keys
                .SingleOrDefault(item => item.LogicalName == key)?.Status != "Active")
                throw new InvalidDataException("G3 product phase requires all G2 alternate keys to be Active.");

        if (requireWeeklySnapshot && snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == "new_gs2weeklysnapshot")?.Keys
                .SingleOrDefault(item => item.LogicalName == "new_ak_gs2weeklysnapshot_tenant_week")?.Status != "Active")
            throw new InvalidDataException("G3 product phase requires the G2 weekly snapshot key to be Active.");
    }

    /// <summary>只由規劃書 4.6.3 明列的 22 表組成本批範圍。</summary>
    internal static bool IsNewTable(string entity) => entity is
        "new_calendarevent" or "new_eventreminder" or "new_blockeddate" or "new_venue" or "new_venuebooking" or
        "new_venueslotlock" or "new_servicerole" or "new_conflictgroup" or "new_conflictmember" or "new_serviceteam" or
        "new_serviceteammember" or "new_serviceschedule" or "new_serviceslot" or "new_slotcandidate" or "new_servicehistory" or
        "new_staffprofile" or "new_workschedule" or "new_leavetype" or "new_leaverequest" or "new_leavedetail" or
        "new_leaveledger" or "new_calendarday";
}
