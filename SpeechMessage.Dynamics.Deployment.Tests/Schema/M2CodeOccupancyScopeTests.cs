/*
檔案整體說明
目的與定位：保護 M2 與 L2 現況代碼預檢的唯讀範圍。案例只用合成快照與查詢字串。
主要流程：逐段驗證核定代碼全集及單一條件，注入非核定組織、未建完的鍵及多欄鍵。
使用邊界與維護：無服務、網路或跨案例狀態。測試驗的是查詢形狀與核身，不宣稱知道代碼歷史。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以兩種固定區段證明不排除既有占用者，並要求核定複本的正式唯一鍵。</summary>
public sealed class M2CodeOccupancyScopeTests
{
    /// <summary>逐一核對全部核定代碼與聚合欄，確保無產品、狀態或測試旗標過濾隱藏碰撞。</summary>
    [Theory]
    [InlineData(true, 1, 49)]
    [InlineData(false, 50, 20)]
    public void Fetch_OnlyCountsTheExactCodeRange(bool isM2, int first, int size)
    {
        var root = XElement.Parse(M2CodeOccupancyTests.BuildFetch(isM2));
        Assert.Equal("true", root.Attribute("aggregate")?.Value);
        var entity = Assert.Single(root.Elements("entity"));
        Assert.Equal("account", entity.Attribute("name")?.Value);
        var projection = Assert.Single(entity.Elements("attribute"));
        Assert.Equal("accountid", projection.Attribute("name")?.Value);
        Assert.Equal("count", projection.Attribute("aggregate")?.Value);
        Assert.Empty(entity.Elements("link-entity"));
        var condition = Assert.Single(entity.Descendants("condition"));
        Assert.Equal("new_tenantcode", condition.Attribute("attribute")?.Value);
        Assert.Equal("in", condition.Attribute("operator")?.Value);
        Assert.Equal(Enumerable.Range(first, size).Select(value => "g" + value.ToString("D3", CultureInfo.InvariantCulture)),
            condition.Elements("value").Select(value => value.Value));
    }

    /// <summary>只允許按正式代碼單欄鍵進行盤點。鍵 Pending、換欄、換複本或短欄均須在查詢之前拒絕。</summary>
    [Theory]
    [InlineData("exact")]
    [InlineData("foreign-org")]
    [InlineData("foreign-id")]
    [InlineData("pending-key")]
    [InlineData("multiple-columns")]
    [InlineData("short-code")]
    public void AccountKey_RejectsIncompleteOrWrongOrganization(string scenario)
    {
        var id = Guid.NewGuid();
        var field = new SchemaFieldState(Guid.NewGuid(), "new_tenantcode", "string", scenario == "short-code" ? 3 : 16,
            "None", false, [], "", "", [], false);
        var key = new SchemaKeyState(id, "new_ak_tenant", scenario == "multiple-columns" ? ["new_tenantcode", "statecode"] : ["new_tenantcode"],
            scenario == "pending-key" ? "Pending" : "Active");
        var account = new SchemaEntityState(Guid.NewGuid(), "account", "accountid", "name", "UserOwned", true, true, false, [field], [key]);
        var snapshot = new SchemaSnapshot
        {
            Organization = scenario == "foreign-org" ? "construction" : "goodshepherd20",
            OrganizationId = scenario == "foreign-id" ? Guid.NewGuid() : new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Entities = [account]
        };
        if (scenario == "exact") Assert.Equal(id, M2CodeOccupancyTests.RequireAccountCodeKey(snapshot));
        else Assert.Throws<InvalidDataException>(() => M2CodeOccupancyTests.RequireAccountCodeKey(snapshot));
    }
}
