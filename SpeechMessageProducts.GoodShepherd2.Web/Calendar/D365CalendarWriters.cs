/*
檔案整體說明
目的與定位：G3-1 行事曆與封鎖日 D365 寫入，固定 goodshepherd20，供各正式來源以原作業投影。
主要功能與流程：驗證純值、教會時區及固定組織。於同一 SDK 租約讀事件及封鎖日已發布欄鍵，向已註冊來源取得
同交易授權及版次條件，交投影層原鍵查詢、CAS 套用及讀回。缺結構或原子條件時拒絕。
使用邊界與維護：呼叫端值不授權。同步 SDK 由既有 helper 完成並釋放；租約故障淘汰，不在另一租約盲重送。
本檔沒有快取、背景工作或跨請求狀態。來源條件、同範圍讀回、併行與取消由離線 SDK 測試保護，
實機發布與權威條件仍需在測試組織查證。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>借同一次組織租約完成事件已發布結構核對及同交易正式投影。</summary>
internal sealed class D365CalendarEventWriter : ICalendarEventWriter
{
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly IChurchClock clock;
    private readonly ICalendarProjectionCommitFence? authority;

    /// <summary>借用 Host 擁有的 D365 manager 與共用教會時鐘，不接管或快取其狀態。</summary>
    internal D365CalendarEventWriter(IDataverseConnectionManager manager, SchedulingOptions deployment, IChurchClock clock,
        ICalendarProjectionCommitFence? authority = null)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.authority = authority;
    }

    /// <summary>只有已發布欄鍵及當下來源與受眾可在同交易重驗時才操作資料列。</summary>
    public Task<CalendarWriteReceipt> ApplyAsync(CalendarEventChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasFixedDeployment() || change.Scope.OrganizationId != D365CalendarAuthority.GoodsShepherd20Organization)
            throw new InvalidOperationException("行事曆事件寫入僅允許固定 goodshepherd20 範圍。");

        _ = change.GetEventKey();
        var interval = change.GetUtcInterval(clock);
        if (string.IsNullOrWhiteSpace(change.Name) || change.Name.Length > 100 || change.SourceVersion <= 0 ||
            change.ExpectedRowVersion is <= 0 || change.Status is not (CalendarEventStatus.Scheduled or CalendarEventStatus.Cancelled))
            throw new ArgumentException("行事曆事件內容或版本無效。", nameof(change));
        return Task.FromResult(D365CalendarProjection.ExecuteInLease(manager, service =>
        {
            var missing = D365CalendarWriteCapability.FindProjectionGaps(service, cancellationToken);
            if (missing.Count != 0)
                throw new InvalidOperationException("行事曆事件的已發布結構不完整，拒絕資料列操作。");

            var fence = authority?.PrepareEvent(service, change, cancellationToken);
            return D365CalendarProjection.ApplyEvent(service, change, interval, fence, cancellationToken);
        }, cancellationToken));
    }

    /// <summary>阻止 manager 被配置到其他產品或組織。</summary>
    private bool HasFixedDeployment() => deployment.Product == GoodShepherd2Product.Name &&
        deployment.OrganizationId == D365CalendarAuthority.GoodsShepherd20Organization;
}

/// <summary>同一組織租約核對來源及欄鍵後，以永久原作業鍵保存封鎖與撤除。</summary>
internal sealed class D365BlockedDateWriter : IBlockedDateWriter
{
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;

    private readonly ICalendarProjectionCommitFence? authority;

    /// <summary>只借用 Host 建立的固定組織 manager 及正式來源，不接管連線。</summary>
    internal D365BlockedDateWriter(IDataverseConnectionManager manager, SchedulingOptions deployment,
        ICalendarProjectionCommitFence? authority = null)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.authority = authority;
    }

    /// <summary>要求正式來源在當次交易保護授權，依原鍵保留業務版次及停用墓碑。</summary>
    public Task<CalendarWriteReceipt> ApplyAsync(BlockedDateChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365CalendarAuthority.GoodsShepherd20Organization ||
            change.Scope.OrganizationId != D365CalendarAuthority.GoodsShepherd20Organization)
            throw new InvalidOperationException("無法服事日寫入僅允許固定 goodshepherd20 範圍。");

        _ = change.GetBlockedDateId();
        if (change.EndsOn.ToDateTime() < change.StartsOn.ToDateTime() || change.SourceVersion <= 0 ||
            change.ExpectedRowVersion is <= 0)
            throw new ArgumentException("無法服事日的日期或版本無效。", nameof(change));
        return Task.FromResult(D365CalendarProjection.ExecuteInLease(manager, service =>
        {
            var missing = D365CalendarWriteCapability.FindProjectionGaps(service, cancellationToken);
            if (missing.Count != 0)
                throw new InvalidOperationException("無法服事日的已發布結構不完整，拒絕資料列操作。");

            var fence = authority?.PrepareBlockedDate(service, change, cancellationToken);
            return D365CalendarProjection.ApplyBlockedDate(service, change, fence, cancellationToken);
        }, cancellationToken));
    }
}
