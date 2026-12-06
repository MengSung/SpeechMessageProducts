/*
檔案整體說明

目的與定位：提供 G1-6 新增及搬移牧養節點的寫入前驗證。管理中心的應用層可從同一
教會的權威快照產生合法候選，並將節點的正式識別保留給會友查詢及報表。

主要功能與流程：核對快照的正式組織及教會與授權範圍一致，新增時保留呼叫端由伺服器
配置的正式主鍵；搬移時只調整目標的父節點。以既有快照建構器驗證整個結果，因此循環、
遺失父節點、重複正式主鍵或任何子節點超過四層都會拒絕候選。舊快照與歷史路徑不變。

使用邊界與維護：Host 負責驗證操作者、權限、最新快照及候選提交的併行版本，並在
成功寫入後才發布及記錄異動。本服務不執行 I/O，也不保存跨請求狀態、租約、取消註冊
或其他資源。失敗時候選由本次呼叫放棄，呼叫端仍持有原快照。
*/
#nullable enable
using System;
using SpeechMessageProducts.GoodShepherd.Core.Settings;

namespace SpeechMessageProducts.GoodShepherd.Core.Pastoral;

/// <summary>以完整教會樹驗證牧養節點異動，供 Host 寫入同一權威版本前呼叫。</summary>
public static class PastoralNodeService
{
    private const int MaximumNodeNameLength = 100;

    /// <summary>新增由伺服器配置正式主鍵的節點，並驗證完整候選。</summary>
    /// <param name="organizationId">伺服器已解析的組織正式識別。</param>
    /// <param name="church">伺服器驗證操作者可管理的教會。</param>
    /// <param name="tree">剛讀取且完成同範圍核對的權威快照。</param>
    /// <param name="nodeId">新記錄配置的正式主鍵，須與後續持久化使用同一值。</param>
    /// <param name="name">預計儲存的節點名稱，長度須符合資料欄位上限。</param>
    /// <param name="parentId">同一教會內的父節點主鍵；空值代表新增為根。</param>
    /// <returns>保留原順序並新增正式節點的已驗證候選。</returns>
    /// <exception cref="ArgumentException">範圍不符、名稱或正式主鍵不合法，或新增後的拓撲無效。</exception>
    public static PastoralTreeSnapshot PrepareCreate(
        Guid organizationId, AuthorizedChurch church, PastoralTreeSnapshot tree, Guid nodeId,
        string name, Guid? parentId)
    {
        RequireScope(organizationId, church, tree);
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaximumNodeNameLength)
            throw new ArgumentException("牧養節點名稱須為 1 至 100 字元。", nameof(name));

        var newNode = new PastoralNode(nodeId, parentId, name);
        var candidate = new PastoralNode[tree.Nodes.Count + 1];
        for (var index = 0; index < tree.Nodes.Count; index++)
            candidate[index] = tree.Nodes[index];
        candidate[candidate.Length - 1] = newNode;
        return new PastoralTreeSnapshot(organizationId, church.Id, candidate);
    }

    /// <summary>搬移一筆既有節點，驗證所有後代的新深度，並保持舊快照可讀。</summary>
    /// <param name="organizationId">伺服器已解析的組織正式識別。</param>
    /// <param name="church">伺服器驗證操作者可管理的教會。</param>
    /// <param name="tree">剛讀取且完成同範圍核對的權威快照。</param>
    /// <param name="nodeId">本教會內要搬移的正式節點主鍵。</param>
    /// <param name="parentId">同一教會內的新父節點主鍵；空值代表搬成根。</param>
    /// <returns>已驗證候選；父節點相同時，返回原快照以便呼叫端跳過寫入。</returns>
    /// <exception cref="ArgumentException">範圍不符、節點不存在、新父節點不合法，或搬移後的拓撲無效。</exception>
    public static PastoralTreeSnapshot PrepareMove(
        Guid organizationId, AuthorizedChurch church, PastoralTreeSnapshot tree, Guid nodeId, Guid? parentId)
    {
        RequireScope(organizationId, church, tree);
        for (var index = 0; index < tree.Nodes.Count; index++)
        {
            var node = tree.Nodes[index];
            if (node.Id != nodeId)
                continue;
            if (node.ParentId == parentId)
                return tree;

            var candidate = new PastoralNode[tree.Nodes.Count];
            for (var position = 0; position < candidate.Length; position++)
                candidate[position] = tree.Nodes[position];
            candidate[index] = new PastoralNode(node.Id, parentId, node.Name);
            return new PastoralTreeSnapshot(organizationId, church.Id, candidate);
        }

        throw new ArgumentException("同教會找不到要搬移的牧養節點。", nameof(nodeId));
    }

    /// <summary>在查看節點前比對已授權教會及正式組織，防止把另一份快照當成異動候選。</summary>
    /// <param name="organizationId">用於比對權威快照的組織識別。</param>
    /// <param name="church">已授權教會。</param>
    /// <param name="tree">呼叫端提供的來源快照。</param>
    private static void RequireScope(Guid organizationId, AuthorizedChurch church, PastoralTreeSnapshot tree)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(church);
        ArgumentNullException.ThrowIfNull(tree);
#else
        if (church is null)
            throw new ArgumentNullException(nameof(church));
        if (tree is null)
            throw new ArgumentNullException(nameof(tree));
#endif
        if (organizationId != tree.OrganizationId || church.Id != tree.ChurchId)
            throw new ArgumentException("牧養樹的組織或教會與授權範圍不相符。", nameof(tree));
    }
}
