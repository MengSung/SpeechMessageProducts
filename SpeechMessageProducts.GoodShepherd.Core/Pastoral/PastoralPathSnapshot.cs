/*
檔案整體說明

目的與定位：定義 G1-6 提供給報表的歷史牧養路徑。每個元素保留當下的正式節點識別
與名稱，後續搬移節點時，舊報表可繼續使用原來的歸屬。

主要功能與流程：由已驗證的 PastoralTreeSnapshot 產生，以根到目標的順序接收最多四層
的唯讀清單，並保留來源組織與教會正式識別。路徑不隨目前牧養樹後續變動。

使用邊界與維護：唯有樹快照建立此純值。樹快照在單次查詢內建立並封裝路徑清單，
且不保留可變參照。呼叫端要另行授權才可將路徑納入報表或保存。物件不管理
資料庫、聯絡人身分、授權或背景資源。
*/
#nullable enable
using System;
using System.Collections.ObjectModel;

namespace SpeechMessageProducts.GoodShepherd.Core.Pastoral;

/// <summary>有正式組織及教會歸屬，供報表保存的不可變牧養路徑。</summary>
public sealed class PastoralPathSnapshot
{
    /// <summary>此路徑擷取時的正式組織識別。</summary>
    public Guid OrganizationId { get; }

    /// <summary>此路徑擷取時的教會 account 正式識別。</summary>
    public Guid ChurchId { get; }

    /// <summary>從根到目標的節點序列，最多四層，保留當下名稱與穩定識別。</summary>
    public ReadOnlyCollection<PastoralNode> Nodes { get; }

    /// <summary>由樹快照發布已驗證的根到目標路徑。</summary>
    /// <param name="organizationId">樹快照的來源組織識別。</param>
    /// <param name="churchId">樹快照的來源教會識別。</param>
    /// <param name="nodes">由樹快照在單次查詢內建立且不再修改的完整路徑。</param>
    internal PastoralPathSnapshot(Guid organizationId, Guid churchId, ReadOnlyCollection<PastoralNode> nodes)
    {
        OrganizationId = organizationId;
        ChurchId = churchId;
        Nodes = nodes;
    }
}
