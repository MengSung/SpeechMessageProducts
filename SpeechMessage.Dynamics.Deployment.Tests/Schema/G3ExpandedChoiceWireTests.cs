/*
檔案整體說明
目的與定位：以線 C 同一測試組織的等值 SDK 證據驗證 G3 較大局部選項契約。
主要流程：讀取已保全 SHA-256 的純值證據，重播完整的七值父欄和衍生欄。只對應正式
清單的表欄名、標籤、稽核與序號，其他值沿用封存投影。八值參照保留其歷史顯式預設，
驗證在缺少同形新建證據時，原首寫守門維持拒絕。
使用邊界與維護：檔案 handle 與純值字典只由單次案例擁有，無 D365 連線、資料列、寫入
或可變快取。範圍外、功能標籤、序號、子欄身分與雙來源差異皆以離線斷言捕捉。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>證明七值固定欄位仍需完整重播，八值歷史欄僅用於辨識證據缺口。</summary>
public sealed class G3ExpandedChoiceWireTests
{
    /// <summary>只讀取執行者明確提供的隔離封存副本，普通離線驗證不依賴本機證據路徑。</summary>
    private const string ArchiveVariable = "GS2_G3_CHOICE_WIRE_REFERENCE";

    /// <summary>單一證據案例只在提供正式封存副本時執行。</summary>
    public sealed class ChoiceWireReferenceFactAttribute : FactAttribute
    {
        /// <summary>環境未指定證據時由 xUnit 標記跳過。指定後仍須驗證位元組及組織。</summary>
        public ChoiceWireReferenceFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ArchiveVariable)))
                Skip = "Original archived G3 choice evidence was not provided.";
        }
    }

    /// <summary>七值對照表案例與單一證據案例使用同一份已保全來源。</summary>
    public sealed class ChoiceWireReferenceTheoryAttribute : TheoryAttribute
    {
        /// <summary>環境未指定證據時跳過整張案例表，避免將缺少檔案視為產品失敗。</summary>
        public ChoiceWireReferenceTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ArchiveVariable)))
                Skip = "Original archived G3 choice evidence was not provided.";
        }
    }

    /// <summary>實測七值父欄與衍生欄重播，所有其餘正式值均保留，並注入標籤、數值與衍生身分漂移。</summary>
    [ChoiceWireReferenceTheory]
    [InlineData("new_venuebooking", "new_bookingstatus")]
    [InlineData("new_serviceslot", "new_slotstatus")]
    [InlineData("new_leaverequest", "new_requeststatus")]
    public void G3_Expanded_Choice_Replays_Full_Seven_Value_Reference(string entity, string field)
    {
        using var archive = ReadArchive();
        var values = archive.RootElement.GetProperty("values");
        var wire = Tree(values, "account", "b1a4eb26-ffea-f111-8ccf-00155d007916");
        var child = Tree(values, "account", "b0f2696f-c577-44c1-9c13-229a8f94e91b");
        Assert.Equal(293, wire.Count);
        Assert.Equal(80, child.Count);
        Assert.Equal(new Scalar("null", null), wire[".DefaultFormValue"]);
        Assert.Equal(new Scalar("System.String", "1.0.0.0"), wire[".IntroducedVersion"]);

        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var table = definition.Entities.Single(item => item.LogicalName == entity);
        var spec = table.Fields.Single(item => item.LogicalName == field);
        var operation = new SchemaOperation("CreateAttribute", entity, field, Guid.Empty);
        G3ProductPhase.RequireContinuationWriteEvidence(new SchemaPlan { Operations = [operation] }, definition);

        RebindLabels(wire, ".DisplayName", spec.DisplayName);
        RebindLabels(wire, ".OptionSet.DisplayName", spec.DisplayName);
        foreach (var option in spec.Options)
            RebindLabels(wire, FormattableString.Invariant($".OptionSet.Options[option:{option.Value}].Label"), option.Label);
        wire[".EntityLogicalName"] = new("System.String", entity);
        wire[".LogicalName"] = wire[".SchemaName"] = new("System.String", field);
        wire[".OptionSet.Name"] = new("System.String", entity + "_" + field);
        wire[".IsAuditEnabled.Value"] = new("System.Boolean", table.Audit);
        child[".EntityLogicalName"] = new("System.String", entity);
        child[".AttributeOf"] = new("System.String", field);
        child[".LogicalName"] = new("System.String", field + "name");
        child[".SchemaName"] = new("System.String", field + "Name");

        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        var parentId = Assert.IsType<Guid>(wire[".MetadataId"].Value);
        delta.Add(delta.CaptureAttribute(entity, SchemaDeploymentEngine.Attribute(spec, table.Audit, 1028), default), parentId);
        Assert.True(Assert.Single(delta.Additions).IsG3WireReference);

        var collection = entity + ".Attributes";
        var old = collection + "[id:844afda0-d72c-4746-8cae-91fed7a2c022]";
        var baselineValues = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [entity] = new("Contract", "Microsoft.Xrm.Sdk.Metadata.EntityMetadata"),
            [collection] = new("Collection", 1),
            [old + ".LogicalName"] = new("System.String", "new_name"),
            [old + ".ColumnNumber"] = new("System.Int32", 10039)
        };
        var baseline = new UiMetadataPublicationGuard.Snapshot(baselineValues);
        var actual = new Dictionary<string, Scalar>(baselineValues, StringComparer.Ordinal) { [collection] = new("Collection", 3) };
        var parentRoot = AddTree(actual, collection, wire);
        var childRoot = AddTree(actual, collection, child);
        var published = BaselineNodeReplayProbe.Expected(baseline, delta, actual, false, default);
        var working = BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, default);
        Assert.Empty(BaselineNodeReplayProbe.Compare(published, actual, default));
        Assert.Empty(BaselineNodeReplayProbe.Compare(working, actual, default));

        AssertRejected(parentRoot + ".OptionSet.Options[option:100000006].Label.UserLocalizedLabel.Label",
            new("System.String", "不同標籤"));
        AssertRejected(parentRoot + ".OptionSet.Options[option:100000006].Value", new("System.Int32", 100000007));
        AssertRejected(parentRoot + ".DefaultFormValue", new("System.Int32", -1));
        AssertRejected(parentRoot + ".OptionSet.Name", new("System.String", "new_account_new_lifecyclestatus"));
        AssertRejected(childRoot + ".ColumnNumber", new("System.Int32", 10042));

        void AssertRejected(string path, Scalar changed)
        {
            var drifted = new Dictionary<string, Scalar>(actual, StringComparer.Ordinal) { [path] = changed };
            Assert.Throws<InvalidDataException>(() =>
            {
                var expected = BaselineNodeReplayProbe.Expected(baseline, delta, drifted, true, default);
                if (BaselineNodeReplayProbe.Compare(expected, drifted, default).Count != 0)
                    throw new InvalidDataException("Full projection differs.");
            });
        }
    }

    /// <summary>八值歷史參照的顯式表單預設與舊版字串不足以證實目前新建請求的預設值。</summary>
    [ChoiceWireReferenceFact]
    public void G3_Expanded_Choice_Leaves_Eight_Value_Legacy_Defaults_Blocked()
    {
        using var archive = ReadArchive();
        var values = archive.RootElement.GetProperty("values");
        var wire = Tree(values, "new_present_record", "a7d18707-82e5-4e5f-bc29-cf814232c9c9");
        var child = Tree(values, "new_present_record", "00371893-2f2e-483c-9fef-9456d1c5e52a");
        Assert.Equal(317, wire.Count);
        Assert.Equal(80, child.Count);
        Assert.Equal(new Scalar("Collection", 8), wire[".OptionSet.Options"]);
        Assert.Equal(new Scalar("System.Int32", -1), wire[".DefaultFormValue"]);
        Assert.Equal(new Scalar("System.String", "1.0"), wire[".IntroducedVersion"]);
        Assert.Equal(new Scalar("System.Int32", 42), child[".ColumnNumber"]);

        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        foreach (var (entity, field) in new[] { ("new_calendarevent", "new_eventtype"), ("new_servicerole", "new_category") })
        {
            var plan = new SchemaPlan { Operations = [new("CreateAttribute", entity, field, Guid.Empty)] };
            Assert.Throws<InvalidDataException>(() => G3ProductPhase.RequireContinuationWriteEvidence(plan, definition));
        }
    }

    /// <summary>核對唯讀證據完整位元組、組織身分與雙來源等值標記。文件由當案關閉。</summary>
    private static JsonDocument ReadArchive()
    {
        var path = Environment.GetEnvironmentVariable(ArchiveVariable) ??
            throw new InvalidOperationException("Set GS2_G3_CHOICE_WIRE_REFERENCE to the pinned local capture.");
        using var stream = File.OpenRead(path);
        Assert.Equal("0FD4704A0D0D764FA71559AED086ABC6F3A312A52B3AD1D03F7AAF580EA24ACE", Convert.ToHexString(SHA256.HashData(stream)));
        stream.Position = 0;
        var document = JsonDocument.Parse(stream);
        try
        {
            Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), document.RootElement.GetProperty("organizationId").GetGuid());
            Assert.Equal("goodshepherd20", document.RootElement.GetProperty("organization").GetString());
            Assert.True(document.RootElement.GetProperty("publishedAndUnpublishedEquivalent").GetBoolean());
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>依封存正式 GUID 還原完全相同的個別欄位純值樹，不保留文件。</summary>
    private static Dictionary<string, Scalar> Tree(JsonElement collection, string entity, string id)
    {
        var root = entity + ".Attributes[id:" + id + "]";
        var nodes = collection.EnumerateObject().Where(node => node.Name == root || node.Name.StartsWith(root + ".", StringComparison.Ordinal))
            .ToDictionary(node => node.Name, node => node.Value, StringComparer.Ordinal);
        return BaselineNodeReplayProbe.RestoreScalars(JsonSerializer.SerializeToElement(nodes))
            .ToDictionary(node => node.Key[root.Length..], node => node.Value, StringComparer.Ordinal);
    }

    /// <summary>按照新計畫的正式繁中標籤對應兩個 SDK 表示，其他身份及純值沿用原參照。</summary>
    private static void RebindLabels(Dictionary<string, Scalar> wire, string root, string approvedLabel) =>
        wire[root + ".LocalizedLabels[lcid:1028].Label"] = wire[root + ".UserLocalizedLabel.Label"] = new("System.String", approvedLabel);

    /// <summary>以原 SDK 正式 GUID 把完整欄樹加入當次唯讀重播。</summary>
    private static string AddTree(Dictionary<string, Scalar> actual, string collection, Dictionary<string, Scalar> tree)
    {
        var id = Assert.IsType<Guid>(tree[".MetadataId"].Value);
        var root = collection + "[id:" + id.ToString("D", CultureInfo.InvariantCulture) + "]";
        foreach (var node in tree) actual.Add(root + node.Key, node.Value);
        return root;
    }
}
