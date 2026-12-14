/*
 * 檔案整體說明
 *
 * 目的與定位：本檔是 SpeechMessage.Dynamics.Deployment 結構部署流程的檔案與序列化邊界。
 * CX-017 的離線候選只允許明示既有 Contact 新欄稽核；欄位與鍵的精確契約由該階段驗證。
 * G2-0 完整批次只由固定產品清單顯式選取，獨立驗證作用階段、查閱目標、四新表與八既有表，沿用有界讀取與查核。
 * G3-0 與 G4-0 分別載入第 11、12 階段清單。CR-A-015 另有 goodshepherd20 專用 lifecycle-persistence loader，
 * 並嚴格限五張旁表及 account.new_trialgeneration。G3 的續作計畫以同一有界檔案快照解析及雜湊。G4 帳務平台檔保留在平台資料夾，
 * 一般分層列舉忽略該指定檔，G4平台部署有獨立前置核對。既有表變更單則由同一 loader 讀取其 schema 欄位／鍵清冊；合批 plan 與 Published readback 摘要均逐項輸出來源單號；完成讀回的元件另外按原件列出正式 ID。
 * G5-0 的第 13 階段同樣單獨載入，並再驗問卷匿名及專屬檢視。
 * 它把人工維護的 schema 清單與審核過的 schema-plan.json 轉為可規劃的純值；自訂 BigInt 與 UniqueIdentifier 欄一律拒絕，Boolean 僅限 CR-A-011，DateOnly 僅限核准 G3、G4 平台清單或 CR-A-012 欄位。
 * R2-C-024 以獨立固定載入器只選取 G2-2 週報的一個新增欄位，避免套用完整 phase 10。
 * R2-C-024 後續 persistence scope 將剩餘週報欄及快照表另行固定載入，保留已完成欄位的獨立 plan／回執。
 * 它把人工維護的 schema 清單與審核過的 schema-plan.json 轉為可規劃的純值；BigInt 與 UniqueIdentifier 僅供讀取既有 metadata，不允許建立自訂欄，Boolean 僅限核定清單，DateOnly 僅限核准 G3、G4 平台與有明列欄位的共用變更單或 CR-A-012。CR-B-016 兩個預約日保留 UserLocal 行為。
 * 並把完整 metadata 快照、計畫 JSON 與可閱讀摘要寫成可保留的本機證據；不連 D365、不執行部署。
 * SchemaDeploymentCli 負責路由、白名單與可信路徑，SchemaPlanner 負責即時組織差異與 plan 雜湊核對，
 * SchemaDeploymentEngine 只有在本檔的 before snapshot 已成功 flush 並關閉後，才可發出新增請求。
 *
 * 主要功能與流程：Load 讀取最多 1 MiB 的 schema，ReadPlan 讀取最多 4 MiB 的 plan；
 * 共用的 Read<T> 開啟檔案後再次核對大小，解析深度最多 32，拒絕未知及重複 JSON 屬性。問卷續作回執在同一 handle 驗固定雜湊。
 * Validate 逐一確認固定 solution／publisher／new 前綴、ActivePhase範圍、各 phase 或變更單清冊提供的精確實體白名單、欄位身份與唯一性、
 * 進入既有實體白名單輔助函式前先確認Fields／Keys不為null；null集合與其他結構錯誤一律轉成受控資料錯誤，
 * 型別／長度／phase／lookup 目標與明列Merge、選項數值與索引欄位；CR-A-012 的額外型別支援仍受專用實體欄位清冊限制。主要名稱及key欄位必須在active phase內，不能引用未啟用欄。
 * 分層讀取先驗每檔的結構，lookup 目標與主名稱欄位存在性留到完整組合後驗證，允許同層檔案延伸新表；
 * 跨層僅精確允許 goodshepherd20 的 goodshepherd 層延伸 account 四個核定生命週期欄位；
 * 此特例不能加入未知欄位、重複平台欄位、鍵或變更實體 metadata，其餘跨層重複實體仍拒絕。
 * 單檔 Load／Hash 與合併完成後的 Validate 仍拒絕任何未宣告目標，未驗證的局部層不會公開回傳。
 * G2 鍵欄階段精確驗證六欄的完整定義，讓既有表可在啟用新索引前先完成補值。
 * 層級檢視只合併一次，實體／檢視名稱不得重複；舊式not-null欄位與具型別條件欄位都須存在於清單，
 * 合批選項與 CR-A-020／021／022 新欄另核對稽核白名單，計畫及讀回逐值保留編號與核定標籤。
 * choice/in值須來自選項定義，相對日期運算子與跨度有固定白名單及範圍。
 * 新實體可篩選系統使用中狀態，G2 期限比較僅允許核定欄位，並對本年度運算子拒絕值參數。
 * 表單 manifest 僅由 layers.json 的已選 layer 載入一次，完整組合後限定新實體與其 phase 內欄位；空forms不輸出，維持既有canonical hash。
 * 非教會產品即使誤載了平台內的教會實體仍會拒絕，隔離不只依賴設定檔目前剛好正確。
 * 第 11 階段歷史讀回限兩端原始位元組符合封存雜湊，沿用同一串流的有界解析。
 * Hash 與 HashValue 對已辨識的純結構計算 SHA-256；它們用於完整性與漂移檢查，不代表使用者授權。
 * WriteNew 與 WritePlanMarkdown 共用 WriteContent，以 UTF-8 無 BOM、CRLF 輸出，最多 100 MiB。
 *
 * 擁有權、隔離與失敗處理：每次讀取獨佔 FileStream／JsonDocument，離開方法即 Dispose；
 * 每次寫入先以 CreateNew 建立操作專屬暫存檔，Flush(true)、關閉，再以禁止覆寫的 File.Move 發布。
 * 舊證據不得截斷或覆蓋；失敗不回傳半份 JSON，暫存檔由同一操作 finally 清理，例外向命令共用告警入口傳遞。
 * 本檔沒有租戶結果快取、背景工作、timer 或 request 狀態；唯一共用內容是固定 JSON 規約、
 * 固定名稱文法與不可變系統文字表。部署摘要不建立假教會 context，也不讀教會覆寫或秘密。
 * 路徑的組織授權與祖先 link／junction 檢查由 CLI 完成；本檔的檔案檢查不能取代該信任邊界。
 *
 * 維護與驗證：修改 JSON 規約、預算、命名或 hash 時，必須同步重驗 SchemaDefinitionTests、
 * SchemaPlannerTests、SchemaEngineTests 與 SchemaCliTests。尤其保留未知／重複輸入拒絕、
 * plan 漂移、before snapshot 先落檔、禁止覆寫與 UTF-8／CRLF 斷言。摘要文字只改正式 resx，
 * 再由 I18nCheck 產生資源並執行 verify；不能為通過而提高棘輪或手改生成檔。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using SpeechMessage.Dynamics.Deployment.Ui;
using SpeechMessage.Localization;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>單操作擁有的有界結構檔案入口；嚴格JSON與完整唯一性驗證先於任何SDK讀寫，hash只涵蓋已辨識定義。</summary>
internal static class SchemaFiles
{
    /// <summary>固定型別契約與深度，不忽略未知欄位或將大小寫錯誤靜默轉成預設值。</summary>
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32,
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { PreserveLegacyDefinitionShape } }
    };
    /// <summary>
    /// 舊結構沒有 views 或 forms 欄位；僅在空集合時省略，以保留既有 canonical hash。
    /// 非空檢視與表單 manifest 完整參與雜湊，讀取仍使用原嚴格未知欄位及重複屬性檢查，不省略任何有效候選。
    /// </summary>
    private static void PreserveLegacyDefinitionShape(JsonTypeInfo info)
    {
        if (info.Type == typeof(SchemaDefinition))
        {
            info.Properties.Single(property => property.Name == "views").ShouldSerialize =
                static (_, value) => value is IReadOnlyList<SchemaView> { Count: > 0 };
            info.Properties.Single(property => property.Name == "forms").ShouldSerialize =
                static (_, value) => value is IReadOnlyList<FormManifest> { Count: > 0 };
        }
    }
    /// <summary>固定資料庫名稱文法附逾時，不保存任何來源文字或caller狀態。</summary>
    private static readonly Regex Name = new("^new_[a-z][a-z0-9_]{0,79}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    /// <summary>僅公開Dataverse固定稽核日期欄位供view排序與相對日期篩選，不接受任意系統欄位。</summary>
    private static readonly HashSet<string> ViewSystemDateFields = new(StringComparer.Ordinal) { "createdon", "modifiedon" };
    /// <summary>固定生成資源的不可變系統表，無scope、request或教會覆寫，可安全共用且沒有背景資源。</summary>
    private static readonly SystemTextTable Texts = new();

    /// <summary>讀取最多1MiB的UTF-8定義，不追蹤symlink檔；stream只在此呼叫存活，解析失敗也確定釋放。</summary>
    /// <param name="path">Host選定的結構清單路徑，不是資料或credential來源。</param>
    /// <returns>已完整驗證的純結構候選，僅供本次命令使用。</returns>
    internal static SchemaDefinition Load(string path)
    {
        var definition = Read<SchemaDefinition>(path, 1_048_576);
        Validate(definition);
        return definition;
    }

    /// <summary>讀取變更單自帶的新表與既有表只新增清冊；呼叫端仍須核對固定 schema 根、目標組織與部署鎖。</summary>
    internal static SchemaDefinition LoadChangeOrder(string path)
    {
        var definition = Read<SchemaDefinition>(path, 1_048_576);
        Validate(definition);
        SchemaAddOnlyScope.RequireDefinition(definition);
        return definition;
    }

    /// <summary>
    /// 讀取僅供本類別組合的局部層，驗證格式、身份與欄位約束；允許明確空產品層，
    /// 並把 lookup 目標存在性延到完整組合後確認，不能將此局部候選交給部署器。
    /// </summary>
    private static SchemaDefinition LoadLayer(string path)
    {
        var definition = Read<SchemaDefinition>(path, 1_048_576);
        Validate(definition, allowEmptyEntities: true, validateLookupTargets: false);
        return definition;
    }

    /// <summary>
    /// 依 organization 的分層清單載入並合併 schema。資料夾層可在同一 layer 分檔延伸實體，
    /// 不同 layer 重複實體、同名欄位或未列組織一律拒絕；所有檔案先讀成 operation-local
    /// 候選，完成衝突與 ownership／view／form 驗證後才回傳完整定義。
    /// </summary>
    internal static SchemaDefinition LoadForOrganization(string repositoryRoot, string organization)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(organization);
        var schemaRoot = Path.GetFullPath(Path.Combine(repositoryRoot, "d365", "schema"));
        var layerPath = Path.Combine(schemaRoot, "layers.json");
        var layerManifest = ReadLayerManifest(layerPath);
        if (!layerManifest.Organizations.TryGetValue(organization, out var layers) || layers.Count == 0)
            throw new InvalidDataException("Organization has no approved schema layers.");

        var definitions = new List<(string Layer, bool Folder, SchemaDefinition Definition)>();
        foreach (var layer in layers)
        {
            if (!IsLayerName(layer)) throw new InvalidDataException("Schema layer name is invalid.");
            var folder = Path.Combine(schemaRoot, layer);
            var folderFiles = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.schema.json", SearchOption.TopDirectoryOnly)
                    .Where(path => layer != "platform" || !string.Equals(Path.GetFileName(path), G4ProductPhase.PlatformFile, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            if (folderFiles.Length != 0)
            {
                foreach (var file in folderFiles)
                    definitions.Add((layer, true, LoadLayer(file)));
                continue;
            }

            var filePath = Path.Combine(schemaRoot, layer + ".schema.json");
            if (!File.Exists(filePath))
                throw new InvalidDataException("Approved schema layer is missing.");
            definitions.Add((layer, false, LoadLayer(filePath)));
        }

        if (definitions.Count == 0) throw new InvalidDataException("Schema layer composition is empty.");
        var first = definitions[0].Definition;
        var entities = new List<SchemaEntity>();
        var entityLayers = new Dictionary<string, string>(StringComparer.Ordinal);
        var views = new List<SchemaView>();
        var viewLayers = new HashSet<string>(StringComparer.Ordinal);
        var forms = new List<FormManifest>();
        var formLayers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in definitions)
        {
            var definition = item.Definition;
            if (definition.SchemaVersion != first.SchemaVersion || definition.ActivePhase != first.ActivePhase ||
                definition.Solution != first.Solution || definition.Publisher != first.Publisher ||
                definition.Prefix != first.Prefix)
                throw new InvalidDataException("Schema layers have incompatible identities.");
            if (definition.Forms is null || definition.Forms.Count != 0)
                throw new InvalidDataException("Form manifests must be declared in the organization layer manifest.");

            foreach (var entity in definition.Entities)
            {
                var existingIndex = entities.FindIndex(candidate => candidate.LogicalName == entity.LogicalName);
                if (existingIndex < 0)
                {
                    entityLayers.Add(entity.LogicalName, item.Layer);
                    entities.Add(entity);
                }
                else if (!item.Folder || !string.Equals(entityLayers[entity.LogicalName], item.Layer, StringComparison.Ordinal))
                {
                    if (!IsApprovedLifecycleExtension(organization, entityLayers[entity.LogicalName], item.Layer, entity))
                        throw new InvalidDataException("Schema entity is duplicated across layers.");
                    entities[existingIndex] = MergeFolderEntity(entities[existingIndex], entity);
                }
                else
                {
                    entities[existingIndex] = MergeFolderEntity(entities[existingIndex], entity);
                }
            }

            if (viewLayers.Add(item.Layer) && layerManifest.Views.TryGetValue(item.Layer, out var layerViews))
                views.AddRange(layerViews);
            if (formLayers.Add(item.Layer) && layerManifest.Forms.TryGetValue(item.Layer, out var layerForms))
                forms.AddRange(layerForms);
        }

        var merged = first with
        {
            Entities = Array.AsReadOnly(entities.ToArray()),
            Views = Array.AsReadOnly(views.ToArray()),
            Forms = Array.AsReadOnly(forms.ToArray())
        };
        Validate(merged);
        ValidateLayeredContract(merged, organization);
        return merged;
    }

    /// <summary>
    /// 讀取版控固定的 G2-0 產品清單，拒絕變更路徑範圍。載入的範圍身分參與計畫雜湊。
    /// </summary>
    internal static SchemaDefinition LoadG2ProductPhase(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, "d365", "schema", "goodshepherd.phase10.candidate.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        if (source.PhaseScope is not null)
            throw new InvalidDataException("The G2 product manifest cannot specify its deployment scope.");
        var definition = source with { PhaseScope = G2ProductPhase.Option };
        Validate(definition);
        return definition;
    }

    /// <summary>
    /// 讀取固定第 11 階段清單和專屬檢視。舊版清單不得直接指定作用階段，
    /// 同一套有界路徑及嚴格 JSON 驗證在任何純值規劃或 SDK 讀取前完成。
    /// </summary>
    internal static SchemaDefinition LoadG3ProductPhase(string repositoryRoot) =>
        LoadIsolatedProductPhase(repositoryRoot, "goodshepherd.phase11.schema.json", G3ProductPhase.Option, G3ProductPhase.ViewLayer);

    /// <summary>讀取唯一 CR-A-011 欄鍵候選，載入器不接受呼叫端提供另一個 schema 路徑。</summary>
    internal static SchemaDefinition LoadCrA011VenueBooking(string repositoryRoot) =>
        Load(Path.Combine(repositoryRoot, "d365", "schema", "cr-a-011-venue-booking.schema.json"));

    /// <summary>讀取唯一 CR-A-012 差勤結構清冊，不接受 CLI 指定任意既有表擴充路徑。</summary>
    internal static SchemaDefinition LoadCrA012LeaveTransaction(string repositoryRoot) =>
        Load(Path.Combine(repositoryRoot, "d365", "schema", "cr-a-012-leave-transaction.schema.json"));

    /// <summary>讀取唯一 CR-A-013 課程權威候選，不接受呼叫端替換固定 schema 路徑或工作範圍。</summary>
    internal static SchemaDefinition LoadCrA013CourseAuthority(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, "d365", "schema", "cr-a-013-course-authority.schema.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        if (source.PhaseScope is not null)
            throw new InvalidDataException("CR-A-013 schema cannot override its deployment scope.");
        var definition = source with { PhaseScope = CrA013CourseChangeOrder.Scope };
        Validate(definition);
        CrA013CourseChangeOrder.RequireScope(definition);
        return definition;
    }

    /// <summary>載入 R2-C-024 唯一週報路徑欄位，避免使用完整 phase 10 清單部署其他 G2 結構。</summary>
    internal static SchemaDefinition LoadR2C024WeeklyPath(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, "d365", "schema", "r2-c-024-weekly-path.schema.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        if (source.PhaseScope is not null)
            throw new InvalidDataException("R2-C-024 schema cannot override its deployment scope.");
        var definition = source with { PhaseScope = R2C024WeeklyPathChangeOrder.Scope };
        Validate(definition);
        R2C024WeeklyPathChangeOrder.RequireScope(definition);
        return definition;
    }

    /// <summary>載入 R2-C-024 剩餘週報欄及快照表，並以固定 scope 與完整欄鍵清冊限制用途。</summary>
    internal static SchemaDefinition LoadR2C024WeeklyPersistence(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, "d365", "schema", "r2-c-024-weekly-persistence.schema.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        if (source.PhaseScope is not null)
            throw new InvalidDataException("R2-C-024 persistence schema cannot override its deployment scope.");
        var definition = source with { PhaseScope = R2C024WeeklyPersistenceChangeOrder.Scope };
        Validate(definition);
        R2C024WeeklyPersistenceChangeOrder.RequireScope(definition);
        return definition;
    }

    /// <summary>第 13 階段只從固定檔案和專用檢視分組載入；標準產品清單不能提前載入匿名結構。</summary>
    internal static SchemaDefinition LoadG5ProductPhase(string repositoryRoot) =>
        LoadIsolatedProductPhase(repositoryRoot, "goodshepherd.phase13.schema.json", G5ProductPhase.Option, G5ProductPhase.ViewLayer);

    /// <summary>組合專用階段的表與 UI。由部署器提供固定檔名；拒絕連結、內嵌覆寫及獨立分組的表單。</summary>
    private static SchemaDefinition LoadIsolatedProductPhase(string repositoryRoot, string manifestName, string scope, string viewLayer)
    {
        var root = Path.Combine(repositoryRoot, "d365", "schema");
        var path = Path.Combine(root, manifestName);
        var layerPath = Path.Combine(root, "layers.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        SchemaDeploymentCli.EnsureNoLinks(layerPath);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        var layers = ReadLayerManifest(layerPath);
        if (source.PhaseScope is not null || source.Views is not { Count: 0 } ||
            !layers.Views.TryGetValue(viewLayer, out var views) ||
            scope == G5ProductPhase.Option && layers.Forms.ContainsKey(viewLayer))
            throw new InvalidDataException("Scoped tables and views require their fixed manifest entries.");
        var definition = source with { PhaseScope = scope, Views = views };
        Validate(definition);
        return definition;
    }

    /// <summary>
    /// 只為三個測試產品組織讀取同一份 G4 平台候選，與預設分層與生命週期產品範圍隔離。
    /// 僅使用本機資料，組織與路徑先驗，JSON 解析完成並釋放資源後才回傳。
    /// </summary>
    internal static SchemaDefinition LoadG4PlatformPhase(string repositoryRoot, string organization)
    {
        if (!G4ProductPhase.IsPlatformOrganization(organization))
            throw new InvalidDataException("G4 platform definition is limited to the three test organizations.");
        var root = Path.Combine(repositoryRoot, "d365", "schema");
        var path = Path.Combine(root, "platform", G4ProductPhase.PlatformFile);
        var layerPath = Path.Combine(root, "layers.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        SchemaDeploymentCli.EnsureNoLinks(layerPath);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        var layers = ReadLayerManifest(layerPath);
        if (source.PhaseScope is not null || source.Views is not { Count: 0 } ||
            !layers.Views.TryGetValue(G4ProductPhase.ViewLayer, out var views))
            throw new InvalidDataException("G4 tables and views require their fixed manifest entries.");
        var definition = source with { PhaseScope = G4ProductPhase.PlatformScope, Views = views };
        Validate(definition);
        return definition;
    }

    /// <summary>
    /// 載入只新增選項的 G4 產品層候選，檢查舊清單仍保有相同的七個值與標籤。
    /// 這只證明版控，已發布標籤必須再以 CRM 本機匯出獨立讀回。
    /// </summary>
    internal static SchemaDefinition LoadG4LifecyclePhase(string repositoryRoot, string organization)
    {
        if (organization != "goodshepherd20")
            throw new InvalidDataException("G4 lifecycle definition is limited to the test product organization.");
        var path = Path.Combine(repositoryRoot, "d365", "schema", "goodshepherd.phase12.schema.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        if (source.PhaseScope is not null) throw new InvalidDataException("G4 lifecycle definition cannot override its scope.");
        var definition = source with { PhaseScope = G4ProductPhase.LifecycleScope };
        Validate(definition);
        var legacyField = LoadForOrganization(repositoryRoot, organization).Entities
            .Single(entity => entity.LogicalName == "account").Fields
            .Single(field => field.LogicalName == "new_lifecyclestatus");
        if (!legacyField.Options.SequenceEqual(definition.Entities[0].Fields[0].Options.Take(7)))
            throw new InvalidDataException("G4 lifecycle options cannot change any earlier value or label.");
        return definition;
    }

    /// <summary>載入僅限 goodshepherd20 的 CR-A-015 phase 12 續作帳本，不由一般 schema 搜尋自動套用。</summary>
    internal static SchemaDefinition LoadG4LifecyclePersistencePhase(string repositoryRoot, string organization)
    {
        if (organization != "goodshepherd20")
            throw new InvalidDataException("G4 lifecycle persistence is limited to goodshepherd20.");
        var path = Path.Combine(repositoryRoot, "d365", "schema", "goodshepherd.phase12-lifecycle-persistence.schema.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var source = Read<SchemaDefinition>(path, 1_048_576);
        if (source.PhaseScope is not null) throw new InvalidDataException("G4 lifecycle persistence definition cannot override its scope.");
        var definition = source with { PhaseScope = G4ProductPhase.LifecyclePersistenceScope };
        Validate(definition);
        G4ProductPhase.RequireLifecyclePersistenceScope(definition);
        var legacy = LoadForOrganization(repositoryRoot, organization);
        if (legacy.Entities.Single(entity => entity.LogicalName == "account").Fields.Any(field =>
                field.LogicalName == "new_trialgeneration"))
            throw new InvalidDataException("G4 lifecycle generation collides with an existing schema field.");
        return definition;
    }

    /// <summary>從固定 goodshepherd20 第一批定義合成第二批，保留既有欄位比對且獨立綁定計畫雜湊。</summary>
    internal static SchemaDefinition LoadG1SecondBatch(string repositoryRoot)
    {
        var definition = G1SecondBatch.Extend(LoadForOrganization(repositoryRoot, G1SecondBatch.Organization));
        Validate(definition);
        return definition;
    }

    /// <summary>讀取有界plan，不接受未知或重複屬性；語意與hash仍須由apply依即時server重驗。</summary>
    internal static SchemaPlan ReadPlan(string path) => Read<SchemaPlan>(path, 4 * 1024 * 1024);

    /// <summary>
    /// 以同一個唯讀 handle 讀取 G3 當輪剩餘計畫及原始檔 SHA-256，避免解析後再雜湊時被替換。
    /// JSON 僅可來自核准組織的 artifacts 根，呼叫端仍須在 SDK 連線與任何寫入前重算服務端計畫。
    /// </summary>
    /// <param name="path">goodshepherd20 artifacts 中唯讀規劃器產生的剩餘計畫。</param>
    /// <returns>嚴格解析後的 plan 及同一位元組快照的 SHA-256。</returns>
    internal static G3ObservedRemainingDocument ReadG3ObservedRemainingPlan(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = new FileInfo(path);
        const int maximumBytes = 8 * 1024 * 1024;
        if (!file.Exists || file.Length <= 0 || file.Length > maximumBytes ||
            (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("G3 observed plan is unavailable or outside its bounded budget.");

        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > maximumBytes)
            throw new InvalidDataException("G3 observed plan exceeds its bounded budget.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new InvalidDataException("G3 observed plan changed length during the read.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        RejectDuplicateProperties(document.RootElement);
        var plan = document.RootElement.Deserialize<SchemaPlanner.G3ObservedRemainingPlan>(Json)
            ?? throw new InvalidDataException("G3 observed plan is empty.");
        return new(plan, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>單次命令擁有的 G3 plan 值與同一份原始檔的雜湊，不保留 stream 或 mutable buffer。</summary>
    internal sealed record G3ObservedRemainingDocument(SchemaPlanner.G3ObservedRemainingPlan Plan, string Sha256);

    /// <summary>同一份雙來源問卷回執必須先以固定 SHA-256 驗原始 bytes，再進嚴格 JSON。
    /// 單一讀取 handle 防止驗證與解析打開不同檔，64 KiB 以內且不保存串流。</summary>
    internal static G5SurveyRecovery.Receipt ReadG5SurveyResidueReceipt(string path) =>
        Read<G5SurveyRecovery.Receipt>(path, 64 * 1024, G5SurveyRecovery.ReceiptSha256);

    /// <summary>受限接續作業讀原始完整before，最多100MiB與同一JSON深度；語意必須由原plan完整hash重新驗證，不把任意snapshot當授權。</summary>
    internal static SchemaSnapshot ReadBeforeSnapshot(string path) => Read<SchemaSnapshot>(path, 100 * 1024 * 1024);

    /// <summary>
    /// 只為歷史驗收重播週快照上線前的原配對。前檔摘要取自 12 月 6 日 verification.json，
    /// 後檔取自 12 月 7 日續作 after.sha256。摘要只識別原件，不提供部署授權。
    /// </summary>
    internal static (SchemaSnapshot Before, SchemaSnapshot After) ReadOriginalPhase11Pair(string before, string after) =>
        (Read<SchemaSnapshot>(before, 100 * 1024 * 1024, "B230867722540151C6DAD53F7C58E27581C3605DDF01055D0A0A7758756DEE36"),
         Read<SchemaSnapshot>(after, 100 * 1024 * 1024, "FB2FA29A26129601425B34AA8F43C37AFF638DE1F915D9DB3FA754CF37BD05CD"));

    /// <summary>只讀repo內固定P1-12合成fixture，使用相同嚴格JSON／4KiB預算；固定key及文化不可改成其他業務資料。</summary>
    internal static string ReadAcceptanceText(string path)
    {
        var fixture = Read<SchemaAcceptanceFixture>(path, 4096);
        if (fixture.Key != "Org.Level.Group" || fixture.Culture != "*" || string.IsNullOrWhiteSpace(fixture.Text) || fixture.Text.Length > 2000)
            throw new InvalidDataException("Acceptance fixture does not match the fixed P1 scope.");
        return fixture.Text;
    }

    /// <summary>同一份嚴格JSON入口，取得獨占讀handle後再次驗大小，防止FileInfo與open之間的替換繞過預算。</summary>
    private static T Read<T>(string path, long maximumBytes, string? expectedSha256 = null) where T : class
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length <= 0 || file.Length > maximumBytes || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Schema file is unavailable or outside its bounded budget.");
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > maximumBytes) throw new InvalidDataException("Schema file exceeds its bounded budget.");
        if (expectedSha256 is not null)
        {
            if (Convert.ToHexString(SHA256.HashData(stream)) != expectedSha256)
                throw new InvalidDataException("Schema evidence SHA-256 is different from the fixed receipt.");
            stream.Position = 0;
        }
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
        RejectDuplicateProperties(document.RootElement);
        return document.RootElement.Deserialize<T>(Json)
            ?? throw new InvalidDataException("Schema is empty.");
    }

    /// <summary>在命令獨占目錄以CreateNew寫暫存並flush到磁碟，關閉後才移成正式證據；故障不覆寫舊檔或留下半份JSON。</summary>
    /// <param name="directory">Host選定的本命令唯一目錄，不接受request輸入。</param><param name="name">程式固定檔名。</param>
    /// <param name="value">純metadata或計畫，不可含SDK/credential。</param><returns>新證據絕對路徑。</returns>
    internal static string WriteNew<T>(string directory, string name, T value)
        => WriteContent(directory, name, JsonSerializer.Serialize(value, Json));

    /// <summary>計畫以相同有界／CreateNew／flush契約輸出可人工掃讀的Markdown，不另開另一套不安全writer。</summary>
    internal static string WritePlanMarkdown(string directory, SchemaPlan plan)
    {
        var text = new StringBuilder("# " + Text("Title") + "\r\n\r\n");
        text.AppendLine("- " + Text("Organization") + ": " + plan.Organization);
        text.AppendLine("- " + Text("OrganizationId") + ": " + plan.OrganizationId.ToString("D"));
        text.AppendLine("- " + Text("SchemaHash") + ": " + plan.SchemaHash);
        text.AppendLine("- " + Text("Fingerprint") + ": " + plan.Fingerprint);
        text.AppendLine("- " + Text("PlanHash") + ": " + plan.Sha256);
        if (plan.ChangeOrderSources is { } sources)
        {
            text.AppendLine("\r\n## Change-order sources\r\n");
            foreach (var source in sources)
                text.AppendLine("- ChangeOrderId=" + source.ChangeOrderId + "; WorkPackage=" + source.WorkPackage +
                    "; SchemaHash=" + source.SchemaHash + "; SourcePlanSha256=" + source.PlanSha256);
        }
        text.AppendLine("- " + Text("Safety") + "\r\n\r\n## " + Text("Operations") + "\r\n");
        foreach (var operation in plan.Operations)
        {
            text.Append("- ").Append(operation.Kind).Append(": ").Append(operation.Entity).Append('.').Append(operation.Name);
            if (operation.OptionValue is int value && operation.ChangeOrderId is not null)
                text.Append("; optionValue=").Append(value).Append("; optionLabel=").Append(operation.OptionLabel);
            if (operation.ChangeOrderId is { } changeOrderId)
                text.Append("; ChangeOrderId=").Append(changeOrderId);
            if (operation.AdditionalChangeOrderIds is { } additional)
                text.Append("; AdditionalChangeOrderIds=").AppendJoin(", ", additional);
            text.AppendLine();
        }
        if (plan.RetainedOwnership is { } retained)
        {
            text.AppendLine("\r\n## Existing metadata ownership\r\n");
            foreach (var item in retained)
                text.AppendLine("- " + item.Entity + "; MetadataId=" + item.MetadataId.ToString("D")
                    + "; retained=" + item.Ownership + "; new-entity contract=UserOwned");
        }
        if (plan.Ui is { } ui)
        {
            text.AppendLine("\r\n## UI\r\n");
            text.AppendLine("- Solution: " + ui.Solution + "; Product: " + ui.Product + "; Version: " + ui.Version);
            text.AppendLine("- Fingerprint: " + ui.Fingerprint);
            foreach (var view in ui.Views)
                text.AppendLine("- " + (view.NeedsWrite ? view.Id == Guid.Empty ? "CreateView" : "UpdateView" : "VerifyView")
                    + ": " + view.Definition.Entity + "; " + view.Definition.Name + "; SavedQueryId=" + view.Id.ToString("D")
                    + "; Include=" + (!view.Included).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (plan.Operations.Count == 0) text.AppendLine("- " + Text("NoChanges"));
        text.AppendLine("\r\n## " + Text("Keys") + "\r\n");
        foreach (var key in plan.PendingKeys) text.AppendLine("- " + Text("Pending") + ": " + key);
        if (plan.PendingKeys.Count == 0) text.AppendLine("- " + Text("NoPending"));
        return WriteContent(directory, "schema-plan.md", text.ToString());
    }

    /// <summary>以受限共用writer保存合批Published讀回摘要，明列時間、snapshot fingerprint及每項來源變更單。</summary>
    /// <param name="directory">本命令唯一證據目錄。</param><param name="readback">同一Published snapshot重算的逐項讀回結果。</param>
    /// <returns>新建且已flush／關閉的Markdown證據路徑。</returns>
    internal static string WriteChangeOrderBatchReadbackMarkdown(string directory, SchemaChangeOrderBatchReadback readback)
    {
        var text = new StringBuilder("# " + Text("Title") + "\r\n\r\n");
        text.AppendLine("- Organization: " + readback.Organization);
        text.AppendLine("- OrganizationId: " + readback.OrganizationId.ToString("D"));
        text.AppendLine("- PlanSha256: " + readback.PlanSha256);
        text.AppendLine("- PublishedFingerprint: " + readback.PublishedFingerprint);
        text.AppendLine("- VerifiedUtc: " + readback.VerifiedUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        text.AppendLine("- ReadbackSha256: " + readback.Sha256);
        text.AppendLine("\r\n## Items\r\n");
        foreach (var item in readback.Items)
            text.AppendLine("- ChangeOrderId=" + item.ChangeOrderId + "; " + item.Kind + ": " + item.Entity + "." +
                item.Name + "; status=" + item.Status +
                (item.OptionValue is int value ? "; optionValue=" + value + "; optionLabel=" + item.OptionLabel : "") +
                (item.PublishedMetadataId is Guid component ? "; metadataId=" + component.ToString("D") : "") +
                (item.RelationshipId is Guid id ? "; relationshipId=" + id.ToString("D") : "") +
                (item.AdditionalChangeOrderIds is { } additional ? "; AdditionalChangeOrderIds=" + string.Join(", ", additional) : ""));
        return WriteContent(directory, "schema-change-order-batch-readback.md", text.ToString());
    }

    /// <summary>部署工具固定採繁中系統資源，不建立假的教會scope或讀任一租戶覆寫。</summary>
    private static string Text(string suffix) => Texts.GetText("zh-TW", new TextKey("Deployment.Schema.Plan." + suffix));

    /// <summary>所有格式共用一次性檔案owner，任一已存在檔案保持原樣，暫存檔不會被讀者當完整證據。</summary>
    private static string WriteContent(string directory, string name, string content)
    {
        if (name != Path.GetFileName(name) || name.Length == 0) throw new InvalidDataException("Invalid schema artifact name.");
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Artifact directory must not be a link.");
        var path = Path.GetFullPath(Path.Combine(directory, name));
        if (File.Exists(path)) throw new IOException("Schema artifact already exists.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var text = normalized.TrimEnd('\n').Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";
        if (Encoding.UTF8.GetByteCount(text) > 100 * 1024 * 1024) throw new InvalidDataException("Schema artifact exceeds its bounded budget.");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: false);
            return path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>對完整已辨識定義計算canonical hash；apply必須重算，清單任何有效變更使既有plan失效。</summary>
    /// <param name="definition">已驗證的操作候選。</param>
    /// <returns>固定大寫SHA-256，不含秘密或原始檔案路徑。</returns>
    internal static string Hash(SchemaDefinition definition)
    {
        Validate(definition);
        return HashValue(definition);
    }

    /// <summary>計畫、已驗證定義及純metadata共用同一JSON規約，所有buffer只活於單次hash，不保存或記錄內容。</summary>
    internal static string HashValue<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));

    /// <summary>逐層拒絕同物件重複屬性，避免last-write-wins把人工審核內容與反序列化結果分開。</summary>
    internal static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate JSON property.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }

    /// <summary>驗全部實體與欄位後才交規劃器；P8只額外允許兩張舊表的指定optional lookup，未知表或欄仍拒絕且不回顯輸入。</summary>
    internal static void Validate(SchemaDefinition definition) =>
        Validate(definition, allowEmptyEntities: false, validateLookupTargets: true);

    /// <summary>
    /// 共用 schema 驗證；僅私有 LoadLayer 可接受空層並延後跨層目標存在性。
    /// 所有公開於類別外的完整定義都必須驗目標，未知或漏載的表不能進入 planner。
    /// </summary>
    private static void Validate(SchemaDefinition definition, bool allowEmptyEntities, bool validateLookupTargets)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope == G2KeyColumnPhase.Option)
        {
            G2KeyColumnPhase.Validate(definition);
            return;
        }
        var g2Product = definition.PhaseScope == G2ProductPhase.Option;
        var g3Product = definition.PhaseScope == G3ProductPhase.Option;
        var g4Platform = definition.PhaseScope == G4ProductPhase.PlatformScope;
        var g4Lifecycle = definition.PhaseScope == G4ProductPhase.LifecycleScope;
        var g4LifecyclePersistence = definition.PhaseScope == G4ProductPhase.LifecyclePersistenceScope;
        var crA011 = definition.PhaseScope == G3VenueBookingChangeOrder.Scope;
        var crA012 = definition.PhaseScope == G3LeaveChangeOrder.Scope;
        var crA013 = definition.PhaseScope == CrA013CourseChangeOrder.Scope;
        var changeOrder = definition.PhaseScope == SchemaAddOnlyScope.Option;
        var r2C024 = definition.PhaseScope == R2C024WeeklyPathChangeOrder.Scope;
        var r2C024Persistence = definition.PhaseScope == R2C024WeeklyPersistenceChangeOrder.Scope;
        var g5Product = definition.PhaseScope == G5ProductPhase.Option;
        var maximumPhase = crA011 ? G3VenueBookingChangeOrder.Number : crA012 ? G3LeaveChangeOrder.Number :
            crA013 ? CrA013CourseChangeOrder.Number : changeOrder ? definition.ActivePhase :
            (r2C024 || r2C024Persistence) ? G2KeyColumnPhase.Number :
            g4LifecyclePersistence ? G4ProductPhase.Number :
            g5Product ? G5ProductPhase.Number :
            g4Platform || g4Lifecycle ? G4ProductPhase.Number :
            g3Product ? G3ProductPhase.Number : SchemaDefinition.MaximumPhase;
        if (definition.PhaseScope is not null && !g2Product && !g3Product && !g4Platform && !g4Lifecycle && !g4LifecyclePersistence && !crA011 && !crA012 && !crA013 && !changeOrder && !r2C024 && !r2C024Persistence && !g5Product &&
            definition.PhaseScope is not (G1SecondBatch.Option or G1SecondBatch.TrialStageOption or G1BindingInvitePhase.Option or F12ReservationSchema.Option))
            throw new InvalidDataException("Unknown schema phase scope.");
        if (definition.PhaseScope == F12ReservationSchema.Option) F12ReservationSchema.RequireExactDefinition(definition);
        if (g2Product && definition.ActivePhase != G2KeyColumnPhase.Number)
            throw new InvalidDataException("G2 product fields require phase 10.");
        if (definition.SchemaVersion != 1 || (definition.ActivePhase < 1 || definition.ActivePhase > maximumPhase) || definition.Solution != "SpeechMessageCore"
            || definition.Publisher != "SpeechMessagePublisher" || definition.Prefix != "new"
            || definition.Entities is null || definition.Entities.Count > 32 ||
            !allowEmptyEntities && definition.Entities.Count < 1)
            throw new InvalidDataException("Unsupported schema identity or budget.");
        var greetingOrder = changeOrder && definition.ChangeOrderId == "CR-B-016" &&
            definition.Organization == "goodshepherd20" &&
            definition.OrganizationId == new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var entities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in definition.Entities)
        {
            if (entity is null || !entities.Add(entity.LogicalName)
                || (entity.IsNew ? !ValidName(entity.LogicalName) || g2Product && !G2ProductPhase.IsNewTable(entity.LogicalName)
                    : g2Product ? !G2ProductPhase.IsExistingExtension(entity.LogicalName) :
                    crA011 ? !G3VenueBookingChangeOrder.IsExistingEntity(entity.LogicalName) :
                            crA012 ? !G3LeaveChangeOrder.IsExistingEntity(entity.LogicalName) :
                                r2C024 ? entity.LogicalName != R2C024WeeklyPathChangeOrder.Entity :
                                r2C024Persistence ? entity.LogicalName != R2C024WeeklyPersistenceChangeOrder.Report :
                                    changeOrder ? !(entity.LogicalName is "account" or "contact" || ValidName(entity.LogicalName)) : !ValidExistingEntity(entity))
                || !ValidLabel(entity.DisplayName) || (!changeOrder || entity.IsNew) && !ValidLabel(entity.PluralName)
                || entity.Fields is null || entity.Fields.Count is < 1 or > 128 || entity.Keys is null || entity.Keys.Count > 8)
                throw new InvalidDataException("Invalid or duplicate schema entity.");
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in entity.Fields)
            {
                if (field is null) throw new InvalidDataException("Invalid or duplicate schema field.");
                // 年度表既有欄位不在本單範圍。只允許四個新欄於建立時要求稽核，讀回不符仍拒絕。
                var annualField = greetingOrder && !entity.IsNew && entity.LogicalName == "new_greetinglog" &&
                    field.LogicalName is "new_deliveryoperationid" or "new_localdate" or "new_deliverystate" or "new_policyversion";
                var batchAudit = BatchChoiceExpansion.IsTarget(definition, entity.LogicalName, field.LogicalName) ||
                    RequiresTrialAudit(definition, entity, field);
                var requiresAuditAllowed = annualField || batchAudit || definition.PhaseScope == G1BindingInvitePhase.Option &&
                    (entity.LogicalName, field.LogicalName) == (G1BindingInvitePhase.Contact, G1BindingInvitePhase.BindingField) ||
                    (g2Product || r2C024 || r2C024Persistence) && G2ProductPhase.RequiresAuditField(entity.LogicalName, field.LogicalName);
                if (!ValidName(field.LogicalName) || !fields.Add(field.LogicalName)
                    || !ValidLabel(field.DisplayName) || field.Phase < 1 || field.Phase > maximumPhase || field.Options is null
                    || field.RequiresAudit && !requiresAuditAllowed || (annualField || batchAudit) && !field.RequiresAudit
                    || g2Product && field.RequiresAudit != G2ProductPhase.RequiresAuditField(entity.LogicalName, field.LogicalName)
                    || g2Product && field.Phase != G2KeyColumnPhase.Number || g3Product && field.Phase != G3ProductPhase.Number
                    || (g4Platform || g4Lifecycle || g4LifecyclePersistence) && field.Phase != G4ProductPhase.Number
                    || crA011 && field.Phase != G3VenueBookingChangeOrder.Number
                    || crA012 && field.Phase != G3LeaveChangeOrder.Number
                    || crA013 && field.Phase != CrA013CourseChangeOrder.Number
                    || r2C024 && field.Phase != R2C024WeeklyPathChangeOrder.Number
                    || r2C024Persistence && field.Phase != R2C024WeeklyPersistenceChangeOrder.Number
                    || g5Product && field.Phase != G5ProductPhase.Number)
                    throw new InvalidDataException("Invalid or duplicate schema field.");
                ValidateField(field, g3Product || g4Platform || crA012 || changeOrder,
                    allowCrA011Types: crA011,
                    allowCrA013Types: crA013,
                    allowChangeOrderTypes: changeOrder,
                    allowReservationDate: greetingOrder &&
                        entity.LogicalName is "new_greetinglog" or "new_greetingdailycap" &&
                        field.LogicalName == "new_localdate" && field.Required,
                    allowG2SnapshotPayload: (g2Product || r2C024Persistence) && entity.LogicalName == "new_gs2weeklysnapshot" &&
                        field.LogicalName == "new_payload");
            }
            if (entity.IsNew && (!ValidName(entity.PrimaryName)
                || !allowEmptyEntities && !entity.Fields.Any(field => field.LogicalName == entity.PrimaryName
                    && field.Type == "string" && field.Phase <= definition.ActivePhase)))
                throw new InvalidDataException("New entity requires its declared primary name field.");
            // 共用變更單沿用試用清理資源原核定的六欄複合鍵上限；其他非專用 schema 維持五欄。
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in entity.Keys)
            {
                if (key is null || !ValidName(key.LogicalName) || !keys.Add(key.LogicalName)
                    || key.Attributes is null || key.Attributes.Count < 1 ||
                    key.Attributes.Count > (g4LifecyclePersistence || changeOrder ? 6 : 5)
                    || key.Attributes.Distinct(StringComparer.Ordinal).Count() != key.Attributes.Count
                    || key.Attributes.Any(attribute => !entity.Fields.Any(field => field.LogicalName == attribute
                        && field.Phase <= definition.ActivePhase)))
                    throw new InvalidDataException("Invalid or duplicate schema key.");
            }
        }
        if (validateLookupTargets)
        {
            foreach (var field in definition.Entities.SelectMany(entity => entity.Fields).Where(field => field.Type == "lookup"))
                if (!entities.Contains(field.Target) && !(g2Product && field.Target is "account" or "contact") &&
                    !(g3Product && G3ProductPhase.IsExistingTarget(field.Target)) &&
                    !(g4Platform && G4ProductPhase.IsExistingTarget(field.Target)) &&
                    !(g4LifecyclePersistence && G4ProductPhase.IsLifecyclePersistenceTarget(field.Target)) &&
                    !(crA011 && G3VenueBookingChangeOrder.IsDeclaredTarget(field.Target)) &&
                    !(crA012 && G3LeaveChangeOrder.IsDeclaredTarget(field.Target)) &&
                    !(crA013 && CrA013CourseChangeOrder.IsDeclaredTarget(field.Target)) &&
                    !(changeOrder && (field.Target is "account" or "contact" or "list" || ValidName(field.Target))) &&
                    !(r2C024Persistence && R2C024WeeklyPersistenceChangeOrder.IsDeclaredTarget(field.Target)) &&
                    !(g5Product && field.Target is "account" or "contact"))
                    throw new InvalidDataException("Unknown schema lookup target.");
        }
        ValidateForms(definition);
        if (definition.PhaseScope == G1BindingInvitePhase.Option) G1BindingInvitePhase.Validate(definition);
        if (g4Platform)
        {
            G4ProductPhase.RequirePlatformScope(definition);
            ValidateViews(definition);
        }
        if (g4Lifecycle) G4ProductPhase.RequireLifecycleScope(definition);
        if (g4LifecyclePersistence) G4ProductPhase.RequireLifecyclePersistenceScope(definition);
        if (crA011) G3VenueBookingChangeOrder.RequireScope(definition);
        if (crA012) G3LeaveChangeOrder.RequireScope(definition);
        if (r2C024) R2C024WeeklyPathChangeOrder.RequireScope(definition);
        if (r2C024Persistence) R2C024WeeklyPersistenceChangeOrder.RequireScope(definition);
        if (changeOrder) SchemaAddOnlyScope.RequireDefinition(definition);
        if (g5Product)
        {
            ValidateLayeredContract(definition, G2KeyColumnPhase.Organization);
            G5ProductPhase.RequireScope(definition);
        }
        if (g3Product)
        {
            G3ProductPhase.RequireScope(definition);
            ValidateLayeredContract(definition, G2KeyColumnPhase.Organization);
        }
        if (g2Product)
        {
            if (definition.Forms.Count != 0 || definition.Views is not { Count: 6 } ||
                definition.Entities.Count != 13 || definition.Entities.Count(entity => entity.IsNew) != 5)
                throw new InvalidDataException("G2 product scope requires five new tables and six public views.");
            ValidateLayeredContract(definition, G2KeyColumnPhase.Organization);
        }
    }

    /// <summary>分層組合只允許同一 folder 檔案延伸欄位／鍵，metadata 身份不因最後一檔覆蓋。</summary>
    private static SchemaEntity MergeFolderEntity(SchemaEntity first, SchemaEntity second)
    {
        if (first.IsNew != second.IsNew || first.DisplayName != second.DisplayName ||
            first.PluralName != second.PluralName || first.PrimaryName != second.PrimaryName ||
            first.Audit != second.Audit || first.OwnershipType != second.OwnershipType ||
            first.OptimisticConcurrency != second.OptimisticConcurrency)
            throw new InvalidDataException("Schema entity metadata conflicts within a layer folder.");
        var fields = first.Fields.Concat(second.Fields).ToArray();
        if (fields.Select(field => field.LogicalName).Distinct(StringComparer.Ordinal).Count() != fields.Length)
            throw new InvalidDataException("Schema attribute is duplicated within a layer folder.");
        var keys = first.Keys.Concat(second.Keys).ToArray();
        if (keys.Select(key => key.LogicalName).Distinct(StringComparer.Ordinal).Count() != keys.Length)
            throw new InvalidDataException("Schema key is duplicated within a layer folder.");
        return first with
        {
            Fields = Array.AsReadOnly(fields),
            Keys = Array.AsReadOnly(keys)
        };
    }

    /// <summary>
    /// 核定的跨層延伸：好牧人 account 生命週期及方案代碼屬產品層，租戶基本資料與申請追溯欄位屬平台層。
    /// 只接受四個固定生命週期欄及一個phase 9方案代碼欄，完整合併仍驗metadata一致與欄位唯一。
    /// </summary>
    private static bool IsApprovedLifecycleExtension(string organization, string firstLayer, string secondLayer, SchemaEntity entity)
    {
        if (organization != "goodshepherd20" || firstLayer != "platform" || secondLayer != "goodshepherd"
            || entity.LogicalName != "account" || entity.IsNew || entity.Fields.Count != 5 || entity.Keys.Count != 0)
            return false;
        var fields = entity.Fields.ToDictionary(field => field.LogicalName, StringComparer.Ordinal);
        return fields.TryGetValue("new_plancode", out var planCode) && planCode.Type == "string"
            && planCode.MaxLength == 32 && planCode.Phase == 9 && !planCode.Required && !planCode.Secured
            && fields.Where(pair => pair.Key != "new_plancode").All(pair => pair.Value.Phase == 1
                && !pair.Value.Required && !pair.Value.Secured &&
                (pair.Key == "new_lifecyclestatus"
                    ? pair.Value.Type == "choice" && pair.Value.Options.Select(option => option.Value).SequenceEqual(Enumerable.Range(100000000, 7))
                    : pair.Key is "new_trialenddate" or "new_reserveuntil" or "new_periodend"
                        && pair.Value.Type == "datetime" && pair.Value.Behavior == "UserLocal" && pair.Value.Format == "DateAndTime"));
    }

    /// <summary>分層專用 ownership 與檢視契約；legacy goodshepherdback 保留舊 nullable ownership 以維持回歸 hash。</summary>
    private static void ValidateLayeredContract(SchemaDefinition definition, string organization)
    {
        if (organization is "construction" or "association" &&
            definition.Entities.Any(entity => entity.LogicalName is
                "new_fee" or "new_offeringcategory" or "new_dedication_booking" or "new_stor_lessons"))
            throw new InvalidDataException("Church-specific schema entity is forbidden in this organization.");
        foreach (var entity in definition.Entities.Where(entity => entity.IsNew))
        {
            if (organization != "goodshepherdback" &&
                entity.OwnershipType is not ("UserOwned" or "OrganizationOwned"))
                throw new InvalidDataException("New schema entity requires an explicit ownership type.");
            if (entity.LogicalName == "new_localizedtext" && entity.OwnershipType == "OrganizationOwned" &&
                entity.Fields.Any(field => field.Type == "lookup" && field.Target == "account"))
                throw new InvalidDataException("Tenant business entity cannot be organization-owned.");
        }

        ValidateViews(definition);
    }

    /// <summary>
    /// 表單只允許同一完整組織 schema 中的新實體及作用階段內欄位，tab／section／欄位順序全由清單明確給定。
    /// 清單是純值白名單；未知實體、既有實體、重複表單身份、無效版面、重複欄位或缺主要名稱欄都在接觸 SDK 前拒絕。
    /// </summary>
    private static void ValidateForms(SchemaDefinition definition)
    {
        if (definition.Forms is null || definition.Forms.Count > 32)
            throw new InvalidDataException("Schema form manifest collection is invalid.");

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var identities = new HashSet<(string Entity, string Name)>();
        foreach (var form in definition.Forms)
        {
            if (form is null || !ValidName(form.Entity) || !ValidViewText(form.Name, 100)
                || form.Tabs is null || form.Tabs.Count is < 1 or > 8
                || !identities.Add((form.Entity, form.Name)))
                throw new InvalidDataException("Schema form manifest is invalid or duplicated.");
            if (!entities.TryGetValue(form.Entity, out var entity) || !entity.IsNew)
                throw new InvalidDataException("Schema form target must be a declared new entity.");

            var attributes = new HashSet<string>(StringComparer.Ordinal);
            var tabs = new HashSet<string>(StringComparer.Ordinal);
            var attributeCount = 0;
            foreach (var tab in form.Tabs)
            {
                if (tab is null || !ValidFormElementName(tab.Name) || !ValidViewText(tab.Label, 100)
                    || tab.Sections is null || tab.Sections.Count is < 1 or > 8 || !tabs.Add(tab.Name))
                    throw new InvalidDataException("Schema form tab is invalid or duplicated.");
                var sections = new HashSet<string>(StringComparer.Ordinal);
                foreach (var section in tab.Sections)
                {
                    if (section is null || !ValidFormElementName(section.Name) || !ValidViewText(section.Label, 100)
                        || section.Columns is < 1 or > 4 || section.Attributes is null
                        || section.Attributes.Count is < 1 or > 64 || !sections.Add(section.Name))
                        throw new InvalidDataException("Schema form section is invalid or duplicated.");
                    foreach (var attribute in section.Attributes)
                    {
                        attributeCount++;
                        if (attributeCount > 128 || !ValidName(attribute) || !attributes.Add(attribute)
                            || !entity.Fields.Any(field => field.LogicalName == attribute && field.Phase <= definition.ActivePhase))
                            throw new InvalidDataException("Schema form contains an unknown, inactive or duplicated attribute.");
                    }
                }
            }

            if (!attributes.Contains(entity.PrimaryName))
                throw new InvalidDataException("Schema form must include the new entity primary name.");
        }
    }

    /// <summary>
    /// 只有 phase 11 的指定服事檢視能透過同一表的正式排班查閱取日期。
    /// 候選不接受任意 join 或跨租戶識別；這個營運檢視仍由 D365 原生角色決定可見性。
    /// </summary>
    internal static void ValidateG3ServiceWeekProjection(SchemaDefinition definition, SchemaView view)
    {
        if (!view.ShowG3ServiceWeek) return;
        if (definition.PhaseScope != G3ProductPhase.Option || view.Entity != "new_serviceslot" ||
            view.Name != "本週服事缺口與遞補中" || view.IsDefault ||
            !definition.Entities.Any(entity => entity.LogicalName == "new_serviceslot" &&
                entity.Fields.Any(field => field is { LogicalName: "new_servicescheduleid", Target: "new_serviceschedule", Type: "lookup", Required: true })) ||
            !definition.Entities.Any(entity => entity.LogicalName == "new_serviceschedule" &&
                entity.Fields.Any(field => field is { LogicalName: "new_servicedate", Type: "datetime", Behavior: "DateOnly", Required: true })))
            throw new InvalidDataException("The G3 service week projection is outside its fixed scope.");
    }

    /// <summary>檢查 view 的實體／欄位白名單、typed condition與每個實體唯一預設公用檢視。</summary>
    private static void ValidateViews(SchemaDefinition definition)
    {
        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var defaults = new HashSet<string>(StringComparer.Ordinal);
        var identities = new HashSet<(string Entity, string Name)>();
        foreach (var view in definition.Views)
        {
            if (view is null || !ValidViewText(view.Entity, 128) || !ValidViewText(view.Name, 300) ||
                view.Columns is null || view.Columns.Count is < 1 or > 64 ||
                view.Filter is null || view.Filter.Count > 64 || view.Order is null || view.Order.Count > 64)
                throw new InvalidDataException("Schema view definition is invalid.");
            if (!identities.Add((view.Entity, view.Name)))
                throw new InvalidDataException("Schema view definition is duplicated.");
            if (!entities.TryGetValue(view.Entity, out var entity))
                throw new InvalidDataException("Schema view references an unknown entity.");
            var fields = entity.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal);
            if (view.Columns.Any(column => !(ValidName(column) && fields.Contains(column) || ViewSystemDateFields.Contains(column))) ||
                view.Columns.Distinct(StringComparer.Ordinal).Count() != view.Columns.Count ||
                view.Order.Any(column => !(ValidName(column) && fields.Contains(column) || ViewSystemDateFields.Contains(column))) ||
                view.Order.Distinct(StringComparer.Ordinal).Count() != view.Order.Count ||
                view.Filter.Any(condition => !(ValidName(condition) && fields.Contains(condition) || ViewSystemDateFields.Contains(condition))))
                throw new InvalidDataException("Schema view contains an unknown or unsafe attribute.");
            ValidateViewConditions(view, entity, definition.ActivePhase);
            ValidateFeePayerChurchProjection(view, definition.ActivePhase);
            ValidateG3ServiceWeekProjection(definition, view);
            if (view.IsDefault && !defaults.Add(view.Entity))
                throw new InvalidDataException("An entity has more than one default public view.");
        }
    }

    /// <summary>
    /// C-034 只允許固定收費檢視顯示教會。根節點只依未知及查詢中篩選，避免加入關聯條件而隱藏收費單。
    /// </summary>
    internal static void ValidateFeePayerChurchProjection(SchemaView view, int phase)
    {
        if (!view.ShowFeePayerChurch) return;
        if (phase != 10 || view.Entity != "new_fee" || view.Name != "付款結果未知的收費單" ||
            view.IsDefault || view.Filter.Count != 0 || view.Conditions is not [var outcome] ||
            outcome.Attribute != "new_paymentoutcome" || outcome.Operator != "in" ||
            outcome.Values is not ["100000002", "100000003"])
            throw new InvalidDataException("Fee payer church projection is limited to the G2 unknown payment view.");
    }

    /// <summary>完整驗證具型別view條件，拒絕不支援運算子、無效選項、未啟用欄位及超出期限的相對日期。</summary>
    internal static void ValidateViewConditions(SchemaView view, SchemaEntity entity, int activePhase)
    {
        if (view.Conditions is null) return;
        if (view.Conditions.Count > 32) throw new InvalidDataException("Schema view condition collection exceeds its budget.");

        foreach (var condition in view.Conditions)
        {
            if (condition is null || !(ValidName(condition.Attribute) || ViewSystemDateFields.Contains(condition.Attribute) || condition.Attribute == "statecode") || condition.Values is null
                || condition.Values.Count > 64 || condition.Values.Any(value =>
                    string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(char.IsControl)))
                throw new InvalidDataException("Schema view condition is invalid.");

            if (condition.Attribute == "statecode")
            {
                if (!entity.IsNew || condition.Operator != "eq" || condition.Values is not ["0"])
                    throw new InvalidDataException("System state condition only supports the active state of a new custom entity.");
                continue;
            }

            if (ViewSystemDateFields.Contains(condition.Attribute))
            {
                ValidateSystemDateCondition(condition);
                continue;
            }

            var field = entity.Fields.SingleOrDefault(candidate => candidate.LogicalName == condition.Attribute);
            if (field is null || field.Phase > activePhase)
                throw new InvalidDataException("Schema view condition references an unknown or inactive field.");

            switch (condition.Operator)
            {
                case "null":
                case "not-null":
                    if (condition.Values.Count != 0)
                        throw new InvalidDataException("Null view condition must not contain values.");
                    break;
                case "eq":
                case "ne":
                    if (condition.Values.Count != 1 || field.Type is not ("choice" or "integer"))
                        throw new InvalidDataException("Equality view condition requires one numeric choice or integer value.");
                    ValidateNumericConditionValue(field, condition.Values[0]);
                    break;
                case "in":
                    if (condition.Values.Count is < 1 or > 64 || field.Type != "choice"
                        || condition.Values.Distinct(StringComparer.Ordinal).Count() != condition.Values.Count)
                        throw new InvalidDataException("In view condition requires distinct choice values.");
                    foreach (var value in condition.Values) ValidateNumericConditionValue(field, value);
                    break;
                case "ge":
                    if (activePhase != G4ProductPhase.Number || entity.LogicalName != "new_platformquotasnapshot" ||
                        view.Name != "用量對帳差異超過 3%" || view.IsDefault ||
                        field is not { LogicalName: "new_diffbasispoints", Type: "integer" } || condition.Values is not ["300"])
                        throw new InvalidDataException("The G4 basis-points threshold is outside the approved operation view.");
                    break;
                case "olderthan-x-minutes":
                    if (entity.LogicalName != "new_caretask" || field.LogicalName != "new_dueon"
                        || field.Type != "datetime" || activePhase != 10 || condition.Values is not ["0"])
                        throw new InvalidDataException("Relative minute comparison is limited to the G2 care deadline.");
                    break;
                case "last-x-days":
                case "next-x-days":
                case "olderthan-x-days":
                case "next-x-years":
                    if (condition.Values.Count != 1 || field.Type != "datetime"
                        || !int.TryParse(condition.Values[0], System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out var span) || span is < 1 or > 36500)
                        throw new InvalidDataException("Relative date view condition is outside its supported range.");
                    break;
                default:
                    throw new InvalidDataException("Schema view condition operator is not supported.");
            }
        }
    }

    /// <summary>系統稽核日期僅供null性與固定相對日期運算子，不接受值比較或任意FetchXML欄位。</summary>
    private static void ValidateSystemDateCondition(SchemaViewCondition condition)
    {
        if (condition.Operator is "null" or "not-null" or "this-year")
        {
            if (condition.Values.Count == 0) return;
            throw new InvalidDataException("System date view condition must not contain values.");
        }
        if (condition.Operator is not ("last-x-days" or "next-x-days" or "olderthan-x-days" or "next-x-years")
            || condition.Values.Count != 1
            || !int.TryParse(condition.Values[0], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var span) || span is < 1 or > 36500)
            throw new InvalidDataException("System date view condition is outside its supported range.");
    }

    /// <summary>數值條件只接受已宣告的choice option或invariant-culture整數，避免任意文字進入FetchXML。</summary>
    private static void ValidateNumericConditionValue(SchemaField field, string value)
    {
        if (!int.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out var number)
            || field.Type == "choice" && !field.Options.Any(option => option.Value == number))
            throw new InvalidDataException("Schema view condition value does not match the field definition.");
    }

    /// <summary>公開檢視名稱與固定條件只允許可見字元，避免未驗證本文進入 FetchXml。</summary>
    private static bool ValidViewText(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);

    /// <summary>版面節點名稱是純 ASCII 小寫識別字，不接受空白、路徑或控制字元。</summary>
    private static bool ValidFormElementName(string? value) =>
        value is { Length: >= 1 and <= 64 } && value[0] is >= 'a' and <= 'z'
        && value.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    /// <summary>讀取 layers.json 的嚴格純值描述，不忽略未知欄位或重複 JSON 屬性；views 與 forms 都只綁至明列 layer。</summary>
    private static LayerManifest ReadLayerManifest(string path)
    {
        using var document = ReadDocument(path, 1_048_576);
        var root = document.RootElement;
        RejectDuplicateProperties(root);
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject()
                .Any(property => property.Name is not ("schemaVersion" or "organizations" or "views" or "forms")))
            throw new InvalidDataException("Schema layer manifest is invalid.");
        if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1 ||
            !root.TryGetProperty("organizations", out var organizations) ||
            organizations.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Schema layer manifest is invalid.");

        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var item in organizations.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.Array || !item.Value.EnumerateArray().Any())
                throw new InvalidDataException("Schema organization layer list is invalid.");
            var names = item.Value.EnumerateArray().Select(value =>
                value.ValueKind == JsonValueKind.String && value.GetString() is { } name ? name : throw new InvalidDataException("Schema layer name is invalid.")).ToArray();
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length || names.Any(name => !IsLayerName(name) || name is G3ProductPhase.ViewLayer or G4ProductPhase.ViewLayer or G5ProductPhase.ViewLayer))
                throw new InvalidDataException("Schema layer list contains duplicates or invalid names.");
            if (!result.TryAdd(item.Name, Array.AsReadOnly(names)))
                throw new InvalidDataException("Schema organization is duplicated.");
        }

        var views = new Dictionary<string, IReadOnlyList<SchemaView>>(StringComparer.Ordinal);
        if (root.TryGetProperty("views", out var rawViews))
        {
            if (rawViews.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Schema views are invalid.");
            foreach (var item in rawViews.EnumerateObject())
            {
                if (!IsLayerName(item.Name) || item.Value.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("Schema view layer is invalid.");
                var parsed = item.Value.Deserialize<SchemaView[]>(Json) ?? throw new InvalidDataException("Schema views are invalid.");
                views.Add(item.Name, Array.AsReadOnly(parsed));
            }
        }

        var forms = new Dictionary<string, IReadOnlyList<FormManifest>>(StringComparer.Ordinal);
        if (root.TryGetProperty("forms", out var rawForms))
        {
            if (rawForms.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Schema forms are invalid.");
            foreach (var item in rawForms.EnumerateObject())
            {
                if (!IsLayerName(item.Name) || item.Value.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("Schema form layer is invalid.");
                var parsed = item.Value.Deserialize<FormManifest[]>(Json) ?? throw new InvalidDataException("Schema forms are invalid.");
                forms.Add(item.Name, Array.AsReadOnly(parsed));
            }
        }
        return new LayerManifest(result, views, forms);
    }

    /// <summary>取得有界 JsonDocument；由呼叫端 using 擁有 document，避免 reader 跨方法存活。</summary>
    private static JsonDocument ReadDocument(string path, long maximumBytes)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length <= 0 || file.Length > maximumBytes ||
            (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Schema layer manifest is unavailable.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > maximumBytes) throw new InvalidDataException("Schema layer manifest exceeds its budget.");
        return JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
    }

    /// <summary>固定 layer 名稱只能是檔名／資料夾名，不能以路徑穿越改變讀取範圍。</summary>
    private static bool IsLayerName(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 64 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private sealed record LayerManifest(
        IReadOnlyDictionary<string, IReadOnlyList<string>> Organizations,
        IReadOnlyDictionary<string, IReadOnlyList<SchemaView>> Views,
        IReadOnlyDictionary<string, IReadOnlyList<FormManifest>> Forms);

    /// <summary>既有表延伸採逐表逐欄白名單；奉獻實體只接受一個phase 8 optional lookup，不允許順帶管理其他舊欄位。</summary>
    private static bool ValidExistingEntity(SchemaEntity entity)
    {
        if (entity.LogicalName is "account" or "contact" or "new_stor_lessons")
        {
            return true;
        }

        if (entity.LogicalName == "list")
        {
            if (entity.Fields is null || entity.Keys is null || entity.Fields.Count != 3 || entity.Keys.Count != 0)
                return false;
            if (entity.Fields.Select(field => field.LogicalName).Distinct(StringComparer.Ordinal).Count() != entity.Fields.Count)
                return false;
            var fields = entity.Fields.ToDictionary(field => field.LogicalName, StringComparer.Ordinal);
            return fields.TryGetValue("new_pastoralnodeid", out var node)
                && node.Type == "lookup" && node.Target == "new_pastoralnode" && node.Phase == 9
                && node.CascadeMerge == "NoCascade" && !node.Required
                && fields.TryGetValue("new_meetingtime", out var meetingTime)
                && meetingTime.Type == "string" && meetingTime.MaxLength == 100 && meetingTime.Phase == 9
                && !meetingTime.Required
                && fields.TryGetValue("new_meetingplace", out var meetingPlace)
                && meetingPlace.Type == "string" && meetingPlace.MaxLength == 200 && meetingPlace.Phase == 9
                && !meetingPlace.Required;
        }

        if (entity.LogicalName is not ("new_fee" or "new_dedication_booking")
            || entity.Fields is null || entity.Keys is null
            || entity.Fields.Count != 1 || entity.Keys.Count != 0)
        {
            return false;
        }

        var field = entity.Fields[0];
        return field.LogicalName == "new_offeringcategoryid"
            && field.Type == "lookup"
            && field.Target == "new_offeringcategory"
            && field.Phase == 8
            && !field.Required;
    }

    /// <summary>每種型別只接受可明確建立與比對的約束；未知欄位、錯日期或多餘參數全部fail closed。</summary>
    private static void ValidateField(SchemaField field, bool allowDateOnly,
        bool allowCrA011Types = false, bool allowCrA013Types = false, bool allowChangeOrderTypes = false,
        bool allowG2SnapshotPayload = false, bool allowReservationDate = false)
    {
        if (field.CascadeMerge is not null && (field.Type != "lookup" ||
            field.CascadeMerge != (field.Target is "account" or "contact" ? "Cascade" : "NoCascade")))
            throw new InvalidDataException("Lookup merge policy conflicts with the server-owned target contract.");

        var allowBoolean = allowCrA011Types || allowCrA013Types || allowChangeOrderTypes;
        var supported = field.Type is "string" or "memo" or "integer" or "choice" or "lookup" or "datetime" ||
            allowBoolean && field.Type == "boolean";
        if (field.Target is null || field.Behavior is null || field.Format is null || !supported ||
            (field.Type == "string" ? field.MaxLength is < 1 or > 4000 :
                field.Type == "memo" ? allowG2SnapshotPayload
                    ? field.MaxLength != 1_000_000 : field.MaxLength is < 1 or > 4000 : field.MaxLength != 0) ||
            (field.Type == "lookup" ? string.IsNullOrEmpty(field.Target) : field.Target.Length != 0) ||
            (field.Type == "datetime" ? !(field is { Behavior: "UserLocal", Format: "DateAndTime" } ||
                    allowDateOnly && field is { Behavior: "DateOnly", Format: "DateOnly" } ||
                    allowReservationDate && field is { Behavior: "UserLocal", Format: "DateOnly" })
                : field.Behavior.Length != 0 || field.Format.Length != 0) ||
            (field.Type == "choice" ? field.Options.Count is < 1 or > 64 :
                field.Type == "boolean" && allowBoolean
                     ? field.Options.Count != 2 || field.Options.Any(option => option is null || option.Value is not (0 or 1))
                    : field.Options.Count != 0) ||
            field.Minimum.HasValue != field.Maximum.HasValue ||
            field.Minimum.HasValue && (field.Type != "integer" || field.Minimum > field.Maximum))
            throw new InvalidDataException("Unsupported schema field type or constraints.");

        var values = new HashSet<int>();
        foreach (var option in field.Options)
            if (option is null ||
                option.Value < (allowBoolean && field.Type == "boolean" ? 0 : 100_000_000) ||
                !values.Add(option.Value) || !ValidLabel(option.Label))
                throw new InvalidDataException("Invalid or duplicate option identity.");
    }

    /// <summary>驗正式邏輯名稱，禁止輸入成為FetchXML、metadata路徑或另一產品元件。</summary>
    internal static bool ValidName(string? name) => name is not null && Name.IsMatch(name);

    /// <summary>僅開放 CR-A-020／021／022 三個既有表各自指定的選填稽核欄，拒絕以改型、改期或新表繞過邊界。</summary>
    private static bool RequiresTrialAudit(SchemaDefinition source, SchemaEntity entity, SchemaField field)
    {
        if (source.PhaseScope != SchemaAddOnlyScope.Option || source.Organization != "goodshepherd20" ||
            source.OrganizationId != SchemaChangeOrderBatch.TestOrganizationId || source.WorkPackage != "G4-2" ||
            source.ActivePhase != 12) return false;
        bool? valid = (source.ChangeOrderId, entity.LogicalName, field.LogicalName) switch
        {
            ("CR-A-022", "new_gs2trialclaim", "new_restoreeventid") =>
                field is { Type: "lookup", Target: "new_gs2billingeventoutbox", CascadeMerge: "NoCascade" } &&
                entity.Keys is [{ LogicalName: "new_ak_trialclaim_restoreevent", Attributes: ["new_restoreeventid"] }],
            ("CR-A-020", "new_paymentintent", "new_originalpaymentprofileid") => field is { Type: "string", MaxLength: 36 },
            ("CR-A-020", "new_paymentintent", "new_trialgeneration") or
            ("CR-A-021", "new_gs2trialjob", "new_fence") => field is { Type: "string", MaxLength: 19 },
            ("CR-A-021", "new_gs2trialjob", "new_leaseexpireson") =>
                field is { Type: "datetime", Behavior: "UserLocal", Format: "DateAndTime" },
            _ => null
        };
        if (valid is null) return false;
        if (!valid.Value || entity.IsNew || field.Phase != 12 || field.Required || field.Secured)
            throw new InvalidDataException("Invalid trial change-order audit field contract.");
        return true;
    }

    /// <summary>固定label有界且不含控制字元；它只屬定義，不包含業務列或個資。</summary>
    private static bool ValidLabel(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 300 && !value.Any(char.IsControl);
}
