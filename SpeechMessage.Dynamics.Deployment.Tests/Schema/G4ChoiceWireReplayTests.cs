/*
檔案整體說明
目的與定位：保護 G4 平台帳期狀態六值局部選項欄的完整中繼資料比對契約。
主要功能與流程：查驗六表雙來源封存的雜湊、組織與版本，擷取已啟用稽核的匯入類型父欄及其原始虛擬名稱欄，
依帳期清冊換入表欄名稱與繁中標籤，建立含前欄序號及正式回應 ID 的合成發布基準。透過正式發布守門的純值
路徑檢查工作與已發布來源，逐節點確認完整父子資料，並逐案注入選項錯值、標籤、版本、預設、序號與稽核漂移。
使用邊界與維護：測試僅接收執行者明確指定且雜湊吻合的本機封存。唯讀串流、文件及純值副本歸該測試案例，
同步比對後關閉，沒有跨案例快取、SDK 連線或背景工作。合成基準與改名資料只驗證離線契約，實機結果由目標讀回證明。
驗證方式：無差異時父欄 269 與子欄 80 個節點均完整保留，任一指定差異在至少一個來源成立時必須拒絕。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using SchemaDelta = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.SchemaDelta;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以核定六表封存的已稽核參照重播帳期狀態及衍生虛擬欄，不觸及測試組織。</summary>
public sealed class G4ChoiceWireReplayTests
{
    private const string ArchiveVariable = "GS2_G4_WIRE_REFERENCE";
    private const string ArchiveHash = "8E013D530672BD634D14E570A32E873AECDACAA33F74121A894B4241685A89DB";
    private static readonly string[] ReferenceEntities = new[] { "new_channelslot", "new_importjob", "new_linechannel", "new_menuset", "new_slotrequest", "new_verse" };
    private const string Entity = "new_billingperiod";
    private const string Field = "new_periodstatus";
    private const string Collection = Entity + ".Attributes";
    private const string ParentId = "ebf5fbd5-b2ef-f111-8cd2-00155d007916";
    private const string ChildId = "5df269df-85fd-4764-ae49-d4f6ab7b40d5";
    private const string SourceCollection = "new_importjob.Attributes";
    private const string SourceParent = SourceCollection + "[id:" + ParentId + "]";
    private const string SourceChild = SourceCollection + "[id:" + ChildId + "]";
    private const string Parent = Collection + "[id:" + ParentId + "]";
    private const string Child = Collection + "[id:" + ChildId + "]";
    private const string FinalOption = Parent + ".OptionSet.Options[option:100000005]";

    /// <summary>兩來源完整驗回 269 個父節點、80 個子節點及各自固定稽核與序號。</summary>
    [ArchiveTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplaysAuditedSixValueChoiceAndItsDerivedName(bool working)
    {
        var (baseline, delta, observed) = CreateReplay();
        var expected = RequireExactReplay(baseline, delta, observed, working);

        Assert.Equal(269, expected.Keys.Count(path => IsInTree(path, Parent)));
        Assert.Equal(80, expected.Keys.Count(path => IsInTree(path, Child)));
        Assert.Equal(new Scalar("System.Boolean", true), expected[Parent + ".IsAuditEnabled.Value"]);
        Assert.Equal(new Scalar("System.Boolean", false), expected[Child + ".IsAuditEnabled.Value"]);
        Assert.Equal(new Scalar("System.Int32", 34), expected[Parent + ".ColumnNumber"]);
        Assert.Equal(new Scalar("System.Int32", 35), expected[Child + ".ColumnNumber"]);
    }

    /// <summary>確認未修改的對照可完整重播後，再逐案驗證正式比較拒絕同一節點的注入差異。</summary>
    [ArchiveTheory]
    [InlineData("option-label")]
    [InlineData("option-value")]
    [InlineData("attribute-version")]
    [InlineData("option-set-version")]
    [InlineData("default")]
    [InlineData("column-index")]
    [InlineData("parent-audit")]
    [InlineData("child-audit")]
    [InlineData("child-index")]
    [InlineData("child-version")]
    [InlineData("child-parent")]
    public void RejectsDriftInSixValueChoiceOrItsDerivedName(string fault)
    {
        var (baseline, delta, observed) = CreateReplay();
        _ = RequireExactReplay(baseline, delta, observed, working: false);
        _ = RequireExactReplay(baseline, delta, observed, working: true);

        (string path, Scalar replacement) = fault switch
        {
            "option-label" => (FinalOption + ".Label.UserLocalizedLabel.Label", Text("合成錯誤標籤")),
            "option-value" => (FinalOption + ".Value", new("System.Int32", 100000006)),
            "attribute-version" => (Parent + ".IntroducedVersion", Text("1.0")),
            "option-set-version" => (Parent + ".OptionSet.IntroducedVersion", Text("1.0")),
            "default" => (Parent + ".DefaultFormValue", new("System.Int32", -1)),
            "column-index" => (Parent + ".ColumnNumber", new("System.Int32", 36)),
            "parent-audit" => (Parent + ".IsAuditEnabled.Value", new("System.Boolean", false)),
            "child-audit" => (Child + ".IsAuditEnabled.Value", new("System.Boolean", true)),
            "child-index" => (Child + ".ColumnNumber", new("System.Int32", 37)),
            "child-version" => (Child + ".IntroducedVersion", Text("1.0")),
            "child-parent" => (Child + ".AttributeOf", Text("new_invoicestatus")),
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.NotEqual(observed[path], replacement);
        observed[path] = replacement;

        Assert.Throws<InvalidDataException>(() => RequireExactReplay(baseline, delta, observed, working: false));
        Assert.Throws<InvalidDataException>(() => RequireExactReplay(baseline, delta, observed, working: true));
    }

    /// <summary>光讀封存投影不構成新增許可，以真 G4 欄位候選與正式父 ID 建立當次合成增量。</summary>
    private static (Snapshot Baseline, SchemaDelta Delta, Dictionary<string, Scalar> Observed) CreateReplay()
    {
        var path = Environment.GetEnvironmentVariable(ArchiveVariable) ??
            throw new InvalidOperationException("Set GS2_G4_WIRE_REFERENCE to the pinned local archive.");
        using var stream = File.OpenRead(path);
        Assert.Equal(ArchiveHash, Convert.ToHexString(SHA256.HashData(stream)));
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);
        var evidence = document.RootElement;
        Assert.Equal(1, evidence.GetProperty("formatVersion").GetInt32());
        Assert.Equal("goodshepherd20", evidence.GetProperty("organization").GetString());
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), evidence.GetProperty("organizationId").GetGuid());
        Assert.Equal("9.1.49.13", evidence.GetProperty("serverVersion").GetString());
        Assert.True(evidence.GetProperty("publishedAndUnpublishedEquivalent").GetBoolean());
        Assert.Equal(ReferenceEntities,
            evidence.GetProperty("entities").EnumerateArray().Select(value => value.GetString()).ToArray());

        var archivedNodes = evidence.GetProperty("values").EnumerateObject()
            .Where(node => IsInTree(node.Name, SourceParent) || IsInTree(node.Name, SourceChild))
            .ToDictionary(node => node.Name, node => node.Value, StringComparer.Ordinal);
        var archive = BaselineNodeReplayProbe.RestoreScalars(JsonSerializer.SerializeToElement(archivedNodes));
        Assert.Equal(Text("new_importtype"), archive[SourceParent + ".LogicalName"]);
        Assert.Equal(Text("new_importtype"), archive[SourceChild + ".AttributeOf"]);
        Assert.Equal(new Scalar("System.Boolean", true), archive[SourceParent + ".IsAuditEnabled.Value"]);
        Assert.Equal(new Scalar("System.Boolean", false), archive[SourceChild + ".IsAuditEnabled.Value"]);

        var definition = SchemaFiles.LoadG4PlatformPhase(DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var table = definition.Entities.Single(item => item.LogicalName == Entity);
        var field = table.Fields.Single(item => item.LogicalName == Field);
        Assert.True(table.Audit);
        Assert.Equal(6, field.Options.Count);
        var delta = new SchemaDelta(g4Definition: definition);
        delta.Add(delta.CaptureAttribute(Entity, SchemaDeploymentEngine.Attribute(field, table.Audit, 1028), default), new Guid(ParentId));
        Assert.True(Assert.Single(delta.Additions).IsG4WireReference);

        const string prior = Collection + "[id:844afda0-d72c-4746-8cae-91fed7a2c022]";
        var before = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [Entity] = new("Contract", "Microsoft.Xrm.Sdk.Metadata.EntityMetadata"),
            [Collection] = new("Collection", 1),
            [prior + ".LogicalName"] = Text("new_name"),
            [prior + ".ColumnNumber"] = new("System.Int32", 33)
        };
        var observed = new Dictionary<string, Scalar>(before, StringComparer.Ordinal) { [Collection] = new("Collection", 3) };
        foreach (var node in archive)
        {
            var (oldRoot, newRoot) = IsInTree(node.Key, SourceParent) ? (SourceParent, Parent) : (SourceChild, Child);
            observed.Add(newRoot + node.Key[oldRoot.Length..], node.Value);
        }

        observed[Parent + ".EntityLogicalName"] = observed[Child + ".EntityLogicalName"] = Text(Entity);
        observed[Parent + ".LogicalName"] = observed[Parent + ".SchemaName"] = observed[Child + ".AttributeOf"] = Text(Field);
        observed[Parent + ".OptionSet.Name"] = Text(Entity + "_" + Field);
        observed[Child + ".LogicalName"] = Text(Field + "name");
        observed[Child + ".SchemaName"] = Text(Field + "Name");
        RebindLabel(observed, Parent + ".DisplayName", field.DisplayName);
        RebindLabel(observed, Parent + ".OptionSet.DisplayName", field.DisplayName);
        foreach (var option in field.Options)
            RebindLabel(observed, FormattableString.Invariant($"{Parent}.OptionSet.Options[option:{option.Value}].Label"), option.Label);
        return (new Snapshot(before), delta, observed);
    }

    /// <summary>以正式純值補齊路徑取得預期，再執行全量比對，輸出不包含封存正文。</summary>
    private static IReadOnlyDictionary<string, Scalar> RequireExactReplay(Snapshot baseline, SchemaDelta delta,
        Dictionary<string, Scalar> observed, bool working)
    {
        var expected = BaselineNodeReplayProbe.Expected(baseline, delta, observed, working, default);
        if (BaselineNodeReplayProbe.Compare(expected, observed, default).Count != 0)
            throw new InvalidDataException("The G4 choice projection differs from the exact expected values.");
        return expected;
    }

    /// <summary>只換入已核定的繁中標籤文字，保留封存原有的本地化識別與型別。</summary>
    private static void RebindLabel(Dictionary<string, Scalar> observed, string path, string label) =>
        observed[path + ".LocalizedLabels[lcid:1028].Label"] = observed[path + ".UserLocalizedLabel.Label"] = Text(label);

    /// <summary>用完整根路徑定位父或子樹，避免前綴近似的另一欄混入。</summary>
    private static bool IsInTree(string path, string root) => path == root || path.StartsWith(root + ".", StringComparison.Ordinal);

    /// <summary>原始投影的字串節點保留精確型別。</summary>
    private static Scalar Text(string value) => new("System.String", value);

    /// <summary>只在執行者明確提供六表原件時重播，可單獨選取此測試類別驗證封存。</summary>
    public sealed class ArchiveTheoryAttribute : TheoryAttribute
    {
        /// <summary>未指定原件時由 xUnit 略過，已指定時必須經位元組與組織檢查。</summary>
        public ArchiveTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ArchiveVariable)))
                Skip = "The exact G4 six-table wire archive was not supplied.";
        }
    }
}
