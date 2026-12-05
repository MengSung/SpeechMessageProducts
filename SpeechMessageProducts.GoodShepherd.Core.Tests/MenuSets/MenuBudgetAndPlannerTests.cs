/*
檔案整體說明

目的與定位：驗證 G1-4 宮格預算與候選發布規則，使用純 Core 規則及合成模板資料；
不建立 Web Host、LINE client、D365 SDK、F4 排程器或外部連線。

主要功能與流程：以系統保留、Channel 已使用宮格、換版暫存、單教會上限及候選模板列組成
操作區域候選。測試注入滿額、超過單教會上限、相同角色、重複穩定 ID、空 ID 與合法同名
不同 ID，斷言在任何發布呼叫前拒絕非法候選並保留合法分離列。

保護契約與故障注入：`MenuBudget_Exceeded_FailClosed` 注入超出設定預算的申請數；候選測試
直接注入重複角色、重複 ID、空 ID 與同名不同 ID。決定性斷言為固定拒絕例外、候選筆數與
各自穩定識別，不以顯示名稱合併資料，也不將離線規則測試當成 LINE 容量或 D365 實機證據。

使用邊界與維護：所有輸入為測試方法內的純值；每個測試沒有共享可變 owner、背景工作、
計時器或連線，無需外部清理。若新增有生命週期的依賴，必須由測試明確擁有並排空／Dispose。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.MenuSets;

/// <summary>驗證宮格候選的預算、穩定身份與發布前拒絕規則。</summary>
public sealed class MenuBudgetAndPlannerTests
{
    /// <summary>Channel 預算含系統保留、現有教會宮格和換版暫存；超額候選必須整組拒絕。</summary>
    [Fact]
    public void MenuBudget_Exceeded_FailClosed()
    {
        var budget = new MenuBudgetSnapshot(
            channelLimit: 1000,
            configuredChannelBudget: 272,
            perChurchLimit: 12,
            systemReservedMenus: 20,
            activeTenantMenus: 240,
            swapTemporaryMenus: 12,
            requestedMenus: 1);

        Assert.Throws<InvalidOperationException>(() => MenuBudget.EnsureCanAllocate(budget));
    }

    /// <summary>操作後超過單教會設定上限時，即使 Channel 尚有空間也不可發布。</summary>
    [Fact]
    public void MenuBudget_ChurchLimitExceeded_FailClosed()
    {
        var budget = new MenuBudgetSnapshot(1000, 272, 12, 20, 100, 0, 1, currentChurchMenus: 12);

        Assert.Throws<InvalidOperationException>(() => MenuBudget.EnsureCanAllocate(budget));
    }

    /// <summary>單教會容量由受信任設定提供，使用設定值計算目前量與本次申請量。</summary>
    [Fact]
    public void MenuBudget_ConfiguredChurchLimitControlsAllocation()
    {
        var budget = new MenuBudgetSnapshot(1000, 272, 13, 20, 100, 0, 1, currentChurchMenus: 12);

        MenuBudget.EnsureCanAllocate(budget);
    }

    /// <summary>候選含相同角色時須在交給建立或發布端前拒絕。</summary>
    [Fact]
    public void MenuSet_DuplicateRoleInCandidate_FailsBeforePublish()
    {
        var entries = new[]
        {
            Entry(MenuRole.Member, "一般服務", "member-a"),
            Entry(MenuRole.Member, "第二份一般服務", "member-b")
        };

        Assert.Throws<InvalidOperationException>(() => MenuSetPlanner.BuildCandidate(
            Guid.NewGuid(), Guid.NewGuid(), entries, 12));
    }

    /// <summary>重複穩定模板識別即為資料衝突，不得靠角色名稱或順序覆蓋。</summary>
    [Fact]
    public void MenuSet_DuplicateStableIdInCandidate_FailsBeforePublish()
    {
        var stableId = Guid.NewGuid();
        var entries = new[]
        {
            Entry(MenuRole.Member, "一般服務", "member-a", stableId),
            Entry(MenuRole.StaffAdministration, "行政管理", "staff-admin", stableId)
        };

        Assert.Throws<InvalidOperationException>(() => MenuSetPlanner.BuildCandidate(
            Guid.NewGuid(), Guid.NewGuid(), entries, 12));
    }

    /// <summary>相同顯示名稱的不同穩定模板列均保留，發布候選依正式識別排序且筆數不變。</summary>
    [Fact]
    public void MenuSet_SameDisplayNameDifferentStableIds_PreservesBoth()
    {
        var memberId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var staffId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var candidate = MenuSetPlanner.BuildCandidate(Guid.NewGuid(), Guid.NewGuid(), new[]
        {
            Entry(MenuRole.Member, "服務", "member-a", memberId),
            Entry(MenuRole.StaffAdministration, "服務", "staff-a", staffId)
        }, 12);

        Assert.Equal(2, candidate.Entries.Count);
        Assert.Equal(new[] { memberId, staffId }, candidate.Entries.Select(entry => entry.TemplateId));
        Assert.All(candidate.Entries, entry => Assert.Equal("服務", entry.DisplayName));
    }

    /// <summary>模板輸入不得缺少穩定識別，也不得接受空白 alias 或顯示名稱。</summary>
    [Fact]
    public void MenuSet_InvalidCandidateRow_FailsBeforePublish()
    {
        Assert.Throws<ArgumentException>(() => Entry(MenuRole.Member, "一般服務", "member-a", Guid.Empty));
    }

    /// <summary>超長 lazy 輸入只讀取設定上限加一列便拒絕，不會先完整 materialize 非受控集合。</summary>
    [Fact]
    public void MenuSet_OversizedEnumerable_IsReadOnlyToConfiguredLimitPlusOne()
    {
        var enumerated = 0;
        IEnumerable<MenuSetTemplateEntry> Entries()
        {
            for (var index = 0; index < 1000; index++)
            {
                enumerated++;
                var role = (MenuRole)((index % 12) + 1);
                yield return Entry(role, "模板", "menu-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Guid.NewGuid());
            }
        }

        Assert.Throws<InvalidOperationException>(() => MenuSetPlanner.BuildCandidate(
            Guid.NewGuid(), Guid.NewGuid(), Entries(), 12));
        Assert.Equal(13, enumerated);
    }

    /// <summary>Channel 已有他教會的同名 alias 時，必須於任何 LINE 建置或更新之前拒絕。</summary>
    [Fact]
    public void Alias_ConflictWithOtherTenant_FailClosed()
    {
        var channelId = Guid.NewGuid();
        var churchA = Guid.NewGuid();
        var churchB = Guid.NewGuid();
        var alias = MenuAliasNaming.BuildChurchAlias("g201", MenuAliasRole.StaffMemberService);
        var candidate = MenuSetPlanner.BuildCandidate(channelId, churchA, new[]
        {
            Entry(MenuRole.StaffMemberService, "會友服務", alias)
        }, 12);
        var existing = new[]
        {
            new MenuAliasBinding(channelId, churchB, alias, "richmenu-existing")
        };

        Assert.Throws<InvalidOperationException>(() => MenuAliasNaming.EnsureAvailable(candidate, existing));
    }

    /// <summary>alias 只能標準化 tenantCode，大小寫、空白與尾綴輸入不作隱式清洗或截字。</summary>
    [Theory]
    [InlineData("G201")]
    [InlineData("g 201")]
    [InlineData("g201-with-a-tenant-code-longer-than-twenty")]
    public void Alias_InvalidTenantCode_IsRejected(string tenantCode)
    {
        Assert.Throws<ArgumentException>(() =>
            MenuAliasNaming.BuildChurchAlias(tenantCode, MenuAliasRole.StaffMemberService));
    }

    /// <summary>Channel 是 alias 唯一性範圍；不同 Channel 的同文字 alias 不構成跨租戶衝突。</summary>
    [Fact]
    public void Alias_SameNameDifferentChannel_IsIndependent()
    {
        var channelA = Guid.NewGuid();
        var channelB = Guid.NewGuid();
        var churchA = Guid.NewGuid();
        var alias = MenuAliasNaming.BuildChurchAlias("g201", MenuAliasRole.StaffMemberService);
        var candidate = MenuSetPlanner.BuildCandidate(channelA, churchA, new[]
        {
            Entry(MenuRole.StaffMemberService, "會友服務", alias)
        }, 12);
        var existing = new[]
        {
            new MenuAliasBinding(channelB, Guid.NewGuid(), alias, "richmenu-other-channel")
        };

        MenuAliasNaming.EnsureAvailable(candidate, existing);
    }

    private static MenuSetTemplateEntry Entry(MenuRole role, string name, string alias, Guid? id = null) =>
        new MenuSetTemplateEntry(id ?? Guid.NewGuid(), role, name, alias);
}
