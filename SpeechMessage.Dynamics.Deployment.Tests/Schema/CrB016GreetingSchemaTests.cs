/*
檔案整體說明

目的與定位：守護好牧人 G2-4 的 CR-B-016 只新增契約，讓祝福作業在跨日對帳時仍能從年度紀錄定位原教會的預約日額度。
主要流程：以正式清冊載入器讀取版控候選，用部署工具的 SDK 欄位工廠建立記憶體內的中繼資料，核對原操作鍵、日額度鍵與必填層級。
故障與驗證：以變更單及線 B 能力檢查的固定值比對，偵測舊候選漏存預約日、誤用日期行為、日額度鍵更名或欄序錯置等回歸。
資源擁有權與隔離：各案例僅在呼叫期間持有本機清冊和合成欄位，檔案由載入器讀畢關閉，不建立租約或背景工作。
已發布鍵狀態、既有年度鍵、角色權限與跨表交易仍須另行讀回或實測。
*/
using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>
/// 逐表驗證祝福派送與每日額度的新增範圍，防止其他變更單或既有年度鍵混入本輪部署。
/// 兩份日期須以相同 SDK 行為保存，讓未知結果可沿原事件與原日期查回。
/// </summary>
public sealed class CrB016GreetingSchemaTests
{
    private static readonly string[] DailyKey = ["new_tenantid", "new_localdate"];

    /// <summary>由版本庫讀入每案獨立的定義，讓正式解析器和只新增範圍驗證先攔截非法清冊。</summary>
    private static SchemaDefinition Load() =>
        SchemaFiles.LoadChangeOrder(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema", "cr-b-016.schema.json"));

    /// <summary>
    /// 固定核准測試組織及兩表的新增欄鍵。只新增派送原操作鍵，排除重建年度鍵或修改既有發送時間欄的可能。
    /// 日額度以教會及原預約日的有序欄組識別，選項值與繁中標籤逐對核實。
    /// </summary>
    [Fact]
    public void ChangeOrder_OnlyExtendsAnnualLogAndCreatesDailyCap()
    {
        var definition = Load();
        Assert.Equal("CR-B-016", definition.ChangeOrderId);
        Assert.Equal("G2-4", definition.WorkPackage);
        Assert.Equal("goodshepherd20", definition.Organization);
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), definition.OrganizationId);
        Assert.Equal(2, definition.Entities.Count);
        Assert.All(definition.Entities, table =>
        {
            Assert.Equal("UserOwned", table.OwnershipType);
            Assert.True(table.Audit);
            Assert.True(table.OptimisticConcurrency);
            Assert.Equal("new_name", table.PrimaryName);
            Assert.All(table.Fields, field => Assert.Equal(definition.ActivePhase, field.Phase));
        });

        var log = definition.Entities.Single(table => table.LogicalName == "new_greetinglog");
        Assert.False(log.IsNew);
        Assert.Equal(4, log.Fields.Count);
        Assert.All(log.Fields, field => Assert.True(field.RequiresAudit));
        var delivery = Assert.Single(log.Keys);
        Assert.Equal("new_ak_greetinglog_deliveryoperation", delivery.LogicalName);
        Assert.Equal("new_deliveryoperationid", Assert.Single(delivery.Attributes));
        var state = log.Fields.Single(field => field.LogicalName == "new_deliverystate");
        Assert.Equal("choice", state.Type);
        Assert.Equal(new[]
        {
            new SchemaOption(100000000, "待送"),
            new SchemaOption(100000001, "已受理"),
            new SchemaOption(100000002, "受理前拒絕"),
            new SchemaOption(100000003, "已撤權"),
            new SchemaOption(100000004, "已略過")
        }, state.Options);

        var cap = definition.Entities.Single(table => table.LogicalName == "new_greetingdailycap");
        Assert.True(cap.IsNew);
        Assert.Equal(7, cap.Fields.Count);
        var tenant = cap.Fields.Single(field => field.LogicalName == "new_tenantid");
        Assert.Equal("lookup", tenant.Type);
        Assert.Equal("account", tenant.Target);
        Assert.Equal("Cascade", tenant.CascadeMerge);
        var daily = Assert.Single(cap.Keys);
        Assert.Equal("new_ak_greetingdailycap", daily.LogicalName);
        Assert.Equal(DailyKey, daily.Attributes);
    }

    /// <summary>模擬年度欄清冊漏掉稽核或已發布結果為關閉，分別在載入與讀回時拒絕。</summary>
    [Fact]
    public void AnnualFields_RequireAuditOnCreationAndReadback()
    {
        var definition = Load();
        var log = definition.Entities.Single(entity => !entity.IsNew);
        var field = log.Fields.Single(item => item.LogicalName == "new_deliveryoperationid");
        var fields = log.Fields.Select(item => item == field ? item with { RequiresAudit = false } : item).ToArray();
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with
        {
            Entities = [log with { Fields = fields }, definition.Entities.Single(entity => entity.IsNew)]
        }));
        var state = new SchemaFieldState(Guid.NewGuid(), field.LogicalName, field.Type, 36, "ApplicationRequired",
            false, [], field.Behavior, field.Format, [], false, false);
        Assert.False(SchemaPlanner.Matches(field, state, false));
        Assert.True(SchemaPlanner.Matches(field, state with { Audit = true }, false));
    }

    /// <summary>同一結構換成別張原單或另一組織時，不能取得祝福預約日格式的例外。</summary>
    [Fact]
    public void ReservationFormat_RejectsDifferentOrderOrOrganization()
    {
        var definition = Load();
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with { ChangeOrderId = "CR-B-009" }));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with { Organization = "association" }));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with { OrganizationId = Guid.NewGuid() }));
    }

    /// <summary>
    /// 核對部署工具送往 SDK 的兩個日期與各欄稽核、必填設定，避免把 UserLocal DateOnly 降為含時間的格式。
    /// 只有每日上限可留空，原操作識別及政策版本分別須能容納標準 GUID 與固定十九位十進位數。
    /// </summary>
    [Theory]
    [InlineData("new_greetinglog")]
    [InlineData("new_greetingdailycap")]
    public void SdkFields_PreserveReservationDateAndRequiredLevels(string logicalName)
    {
        var table = Load().Entities.Single(entity => entity.LogicalName == logicalName);
        var attributes = table.Fields.ToDictionary(field => field.LogicalName,
            field => SchemaDeploymentEngine.Attribute(field, table.IsNew && table.Audit, 1028), StringComparer.Ordinal);
        foreach (var (name, attribute) in attributes)
        {
            var required = name == "new_maximumcount" ? AttributeRequiredLevel.None : AttributeRequiredLevel.ApplicationRequired;
            Assert.Equal(required, attribute.RequiredLevel.Value);
            Assert.True(attribute.IsAuditEnabled.Value);
        }

        var date = Assert.IsType<DateTimeAttributeMetadata>(attributes["new_localdate"]);
        Assert.Equal("UserLocal", date.DateTimeBehavior.Value);
        Assert.Equal(DateTimeFormat.DateOnly, date.Format);
        Assert.Equal(19, Assert.IsType<StringAttributeMetadata>(attributes["new_policyversion"]).MaxLength);
        if (table.IsNew)
        {
            Assert.Equal(100, Assert.IsType<StringAttributeMetadata>(attributes["new_name"]).MaxLength);
            Assert.IsType<IntegerAttributeMetadata>(attributes["new_reservedcount"]);
            Assert.IsType<IntegerAttributeMetadata>(attributes["new_acceptedcount"]);
            Assert.IsType<IntegerAttributeMetadata>(attributes["new_maximumcount"]);
        }
        else
        {
            Assert.Equal(36, Assert.IsType<StringAttributeMetadata>(attributes["new_deliveryoperationid"]).MaxLength);
            Assert.False(Assert.IsType<PicklistAttributeMetadata>(attributes["new_deliverystate"]).OptionSet.IsGlobal);
        }
    }
}
