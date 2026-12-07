/*
檔案整體說明
目的與定位：驗證 G4 用量快照的必填 DateOnly 欄位能按正式計畫重播完整中繼資料。
主要功能與流程：由已查驗雜湊的 G3 原件擷取封鎖起日的 99 個原始節點。該原件的工作與已發布
封存位元組相同。將表欄名稱與標籤改為 G4 清冊值，依該清冊合成未啟用稽核的目標值，並用固定
前欄序號同時檢查工作及已發布的預期。G3 原件本身啟用稽核，合成結果只用於離線驗證。
使用邊界與維護：本測試只讀取執行者明確指定的本機原件，串流與 JSON 由當次案例同步關閉。
檔案與純值副本不跨案例保存，測試不建立 SDK 連線、背景工作或業務資料。
驗證方式：兩個來源須完整比對日期行為、格式、必填與稽核。另注入既有欄修改、額外節點及伺服器
旗標漂移，確認既有基準與新欄的任一差異皆拒絕。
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

/// <summary>以已核對的 G3 日期節點與 G4 清冊驗證快照日期的完整離線發布比對。</summary>
public sealed class G4DateOnlyWireReplayTests
{
    private const string ArchiveVariable = "GS2_G4_DATEONLY_REFERENCE";
    private const string ArchiveHash = "2E7B117AE4D5A4FD4C4E26A479D200FE8D519D2811E8045E8B63E27BEC51BAC4";
    private const string Entity = "new_platformquotasnapshot";
    private const string Column = "new_snapshotdate";
    private const string Collection = Entity + ".Attributes";
    private const string Id = "58b47917-6ef1-f111-8cd3-00155d007916";
    private const string Source = "new_blockeddate.Attributes[id:" + Id + "]";
    private const string Created = Collection + "[id:" + Id + "]";
    private const string Prior = Collection + "[id:844afda0-d72c-4746-8cae-91fed7a2c022]";
    private const string Audit = ".IsAuditEnabled.Value";
    private const string Required = ".RequiredLevel.Value";
    private const string Format = ".Format";
    private const string Behavior = ".DateTimeBehavior.Value";
    private const string RequiredType = "Microsoft.Xrm.Sdk.Metadata.AttributeRequiredLevel";
    private const string FormatType = "Microsoft.Xrm.Sdk.Metadata.DateTimeFormat";

    /// <summary>在同一案例只讀取大型原件一次，重播兩來源並逐案確認日期欄及原欄漂移被拒絕。</summary>
    [DateArchiveFact]
    public void ReplaysExactDateOnlyAndRejectsWireDrift()
    {
        var (before, delta, actual) = CaptureReplay();
        (string Path, Scalar Changed)[] faults =
        [
            (Created + Audit, new("System.Boolean", true)),
            (Created + Required, new(RequiredType, 0L)),
            (Created + Format, new(FormatType, 1L)),
            (Created + Behavior, Text("UserLocal")),
            (Created + ".IsSearchable", new("System.Boolean", true)),
            (Created + ".UnexpectedFlag", new("System.Boolean", true)),
            (Prior + ".MaxLength", new("System.Int32", 101))
        ];

        foreach (var working in new[] { false, true })
        {
            var expected = BaselineNodeReplayProbe.Expected(before, delta, actual, working, default);
            Assert.Empty(BaselineNodeReplayProbe.Compare(expected, actual, default));
            Assert.Equal(99, expected.Keys.Count(key => AtRoot(key, Created)));
            Assert.Equal(new Scalar("System.Boolean", false), expected[Created + Audit]);
            Assert.Equal(new Scalar(RequiredType, 2L), expected[Created + Required]);
            Assert.Equal(new Scalar(FormatType, 0L), expected[Created + Format]);
            Assert.Equal(Text("DateOnly"), expected[Created + Behavior]);

            foreach (var (key, changed) in faults)
            {
                Assert.NotEqual(actual.GetValueOrDefault(key), changed);
                var drifted = new Dictionary<string, Scalar>(actual, StringComparer.Ordinal) { [key] = changed };
                var exception = Record.Exception(() =>
                {
                    var rebuilt = BaselineNodeReplayProbe.Expected(before, delta, drifted, working, default);
                    Assert.Equal(key, Assert.Single(BaselineNodeReplayProbe.Compare(rebuilt, drifted, default)).Path);
                });
                if (exception is not null) Assert.IsType<InvalidDataException>(exception);
            }
        }
    }

    /// <summary>以核定 G4 定義產生候選，只在回放投影置換身分、標籤及由清冊獨立決定的稽核值。</summary>
    private static (Snapshot Before, SchemaDelta Delta, Dictionary<string, Scalar> Actual) CaptureReplay()
    {
        var path = Environment.GetEnvironmentVariable(ArchiveVariable) ??
            throw new InvalidOperationException("Set GS2_G4_DATEONLY_REFERENCE to a pinned G3 DateOnly archive.");
        using var stream = File.OpenRead(path);
        Assert.Equal(ArchiveHash, Convert.ToHexString(SHA256.HashData(stream)));
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);

        var root = document.RootElement;
        var metadata = root.GetProperty("metadata");
        Assert.Equal("goodshepherd20", metadata.GetProperty("organization").GetString());
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), metadata.GetProperty("organizationId").GetGuid());
        Assert.Equal("9.1.49.13", metadata.GetProperty("version").GetString());
        var nodes = root.GetProperty("wire").EnumerateObject().Where(node => AtRoot(node.Name, Source))
            .ToDictionary(node => node.Name, node => node.Value, StringComparer.Ordinal);
        var original = BaselineNodeReplayProbe.RestoreScalars(JsonSerializer.SerializeToElement(nodes));
        Assert.Equal(99, original.Count);
        Assert.Equal(Text("new_startdate"), original[Source + ".LogicalName"]);
        Assert.Equal(new Scalar("System.Boolean", true), original[Source + Audit]);
        Assert.Equal(new Scalar(RequiredType, 2L), original[Source + Required]);
        Assert.Equal(new Scalar(FormatType, 0L), original[Source + Format]);
        Assert.Equal(Text("DateOnly"), original[Source + Behavior]);

        var definition = SchemaFiles.LoadG4PlatformPhase(DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var table = definition.Entities.Single(item => item.LogicalName == Entity);
        var field = table.Fields.Single(item => item.LogicalName == Column);
        Assert.True(table.IsNew);
        Assert.False(table.Audit);
        Assert.False(field.RequiresAudit);
        Assert.True(field.Required);
        Assert.Equal("DateOnly", field.Format);
        Assert.Equal("DateOnly", field.Behavior);
        var delta = new SchemaDelta(g4Definition: definition);
        delta.Add(delta.CaptureAttribute(Entity, SchemaDeploymentEngine.Attribute(field, table.Audit, 1028), default), new Guid(Id));
        Assert.True(Assert.Single(delta.Additions).IsG4WireReference);

        var baseline = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [Entity] = new("Contract", "Microsoft.Xrm.Sdk.Metadata.EntityMetadata"),
            [Collection] = new("Collection", 1),
            [Prior + ".LogicalName"] = Text("new_name"),
            [Prior + ".ColumnNumber"] = new("System.Int32", 33),
            [Prior + ".MaxLength"] = new("System.Int32", 100)
        };
        var observed = new Dictionary<string, Scalar>(baseline, StringComparer.Ordinal)
        {
            [Collection] = new("Collection", 2)
        };
        foreach (var node in original)
            observed.Add(Created + node.Key[Source.Length..], node.Value);
        observed[Created + ".EntityLogicalName"] = Text(Entity);
        observed[Created + ".LogicalName"] = observed[Created + ".SchemaName"] = Text(Column);
        observed[Created + ".DisplayName.LocalizedLabels[lcid:1028].Label"] =
            observed[Created + ".DisplayName.UserLocalizedLabel.Label"] = Text(field.DisplayName);
        // 原件的 true 保留於證據，目標的 false 由上述 G4 清冊斷言獨立決定。
        observed[Created + Audit] = new("System.Boolean", false);
        return (new Snapshot(baseline), delta, observed);
    }

    /// <summary>只辨識完整欄位根及點號下的資料成員。</summary>
    private static bool AtRoot(string path, string root) => path == root || path.StartsWith(root + ".", StringComparison.Ordinal);

    /// <summary>保留 SDK 投影中明確的字串型別。</summary>
    private static Scalar Text(string value) => new("System.String", value);

    /// <summary>啟用重播時僅接受指定的本機原件，工作或已發布副本可分別提供。</summary>
    public sealed class DateArchiveFactAttribute : FactAttribute
    {
        /// <summary>未配置獨立的 DateOnly 原件時標記為略過，資料來源由本測試的雜湊守門。</summary>
        public DateArchiveFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ArchiveVariable)))
                Skip = "The exact G3 DateOnly archive was not supplied.";
        }
    }
}
