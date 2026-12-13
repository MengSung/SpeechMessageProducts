/*
檔案整體說明
目的與定位：隔離驗證 FS 八個計畫新欄與 account.new_ak_tenant 的純值補值器，
使用唯讀重播 fixture 的寫前候選與服務端投影，不呼叫 SDK、SQL、LINE 或發布流程。
主要功能與流程：以反射呼叫固定 Complete 介面，方法不存在時由明確斷言形成真 RED；
八欄與鍵直接比較真實原子樹，G2 六欄以 FS 字串形狀、核定欄規格及實機序號合成重播，
phase 10 日期、整數、鍵、局部選項及雙端查閱以 goodshepherd20 G1 完整純值配合核定候選重播，
並注入選項文字、衍生欄與關聯功能值異動。鍵的 Active(2)／空 job ID 僅是固定空參照占位，
並非另一筆工作的正式身份；另測合成非空 job 收據，索引狀態仍由父 guard 既有規則負責。
G3 以本輪清單將參照重綁到核定新表上的 Contact 與 Account 查閱、UserLocal 日期時間、整數及 Active 鍵，
驗證日期行為與格式各自不漂移、雙來源衍生欄正式 ID 一致，以及 DateOnly 只接受有實測參照的固定補值。
一般文字沿用 FS 實測形狀，依 G3 寫前候選重播可選說明與必填事件鍵，故障注入錯誤的儲存長度及欄序。
局部選項則重播同版數值、LCID 和名稱衍生欄，含 CX-034 新表選項根與巢狀 LCID 的區分，單一標籤或衍生欄漂移必須由完整比較拒絕。
多行文字以 CX-026 同輪的 Memo 雙來源核對 TextArea、空 SourceType、稽核及儲存長度。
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
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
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

    /// <summary>
    /// 從完整 G1 SDK 形狀重播 phase 10 既有表的日期、整數及鍵。只替換此批寫前候選已指定的欄位、
    /// 稽核與識別等可變值。先以正式寫前候選工廠重建全部純值，再注入一項功能差異，驗證完整比較拒絕。
    /// </summary>
    [Theory]
    [InlineData("new_consenton", "new_registration_form", "new_paydueon", ".DateTimeBehavior.Value")]
    [InlineData("new_amount", "new_disciple_lessons", "new_feeamount", ".MaxValue")]
    [InlineData("new_ak_tenantapplication", "new_registration_form", "new_ak_registration_dedupe", ".KeyAttributes[text:new_dedupekey]")]
    public void G2ExistingComponent_ReplaysSdkDefaultsAndRejectsFunctionDrift(string sample, string entityName,
        string componentName, string faultPath)
    {
        var entity = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot()).Entities.Single(row => row.LogicalName == entityName);
        var values = G2Reference(sample);
        var id = (Guid)values[".MetadataId"].Value!;
        var delta = new UiMetadataPublicationGuard.SchemaDelta();
        const int language = 1028;
        string label;
        if (entity.Fields.SingleOrDefault(field => field.LogicalName == componentName) is { } field)
        {
            var request = BaselineNodeReplayProbe.Candidate(field, audit: false, language);
            delta.Add(delta.CaptureAttribute(entityName, request, CancellationToken.None), id);
            label = field.DisplayName;
            values[".IsAuditEnabled.Value"] = new("System.Boolean", false);
            values[".RequiredLevel.Value"] = new("Microsoft.Xrm.Sdk.Metadata.AttributeRequiredLevel", field.Required ? 2L : 0L);
            if (request is IntegerAttributeMetadata number)
            {
                values[".MinValue"] = new("System.Int32", number.MinValue);
                values[".MaxValue"] = new("System.Int32", number.MaxValue);
            }
        }
        else
        {
            var key = entity.Keys.Single(key => key.LogicalName == componentName);
            label = componentName;
            delta.AddKey(delta.CaptureKey(entityName, new EntityKeyMetadata { SchemaName = componentName,
                DisplayName = new Label(label, language), KeyAttributes = key.Attributes.ToArray() }, CancellationToken.None), id);
            Assert.True(values.Remove(".KeyAttributes[text:new_applicationid]"));
            values.Add(".KeyAttributes[text:new_dedupekey]", new("System.String", "new_dedupekey"));
        }
        values[".LogicalName"] = values[".SchemaName"] = new("System.String", componentName);
        values[".EntityLogicalName"] = new("System.String", entityName);
        values[".DisplayName.LocalizedLabels[lcid:1028].Label"] = values[".DisplayName.UserLocalizedLabel.Label"] = new("System.String", label);
        var addition = Assert.Single(delta.Additions) with
        {
            IsG2ExistingComponent = true,
            PriorColumnMaximum = values.TryGetValue(".ColumnNumber", out var ordinal) ? (int)ordinal.Value! - 1 : 0
        };
        var root = Root(addition);
        var actual = values.ToDictionary(pair => root + pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var completed = Complete(addition, actual);
        if (addition.IsKey) EqualWithParentKeyStatus(addition, completed, actual);
        else Equal(completed, values);

        actual[root + faultPath] = new("System.String", "unplanned");
        _ = Assert.Throws<InvalidDataException>(() =>
        {
            var expected = Complete(addition, actual);
            if (addition.IsKey) EqualWithParentKeyStatus(addition, expected, actual);
            else Equal(expected, Tree(addition, actual));
        });
    }

    /// <summary>
    /// 以實測的局部選項重播 G2、試用及 G3 已觀察數量的清單，保護值、完整標籤與名稱衍生欄。
    /// 修改讀回標籤或移除衍生欄時，完整候選必須遭拒。來源字典在各案例間完全隔離。
    /// </summary>
    [Theory]
    [InlineData("new_disciple_lessons", "new_coursestatus", false)]
    [InlineData("new_fee", "new_paymentoutcome", false)]
    [InlineData("new_paymentintent", "new_trialsubmissionstage", false)]
    [InlineData("new_calendarevent", "new_ismandatory", true)]
    [InlineData("new_calendarevent", "new_audience", true)]
    [InlineData("new_f12reservation", "new_status", false)]
    [InlineData("new_f12roundgrant", "new_purpose", false)]
    public void ScopedChoiceAndDerivedName_CompareCompleteMetadata(string entity, string field, bool g3)
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        var trialStage = entity == G1SecondBatch.PaymentIntent;
        var changeOrder = entity.StartsWith("new_f12", StringComparison.Ordinal) ? F12ReservationSchema.ChangeOrder() : null;
        var definition = g3 ? SchemaFiles.LoadG3ProductPhase(repository) : changeOrder;
        var spec = definition?.Entities.Single(item => item.LogicalName == entity).Fields.Single(item => item.LogicalName == field)
            ?? (trialStage
                ? G1SecondBatch.ExtendTrialStage(SchemaFiles.LoadG1SecondBatch(repository)).Entities
                    .Single(item => item.LogicalName == entity).Fields.Single(item => item.LogicalName == field)
                : G2Field(entity, field));
        var audit = trialStage || g3 || changeOrder is not null;
        var wire = G2Reference("new_intentstatus");
        var id = ReplaceG2FieldIdentity(wire, entity, spec);
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", audit);
        wire[".OptionSet.Name"] = new("System.String", entity + "_" + field);
        wire[".OptionSet.Options"] = new("Collection", spec.Options.Count);
        for (var index = spec.Options.Count; index < 5; index++)
        {
            var prefix = $".OptionSet.Options[option:{100000000 + index}]";
            foreach (var path in wire.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                _ = wire.Remove(path);
        }
        foreach (var option in spec.Options)
        {
            var prefix = $".OptionSet.Options[option:{option.Value}].Label";
            wire[prefix + ".LocalizedLabels[lcid:1028].Label"] = wire[prefix + ".UserLocalizedLabel.Label"] = new("System.String", option.Label);
        }
        wire[".OptionSet.DisplayName.LocalizedLabels[lcid:1028].Label"] = wire[".OptionSet.DisplayName.UserLocalizedLabel.Label"] = new("System.String", spec.DisplayName);
        var child = G2Reference("new_intentstatusname");
        var column = (int)wire[".ColumnNumber"].Value!;
        var delta = changeOrder is null
            ? new UiMetadataPublicationGuard.SchemaDelta(g2ProductPhase: !trialStage && !g3, g1TrialStage: trialStage,
                g3Definition: definition)
            : new UiMetadataPublicationGuard.SchemaDelta(changeOrderDefinitions: [changeOrder], changeOrderBefore: new SchemaSnapshot
            {
                Organization = changeOrder.Organization!, OrganizationId = changeOrder.OrganizationId!.Value,
                LanguageCode = 1028, Entities = []
            });
        delta.Add(delta.CaptureAttribute(entity, BaselineNodeReplayProbe.Candidate(spec, audit, 1028), CancellationToken.None), id);
        if (g3) Assert.True(Assert.Single(delta.Additions).IsG3WireReference);
        var baseline = G2Baseline(entity, column - 1);
        var actual = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal) { [entity + ".Attributes"] = new("Collection", 3) };
        var root = AddReferenceTree(actual, entity, "Attributes", wire);
        var childRoot = AddG2Child(actual, child, entity, field, "Name");
        Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual);
        var faulty = Copy(actual, root + ".OptionSet.Options[option:100000001].Label.UserLocalizedLabel.Label", new("System.String", "unplanned"));
        _ = Assert.Throws<InvalidDataException>(() => Equal(BaselineNodeReplayProbe.Expected(baseline, delta, faulty, true, CancellationToken.None), faulty));
        _ = actual.Remove(childRoot + ".LogicalName");
        _ = Assert.Throws<InvalidDataException>(() => BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None));
    }

    /// <summary>
    /// Contact 查閱重播同時核對兩端關聯、正式欄、名稱及讀音。注入讀音長度或反向關聯的刪除設定差異，
    /// 確認完整比較在缺陷下注銷發布。每個字典只屬目前同步案例，沒有連線或可變快取。
    /// </summary>
    [Fact]
    public void G2ContactLookup_BothEndpointsAndDerivedColumnsCompareExactly()
    {
        const string entity = "new_dedication";
        const string field = "new_reconciledbycontactid";
        const string relationSample = "new_new_pastoralnode_new_leadercontactid";
        var spec = G2Field(entity, field);
        var wire = G2Reference("new_leadercontactid");
        var id = ReplaceG2FieldIdentity(wire, entity, spec);
        var relation = G2Reference(relationSample, "new_pastoralnode");
        var inverse = G2Reference(relationSample, "contact");
        var relationId = (Guid)relation[".MetadataId"].Value!;
        var relationshipName = "new_" + entity + "_" + field;
        foreach (var tree in new[] { relation, inverse })
        {
            tree[".SchemaName"] = tree[".ReferencedEntityNavigationPropertyName"] = new("System.String", relationshipName);
            tree[".ReferencingAttribute"] = tree[".ReferencingEntityNavigationPropertyName"] = new("System.String", field);
            tree[".ReferencingEntity"] = new("System.String", entity);
        }
        var metadata = new OneToManyRelationshipMetadata
        {
            SchemaName = relationshipName, ReferencedEntity = "contact", ReferencedAttribute = "contactid", ReferencingEntity = entity,
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = CascadeType.Restrict, Assign = CascadeType.NoCascade, Merge = CascadeType.Cascade,
                Reparent = CascadeType.NoCascade, Share = CascadeType.NoCascade, Unshare = CascadeType.NoCascade
            }
        };
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g2ProductPhase: true);
        var lookup = (LookupAttributeMetadata)BaselineNodeReplayProbe.Candidate(spec, false, 1028);
        delta.AddLookup(delta.CapturePlannedLookup(entity, lookup, metadata, CancellationToken.None), id, relationId);
        var baseline = G2Baseline(entity, (int)wire[".ColumnNumber"].Value! - 1, includeContact: true);
        var actual = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal)
        {
            [entity + ".Attributes"] = new("Collection", 4), [entity + ".ManyToOneRelationships"] = new("Collection", 1),
            ["contact.OneToManyRelationships"] = new("Collection", 1)
        };
        _ = AddReferenceTree(actual, entity, "Attributes", wire);
        _ = AddG2Child(actual, G2Reference("new_leadercontactidname"), entity, field, "Name");
        var yomiRoot = AddG2Child(actual, G2Reference("new_leadercontactidyominame"), entity, field, "YomiName");
        _ = AddReferenceTree(actual, entity, "ManyToOneRelationships", relation);
        var inverseRoot = AddReferenceTree(actual, "contact", "OneToManyRelationships", inverse);
        Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual);
        var wrongLength = Copy(actual, yomiRoot + ".MaxLength", new("System.Int32", 160));
        _ = Assert.Throws<InvalidDataException>(() => BaselineNodeReplayProbe.Expected(baseline, delta, wrongLength, true, CancellationToken.None));
        var wrongCascade = Copy(actual, inverseRoot + ".CascadeConfiguration.Delete", new("Microsoft.Xrm.Sdk.Metadata.CascadeType", 1L));
        _ = Assert.Throws<InvalidDataException>(() => Equal(BaselineNodeReplayProbe.Expected(baseline, delta, wrongCascade, true, CancellationToken.None), wrongCascade));
    }

    /// <summary>
    /// 將已保全的 Contact 查閱實測原子樹重綁第 11 階段核定欄名、標籤及正式回應 ID。
    /// 保留兩端關聯、連續欄序與兩衍生欄，注入偽造身分、稽核、讀音長度或未知 wire 節點。
    /// </summary>
    /// <param name="fault">本案注入的一種與正式回應不符的差異。</param>
    [Theory]
    [InlineData("none")]
    [InlineData("identity")]
    [InlineData("audit")]
    [InlineData("yomi")]
    [InlineData("unknown")]
    [InlineData("shared-identity")]
    public void G3_Contact_Lookup_Uses_Verified_Wire_And_Rejects_Drift(string fault)
    {
        const string entity = "new_staffprofile";
        const string field = "new_contactid";
        const string sample = "new_new_pastoralnode_new_leadercontactid";
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var spec = definition.Entities.Single(item => item.LogicalName == entity).Fields.Single(item => item.LogicalName == field);
        var wire = G2Reference("new_leadercontactid");
        var id = ReplaceG2FieldIdentity(wire, entity, spec);
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", true);
        var relation = G2Reference(sample, "new_pastoralnode");
        var inverse = G2Reference(sample, "contact");
        var relationshipName = "new_" + entity + "_" + field;
        foreach (var tree in new[] { relation, inverse })
        {
            tree[".SchemaName"] = tree[".ReferencedEntityNavigationPropertyName"] = new("System.String", relationshipName);
            tree[".ReferencingAttribute"] = tree[".ReferencingEntityNavigationPropertyName"] = new("System.String", field);
            tree[".ReferencingEntity"] = new("System.String", entity);
        }
        var relationship = new OneToManyRelationshipMetadata
        {
            SchemaName = relationshipName, ReferencedEntity = "contact", ReferencedAttribute = "contactid", ReferencingEntity = entity,
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = CascadeType.Restrict, Assign = CascadeType.NoCascade, Merge = CascadeType.Cascade,
                Reparent = CascadeType.NoCascade, Share = CascadeType.NoCascade, Unshare = CascadeType.NoCascade
            }
        };
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        var lookup = (LookupAttributeMetadata)BaselineNodeReplayProbe.Candidate(spec, true, 1028);
        delta.AddLookup(delta.CapturePlannedLookup(entity, lookup, relationship, CancellationToken.None),
            id, (Guid)relation[".MetadataId"].Value!);
        var baseline = G2Baseline(entity, (int)wire[".ColumnNumber"].Value! - 1, includeContact: true);
        var actual = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal)
        {
            [entity + ".Attributes"] = new("Collection", 4), [entity + ".ManyToOneRelationships"] = new("Collection", 1),
            ["contact.OneToManyRelationships"] = new("Collection", 1)
        };
        var root = AddReferenceTree(actual, entity, "Attributes", wire);
        _ = AddG2Child(actual, G2Reference("new_leadercontactidname"), entity, field, "Name");
        var yomi = AddG2Child(actual, G2Reference("new_leadercontactidyominame"), entity, field, "YomiName");
        _ = AddReferenceTree(actual, entity, "ManyToOneRelationships", relation);
        _ = AddReferenceTree(actual, "contact", "OneToManyRelationships", inverse);
        switch (fault)
        {
            case "identity": actual[root + ".MetadataId"] = new("System.Guid", Guid.NewGuid()); break;
            case "audit": actual[root + ".IsAuditEnabled.Value"] = new("System.Boolean", false); break;
            case "yomi": actual[yomi + ".MaxLength"] = new("System.Int32", 160); break;
            case "unknown": actual[root + ".UnobservedServerDefault"] = new("System.Boolean", true); break;
        }
        if (fault == "shared-identity")
        {
            var replacementId = Guid.NewGuid();
            var replacementRoot = entity + ".Attributes[id:" + replacementId.ToString("D") + "]";
            var unpublished = actual.ToDictionary(pair => pair.Key == yomi || pair.Key.StartsWith(yomi + ".", StringComparison.Ordinal)
                ? replacementRoot + pair.Key[yomi.Length..] : pair.Key,
                pair => pair.Key == yomi + ".MetadataId" ? new Scalar("System.Guid", replacementId) : pair.Value,
                StringComparer.Ordinal);
            AssertSharedValues(actual, actual, delta);
            Compare();
            Equal(BaselineNodeReplayProbe.Expected(baseline, delta, unpublished, true, CancellationToken.None), unpublished);
            Assert.Throws<InvalidDataException>(() => AssertSharedValues(actual, unpublished, delta));
        }
        else if (fault == "none") Compare();
        else Assert.Throws<InvalidDataException>(Compare);

        void Compare() => Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual);
    }

    /// <summary>
    /// 重播 goodshepherd20 同樣以 CreateOneToMany 建立的 Account 查閱，驗其雙端關聯和兩個
    /// 160 字衍生欄。注入 Contact 的 450 字讀音欄，完整比較須拒絕；沒有真實 SDK 連線。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void G3_Account_Lookup_Uses_Both_Observed_Endpoints_And_Exact_Derived_Widths(bool injectDrift)
    {
        const string entity = "new_blockeddate";
        const string field = "new_tenantid";
        const string target = "account";
        const string sample = "new_new_paymentintent_new_tenantid";
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var spec = definition.Entities.Single(item => item.LogicalName == entity).Fields.Single(item => item.LogicalName == field);
        var wire = G2Reference(field, "new_paymentintent");
        var id = ReplaceG2FieldIdentity(wire, entity, spec);
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", true);
        var relation = G2Reference(sample, "new_paymentintent");
        var inverse = G2Reference(sample, target);
        var relationshipName = "new_" + entity + "_" + field;
        foreach (var tree in new[] { relation, inverse })
        {
            tree[".SchemaName"] = tree[".ReferencedEntityNavigationPropertyName"] = new("System.String", relationshipName);
            tree[".ReferencingEntity"] = new("System.String", entity);
        }
        var relationship = new OneToManyRelationshipMetadata
        {
            SchemaName = relationshipName, ReferencedEntity = target, ReferencedAttribute = "accountid", ReferencingEntity = entity,
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = CascadeType.Restrict, Assign = CascadeType.NoCascade, Merge = CascadeType.Cascade,
                Reparent = CascadeType.NoCascade, Share = CascadeType.NoCascade, Unshare = CascadeType.NoCascade
            }
        };
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        var lookup = (LookupAttributeMetadata)BaselineNodeReplayProbe.Candidate(spec, true, 1028);
        delta.AddLookup(delta.CapturePlannedLookup(entity, lookup, relationship, CancellationToken.None),
            id, (Guid)relation[".MetadataId"].Value!);
        Assert.True(delta.Additions.Single(addition => addition.Collection == "Attributes").IsG3WireReference);
        var original = G2Baseline(entity, (int)wire[".ColumnNumber"].Value! - 1);
        var old = new Dictionary<string, Scalar>(original.Values, StringComparer.Ordinal)
        {
            [entity + ".ManyToOneRelationships"] = new("Collection", 0),
            [target] = original.Values[entity], [target + ".OneToManyRelationships"] = new("Collection", 0)
        };
        var before = new UiMetadataPublicationGuard.Snapshot(old);
        var actual = new Dictionary<string, Scalar>(old, StringComparer.Ordinal)
        {
            [entity + ".Attributes"] = new("Collection", 4), [entity + ".ManyToOneRelationships"] = new("Collection", 1),
            [target + ".OneToManyRelationships"] = new("Collection", 1)
        };
        _ = AddReferenceTree(actual, entity, "Attributes", wire);
        _ = AddG2Child(actual, G2Reference("new_tenantidname", "new_paymentintent"), entity, field, "Name");
        var yomi = AddG2Child(actual, G2Reference("new_tenantidyominame", "new_paymentintent"), entity, field, "YomiName");
        _ = AddReferenceTree(actual, entity, "ManyToOneRelationships", relation);
        _ = AddReferenceTree(actual, target, "OneToManyRelationships", inverse);
        if (injectDrift)
        {
            actual[yomi + ".MaxLength"] = new("System.Int32", 450);
            Assert.Throws<InvalidDataException>(Compare);
        }
        else Compare();

        void Compare() => Equal(BaselineNodeReplayProbe.Expected(before, delta, actual, true, CancellationToken.None), actual);
    }

    /// <summary>
    /// 用真參照核對 G3 UserLocal 日期時間和整數原子樹。寫前明列欄序、稽核、必要性與定義，
    /// 注入一筆差異後，日期行為、日期格式與整數上限都必須獨立受完整比較保護。
    /// </summary>
    [Theory]
    [InlineData("new_consenton", "new_calendarevent", "new_starton", ".DateTimeBehavior.Value")]
    [InlineData("new_consenton", "new_calendarevent", "new_starton", ".Format")]
    [InlineData("new_amount", "new_venue", "new_capacity", ".MaxValue")]
    public void G3_Scalar_Fields_Require_Referenced_Shape_And_Planned_Values(string sample, string entity, string field, string faultPath)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var table = definition.Entities.Single(item => item.LogicalName == entity);
        var spec = table.Fields.Single(item => item.LogicalName == field);
        var request = BaselineNodeReplayProbe.Candidate(spec, table.Audit, 1028);
        var wire = G2Reference(sample);
        var id = ReplaceG2FieldIdentity(wire, entity, spec);
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", table.Audit);
        if (request is IntegerAttributeMetadata number)
        {
            wire[".MinValue"] = new("System.Int32", number.MinValue);
            wire[".MaxValue"] = new("System.Int32", number.MaxValue);
        }
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        delta.Add(delta.CaptureAttribute(entity, request, CancellationToken.None), id);
        Assert.True(Assert.Single(delta.Additions).IsG3WireReference);
        var baseline = G2Baseline(entity, (int)wire[".ColumnNumber"].Value! - 1);
        var actual = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal)
        {
            [entity + ".Attributes"] = new("Collection", 2)
        };
        var root = AddReferenceTree(actual, entity, "Attributes", wire);
        Compare();
        var noOrdinal = G2Baseline(entity, 0);
        Assert.Throws<InvalidDataException>(() =>
            BaselineNodeReplayProbe.Expected(noOrdinal, delta, actual, true, CancellationToken.None));
        actual[root + faultPath] = faultPath switch
        {
            ".DateTimeBehavior.Value" => new("System.String", "DateOnly"),
            ".Format" => new("Microsoft.Xrm.Sdk.Metadata.DateTimeFormat", 0L),
            _ => new("System.Int32", (int)wire[faultPath].Value! - 1)
        };
        Assert.Throws<InvalidDataException>(Compare);

        void Compare() => Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual);
    }

    /// <summary>
    /// 從實機 FS 新文字欄重播 G3 可選說明與必要事件鍵。只置換寫前已知的正式名稱、LCID 標籤、
    /// 長度、稽核及必要性。錯儲存長度和不連續欄序均拒絕，字典只由當次離線案例擁有。
    /// </summary>
    [Theory]
    [InlineData("new_blockeddate", "new_reason")]
    [InlineData("new_calendarevent", "new_eventkey")]
    public void G3_New_Text_Columns_Require_Exact_Storage_And_Sequential_Column(string entity, string field)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var table = definition.Entities.Single(item => item.LogicalName == entity);
        var spec = table.Fields.Single(item => item.LogicalName == field);
        var request = BaselineNodeReplayProbe.Candidate(spec, table.Audit, 1028);
        var (fixture, source) = Fixture("new_logourl");
        var wire = Tree(fixture, source);
        var id = ReplaceG2FieldIdentity(wire, entity, spec);
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", table.Audit);
        wire[".MaxLength"] = new("System.Int32", spec.MaxLength);
        wire[".DatabaseLength"] = new("System.Int32", spec.MaxLength * 2);
        wire[".ColumnNumber"] = new("System.Int32", 35);
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        delta.Add(delta.CaptureAttribute(entity, request, CancellationToken.None), id);
        Assert.True(Assert.Single(delta.Additions).IsG3WireReference);
        var baseline = G2Baseline(entity, 34);
        var readback = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal)
        {
            [entity + ".Attributes"] = new("Collection", 2)
        };
        var root = AddReferenceTree(readback, entity, "Attributes", wire);

        Compare();
        readback[root + ".DatabaseLength"] = new("System.Int32", spec.MaxLength);
        Assert.Throws<InvalidDataException>(Compare);
        readback[root + ".DatabaseLength"] = wire[".DatabaseLength"];
        readback[root + ".ColumnNumber"] = new("System.Int32", 36);
        Assert.Throws<InvalidDataException>(Compare);

        void Compare() => Equal(BaselineNodeReplayProbe.Expected(baseline, delta, readback, true, CancellationToken.None), readback);
    }

    /// <summary>
    /// 以已發布與工作來源相同的 Memo 原子樹重播核定說明欄，僅替換顯式規格與身分。
    /// 型別、來源模式與完整儲存長度不得漂移；無 SDK，來源字典由本案擁有。
    /// </summary>
    [Theory]
    [InlineData("new_workschedule", "new_pattern")]
    [InlineData("new_leavetype", "new_rules")]
    public void G3_Memo_Preserves_Exact_Null_Source_And_TextArea_Storage(string entity, string field)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var table = definition.Entities.Single(item => item.LogicalName == entity);
        var spec = table.Fields.Single(item => item.LogicalName == field);
        var reference = G2Reference("new_accesstokenencrypted", "new_linechannel");
        var id = ReplaceG2FieldIdentity(reference, entity, spec);
        reference[".IsAuditEnabled.Value"] = new("System.Boolean", table.Audit);
        reference[".IsSecured"] = new("System.Boolean", spec.Secured);
        reference[".MaxLength"] = new("System.Int32", spec.MaxLength);
        reference[".ColumnNumber"] = new("System.Int32", 35);
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        delta.Add(delta.CaptureAttribute(entity, BaselineNodeReplayProbe.Candidate(spec, table.Audit, 1028),
            CancellationToken.None), id);
        Assert.True(Assert.Single(delta.Additions).IsG3WireReference);
        var baseline = G2Baseline(entity, 34);
        var actual = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal)
        {
            [entity + ".Attributes"] = new("Collection", 2)
        };
        var root = AddReferenceTree(actual, entity, "Attributes", reference);
        Compare();
        actual[root + ".SourceType"] = new("System.Int32", 0);
        Assert.Throws<InvalidDataException>(Compare);
        actual[root + ".SourceType"] = reference[".SourceType"];
        actual[root + ".MaxLength"] = new("System.Int32", spec.MaxLength - 1);
        Assert.Throws<InvalidDataException>(Compare);

        void Compare() => Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual);
    }

    /// <summary>
    /// 將封存 UserLocal 參照投影為合成 DateOnly，再注入錯誤的 OData 旗標。
    /// 即使行為與格式相符，完整比較仍應拒絕此功能值漂移。
    /// </summary>
    [Fact]
    public void G3_DateOnly_Rejects_OData_Drift()
    {
        const string entity = "new_blockeddate";
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var table = definition.Entities.Single(item => item.LogicalName == entity);
        var spec = table.Fields.Single(item => item.LogicalName == "new_startdate");
        var request = (DateTimeAttributeMetadata)BaselineNodeReplayProbe.Candidate(spec, table.Audit, 1028);
        Assert.Equal("DateOnly", request.DateTimeBehavior.Value);
        Assert.Equal(DateTimeFormat.DateOnly, request.Format);
        var wire = G2Reference("new_consenton");
        var id = ReplaceG2FieldIdentity(wire, entity, spec);
        wire[".DateTimeBehavior.Value"] = new("System.String", request.DateTimeBehavior.Value);
        wire[".Format"] = new("Microsoft.Xrm.Sdk.Metadata.DateTimeFormat", (long)DateTimeFormat.DateOnly);
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", table.Audit);
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        delta.Add(delta.CaptureAttribute(entity, request, CancellationToken.None), id);
        Assert.True(Assert.Single(delta.Additions).IsG3WireReference);
        var baseline = G2Baseline(entity, (int)wire[".ColumnNumber"].Value! - 1);
        var actual = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal)
        {
            [entity + ".Attributes"] = new("Collection", 2)
        };
        var root = AddReferenceTree(actual, entity, "Attributes", wire);
        Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual);
        actual[root + ".IsValidODataAttribute"] = new("System.Boolean", true);
        Assert.Throws<InvalidDataException>(() =>
            Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual));
    }

    /// <summary>
    /// 用真 Active 鍵的固定空 job 參照重播 G3 複合鍵；鍵欄必須依核定清單組裝。
    /// 插入非空工作 ID、改成 Pending 或換掉鍵欄值，都必須在發布前失敗。
    /// </summary>
    [Theory]
    [InlineData("none")]
    [InlineData("job")]
    [InlineData("status")]
    [InlineData("key-attribute")]
    public void G3_Key_Accepts_Only_Referenced_Active_Empty_Job(string fault)
    {
        const string entity = "new_calendarevent";
        const string keyName = "new_ak_calendarevent";
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var key = definition.Entities.Single(item => item.LogicalName == entity).Keys.Single(item => item.LogicalName == keyName);
        var wire = G2Reference("new_ak_tenantapplication");
        var id = (Guid)wire[".MetadataId"].Value!;
        Assert.Equal(new Scalar("System.Guid", Guid.Empty), wire[".AsyncJob.Id"]);
        Assert.Equal(new Scalar("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 2L), wire[".EntityKeyIndexStatus"]);
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        delta.AddKey(delta.CaptureKey(entity, new EntityKeyMetadata
        {
            SchemaName = keyName, DisplayName = new Label(keyName, 1028), KeyAttributes = key.Attributes.ToArray()
        }, CancellationToken.None), id);
        Assert.True(Assert.Single(delta.Additions).IsG3WireReference);
        wire[".LogicalName"] = wire[".SchemaName"] = new("System.String", keyName);
        wire[".EntityLogicalName"] = new("System.String", entity);
        wire[".DisplayName.LocalizedLabels[lcid:1028].Label"] = wire[".DisplayName.UserLocalizedLabel.Label"] = new("System.String", keyName);
        Assert.True(wire.Remove(".KeyAttributes[text:new_applicationid]"));
        wire[".KeyAttributes"] = new("Collection", key.Attributes.Count);
        foreach (var attribute in key.Attributes)
            wire.Add(".KeyAttributes[text:" + attribute + "]", new("System.String", attribute));
        var baseline = new UiMetadataPublicationGuard.Snapshot(new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [entity] = new("Contract", "Microsoft.Xrm.Sdk.Metadata.EntityMetadata"),
            [entity + ".Keys"] = new("Collection", 0)
        });
        var actual = new Dictionary<string, Scalar>(baseline.Values, StringComparer.Ordinal) { [entity + ".Keys"] = new("Collection", 1) };
        var root = AddReferenceTree(actual, entity, "Keys", wire);
        switch (fault)
        {
            case "job": actual[root + ".AsyncJob.Id"] = new("System.Guid", Guid.NewGuid()); break;
            case "status": actual[root + ".EntityKeyIndexStatus"] = new("Microsoft.Xrm.Sdk.EntityKeyIndexStatus", 0L); break;
            case "key-attribute": actual[root + ".KeyAttributes[text:new_eventkey]"] = new("System.String", "new_unplanned"); break;
        }
        if (fault == "none") Compare();
        else Assert.Throws<InvalidDataException>(Compare);

        void Compare() => Equal(BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None), actual);
    }

    /// <summary>沿正式護欄比較兩份已各自驗證的投影，檢查正式身分有無被另一來源更換。</summary>
    private static void AssertSharedValues(IReadOnlyDictionary<string, Scalar> published, Dictionary<string, Scalar> unpublished,
        UiMetadataPublicationGuard.SchemaDelta delta) =>
        _ = Invoke(typeof(UiMetadataPublicationGuard).GetMethod("EqualSharedValues", BindingFlags.Static | BindingFlags.NonPublic)!,
            [published, unpublished, delta.Additions, CancellationToken.None]);

    /// <summary>離線用的正式 schema 欄位。只借用記憶體內宣告，不讀任意路徑或連線。</summary>
    private static SchemaField G2Field(string entity, string field) =>
        SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot()).Entities.Single(row => row.LogicalName == entity)
            .Fields.Single(spec => spec.LogicalName == field);

    /// <summary>由連線回執保全的參照原子樹還原 CLR 純值，文件釋放前將值脫離。</summary>
    private static Dictionary<string, Scalar> G2Reference(string name, string? entity = null)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(DeploymentCli.FindRepositoryRoot(),
            "SpeechMessage.Dynamics.Deployment.Tests", "Fixtures", "gs2-g2-phase10-reference-defaults.json")));
        var wire = document.RootElement.EnumerateArray().Single(row => row.GetProperty("name").GetString() == name &&
            (entity is null || row.GetProperty("entity").GetString() == entity)).GetProperty("wire");
        var prefixed = wire.EnumerateObject().ToDictionary(pair => "sample" + pair.Name, pair => pair.Value, StringComparer.Ordinal);
        using var wireDocument = JsonSerializer.SerializeToDocument(prefixed);
        return BaselineNodeReplayProbe.RestoreScalars(wireDocument.RootElement)
            .ToDictionary(pair => pair.Key[6..], pair => pair.Value, StringComparer.Ordinal);
    }

    /// <summary>把核定候選引入參照形狀，只替換計畫功能值及身分。其餘輔助預設沿用實測。</summary>
    private static Guid ReplaceG2FieldIdentity(Dictionary<string, Scalar> values, string entity, SchemaField field)
    {
        values[".LogicalName"] = values[".SchemaName"] = new("System.String", field.LogicalName);
        values[".EntityLogicalName"] = new("System.String", entity);
        values[".DisplayName.LocalizedLabels[lcid:1028].Label"] = values[".DisplayName.UserLocalizedLabel.Label"] = new("System.String", field.DisplayName);
        values[".IsAuditEnabled.Value"] = new("System.Boolean", false);
        values[".RequiredLevel.Value"] = new("Microsoft.Xrm.Sdk.Metadata.AttributeRequiredLevel", field.Required ? 2L : 0L);
        return (Guid)values[".MetadataId"].Value!;
    }

    /// <summary>建立帶舊欄序號的封閉寫前基線。Contact 端只納入同次新增反向關聯所需的原集合。</summary>
    private static UiMetadataPublicationGuard.Snapshot G2Baseline(string entity, int column, bool includeContact = false)
    {
        var old = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [entity] = new("Contract", "Microsoft.Xrm.Sdk.Metadata.EntityMetadata"), [entity + ".Attributes"] = new("Collection", 1),
            [entity + ".Attributes[id:10000000-0000-0000-0000-000000000001].ColumnNumber"] = new("System.Int32", column)
        };
        if (includeContact)
        {
            old.Add(entity + ".ManyToOneRelationships", new("Collection", 0));
            old.Add("contact", old[entity]);
            old.Add("contact.OneToManyRelationships", new("Collection", 0));
        }
        return new UiMetadataPublicationGuard.Snapshot(old);
    }

    /// <summary>更換衍生欄的父欄和正式命名契約，保留回讀的型別、時序、長度及所有其他純值。</summary>
    private static string AddG2Child(Dictionary<string, Scalar> target, Dictionary<string, Scalar> wire, string entity,
        string parent, string suffix)
    {
        wire[".AttributeOf"] = new("System.String", parent);
        wire[".EntityLogicalName"] = new("System.String", entity);
        wire[".LogicalName"] = new("System.String", parent + suffix.ToLowerInvariant());
        wire[".SchemaName"] = new("System.String", parent + suffix);
        if (suffix == "YomiName") wire[".YomiOf"] = new("System.String", parent + "name");
        return AddReferenceTree(target, entity, "Attributes", wire);
    }

    /// <summary>以真實 MetadataId 將完整原子樹加入當次讀回候選，重複鍵直接失敗。</summary>
    private static string AddReferenceTree(Dictionary<string, Scalar> target, string entity, string collection,
        Dictionary<string, Scalar> wire)
    {
        var root = entity + "." + collection + "[id:" + ((Guid)wire[".MetadataId"].Value!).ToString("D") + "]";
        foreach (var pair in wire) target.Add(root + pair.Key, pair.Value);
        return root;
    }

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
