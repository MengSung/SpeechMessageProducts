/*
檔案整體說明
目的與定位：FS 分層 UI 的真正 SDK 部署流程，將 SchemaView 與新實體 FormManifest 接到 plan／apply／verify，
保存正式 SavedQueryId／SystemFormId 與 XML 指紋，並把檢視及 type 2 主表單加入 SpeechMessagePlatformUi 供定向匯出入。
唯讀重驗 G2、G3、G4 時，後續階段已核定的檢視根只供保留，仍逐一要求正式 ID 與外殼模式 2。
主要流程：只讀指定結構範圍的已發布／未發布表單與檢視，以及平台 UI 方案元件；完整有界
盤點後才建立純值計畫。套用前重算指紋；未知未發布變更拒絕。新檢視的 ID 只取 SDK 回應，
表單兩來源皆由 UiFormXmlReader 以相同 FetchXML alias 讀原始 formxml，避免不同訊息的語系投影；
savedquery 的 FetchXML／LayoutXML 以安全、有限的 XML 正規化比對；只有屬性排列與元素式排版空白可忽略，實質差異仍拒絕。G1 清單表單補讀同一正式 ID 的全語系資料，精確比對包含標籤的 XML 內容。
G2 完整批次只新增檢視，以正式 ID 保留已相符的既有檢視，拒絕須更新的既有檢視與方案根；其他原有流程依核定 ID 規劃更新。既有表單只允許同名、type 2、未管理、formxml 完全相同且啟用的唯讀重用，絕不更新表單；同名多 ID 拒絕選取，不靜默覆蓋。新表單只建立缺少者，SDK 回傳 ID 再以 component type 60 加入。UI 實體根的正式成員 ID 與
模式也綁入計畫；只補缺漏或將明確的舊模式 1 原位改為不包含 metadata 的外殼 2，不移除成員。
完整模式、未知根、重複或漂移皆拒絕，寫後仍須以相同正式身份及模式讀回。QueryType 固定為零，
預設檢視若與既有其他元件衝突即停止，不以取消別人的預設值取得成功。
依賴與生命週期：借用命令擁有的 SDK，沒有 client／timer／背景工作或跨組織快取。
每集合最多四千零九十六列、每頁二百五十六列、每查詢最多十六頁，cookie 的 UTF-8 編碼最多十六 KiB；
XML 單欄最多一 MiB、完整盤點總計十六 MiB；兩來源正式型別／ID／所屬實體必須完整一致，
同一查詢的已發布／未發布來源各只使用一次正式主鍵排序，不因第二次讀取累加 ORDER BY。
新增／刪除的自動發布不作缺失來源的豁免。新表原生元件沿用引擎擷取的 nativeIds，不擴大授權。
發布前再次逐個核對本次寫入檢視的正式 ID、XML、啟用狀態及方案歸屬，不能只按 ID 放行漂移。續頁、重複 ID、
未知實體、取消與 SDK 故障均拒絕整個候選。證據只保存元件身份與 XML hash，沒有表單本文。
檢視 XML 的主鍵與物件類型來自本次正式 metadata，不能硬編 account 的物件類型給自訂表。
表單 formactivationstate 依官方 Picklist 契約只接受 SDK OptionSetValue，再複製其數值；
缺值、null 或其他型別整份拒絕，不以整數拆箱、文字轉換或預設狀態掩蓋不完整回應。
沒有views的schema發布亦用相同雙來源盤點，既有UI逐來源對寫前基準核對，新表僅捕捉本次建立後的原生元件。
發布由外層結構引擎持同一寫鎖完成；本檔回傳本次擁有的正式 ID，不呼叫 PublishAllXml。
驗證方式：公開命令與 UI 故障測試驗零差異重跑、指紋漂移、未發布表單、部分建立失敗與重讀；
所有合成證據均屬離線，真實已發布結果仍須 Live3P SDK 讀回。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System.Text.Json.Serialization;
using SpeechMessage.Dynamics.Deployment.Ui;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>單一檢視的計畫身份與差異；新元件的空 ID 只代表尚未建立，不作資料庫身份使用。</summary>
internal sealed record UiViewTarget(SchemaView Definition, Guid Id, string Fingerprint, bool NeedsWrite, bool Included);

/// <summary>單一新實體主表單的正式身份與方案成員差異；空 ID 僅表示尚未建立。</summary>
internal sealed record UiFormTarget(FormManifest Manifest, Guid Id, string Fingerprint, bool NeedsWrite, bool Included);

/// <summary>
/// 計畫所屬的單一實體根；實體及成員使用各自正式 ID。空成員只代表尚無成員，
/// 空實體只代表計畫尚待建立表；不可作為 SDK 寫入身份。只接受確知的根模式 1 或 2。
/// </summary>
internal sealed record UiEntityShell(string Entity, Guid EntityId, Guid ComponentId, int? Behavior)
{
    /// <summary>缺成員需新增；既有根只容許把 1 的 metadata 設定換成 2 的外殼。</summary>
    internal bool NeedsInclude => ComponentId == Guid.Empty || Behavior == 1;
}

/// <summary>綁入完整 schema-plan 雜湊的 UI 純值計畫；不含 SDK、表單本文或任何秘密。</summary>
internal sealed record UiViewPlan(string Solution, string Product, string Version, Guid SolutionId,
    string Fingerprint, IReadOnlyList<UiViewTarget> Views, int Changes)
{
    /// <summary>依邏輯名稱排序的正式方案根快照；舊計畫欠此資料，重算時必須重新核對。</summary>
    public IReadOnlyList<UiEntityShell> EntityShells { get; init; } = Array.Empty<UiEntityShell>();

    /// <summary>新實體主表單目標；null 會從 JSON 省略，以保留舊 UI 計畫的序列化相容性。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<UiFormTarget>? Forms { get; init; }
}

/// <summary>已完整盤點的單一 UI 元件，僅在命令內保留 XML，檔案證據只使用其 hash。</summary>
internal sealed record UiViewState(Guid Id, string Type, string Entity, string Name, int QueryType,
    bool IsDefault, int State, bool Managed, string FetchXml, string LayoutXml, string Hash);

/// <summary>一次盤點的完整純值範圍；沒有連線、lease、request 或背景工作所有權。</summary>
internal sealed record UiViewScope(Guid SolutionId, string SolutionVersion, Guid PublisherId,
    IReadOnlyList<Guid> IncludedIds, IReadOnlyList<UiViewState> Published, IReadOnlyList<UiViewState> Unpublished, long XmlBytes = 0)
{
    /// <summary>固定視圖實體的方案根快照，不持有 SDK 物件；單純發布範圍讀取保持空白。</summary>
    internal IReadOnlyList<UiEntityShell> EntityShells { get; init; } = Array.Empty<UiEntityShell>();
}

/// <summary>FS 公用檢視 SDK 邊界；所有 mutable 候選均隨單一命令釋放，不跨使用者或組織重用。</summary>
internal static class UiViewDeployment
{
    internal const string SolutionName = "SpeechMessagePlatformUi";
    private const string Version = "1.0.0.0";
    private const int MaximumPages = 16;
    private static readonly string[] ComponentTypes = { "systemform", "savedquery" };
    private const int MaximumCookieBytes = 16 * 1024;
    private static readonly string[] ViewColumns =
        { "savedqueryid", "returnedtypecode", "name", "querytype", "isdefault", "statecode", "ismanaged", "fetchxml", "layoutxml" };
    private static readonly string[] FormColumns = { "formid", "objecttypecode", "name", "type", "formactivationstate", "ismanaged", "formxml" };

    /// <summary>只讓已發布唯讀驗證識別後來核定的檢視根。各階段仍驗自己的檢視 XML，寫入規劃不得藉此擴大發布集合。</summary>
    internal static bool IsLaterPublishedRoot(string? phase, string entity, bool publishedOnly, bool standaloneVerify = false) =>
        publishedOnly && phase switch
        {
            G3ProductPhase.Option when standaloneVerify => G5ProductPhase.IsG4ViewRoot(entity) || G5ProductPhase.IsSurveyTable(entity),
            G2ProductPhase.Option => G5ProductPhase.IsG4ViewRoot(entity) || G5ProductPhase.IsSurveyTable(entity),
            G4ProductPhase.PlatformScope => G5ProductPhase.IsSurveyTable(entity),
            _ => false
        };

    /// <summary>由 SDK 現況產生 UI 計畫；verify 僅用已發布資料，plan 同時記下未發布範圍指紋。</summary>
    internal static UiViewPlan Plan(IOrganizationService service, SchemaDefinition definition, SchemaSnapshot metadata,
        CancellationToken ct, bool publishedOnly = false, bool includeG4ViewRoots = false, Guid? g3CalendarSampleId = null,
        bool standaloneVerify = false)
    {
        var scope = ReadScope(service, definition, metadata, ct, publishedOnly, includeG4ViewRoots, standaloneVerify);
        var approvedPublisher = metadata.Publishers.SingleOrDefault(row => row.Name == definition.Publisher);
        if (scope.SolutionId != Guid.Empty && (scope.SolutionVersion != Version
            || approvedPublisher is null || scope.PublisherId != approvedPublisher.Id))
            throw new InvalidDataException("UI solution version or publisher does not match the approved layer.");
        var source = publishedOnly ? scope.Published : scope.Unpublished;
        var pending = publishedOnly ? new HashSet<Guid>() : Pending(scope).ToHashSet();
        var views = new List<UiViewTarget>();
        foreach (var view in definition.Views)
        {
            var matches = source.Where(row => row.Type == "savedquery" && row.Entity == view.Entity && row.Name == view.Name).ToArray();
            if (matches.Length > 1 || matches.Any(row => row.QueryType != 0 || row.Managed))
                throw new InvalidDataException("The approved public view has ambiguous or managed identity.");
            var existing = matches.SingleOrDefault();
            if (view.IsDefault && source.Any(row => row.Type == "savedquery" && row.Entity == view.Entity
                    && row.QueryType == 0 && row.IsDefault && row.Id != existing?.Id))
                throw new InvalidDataException("A different default public view already exists.");
            var matchesXml = false;
            if (existing is not null)
            {
                var generated = Generate(service, definition, view, ct);
                matchesXml = UiXmlCanonicalizer.Normalize(existing.FetchXml) == UiXmlCanonicalizer.Normalize(generated.FetchXml)
                    && UiXmlCanonicalizer.Normalize(existing.LayoutXml) == UiXmlCanonicalizer.Normalize(generated.LayoutXml)
                    && existing.State == 0 && existing.IsDefault == view.IsDefault;
            }
            var included = existing is not null && scope.IncludedIds.Contains(existing.Id);
            views.Add(new UiViewTarget(view, existing?.Id ?? Guid.Empty, existing?.Hash ?? "",
                !matchesXml || existing is not null && pending.Contains(existing.Id), included));
        }
        var forms = new List<UiFormTarget>();
        foreach (var form in definition.Forms)
        {
            var matches = source.Where(row => row.Type == "systemform" && row.Entity == form.Entity && row.Name == form.Name).ToArray();
            if (matches.Length > 1 || matches.Any(row => row.QueryType != 2 || row.Managed))
                throw new InvalidDataException("The approved main form has ambiguous, managed or wrong-type identity.");
            var existing = matches.SingleOrDefault();
            if (existing is not null && (existing.FetchXml != NormalizeForm(definition, form, metadata)
                    || existing.State != 1))
                throw new InvalidDataException("An existing same-name main form differs from the approved definition.");
            var included = existing is not null && scope.IncludedIds.Contains(existing.Id);
            forms.Add(new UiFormTarget(form, existing?.Id ?? Guid.Empty, existing?.Hash ?? "", existing is null, included));
        }
        var plan = new UiViewPlan(SolutionName, Product(metadata.Organization), Version, scope.SolutionId, ScopeHash(scope),
            views.AsReadOnly(), (scope.SolutionId == Guid.Empty ? 1 : 0)
                + views.Count(view => view.NeedsWrite) + views.Count(view => !view.Included)
                + forms.Count(form => form.NeedsWrite) + forms.Count(form => !form.Included)
                + scope.EntityShells.Count(shell => shell.NeedsInclude))
        {
            EntityShells = scope.EntityShells,
            Forms = forms.Count == 0 ? null : forms.AsReadOnly()
        };
        RequireProductAddOnly(definition, plan, g3CalendarSampleId);
        return plan;
    }

    /// <summary>已核定的結構批次只允許新增檢視與加入元件。行事曆取證可帶同輪正式表 ID，新外殼仍須沒有成員。</summary>
    internal static void RequireProductAddOnly(SchemaDefinition definition, UiViewPlan plan, Guid? g3CalendarSampleId = null)
    {
        if (definition.PhaseScope is G2ProductPhase.Option or G3ProductPhase.Option or G4ProductPhase.PlatformScope or G5ProductPhase.Option &&
            (plan.Views.Any(view => view.Id != Guid.Empty &&
                (view.NeedsWrite || definition.PhaseScope == G3ProductPhase.Option && !view.Included)) ||
             plan.EntityShells.Any(shell => shell.NeedsInclude &&
                (shell.ComponentId != Guid.Empty || definition.PhaseScope == G3ProductPhase.Option && shell.EntityId != Guid.Empty &&
                    (g3CalendarSampleId != shell.EntityId || shell.Entity != G3CalendarSamplingPlan.Table || shell.Behavior is not null)))))
            throw new InvalidDataException("Product phase UI scope requires new views and unchanged existing components.");
    }

    /// <summary>完整重算原 UI 計畫與未發布差異，任何漂移或計畫外元件在結構與 UI 首次寫入前拒絕。</summary>
    internal static void Validate(IOrganizationService service, SchemaDefinition definition, SchemaSnapshot metadata,
        UiViewPlan? plan, CancellationToken ct, Guid? g3CalendarSampleId = null)
    {
        if (plan is null || SchemaFiles.HashValue(plan) != SchemaFiles.HashValue(Plan(service, definition, metadata, ct, g3CalendarSampleId: g3CalendarSampleId)))
            throw new InvalidDataException("UI plan no longer matches its approved component fingerprints.");
        var scope = ReadScope(service, definition, metadata, ct);
        UiPublishScope.Check(Pending(scope), plan.Views.Where(view => view.Id != Guid.Empty && view.NeedsWrite).Select(view => view.Id)
            .Concat((plan.Forms ?? Array.Empty<UiFormTarget>()).Where(form => form.Id != Guid.Empty && form.NeedsWrite).Select(form => form.Id)));
    }

    /// <summary>
    /// 結構新增後以正式 metadata 產生檢視，只寫計畫元件並加入平台 UI 方案；發布由呼叫端統一處理。
    /// 回傳本次正式元件 ID，建立失敗保留已完成元件，重新 plan 才能接續缺項。
    /// </summary>
    internal static IReadOnlyList<Guid> Apply(IOrganizationService service, SchemaDefinition definition, SchemaSnapshot metadata,
        UiViewPlan plan, string directory, CancellationToken ct)
    {
        if (plan.Solution != SolutionName || plan.Product != Product(metadata.Organization) || plan.Version != Version)
            throw new InvalidDataException("UI plan scope is invalid.");
        var scope = ReadScope(service, definition, metadata, ct);
        if (scope.SolutionId != plan.SolutionId) throw new InvalidDataException("UI solution identity drifted.");
        if (scope.EntityShells.Count != plan.EntityShells.Count)
            throw new InvalidDataException("UI entity shell scope drifted.");
        for (var index = 0; index < scope.EntityShells.Count; index++)
        {
            var current = scope.EntityShells[index];
            var approved = plan.EntityShells[index];
            if (current.Entity != approved.Entity || current.ComponentId != approved.ComponentId
                || current.Behavior != approved.Behavior
                || (approved.EntityId != Guid.Empty && current.EntityId != approved.EntityId))
                throw new InvalidDataException("UI entity shell identity or behavior drifted.");
            RequireId(current.EntityId);
        }
        if (scope.SolutionId == Guid.Empty)
        {
            var publisher = metadata.Publishers.SingleOrDefault(row => row.Name == definition.Publisher)
                ?? throw new InvalidDataException("The approved UI publisher is unavailable.");
            ct.ThrowIfCancellationRequested();
            RequireId(service.Create(new Entity("solution")
            {
                ["uniquename"] = SolutionName, ["friendlyname"] = SolutionName, ["version"] = Version,
                ["publisherid"] = new EntityReference("publisher", publisher.Id)
            }));
            ct.ThrowIfCancellationRequested();
        }
        var owned = new List<Guid>();
        var ledger = new List<UiComponentLedgerEntry>();
        var pendingShells = scope.EntityShells.Where(shell => shell.NeedsInclude)
            .ToDictionary(shell => shell.Entity, StringComparer.Ordinal);
        foreach (var target in plan.Views)
        {
            ct.ThrowIfCancellationRequested();
            var view = target.Definition;
            var generated = Generate(service, definition, view, ct);
            var row = new Entity("savedquery", target.Id)
            {
                ["name"] = view.Name, ["returnedtypecode"] = view.Entity, ["querytype"] = 0,
                ["fetchxml"] = generated.FetchXml, ["layoutxml"] = generated.LayoutXml, ["isdefault"] = view.IsDefault
            };
            var id = target.Id;
            if (target.NeedsWrite)
            {
                if (id == Guid.Empty) id = RequireId(service.Create(row));
                else
                {
                    row["statecode"] = new OptionSetValue(0);
                    row["statuscode"] = new OptionSetValue(1);
                    service.Update(row);
                }
                ct.ThrowIfCancellationRequested();
            }
            RequireId(id);
            owned.Add(id);
            // 檢視已有正式 ID 才加入方案；重規劃可以續用已建立的檢視。
            // 已有的根以同一正式物件 ID 原位 Add，不能刪成員或直接寫系統表。
            if (pendingShells.Remove(view.Entity, out var shell))
                Include(service, 1, shell.EntityId, ct);
            if (!target.Included)
                Include(service, 26, id, ct);
            ledger.Add(UiComponentLedger.Capture(SolutionName, plan.Product, Version, view.Entity, "savedquery", id,
                generated.FetchXml + "\n" + generated.LayoutXml));
        }
        foreach (var target in plan.Forms ?? Array.Empty<UiFormTarget>())
        {
            ct.ThrowIfCancellationRequested();
            var form = target.Manifest;
            var xml = GenerateForm(definition, form, metadata);
            var id = target.Id;
            if (target.NeedsWrite)
            {
                if (id != Guid.Empty) throw new InvalidDataException("An absent main form target unexpectedly has an identity.");
                if (pendingShells.Remove(form.Entity, out var shell)) Include(service, 1, shell.EntityId, ct);
                id = NewEntityFormDeployment.CreateAndInclude(service, form, xml, ct);
            }
            else
            {
                RequireId(id);
                if (pendingShells.Remove(form.Entity, out var shell)) Include(service, 1, shell.EntityId, ct);
                if (!target.Included) Include(service, 60, id, ct);
            }
            RequireId(id);
            owned.Add(id);
            ledger.Add(UiComponentLedger.Capture(SolutionName, plan.Product, Version, form.Entity, "systemform", id, xml));
        }
        _ = SchemaFiles.WriteNew(directory, "ui-components.json", ledger);
        return owned.AsReadOnly();
    }

    /// <summary>
    /// 兩來源已由 ReadRows 完整盤點且身份唯一；比較正式型別／ID 集合與所屬實體後才回傳 XML 等內容差異。
    /// 平台新增／刪除自動發布，任一側缺失仍屬盤點不完整或期間漂移，不能當成零差異或任意新元件放行。
    /// 新表原生元件須同時存在兩來源，其內容差異仍交引擎既有 nativeIds 核對，不在此放寬授權。
    /// </summary>
    /// <exception cref="InvalidDataException">兩來源身份集合或同一正式元件所屬實體不一致，拒絕發布部分候選。</exception>
    internal static IReadOnlyList<Guid> Pending(UiViewScope scope)
    {
        var published = scope.Published.ToDictionary(row => (row.Type, row.Id));
        var unpublished = scope.Unpublished.ToDictionary(row => (row.Type, row.Id));
        if (published.Count != unpublished.Count || published.Any(pair =>
                !unpublished.TryGetValue(pair.Key, out var row) || row.Entity != pair.Value.Entity))
            throw new InvalidDataException("Published and unpublished UI identities are incomplete or changed.");
        return scope.Unpublished.Where(row => published[(row.Type, row.Id)].Hash != row.Hash)
            .Select(row => row.Id).ToArray();
    }

    /// <summary>
    /// 發布前核對本次實際 savedquery；即使 ID 在許可集合，XML 漂移仍須拒絕。
    /// scope 來自同一命令的最後一次完整盤點，正式 ID 只能來自原 plan 或本次 SDK 建立回應。
    /// </summary>
    internal static void CheckBeforePublish(IOrganizationService service, SchemaDefinition definition,
        SchemaSnapshot metadata, UiViewPlan plan, IReadOnlyList<Guid> writtenIds, UiViewScope scope, CancellationToken ct)
    {
        var publisher = metadata.Publishers.SingleOrDefault(row => row.Name == definition.Publisher);
        var forms = plan.Forms ?? Array.Empty<UiFormTarget>();
        if (scope.SolutionId == Guid.Empty || scope.SolutionVersion != Version
            || publisher is null || scope.PublisherId != publisher.Id || writtenIds.Count != plan.Views.Count + forms.Count)
            throw new InvalidDataException("Written UI solution scope is inconsistent.");
        if (plan.SolutionId != Guid.Empty && scope.SolutionId != plan.SolutionId)
            throw new InvalidDataException("Written UI solution identity changed.");
        if (scope.EntityShells.Count != plan.EntityShells.Count)
            throw new InvalidDataException("Written UI entity shell scope changed.");
        for (var index = 0; index < scope.EntityShells.Count; index++)
        {
            var current = scope.EntityShells[index];
            var approved = plan.EntityShells[index];
            var expected = metadata.Entities.Single(entity => entity.LogicalName == approved.Entity);
            if (current.Entity != approved.Entity || current.EntityId != expected.Id || current.Behavior != 2
                || current.ComponentId == Guid.Empty
                || (approved.ComponentId != Guid.Empty && current.ComponentId != approved.ComponentId))
                throw new InvalidDataException("Written UI entity root is not the approved shell.");
        }
        for (var index = 0; index < plan.Views.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var target = plan.Views[index];
            var id = RequireId(writtenIds[index]);
            if (target.Id != Guid.Empty && target.Id != id)
                throw new InvalidDataException("Written UI identity does not match the approved plan.");
            var row = scope.Unpublished.SingleOrDefault(item => item.Type == "savedquery" && item.Id == id);
            var expected = Generate(service, definition, target.Definition, ct);
            if (row is null || row.Entity != target.Definition.Entity || row.Name != target.Definition.Name
                || row.QueryType != 0 || row.Managed || row.State != 0 || row.IsDefault != target.Definition.IsDefault
                || UiXmlCanonicalizer.Normalize(row.FetchXml) != UiXmlCanonicalizer.Normalize(expected.FetchXml)
                || UiXmlCanonicalizer.Normalize(row.LayoutXml) != UiXmlCanonicalizer.Normalize(expected.LayoutXml)
                || !scope.IncludedIds.Contains(id))
                throw new InvalidDataException("Written UI component changed before publication.");
        }
        for (var index = 0; index < forms.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var target = forms[index];
            var id = RequireId(writtenIds[plan.Views.Count + index]);
            if (target.Id != Guid.Empty && target.Id != id)
                throw new InvalidDataException("Written main form identity does not match the approved plan.");
            var row = scope.Unpublished.SingleOrDefault(item => item.Type == "systemform" && item.Id == id);
            var expected = GenerateForm(definition, target.Manifest, metadata);
            if (row is null || row.Entity != target.Manifest.Entity || row.Name != target.Manifest.Name
                || row.QueryType != 2 || row.Managed || row.State != 1 || row.FetchXml != UiXmlCanonicalizer.Normalize(expected)
                || !scope.IncludedIds.Contains(id))
                throw new InvalidDataException("Written main form changed before publication.");
        }
    }

    /// <summary>
    /// 只讀實際發布表的兩來源 UI，不要求 view 計畫或平台方案／產品對照；保留 legacy schema 命令。
    /// 與 UI 部署共用同一嚴格分頁、正式身份、型別及 XML 容量驗證，空範圍不送查詢。
    /// </summary>
    internal static UiViewScope ReadPublicationScope(IOrganizationService service, IEnumerable<string> names, CancellationToken ct)
    {
        var entities = names.Order(StringComparer.Ordinal).ToArray();
        if (entities.Length > 256 || entities.Distinct(StringComparer.Ordinal).Count() != entities.Length ||
            entities.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 128 ||
                !name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')))
            throw new InvalidDataException("Invalid UI publication entity scope.");
        var published = new List<UiViewState>();
        var unpublished = new List<UiViewState>();
        long bytes = 0;
        foreach (var type in ComponentTypes)
        {
            if (entities.Length == 0) break;
            var query = new QueryExpression(type) { ColumnSet = new ColumnSet(type == "savedquery" ? ViewColumns : FormColumns) };
            query.Criteria.AddCondition(type == "savedquery" ? "returnedtypecode" : "objecttypecode", ConditionOperator.In, entities.Cast<object>().ToArray());
            published.AddRange(ReadRows(service, query, false, ct, ref bytes).Select(row => Project(row, entities)));
            unpublished.AddRange(ReadRows(service, query, true, ct, ref bytes).Select(row => Project(row, entities)));
        }
        return new UiViewScope(Guid.Empty, "", Guid.Empty, Array.Empty<Guid>(), published.AsReadOnly(), unpublished.AsReadOnly(), bytes);
    }

    /// <summary>
    /// 新表建立後立即捕捉其原生 UI，再加入同命令基準；累計最多每型別4096列、16MiB XML。
    /// 只合併已通過嚴格讀取的純值，不從發布前任意新元件擴張允許集合，沒有跨命令快取。
    /// </summary>
    internal static UiViewScope AppendPublicationScope(UiViewScope baseline, UiViewScope native)
    {
        if (native.XmlBytes > 16 * 1_048_576L - baseline.XmlBytes ||
            ComponentTypes.Any(type =>
                baseline.Published.Count(row => row.Type == type) + native.Published.Count(row => row.Type == type) > 4096 ||
                baseline.Unpublished.Count(row => row.Type == type) + native.Unpublished.Count(row => row.Type == type) > 4096))
            throw new InvalidDataException("UI publication baseline exceeds its bounded budget.");
        return baseline with { Published = baseline.Published.Concat(native.Published).ToArray(),
            Unpublished = baseline.Unpublished.Concat(native.Unpublished).ToArray(), XmlBytes = baseline.XmlBytes + native.XmlBytes };
    }

    /// <summary>
    /// 無 UI 計畫沒有修改既有 UI 的權限；兩來源各對首寫前基準逐 ID／hash 比較，
    /// 即使兩來源同時漂移亦拒絕。新表只允許建立回應後立即擷取的原生 UI 精確內容。
    /// </summary>
    internal static void CheckUnchangedPublicationScope(UiViewScope baseline, UiViewScope current, CancellationToken ct,
        IReadOnlyList<Guid>? newSavedQueries = null)
    {
        // 只有已由正式 UI 計畫及 SDK 建立回應核對的本輪 savedquery ID 可略過；
        // 同 ID 的原生表單、既有檢視及其他元件仍須完整比對。
        var approved = newSavedQueries?.ToHashSet() ?? [];
        CheckRows(baseline.Published, current.Published);
        CheckRows(baseline.Unpublished, current.Unpublished);

        // 每個來源只掃一次，避免每列對完整集合執行 Single 的平方成本。
        void CheckRows(IReadOnlyList<UiViewState> before, IReadOnlyList<UiViewState> after)
        {
            var values = new Dictionary<(string Type, Guid Id), string>();
            foreach (var row in before)
            {
                ct.ThrowIfCancellationRequested();
                if (!values.TryAdd((row.Type, row.Id), row.Hash)) throw new InvalidDataException("Duplicate UI baseline identity.");
            }
            if (before.Any(row => row.Type == "savedquery" && approved.Contains(row.Id)))
                throw new InvalidDataException("An existing UI component cannot be treated as newly created.");
            foreach (var row in after)
            {
                ct.ThrowIfCancellationRequested();
                if (row.Type == "savedquery" && approved.Contains(row.Id)) continue;
                if (!values.Remove((row.Type, row.Id), out var hash) || hash != row.Hash)
                    throw new InvalidDataException("Unapproved UI changed during schema apply.");
            }
            if (values.Count != 0) throw new InvalidDataException("UI publication scope changed during schema apply.");
        }
    }

    /// <summary>盤點受管 UI。只有 G5 的已發布前置重驗可在 G3 盤點時保留核定的 G4 外殼。</summary>
    internal static UiViewScope ReadScope(IOrganizationService service, SchemaDefinition definition, SchemaSnapshot metadata,
        CancellationToken ct, bool publishedOnly = false, bool includeG4ViewRoots = false, bool standaloneVerify = false)
    {
        var entities = definition.Entities.Select(row => row.LogicalName)
            .Intersect(metadata.Entities.Select(row => row.LogicalName), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var published = new List<UiViewState>();
        var unpublished = new List<UiViewState>();
        long xmlBytes = 0;
        foreach (var type in ComponentTypes)
        {
            if (entities.Length == 0) break;
            var query = new QueryExpression(type) { ColumnSet = new ColumnSet(type == "savedquery" ? ViewColumns : FormColumns) };
            query.Criteria.AddCondition(type == "savedquery" ? "returnedtypecode" : "objecttypecode", ConditionOperator.In, entities.Cast<object>().ToArray());
            var publishedRows = ReadRows(service, query, false, ct, ref xmlBytes);
            published.AddRange(ProjectRows(service, definition, publishedRows, entities, false, ct, ref xmlBytes));
            if (!publishedOnly)
            {
                var unpublishedRows = ReadRows(service, query, true, ct, ref xmlBytes);
                unpublished.AddRange(ProjectRows(service, definition, unpublishedRows, entities, true, ct, ref xmlBytes));
            }
        }
        if (publishedOnly) unpublished.AddRange(published);
        var solutions = ReadRows(service, new QueryExpression("solution")
        {
            ColumnSet = new ColumnSet("solutionid", "uniquename", "version", "publisherid", "ismanaged"),
            Criteria = new FilterExpression { Conditions = { new ConditionExpression("uniquename", ConditionOperator.Equal, SolutionName) } }
        }, false, ct, ref xmlBytes);
        if (solutions.Count > 1 || solutions.Any(row => row.GetAttributeValue<string>("uniquename") != SolutionName
                || row.GetAttributeValue<bool>("ismanaged")))
            throw new InvalidDataException("UI solution identity is ambiguous or managed.");
        var solution = solutions.SingleOrDefault();
        var included = solution is null ? new List<Entity>() : ReadRows(service, new QueryExpression("solutioncomponent")
        {
            ColumnSet = new ColumnSet("solutioncomponentid", "objectid", "componenttype", "rootcomponentbehavior", "rootsolutioncomponentid"),
            Criteria = new FilterExpression
            {
                Conditions =
                {
                    new ConditionExpression("solutionid", ConditionOperator.Equal, solution.Id),
                    new ConditionExpression("componenttype", ConditionOperator.In, 1, 26, 60)
                }
            }
        }, false, ct, ref xmlBytes);
        var includedIds = new List<Guid>();
        var roots = new Dictionary<Guid, Entity>();
        foreach (var row in included)
        {
            ct.ThrowIfCancellationRequested();
            var objectId = row.GetAttributeValue<Guid>("objectid");
            if (objectId == Guid.Empty)
                throw new InvalidDataException("UI solution component identity is invalid.");
            switch (row.GetAttributeValue<OptionSetValue>("componenttype")?.Value)
            {
                case 1 when !row.Attributes.ContainsKey("rootsolutioncomponentid")
                    && row.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value is 1 or 2
                    && roots.TryAdd(objectId, row):
                    break;
                case 26:
                case 60:
                    includedIds.Add(objectId);
                    break;
                default:
                    throw new InvalidDataException("UI solution entity root metadata is invalid.");
            }
        }
        if (includedIds.Distinct().Count() != includedIds.Count)
            throw new InvalidDataException("UI solution component identity is invalid.");
        var knownEntities = metadata.Entities.ToDictionary(entity => entity.LogicalName, entity => entity.Id, StringComparer.Ordinal);
        var shells = definition.Views.Select(view => view.Entity)
            .Concat(definition.Forms.Select(form => form.Entity))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(entity =>
            {
                var id = knownEntities.GetValueOrDefault(entity);
                return roots.Remove(id, out var root)
                    ? new UiEntityShell(entity, id, root.Id, root.GetAttributeValue<OptionSetValue>("rootcomponentbehavior").Value)
                    : new UiEntityShell(entity, id, Guid.Empty, null);
            }).ToArray();
        var retainedRoots = metadata.Organization == G2KeyColumnPhase.Organization
            ? knownEntities.Where(entity => G2ProductPhase.IsOtherUiPhase(definition, entity.Key) ||
                metadata.OrganizationId == SchemaChangeOrderBatch.TestOrganizationId &&
                IsLaterPublishedRoot(definition.PhaseScope, entity.Key, publishedOnly, standaloneVerify) ||
                includeG4ViewRoots && publishedOnly && definition.PhaseScope == G3ProductPhase.Option && G5ProductPhase.IsG4ViewRoot(entity.Key))
                .Select(entity => entity.Value).ToHashSet()
            : [];
        if (roots.Any(root => !retainedRoots.Contains(root.Key) ||
                root.Value.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value != 2))
            throw new InvalidDataException("UI solution includes an unapproved entity root.");
        return new UiViewScope(solution?.Id ?? Guid.Empty, solution?.GetAttributeValue<string>("version") ?? "",
            solution?.GetAttributeValue<EntityReference>("publisherid")?.Id ?? Guid.Empty,
            Array.AsReadOnly(includedIds.Order().ToArray()), published.OrderBy(row => row.Type, StringComparer.Ordinal).ThenBy(row => row.Id).ToArray(),
            unpublished.OrderBy(row => row.Type, StringComparer.Ordinal).ThenBy(row => row.Id).ToArray(), xmlBytes)
        { EntityShells = Array.AsReadOnly(shells) };
    }

    /// <summary>
    /// 每頁最多二百五十六列、每查詢十六頁，續頁 cookie 最多十六 KiB UTF-8；即使每頁僅一列也不得送第十七次 SDK 查詢。
    /// 先限 cookie 字元數再計位元組，避免超大回應造成額外無界掃描；末頁 cookie 亦受同一上限。
    /// 候選、身份與 cookie 集合只活到本次讀取結束，空續頁、重複 cookie／ID 或任何超量整份拒絕，不回部分結果。
    /// </summary>
    private static List<Entity> ReadRows(IOrganizationService service, QueryExpression query, bool unpublished,
        CancellationToken ct, ref long xmlBytes)
    {
        var rows = new List<Entity>();
        var ids = new HashSet<Guid>();
        var cookies = new HashSet<string>(StringComparer.Ordinal);
        query.PageInfo = new PagingInfo { Count = 256, PageNumber = 1 };
        // query 僅由本類建立；第二個發布來源沿用原範圍與唯一排序，不能重複追加相同欄位。
        if (query.Orders.Count == 0)
            query.AddOrder(query.EntityName == "systemform" ? "formid" : query.EntityName + "id", OrderType.Ascending);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = query.EntityName == "systemform" ? UiFormXmlReader.ReadPage(service, query, unpublished, ct) : unpublished
                ? (service.Execute(new RetrieveUnpublishedMultipleRequest { Query = query }) as RetrieveUnpublishedMultipleResponse)?.EntityCollection
                : service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (page is null || page.Entities.Count > 256 || page.PagingCookie is { } cookie
                && (cookie.Length > MaximumCookieBytes || Encoding.UTF8.GetByteCount(cookie) > MaximumCookieBytes))
                throw new InvalidDataException("Invalid UI metadata page.");
            foreach (var row in page.Entities)
            {
                if (row.Id == Guid.Empty || row.LogicalName != query.EntityName || !ids.Add(row.Id) || rows.Count >= 4096)
                    throw new InvalidDataException("Invalid, duplicate or excessive UI component identity.");
                foreach (var column in new[] { "formxml", "fetchxml", "layoutxml" })
                {
                    var count = Encoding.UTF8.GetByteCount(row.GetAttributeValue<string>(column) ?? "");
                    xmlBytes += count;
                    if (count > 1_048_576 || xmlBytes > 16 * 1_048_576)
                        throw new InvalidDataException("UI XML exceeds its per-column or complete-scope budget.");
                }
                rows.Add(row);
            }
            if (!page.MoreRecords) return rows;
            if (page.Entities.Count == 0 || query.PageInfo.PageNumber >= MaximumPages
                || string.IsNullOrWhiteSpace(page.PagingCookie) || !cookies.Add(page.PagingCookie))
                throw new InvalidDataException("Incomplete UI metadata paging.");
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>
    /// 複製 UI metadata 到命令純值；完整 XML 僅供比對，證據與 ledger 使用其 SHA-256。
    /// systemform.formactivationstate 是 Picklist，SDK 使用 OptionSetValue；僅複製 Value，
    /// 不保留 SDK 參照，缺值或錯型別立即拒絕，避免以未知狀態繼續規劃或掩蓋回應契約錯誤。
    /// </summary>
    /// <exception cref="InvalidDataException">範圍、XML 預算或表單狀態型別不符，整個候選不可發布。</exception>
    private static UiViewState Project(Entity row, string[] scope)
    {
        var isView = row.LogicalName == "savedquery";
        var entity = row.GetAttributeValue<string>(isView ? "returnedtypecode" : "objecttypecode") ?? "";
        if (!scope.Contains(entity, StringComparer.Ordinal)) throw new InvalidDataException("UI metadata returned an out-of-scope entity.");
        var fetch = row.GetAttributeValue<string>(isView ? "fetchxml" : "formxml") ?? "";
        var layout = isView ? row.GetAttributeValue<string>("layoutxml") ?? "" : "";
        if (fetch.Length > 1_048_576 || layout.Length > 1_048_576) throw new InvalidDataException("UI XML exceeds its budget.");
        if (isView)
        {
            fetch = UiXmlCanonicalizer.Normalize(fetch);
            layout = UiXmlCanonicalizer.Normalize(layout);
        }
        var state = isView ? row.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? -1
            : row.Attributes.TryGetValue("formactivationstate", out var rawState) && rawState is OptionSetValue activationState
                ? activationState.Value
                : throw new InvalidDataException("Form activation state must be an SDK choice value.");
        var candidate = new UiViewState(row.Id, row.LogicalName, entity, row.GetAttributeValue<string>("name") ?? "",
            isView ? row.GetAttributeValue<int>("querytype") : row.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1,
            isView && row.GetAttributeValue<bool>("isdefault"), state, row.GetAttributeValue<bool>("ismanaged"), fetch, layout, "");
        return candidate with { Hash = SchemaFiles.HashValue(candidate) };
    }

    /// <summary>scope 指紋只存元件正式身份／hash，不把表單本文複製到計畫或紀錄。</summary>
    private static string ScopeHash(UiViewScope scope) => SchemaFiles.HashValue(new
    {
        scope.SolutionId, scope.SolutionVersion, scope.PublisherId, scope.IncludedIds, scope.EntityShells,
        Published = scope.Published.Select(row => new { row.Id, row.Type, row.Entity, row.Hash }),
        Unpublished = scope.Unpublished.Select(row => new { row.Id, row.Type, row.Entity, row.Hash })
    });

    /// <summary>每次使用 server 正式主鍵及物件類型產生 LayoutXml，不以新建時的暫存值代替。</summary>
    private static GeneratedView Generate(IOrganizationService service, SchemaDefinition definition, SchemaView view, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest { LogicalName = view.Entity, EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = true });
        ct.ThrowIfCancellationRequested();
        var entity = (response as RetrieveEntityResponse)?.EntityMetadata;
        if (entity?.MetadataId is not { } id || id == Guid.Empty || entity.LogicalName != view.Entity
            || entity.ObjectTypeCode is not > 0 || string.IsNullOrWhiteSpace(entity.PrimaryIdAttribute))
            throw new InvalidDataException("View entity metadata has no authoritative identity.");
        return ViewDefinitions.Generate(definition, view, primaryId: entity.PrimaryIdAttribute, objectTypeCode: entity.ObjectTypeCode.Value);
    }

    /// <summary>使用本次 schema 與組織語言產生表單 XML，不保存或快取任何 SDK 狀態。</summary>
    private static string GenerateForm(SchemaDefinition definition, FormManifest form, SchemaSnapshot metadata)
    {
        if (metadata.LanguageCode <= 0)
            throw new InvalidDataException("Organization language is unavailable for form generation.");
        return FormXmlGenerator.Generate(definition, form, metadata.LanguageCode);
    }

    /// <summary>用完整標籤保留 G1 清單表單的所有語意，包含標籤文字和語言碼。</summary>
    private static string NormalizeForm(SchemaDefinition definition, FormManifest form, SchemaSnapshot metadata) =>
        UiXmlCanonicalizer.Normalize(GenerateForm(definition, form, metadata));

    /// <summary>
    /// 一般批次盤點仍提供型別與正式身份。只對清單的同名主表單另讀完整 XML，
    /// 兩來源與原批次欄位共用容量上限。借用目前服務，沒有快取或額外租約。
    /// </summary>
    private static List<UiViewState> ProjectRows(IOrganizationService service, SchemaDefinition definition, List<Entity> rows,
        string[] entities, bool unpublished, CancellationToken ct, ref long xmlBytes)
    {
        var projected = new List<UiViewState>(rows.Count);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.LogicalName == "systemform" && definition.Forms.Any(form =>
                form.Entity == row.GetAttributeValue<string>("objecttypecode") && form.Name == row.GetAttributeValue<string>("name")))
            {
                var xml = UiFormXmlReader.ReadWithLabels(service, row.Id, unpublished, ct);
                xmlBytes += Encoding.UTF8.GetByteCount(xml);
                if (xmlBytes > 16L * 1024 * 1024) throw new InvalidDataException("Labeled forms exceed the UI snapshot budget.");
                row["formxml"] = UiXmlCanonicalizer.Normalize(xml);
            }
            projected.Add(Project(row, entities));
        }
        return projected;
    }

    /// <summary>
    /// 只處理本次已確認的正式元件；D365 9.1 對 entity 的空設定清單產生 shell，
    /// null 則保留 metadata。子檢視不帶該設定；兩者皆不自動加入其他必要元件。
    /// </summary>
    private static void Include(IOrganizationService service, int type, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = new AddSolutionComponentRequest
        {
            ComponentType = type, ComponentId = RequireId(id), SolutionUniqueName = SolutionName,
            AddRequiredComponents = false, DoNotIncludeSubcomponents = type == 1
        };
        if (type == 1) request.IncludedComponentSettingsValues = Array.Empty<string>();
        if (service.Execute(request) is not AddSolutionComponentResponse)
            throw new InvalidDataException("Unexpected UI component response.");
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>產品來自已驗證 server 組織；未知組織拒絕，不能拿呼叫端任意 Product 作授權。</summary>
    private static string Product(string organization) => organization switch
    {
        "goodshepherd20" => "GoodShepherd2", "construction" => "GoodButler", "association" => "GoodGuild",
        _ => throw new InvalidDataException("UI layer organization is not approved.")
    };

    /// <summary>元件身份必須取 SDK 正式回應；缺少時停止而不製造臨時替代 ID。</summary>
    private static Guid RequireId(Guid id) => id != Guid.Empty ? id : throw new InvalidDataException("UI component has no stable identity.");
}
