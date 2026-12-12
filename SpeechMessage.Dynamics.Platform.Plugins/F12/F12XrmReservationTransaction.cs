/*
檔案整體說明
目的與定位：將 CX-034 的受限交易接點組合到同一 D365 同步事務與正式 SDK 服務。
主要流程：原保留的唯一查詢、Claim 與寫回由單交易 store 負責；建戶與旗標透過核定接點；
回收先依原帳戶正式主鍵讀彩排基準保留識別，任一用途的帳戶有非空保留值皆先拒絕。未保留的列仍須通過同一次清冊驗證才做帶正式版本的 DeleteRequest，再由權威清冊驗零殘留。
信任邊界：身分、當輪原案核准清冊與同機時鐘觀察由外掛組合根提供的 evidence；目前原案件及已提交權威時鐘錨點則由此交易直接唯讀查詢固定表，不從 caller、環境路由或 SDK SharedVariables 推導。
尚未證明部署能力時外層不能建立可用交易，不能換用應用時間、無條件 SDK 操作或另一筆帳戶。
生命週期：本物件由單一父 Action 擁有，僅保留當次已讀回原保留及最小正式原案投影，平台在結果或例外後釋放借用交易與連線。
無自行重試、快取、背景工作或跨輪資料；任何 SDK 失敗原樣向外拋，禁止在同一事務吞掉失敗繼續。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>組合根提供的當輪執行與回收查證，不具原案核准權，結果不得跨一次父交易共用。</summary>
internal interface IF12RuntimeEvidence
{
    /// <summary>核對固定組織與真實權限、同步交易、相關 Active 索引及可用守門。</summary>
    bool IsReady(IPluginExecutionContext context, F12Authorization authorization);
    /// <summary>直接從核定執行節點取當次啟動識別、單調刻度及牆鐘，不能以已提交錨點或請求推導觀察值。</summary>
    F12ClockObservation ObserveClock(F12Authorization authorization);
    /// <summary>核對原清冊與同一輪的所有相依正式資料，明確做到只剩原帳戶可清。</summary>
    bool PrepareAccountRemoval(F12Reservation reservation, F12Account account);
    /// <summary>從原權威來源驗證本輪正式主鍵、清冊及資源全回原基線。</summary>
    bool CleanupMatchesBaseline(F12Reservation reservation);
}

/// <summary>同次執行資格與從伺服器持久清冊取得的原案核准投影均須成立。</summary>
internal interface IF12RoundEvidence : IF12RuntimeEvidence
{
    /// <summary>只交本輪本案的核准投影。現況由父交易再從原案列核驗，不把清冊當成原案替身。</summary>
    F12OriginalApproval? AuthorizeOriginal(F12Authorization authorization, F12Scope scope);
}

/// <summary>只服務一個核定原案的同一次根同步 Xrm 事務。依賴不自行釋放或交予其他呼叫。</summary>
internal sealed class F12XrmReservationTransaction : IF12ReservationTransaction
{
    private readonly IOrganizationService service;
    private readonly IPluginExecutionContext context;
    private readonly F12Authorization authorization;
    private readonly IF12RoundEvidence evidence;
    private readonly F12ReservationStore reservations;
    private F12ApprovedApplication? application;
    private F12Reservation? current;

    /// <summary>呼叫端必須借用已驗組織的真正同步事務，核定執行身分須顯式傳入再核對。</summary>
    internal F12XrmReservationTransaction(IOrganizationService service, IPluginExecutionContext context,
        F12Authorization authorization, Guid executor, IF12RoundEvidence evidence)
    {
        if (executor == Guid.Empty || executor != context.UserId || authorization.Operator != context.InitiatingUserId ||
            authorization.OrganizationId != context.OrganizationId || authorization.OrganizationName != context.OrganizationName ||
            authorization.Round == Guid.Empty || !context.IsInTransaction || context.Mode != 0 || context.Stage != 30 || context.Depth != 1)
            throw Rejected();

        this.service = service;
        this.context = context;
        this.authorization = authorization;
        this.evidence = evidence;
        reservations = new F12ReservationStore(service, context);
    }

    /// <summary>沒有現場執行證據則永遠由交易核心拒絕。</summary>
    public bool Ready => evidence.IsReady(context, authorization);

    /// <summary>在同一次執行核對同案正式版次。最小名稱投影只供該回合建立帳戶使用。</summary>
    public bool IsApprovedOriginal(F12Scope scope)
    {
        application = null;
        var approval = evidence.AuthorizeOriginal(authorization, scope);
        application = F12OriginalApplicationReader.Read(service, authorization, scope, approval);
        return application is not null;
    }

    /// <summary>保留初次或未知回覆以同一原操作鍵定位，不引用另一回合查詢的結果。</summary>
    public F12Reservation? FindReserveOperation(Guid operation) => current = reservations.FindOperation(operation);

    /// <summary>同一保留正式 ID 查詢，從資料層取回該列完整投影。</summary>
    public F12Reservation? FindReservation(Guid id) => current = reservations.Find(id);

    /// <summary>只用固定節點與已提交錨點推導權威 UTC；由核心在取得世代後呼叫。</summary>
    public F12Time ReadClock()
    {
        var anchor = F12ClockAuthority.ReadCommittedAnchor(service);
        return F12ClockAuthority.Read(anchor, evidence.ObserveClock(authorization));
    }

    /// <summary>只新增原 Reserve 狀態，SDK 正式鍵衝突由父事務回滾。</summary>
    public void Insert(F12Reservation row)
    {
        reservations.Insert(row);
        current = row;
    }

    /// <summary>從資料層取得原列新世代，禁止後續跳過正式 RowVersion。</summary>
    public F12Reservation Claim(F12Reservation row) => current = reservations.Claim(row);

    /// <summary>以同一事務保存已取得世代的正式列。寫後核對失敗不留下可用的候選。</summary>
    public void Save(F12Reservation row)
    {
        reservations.Save(row);
        current = row;
    }

    /// <summary>只有正式原案投影與已寫入預定帳戶的保留才可子 Create。</summary>
    public F12Account CreateOwnedAccount(F12Reservation parent, Guid accountId) =>
        parent == current && application is not null
            ? F12AccountCreation.Run(service, context, parent, application, accountId)
            : throw Rejected();

    /// <summary>限當次保留的帳戶。用按正式主鍵的有界查詢區分明確查無及未知 SDK 結果。</summary>
    public F12Account? FindAccount(Guid id)
    {
        var row = current;
        if (row is null || row.Authorization != authorization || id == Guid.Empty || row.Account is not { } expected || id != expected.Id)
            throw Rejected();
        var query = new QueryExpression("account")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_istenant", "new_product", "new_tenantcode", "new_f12protectedcode",
                "new_applicationid", "new_istesttenant", "versionnumber"),
        };
        // 保留由帳戶資料決定。其他用途的清理也必須查欄，不能以核定碼段推斷帳戶未保留。
        var checkRetention = context.MessageName is "new_F12BeginReservedCleanup" or "new_F12FinishReservedCleanup";
        if (checkRetention)
            query.ColumnSet.AddColumn(F12AccountCreation.RehearsalBaseline);
        query.Criteria.AddCondition("accountid", ConditionOperator.Equal, id);
        var results = service.RetrieveMultiple(query);
        if (results is null || results.MoreRecords || results.Entities.Count > 1)
            throw Rejected();
        if (results.Entities.Count == 0)
            return null;

        var account = results.Entities[0];
        if (account.LogicalName != "account" || account.Id != id || !F12ReservationRowClaim.ValidVersion(account.RowVersion) ||
            account.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<string>("new_tenantcode") != row.Scope.Code ||
            account.GetAttributeValue<string>("new_f12protectedcode") != row.Scope.Code ||
            account.GetAttributeValue<EntityReference>("new_applicationid") is not { LogicalName: "new_tenantapplication" } original ||
            original.Id != row.Scope.ApplicationId)
            throw Rejected();
        // 正式帳戶上的保留識別由基準建立流程固定；錯型或錯值同樣不能解讀為未保留。
        if (checkRetention && account.Attributes.TryGetValue(F12AccountCreation.RehearsalBaseline, out var retained) && retained is not null)
            throw new InvalidOperationException("GS2_F12_REHEARSAL_BASELINE_RETAINED");
        var test = account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value switch
        {
            100000001 => true,
            null or 100000000 => false,
            _ => throw Rejected(),
        };
        return expected with { Version = account.RowVersion, TestTenant = test };
    }

    /// <summary>核對當次保留狀態後才用原帳戶版本設旗標，後續由同一交易寫原收據。</summary>
    public F12Account SetTestFlag(F12Reservation parent, F12Account account) =>
        parent == current ? F12AccountFlagWriter.Set(service, context, parent, account) : throw Rejected();

    /// <summary>只清已封存且證明歸屬的正式原帳戶；Db 版本衝突出錯時保留原 Cleaning 回合。</summary>
    public void RemoveOwnedAccount(F12Reservation parent, F12Account account)
    {
        if (parent != current || parent.State != F12State.Cleaning ||
            parent.CleanupOperation == Guid.Empty || context.MessageName != "new_F12FinishReservedCleanup" ||
            FindAccount(account.Id) != account || !evidence.PrepareAccountRemoval(parent, account))
            throw Rejected();
        var target = new EntityReference("account", account.Id) { RowVersion = account.Version };
        if (service.Execute(new DeleteRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }) is not DeleteResponse)
            throw Rejected();
    }

    /// <summary>當前權威記錄恰為本回合、正式帳戶已不存在及同時段回到原基線，才能准許退休。</summary>
    public bool CleanupMatchesBaseline(F12Reservation row) =>
        row == current && row.State is F12State.Cleaning or F12State.Retired &&
        (row.Account is not { } account || FindAccount(account.Id) is null) &&
        evidence.CleanupMatchesBaseline(row);

    /// <summary>固定代碼防止把正式資料與 SDK 細節帶給呼叫端。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_XRM_TRANSACTION_REJECTED");
}
