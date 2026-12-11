/*
 * 檔案整體說明
 *
 * 目的與定位：本檔定義結構清單的純值資料契約，作為人工維護JSON、嚴格解析器與新增SDK引擎之間的唯一格式。
 * 主要功能：SchemaDefinition宣告格式版本、active phase、通用變更單 scope 身份、solution／publisher與new前綴，並保存分層載入的表單 manifest；SchemaEntity描述既有或新實體；
 * SchemaField描述型別、長度、必填、安全、日期、lookup及其明列Merge、phase與choice；BigInt與UniqueIdentifier只保留為已存在metadata的讀回型別，自訂欄位不得使用；Boolean限已核定的CR-A-011與變更單清冊；G2-2只有快照payload可用精確一百萬字元Memo；SchemaKey保留正式索引身份與有序欄位。
 * SchemaView可使用舊式not-null欄位清單，或以SchemaViewCondition宣告受限且型別檢查的FetchXML條件。
 * C-034 的教會顯示欄使用固定投影旗標，既有檢視省略預設值以保留雜湊。
 * 輸入輸出與依賴：SchemaFiles從JSON建立候選並完整驗證，SchemaPlanner比較server投影，SchemaDeploymentEngine依清單新增。
 * G2 的六欄先行定義帶有獨立範圍識別，參與 plan 的結構雜湊。
 * CX-017 的既有 Contact 新欄採明示稽核約束，僅該離線階段可宣告，省略預設值保留歷史雜湊。
 * G2 六欄先行及 G3 產品候選均帶有獨立範圍識別，參與 plan 的結構雜湊。
 * 此處建構record不會驗證授權或進行I/O，呼叫端不能以成功反序列化當成schema合法、組織授權或可安全寫入。
 * 隔離與生命週期：物件僅屬單次命令，不含SDK、連線、token、request或背景工作；集合在命令範圍獨佔，不作全域可變快取。
 * 重要限制：只有phase不高於ActivePhase的欄位參與目前規劃；一般階段最高phase為10，大型Memo由實體及欄位白名單限制，不能視為通用型別擴充。
 * 主要名稱與索引鍵只能引用作用階段內欄位，成功解析不授予實機寫入權。
 * 未指定樂觀並行政策以null表示，不能誤用false要求改server唯讀metadata。
 * 維護驗證：新增欄位須同步嚴格JSON驗證、canonical hash、planner比對與SDK建立；SchemaDefinitionTests獨立對照附錄A，避免自我驗證。
 */
using System;
using System.Collections.Generic;
using SpeechMessage.Dynamics.Deployment.Ui;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>單命令擁有的結構定義；只含受管metadata，沒有業務記錄、憑證或SDK參照。Load完整驗證後才交規劃器。</summary>
internal sealed record SchemaDefinition
{
    /// <summary>本部署格式目前核定的最高 schema phase，供 G1/G2 與後續規劃明確拒絕越界值。</summary>
    internal const int MaximumPhase = 10;

    /// <summary>固定清單格式；未知版本在任何SDK呼叫前拒絕。</summary>
    public int SchemaVersion { get; init; }
    /// <summary>本次規劃可納入的最高欄位階段；舊清單未指定時預設為1，合法範圍由SchemaFiles限定為1至MaximumPhase。</summary>
    public int ActivePhase { get; init; } = 1;

    /// <summary>非空時代表明確限定的操作範圍，由 SchemaFiles 拒絕未知值並計入結構雜湊。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PhaseScope { get; init; }
    /// <summary>通用變更單 scope 使用的唯一變更單編號；其他 schema 保持null以維持既有 canonical hash。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ChangeOrderId { get; init; }
    /// <summary>通用部署鎖須與變更單相同的既有工作包代號；其他 schema 保持null。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkPackage { get; init; }
    /// <summary>變更單指定的測試組織名稱，plan 組織必須完全相同。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Organization { get; init; }
    /// <summary>變更單指定的正式測試組織 ID，plan 與當輪 SDK server identity 必須一致。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? OrganizationId { get; init; }
    /// <summary>唯一未受管理solution名稱，不接受caller改成其他產品。</summary>
    public string Solution { get; init; } = "";
    /// <summary>首次建立solution且沒有相容發行者時使用的穩定publisher身份。</summary>
    public string Publisher { get; init; } = "";
    /// <summary>本產品固定new前綴，不修改既有publisher。</summary>
    public string Prefix { get; init; } = "";
    /// <summary>完整操作候選，最多32表；只在本命令存活，不跨命令快取或原地發布。</summary>
    public IReadOnlyList<SchemaEntity> Entities { get; init; } = Array.Empty<SchemaEntity>();
    /// <summary>同一分層清單載入的公用檢視定義；不含SDK savedquery或組織資料列。</summary>
    public IReadOnlyList<SchemaView> Views { get; init; } = Array.Empty<SchemaView>();
    /// <summary>依組織所選 layer 合併的新實體表單 manifest；每個候選只保留欄位白名單，不含 FormXml 或 D365 ID。</summary>
    public IReadOnlyList<FormManifest> Forms { get; init; } = Array.Empty<FormManifest>();
}

/// <summary>一個受管實體的純定義；IsNew才驗證owner/audit/concurrency，不強制改既有account/contact政策。</summary>
internal sealed record SchemaEntity
{
    /// <summary>資料庫正式邏輯名稱，不以顯示文字為身份。</summary>
    public string LogicalName { get; init; } = "";
    /// <summary>組織基礎語言使用的固定顯示名，來源為附錄A。</summary>
    public string DisplayName { get; init; } = "";
    /// <summary>新實體複數顯示名，不讀取或包含教會資料。</summary>
    public string PluralName { get; init; } = "";
    /// <summary>只有四張新表可建立；既有account/contact不存在時明確拒絕。</summary>
    public bool IsNew { get; init; }
    /// <summary>新表唯一主名稱欄，由CreateEntity一併建立。</summary>
    public string PrimaryName { get; init; } = "";
    /// <summary>新表要求的稽核狀態；既有不相容時衝突，不自動UpdateEntity。</summary>
    public bool Audit { get; init; }
    /// <summary>
    /// 新實體建立時一次決定的 Dataverse 擁有權；legacy schema 可為 null 以維持舊 canonical hash，
    /// 但分層組合載入的新實體會在發布前拒絕缺漏。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnershipType { get; init; }
    /// <summary>有值才要求明確樂觀並行政策；SDK此回應欄唯讀，新自訂表使用server預設true並於建立後核對，不能假造setter。</summary>
    public bool? OptimisticConcurrency { get; init; }
    /// <summary>最多128欄的單次候選；phase不高於ActivePhase才參與本階段寫入。</summary>
    public IReadOnlyList<SchemaField> Fields { get; init; } = Array.Empty<SchemaField>();
    /// <summary>最多八個正式alternate key，不以應用鎖取代資料庫唯一性。</summary>
    public IReadOnlyList<SchemaKey> Keys { get; init; } = Array.Empty<SchemaKey>();
}

/// <summary>欄位的明確型別與約束；只對已核定新增內容使用，不能把既有metadata轉型或降低安全限制。</summary>
internal sealed record SchemaField
{
    /// <summary>正式欄位邏輯名稱，必須new前綴且在同實體唯一。</summary>
    public string LogicalName { get; init; } = "";
    /// <summary>基礎語言固定label，不保存任何使用者提供文字。</summary>
    public string DisplayName { get; init; } = "";
    /// <summary>固定候選型別集合；系統管理的 BigInt／UniqueIdentifier 只供 metadata 讀回，不可作為自訂欄位。</summary>
    public string Type { get; init; } = "";
    /// <summary>文字型別的明確最大長度；非文字必須為零。</summary>
    public int MaxLength { get; init; }
    /// <summary>新整數欄的下限。未宣告時維持舊版欄位的 SDK 預設及既有計畫雜湊。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Minimum { get; init; }
    /// <summary>新整數欄的上限。必須和下限同時宣告，才能以完整範圍做精確讀回。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Maximum { get; init; }
    /// <summary>建立欄位時的ApplicationRequired設定；不得宣稱可替代伺服器業務驗證。</summary>
    public bool Required { get; init; }
    /// <summary>敏感加密欄的欄位安全；本工具不新增角色或FieldSecurityProfile權限。</summary>
    public bool Secured { get; init; }
    /// <summary>明示單一新增欄位的稽核要求。未指定時沿用原實體政策並省略序列化，保留歷史結構雜湊。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequiresAudit { get; init; }
    /// <summary>lookup的唯一正式目標表，不能從列值或caller路由決定。</summary>
    public string Target { get; init; } = "";
    /// <summary>
    /// lookup明列的合併cascade；account/contact作主實體時平台固定Cascade，其他目標僅NoCascade。
    /// null只供legacy清單保留canonical hash；分層清單的account/contact必須明列，不修改既有關聯。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CascadeMerge { get; init; }
    /// <summary>日期明確行為；本P1時間點只能UserLocal存UTC，不轉換既有資料。</summary>
    public string Behavior { get; init; } = "";
    /// <summary>日期顯示格式與行為共同驗證，不只比對AttributeType。</summary>
    public string Format { get; init; } = "";
    /// <summary>欄位所屬階段；僅當Phase不高於SchemaDefinition.ActivePhase時納入本次規劃與新增。</summary>
    public int Phase { get; init; } = 1;
    /// <summary>choice的明確數值／label候選，無重複數值，不使用位置當正式代碼。</summary>
    public IReadOnlyList<SchemaOption> Options { get; init; } = Array.Empty<SchemaOption>();
}

/// <summary>具有正式數值身份的選項，顯示文字相同也不合併不同數值。</summary>
/// <param name="Value">附錄核定選項數值。</param>
/// <param name="Label">附錄核定基礎顯示文字。</param>
internal sealed record SchemaOption(int Value, string Label);

/// <summary>一個正式索引鍵的名稱與有序欄位；建立後必須確認Active，不把非同步建置受理當驗收成功。</summary>
internal sealed record SchemaKey
{
    /// <summary>固定key邏輯名稱，不接受任意名稱覆蓋另一索引。</summary>
    public string LogicalName { get; init; } = "";
    /// <summary>唯一鍵欄位順序，皆須在同表作用階段內存在；不得以臨時request token代替正式欄位。</summary>
    public IReadOnlyList<string> Attributes { get; init; } = Array.Empty<string>();
}

/// <summary>由 layer 清單產生的公用 savedquery 候選；特殊 QueryType 只能更新既有元件。</summary>
internal sealed record SchemaView
{
    /// <summary>正式實體邏輯名稱，不接受顯示名稱當作資料來源。</summary>
    public string Entity { get; init; } = "";
    /// <summary>公用檢視名稱；只作顯示與穩定清單比對。</summary>
    public string Name { get; init; } = "";
    /// <summary>FetchXml／LayoutXml 要顯示的正式欄位。</summary>
    public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();
    /// <summary>固定文字條件片段；值由部署器驗證後才進 XML。</summary>
    public IReadOnlyList<string> Filter { get; init; } = Array.Empty<string>();
    /// <summary>具型別的FetchXML條件；null保留舊清單canonical hash，新增條件僅接受SchemaFiles明列運算子。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SchemaViewCondition>? Conditions { get; init; }
    /// <summary>固定排序欄位名稱，不能以清單位置作身份。</summary>
    public IReadOnlyList<string> Order { get; init; } = Array.Empty<string>();
    /// <summary>是否為該實體唯一預設公用檢視。</summary>
    public bool IsDefault { get; init; }

    /// <summary>C-034 收費單可顯示付款人教會。設定只屬檢視投影，不能當成授權或篩選條件。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowFeePayerChurch { get; init; }

    /// <summary>Phase 11 指定服事檢視從排班取得本週日期，設定只影響公用檢視的 XML。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowG3ServiceWeek { get; init; }
}

/// <summary>單一view條件的純值描述；值只會依核准欄位型別轉成受限FetchXML attribute/value。</summary>
internal sealed record SchemaViewCondition
{
    /// <summary>同一view目標實體中的正式欄位邏輯名稱，不接受顯示名稱或跨實體查閱。</summary>
    public string Attribute { get; init; } = "";
    /// <summary>固定運算子白名單；支援等值／集合選項與有界相對日期，不接受任意FetchXML運算子。</summary>
    public string Operator { get; init; } = "";
    /// <summary>受限純文字值。choice／integer 須符合 schema，系統狀態與日期條件採各自的固定值規格。</summary>
    public IReadOnlyList<string> Values { get; init; } = Array.Empty<string>();
}
