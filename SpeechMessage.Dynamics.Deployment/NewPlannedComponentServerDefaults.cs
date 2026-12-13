/*
檔案整體說明
目的與定位：補全 FS 八個計畫新欄、account.new_ak_tenant、G2 鍵欄及指定既有表新元件、
CR-A-008 試用欄、CX-026 欄鍵、CR-A-011 固定 G3 擴充欄、共用變更單清冊新表與 G3 已有參照支持的元件預設，
由 UiMetadataPublicationGuard 在確認 baseline 不含正式 root、並綁定本輪 SDK 回應 ID 後呼叫。
主要功能與流程：完整保留寫前純值候選，僅對明列欄位、鍵與固定成員產生預期；管理屬性、
空說明、實體名、文字欄儲存長度及選項標籤均由候選與固定型別規則推導，不列舉 actual。
合批選項的身分只取候選集合的直屬選項，巢狀標籤另依 LCID 與原文字逐值核對。
信任邊界：Label、OptionSet 的非空正式 GUID、ColumnNumber 及時間只是服務端配置的
輔助身份／序號／時間收據，不授權任何功能設定。使用者語系副本必須與寫前同 LCID、
同文案的正式標籤同 ID；job 僅可在本鍵 root 下為 asyncoperation 的空 Name／RowVersion／
KeyAttributes 參照。job ID 通常為非空正式工作身份；僅 Active(2) 可回空 GUID 的固定
空參照占位，表示沒有另一筆 job，不是正式 metadata 或資料列身份的空 ID 豁免。
G3 目前採認 UserLocal／DateAndTime、DateOnly／DateOnly、一般文字、多行文字、整數、CR-A-011 限定 Boolean、受限局部選項、Account／Contact 查閱與 Active 空 job 鍵的參照形狀。
DateOnly 使用封存雙來源驗證既有補值，行為、格式與 OData 能力仍完整比對。
七值選項僅採認訂場狀態、服事時段狀態與請假狀態的正式表欄配對，沿用寫前選項值與標籤。
職分類別用已驗行事曆收據中的單一八值預設組合，職分原清單的值與標籤仍為功能值來源。
Memo TextArea 以較短界限核對長度及空 SourceType 等功能設定，保留候選的欄位安全和稽核。
時間必須是有效 ticks、固定 wire Kind=0，
ModifiedOn 不早於 CreatedOn 且最多晚一分鐘；不採本機時鐘，確保離線重播可重現。
適用限制：其他元件及已帶 EntityLogicalName 的舊候選原樣返回；不處理衍生 250 節點，
不改新鍵既有 index status 規則。未知、缺少或異動節點仍由外層完整 Equal 拒絕；
兩來源同一 root 的輔助收據一致性亦由父 guard 保護，本檔不把單來源收據當雙來源證明。
資源與隔離：一般候選與輸出各最多 256 節點，三個經封存驗證的七值選項欄各最多 293 節點，
持同輪八值參照的職分類別各最多 317 節點；通用新表 choice 依清冊選項數計算 125＋每項 24 節點，上限 64 項。
取消逐節點檢查，補值輸出為唯讀獨立字典，只有不可變 CLR 純值。範圍外／舊候選與尚未補值的原樣來源直接借用原候選；
這些早退路徑不轉移所有權，父 guard 的 Capture／Bind 已負責純值、唯讀與整體預算。
無 SDK、憑證、快取、背景工作、取消註冊或待釋放外部資源。
驗證方式：八欄真 fixture 的 619 差異及真 Active 空 job 占位鍵的 21 差異，配合錯功能值、
錯身份／標籤／時間、未知節點、舊候選、取消與來源 mutation 測試；離線不代表實機。
*/
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Addition = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.NodeAddition;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>只生成本案新元件的明列純值預期，所有完整比較及建立授權仍由父護欄擁有。</summary>
internal static class NewPlannedComponentServerDefaults
{
    /// <summary>七值局部選項參照完整父欄的節點數。衍生欄由獨立規則驗證。</summary>
    private const int SevenOptionNodeLimit = 293;

    /// <summary>帳期狀態的六值父欄沿用同複本 ImportJob 的 125 個固定與每選項 24 個純值節點。</summary>
    private const int SixOptionNodeLimit = 269;

    /// <summary>行事曆八值參照完整父欄的節點數，只供同一組合的 G3 職分類別使用。</summary>
    private const int EightOptionNodeLimit = 317;

    /// <summary>其餘受支持元件原有的複製與補值節點上限。</summary>
    private const int DefaultNodeLimit = 256;

    /// <summary>
    /// 以寫前候選為唯一功能值來源，補入經固定型別／值及正式 root 驗證的服務端輔助資訊。
    /// 非空候選值永不覆蓋；不屬精確名單或已完成的舊候選保留原參照，不能藉此正規化舊 metadata。
    /// </summary>
    /// <param name="addition">本輪正式 SDK 回應已綁定的純值增量；父層先證明 baseline 無此 root。</param>
    /// <param name="actual">單一來源完整純值投影；只允許讀固定路徑，不複製或保存字典。</param>
    /// <param name="root">必須與 entity、collection、正式 MetadataId 完整相符的精確元件路徑。</param>
    /// <param name="ct">同步命令 owner 的取消 token；沒有註冊、延後工作或跨呼叫狀態。</param>
    /// <returns>補值時為獨立唯讀純值；範圍外／舊候選或原樣來源借用原候選，仍須完整 Equal 與兩來源檢查。</returns>
    internal static IReadOnlyDictionary<string, Scalar> Complete(Addition addition,
        IReadOnlyDictionary<string, Scalar> actual, string root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var candidate = addition.Values;
        var eightChoice = GetEightChoiceReference(addition);
        if (!candidate.TryGetValue(".LogicalName", out var logical) || logical.Type != typeof(string).FullName ||
            logical.Value is not string name || !Allowed(addition, name) ||
            !candidate.TryGetValue(".EntityLogicalName", out var entity) || entity != Null())
            return candidate;
        var nodeLimit = addition.IsChangeOrderNewTable && !addition.IsKey &&
            candidate.TryGetValue(".OptionSet.Options", out var changeOrderOptions) &&
            changeOrderOptions is { Type: "Collection", Value: int optionCount } && optionCount is >= 1 and <= 64
            ? Math.Max(DefaultNodeLimit, 125 + 24 * optionCount) :
            eightChoice is not null ? EightOptionNodeLimit :
            addition.IsG4WireReference && G4ProductPhase.HasSixOptionWireReference(addition.Entity, name)
            ? SixOptionNodeLimit :
            addition.IsG3WireReference && G3ProductPhase.HasSevenOptionWireReference(addition.Entity, name) &&
            candidate.TryGetValue("", out var candidateContract) && candidateContract == Contract(typeof(PicklistAttributeMetadata)) &&
            candidate.TryGetValue(".OptionSet.Options", out var options) && options == new Scalar("Collection", 7)
            ? SevenOptionNodeLimit : DefaultNodeLimit;
        if (candidate.Count > nodeLimit || Read<string>(candidate, ".SchemaName", typeof(string).FullName!) != name)
            throw Invalid();
        var id = GuidValue(candidate, ".MetadataId");
        if (addition.Identity != "id:" + id.ToString("D") ||
            root != addition.Entity + "." + addition.Collection + "[" + addition.Identity + "]" ||
            GuidValue(actual, root + ".MetadataId") != id || ScalarValue(candidate, ".IsManaged") != Boolean(false))
            throw Invalid();

        // 合成 SDK 或尚未補值的完整來源可以仍是原候選；此時不接受任何預設差異。
        // 外層 Equal 仍會拒絕額外成員，不能把原樣返回當作跳過原子樹比較。
        if (actual.TryGetValue(root + ".EntityLogicalName", out var observedEntity) && observedEntity == Null())
        {
            if (eightChoice is not null) throw Invalid();
            return candidate;
        }
        var kind = ComponentType(addition, name);
        if (!candidate.TryGetValue("", out var contract) || contract != Contract(kind) ||
            !actual.TryGetValue(root, out var observedContract) || observedContract != contract)
            throw Invalid();
        var completion = new Completion(candidate, actual, root, nodeLimit, ct);
        completion.Fixed(".EntityLogicalName", Text(addition.Entity));
        completion.Fixed(".IntroducedVersion", Text(eightChoice?.AttributeIntroducedVersion ?? "1.0.0.0"));
        if (eightChoice is not null)
            completion.Fixed(".DefaultFormValue", eightChoice.DefaultFormValue is int value ? new(typeof(int).FullName!, value) : Null());
        completion.Label(".DisplayName", ".DisplayName");
        completion.Managed(".IsCustomizable", "iscustomizable", !addition.IsKey);
        if (addition.IsKey)
        {
            completion.Fixed(".IsExportKey", Boolean(false));
            completion.Fixed(".IsSynchronous", Boolean(false));
            completion.Job(requireActiveEmpty: addition.IsG3WireReference);
        }
        else
        {
            completion.Attribute(kind, addition.Entity, name, addition.HasNewTableWireReference, addition.IsCrA011WireReference,
                addition.UsesSequentialColumnNumbers || G2KeyColumnPhase.Columns.Any(column =>
                column.Entity == addition.Entity && column.Field == name) ? addition.PriorColumnMaximum : null, eightChoice,
                addition.IsChangeOrderNewTable);
        }
        var completed = completion.Finish();
        if (eightChoice is not null && completed.Count != EightOptionNodeLimit) throw Invalid();
        return completed;
    }

    /// <summary>
    /// 只允許在核定的新職分類別父欄使用取證組合。呼叫端先重驗行事曆正式收據，
    /// 此處再核對表欄、局部選項型別及兩個已知完整組合，避免其他欄取得額外預設能力。
    /// </summary>
    internal static G3EightChoiceColumnObservation.ServerTuple? GetEightChoiceReference(Addition addition)
    {
        var reference = addition.G3EightChoiceReference;
        if (reference is null) return null;
        if (addition is not { Entity: "new_servicerole", Collection: "Attributes", IsKey: false, AttributeName: null,
                IsNewPlannedRelationship: false, IsG3WireReference: true, G3LookupNameLength: 0,
                IsG2ExistingComponent: false, IsTrialStage: false, IsBindingInvite: false } ||
            ScalarValue(addition.Values, "") != Contract(typeof(PicklistAttributeMetadata)) ||
            ScalarValue(addition.Values, ".LogicalName") != Text("new_category") ||
            ScalarValue(addition.Values, ".EntityLogicalName") != Null() ||
            ScalarValue(addition.Values, ".DefaultFormValue") != Null() ||
            ScalarValue(addition.Values, ".IntroducedVersion") != Null() ||
            ScalarValue(addition.Values, ".OptionSet.IntroducedVersion") != Null() ||
            ScalarValue(addition.Values, ".OptionSet.IsGlobal") != Boolean(false) ||
            ScalarValue(addition.Values, ".OptionSet.Options") != new Scalar("Collection", 8) ||
            reference is not ({ DefaultFormValue: null, AttributeIntroducedVersion: "1.0.0.0", OptionSetIntroducedVersion: "1.0.0.0", DerivedIntroducedVersion: "1.0.0.0" } or
                { DefaultFormValue: -1, AttributeIntroducedVersion: "1.0", OptionSetIntroducedVersion: "1.0.0.0", DerivedIntroducedVersion: "1.0" }))
            throw Invalid();
        return reference;
    }

    /// <summary>名稱必須與正式實體及集合配對；局部選項與關聯不共用這項補值授權。</summary>
    private static bool Allowed(Addition addition, string name)
    {
        if (addition.AttributeName is not null || addition.IsNewPlannedRelationship) return false;
        if (addition.IsCrA011WireReference)
            return !addition.IsKey && addition.Collection == "Attributes" &&
                G3VenueBookingChangeOrder.IsAllowedFieldName(addition.Entity, name);
        if (addition.IsBindingInvite)
            return addition.IsKey
                ? addition.Entity == "contact" && addition.Collection == "Keys" && name == "new_ak_gs2linebinding"
                : addition.Collection == "Attributes" && ((addition.Entity == "contact" && name == "new_gs2linebindingkey") ||
                    (addition.Entity == "new_memberinvite" && name is "new_channelid" or "new_redeemoperationid" or "new_redeemersubjectdigest"));
        if (addition.IsTrialStage)
            return addition.Entity == G1SecondBatch.PaymentIntent && addition.Collection == "Attributes" &&
                !addition.IsKey && name == G1SecondBatch.TrialStageField;
        if (addition.HasNewTableWireReference)
            return (!addition.IsG4WireReference || G4ProductPhase.IsPlatformTable(addition.Entity)) &&
                (!addition.IsG5WireReference || G5ProductPhase.IsSurveyTable(addition.Entity)) &&
                addition.Collection == (addition.IsKey ? "Keys" : "Attributes");
        if (addition.IsG2ExistingComponent)
            return G2ProductPhase.IsExistingExtension(addition.Entity) &&
                addition.Collection == (addition.IsKey ? "Keys" : "Attributes");
        if (addition.IsKey) return addition.Entity == "account" && addition.Collection == "Keys" && name == "new_ak_tenant";
        return addition.Collection == "Attributes" &&
            (addition.Entity == "account" && (name is "new_istenant" or "new_tenantcode" or "new_istesttenant" or
                "new_timezone" or "new_logourl" or "new_themecolor" or "new_channelslot") ||
             addition.Entity == "contact" && name == "new_lineid" ||
             G2KeyColumnPhase.Columns.Any(column => column.Entity == addition.Entity && column.Field == name));
    }

    /// <summary>依本輪寫前候選辨識 G2 或 G3 參照所支持的型別，FS 沿用原欄名及型別範圍。</summary>
    private static Type ComponentType(Addition addition, string name)
    {
        if (addition.IsKey) return typeof(EntityKeyMetadata);
        if (addition.IsCrA011WireReference)
            return G3VenueBookingChangeOrder.AttributeMetadataType(addition.Entity, name);
        if (addition.IsTrialStage) return typeof(PicklistAttributeMetadata);
        if (addition.IsBindingInvite) return name == "new_channelid" ? typeof(LookupAttributeMetadata) : typeof(StringAttributeMetadata);
        if (!addition.IsG2ExistingComponent && !addition.HasNewTableWireReference)
            return name is "new_istenant" or "new_istesttenant" ? typeof(PicklistAttributeMetadata) :
                name == "new_channelslot" ? typeof(LookupAttributeMetadata) : typeof(StringAttributeMetadata);
        var contract = ScalarValue(addition.Values, "");
        if (addition.HasNewTableWireReference &&
            !(contract == Contract(typeof(IntegerAttributeMetadata)) ||
              contract == Contract(typeof(PicklistAttributeMetadata)) ||
              contract == Contract(typeof(MemoAttributeMetadata)) &&
                  ScalarValue(addition.Values, ".Format") == Enum(StringFormat.TextArea) ||
              contract == Contract(typeof(StringAttributeMetadata)) &&
                  ScalarValue(addition.Values, ".Format") == Enum(StringFormat.Text) ||
              contract == Contract(typeof(DateTimeAttributeMetadata)) &&
                  IsReferencedDateTime(addition.Values) ||
              contract == Contract(typeof(LookupAttributeMetadata)) &&
                  (addition.Values.TryGetValue(".Targets[text:account]", out var account) && account == Text("account") ||
                   addition.Values.TryGetValue(".Targets[text:contact]", out var contact) && contact == Text("contact") ||
                   addition.G3LookupNameLength is 100 or 120 or 300 ||
                   addition is { IsChangeOrderNewTable: true, G3LookupNameLength: > 0 and <= 4000 })))
            throw Invalid();
        if (contract == Contract(typeof(StringAttributeMetadata))) return typeof(StringAttributeMetadata);
        if (addition.HasNewTableWireReference && contract == Contract(typeof(MemoAttributeMetadata))) return typeof(MemoAttributeMetadata);
        if (contract == Contract(typeof(DateTimeAttributeMetadata))) return typeof(DateTimeAttributeMetadata);
        if (contract == Contract(typeof(IntegerAttributeMetadata))) return typeof(IntegerAttributeMetadata);
        if (contract == Contract(typeof(PicklistAttributeMetadata))) return typeof(PicklistAttributeMetadata);
        if (contract == Contract(typeof(LookupAttributeMetadata))) return typeof(LookupAttributeMetadata);
        throw Invalid();
    }

    /// <summary>只認證已封存的行為及格式配對；混用或缺漏不得使用 G3 補值。</summary>
    private static bool IsReferencedDateTime(IReadOnlyDictionary<string, Scalar> values)
    {
        var behavior = ScalarValue(values, ".DateTimeBehavior.Value");
        var format = ScalarValue(values, ".Format");
        return (behavior, format) == (Text("UserLocal"), Enum(DateTimeFormat.DateAndTime)) ||
               (behavior, format) == (Text("DateOnly"), Enum(DateTimeFormat.DateOnly));
    }

    /// <summary>
    /// 單次操作區域 owner；只保留純值來源到同步 Finish，沒有共享狀態或外部資源。
    /// 複製候選與補值均使用呼叫端已依元件身分選定的固定上限，任何失敗不發布部分結果。
    /// </summary>
    private sealed class Completion
    {
        private readonly IReadOnlyDictionary<string, Scalar> candidate;
        private readonly IReadOnlyDictionary<string, Scalar> actual;
        private readonly string root;
        private readonly int nodeLimit;
        private readonly CancellationToken ct;
        private readonly Dictionary<string, Scalar> result = new(StringComparer.Ordinal);

        /// <summary>完整複製寫前候選的不可變值，逐項檢查取消，不取得 actual 的列舉器或 SDK 參照。</summary>
        internal Completion(IReadOnlyDictionary<string, Scalar> candidate,
            IReadOnlyDictionary<string, Scalar> actual, string root, int nodeLimit, CancellationToken ct)
        {
            this.candidate = candidate;
            this.actual = actual;
            this.root = root;
            this.nodeLimit = nodeLimit;
            this.ct = ct;
            foreach (var pair in candidate)
            {
                ct.ThrowIfCancellationRequested();
                if (result.Count >= nodeLimit || !IsPure(pair.Value) || !result.TryAdd(pair.Key, pair.Value)) throw Invalid();
            }
        }

        /// <summary>
        /// 僅填原 null 或原 null 父節點下的固定成員，任何非空功能值完整保留供外層比較。
        /// 可新增路徑只由本類別的明列呼叫產生，不能用前綴或來源列舉加入未知成員。
        /// </summary>
        internal void Fixed(string path, Scalar expected)
        {
            ct.ThrowIfCancellationRequested();
            if (candidate.TryGetValue(path, out var original))
            {
                if (original != Null()) return;
            }
            else
            {
                var parent = path;
                var nullParent = false;
                while (parent.LastIndexOf('.') is var split && split >= 0)
                {
                    parent = parent[..split];
                    if (candidate.TryGetValue(parent, out var value) && value == Null()) { nullParent = true; break; }
                }
                if (!nullParent) return;
            }
            if (!actual.TryGetValue(root + path, out var observed) || observed != expected) throw Invalid();
            result[path] = expected;
            if (result.Count > nodeLimit) throw Invalid();
        }

        /// <summary>建立固定 managed property 四個成員；名稱與 Value 不從服務端推測。</summary>
        internal void Managed(string path, string logicalName, bool value)
        {
            Fixed(path, Contract(typeof(BooleanManagedProperty)));
            Fixed(path + ".CanBeChanged", Boolean(true));
            Fixed(path + ".ManagedPropertyLogicalName", Text(logicalName));
            Fixed(path + ".Value", Boolean(value));
        }

        /// <summary>空說明沒有翻譯、使用者語系或隱藏本文；原有非空候選仍原封保留。</summary>
        private void EmptyLabel(string path)
        {
            Fixed(path, Contract(typeof(Microsoft.Xrm.Sdk.Label)));
            Fixed(path + ".LocalizedLabels", new("Collection", 0));
            Fixed(path + ".UserLocalizedLabel", Null());
        }

        /// <summary>
        /// 標籤功能內容只來自寫前單一 LCID 翻譯；副本與正式翻譯必須同文案、LCID 及非空 ID。
        /// OptionSet 顯示名稱可由父欄標籤推導，但不接受服務端新增任意翻譯或 option。
        /// </summary>
        internal void Label(string destination, string source)
        {
            ct.ThrowIfCancellationRequested();
            if (Read<int>(candidate, source + ".LocalizedLabels", "Collection") != 1 ||
                ScalarValue(candidate, source) != Contract(typeof(Microsoft.Xrm.Sdk.Label))) throw Invalid();
            int? language = null;
            var prefix = source + ".LocalizedLabels[lcid:";
            foreach (var pair in candidate)
            {
                ct.ThrowIfCancellationRequested();
                if (!pair.Key.StartsWith(prefix, StringComparison.Ordinal) ||
                    !pair.Key.EndsWith("].LanguageCode", StringComparison.Ordinal)) continue;
                if (language is not null || pair.Value.Type != typeof(int).FullName ||
                    pair.Value.Value is not int code || code is <= 0 or > 65535) throw Invalid();
                language = code;
            }
            if (language is not { } lcid) throw Invalid();
            var suffix = ".LocalizedLabels[lcid:" + lcid.ToString(CultureInfo.InvariantCulture) + "]";
            var planned = source + suffix;
            if (ScalarValue(candidate, planned) != Contract(typeof(LocalizedLabel))) throw Invalid();
            var text = Read<string>(candidate, planned + ".Label", typeof(string).FullName!);
            var translated = destination + suffix;
            var labelId = candidate.TryGetValue(translated + ".MetadataId", out var originalId) && originalId != Null()
                ? GuidValue(candidate, translated + ".MetadataId") : GuidValue(actual, root + translated + ".MetadataId");
            Fixed(destination, Contract(typeof(Microsoft.Xrm.Sdk.Label)));
            Fixed(destination + ".LocalizedLabels", new("Collection", 1));
            Translation(translated, text, lcid, labelId);
            Translation(destination + ".UserLocalizedLabel", text, lcid, labelId);
        }

        /// <summary>固定完整翻譯五個成員；UserLocalizedLabel 的 ID 取已驗證同語系正式翻譯。</summary>
        private void Translation(string path, string text, int lcid, Guid id)
        {
            Fixed(path, Contract(typeof(LocalizedLabel)));
            Fixed(path + ".IsManaged", Boolean(false));
            Fixed(path + ".Label", Text(text));
            Fixed(path + ".LanguageCode", new(typeof(int).FullName!, lcid));
            Fixed(path + ".MetadataId", new(typeof(Guid).FullName!, id));
        }

        /// <summary>
        /// 共同新欄固定預設，子型別只由本案名稱與寫前契約決定；不覆蓋安全、稽核或必填設定。
        /// ColumnNumber 與時間為本正式 root 的輔助收據。六張舊表各建立一個可空鍵欄，
        /// SDK 讀回證實序號為寫前最大值加一；CX-026 依原計畫順序逐欄加一並保留一個名稱衍生欄。
        /// FS 沿用原有序號門檻，各批完整保留其他功能值的精確比較。
        /// </summary>
        internal void Attribute(Type kind, string entity, string name, bool g3, bool crA011, int? priorColumnMaximum,
            G3EightChoiceColumnObservation.ServerTuple? eightChoice, bool changeOrderNewTable)
        {
            foreach (var path in new[] { ".CanBeSecuredForCreate", ".CanBeSecuredForRead", ".CanBeSecuredForUpdate",
                ".IsCustomAttribute", ".IsValidForCreate", ".IsValidForForm", ".IsValidForGrid", ".IsValidForRead", ".IsValidForUpdate" })
                Fixed(path, Boolean(true));
            foreach (var path in new[] { ".IsDataSourceSecret", ".IsFilterable", ".IsLogical", ".IsPrimaryId", ".IsPrimaryName",
                ".IsRequiredForForm", ".IsRetrievable", ".IsSearchable" })
                Fixed(path, Boolean(false));
            Managed(".CanModifyAdditionalSettings", "canmodifyadditionalsettings", true);
            Managed(".IsGlobalFilterEnabled", "canmodifyglobalfiltersettings", false);
            Managed(".IsRenameable", "isrenameable", true);
            Managed(".IsSortableEnabled", "canmodifyissortablesettings", false);
            Managed(".IsValidForAdvancedFind", "canmodifysearchsettings", true);
            Fixed(".IsAuditEnabled.ManagedPropertyLogicalName", Text("canmodifyauditsettings"));
            Fixed(".RequiredLevel.ManagedPropertyLogicalName", Text("canmodifyrequirementlevelsettings"));
            EmptyLabel(".Description");
            var column = Read<int>(actual, root + ".ColumnNumber", typeof(int).FullName!);
            if (priorColumnMaximum is int maximum
                ? maximum is <= 0 or int.MaxValue || column != maximum + 1
                : column < 10000) throw Invalid();
            Fixed(".ColumnNumber", new(typeof(int).FullName!, column));
            Times();
            var code = kind == typeof(PicklistAttributeMetadata) ? AttributeTypeCode.Picklist :
                kind == typeof(StringAttributeMetadata) ? AttributeTypeCode.String :
                kind == typeof(MemoAttributeMetadata) ? AttributeTypeCode.Memo :
                kind == typeof(DateTimeAttributeMetadata) ? AttributeTypeCode.DateTime :
                kind == typeof(IntegerAttributeMetadata) ? AttributeTypeCode.Integer :
                kind == typeof(BigIntAttributeMetadata) ? AttributeTypeCode.BigInt :
                kind == typeof(UniqueIdentifierAttributeMetadata) ? AttributeTypeCode.Uniqueidentifier :
                kind == typeof(BooleanAttributeMetadata) ? AttributeTypeCode.Boolean : AttributeTypeCode.Lookup;
            if (ScalarValue(candidate, ".AttributeType") != Enum(code)) throw Invalid();
            if (kind == typeof(LookupAttributeMetadata))
            {
                Fixed(".Format", Enum(LookupFormat.None));
                return;
            }
            if (kind == typeof(MemoAttributeMetadata))
            {
                // Memo 的實測來源保留 null；不得套用一般字串欄的公式與 SourceType 預設。
                if (Read<int>(candidate, ".MaxLength", typeof(int).FullName!) is <= 0 or > 4000) throw Invalid();
                Fixed(".ImeMode", Enum(ImeMode.Auto));
                Fixed(".IsLocalizable", Boolean(false));
                return;
            }
            Fixed(".FormulaDefinition", Text(""));
            Fixed(".SourceType", new(typeof(int).FullName!, 0));
            Fixed(".SourceTypeMask", new(typeof(int).FullName!, 0));
            if (crA011 && kind == typeof(BooleanAttributeMetadata))
            {
                BooleanOptions(name);
                return;
            }
            if (kind == typeof(StringAttributeMetadata))
            {
                var length = Read<int>(candidate, ".MaxLength", typeof(int).FullName!);
                if (length is <= 0 or > 4000 ||
                    ScalarValue(candidate, ".Format") != Enum(StringFormat.Text)) throw Invalid();
                Fixed(".DatabaseLength", new(typeof(int).FullName!, length * 2));
                Fixed(".FormatName", Contract(typeof(StringFormatName)));
                Fixed(".FormatName.Value", Text("Text"));
                Fixed(".ImeMode", Enum(ImeMode.Auto));
                Fixed(".IsLocalizable", Boolean(false));
            }
            else if (kind == typeof(DateTimeAttributeMetadata))
            {
                Managed(".CanChangeDateTimeBehavior", "canmodifybehavior", true);
                Fixed(".ImeMode", Enum(ImeMode.Inactive));
            }
            else if (kind == typeof(PicklistAttributeMetadata))
            {
                Options(entity, name, priorColumnMaximum.HasValue, g3, eightChoice, changeOrderNewTable);
            }
        }

        /// <summary>Boolean 選項只有固定 0／1 與兩個核定標籤，逐一比對正式 true／false option 樹。</summary>
        private void BooleanOptions(string name)
        {
            if (name != "new_needsapproval" ||
                ScalarValue(candidate, ".OptionSet.TrueOption.Value") != new Scalar(typeof(int).FullName!, 1) ||
                ScalarValue(candidate, ".OptionSet.FalseOption.Value") != new Scalar(typeof(int).FullName!, 0))
                throw Invalid();
            Label(".OptionSet.TrueOption.Label", ".OptionSet.TrueOption.Label");
            Label(".OptionSet.FalseOption.Label", ".OptionSet.FalseOption.Label");
            EmptyLabel(".OptionSet.TrueOption.Description");
            EmptyLabel(".OptionSet.FalseOption.Description");
        }

        /// <summary>所有標籤及值來自寫前候選。共用變更單驗清冊中的精確值集合，歷史階段維持各自連號及數量限制。</summary>
        private void Options(string entity, string name, bool sequentialColumn, bool g3,
            G3EightChoiceColumnObservation.ServerTuple? eightChoice, bool changeOrderNewTable)
        {
            var count = Read<int>(candidate, ".OptionSet.Options", "Collection");
            var validCount = changeOrderNewTable ? count is >= 1 and <= 64 : g3
                ? count is >= 2 and <= 5 || count == 6 && G4ProductPhase.HasSixOptionWireReference(entity, name) || count == 7 && G3ProductPhase.HasSevenOptionWireReference(entity, name) ||
                    count == 8 && eightChoice is not null
                : sequentialColumn ? count is 3 or 4 : count == 2;
            if (ScalarValue(candidate, ".OptionSet") != Contract(typeof(OptionSetMetadata)) || !validCount) throw Invalid();
            EmptyLabel(".OptionSet.Description");
            Label(".OptionSet.DisplayName", ".DisplayName");
            Fixed(".OptionSet.IntroducedVersion", Text(eightChoice?.OptionSetIntroducedVersion ?? "1.0.0.0"));
            Fixed(".OptionSet.IsCustomOptionSet", Boolean(true));
            Managed(".OptionSet.IsCustomizable", "iscustomizable", true);
            Fixed(".OptionSet.IsManaged", Boolean(false));
            Fixed(".OptionSet.MetadataId", new(typeof(Guid).FullName!, GuidValue(actual, root + ".OptionSet.MetadataId")));
            Fixed(".OptionSet.Name", Text((sequentialColumn ? entity : "new_" + entity) + "_" + name));
            // 通用清冊可宣告非連號選項。只從寫前候選取根，不從 actual 擷取值、數量或標籤。
            // 語系列也以右括號結尾，第一個閉括號必須就是路徑結尾，才是選項本身。
            const string optionPrefix = ".OptionSet.Options[option:";
            var roots = changeOrderNewTable
                ? candidate.Keys.Where(path => path.StartsWith(optionPrefix, StringComparison.Ordinal) &&
                    path.IndexOf(']', optionPrefix.Length) == path.Length - 1).ToArray()
                : Enumerable.Range(100000000, count).Select(number => ".OptionSet.Options[option:" +
                    number.ToString(CultureInfo.InvariantCulture) + "]").ToArray();
            if (roots.Length != count) throw Invalid();
            foreach (var option in roots)
            {
                var number = Read<int>(candidate, option + ".Value", typeof(int).FullName!);
                if (ScalarValue(candidate, option) != Contract(typeof(OptionMetadata)) ||
                    option != ".OptionSet.Options[option:" + number.ToString(CultureInfo.InvariantCulture) + "]") throw Invalid();
                EmptyLabel(option + ".Description");
                Fixed(option + ".IsManaged", Boolean(false));
                Label(option + ".Label", option + ".Label");
            }
        }

        /// <summary>合法日期 ticks 與固定 wire Kind 分開驗證，修改時間只能在同次建立後一分鐘內。</summary>
        private void Times()
        {
            var created = Read<long>(actual, root + ".CreatedOn", "DateTime");
            var modified = Read<long>(actual, root + ".ModifiedOn", "DateTime");
            if (created <= DateTime.MinValue.Ticks || created > DateTime.MaxValue.Ticks ||
                modified < created || modified > DateTime.MaxValue.Ticks || modified - created > TimeSpan.TicksPerMinute)
                throw Invalid();
            Fixed(".CreatedOn", new("DateTime", created));
            Fixed(".CreatedOn.Kind", new("DateTimeKind", 0));
            Fixed(".ModifiedOn", new("DateTime", modified));
            Fixed(".ModifiedOn.Kind", new("DateTimeKind", 0));
        }

        /// <summary>
        /// 新鍵的 job 僅接受本 root 下的固定 EntityReference 形狀；非空 ID 是輔助工作身份，
        /// 空 ID 僅在 Active(2) 表示沒有另一筆工作，Pending／InProgress／Failed 均拒絕此占位。
        /// Name、RowVersion 必須 null 且 KeyAttributes 為空，不能挾帶其他工作或替代身份。
        /// 正式鍵、Label、OptionSet 仍由非空 GuidValue 保護；不查詢或追蹤 job，未知成員由 Equal 拒絕。
        /// </summary>
        /// <param name="requireActiveEmpty">G3 參照只具 Active 空占位的讀回證據，未採樣的非空工作身分拒絕補值。</param>
        internal void Job(bool requireActiveEmpty)
        {
            ct.ThrowIfCancellationRequested();
            var jobId = Read<Guid>(actual, root + ".AsyncJob.Id", typeof(Guid).FullName!);
            if (requireActiveEmpty && jobId != Guid.Empty) throw Invalid();
            if (jobId == Guid.Empty && (!actual.TryGetValue(root + ".EntityKeyIndexStatus", out var status) ||
                status != Enum(EntityKeyIndexStatus.Active))) throw Invalid();
            var shape = new Dictionary<string, Scalar>(StringComparer.Ordinal)
            {
                [".AsyncJob"] = Contract(typeof(EntityReference)),
                [".AsyncJob.Id"] = new(typeof(Guid).FullName!, jobId),
                [".AsyncJob.LogicalName"] = Text("asyncoperation"),
                [".AsyncJob.Name"] = Null(),
                [".AsyncJob.RowVersion"] = Null(),
                [".AsyncJob.KeyAttributes"] = new("Collection", 0)
            };
            foreach (var pair in shape)
            {
                ct.ThrowIfCancellationRequested();
                if (!actual.TryGetValue(root + pair.Key, out var observed) || observed != pair.Value) throw Invalid();
                Fixed(pair.Key, pair.Value);
            }
        }

        /// <summary>取消後不發布，唯讀包裝只持有獨立純值字典，沒有回指來源或本 owner 的參照。</summary>
        internal ReadOnlyDictionary<string, Scalar> Finish()
        {
            ct.ThrowIfCancellationRequested();
            return new ReadOnlyDictionary<string, Scalar>(result);
        }
    }

    /// <summary>拒絕手工候選夾帶 SDK、集合或可變物件；只接受完整 guard 投影器能產生的封閉純值。</summary>
    private static bool IsPure(Scalar value) => value.Value is null or string or bool or byte or sbyte or short or ushort or
        int or uint or long or ulong or float or double or decimal or Guid or char;

    /// <summary>純值必須同時符合明列 wire 型別及 CLR 型別，不做寬鬆轉型、解析或文化相依比較。</summary>
    private static T Read<T>(IReadOnlyDictionary<string, Scalar> values, string path, string type) =>
        values.TryGetValue(path, out var value) && value.Type == type && value.Value is T typed ? typed : throw Invalid();

    /// <summary>需要比較完整 Scalar 時也先驗存在性；殘缺候選走同一受控拒絕而非字典索引例外。</summary>
    private static Scalar ScalarValue(IReadOnlyDictionary<string, Scalar> values, string path) =>
        values.TryGetValue(path, out var value) ? value : throw Invalid();

    /// <summary>Key／Label／OptionSet 正式身份只能是非空 Guid；Active job 空占位不經此入口，不能擴散豁免。</summary>
    private static Guid GuidValue(IReadOnlyDictionary<string, Scalar> values, string path)
    {
        var id = Read<Guid>(values, path, typeof(Guid).FullName!);
        return id != Guid.Empty ? id : throw Invalid();
    }

    /// <summary>固定 SDK 具體契約，不能採用 actual 提供的型別名稱作為預期。</summary>
    private static Scalar Contract(Type type) => new("Contract", type.FullName);
    /// <summary>文字只來自計畫候選或明列規則，不接納未知來源功能本文。</summary>
    private static Scalar Text(string value) => new(typeof(string).FullName!, value);
    /// <summary>固定布林 wire 型別與 CLR 值，不以字串或整數代替。</summary>
    private static Scalar Boolean(bool value) => new(typeof(bool).FullName!, value);
    /// <summary>enum 保持完整投影器的明列型別與 Int64 表示。</summary>
    private static Scalar Enum<T>(T value) where T : struct, Enum =>
        new(typeof(T).FullName!, Convert.ToInt64(value, CultureInfo.InvariantCulture));
    /// <summary>原 null 是明確純值，與缺少節點、空字串及空集合不同。</summary>
    private static Scalar Null() => new("null", null);
    /// <summary>固定安全訊息不含標籤、來源本文或身份值，原 SDK 故障仍由父流程保留與通知。</summary>
    private static InvalidDataException Invalid() => new("New planned component normalization rejected.");
}
