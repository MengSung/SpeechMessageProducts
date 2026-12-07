/*
檔案整體說明
目的與定位：驗證 G5 匿名作答欄位可用已發布的加密欄 SDK 純值參照重播完整中繼資料。
主要功能與流程：由核對 SHA-256 的六表 G4 雙來源原件擷取一個 94 節點的欄位。將其表欄
識別、標籤與長度對應 G5 清冊，沿用原件的欄位安全、稽核及其他旗標，再核對已發布和工作來源。
使用邊界與維護：原件由執行者明確指定，只讀中繼資料。串流、JSON 和合成投影都由當次案例擁有，
結束後釋放。測試沒有組織連線、資料列、憑證或背景資源。
驗證方式：分別注入關閉欄位安全、啟用稽核、長度或格式漂移、額外新節點，以及舊欄漂移。
任一偏差都應造成發布比對拒絕。這是使用封存中繼資料的離線重播。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using SchemaDelta = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.SchemaDelta;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以具欄位安全與關閉稽核的同組織封存參照，核對 G5 作答欄的完整發布預期。</summary>
public sealed class G5AnswersWireReplayTests
{
    private const string ArchiveVariable = "GS2_G4_WIRE_REFERENCE";
    private const string ArchiveHash = "8E013D530672BD634D14E570A32E873AECDACAA33F74121A894B4241685A89DB";
    private static readonly string[] ReferenceEntities = new[] { "new_channelslot", "new_importjob", "new_linechannel", "new_menuset", "new_slotrequest", "new_verse" };
    private const string Entity = "new_surveyanswer";
    private const string Column = "new_answers";
    private const string Collection = Entity + ".Attributes";
    private const string Source = "new_linechannel.Attributes[id:a745ee05-d4d9-f111-8cca-00155d007916]";
    private const string Id = "ad33ed9a-c287-4deb-9d27-3d812758582a";
    private const string Created = Collection + "[id:" + Id + "]";
    private const string Prior = Collection + "[id:844afda0-d72c-4746-8cae-91fed7a2c022]";
    private const string Secured = ".IsSecured";
    private const string Audit = ".IsAuditEnabled.Value";
    private const string MaxLength = ".MaxLength";
    private const string Format = ".Format";
    private const string SourceType = ".SourceType";
    private const string StringFormatType = "Microsoft.Xrm.Sdk.Metadata.StringFormat";

    /// <summary>從真實參照重播兩種發布模式，並確認新欄與原欄的單一變動均遭拒絕。</summary>
    [AnswersArchiveFact]
    public void G5_Answers_Replays_Exact_Secured_Memo_And_Rejects_Drift()
    {
        var (before, delta, actual) = CaptureReplay();
        (string Path, Scalar Changed)[] faults =
        [
            (Created + Secured, new("System.Boolean", false)),
            (Created + Audit, new("System.Boolean", true)),
            (Created + MaxLength, new("System.Int32", 1999)),
            (Created + Format, new(StringFormatType, (long)StringFormat.Text)),
            (Created + SourceType, new("System.Int32", 0)),
            (Created + ".CanBeSecuredForRead", new("System.Boolean", false)),
            (Created + ".UnexpectedFlag", new("System.Boolean", true)),
            (Prior + MaxLength, new("System.Int32", 101))
        ];

        foreach (var working in new[] { false, true })
        {
            var expected = BaselineNodeReplayProbe.Expected(before, delta, actual, working, default);
            Assert.Empty(BaselineNodeReplayProbe.Compare(expected, actual, default));
            Assert.Equal(94, expected.Keys.Count(key => AtRoot(key, Created)));
            Assert.Equal(new Scalar("System.Boolean", true), expected[Created + Secured]);
            Assert.Equal(new Scalar("System.Boolean", false), expected[Created + Audit]);
            Assert.Equal(new Scalar("System.Int32", 2000), expected[Created + MaxLength]);
            Assert.Equal(new Scalar(StringFormatType, (long)StringFormat.TextArea), expected[Created + Format]);
            Assert.Equal(new Scalar("null", null), expected[Created + SourceType]);
            Assert.Equal(new Scalar("System.Int32", 100), expected[Prior + MaxLength]);

            foreach (var (key, changed) in faults)
            {
                Assert.NotEqual(actual.GetValueOrDefault(key), changed);
                var drifted = new Dictionary<string, Scalar>(actual, StringComparer.Ordinal) { [key] = changed };
                var failure = Record.Exception(() =>
                {
                    var rebuilt = BaselineNodeReplayProbe.Expected(before, delta, drifted, working, default);
                    Assert.Equal(key, Assert.Single(BaselineNodeReplayProbe.Compare(rebuilt, drifted, default)).Path);
                });
                if (failure is not null) Assert.IsType<InvalidDataException>(failure);
            }
        }
    }

    /// <summary>從固定封存還原完整單欄，依正式 G5 清冊建寫前候選，再把來源純值換到指定的新欄根。</summary>
    private static (Snapshot Before, SchemaDelta Delta, Dictionary<string, Scalar> Actual) CaptureReplay()
    {
        var path = Environment.GetEnvironmentVariable(ArchiveVariable) ??
            throw new InvalidOperationException("Set GS2_G4_WIRE_REFERENCE to the pinned G4 metadata archive.");
        using var stream = File.OpenRead(path);
        Assert.Equal(ArchiveHash, Convert.ToHexString(SHA256.HashData(stream)));
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);

        var root = document.RootElement;
        Assert.Equal("goodshepherd20", root.GetProperty("organization").GetString());
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), root.GetProperty("organizationId").GetGuid());
        Assert.Equal("9.1.49.13", root.GetProperty("serverVersion").GetString());
        Assert.True(root.GetProperty("publishedAndUnpublishedEquivalent").GetBoolean());
        Assert.Equal(ReferenceEntities,
            root.GetProperty("entities").EnumerateArray().Select(entity => entity.GetString()).ToArray());
        var nodes = root.GetProperty("values").EnumerateObject().Where(node => AtRoot(node.Name, Source))
            .ToDictionary(node => node.Name, node => node.Value, StringComparer.Ordinal);
        var original = BaselineNodeReplayProbe.RestoreScalars(JsonSerializer.SerializeToElement(nodes));
        Assert.Equal(94, original.Count);
        Assert.Equal(new Scalar("Contract", typeof(MemoAttributeMetadata).FullName), original[Source]);
        Assert.Equal(new Scalar("System.Boolean", true), original[Source + Secured]);
        Assert.Equal(new Scalar("System.Boolean", false), original[Source + Audit]);
        Assert.Equal(new Scalar("System.Int32", 1000), original[Source + MaxLength]);
        Assert.Equal(new Scalar(StringFormatType, (long)StringFormat.TextArea), original[Source + Format]);
        Assert.Equal(new Scalar("null", null), original[Source + SourceType]);

        var definition = SchemaFiles.LoadG5ProductPhase(DeploymentCli.FindRepositoryRoot());
        Assert.Equal(13, definition.ActivePhase);
        var table = definition.Entities.Single(item => item.LogicalName == Entity);
        var field = table.Fields.Single(item => item.LogicalName == Column);
        Assert.True(table.IsNew);
        Assert.Equal("OrganizationOwned", table.OwnershipType);
        Assert.False(table.Audit);
        Assert.True(field.Secured);
        Assert.False(field.RequiresAudit);
        Assert.Equal("memo", field.Type);
        Assert.Equal(2000, field.MaxLength);
        var delta = new SchemaDelta(g5Definition: definition);
        delta.Add(delta.CaptureAttribute(Entity, SchemaDeploymentEngine.Attribute(field, table.Audit, 1028), default), new Guid(Id));
        Assert.True(Assert.Single(delta.Additions).IsG5WireReference);

        var baseline = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [Entity] = new("Contract", typeof(EntityMetadata).FullName),
            [Collection] = new("Collection", 1),
            [Prior + ".LogicalName"] = Text("new_name"),
            [Prior + ".ColumnNumber"] = new("System.Int32", 33),
            [Prior + MaxLength] = new("System.Int32", 100)
        };
        var observed = new Dictionary<string, Scalar>(baseline, StringComparer.Ordinal)
        {
            [Collection] = new("Collection", 2)
        };
        foreach (var node in original)
            observed.Add(Created + node.Key[Source.Length..], node.Value);
        observed[Created + ".EntityLogicalName"] = Text(Entity);
        observed[Created + ".LogicalName"] = observed[Created + ".SchemaName"] = Text(Column);
        observed[Created + ".MetadataId"] = new("System.Guid", new Guid(Id));
        observed[Created + MaxLength] = new("System.Int32", field.MaxLength);
        observed[Created + ".ColumnNumber"] = new("System.Int32", 34);
        observed[Created + ".DisplayName.LocalizedLabels[lcid:1028].Label"] =
            observed[Created + ".DisplayName.UserLocalizedLabel.Label"] = Text(field.DisplayName);
        return (new Snapshot(baseline), delta, observed);
    }

    /// <summary>辨識指定欄位根及直接隸屬其下的完整原子樹。</summary>
    private static bool AtRoot(string path, string root) => path == root || path.StartsWith(root + ".", StringComparison.Ordinal);

    /// <summary>以原 SDK 投影的型別保存欄名與標籤。</summary>
    private static Scalar Text(string value) => new("System.String", value);

    /// <summary>缺少明確指定的六表證據時由 xUnit 跳過，指定後仍完整驗證原件雜湊與組織身分。</summary>
    public sealed class AnswersArchiveFactAttribute : FactAttribute
    {
        /// <summary>測試執行者只需指定隔離的本機封存路徑。</summary>
        public AnswersArchiveFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ArchiveVariable)))
                Skip = "The exact G4 wire reference archive was not supplied.";
        }
    }
}
