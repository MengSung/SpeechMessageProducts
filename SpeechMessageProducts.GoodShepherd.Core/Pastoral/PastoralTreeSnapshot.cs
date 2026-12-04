/*
檔案整體說明

目的與定位：把 G1-6 牧養節點候選投影成不可變樹，為 UI 和報表提供完整清單與正式
節點路徑。節點名稱可以相同，正式 GUID 則是每列及父子關係的唯一識別。

主要功能與流程：先建立正式識別索引，驗證每條父鏈最長四層且必須終止於根。任何
重複識別、缺父節點、循環或超過四層均拒絕整份候選。讀取路徑只走已驗證的索引。

使用邊界與維護：候選清單必須先由來源查核皆屬同一組織及教會，並套用所需用途授權。
快照複製清單但保留不可變節點值，之後可安全併行讀取。索引與清單只由快照持有，
最大生命期取決於消費端對快照的引用，不加入全域快取或持有 I/O 及背景資源。
*/
#nullable enable
using System;
using System.Collections.Generic;

namespace SpeechMessageProducts.GoodShepherd.Core.Pastoral;

/// <summary>牧養樹的一筆正式節點資料，使用穩定 ID 表示父子關係及報表路徑。</summary>
public sealed class PastoralNode
{
    /// <summary>由來源提供且不能為空的牧養節點正式識別。</summary>
    public Guid Id { get; }

    /// <summary>同一教會內父節點的正式識別；只有根節點為空值。</summary>
    public Guid? ParentId { get; }

    /// <summary>讀取當下的節點名稱；可與其他正式節點的名稱相同。</summary>
    public string Name { get; }

    /// <summary>建立不可變節點，拓撲及父節點教會歸屬由整樹驗證。</summary>
    /// <param name="id">非空的來源正式識別。</param>
    /// <param name="parentId">可選的父節點正式識別。</param>
    /// <param name="name">由來源投影的非空節點名稱。</param>
    public PastoralNode(Guid id, Guid? parentId, string name)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("缺少牧養節點識別。", nameof(id));
        if (parentId == Guid.Empty)
            throw new ArgumentException("缺少父節點識別。", nameof(parentId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("缺少牧養節點名稱。", nameof(name));
        Id = id;
        ParentId = parentId;
        Name = name;
    }
}

/// <summary>已整體驗證的單教會牧養節點快照，保留來源顯示順序與正式識別。</summary>
public sealed class PastoralTreeSnapshot
{
    private const int MaximumDepth = 4;
    private readonly Dictionary<Guid, PastoralNode> _nodesById;

    /// <summary>牧養樹來源的正式組織識別。</summary>
    public Guid OrganizationId { get; }

    /// <summary>牧養樹所屬教會的正式 account 識別。</summary>
    public Guid ChurchId { get; }

    /// <summary>經整體驗證並依來源順序保留所有正式節點的唯讀清單。</summary>
    public IReadOnlyList<PastoralNode> Nodes { get; }

    /// <summary>複製同一教會的完整候選，並在公開快照前查核識別與父鏈。</summary>
    /// <param name="organizationId">由來源查核的組織正式識別。</param>
    /// <param name="churchId">由來源查核的教會 account 正式識別。</param>
    /// <param name="nodes">已查核教會歸屬的候選清單，建構期間呼叫端須維持其穩定。</param>
    /// <exception cref="ArgumentException">缺少正式識別、同一識別重複、父節點缺漏或樹深度違反限制。</exception>
    public PastoralTreeSnapshot(Guid organizationId, Guid churchId, IReadOnlyList<PastoralNode> nodes)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("缺少組織識別。", nameof(organizationId));
        if (churchId == Guid.Empty)
            throw new ArgumentException("缺少教會識別。", nameof(churchId));
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(nodes);
#else
        if (nodes is null)
            throw new ArgumentNullException(nameof(nodes));
#endif

        var ordered = new List<PastoralNode>(nodes.Count);
        var index = new Dictionary<Guid, PastoralNode>(nodes.Count);
        foreach (var node in nodes)
        {
            if (node is null)
                throw new ArgumentException("牧養節點清單含空值。", nameof(nodes));
            if (index.ContainsKey(node.Id))
                throw new ArgumentException("牧養節點正式識別重複。", nameof(nodes));
            index.Add(node.Id, node);
            ordered.Add(node);
        }

        // 每列最多讀取三個父節點。超過四層或循環皆不可能在這個界限內抵達根。
        foreach (var node in ordered)
        {
            var current = node;
            var depth = 1;
            while (current.ParentId is Guid parentId)
            {
                if (depth == MaximumDepth)
                    throw new ArgumentException("牧養節點含循環或超過四層。", nameof(nodes));
                if (!index.TryGetValue(parentId, out var parent))
                    throw new ArgumentException("牧養節點缺少同教會的父節點。", nameof(nodes));
                current = parent;
                depth++;
            }
        }

        OrganizationId = organizationId;
        ChurchId = churchId;
        Nodes = ordered.AsReadOnly();
        _nodesById = index;
    }

    /// <summary>擷取報表或會友查閱所用的當下路徑，保留正式 ID、名稱及根至子節點順序。</summary>
    /// <param name="nodeId">目前教會內欲取得路徑的正式節點識別。</param>
    /// <returns>以當前快照產生的唯讀路徑；節點不存在時為 <see langword="null"/>。</returns>
    public PastoralPathSnapshot? FindPath(Guid nodeId)
    {
        if (!_nodesById.TryGetValue(nodeId, out var node))
            return null;

        var path = new List<PastoralNode>(MaximumDepth) { node };
        while (node.ParentId is Guid parentId)
        {
            node = _nodesById[parentId];
            path.Add(node);
        }

        path.Reverse();
        return new PastoralPathSnapshot(OrganizationId, ChurchId, path.AsReadOnly());
    }
}
