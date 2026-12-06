/*
檔案整體說明
目的與定位：驗 G3-3 會從方案實際內嵌的兩份線 C 公版種子讀回完整資料，不受工作目錄或外部檔案影響。
主要功能與流程：檢查 61 職分、5 個互斥群組、選填說明及正式代碼唯一，並驗兒童老師屬於兩個同時段互斥群組。
使用邊界與維護：只有組件內公開資料與單案純值，資源串流由被測載入器開啟與關閉。無 D365、SQL 或 LINE。
測試不推定已正式建立教會或 61／5 筆線上資料。
*/
using System;
using System.Linq;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Service;

/// <summary>保護完整已核定種子與可重播的穩定職分代碼。</summary>
public sealed class ServiceRoleDefaultsTests
{
    /// <summary>從組件本身讀出每項穩定代碼，保留原 61／5 與共享職分的互斥關係。</summary>
    [Fact]
    public void Service_DefaultsContainExactRolesAndGroups()
    {
        var seed = ServiceRoleDefaults.ReadEmbedded();
        Assert.Equal(61, seed.Roles.Count);
        Assert.Equal(61, seed.Roles.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(5, seed.Groups.Count);
        Assert.Equal(5, seed.Groups.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, seed.Groups.Count(group => group.RoleCodes.Contains("children-teacher", StringComparer.Ordinal)));
        Assert.Contains(seed.Roles, role => role.Code == "choir-conductor" && role.Description.Length == 0);
    }
}
