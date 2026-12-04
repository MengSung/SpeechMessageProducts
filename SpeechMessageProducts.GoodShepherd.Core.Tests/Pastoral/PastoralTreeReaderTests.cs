/*
檔案整體說明

目的與定位：驗證牧養樹讀取器及回報所用路徑快照的離線產品契約。節點由測試直接提供
合成正式識別，不連接 D365、LINE 或啟動背景工作。

主要功能與流程：以同名不同 ID 的節點驗證完整發布及根到子路徑，嘗試跨組織與跨教會
讀取。另以二節點循環、第五層、找不到父節點及重複 GUID 注入錯誤，斷言候選整體失敗。

使用邊界與維護：所有清單由各測試方法獨立建立與持有。讀取完成均由測試等待，資料
快照無可清理的外部資源。實機歸屬、權限與搬移持久化由後續 G1-6 測試負責。
*/
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Pastoral;

/// <summary>驗證讀取隔離、穩定節點識別及拓撲錯誤不得部分發布的行為。</summary>
public sealed class PastoralTreeReaderTests
{
    /// <summary>以同名節點試讀兩個正確路徑，同時證明錯誤組織或教會取不到資料。</summary>
    [Fact]
    public async Task PastoralTree_PreservesIdentityAndRejectsOtherScopes()
    {
        var root = new PastoralNode(Guid.NewGuid(), null, "牧區");
        var left = new PastoralNode(Guid.NewGuid(), root.Id, "小組");
        var right = new PastoralNode(Guid.NewGuid(), root.Id, "小組");
        var rows = new[] { right, left, root };
        var tree = new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), rows);
        var reader = new InMemoryPastoralTreeReader(tree);
        rows[0] = root;

        var reads = await Task.WhenAll(
            Task.Run(() => reader.ReadAsync(tree.OrganizationId, tree.ChurchId, CancellationToken.None)),
            Task.Run(() => reader.ReadAsync(Guid.NewGuid(), tree.ChurchId, CancellationToken.None)),
            Task.Run(() => reader.ReadAsync(tree.OrganizationId, Guid.NewGuid(), CancellationToken.None)));

        var view = Assert.IsType<PastoralTreeSnapshot>(reads[0]);
        Assert.Equal(new[] { right.Id, left.Id, root.Id }, view.Nodes.Select(node => node.Id));
        var leftPath = Assert.IsType<PastoralPathSnapshot>(view.FindPath(left.Id));
        var rightPath = Assert.IsType<PastoralPathSnapshot>(view.FindPath(right.Id));
        Assert.Equal(new[] { root.Id, left.Id }, leftPath.Nodes.Select(node => node.Id));
        Assert.Equal(new[] { root.Id, right.Id }, rightPath.Nodes.Select(node => node.Id));
        Assert.Collection(rightPath.Nodes, node => Assert.Equal("牧區", node.Name), node => Assert.Equal("小組", node.Name));
        Assert.Equal(tree.ChurchId, rightPath.ChurchId);
        Assert.Equal(tree.OrganizationId, rightPath.OrganizationId);
        Assert.Null(view.FindPath(Guid.NewGuid()));
        Assert.Null(reads[1]);
        Assert.Null(reads[2]);
    }

    /// <summary>注入互為父節點的候選，整樹必須拒絕發布。</summary>
    [Fact]
    public void PastoralNode_Cycle_Rejected()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var nodes = new[] { new PastoralNode(first, second, "甲"), new PastoralNode(second, first, "乙") };
        Assert.Throws<ArgumentException>(() => new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), nodes));
    }

    /// <summary>驗證四層路徑可讀；掛入第五層時候選整體拒絕。</summary>
    [Fact]
    public void PastoralNode_DepthOver4_Rejected()
    {
        var first = new PastoralNode(Guid.NewGuid(), null, "甲");
        var second = new PastoralNode(Guid.NewGuid(), first.Id, "乙");
        var third = new PastoralNode(Guid.NewGuid(), second.Id, "丙");
        var fourth = new PastoralNode(Guid.NewGuid(), third.Id, "丁");
        var fifth = new PastoralNode(Guid.NewGuid(), fourth.Id, "戊");

        var valid = new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { first, second, third, fourth });
        Assert.Equal(4, Assert.IsType<PastoralPathSnapshot>(valid.FindPath(fourth.Id)).Nodes.Count);
        Assert.Throws<ArgumentException>(() =>
            new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { first, second, third, fourth, fifth }));
    }

    /// <summary>以重複正式 ID 與遺失父節點驗證失敗不會被覆蓋或提升為根節點。</summary>
    [Fact]
    public void PastoralTree_DuplicateIdentityAndMissingParent_Rejected()
    {
        var root = new PastoralNode(Guid.NewGuid(), null, "甲");
        Assert.Throws<ArgumentException>(() => new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { root, root }));
        var orphan = new PastoralNode(Guid.NewGuid(), Guid.NewGuid(), "乙");
        Assert.Throws<ArgumentException>(() => new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { root, orphan }));
    }
}
