/*
檔案整體說明
目的與定位：G3-1 行事曆事件及無法服事日的 D365 持久層候選，實作 Core 的窄寫入介面。
主要功能與流程：先驗證不可變輸入和固定 goodshepherd20 部署，再以單一 WhoAmI lease 讀取四個實體的已發布 metadata。
只有全部欄鍵、Owner、Audit、RowVersion、lookup 與日期行為符合暫定候選，才會進入後續能力判定。
使用邊界與維護：目前尚無同交易來源版本／撤權重驗、Event audience resolver、BlockedDate 原來源 authority，
亦缺少事件來源及提醒派送欄鍵的已發布讀回。因此即使合成或未來 metadata 通過，本候選仍在任何資料列 I/O 前
fail closed，不 Create、Retrieve、Update 或 ExecuteTransaction，也不把這些阻擋包裝為成功。只有正式權威介面及
已發布欄鍵齊備後，才能在原子交易中加入資料列操作。
資源與驗證：manager 由 Host 擁有，本檔只借用一次 lease；同步 SDK 依共用 helper 等待完成，故障標記並釋放。
本檔不持有身份、租約、快取、背景工作或跨教會狀態。合成 SDK 測試分別驗證結構缺件與候選權威缺件皆零資料列 I/O，
且 lease 恰好釋放；測試不代表 D365 實機讀回或交易完成。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>在既有正式來源交易權威補齊前，保留 G3-1 writer 的固定組織及 Published schema 守門。</summary>
internal sealed class D365CalendarEventWriter : ICalendarEventWriter
{
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly IChurchClock clock;

    /// <summary>借用 Host 擁有的 D365 manager 與共用教會時鐘，不接管或快取其狀態。</summary>
    internal D365CalendarEventWriter(IDataverseConnectionManager manager, SchedulingOptions deployment, IChurchClock clock)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>驗證純值及完整 Published schema 後，因來源與受眾權威未接而在資料列操作前拒絕。</summary>
    public Task<CalendarWriteReceipt> ApplyAsync(CalendarEventChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasFixedDeployment() || change.Scope.OrganizationId != D365CalendarAuthority.GoodsShepherd20Organization)
            throw new InvalidOperationException("行事曆事件寫入僅允許固定 goodshepherd20 範圍。");

        _ = change.GetEventKey();
        _ = change.GetUtcInterval(clock);
        if (string.IsNullOrWhiteSpace(change.Name) || change.Name.Length > 100 || change.SourceVersion <= 0 ||
            change.ExpectedRowVersion is <= 0 || change.Status is not (CalendarEventStatus.Scheduled or CalendarEventStatus.Cancelled))
            throw new ArgumentException("行事曆事件內容或版本無效。", nameof(change));
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute<CalendarWriteReceipt>(manager, D365CalendarAuthority.GoodsShepherd20Organization, service =>
        {
            var missing = D365CalendarWriteCapability.FindMissing(service, cancellationToken);
            if (missing.Count != 0)
                throw new InvalidOperationException("行事曆事件的已發布結構不完整，拒絕資料列操作。");

            // Published 結構不能代替來源版次、受眾與同交易撤權重驗 authority。
            throw new InvalidOperationException("行事曆事件來源及受眾交易權威尚未提供，拒絕資料列操作。");
        }, cancellationToken));
    }

    /// <summary>阻止 manager 被配置到其他產品或組織。</summary>
    private bool HasFixedDeployment() => deployment.Product == GoodShepherd2Product.Name &&
        deployment.OrganizationId == D365CalendarAuthority.GoodsShepherd20Organization;
}

/// <summary>在正式來源與同交易重驗 authority 尚未提供前，拒絕無法服事日的 D365 資料列操作。</summary>
internal sealed class D365BlockedDateWriter : IBlockedDateWriter
{
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;

    /// <summary>只借用 Host 建立的固定組織 manager，不接管或保存連線。</summary>
    internal D365BlockedDateWriter(IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
    }

    /// <summary>驗證純值與 Published schema 後，因來源版次／撤權權威未接而在資料列操作前拒絕。</summary>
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
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute<CalendarWriteReceipt>(manager, D365CalendarAuthority.GoodsShepherd20Organization, service =>
        {
            var missing = D365CalendarWriteCapability.FindMissing(service, cancellationToken);
            if (missing.Count != 0)
                throw new InvalidOperationException("無法服事日的已發布結構不完整，拒絕資料列操作。");

            // 現有 Phase 11 blockeddate 沒有來源版本欄，亦無同交易原案撤權 authority。
            throw new InvalidOperationException("無法服事日來源版次及交易權威尚未提供，拒絕資料列操作。");
        }, cancellationToken));
    }
}
