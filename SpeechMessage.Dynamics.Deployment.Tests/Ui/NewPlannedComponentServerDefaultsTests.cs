/*
檔案整體說明
目的與定位：隔離驗證 FS 八個計畫新欄與 account.new_ak_tenant 的純值補值器，
使用唯讀重播 fixture 的寫前候選與服務端投影，不呼叫 SDK、SQL、LINE 或發布流程。
主要功能與流程：以反射呼叫固定 Complete 介面，方法不存在時由明確斷言形成真 RED；
八欄與鍵直接比較真實原子樹，G2 六欄以 FS 字串形狀、核定欄規格及實機序號合成重播，鍵的 Active(2)／空 job ID 僅是固定空參照占位，
並非另一筆工作的正式身份；另測合成非空 job 收據，索引狀態仍由父 guard 既有規則負責。
保護契約：完整保留候選的非空功能值，固定預設必須逐項符合型別和值；標籤文字、LCID、
正式身份與使用者語系副本一致。未知節點、錯 root、日期逆序、空身份、舊候選及取消均拒絕。
隔離與擁有權：每案獨占字典，JsonDocument 以 using 同步釋放；測試後清空輸入驗證輸出
不持有可變來源，禁止列舉來源的替身證明產品只讀固定路徑。沒有靜態快取或背景資源。
驗證邊界：只執行本類別的離線定向案例，原子樹最終比較仍使用真正 guard.Equal；
衍生 250 節點、baseline 授權及完整整合由父代理驗證，這些測試不宣稱實機成功。
*/
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Addition = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.NodeAddition;

namespace SpeechMessage.Dynamics.Deployment.Tests.Ui;

/// <summary>由獨立 fixture 與單一故障注入保護精確補值，不用產品補值表自行產生測試預期。</summary>
public sealed class NewPlannedComponentServerDefaultsTests
{
    /// <summary>八個真實新欄必須完整相等，且各自差異數與原始證據一致，總計 619 節點。</summary>
    /// <param name="name">fixture 正式欄位邏輯名，非顯示文字或暫時索引。</param>
    /// <param name="differences">原始證據逐欄的固定差異數，防止只完成少數預設即誤報成功。</param>
    [Theory]
    [InlineData("new_istenant", 109)]
    [InlineData("new_tenantcode", 68)]
    [InlineData("new_istesttenant", 109)]
    [InlineData("new_timezone", 68)]
    [InlineData("new_logourl", 68)]
    [InlineData("new_themecolor", 68)]
    [InlineData("new_lineid", 68)]
    [InlineData("new_channelslot", 61)]
    public void EightRealNewFields_CompleteExact619Differences(string name, int differences)
    {
        var (addition, actual) = Fixture(name);
        var completed = Complete(addition, actual);
        Assert.Equal(differences, DifferenceCount(addition.Values, completed));
        Equal(completed, Tree(addition, actual));
    }

    /// <summary>
    /// 將 FS 伺服器形狀映射到 G2 六欄，注入已唯讀確認的各表序號及寫前上限。
    /// 核對完整已發布比較，並拒絕舊欄序號、跳號及未知節點。字典為本案例獨占的純值。
    /// </summary>
    [Fact]
    public void G2KeyColumns_CompleteOnlyKnownOptionalStringDefaults()
    {
        var maximumColumnNumbers = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["new_present_record"] = 158,
            ["new_group_present_weekly_report"] = 86,
            ["new_registration_form"] = 55,
            ["new_fee"] = 100,
            ["new_dedication"] = 48,
            ["new_dedication_booking"] = 69
        };
        foreach (var (entity, _, field, label, maximumLength) in G2KeyColumnPhase.Columns)
        {
            var (baseline, fixture) = Fixture("new_logourl");
            var candidate = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal);
            var actualTree = Tree(baseline, fixture);
            var maximumColumn = maximumColumnNumbers[entity];
            actualTree[".ColumnNumber"] = new("System.Int32", maximumColumn + 1);
            foreach (var path in new[] { ".LogicalName", ".SchemaName" })
                candidate[path] = actualTree[path] = new("System.String", field);
            candidate[".MaxLength"] = actualTree[".MaxLength"] = new("System.Int32", maximumLength);
            actualTree[".DatabaseLength"] = new("System.Int32", maximumLength * 2);
            actualTree[".EntityLogicalName"] = new("System.String", entity);
            const string translation = ".DisplayName.LocalizedLabels[lcid:1028].Label";
            candidate[translation] = actualTree[translation] = new("System.String", label);
            actualTree[".DisplayName.UserLocalizedLabel.Label"] = new("System.String", label);
            var addition = baseline with { Entity = entity, Values = candidate };
            var prior = new Dictionary<string, Scalar>(StringComparer.Ordinal)
            {
                [entity] = new("Contract", "Microsoft.Xrm.Sdk.Metadata.EntityMetadata"),
                [entity + ".Attributes"] = new("Collection", 1),
                [entity + ".Attributes[id:10000000-0000-0000-0000-000000000001].ColumnNumber"] = new("System.Int32", maximumColumn)
            };
            var actual = new Dictionary<string, Scalar>(prior, StringComparer.Ordinal) { [entity + ".Attributes"] = new("Collection", 2) };
            foreach (var pair in actualTree) actual.Add(Root(addition) + pair.Key, pair.Value);
            var original = new UiMetadataPublicationGuard.Snapshot(prior);

            Equal(CompleteWithBaseline(original, addition, actual), actual);
            foreach (var wrongColumn in new[] { maximumColumn, maximumColumn + 2, 10000 })
            {
                actual[Root(addition) + ".ColumnNumber"] = new("System.Int32", wrongColumn);
                _ = Assert.Throws<InvalidDataException>(() => CompleteWithBaseline(original, addition, actual));
            }
            actual[Root(addition) + ".ColumnNumber"] = actualTree[".ColumnNumber"];

            actual[Root(addition) + ".UnexpectedSetting"] = new("System.String", "unplanned");
            _ = Assert.Throws<InvalidDataException>(() => Equal(CompleteWithBaseline(original, addition, actual), actual));
        }
    }

    /// <summary>使用部署時的原始基線及同一新增原子樹比較流程，確認欄序號由寫前表推導。</summary>
    private static IReadOnlyDictionary<string, Scalar> CompleteWithBaseline(UiMetadataPublicationGuard.Snapshot baseline,
        Addition addition, Dictionary<string, Scalar> actual) =>
        (IReadOnlyDictionary<string, Scalar>)Invoke(typeof(UiMetadataPublicationGuard).GetMethod("WithAdditions",
            BindingFlags.Static | BindingFlags.NonPublic)!, [baseline, new[] { addition }, actual, true, CancellationToken.None])!;

    /// <summary>真 fixture 的 Active 空 job 占位須完成 21 個差異；正式鍵身份仍必須非空。</summary>
    [Fact]
    public void NewKey_RealFixtureActiveEmptyJob_CompletesExact21Differences()
    {
        var (addition, actual) = Fixture("new_ak_tenant");
        Assert.Equal(new Scalar("System.Guid", Guid.Empty), actual[Root(addition) + ".AsyncJob.Id"]);
        Assert.Equal(new Scalar("System.Guid", new Guid("bb4e8278-3eeb-f111-8ccf-00155d007916")), addition.Values[".MetadataId"]);
        var completed = Complete(addition, actual);
        Assert.Equal(21, DifferenceCount(addition.Values, completed));
        EqualWithParentKeyStatus(addition, completed, actual);
    }

    /// <summary>非空合成 job 仍可接受，但此案不代替真 fixture 的空占位正向或實機收據。</summary>
    [Fact]
    public void NewKey_ExplicitSyntheticNonemptyJob_RemainsSupported()
    {
        var (addition, actual) = ValidKey();
        var completed = Complete(addition, actual);
        Assert.Equal(21, DifferenceCount(addition.Values, completed));
        Assert.Equal(addition.Values[".EntityKeyIndexStatus"], completed[".EntityKeyIndexStatus"]);
        EqualWithParentKeyStatus(addition, completed, actual);
    }

    /// <summary>固定功能值、型別、候選內容與輔助身份任一漂移，都必須在補值或完整 Equal 階段拒絕。</summary>
    /// <param name="fault">每案只破壞一項受保護契約；其餘投影保持真實 fixture。</param>
    [Theory]
    [InlineData("managed-value")]
    [InlineData("managed-changeable")]
    [InlineData("managed-name")]
    [InlineData("boolean-type")]
    [InlineData("entity-name")]
    [InlineData("introduced-version")]
    [InlineData("formula")]
    [InlineData("maxlength")]
    [InlineData("database-length")]
    [InlineData("format")]
    [InlineData("format-name")]
    [InlineData("source-type")]
    [InlineData("required")]
    [InlineData("secured")]
    [InlineData("nonnull-candidate")]
    [InlineData("display-text")]
    [InlineData("display-lcid")]
    [InlineData("user-text")]
    [InlineData("user-lcid")]
    [InlineData("user-id")]
    [InlineData("label-empty-id")]
    [InlineData("label-id-type")]
    [InlineData("option-text")]
    [InlineData("option-value")]
    [InlineData("optionset-empty-id")]
    [InlineData("optionset-name")]
    [InlineData("optionset-display")]
    [InlineData("lookup-target")]
    [InlineData("unknown-property")]
    [InlineData("unknown-label-property")]
    [InlineData("unknown-option")]
    [InlineData("missing-property")]
    [InlineData("column-small")]
    [InlineData("column-type")]
    [InlineData("created-invalid")]
    [InlineData("created-type")]
    [InlineData("created-kind")]
    [InlineData("modified-before")]
    [InlineData("modified-too-late")]
    [InlineData("modified-kind")]
    [InlineData("root-empty-id")]
    [InlineData("bound-id-mismatch")]
    public void ChangedFeatureOrReceipt_FailsClosed(string fault)
    {
        var name = fault is "maxlength" or "database-length" or "format" or "format-name" ? "new_tenantcode" :
            fault == "lookup-target" ? "new_channelslot" : "new_istenant";
        var (addition, actual) = Fixture(name);
        var root = Root(addition);
        const string label = ".DisplayName.LocalizedLabels[lcid:1028]";
        switch (fault)
        {
            case "managed-value": Set(".IsCustomizable.Value", "System.Boolean", false); break;
            case "managed-changeable": Set(".IsCustomizable.CanBeChanged", "System.Boolean", false); break;
            case "managed-name": Set(".IsCustomizable.ManagedPropertyLogicalName", "System.String", "other"); break;
            case "boolean-type": Set(".IsValidForRead", "System.String", "true"); break;
            case "entity-name": Set(".EntityLogicalName", "System.String", "contact"); break;
            case "introduced-version": Set(".IntroducedVersion", "System.String", "9.9.9.9"); break;
            case "formula": Set(".FormulaDefinition", "System.String", "unplanned"); break;
            case "maxlength": Set(".MaxLength", "System.Int32", 63); break;
            case "database-length": Set(".DatabaseLength", "System.Int32", 130); break;
            case "format": Set(".Format", "Microsoft.Xrm.Sdk.Metadata.StringFormat", 2L); break;
            case "format-name": Set(".FormatName.Value", "System.String", "Email"); break;
            case "source-type": Set(".SourceType", "System.Int32", 1); break;
            case "required": Set(".RequiredLevel.Value", "Microsoft.Xrm.Sdk.Metadata.AttributeRequiredLevel", 1L); break;
            case "secured": Set(".IsSecured", "System.Boolean", true); break;
            case "nonnull-candidate":
                addition = addition with { Values = Copy(addition.Values, ".FormulaDefinition", new("System.String", "prewrite")) }; break;
            case "display-text": Set(label + ".Label", "System.String", "unplanned"); break;
            case "display-lcid": Set(label + ".LanguageCode", "System.Int32", 1033); break;
            case "user-text": Set(".DisplayName.UserLocalizedLabel.Label", "System.String", "unplanned"); break;
            case "user-lcid": Set(".DisplayName.UserLocalizedLabel.LanguageCode", "System.Int32", 1033); break;
            case "user-id": Set(".DisplayName.UserLocalizedLabel.MetadataId", "System.Guid", Guid.NewGuid()); break;
            case "label-empty-id": Set(label + ".MetadataId", "System.Guid", Guid.Empty); break;
            case "label-id-type": Set(label + ".MetadataId", "System.String", Guid.NewGuid().ToString("D")); break;
            case "option-text": Set(".OptionSet.Options[option:100000001].Label.LocalizedLabels[lcid:1028].Label", "System.String", "unplanned"); break;
            case "option-value": Set(".OptionSet.Options[option:100000001].Value", "System.Int32", 100000002); break;
            case "optionset-empty-id": Set(".OptionSet.MetadataId", "System.Guid", Guid.Empty); break;
            case "optionset-name": Set(".OptionSet.Name", "System.String", "new_other"); break;
            case "optionset-display": Set(".OptionSet.DisplayName.LocalizedLabels[lcid:1028].Label", "System.String", "unplanned"); break;
            case "lookup-target": Set(".Targets[text:new_channelslot]", "System.String", "account"); break;
            case "unknown-property": Set(".Unknown", "System.Boolean", true); break;
            case "unknown-label-property": Set(label + ".Unknown", "System.Boolean", true); break;
            case "unknown-option": Set(".OptionSet.Options[option:100000002]", "Contract", "Microsoft.Xrm.Sdk.Metadata.OptionMetadata"); break;
            case "missing-property": _ = actual.Remove(root + ".CanBeSecuredForRead"); break;
            case "column-small": Set(".ColumnNumber", "System.Int32", 9999); break;
            case "column-type": Set(".ColumnNumber", "System.Int64", 10019L); break;
            case "created-invalid": Set(".CreatedOn", "DateTime", long.MaxValue); break;
            case "created-type": Set(".CreatedOn", "System.Int64", 639314756495030000L); break;
            case "created-kind": Set(".CreatedOn.Kind", "DateTimeKind", 2); break;
            case "modified-before": Set(".ModifiedOn", "DateTime", (long)actual[root + ".CreatedOn"].Value! - 1); break;
            case "modified-too-late": Set(".ModifiedOn", "DateTime", (long)actual[root + ".CreatedOn"].Value! + TimeSpan.TicksPerMinute + 1); break;
            case "modified-kind": Set(".ModifiedOn.Kind", "DateTimeKind", 1); break;
            case "root-empty-id": Set(".MetadataId", "System.Guid", Guid.Empty); break;
            case "bound-id-mismatch":
                addition = addition with { Values = Copy(addition.Values, ".MetadataId", new("System.Guid", Guid.NewGuid())) }; break;
            default: throw new InvalidOperationException("Unknown focused fault.");
        }
        _ = Assert.Throws<InvalidDataException>(() => Equal(Complete(addition, actual), Tree(addition, actual)));

        // 每案僅改指定字典的一個純值，沒有可變 SDK 實例或外部副作用。
        void Set(string path, string type, object value) => actual[root + path] = new(type, value);
    }

    /// <summary>新鍵 job 只屬本次 root；空占位僅限 Active，不能取代非空正式鍵身份或放寬參照形狀。</summary>
    /// <param name="fault">合法合成收據的單一故障，或空占位搭配未完成／失敗索引狀態。</param>
    [Theory]
    [InlineData("empty-job-pending")]
    [InlineData("empty-job-inprogress")]
    [InlineData("empty-job-failed")]
    [InlineData("empty-job-status-type")]
    [InlineData("formal-key-empty-id")]
    [InlineData("job-type")]
    [InlineData("job-id-type")]
    [InlineData("job-entity")]
    [InlineData("job-name")]
    [InlineData("job-rowversion")]
    [InlineData("job-keys")]
    [InlineData("job-extra")]
    [InlineData("key-attributes")]
    [InlineData("key-customizable")]
    public void NewKey_InvalidJobOrFeature_FailsClosed(string fault)
    {
        var (addition, actual) = ValidKey();
        var root = Root(addition);
        if (fault.StartsWith("empty-job-", StringComparison.Ordinal))
            actual[root + ".AsyncJob.Id"] = new("System.Guid", Guid.Empty);
        var (path, value) = fault switch
        {
            "empty-job-pending" => (".EntityKeyIndexStatus", new Scalar("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 0L)),
            "empty-job-inprogress" => (".EntityKeyIndexStatus", new Scalar("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 1L)),
            "empty-job-failed" => (".EntityKeyIndexStatus", new Scalar("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 3L)),
            "empty-job-status-type" => (".EntityKeyIndexStatus", new Scalar("System.Int64", 2L)),
            "formal-key-empty-id" => (".MetadataId", new Scalar("System.Guid", Guid.Empty)),
            "job-type" => (".AsyncJob", new Scalar("Contract", "Microsoft.Xrm.Sdk.Entity")),
            "job-id-type" => (".AsyncJob.Id", new Scalar("System.String", "not-a-guid")),
            "job-entity" => (".AsyncJob.LogicalName", new Scalar("System.String", "account")),
            "job-name" => (".AsyncJob.Name", new Scalar("System.String", "unplanned")),
            "job-rowversion" => (".AsyncJob.RowVersion", new Scalar("System.String", "1")),
            "job-keys" => (".AsyncJob.KeyAttributes", new Scalar("Collection", 1)),
            "job-extra" => (".AsyncJob.Unknown", new Scalar("System.Boolean", true)),
            "key-attributes" => (".KeyAttributes[text:new_tenantcode]", new Scalar("System.String", "name")),
            "key-customizable" => (".IsCustomizable.Value", new Scalar("System.Boolean", true)),
            _ => throw new InvalidOperationException("Unknown focused fault.")
        };
        actual[root + path] = value;
        _ = Assert.Throws<InvalidDataException>(() => EqualWithParentKeyStatus(addition, Complete(addition, actual), actual));
    }

    /// <summary>非精確名單或已帶正式實體名的舊候選必須原樣返回，不能擴大正規化範圍。</summary>
    /// <param name="scope">以受控 record 複本變更名稱、實體、集合或舊候選標記。</param>
    [Theory]
    [InlineData("unknown-name")]
    [InlineData("wrong-entity")]
    [InlineData("wrong-collection")]
    [InlineData("old-candidate")]
    [InlineData("wrong-key-name")]
    public void OutOfScopeCandidate_ReturnsOriginalValues(string scope)
    {
        var (addition, actual) = scope == "wrong-key-name" ? ValidKey() : Fixture("new_istenant");
        addition = scope switch
        {
            "unknown-name" => addition with { Values = Copy(addition.Values, ".LogicalName", new("System.String", "new_unknown")) },
            "wrong-entity" => addition with { Entity = "contact" },
            "wrong-collection" => addition with { Collection = "ManyToOneRelationships" },
            "old-candidate" => addition with { Values = Copy(addition.Values, ".EntityLogicalName", new("System.String", "account")) },
            "wrong-key-name" => addition with { Values = Copy(addition.Values, ".LogicalName", new("System.String", "new_ak_tenantcode")) },
            _ => throw new InvalidOperationException("Unknown focused scope.")
        };
        Assert.Same(addition.Values, Complete(addition, actual));
    }

    /// <summary>錯 root 不能借另一個 job／元件的資料補值，即使字典含有完整合法收據。</summary>
    [Fact]
    public void WrongRoot_RejectsOtherwiseValidReceipt()
    {
        var (addition, actual) = ValidKey();
        _ = Assert.Throws<InvalidDataException>(() => Complete(addition, actual, "account.Keys[id:10000000-0000-0000-0000-000000000001]"));
    }

    /// <summary>呼叫前取消不得回傳候選或修改來源，token source 由測試同步釋放。</summary>
    [Fact]
    public void Cancellation_StopsBeforePublishingValues()
    {
        var (addition, actual) = Fixture("new_istenant");
        var before = actual.Count;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        _ = Assert.Throws<OperationCanceledException>(() => Complete(addition, actual, ct: cancellation.Token));
        Assert.Equal(before, actual.Count);
    }

    /// <summary>來源清空及呼叫端嘗試變更結果，都不能改已完成快照；未知候選節點也須完整保留。</summary>
    [Fact]
    public void CompletedValues_AreDetachedReadonlyAndPreserveEntireCandidate()
    {
        var (addition, actual) = Fixture("new_istenant");
        var candidate = Copy(addition.Values, ".CandidateSentinel", new("System.String", "prewrite-only"));
        addition = addition with { Values = candidate };
        var completed = Complete(addition, actual);
        var snapshot = completed.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        Assert.Equal(new Scalar("System.String", "prewrite-only"), completed[".CandidateSentinel"]);
        Assert.Equal(new Scalar("null", null), candidate[".ColumnNumber"]);
        actual.Clear();
        candidate.Clear();
        Equal(completed, snapshot);
        var mutableView = Assert.IsAssignableFrom<IDictionary<string, Scalar>>(completed);
        _ = Assert.Throws<NotSupportedException>(() => mutableView[".ColumnNumber"] = new("System.Int32", 1));
    }

    /// <summary>禁止列舉完整 actual 的替身仍可完成，證明未知來源子樹不會被複製成預期。</summary>
    [Fact]
    public void ActualMetadata_IsAccessedOnlyThroughExactPaths()
    {
        var (addition, actual) = Fixture("new_istenant");
        Equal(Complete(addition, new ExactReadsOnly(actual)), Tree(addition, actual));
    }

    /// <summary>殘缺或過量候選只可受控拒絕，不得以索引例外、可變物件或無界輸出逸出純值契約。</summary>
    /// <param name="fault">手工破壞寫前純值的單一契約；正式外層投影不會產生這些候選。</param>
    [Theory]
    [InlineData("missing-managed")]
    [InlineData("missing-label")]
    [InlineData("missing-translation")]
    [InlineData("missing-option")]
    [InlineData("missing-type")]
    [InlineData("label-count")]
    [InlineData("option-count")]
    [InlineData("mutable-value")]
    [InlineData("candidate-budget")]
    [InlineData("completion-budget")]
    public void MalformedCandidate_IsRejectedThroughControlledFailure(string fault)
    {
        var (addition, actual) = Fixture("new_istenant");
        var candidate = new Dictionary<string, Scalar>(addition.Values, StringComparer.Ordinal);
        switch (fault)
        {
            case "missing-managed": _ = candidate.Remove(".IsManaged"); break;
            case "missing-label": _ = candidate.Remove(".DisplayName"); break;
            case "missing-translation": _ = candidate.Remove(".DisplayName.LocalizedLabels[lcid:1028]"); break;
            case "missing-option": _ = candidate.Remove(".OptionSet.Options[option:100000001]"); break;
            case "missing-type": _ = candidate.Remove(".AttributeType"); break;
            case "label-count": candidate[".DisplayName.LocalizedLabels"] = new("Collection", 2); break;
            case "option-count": candidate[".OptionSet.Options"] = new("Collection", 3); break;
            case "mutable-value": candidate[".InvalidMutableValue"] = new("Contract", new List<string>()); break;
            case "candidate-budget":
            case "completion-budget":
                var limit = fault == "candidate-budget" ? 257 : 256;
                while (candidate.Count < limit)
                    candidate[".Sentinel" + candidate.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new("null", null);
                break;
            default: throw new InvalidOperationException("Unknown candidate fault.");
        }
        addition = addition with { Values = candidate };
        _ = Assert.Throws<InvalidDataException>(() => Complete(addition, actual));
    }

    /// <summary>讀取到中途輔助序號後才取消，必須停止且不發布部分結果，不修改候選或來源。</summary>
    [Fact]
    public void CancellationDuringCompletion_DiscardsPartialOutput()
    {
        var (addition, actual) = Fixture("new_istenant");
        var actualCount = actual.Count;
        var candidateCount = addition.Values.Count;
        using var cancellation = new CancellationTokenSource();
        var guarded = new ExactReadsOnly(actual, path =>
        {
            if (path.EndsWith(".ColumnNumber", StringComparison.Ordinal)) cancellation.Cancel();
        });
        _ = Assert.Throws<OperationCanceledException>(() => Complete(addition, guarded, ct: cancellation.Token));
        Assert.Equal(actualCount, actual.Count);
        Assert.Equal(candidateCount, addition.Values.Count);
        Assert.Equal(new Scalar("null", null), addition.Values[".ColumnNumber"]);
    }

    /// <summary>fixture 逐案還原成純值，空相對根暫加前綴以沿用嚴格還原器；文件於返回前釋放。</summary>
    private static (Addition Addition, Dictionary<string, Scalar> Actual) Fixture(string name)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(DeploymentCli.FindRepositoryRoot(),
            "SpeechMessage.Dynamics.Deployment.Tests", "Fixtures", "fs-new-components-normalization.json")));
        var item = document.RootElement.GetProperty("additions").EnumerateArray()
            .Single(value => value.GetProperty("values").GetProperty(".LogicalName").GetProperty("value").GetString() == name);
        var prefixed = item.GetProperty("values").EnumerateObject()
            .ToDictionary(value => "candidate" + value.Name, value => value.Value, StringComparer.Ordinal);
        using var candidateDocument = JsonSerializer.SerializeToDocument(prefixed);
        var values = BaselineNodeReplayProbe.RestoreScalars(candidateDocument.RootElement)
            .ToDictionary(pair => pair.Key[9..], pair => pair.Value, StringComparer.Ordinal);
        var addition = new Addition(item.GetProperty("entity").GetString()!, item.GetProperty("collection").GetString()!,
            item.GetProperty("identity").GetString()!, values, item.GetProperty("maximum").GetInt32(), item.GetProperty("isKey").GetBoolean());
        return (addition, new(BaselineNodeReplayProbe.RestoreScalars(document.RootElement.GetProperty("actual")), StringComparer.Ordinal));
    }

    /// <summary>明確合成合法 job 身份；不把替換後的來源稱為真實 fixture 或實機收據。</summary>
    private static (Addition Addition, Dictionary<string, Scalar> Actual) ValidKey()
    {
        var (addition, actual) = Fixture("new_ak_tenant");
        actual[Root(addition) + ".AsyncJob.Id"] = new("System.Guid", new Guid("20000000-0000-0000-0000-000000000001"));
        return (addition, actual);
    }

    /// <summary>只在測試端擷取指定元件完整原子樹，包含未知節點以交給正式 Equal 拒絕。</summary>
    private static Dictionary<string, Scalar> Tree(Addition addition, IReadOnlyDictionary<string, Scalar> actual)
    {
        var root = Root(addition);
        return actual.Where(pair => pair.Key == root || pair.Key.StartsWith(root + ".", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key[root.Length..], pair => pair.Value, StringComparer.Ordinal);
    }

    /// <summary>正式元件路徑只由寫前增量與 SDK 回應身份組成，不採用顯示文字。</summary>
    private static string Root(Addition addition) => addition.Entity + "." + addition.Collection + "[" + addition.Identity + "]";

    /// <summary>單一故障的獨立候選複本，不改 fixture、父代理資料或已回傳純值。</summary>
    private static Dictionary<string, Scalar> Copy(IReadOnlyDictionary<string, Scalar> values, string path, Scalar value) =>
        new(values, StringComparer.Ordinal) { [path] = value };

    /// <summary>相對原子樹允許空根；獨立計算新增、遺失與異動，避免誤用只接受完整非空路徑的診斷器。</summary>
    private static int DifferenceCount(IReadOnlyDictionary<string, Scalar> before, IReadOnlyDictionary<string, Scalar> after)
    {
        var paths = new HashSet<string>(before.Keys, StringComparer.Ordinal);
        paths.UnionWith(after.Keys);
        return paths.Count(path => !before.TryGetValue(path, out var original) ||
            !after.TryGetValue(path, out var completed) || original != completed);
    }

    /// <summary>先斷言固定反射介面存在以形成可執行 RED；不以編譯失敗當成測試失敗。</summary>
    private static IReadOnlyDictionary<string, Scalar> Complete(Addition addition, IReadOnlyDictionary<string, Scalar> actual,
        string? root = null, CancellationToken ct = default)
    {
        var type = typeof(UiMetadataPublicationGuard).Assembly.GetType("SpeechMessage.Dynamics.Deployment.NewPlannedComponentServerDefaults");
        Assert.NotNull(type);
        var method = type.GetMethod("Complete", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (IReadOnlyDictionary<string, Scalar>)Invoke(method, [addition, actual, root ?? Root(addition), ct])!;
    }

    /// <summary>鍵的現有合法索引狀態由父層負責；本測試只移交已知 Active=2，不擴張補值器權限。</summary>
    private static void EqualWithParentKeyStatus(Addition addition, IReadOnlyDictionary<string, Scalar> completed,
        Dictionary<string, Scalar> actual)
    {
        Assert.Equal(new Scalar("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 2L), actual[Root(addition) + ".EntityKeyIndexStatus"]);
        Equal(Copy(completed, ".EntityKeyIndexStatus", new("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 2L)), Tree(addition, actual));
    }

    /// <summary>使用真正完整比較器，不能只以白名單項目相等掩蓋未知或遺失節點。</summary>
    private static void Equal(IReadOnlyDictionary<string, Scalar> expected, Dictionary<string, Scalar> actual) =>
        _ = Invoke(typeof(UiMetadataPublicationGuard).GetMethod("Equal", BindingFlags.Static | BindingFlags.NonPublic)!,
            [expected, actual, CancellationToken.None]);

    /// <summary>反射只移除包裝例外，保留取消、資料拒絕及原始堆疊，不吞掉真正產品故障。</summary>
    private static object? Invoke(MethodInfo method, object[] arguments)
    {
        try { return method.Invoke(null, arguments); }
        catch (TargetInvocationException failure) when (failure.InnerException is not null)
        { ExceptionDispatchInfo.Capture(failure.InnerException).Throw(); throw; }
    }

    /// <summary>唯讀借用測試字典且禁止列舉，用於證明產品不會掃描或複製整包 actual；不擁有資源。</summary>
    private sealed class ExactReadsOnly(IReadOnlyDictionary<string, Scalar> source, Action<string>? onRead = null) : IReadOnlyDictionary<string, Scalar>
    {
        /// <summary>數量屬純值；不藉此展開任何 metadata。</summary>
        public int Count => source.Count;
        /// <summary>禁止列出路徑，產品必須使用固定白名單直接讀取。</summary>
        public IEnumerable<string> Keys => throw new InvalidOperationException("Actual enumeration prohibited.");
        /// <summary>禁止列出全部值，防止把來源轉存為預期。</summary>
        public IEnumerable<Scalar> Values => throw new InvalidOperationException("Actual enumeration prohibited.");
        /// <summary>只借用一個明列路徑的不可變 Scalar，不移交字典所有權。</summary>
        public Scalar this[string key] => source[key];
        /// <summary>精確存在性查詢，不認可前綴、模式或未知子樹。</summary>
        public bool ContainsKey(string key) => source.ContainsKey(key);
        /// <summary>唯一允許的條件讀取；返回純值，不保存呼叫端狀態。</summary>
        public bool TryGetValue(string key, out Scalar value)
        {
            onRead?.Invoke(key);
            return source.TryGetValue(key, out value!);
        }
        /// <summary>禁止泛型列舉，偵測產品的不當來源複製。</summary>
        public IEnumerator<KeyValuePair<string, Scalar>> GetEnumerator() => throw new InvalidOperationException("Actual enumeration prohibited.");
        /// <summary>非泛型列舉亦拒絕，不能藉介面轉型繞過測試邊界。</summary>
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
