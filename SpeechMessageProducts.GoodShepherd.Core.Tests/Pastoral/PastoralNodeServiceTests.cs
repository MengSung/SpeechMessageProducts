/*
檔案整體說明

目的與定位：驗證 G1-6 牧養節點新增及搬移的領域規則，供日後 Host 儲存流程重用。
所有組織、教會與節點識別均由個別測試建立，未連接 Dataverse 或變更持久化資料。

主要功能與流程：從有效快照注入循環、搬移後的第五層、跨組織或教會、找不到父節點
與重複正式識別。斷言整次操作被拒，原路徑不變。成功案例驗證搬移整棵子樹時保留原
節點識別及歷史路徑，合法的同名新增保留兩列。

使用邊界與維護：測試只持有呼叫端擁有的不可變候選，不操作靜態資料或外部資源。
資料庫版本衝突、授權及異動軌跡由後續 Host 與實機驗證負責。
*/
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Pastoral;

/// <summary>鎖定 G1-6 牧養節點寫入前的教會邊界、拓撲與歷史路徑保護規則。</summary>
public sealed class PastoralNodeServiceTests
{
    /// <summary>搬移中間節點後，子節點保留 ID 並出現在新父鏈，已擷取的歷史路徑保持原值。</summary>
    [Fact]
    public void PastoralNode_Move_PreservesDescendantsAndHistory()
    {
        var oldRoot = new PastoralNode(Guid.NewGuid(), null, "原牧區");
        var newRoot = new PastoralNode(Guid.NewGuid(), null, "新牧區");
        var branch = new PastoralNode(Guid.NewGuid(), oldRoot.Id, "小區");
        var leaf = new PastoralNode(Guid.NewGuid(), branch.Id, "小組");
        var tree = new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { oldRoot, newRoot, branch, leaf });
        var church = new AuthorizedChurch(tree.ChurchId);
        var history = Assert.IsType<PastoralPathSnapshot>(tree.FindPath(leaf.Id));

        var moved = PastoralNodeService.PrepareMove(tree.OrganizationId, church, tree, branch.Id, newRoot.Id);

        var newPath = Assert.IsType<PastoralPathSnapshot>(moved.FindPath(leaf.Id));
        Assert.Equal(new[] { newRoot.Id, branch.Id, leaf.Id }, newPath.Nodes.Select(node => node.Id));
        Assert.Equal(new[] { oldRoot.Id, branch.Id, leaf.Id }, history.Nodes.Select(node => node.Id));
        Assert.Equal(oldRoot.Id, Assert.IsType<PastoralPathSnapshot>(tree.FindPath(leaf.Id)).Nodes[0].Id);
        Assert.Equal(tree.Nodes.Select(node => node.Id), moved.Nodes.Select(node => node.Id));
        Assert.Same(moved, PastoralNodeService.PrepareMove(tree.OrganizationId, church, moved, branch.Id, newRoot.Id));
    }

    /// <summary>把根搬到自己的子節點下，立即拒絕循環並保留既有樹；自我掛接亦拒絕。</summary>
    [Fact]
    public void PastoralNode_Cycle_Rejected()
    {
        var root = new PastoralNode(Guid.NewGuid(), null, "牧區");
        var child = new PastoralNode(Guid.NewGuid(), root.Id, "小區");
        var tree = new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { root, child });
        var church = new AuthorizedChurch(tree.ChurchId);

        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareMove(tree.OrganizationId, church, tree, root.Id, child.Id));
        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareMove(tree.OrganizationId, church, tree, child.Id, child.Id));
        Assert.Equal(root.Id, Assert.IsType<PastoralPathSnapshot>(tree.FindPath(child.Id)).Nodes[0].Id);
    }

    /// <summary>搬移節點本身僅四層但其子節點成為第五層時，整個候選仍須失敗。</summary>
    [Fact]
    public void PastoralNode_DepthOver4_Rejected()
    {
        var first = new PastoralNode(Guid.NewGuid(), null, "甲");
        var second = new PastoralNode(Guid.NewGuid(), first.Id, "乙");
        var third = new PastoralNode(Guid.NewGuid(), second.Id, "丙");
        var branch = new PastoralNode(Guid.NewGuid(), null, "分區");
        var leaf = new PastoralNode(Guid.NewGuid(), branch.Id, "小組");
        var tree = new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { first, second, third, branch, leaf });
        var church = new AuthorizedChurch(tree.ChurchId);

        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareMove(tree.OrganizationId, church, tree, branch.Id, third.Id));
        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareCreate(tree.OrganizationId, church, tree, Guid.NewGuid(), "小組", Guid.NewGuid()));
        Assert.Equal(2, Assert.IsType<PastoralPathSnapshot>(tree.FindPath(leaf.Id)).Nodes.Count);
    }

    /// <summary>同名且正式識別不同的節點可以新增，重複正式識別則拒絕且原快照維持單列。</summary>
    [Fact]
    public void PastoralNode_Create_ValidatesStableIdentity()
    {
        var root = new PastoralNode(Guid.NewGuid(), null, "牧區");
        var tree = new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { root });
        var church = new AuthorizedChurch(tree.ChurchId);
        var id = Guid.NewGuid();

        var created = PastoralNodeService.PrepareCreate(tree.OrganizationId, church, tree, id, "牧區", root.Id);

        Assert.Equal(new[] { root.Id, id }, created.Nodes.Select(node => node.Id));
        Assert.Equal(2, Assert.IsType<PastoralPathSnapshot>(created.FindPath(id)).Nodes.Count);
        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareCreate(tree.OrganizationId, church, tree, root.Id, "其他名稱", null));
        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareCreate(tree.OrganizationId, church, tree, Guid.NewGuid(), new string('甲', 101), null));
        Assert.Same(root, Assert.Single(tree.Nodes));
    }

    /// <summary>候選屬於不同教會或組織時，服務拒絕處理同一正式節點識別。</summary>
    [Fact]
    public void PastoralNode_Edit_RejectsCrossScope()
    {
        var root = new PastoralNode(Guid.NewGuid(), null, "牧區");
        var tree = new PastoralTreeSnapshot(Guid.NewGuid(), Guid.NewGuid(), new[] { root });
        var wrongChurch = new AuthorizedChurch(Guid.NewGuid());

        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareMove(tree.OrganizationId, wrongChurch, tree, root.Id, null));
        Assert.Throws<ArgumentException>(() =>
            PastoralNodeService.PrepareCreate(Guid.NewGuid(), new AuthorizedChurch(tree.ChurchId), tree,
                Guid.NewGuid(), "小組", root.Id));
        Assert.Same(root, Assert.Single(tree.Nodes));
    }
}
