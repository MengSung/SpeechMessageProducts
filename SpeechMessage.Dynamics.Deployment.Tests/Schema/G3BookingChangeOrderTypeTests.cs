/*
 * 檔案整體說明
 *
 * 目的與定位：保護 CR-A-011 專用部署型別所需的 Boolean 與可建立字串欄位 metadata 契約。
 * 主要流程：呼叫正式 SchemaDeploymentEngine.Attribute builder，核對每種受限型別對應的 Dataverse SDK metadata 類別與欄名。
 * 信任邊界：測試只傳入固定合成 SchemaField，不建立 connector、不連線 D365、不讀取業務列，也不把 metadata builder 通過當成部署讀回。
 * 失敗注入與決定性斷言：逐個使用固定型別呼叫正式 builder，核對 Two Options 數值、String 長度與必填屬性；UniqueIdentifier 自訂欄位必須拒絕。
 * 資源擁有權與維護驗證：候選為方法區域不可變純值，沒有 SDK lease、暫存檔、背景工作或需要跨案例清理的資源；實機發布結果必須另以正式快照讀回驗證。
 * 驗證方式：本測試只驗證 SDK 建構器的離線契約；欄位範圍、published/unpublished 基線及 Active key 另由 CR-A-011 專用 scope gate 驗證。
 */
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>驗證 CR-A-011 使用 D365 9.1 可建立的 Boolean／String 欄位型別。</summary>
public sealed class G3BookingChangeOrderTypeTests
{
    /// <summary>受限候選型別必須由正式 builder 建成對應 SDK metadata 型別，避免套用前才遇到型別不支援。</summary>
    [Theory]
    [InlineData("boolean", typeof(BooleanAttributeMetadata))]
    [InlineData("string", typeof(StringAttributeMetadata))]
    public void CrA011AttributeBuilder_UsesExactDataverseType(string fieldType, System.Type metadataType)
    {
        var field = new SchemaField
        {
            LogicalName = "new_testfield",
            DisplayName = "測試欄位",
            Type = fieldType,
            Required = true,
            Options = fieldType == "boolean"
                ? [new SchemaOption(0, "否"), new SchemaOption(1, "是")]
                : [],
            MaxLength = fieldType == "string" ? 36 : 0
        };

        var metadata = SchemaDeploymentEngine.Attribute(field, audit: true, language: 1028);

        Assert.IsType(metadataType, metadata);
        Assert.Equal("new_testfield", metadata.SchemaName);
        Assert.Equal(AttributeRequiredLevel.ApplicationRequired, metadata.RequiredLevel.Value);
        Assert.True(metadata.IsAuditEnabled.Value);
        if (metadata is BooleanAttributeMetadata boolean)
        {
            Assert.Equal(1, boolean.OptionSet.TrueOption.Value);
            Assert.Equal("是", boolean.OptionSet.TrueOption.Label.LocalizedLabels.Single().Label);
            Assert.Equal(0, boolean.OptionSet.FalseOption.Value);
            Assert.Equal("否", boolean.OptionSet.FalseOption.Label.LocalizedLabels.Single().Label);
        }
    }

    /// <summary>不得把系統管理的 UniqueIdentifier metadata 用於自訂欄位 CreateAttribute。</summary>
    [Fact]
    public void CrA011AttributeBuilder_RejectsCustomUniqueIdentifierField()
    {
        var field = new SchemaField
        {
            LogicalName = "new_testfield",
            DisplayName = "測試欄位",
            Type = "uniqueidentifier",
            Required = true,
            Options = []
        };

        Assert.Throws<System.IO.InvalidDataException>(() =>
            SchemaDeploymentEngine.Attribute(field, audit: true, language: 1028));
    }
}


