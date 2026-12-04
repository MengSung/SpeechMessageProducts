/*
檔案整體說明

目的與定位：提供 G1-6 牧養樹消費端離線使用的單教會讀取器。合成資料由測試或開發
呼叫端提供，實機由權威讀取器取得已授權的牧養樹。

主要功能與流程：讀取器持有一個經驗證的不可變樹，檢查取消與組織、教會的雙識別，
只回傳同範圍的快照。樹本身提供正式節點及父鏈，讀取器沒有備援資料來源。

使用邊界與維護：每個實例只持有一份合成樹，無後續增長、重新載入或跨範圍資料。
呼叫在記憶體內完成，預取消符合 Task 取消契約，不保留取消註冊、身份、請求、
背景工作或需釋放的資源。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Pastoral;

/// <summary>以一份合成牧養樹驗證同組織同教會的離線讀取。</summary>
public sealed class InMemoryPastoralTreeReader : IPastoralTreeReader
{
    private readonly PastoralTreeSnapshot _snapshot;

    /// <summary>建立只讀取指定教會及組織的合成讀取器。</summary>
    /// <param name="snapshot">由測試或開發呼叫端提供的已驗證樹快照。</param>
    public InMemoryPastoralTreeReader(PastoralTreeSnapshot snapshot)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    }

    /// <summary>比對範圍並返回樹快照，已取消的查詢返回已取消的工作。</summary>
    /// <param name="organizationId">已經由伺服器確認的組織正式識別。</param>
    /// <param name="churchId">已經由伺服器確認的教會正式識別。</param>
    /// <param name="cancellationToken">用於讀取前檢查的呼叫端取消訊號。</param>
    /// <returns>組織與教會都相符時回傳樹；其他範圍查無資料。</returns>
    public Task<PastoralTreeSnapshot?> ReadAsync(
        Guid organizationId, Guid churchId, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<PastoralTreeSnapshot?>(cancellationToken);

        return Task.FromResult<PastoralTreeSnapshot?>(
            _snapshot.OrganizationId == organizationId && _snapshot.ChurchId == churchId ? _snapshot : null);
    }
}
