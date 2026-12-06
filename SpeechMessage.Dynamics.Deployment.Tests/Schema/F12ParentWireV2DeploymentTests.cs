/*
檔案整體說明
目的與定位：獨立重播 CX-034 的 D365 9.1 已封存 v2 回執，核對暫定傳輸清冊包含五個父 Action 的完整結構。
主要流程：以明示的本機路徑讀取有界取證，驗 JSON 對應的固定雜湊及數值。逐一比較舊清冊和
新輸入輸出，包括版本、GUID 字串、非 GUID 型別、原查閱參照與有條件欄位。
使用邊界與維護：無 D365、文件寫入或 CLI 套用。檔案只讀且結束時同步關閉，僅維持測試內
的暫存純值。注入篡改及超量資料證明來源拒絕，結果只證離線清冊，未提供部署或角色證據。
*/
using System;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Kind = SpeechMessage.Dynamics.Deployment.Schema.F12ParentActionDeployment.ValueKind;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>核對完整 V2 清冊保留原語意且只採認真實已核對的選項。</summary>
public sealed class F12ParentWireV2DeploymentTests
{
    /// <summary>原始回執的單一位元異動、假 JSON、空資料及超過預算都不能生成清冊。</summary>
    [Fact]
    public void Rejects_Unpinned_Or_Oversized_Evidence()
    {
        Assert.Throws<InvalidDataException>(() => F12ParentWireV2Deployment.Replay(ReadOnlyMemory<byte>.Empty));
        Assert.Throws<InvalidDataException>(() => F12ParentWireV2Deployment.Replay("{\"evidenceVersion\":2}"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => F12ParentWireV2Deployment.Replay(new byte[32 * 1024 + 1]));
    }

    /// <summary>用真 v2 原件驗證五個父訊息的所有欄位及執行邊界，原強型別清冊仍通過既有驗證。</summary>
    [F12WireV2EvidenceFact]
    public void Replays_The_Exact_D365_Evidence_Into_The_Full_ReadOnly_Wire_Manifest()
    {
        using var stream = File.OpenRead(Environment.GetEnvironmentVariable("GS2_CX034_OPTIONS_EVIDENCE")!);
        Assert.InRange(stream.Length, 1L, 32L * 1024);
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        var original = F12ParentActionDeployment.Candidate();
        var manifest = F12ParentWireV2Deployment.Replay(data);
        Assert.True(manifest.ReadOnly);
        Assert.False(manifest.IsFunction);
        Assert.Equal("2", manifest.WireVersion);
        Assert.Equal("EBEEB2E48A843402B7D6BAB201B517D7A3063434EDDAE8FE01754F72D7B1BBBE", manifest.SourceSha256);
        Assert.Equal("goodshepherd20", manifest.Organization);
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), manifest.OrganizationId);
        Assert.Equal(0, manifest.BindingType);
        Assert.Equal(0, manifest.AllowedCustomProcessingStepType);
        Assert.Equal(original.Pipeline, manifest.Pipeline);
        Assert.Equal(original.ComponentTables, manifest.ComponentTables);
        Assert.Null(manifest.PluginType);
        Assert.Null(manifest.ExecutePrivilege);
        Assert.Equal(original.Actions.Select(action => action.Name), manifest.Actions.Select(action => action.Name));
        foreach (var action in original.Actions)
        {
            var wire = Assert.Single(manifest.Actions, candidate => candidate.Name == action.Name);
            var expectedVersion = new F12ParentWireV2Deployment.Field("WireVersion", Kind.String, 10, false, ConstantValue: "2");
            Assert.Equal(expectedVersion, Assert.Single(wire.Request, field => field.Name == "WireVersion"));
            Assert.Equal(expectedVersion, Assert.Single(wire.Response, field => field.Name == "WireVersion"));
            Assert.Equal(action.Request.Select(field => (field.Name, field.Kind, Code(field.Kind), field.Kind == Kind.Guid)),
                wire.Request.Where(field => field.Name != "WireVersion")
                    .Select(field => (field.Name, field.LogicalKind, field.WireType, field.CanonicalGuid)));
            Assert.Equal(action.Response.Select(field => (field.Name, field.Kind, Code(field.Kind), field.Kind == Kind.Guid,
                    field.MayBeAbsent, field.ReferenceTarget)),
                wire.Response.Where(field => field.Name != "WireVersion").Select(field =>
                    (field.Name, field.LogicalKind, field.WireType, field.CanonicalGuid, field.MayBeAbsent, field.ReferenceTarget)));
            Assert.DoesNotContain(wire.Request.Concat(wire.Response), field => field.WireType == 12);
            Assert.All(wire.Request, field => Assert.False(field.MayBeAbsent));
            Assert.All(wire.Request, field => Assert.Equal(
                field.Name == "AccountId" && action.Name is "new_F12BeginReservedCleanup" or "new_F12FinishReservedCleanup",
                field.AllowsEmptyGuid));
            Assert.All(wire.Response, field => Assert.False(field.AllowsEmptyGuid));
        }
        var oldReserve = original.Actions[0];
        Assert.Equal(Kind.Guid, Assert.Single(oldReserve.Request, field => field.Name == "ApplicationId").Kind);
        Assert.DoesNotContain(oldReserve.Request, field => field.Name == "WireVersion");
        F12ParentActionDeployment.Validate(original);
        data[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => F12ParentWireV2Deployment.Replay(data));
    }

    /// <summary>獨立列出 9.1 已驗選項作測試期望，Guid 的業務識別在傳輸上使用 String 的值。</summary>
    private static int Code(Kind type) => type switch
    {
        Kind.Boolean => 0, Kind.DateTime => 1, Kind.EntityReference => 5, Kind.Integer => 7, Kind.Guid or Kind.String => 10,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>只在明示提供真原件時重播。一般開發測試仍可執行不需證據的負例。</summary>
    public sealed class F12WireV2EvidenceFactAttribute : FactAttribute
    {
        /// <summary>測試探索期間只判斷環境值，不開檔也不連線。</summary>
        public F12WireV2EvidenceFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_CX034_OPTIONS_EVIDENCE")))
                Skip = "The exact CX-034 v2 capability evidence was not supplied.";
        }
    }
}
