/*
檔案整體說明
目的與定位：CX-034 F12 父 Action 的 xRM 保留列資料接點，使用核定索引的小寫 D 格式原作業查詢及正式主鍵。
主要流程：完整讀回並核對來源後，透過單一正式 RowVersion Claim 取得保留，絕不依賴程序鎖。
取得世代後的每次狀態更新沿上一個正式版本進行，寫後讀回的身份、世代與值一致才交下一步。
使用邊界與維護：呼叫端已核實固定組織、服務身分與原案，平台擁有同步事務與 SDK 服務。
物件只在一次父 Action 中使用，最多保存目前單一保留及其版本，無靜態可變資料、背景工作或額外連線。
失敗收束：零或多筆的區分、錯主鍵、錯作業、錯版本及不明結果使整次同步事務失敗，禁止攔錯後提交。
逾時、取消與事務回滾由平台擁有，本類只同步借用服務，沒有另外重試或手動釋放平台資源。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>借同一平台事務中已驗身分的服務。單案的觀察及 Claim 世代不得流入其他操作。</summary>
internal sealed class F12ReservationStore
{
    private const string Table = F12ReservationProjection.Table;
    private const string PrimaryKey = "new_f12reservationid";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] Projection =
    [
        "new_name", "new_applicationguid", "new_applicationversion", "new_code", "new_reserveoperation",
        "new_operatorguid", "new_roundguid", "new_purpose", "new_status", "new_generation", "new_clockepoch",
        "new_lastutc", "new_expiresutc", "new_accountguid", "new_accountversion", "new_accounttestflag",
        "new_createoperation", "new_createexpectedgeneration", "new_confirmoperation", "new_confirmexpectedgeneration",
        "new_confirmgeneration", "new_receiptguid", "new_confirmedutc", "new_cleanupoperation",
        "new_cleanupexpectedgeneration", "versionnumber"
    ];

    private readonly IOrganizationService service;
    private readonly IPluginExecutionContext context;
    private Entity? observed;
    private F12Reservation? claimed;

    /// <summary>只借用已核身且有交易的固定測試組織服務，拒絕非領用範圍。</summary>
    internal F12ReservationStore(IOrganizationService service, IPluginExecutionContext context)
    {
        if (!context.IsInTransaction || context.Mode != 0 || context.OrganizationId != OrganizationId ||
            context.OrganizationName != "goodshepherd20" || context.InitiatingUserId == Guid.Empty)
            throw Rejected();
        this.service = service;
        this.context = context;
    }

    /// <summary>以與保留列寫入一致的小寫 D 格式查原 Reserve 作業的唯一索引，限兩筆以拒絕不一致；有結果時重驗同一個作業值。</summary>
    internal F12Reservation? FindOperation(Guid operation)
    {
        var row = FindUnique("new_reserveoperation", operation, operation.ToString("D"));
        return row is null || row.ReserveOperation == operation ? row : throw Rejected();
    }

    /// <summary>按正式保留主鍵限兩筆查詢。明確零筆可以回缺列，傳輸或錯身份不轉成查無。</summary>
    internal F12Reservation? Find(Guid id)
    {
        var row = FindUnique(PrimaryKey, id, id);
        return row is null || row.Id == id ? row : throw Rejected();
    }

    /// <summary>僅第一次同交易無既有觀察時新增，唯一鍵衝突外拋；正式讀回須與當輪保留一致。</summary>
    internal void Insert(F12Reservation row)
    {
        if (observed is not null || claimed is not null || row.Generation != 0 ||
            row.State != F12State.Reserved || row.Account is not null ||
            row.Authorization.Operator != context.InitiatingUserId)
            throw Rejected();
        if (service.Create(F12ReservationProjection.Write(row)) != row.Id)
            throw Rejected();
        _ = ReadBack(row);
    }

    /// <summary>只能 Claim 此次事務已見且完整相同的保留。取得的 SDK 版本綁同一列直至事務返回。</summary>
    internal F12Reservation Claim(F12Reservation row)
    {
        if (claimed is not null || observed is null || row.Authorization.Operator != context.InitiatingUserId ||
            F12ReservationProjection.Read(observed) != row)
            throw Rejected();
        var next = row with { Generation = checked(row.Generation + 1) };
        observed = F12ReservationRowClaim.Run(service, context, observed, new ColumnSet(Projection));
        if (F12ReservationProjection.Read(observed) != next)
            throw Rejected();
        claimed = next;
        return next;
    }

    /// <summary>已 Claim 的同案只以當前版本及同一個新世代寫入；本案外的主鍵、用途及不可變資料拒絕。</summary>
    internal void Save(F12Reservation row)
    {
        if (claimed is null || observed is null || row.Id != claimed.Id || row.Generation != claimed.Generation ||
            row.Scope != claimed.Scope || row.Authorization != claimed.Authorization || row.ReserveOperation != claimed.ReserveOperation ||
            row.ClockEpoch != claimed.ClockEpoch || row.ExpiresUtc != claimed.ExpiresUtc || row.LastUtc < claimed.LastUtc)
            throw Rejected();
        var prior = observed.RowVersion;
        var update = F12ReservationProjection.Write(row);
        update.RowVersion = prior;
        if (service.Execute(new UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches })
            is not UpdateResponse)
            throw Rejected();
        observed = ReadBack(row);
        if (observed.RowVersion == prior)
            throw Rejected();
        claimed = row;
    }

    /// <summary>限當次讀取，不得換入其他列來替換已 Claim 資料。跨列、截斷及部分結果都停止。</summary>
    private F12Reservation? FindUnique(string column, Guid id, object value)
    {
        if (id == Guid.Empty || claimed is not null)
            throw Rejected();
        var query = new QueryExpression(Table) { TopCount = 2, ColumnSet = new ColumnSet(Projection) };
        query.Criteria.AddCondition(column, ConditionOperator.Equal, value);
        var rows = service.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw Rejected();
        observed = rows.Entities.Count == 1 ? rows.Entities[0] : null;
        return observed is null ? null : F12ReservationProjection.Read(observed);
    }

    /// <summary>以相同 SDK 事務讀回完整純值，缺欄或任何漂移都由投影拒絕。</summary>
    private Entity ReadBack(F12Reservation row)
    {
        var actual = service.Retrieve(Table, row.Id, new ColumnSet(Projection));
        return F12ReservationProjection.Read(actual) == row ? actual : throw Rejected();
    }

    /// <summary>固定安全訊息，避免把原案識別、查詢結果或用戶資格帶給呼叫端。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_RESERVATION_STORE_REJECTED");
}
