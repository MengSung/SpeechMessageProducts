/*
 * 檔案整體說明
 * 目的與定位：以 goodshepherd20 的完整雙來源唯讀證據重播 G3 非標準查閱欄的新增護欄。
 * 主要流程：驗原件雜湊與組織身分，自三組觀測節錄父欄、名稱衍生欄與雙端關聯。以固定
 * 請求形狀建候選，選用合成舊欄序號及集合基準，再與實際完整新子樹逐值比較。
 * 使用邊界與維護：檔案由測試同步借用，串流與 JSON 在返回前關閉，不讀 SDK、秘密或業務資料。
 * 所有字典屬該案，有明確上限。改動衍生長度、cascade 或既有欄時，必須保留原拒絕。
 * 實機之完整表基準、正式寫入回應及發布仍需獨立確認。這些測試不會呼叫 D365 或建立背景工作。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;

namespace SpeechMessage.Dynamics.Deployment.Tests.Ui;

/// <summary>用同複本的已驗參照保護有界名稱衍生規則及完整關聯的前送預期。</summary>
public sealed class G3LookupWireReplayTests
{
    private const string EvidenceVariable = "GS2_G3_LOOKUP_REFERENCE";
    private const string EvidenceHash = "0FD4704A0D0D764FA71559AED086ABC6F3A312A52B3AD1D03F7AAF580EA24ACE";

    /// <summary>
    /// 既有 list／approval 與本計畫建立的自訂表均重播完整父欄、衍生欄和雙端關聯。
    /// 固定名稱、正式 ID、前欄序號和標籤。注入錯長度、關聯或既有欄漂移並要求精確拒絕。
    /// </summary>
    [G3LookupEvidenceTheory]
    [InlineData("new_bulletin", "new_audiencelistid", "list", "指定小組", false, "baseline")]
    [InlineData("new_memberdraft", "new_approvalid", "new_approval", "簽核", false, "baseline")]
    [InlineData("new_carelog", "new_caretaskid", "new_caretask", "關懷任務", true, "baseline")]
    [InlineData("new_carelog", "new_caretaskid", "new_caretask", "關懷任務", true, "length")]
    [InlineData("new_carelog", "new_caretaskid", "new_caretask", "關懷任務", true, "cascade")]
    [InlineData("new_carelog", "new_caretaskid", "new_caretask", "關懷任務", true, "old-column")]
    public void RebuildsOneExactNameAndBothRelationshipEnds(string source, string name, string target,
        string label, bool required, string fault)
    {
        var path = Environment.GetEnvironmentVariable(EvidenceVariable)!;
        UiMetadataBaselineFile.VerifySha256(path, EvidenceHash, default);
        using var stream = File.OpenRead(path);
        using var input = JsonDocument.Parse(stream);
        var evidence = input.RootElement;
        Assert.Equal("goodshepherd20", evidence.GetProperty("organization").GetString());
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), evidence.GetProperty("organizationId").GetGuid());
        Assert.True(evidence.GetProperty("publishedAndUnpublishedEquivalent").GetBoolean());
        var observed = BaselineNodeReplayProbe.RestoreScalars(evidence.GetProperty("values"));
        var attributeRoot = Root(observed, source, "Attributes", ".LogicalName", name);
        var childRoot = Root(observed, source, "Attributes", ".LogicalName", name + "name");
        var relationName = "new_" + source + "_" + name;
        var sourceRelation = Root(observed, source, "ManyToOneRelationships", ".SchemaName", relationName);
        var targetRelation = Root(observed, target, "OneToManyRelationships", ".SchemaName", relationName);
        var sourceColumn = (int)observed[attributeRoot + ".ColumnNumber"].Value!;
        var primaryName = (string)observed[target + ".PrimaryNameAttribute"].Value!;
        var targetNameRoot = Root(observed, target, "Attributes", ".LogicalName", primaryName);
        var nameLength = (int)observed[targetNameRoot + ".MaxLength"].Value!;
        const string priorColumn = "00000001-1000-1000-1000-000000000001";
        var oldColumn = source + ".Attributes[id:" + priorColumn + "].ColumnNumber";
        var before = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [source] = observed[source],
            [target] = observed[target],
            [source + ".Attributes"] = new("Collection", 1),
            [source + ".ManyToOneRelationships"] = new("Collection", 0),
            [target + ".OneToManyRelationships"] = new("Collection", 0),
            [oldColumn] = new("System.Int32", sourceColumn - 1)
        };
        var actual = new Dictionary<string, Scalar>(before, StringComparer.Ordinal)
        {
            [source + ".Attributes"] = new("Collection", 3),
            [source + ".ManyToOneRelationships"] = new("Collection", 1),
            [target + ".OneToManyRelationships"] = new("Collection", 1)
        };
        foreach (var root in new[] { attributeRoot, childRoot, sourceRelation, targetRelation })
            foreach (var node in observed.Where(node => node.Key == root || node.Key.StartsWith(root + ".", StringComparison.Ordinal)))
                actual.Add(node.Key, node.Value);

        var field = new SchemaField
        {
            LogicalName = name, DisplayName = label, Type = "lookup", Target = target, CascadeMerge = "NoCascade",
            Required = required, Phase = G3ProductPhase.Number
        };
        var phase = new SchemaDefinition
        {
            PhaseScope = G3ProductPhase.Option,
            Entities =
            [
                new SchemaEntity { LogicalName = source, IsNew = true, Audit = true, Fields = [field] },
                new SchemaEntity { LogicalName = target, IsNew = true, PrimaryName = primaryName,
                    Fields = [new SchemaField { LogicalName = primaryName, Type = "string", MaxLength = nameLength }] }
            ]
        };
        var relation = new OneToManyRelationshipMetadata
        {
            SchemaName = relationName, ReferencedEntity = target, ReferencedAttribute = target + "id",
            ReferencingEntity = source,
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = CascadeType.Restrict, Assign = CascadeType.NoCascade, Merge = CascadeType.NoCascade,
                Reparent = CascadeType.NoCascade, Share = CascadeType.NoCascade, Unshare = CascadeType.NoCascade
            }
        };
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: phase);
        var lookup = (LookupAttributeMetadata)BaselineNodeReplayProbe.Candidate(field, audit: true, language: 1028);
        var captured = delta.CapturePlannedLookup(source, lookup, relation, default);
        delta.AddLookup(captured, (Guid)observed[attributeRoot + ".MetadataId"].Value!, (Guid)observed[sourceRelation + ".MetadataId"].Value!);
        if (fault == "length")
        {
            actual[childRoot + ".MaxLength"] = new("System.Int32", nameLength + 1);
            Assert.Throws<InvalidDataException>(() =>
                BaselineNodeReplayProbe.Expected(new(before), delta, actual, unpublished: true, default));
            return;
        }

        if (fault == "old-column") actual[oldColumn] = new("System.Int32", sourceColumn - 2);
        if (fault == "cascade") actual[sourceRelation + ".CascadeConfiguration.Delete"] = new("Microsoft.Xrm.Sdk.Metadata.CascadeType", 0L);
        var expected = BaselineNodeReplayProbe.Expected(new(before), delta, actual, unpublished: true, default);
        var differences = BaselineNodeReplayProbe.Compare(expected, actual, default);
        if (fault == "baseline") Assert.Empty(differences);
        else Assert.Equal(fault == "old-column" ? oldColumn : sourceRelation + ".CascadeConfiguration.Delete", Assert.Single(differences).Path);
    }

    /// <summary>本批已發布 list 主欄的長度必須等於完整參照；無基準及不同長度都先於寫入拒絕。</summary>
    [Theory]
    [InlineData(300, true)]
    [InlineData(128, false)]
    [InlineData(null, false)]
    public void RequiresObservedTargetPrimaryLengthBeforeFirstWrite(int? length, bool allow)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var plan = new SchemaPlan { Operations = [new("CreateLookup", "new_calendarevent", "new_audiencelistid", Guid.Empty)] };
        var snapshot = length is null ? null : new SchemaSnapshot
        {
            Entities = [new(Guid.NewGuid(), "list", "listid", "listname", "UserOwned", true, true, false,
                [new SchemaFieldState(Guid.NewGuid(), "listname", "string", length, "ApplicationRequired",
                    false, [], "", "", [], false)], [])]
        };
        if (allow) G3ProductPhase.RequireContinuationWriteEvidence(plan, definition, snapshot);
        else Assert.Throws<InvalidDataException>(() => G3ProductPhase.RequireContinuationWriteEvidence(plan, definition, snapshot));
    }

    /// <summary>以已知表、集合、穩定名稱取得唯一正式根，缺項或重複均明確失敗。</summary>
    private static string Root(IReadOnlyDictionary<string, Scalar> observed, string table, string collection,
        string suffix, string logicalName) => observed.Single(node =>
        node.Key.StartsWith(table + "." + collection + "[id:", StringComparison.Ordinal) &&
        node.Key.EndsWith(suffix, StringComparison.Ordinal) && Equals(node.Value.Value, logicalName)).Key[..^suffix.Length];

    /// <summary>外部證據僅在明確指定本機原檔時讀取；缺原件時不改用合成值冒充正式參照。</summary>
    public sealed class G3LookupEvidenceTheoryAttribute : TheoryAttribute
    {
        /// <summary>開關不接受組織或 SDK 參數，也不將原檔路徑放入報告。</summary>
        public G3LookupEvidenceTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EvidenceVariable)))
                Skip = "The exact G3 lookup wire evidence was not supplied.";
        }
    }
}
