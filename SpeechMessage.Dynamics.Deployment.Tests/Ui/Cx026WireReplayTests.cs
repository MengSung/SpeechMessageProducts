/*
檔案整體說明
目的與定位：重播 CX-026 四欄一鍵首次套用後的服務端純值，修復發布前護欄拒絕正確欄序號的回歸。
主要流程：讀取保有原基線雜湊的精簡樣本，由正式 phase 定義與寫前 SDK 工廠重建核定增量，
再把同一次讀回的正式欄、鍵與關聯 ID 綁進完整比較。測試注入跳號、未核准舊欄異動、Lookup 與衍生欄錯誤。
使用邊界與維護：固定本機測試樣本，JsonDocument 隨案釋放，沒有 SDK 連線、交易、發布或共用可變狀態。
本檔保護精確形狀；節錄無法取代完整組織的實機前後核對，測試通過不提供發布授權。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;

namespace SpeechMessage.Dynamics.Deployment.Tests.Ui;

/// <summary>證明依原 plan 順序補值時，只能重建四個核定新欄、固定名稱衍生欄、關聯兩端與新鍵。</summary>
public sealed class Cx026WireReplayTests
{
    private const string Invite = "new_memberinvite";
    private const string Channel = "new_linechannel";
    private const string Contact = "contact";
    private const string ChannelColumn = "new_channelid";

    /// <summary>正向採實機 SDK 節錄；每一負向只改一項，確認既有表與核定新增都保持完整精確。</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("skip-column")]
    [InlineData("derived-column")]
    [InlineData("old-audit")]
    [InlineData("relationship-cascade")]
    public void RebuildsOnlyTheApprovedWireDelta(string fault)
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        using var sample = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repository,
            "SpeechMessage.Dynamics.Deployment.Tests", "Fixtures", "gs2-cx026-wire-replay.json")));
        var original = BaselineNodeReplayProbe.RestoreScalars(sample.RootElement.GetProperty("baseline"));
        var actual = new Dictionary<string, Scalar>(
            BaselineNodeReplayProbe.RestoreScalars(sample.RootElement.GetProperty("actual")), StringComparer.Ordinal);
        var definition = G1BindingInvitePhase.Extend(G1SecondBatch.ExtendTrialStage(SchemaFiles.LoadG1SecondBatch(repository)));
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g1BindingInvite: true);
        AddAttribute(Contact, "new_gs2linebindingkey");
        AddAttribute(Invite, "new_redeemoperationid");
        AddAttribute(Invite, "new_redeemersubjectdigest");
        var lookup = (LookupAttributeMetadata)MakeAttribute(Invite, ChannelColumn);
        var relationship = new OneToManyRelationshipMetadata
        {
            SchemaName = "new_new_memberinvite_new_channelid",
            ReferencedEntity = Channel, ReferencedAttribute = Channel + "id", ReferencingEntity = Invite,
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = CascadeType.Restrict, Assign = CascadeType.NoCascade, Merge = CascadeType.NoCascade,
                Reparent = CascadeType.NoCascade, Share = CascadeType.NoCascade, Unshare = CascadeType.NoCascade
            }
        };
        var relationRoot = Root(Invite, "ManyToOneRelationships", ".SchemaName", relationship.SchemaName);
        delta.AddLookup(delta.CapturePlannedLookup(Invite, lookup, relationship, CancellationToken.None),
            Id(Root(Invite, "Attributes", ".LogicalName", ChannelColumn)), Id(relationRoot));
        const string keyName = "new_ak_gs2linebinding";
        var key = new EntityKeyMetadata { SchemaName = keyName, DisplayName = new Label(keyName, 1028), KeyAttributes = ["new_gs2linebindingkey"] };
        delta.AddKey(delta.CaptureKey(Contact, key, CancellationToken.None), Id(Root(Contact, "Keys", ".LogicalName", keyName)));
        var baseline = new UiMetadataPublicationGuard.Snapshot(original);
        switch (fault)
        {
            case "skip-column": actual[Root(Invite, "Attributes", ".LogicalName", "new_redeemoperationid") + ".ColumnNumber"] = new("System.Int32", 57); break;
            case "derived-column": actual[Root(Invite, "Attributes", ".LogicalName", "new_channelidname") + ".MaxLength"] = new("System.Int32", 160); break;
            case "old-audit":
                var oldAudit = original.Keys.First(path => path.StartsWith(Contact + ".", StringComparison.Ordinal) &&
                    path.EndsWith(".IsAuditEnabled.Value", StringComparison.Ordinal));
                actual[oldAudit] = new("System.Boolean", !(bool)actual[oldAudit].Value!);
                break;
            case "relationship-cascade": actual[relationRoot + ".CascadeConfiguration.Delete"] = new("Microsoft.Xrm.Sdk.Metadata.CascadeType", 1L); break;
        }
        if (fault is "skip-column" or "derived-column")
            Assert.Throws<InvalidDataException>(() => Expected());
        else
        {
            var differences = BaselineNodeReplayProbe.Compare(Expected(), actual, CancellationToken.None);
            if (fault == "none") Assert.Empty(differences);
            else Assert.EndsWith(fault == "old-audit" ? ".IsAuditEnabled.Value" : ".CascadeConfiguration.Delete",
                Assert.Single(differences).Path, StringComparison.Ordinal);
        }

        // 只以原計畫的實體／欄型建立寫前候選。寫後純值只用來綁伺服器正式的識別或做相等對照。
        AttributeMetadata MakeAttribute(string name, string column)
        {
            var owner = definition.Entities.Single(table => table.LogicalName == name);
            return BaselineNodeReplayProbe.Candidate(owner.Fields.Single(field => field.LogicalName == column),
                owner.IsNew && owner.Audit, 1028);
        }

        void AddAttribute(string name, string column) => delta.Add(
            delta.CaptureAttribute(name, MakeAttribute(name, column), CancellationToken.None),
            Id(Root(name, "Attributes", ".LogicalName", column)));

        string Root(string owner, string collection, string suffix, string value) =>
            actual.Single(pair => pair.Key.StartsWith(owner + "." + collection + "[id:", StringComparison.Ordinal) &&
                pair.Key.EndsWith(suffix, StringComparison.Ordinal) && Equals(pair.Value.Value, value)).Key[..^suffix.Length];

        Guid Id(string root) => (Guid)actual[root + ".MetadataId"].Value!;

        IReadOnlyDictionary<string, Scalar> Expected() =>
            BaselineNodeReplayProbe.Expected(baseline, delta, actual, true, CancellationToken.None);
    }
}
