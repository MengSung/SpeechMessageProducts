/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 CR-A-012 的業務版次及附件識別欄符合 D365 9.1 on-premises 可建立的 String metadata。
 * 主要流程：載入固定差勤 schema、執行專用 scope gate，並經正式 metadata builder 將版次及規範化 GUID 欄轉成 ApplicationRequired string。
 * 故障注入與斷言：固定候選須同時滿足欄名、型別、長度與 RequiredLevel；BigInt、UniqueIdentifier 或長度漂移必須被拒絕。
 * 資源與隔離：只讀 repo schema 並建立 operation-local metadata 物件，不連線 D365／SQL、不寫檔、不建立背景工作或跨測試可變狀態。
 * 驗證限制：此測試證明線 C 部署候選型別，不證明 D365 Published readback、版次序列化 adapter 或交易可執行性。
 */
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>防止 CR-A-012 將 D365 9.1 on-premises 不能建立的 BigInt 或 UniqueIdentifier 自訂欄送入部署計畫。</summary>
public sealed class G3LeaveVersionCompatibilityTests
{
    /// <summary>兩個 Int64 業務版本由呼叫端序列化為 19 位補零十進位字串，schema 必須使用相同寬度的必填字串欄。</summary>
    [Fact]
    public void CrA012_VersionFieldsUseRequiredNineteenCharacterStrings()
    {
        var definition = SchemaFiles.LoadCrA012LeaveTransaction(DeploymentCli.FindRepositoryRoot());
        G3LeaveChangeOrder.RequireScope(definition);

        AssertVersionField("new_leaverequest", "new_businessversion");
        AssertVersionField("new_leavef9receipt", "new_requestversion");
        AssertStringField("new_leaveattachment", "new_attachmentid", 36);

        void AssertVersionField(string entityName, string fieldName)
        {
            var field = definition.Entities.Single(entity => entity.LogicalName == entityName)
                .Fields.Single(item => item.LogicalName == fieldName);
            var metadata = SchemaDeploymentEngine.Attribute(field, audit: true, language: 1028);

            Assert.Equal("string", field.Type);
            Assert.Equal(19, field.MaxLength);
            Assert.True(field.Required);
            Assert.IsType<StringAttributeMetadata>(metadata);
            Assert.Equal(19, Assert.IsType<StringAttributeMetadata>(metadata).MaxLength);
            Assert.Equal(AttributeRequiredLevel.ApplicationRequired, metadata.RequiredLevel.Value);
        }

        void AssertStringField(string entityName, string fieldName, int expectedLength)
        {
            var field = definition.Entities.Single(entity => entity.LogicalName == entityName)
                .Fields.Single(item => item.LogicalName == fieldName);
            var metadata = SchemaDeploymentEngine.Attribute(field, audit: true, language: 1028);

            Assert.Equal("string", field.Type);
            Assert.Equal(expectedLength, field.MaxLength);
            Assert.True(field.Required);
            Assert.IsType<StringAttributeMetadata>(metadata);
            Assert.Equal(expectedLength, Assert.IsType<StringAttributeMetadata>(metadata).MaxLength);
            Assert.Equal(AttributeRequiredLevel.ApplicationRequired, metadata.RequiredLevel.Value);
        }
    }

    /// <summary>舊 BigInt 候選必須在離線 scope gate 被拒絕，避免再次將 9.1 on-premises 不支援的欄位送入 SDK apply。</summary>
    [Fact]
    public void CrA012_RejectsInternalOnlyBigIntVersionCandidate()
    {
        var definition = SchemaFiles.LoadCrA012LeaveTransaction(DeploymentCli.FindRepositoryRoot());
        var entities = definition.Entities.Select(entity => entity.LogicalName == "new_leaverequest"
            ? entity with
            {
                Fields = entity.Fields.Select(field => field.LogicalName == "new_businessversion"
                    ? field with { Type = "bigint" }
                    : field).ToArray()
            }
            : entity).ToArray();

        Assert.Throws<System.IO.InvalidDataException>(() =>
        {
            G3LeaveChangeOrder.RequireScope(definition with { Entities = entities });
        });
    }

    /// <summary>舊附件欄型在官方可建立的欄型集合外，必須於 scope gate 拒絕且不得產生部署候選。</summary>
    [Fact]
    public void CrA012_RejectsCustomUniqueIdentifierAttachmentCandidate()
    {
        var definition = SchemaFiles.LoadCrA012LeaveTransaction(DeploymentCli.FindRepositoryRoot());
        var entities = definition.Entities.Select(entity => entity.LogicalName == "new_leaveattachment"
            ? entity with
            {
                Fields = entity.Fields.Select(field => field.LogicalName == "new_attachmentid"
                    ? field with { Type = "uniqueidentifier", MaxLength = 0 }
                    : field).ToArray()
            }
            : entity).ToArray();

        Assert.Throws<System.IO.InvalidDataException>(() =>
        {
            G3LeaveChangeOrder.RequireScope(definition with { Entities = entities });
        });
    }
}
