/*
檔案整體說明
目的與定位：G3-3 管理看板合成資料測試，保護正式名額主鍵及單一教會投影的隔離契約。
主要功能與流程：組成同一班表的兩筆同名職分，交給正式轉換函式後竄改來源，再注入重複主鍵、
異教會、超限、未知狀態與未完整分頁，逐案驗證已交付結果脫離來源、異常結果整批拒絕。
使用邊界與維護：各案僅擁有區域 SDK 純資料，結束即釋放參考，沒有連線、租約、共用快取或背景工作。
合成資料只驗證轉換契約，實機 F8、種子交易、原事件發布與排班讀回由獨立驗收負責。
*/
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>由實際 SDK 投影形狀驗證看板在任何一列不完整時全數拒絕。</summary>
public sealed class D365ServiceAdministrationAuthorityTests
{
    /// <summary>相同職分名稱保留所有正式名額。來源更動不可回寫前次結果，任一錯列須中止新快照。</summary>
    [Fact]
    public void DashboardRejectsIncompleteOrConflictingSourceAndKeepsDetachedRows()
    {
        var scope = new ServiceAdminScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "123");
        var schedule = Guid.NewGuid();
        var role = Guid.NewGuid();
        var first = Slot();
        var second = Slot();
        var rows = new EntityCollection();
        rows.Entities.Add(first);
        rows.Entities.Add(second);
        var result = Read();
        Assert.Equal(2, result.Count);
        second.Id = first.Id;
        Assert.NotEqual(result[0].SlotId, result[1].SlotId);
        Assert.Throws<InvalidOperationException>(() => Read());
        rows.Entities[1] = Slot();
        rows.MoreRecords = true;
        Assert.Throws<InvalidOperationException>(() => Read());
        rows.MoreRecords = false;
        Assert.Throws<InvalidOperationException>(() => Read(1));
        first["new_slotstatus"] = new OptionSetValue(100000007);
        Assert.Throws<InvalidOperationException>(() => Read());
        first["new_slotstatus"] = new OptionSetValue(100000001);
        first["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => Read());

        IReadOnlyList<ServiceDashboardSourceRow> Read(int limit = 2) =>
            D365ServiceAdministrationAuthority.Project(scope, schedule, rows, limit, default);

        Entity Slot() => new("new_serviceslot", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", scope.ChurchId),
            ["new_servicescheduleid"] = new EntityReference("new_serviceschedule", schedule),
            ["new_serviceroleid"] = new EntityReference("new_servicerole", role),
            ["new_slotstatus"] = new OptionSetValue(100000001),
            ["versionnumber"] = 5L,
            ["role.new_tenantid"] = new AliasedValue("new_servicerole", "new_tenantid",
                new EntityReference("account", scope.ChurchId)),
            ["role.new_name"] = new AliasedValue("new_servicerole", "new_name", "司琴")
        };
    }
}
