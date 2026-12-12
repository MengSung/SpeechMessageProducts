/*
檔案整體說明
目的與定位：FS本計畫新欄位的三個伺服器衍生名稱欄預期增量；只處理account的
new_istenantname、new_istesttenantname、new_channelslotname，另處理 G2 既有表新選項的名稱欄與
Contact 與 G3 Account 查閱各自的名稱及讀音欄，以及 CR-A-008 試用階段的名稱欄。G3 核定的自訂查閱只有單一名稱欄；共用新表只用當輪寫前目標主欄推導自訂查閱長度。不接觸 SDK 或 D365 寫入。
主要流程：先以本輪新增欄正式ID及寫前候選找到父欄，僅在父欄、衍生名稱與AttributeOf
精確相符且原baseline不存在時，依固定Virtual／String規則組合完整80／90節點。
集合計數由原預期加一，不抄actual計數。G3 職分類別的名稱欄版本由同一已驗八值收據固定。
所有舊節點與未知新節點留給完整Equal檢查。
信任與隔離：固定功能值、名稱、型別與選項來源均由本計畫候選推導；唯一動態資料是
本次新衍生欄的非空正式ID與建立時間收據。ID須與路徑一致且不同父ID；欄序號必為父欄
加一，時間必在父欄建立後一分鐘內、ModifiedOn等於CreatedOn。這些服務端輔助資料
不能作為放寬型別、讀寫權限、稽核、標籤或其他元件的依據；不採用整棵actual作預期。
有界與清理：每次只掃一次完整純值來源，每個欄位最多兩個衍生欄、每欄最多 90 固定節點；字典只活到
本次同步Apply，沒有共享cache、SDK、Task、timer或取消註冊，取消逐階段檢查。
驗證：真891差異fixture、錯父欄／名稱／型別／計數／時間及舊節點故障；離線不是實機。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>從核定的新父欄推導三種精確名稱欄，不存在通用前綴或寫後子樹忽略規則。</summary>
internal static class NewDerivedAttributeDefaults
{
    /// <summary>依核定寫前欄型保留固定衍生欄序號。Contact 與 G3 Account 均有兩個完整衍生欄。</summary>
    internal static int PlannedChildCount(UiMetadataPublicationGuard.NodeAddition addition)
    {
        if (!addition.UsesSequentialColumnNumbers || addition.Collection != "Attributes" ||
            !addition.Values.TryGetValue("", out var contract)) return 0;
        if (contract == Contract(typeof(PicklistAttributeMetadata))) return 1;
        if (contract != Contract(typeof(LookupAttributeMetadata))) return 0;
        if (addition.Values.TryGetValue(".Targets[text:contact]", out var target) && target == Text("contact") ||
            IsNewTableAccountLookup(addition)) return 2;
        if (addition is { IsChangeOrderNewTable: true, G3LookupNameLength: > 0 and <= 4000 } ||
            addition is { HasNewTableWireReference: true, G3LookupNameLength: 100 or 120 or 300 }) return 1;
        if (addition.IsBindingInvite && addition.Entity == "new_memberinvite" &&
            addition.Values.TryGetValue(".LogicalName", out var name) && name == Text("new_channelid") &&
            addition.Values.TryGetValue(".Targets[text:new_linechannel]", out var channel) && channel == Text("new_linechannel")) return 1;
        throw Invalid();
    }

    /// <summary>完成本案精確衍生增量；呼叫端獨占expected，原baseline及actual永不修改。</summary>
    /// <param name="baseline">首寫前完整純值，保護舊元件及正式身分。</param>
    /// <param name="additions">本次寫前捕捉並綁定SDK正式回應的新增元件。</param>
    /// <param name="expected">已完成顯式新增的操作區域候選。</param>
    /// <param name="actual">本次已發布或未發布來源，只供收據驗證及相等判斷。</param>
    /// <param name="requireAll">未發布來源必須包含全部核定衍生欄。</param>
    /// <param name="ct">同步owner取消，不註冊回呼或延後工作。</param>
    internal static void Add(UiMetadataPublicationGuard.Snapshot baseline,
        IReadOnlyList<UiMetadataPublicationGuard.NodeAddition> additions,
        Dictionary<string, UiMetadataPublicationGuard.Scalar> expected,
        IReadOnlyDictionary<string, UiMetadataPublicationGuard.Scalar> actual, bool requireAll, CancellationToken ct)
    {
        var parents = new Dictionary<(string Entity, string Parent), (UiMetadataPublicationGuard.NodeAddition Addition, int Children)>();
        foreach (var addition in additions)
        {
            ct.ThrowIfCancellationRequested();
            if (addition.Collection != "Attributes" || !addition.Values.TryGetValue(".LogicalName", out var name) ||
                name.Value is not string parent) continue;
            var count = PlannedChildCount(addition);
            if (count == 0 && addition.Entity == "account" && parent is "new_istenant" or "new_istesttenant" or "new_channelslot") count = 1;
            if (count > 0 && !parents.TryAdd((addition.Entity, parent), (addition, count))) throw Invalid();
        }
        if (parents.Count == 0) return;
        var children = new Dictionary<(string Entity, string Name), string>();
        foreach (var pair in actual)
        {
            ct.ThrowIfCancellationRequested();
            if (!pair.Key.EndsWith("].AttributeOf", StringComparison.Ordinal) ||
                pair.Value.Type != typeof(string).FullName || pair.Value.Value is not string parent) continue;
            var separator = pair.Key.IndexOf(".Attributes[id:", StringComparison.Ordinal);
            if (separator <= 0) continue;
            var entity = pair.Key[..separator];
            if (!parents.TryGetValue((entity, parent), out var spec)) continue;
            var root = pair.Key[..^12];
            if (actual.TryGetValue(root + ".LogicalName", out var name) && name.Type == typeof(string).FullName &&
                name.Value is string childName && (childName == parent + "name" || spec.Children == 2 && childName == parent + "yominame") &&
                !children.TryAdd((entity, childName), root)) throw Invalid();
        }
        foreach (var (parentKey, spec) in parents)
        {
            ct.ThrowIfCancellationRequested();
            var (entity, parent) = parentKey;
            var parentRoot = entity + ".Attributes[" + spec.Addition.Identity + "]";
            if (!expected.ContainsKey(parentRoot)) continue;
            // 尚未補值的合成 SDK 精確候選不會產生衍生欄；由外層完整集合比較拒絕額外元件。
            if (!expected.TryGetValue(parentRoot + ".EntityLogicalName", out var owner) || owner != Text(entity)) continue;
            var version = NewPlannedComponentServerDefaults.GetEightChoiceReference(spec.Addition)?.DerivedIntroducedVersion ?? "1.0.0.0";
            var column = Value<int>(expected, parentRoot + ".ColumnNumber", typeof(int).FullName!);
            var created = Value<long>(expected, parentRoot + ".CreatedOn", "DateTime");
            if (column < (spec.Addition.UsesSequentialColumnNumbers ? 1 : 10000) || column > int.MaxValue - spec.Children) throw Invalid();
            var lookupLength = spec.Children == 2 ? 160 : parent == "new_channelslot" || spec.Addition.IsBindingInvite
                ? 100 : spec.Addition.G3LookupNameLength;
            for (var offset = 1; offset <= spec.Children; offset++)
            {
                ct.ThrowIfCancellationRequested();
                var yomi = offset == 2;
                if (!children.TryGetValue((entity, parent + (yomi ? "yominame" : "name")), out var root))
                {
                    if (requireAll) throw Invalid();
                    continue;
                }
                if (baseline.Values.ContainsKey(root) || expected.ContainsKey(root)) throw Invalid();
                var id = GuidValue(actual, root + ".MetadataId");
                if (id == GuidValue(expected, parentRoot + ".MetadataId") || root != entity + ".Attributes[id:" + id.ToString("D") + "]") throw Invalid();
                var childCreated = Value<long>(actual, root + ".CreatedOn", "DateTime");
                if (childCreated < created || childCreated > DateTime.MaxValue.Ticks || childCreated - created > TimeSpan.TicksPerMinute ||
                    Value<long>(actual, root + ".ModifiedOn", "DateTime") != childCreated) throw Invalid();
                var length = yomi && !IsNewTableAccountLookup(spec.Addition) ? 450 : lookupLength;
                var defaults = Build(entity, parent, id, column + offset, childCreated, length, yomi, version);
                foreach (var pair in defaults)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!actual.TryGetValue(root + pair.Key, out var observed) || observed != pair.Value ||
                        !expected.TryAdd(root + pair.Key, pair.Value) || expected.Count > 1_000_000) throw Invalid();
                }
                var count = Value<int>(expected, entity + ".Attributes", "Collection");
                if (count is < 0 or >= 2048) throw Invalid();
                expected[entity + ".Attributes"] = new("Collection", count + 1);
            }
        }
    }

    /// <summary>Account 標準查閱須已由 G3 或 G4 只新增清單核准，名稱和讀音皆為 160 字；其他查閱規則不沿用。</summary>
    private static bool IsNewTableAccountLookup(UiMetadataPublicationGuard.NodeAddition addition) =>
        addition.HasNewTableWireReference &&
        addition.Values.TryGetValue(".Targets[text:account]", out var target) && target == Text("account");

    /// <summary>以固定型別及已由父欄核對的版本產生完整原子樹；不從 actual 列舉或複製未知屬性。</summary>
    private static Dictionary<string, UiMetadataPublicationGuard.Scalar> Build(string entity, string parent, Guid id, int column,
        long created, int lookupLength, bool yomi, string version)
    {
        var lookup = lookupLength > 0;
        var values = new Dictionary<string, UiMetadataPublicationGuard.Scalar>(StringComparer.Ordinal)
        {
            [""] = Contract(lookup ? typeof(StringAttributeMetadata) : typeof(AttributeMetadata)),
            [".AttributeOf"] = Text(parent),
            [".AttributeType"] = Enum(lookup ? AttributeTypeCode.String : AttributeTypeCode.Virtual),
            [".AttributeTypeName"] = Contract(typeof(AttributeTypeDisplayName)),
            [".AttributeTypeName.Value"] = Text(lookup ? "StringType" : "VirtualType"),
            [".ColumnNumber"] = new(typeof(int).FullName!, column),
            [".CreatedOn"] = new("DateTime", created), [".CreatedOn.Kind"] = new("DateTimeKind", 0),
            [".ModifiedOn"] = new("DateTime", created), [".ModifiedOn.Kind"] = new("DateTimeKind", 0),
            [".EntityLogicalName"] = Text(entity), [".IntroducedVersion"] = Text(version),
            [".LogicalName"] = Text(parent + (yomi ? "yominame" : "name")), [".SchemaName"] = Text(parent + (yomi ? "YomiName" : "Name")),
            [".MetadataId"] = new(typeof(Guid).FullName!, id),
            [".SourceType"] = lookup ? new(typeof(int).FullName!, 0) : Null()
        };
        foreach (var name in new[] { "AutoNumberFormat", "DeprecatedVersion", "ExternalName", "InheritsFrom", "LinkedAttributeId", "Settings" })
            values["." + name] = Null();
        foreach (var name in new[] { "CanBeSecuredForCreate", "CanBeSecuredForRead", "CanBeSecuredForUpdate",
            "IsDataSourceSecret", "IsFilterable", "IsManaged", "IsPrimaryId", "IsPrimaryName",
            "IsRequiredForForm", "IsRetrievable", "IsSearchable", "IsSecured", "IsValidForCreate",
            "IsValidForForm", "IsValidForGrid", "IsValidForUpdate", "IsValidODataAttribute" })
            values["." + name] = Boolean(false);
        values[".IsCustomAttribute"] = Boolean(true);
        values[".IsLogical"] = Boolean(true);
        values[".IsValidForRead"] = Boolean(true);
        Managed(values, ".CanModifyAdditionalSettings", "canmodifyadditionalsettings", true);
        Managed(values, ".IsAuditEnabled", "canmodifyauditsettings", lookup);
        Managed(values, ".IsCustomizable", "iscustomizable", true);
        Managed(values, ".IsGlobalFilterEnabled", "canmodifyglobalfiltersettings", false);
        Managed(values, ".IsRenameable", "isrenameable", true);
        Managed(values, ".IsSortableEnabled", "canmodifyissortablesettings", false);
        Managed(values, ".IsValidForAdvancedFind", "canmodifysearchsettings", false);
        values[".RequiredLevel"] = Contract(typeof(AttributeRequiredLevelManagedProperty));
        values[".RequiredLevel.CanBeChanged"] = Boolean(true);
        values[".RequiredLevel.ManagedPropertyLogicalName"] = Text("canmodifyrequirementlevelsettings");
        values[".RequiredLevel.Value"] = Enum(AttributeRequiredLevel.None);
        EmptyLabel(values, ".Description");
        EmptyLabel(values, ".DisplayName");
        if (lookup)
        {
            values[".DatabaseLength"] = new(typeof(int).FullName!, lookupLength * 2);
            values[".MaxLength"] = new(typeof(int).FullName!, lookupLength);
            values[".Format"] = Enum(StringFormat.Text);
            values[".FormatName"] = Contract(typeof(StringFormatName));
            values[".FormatName.Value"] = Text("Text");
            values[".FormulaDefinition"] = Text("");
            values[".ImeMode"] = Enum(ImeMode.Auto);
            values[".IsLocalizable"] = Boolean(false);
            values[".SourceTypeMask"] = new(typeof(int).FullName!, 0);
            values[".YomiOf"] = yomi ? Text(parent + "name") : Null();
        }
        return values;
    }

    /// <summary>固定managed property四節點，不以只檢查Value漏掉CanBeChanged或設定名稱。</summary>
    private static void Managed(Dictionary<string, UiMetadataPublicationGuard.Scalar> values, string root, string name, bool value)
    {
        values[root] = Contract(typeof(BooleanManagedProperty));
        values[root + ".CanBeChanged"] = Boolean(true);
        values[root + ".ManagedPropertyLogicalName"] = Text(name);
        values[root + ".Value"] = Boolean(value);
    }
    /// <summary>本案衍生欄沒有顯示標籤，固定空集合且沒有使用者語系標籤；新增文字一律拒絕。</summary>
    private static void EmptyLabel(Dictionary<string, UiMetadataPublicationGuard.Scalar> values, string root)
    {
        values[root] = Contract(typeof(Label));
        values[root + ".LocalizedLabels"] = new("Collection", 0);
        values[root + ".UserLocalizedLabel"] = Null();
    }
    /// <summary>只接受完整純值投影的指定CLR型別，未知或缺少的收據直接拒絕。</summary>
    private static T Value<T>(IReadOnlyDictionary<string, UiMetadataPublicationGuard.Scalar> values, string key, string type) =>
        values.TryGetValue(key, out var value) && value.Type == type && value.Value is T result ? result : throw Invalid();
    /// <summary>正式metadata身分不能為空、字串或臨時請求token。</summary>
    private static Guid GuidValue(IReadOnlyDictionary<string, UiMetadataPublicationGuard.Scalar> values, string key)
    {
        var id = Value<Guid>(values, key, typeof(Guid).FullName!);
        return id != Guid.Empty ? id : throw Invalid();
    }
    /// <summary>固定SDK契約型別名，不接受來源任意替換具體型別。</summary>
    private static UiMetadataPublicationGuard.Scalar Contract(Type type) => new("Contract", type.FullName);
    /// <summary>計畫或型別規則生成的文字，不保存SDK或任意來源本文。</summary>
    private static UiMetadataPublicationGuard.Scalar Text(string value) => new(typeof(string).FullName!, value);
    /// <summary>固定布林值，不用寬鬆字串比較。</summary>
    private static UiMetadataPublicationGuard.Scalar Boolean(bool value) => new(typeof(bool).FullName!, value);
    /// <summary>SDK enum的純值型別與Int64表示保持完整護欄格式。</summary>
    private static UiMetadataPublicationGuard.Scalar Enum<T>(T value) where T : struct, Enum =>
        new(typeof(T).FullName!, Convert.ToInt64(value, CultureInfo.InvariantCulture));
    /// <summary>null是明確節點，不以缺省或空字串代替。</summary>
    private static UiMetadataPublicationGuard.Scalar Null() => new("null", null);
    /// <summary>固定無秘密拒絕訊息，完整原始SDK故障仍由外層命令處理。</summary>
    private static InvalidDataException Invalid() => new("New derived attribute normalization rejected.");
}
