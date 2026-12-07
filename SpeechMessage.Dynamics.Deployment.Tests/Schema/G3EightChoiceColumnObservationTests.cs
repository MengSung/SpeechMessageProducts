/*
檔案整體說明
目的與定位：驗證 G3 行事曆八值取證只認本次欄與衍生欄，並能如實封存已觀察的伺服器預設組合。
主要流程：讀取具固定 SHA-256 的八值選項歷史純值，對應核定新欄身分與標籤。個案用它重播歷史形狀，
或改成較新參照的組合來模擬現場。自行建立小型寫前全樹，以獨立字典表示兩個正式來源。
使用邊界與維護：測試證據保留在 repo 外，只有明確指定才開啟，原件唯讀且由每案關閉。沒有 D365、SDK 租約、
資料列或跨個案可變快取。合成參照不證明 D365 新欄曾建立。未提供原件時仍執行取消與範圍拒絕。
保護契約與故障注入：比對父子樹、八項正式選項及標籤、雙來源、全部舊節點與收據身分。
用缺漏、未知路徑、欄序漂移、假收據、未知／混搭預設組合及已／未發布差異驗證一律拒絕。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以歷史完整投影及合成漂移檢查離線取證契約，取證不授權任何寫入。</summary>
public sealed class G3EightChoiceColumnObservationTests
{
    private const string Table = "new_calendarevent";
    private const string Field = "new_eventtype";
    private const string Attributes = Table + ".Attributes";
    private const string ArchiveVariable = "GS2_G3_CHOICE_WIRE_REFERENCE";
    private const string ParentArchiveId = "a7d18707-82e5-4e5f-bc29-cf814232c9c9";
    private const string ChildArchiveId = "00371893-2f2e-483c-9fef-9456d1c5e52a";
    private static readonly Guid EntityId = new("5e64171f-56bd-40c4-86af-08e9b398a640");
    private static readonly Guid PrimaryId = new("b35972aa-3d37-4f04-ade1-eb432557e6e5");
    private static readonly Guid AttributeId = new(ParentArchiveId);
    private static readonly Guid DerivedId = new(ChildArchiveId);
    private static readonly string Parent = Attributes + "[id:" + ParentArchiveId + "]";
    private static readonly string Child = Attributes + "[id:" + ChildArchiveId + "]";
    private static readonly string Primary = Attributes + "[id:" + PrimaryId.ToString("D") + "]";

    /// <summary>未另行指定本機唯讀證據時由 xUnit 跳過投影重播。</summary>
    public sealed class ChoiceArchiveTheoryAttribute : TheoryAttribute
    {
        /// <summary>單一環境變數供離線執行者選取隔離副本，實際路徑仍須驗證位元組。</summary>
        public ChoiceArchiveTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ArchiveVariable)))
                Skip = "Original archived G3 choice evidence was not provided.";
        }
    }

    /// <summary>兩組封閉參照皆保留原始值，且不將封存預設回填到寫前請求。</summary>
    [ChoiceArchiveTheory]
    [InlineData(false, null, "1.0.0.0")]
    [InlineData(true, -1, "1.0")]
    public void Preserves_Raw_Server_Tuple_And_Exact_Dual_Source_Receipts(bool historic, int? defaultValue, string version)
    {
        var fixture = CreateFixture(historic);
        var evidence = Compare(fixture);
        Assert.Equal(AttributeId, evidence.AttributeId);
        Assert.Equal(DerivedId, evidence.DerivedAttributeId);
        Assert.Equal(new G3EightChoiceColumnObservation.ServerTuple(defaultValue, version, "1.0.0.0", version), evidence.Tuple);
        Assert.Equal(new Scalar("null", null), evidence.RequestedAttribute[".DefaultFormValue"]);
        Assert.Equal(new Scalar("null", null), evidence.RequestedAttribute[".IntroducedVersion"]);
        Assert.Equal(new Scalar("Collection", 8), evidence.RequestedAttribute[".OptionSet.Options"]);
        Assert.Equal(317, evidence.PublishedAttribute.Count);
        Assert.Equal(80, evidence.PublishedDerived.Count);
        Assert.Equal(fixture.Working[Parent + ".DefaultFormValue"], evidence.WorkingAttribute[".DefaultFormValue"]);
        Assert.Equal(new Scalar("System.String", version), evidence.WorkingDerived[".IntroducedVersion"]);
        Assert.Equal(evidence.PublishedAttribute.AsEnumerable(), evidence.WorkingAttribute.AsEnumerable());
        Assert.Equal(evidence.PublishedDerived.AsEnumerable(), evidence.WorkingDerived.AsEnumerable());
        fixture.Working[Parent + ".IntroducedVersion"] = Text("改動輸入");
        Assert.Equal(Text(version), evidence.WorkingAttribute[".IntroducedVersion"]);
        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<string, Scalar>)evidence.WorkingAttribute).Add(".Unknown", Text("意外")));
    }

    /// <summary>同時竄改兩來源仍須由寫前條件拒絕，來源差異或已有根則不得認作本次正式欄。</summary>
    [ChoiceArchiveTheory]
    [InlineData("option-label")]
    [InlineData("option-value")]
    [InlineData("hidden-option")]
    [InlineData("unknown-option-node")]
    [InlineData("option-outside-range")]
    [InlineData("label-language")]
    [InlineData("label-identity")]
    [InlineData("global-option")]
    [InlineData("parent-order")]
    [InlineData("child-order")]
    [InlineData("child-identity")]
    [InlineData("child-name")]
    [InlineData("child-missing")]
    [InlineData("old-node")]
    [InlineData("unexpected-root")]
    [InlineData("mixed-tuple")]
    [InlineData("unknown-tuple")]
    [InlineData("business-default")]
    [InlineData("published-only-parent")]
    [InlineData("published-receipt-drift")]
    [InlineData("unpublished-only")]
    [InlineData("wrong-receipt")]
    public void Rejects_Drift_Even_When_Both_Sources_Agree(string fault)
    {
        var fixture = CreateFixture(historic: true);
        const string eighth = ".OptionSet.Options[option:100000007]";
        switch (fault)
        {
            case "option-label": ChangeBoth(Parent + eighth + ".Label.LocalizedLabels[lcid:1028].Label", Text("不符核定")); break;
            case "option-value": ChangeBoth(Parent + eighth + ".Value", new("System.Int32", 100000000)); break;
            case "hidden-option": ChangeBoth(Parent + eighth + ".IsHidden", new("System.Boolean", true)); break;
            case "unknown-option-node": ChangeBoth(Parent + eighth + ".Unexpected", Text("新增未知值")); break;
            case "option-outside-range": ChangeBoth(Parent + ".OptionSet.Options[option:100000008]", Text("範圍外")); break;
            case "label-language": ChangeBoth(Parent + eighth + ".Label.UserLocalizedLabel.LanguageCode", new("System.Int32", 1033)); break;
            case "label-identity": ChangeBoth(Parent + eighth + ".Label.UserLocalizedLabel.MetadataId", new("System.Guid", EntityId)); break;
            case "global-option": ChangeBoth(Parent + ".OptionSet.IsGlobal", new("System.Boolean", true)); break;
            case "parent-order": ChangeBoth(Parent + ".ColumnNumber", new("System.Int32", 39)); break;
            case "child-order": ChangeBoth(Child + ".ColumnNumber", new("System.Int32", 45)); break;
            case "child-identity": ChangeBoth(Child + ".MetadataId", new("System.Guid", PrimaryId)); break;
            case "child-name": ChangeBoth(Child + ".LogicalName", Text("new_eventtypeyominame")); break;
            case "child-missing": RemoveTree(fixture.Published, Child); RemoveTree(fixture.Working, Child); break;
            case "old-node": ChangeBoth("account.LogicalName", Text("contact")); break;
            case "unexpected-root": ChangeBoth(Table + ".Unexpected", Text("新增頂層")); break;
            case "mixed-tuple": ChangeBoth(Child + ".IntroducedVersion", Text("1.0.0.0")); break;
            case "unknown-tuple": ChangeBoth(Parent + ".OptionSet.IntroducedVersion", Text("2.0")); break;
            case "business-default": ChangeBoth(Parent + ".DefaultFormValue", new("System.Int32", 100000007)); break;
            case "published-only-parent": RemoveTree(fixture.Published, Child); break;
            case "published-receipt-drift": fixture.Published[Parent + ".ModifiedOn"] = new("DateTime", 599266080010000000L); break;
            case "unpublished-only": fixture.Published.Clear(); foreach (var node in fixture.Before) fixture.Published.Add(node.Key, node.Value); break;
            case "wrong-receipt":
                Assert.Throws<InvalidDataException>(() => Compare(fixture, Guid.NewGuid()));
                return;
        }
        Assert.Throws<InvalidDataException>(() => Compare(fixture));

        void ChangeBoth(string path, Scalar value) => fixture.Published[path] = fixture.Working[path] = value;
    }

    /// <summary>沒有完整 fresh 來源、無正式回應、其他欄位或已取消時，不可宣稱取得八值證據。</summary>
    [Fact]
    public void Rejects_Unproven_Scope_And_Honors_Cancellation()
    {
        var (entity, field) = Definition();
        var empty = new Snapshot(new Dictionary<string, Scalar>(StringComparer.Ordinal));
        var unrelated = entity.Fields.Single(item => item.LogicalName == "new_audience");
        Assert.Throws<InvalidDataException>(() => G3EightChoiceColumnObservation.Compare(entity, unrelated, EntityId, PrimaryId,
            AttributeId, empty, empty, empty, default));
        Assert.Throws<InvalidDataException>(() => G3EightChoiceColumnObservation.Compare(entity, field, EntityId, PrimaryId,
            Guid.Empty, empty, empty, empty, default));
        Assert.Throws<OperationCanceledException>(() => G3EightChoiceColumnObservation.Compare(entity, field, EntityId, PrimaryId,
            AttributeId, empty, empty, empty, new CancellationToken(canceled: true)));
    }

    /// <summary>為整段取證測試在真實格式的建表投影上疊加合成選項欄。原欄位、索引、方案和所有 raw 節點保持原貌。</summary>
    internal static Flow.Source BuildAfter(Flow.Source tableSource, SchemaEntity entity, Guid attributeId,
        Guid derivedId, bool historic = false)
    {
        var field = entity.Fields.Single(candidate => candidate.LogicalName == Field);
        var (wire, child) = ReadReboundWire(field, historic);
        var before = tableSource.Wire.Values;
        var expectedCount = Assert.IsType<int>(before[Attributes].Value);
        var highestColumn = before.Where(pair => pair.Key.StartsWith(Attributes + "[id:", StringComparison.Ordinal) &&
                pair.Key.EndsWith("].ColumnNumber", StringComparison.Ordinal) &&
                pair.Value is { Type: "System.Int32", Value: int and > 0 })
            .Select(pair => Assert.IsType<int>(pair.Value.Value)).Max();
        var after = new Dictionary<string, Scalar>(before, StringComparer.Ordinal)
        {
            [Attributes] = new("Collection", expectedCount + 2)
        };
        var addedBytes = AddTree(attributeId, highestColumn + 1, wire) + AddTree(derivedId, highestColumn + 2, child);
        var metadata = tableSource.Metadata;
        var calendar = metadata.Entities.Single(candidate => candidate.LogicalName == Table);
        var fields = calendar.Fields.ToList();
        InsertField(new SchemaFieldState(attributeId, Field, "choice", null, "None", false, [], "", "",
            field.Options.Select(option => option.Value).Order().ToArray(), false, true) { ChoiceIsGlobal = false });
        InsertField(new SchemaFieldState(derivedId, Field + "name", "Virtual", null, "None", false, [], "", "", [], false, false));

        return new(metadata with
        {
            Entities = metadata.Entities.Select(candidate => candidate.Id == calendar.Id
                ? candidate with { Fields = fields.AsReadOnly() } : candidate).ToArray()
        }, new Snapshot(after) { CapturedBytes = tableSource.Wire.CapturedBytes + addedBytes });

        int AddTree(Guid id, int ordinal, Dictionary<string, Scalar> tree)
        {
            var root = Attributes + "[id:" + id.ToString("D") + "]";
            tree[".MetadataId"] = new("System.Guid", id);
            tree[".ColumnNumber"] = new("System.Int32", ordinal);
            var bytes = 0;
            foreach (var node in tree)
            {
                var path = root + node.Key;
                after.Add(path, node.Value);
                bytes += Encoding.UTF8.GetByteCount(path);
                if (node.Value.Value is string value)
                    bytes += Encoding.UTF8.GetByteCount(value);
            }
            return bytes;
        }

        void InsertField(SchemaFieldState field)
        {
            var index = fields.FindIndex(existing => string.CompareOrdinal(existing.LogicalName, field.LogicalName) > 0);
            fields.Insert(index < 0 ? fields.Count : index, field);
        }
    }

    /// <summary>以核定配置及八值歷史形狀製作完整父子樹。僅在隔離合成投影中替換表欄名、版本與核定標籤。</summary>
    private static (Dictionary<string, Scalar> Parent, Dictionary<string, Scalar> Derived) ReadReboundWire(SchemaField field, bool historic)
    {
        var path = Environment.GetEnvironmentVariable(ArchiveVariable) ?? throw new InvalidOperationException();
        using var stream = File.OpenRead(path);
        Assert.Equal("0FD4704A0D0D764FA71559AED086ABC6F3A312A52B3AD1D03F7AAF580EA24ACE", Convert.ToHexString(SHA256.HashData(stream)));
        stream.Position = 0;
        using var archive = JsonDocument.Parse(stream);
        Assert.Equal("goodshepherd20", archive.RootElement.GetProperty("organization").GetString());
        Assert.True(archive.RootElement.GetProperty("publishedAndUnpublishedEquivalent").GetBoolean());
        var values = archive.RootElement.GetProperty("values");
        var wire = Tree(values, ParentArchiveId);
        var child = Tree(values, ChildArchiveId);
        var version = historic ? "1.0" : "1.0.0.0";
        wire[".DefaultFormValue"] = historic ? new("System.Int32", -1) : new("null", null);
        wire[".IntroducedVersion"] = child[".IntroducedVersion"] = Text(version);
        wire[".EntityLogicalName"] = child[".EntityLogicalName"] = Text(Table);
        wire[".LogicalName"] = wire[".SchemaName"] = child[".AttributeOf"] = Text(Field);
        wire[".OptionSet.Name"] = Text(Table + "_" + Field);
        child[".LogicalName"] = Text(Field + "name");
        child[".SchemaName"] = Text(Field + "Name");
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", true);
        RebindLabels(wire, ".DisplayName", field.DisplayName);
        RebindLabels(wire, ".OptionSet.DisplayName", field.DisplayName);
        foreach (var option in field.Options)
            RebindLabels(wire, FormattableString.Invariant($".OptionSet.Options[option:{option.Value}].Label"), option.Label);
        return (wire, child);
    }

    /// <summary>建立一個最小寫前基準與互不共享的離線雙來源，單案可安全注入漂移。</summary>
    private static Fixture CreateFixture(bool historic)
    {
        var (entity, field) = Definition();
        var (wire, child) = ReadReboundWire(field, historic);
        var before = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [Table] = new("Contract", typeof(EntityMetadata).FullName),
            [Table + ".MetadataId"] = new("System.Guid", EntityId),
            [Table + ".LogicalName"] = Text(Table),
            [Table + ".PrimaryNameAttribute"] = Text("new_name"),
            [Table + ".OwnershipType"] = new(typeof(OwnershipTypes).FullName!, (long)OwnershipTypes.UserOwned),
            [Table + ".IsAuditEnabled.Value"] = new("System.Boolean", true),
            [Attributes] = new("Collection", 1),
            [Primary] = new("Contract", typeof(StringAttributeMetadata).FullName),
            [Primary + ".MetadataId"] = new("System.Guid", PrimaryId),
            [Primary + ".LogicalName"] = Text("new_name"),
            [Primary + ".ColumnNumber"] = new("System.Int32", 40),
            ["account.LogicalName"] = Text("account")
        };
        var published = new Dictionary<string, Scalar>(before, StringComparer.Ordinal) { [Attributes] = new("Collection", 3) };
        foreach (var node in wire) published.Add(Parent + node.Key, node.Value);
        foreach (var node in child) published.Add(Child + node.Key, node.Value);
        return new(entity, field, before, published, new Dictionary<string, Scalar>(published, StringComparer.Ordinal));
    }

    /// <summary>唯讀重播原案只新增的兩個純值子樹，格式序號及簽核均由正式守門驗證。</summary>
    private static G3EightChoiceColumnObservation.Evidence Compare(Fixture fixture, Guid? attributeId = null) =>
        G3EightChoiceColumnObservation.Compare(fixture.Entity, fixture.Field, EntityId, PrimaryId, attributeId ?? AttributeId,
            new Snapshot(fixture.Before), new Snapshot(fixture.Published), new Snapshot(fixture.Working), default);

    /// <summary>取出核定 phase 11 行事曆欄，而非由觀察資料決定選項文案。</summary>
    private static (SchemaEntity Entity, SchemaField Field) Definition()
    {
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var entity = definition.Entities.Single(item => item.LogicalName == Table);
        return (entity, entity.Fields.Single(item => item.LogicalName == Field));
    }

    /// <summary>取出既有正式 GUID 對應的來源樹，並還原 SDK scalar 的嚴格型別。</summary>
    private static Dictionary<string, Scalar> Tree(JsonElement values, string id)
    {
        var root = "new_present_record.Attributes[id:" + id + "]";
        var nodes = values.EnumerateObject().Where(node => node.Name == root || node.Name.StartsWith(root + ".", StringComparison.Ordinal))
            .ToDictionary(node => node.Name, node => node.Value, StringComparer.Ordinal);
        return BaselineNodeReplayProbe.RestoreScalars(JsonSerializer.SerializeToElement(nodes))
            .ToDictionary(node => node.Key[root.Length..], node => node.Value, StringComparer.Ordinal);
    }

    /// <summary>以核定標籤覆寫合成樣本的同一語系兩個文字位置，保留其餘輔助身分。</summary>
    private static void RebindLabels(Dictionary<string, Scalar> tree, string root, string approvedLabel) =>
        tree[root + ".LocalizedLabels[lcid:1028].Label"] = tree[root + ".UserLocalizedLabel.Label"] = Text(approvedLabel);

    /// <summary>刪除一個完整正式根以模擬發布來源尚未包含衍生欄。</summary>
    private static void RemoveTree(Dictionary<string, Scalar> source, string root)
    {
        foreach (var path in source.Keys.Where(key => key == root || key.StartsWith(root + ".", StringComparison.Ordinal)).ToArray())
            source.Remove(path);
    }

    /// <summary>固定 SDK 的純字串型別，區分空文字與 null 節點。</summary>
    private static Scalar Text(string value) => new("System.String", value);

    /// <summary>單一測試持有的雙來源複本，來源沒有共用可變狀態。</summary>
    private sealed record Fixture(SchemaEntity Entity, SchemaField Field, Dictionary<string, Scalar> Before,
        Dictionary<string, Scalar> Published, Dictionary<string, Scalar> Working);
}
