/*
檔案整體說明

目的與定位：提供 G1-6 消費端的合成教會設定讀取器，由離線測試或開發呼叫端自行建立。
實機主機接線須替換為權威設定讀取器。

主要功能與流程：建構時接受一份不可變快照。讀取時先檢查取消，再比對組織與教會正式
識別。相符時回傳原快照，其他範圍查無資料，呼叫期間不建立新快照或寫入狀態。

使用邊界與維護：僅能持有呼叫端提供的一份合成教會快照，生命期與讀取器一致。各讀取
不留權杖、請求、授權結果或設定快取。同步讀取以已完成工作回傳，沒有等待中的 I/O、
計時器、連線或背景工作需要清理。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

/// <summary>供離線驗證使用的單教會讀取器；只有相同組織及教會可取得快照。</summary>
public sealed class InMemoryTenantSettingsReader : ITenantSettingsReader
{
    private readonly TenantSettingsSnapshot _snapshot;

    /// <summary>建立一個終身只讀相同合成版本的讀取器。</summary>
    /// <param name="snapshot">呼叫端提供的單教會不可變快照。</param>
    public InMemoryTenantSettingsReader(TenantSettingsSnapshot snapshot)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    }

    /// <summary>在比對兩個識別後回傳合成快照，取消由呼叫端直接觀察。</summary>
    /// <param name="organizationId">伺服器已解析的組織識別。</param>
    /// <param name="churchId">伺服器已核對的教會識別。</param>
    /// <param name="cancellationToken">讀取前檢查的取消訊號。</param>
    /// <returns>兩個識別均相符時回傳快照，其餘查無資料。</returns>
    public Task<TenantSettingsSnapshot?> ReadAsync(
        Guid organizationId, Guid churchId, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<TenantSettingsSnapshot?>(cancellationToken);

        return Task.FromResult<TenantSettingsSnapshot?>(
            _snapshot.OrganizationId == organizationId && _snapshot.ChurchId == churchId ? _snapshot : null);
    }
}
