/*
檔案整體說明
目的與定位：定義 CX-034 受限 F12 命令核心需要的交易連接點及線 A 所需不可變回執欄位。
主要流程：由 D365 平台擁有的一次同步事務讀取組織授權、原案件、保留、精確帳戶和權威時鐘。連接點實作必須將唯一鍵、保留 CAS、帳戶子命令及回執提交納入同一事務。
使用邊界與維護：權限範圍只可從核定執行及原始操作者、回合與組織身分推導。各值僅保存正式識別、版次及必要時間；沒有 SDK、靜態資料或外部連線。失敗由事務 owner 回滾，回覆未知使用原操作重新查詢。現場轉接器、索引 Active 與時鐘證據各自審查；離線替身不得作為實機授權。
*/
using System;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>僅由伺服器核身擷取的組織、原操作者及核定回合。個別請求只持下方正式案件提示。</summary>
/// <param name="OrganizationName">平台權威組織唯一名稱。</param>
/// <param name="OrganizationId">平台權威組織主鍵。</param>
/// <param name="Operator">從平台執行上下文與角色檢查導出的原操作者範圍。</param>
/// <param name="Round">伺服器核定的回合主鍵。</param>
/// <param name="IsRehearsal">是否為一般或壓力彩排核定用途，否則使用線 A 的專用測試範圍。</param>
/// <param name="RehearsalCode">本案當輪正式清冊唯一代碼，其他用途必須缺省。</param>
internal sealed record F12Authorization(string OrganizationName, Guid OrganizationId,
    Guid Operator, Guid Round, bool IsRehearsal, string? RehearsalCode)
{
    /// <summary>伺服器清冊明確核定的壓力彩排才可進入二十碼專區。一般彩排及線 A 預設關閉。</summary>
    internal bool IsStressRound { get; init; }

    /// <summary>代碼形狀與用途同時核對，父命令與持久化投影共用同一判斷。伺服器仍須另核原案與回合。</summary>
    internal bool AllowsCode(string code)
    {
        if (code is not { Length: 4 } || code[0] != 'g' || code[1] is < '0' or > '9' ||
            code[2] is < '0' or > '9' || code[3] is < '0' or > '9')
            return false;
        var number = (code[1] - '0') * 100 + (code[2] - '0') * 10 + code[3] - '0';
        if (!IsRehearsal)
            return !IsStressRound && RehearsalCode is null && number is >= 101 and <= 199;
        return RehearsalCode == code && (IsStressRound ? IsStressCode(code) : number is >= 1 and <= 49);
    }

    /// <summary>彩排用途內以互斥碼段重建持久列的子類別，呼叫端仍須比對當輪獨立授權。</summary>
    internal static bool IsStressCode(string code) =>
        code is { Length: 4 } && code[0] == 'g' && code[1] == '0' &&
        code[2] is '5' or '6' && code[3] is >= '0' and <= '9';
}

/// <summary>限制建戶的原始業務身分。任一欄位變動均不得讀回其他案件或版本的提交。</summary>
/// <param name="ApplicationId">原 new_tenantapplication 正式 GUID。</param>
/// <param name="ApplicationVersion">簽章 Host 引用且權威審核資料可驗的版次。</param>
/// <param name="Code">嚴格 ASCII 小寫 gNNN 原值。</param>
internal sealed record F12Scope(Guid ApplicationId, string ApplicationVersion, string Code);

/// <summary>既有保留的異動意圖。網路失敗時保留原操作鍵及當時預期世代。</summary>
/// <param name="Scope">本次事務應重新核對的原案。</param>
/// <param name="ReservationId">正式保留主鍵。</param>
/// <param name="Generation">命令發出前所讀得的世代。</param>
/// <param name="Operation">此動詞專用的穩定作業識別。</param>
internal sealed record F12Command(F12Scope Scope, Guid ReservationId, int Generation, Guid Operation);

/// <summary>測試帳戶的最小權威投影。來源必須驗原 Lookup 的型別，同時核對固定產品與帳戶主鍵。</summary>
/// <param name="Id">正式 account 主鍵。</param>
/// <param name="ApplicationId">精確 Lookup 的原案件 GUID。</param>
/// <param name="Code">帳戶中保存的原測試代碼。</param>
/// <param name="Version">帳戶當前 RowVersion，未正式 Create 的預定主鍵暫空。</param>
/// <param name="TestTenant">已發布設定的測試旗標。</param>
internal sealed record F12Account(Guid Id, Guid ApplicationId, string Code, string Version, bool TestTenant)
{
    /// <summary>連接點須以 EntityReference 的實際邏輯名稱填入，以免僅比較相同 GUID。</summary>
    internal string ApplicationTable { get; init; } = string.Empty;
    /// <summary>資料持有者以服務端證據投影本輪保留，缺少正式歸屬一律拒絕。</summary>
    internal Guid ReservationId { get; init; }
    /// <summary>正式建戶操作證明，用於避免原鍵被別的 writer 重新認領。</summary>
    internal Guid CreateOperation { get; init; }
}

/// <summary>交易內由單一權威供應的 UTC，世代改變時禁止舊保留寫入。</summary>
/// <param name="Utc">已校驗可信的伺服器 UTC。</param>
/// <param name="Epoch">同一權威時鐘認證世代。</param>
internal sealed record F12Time(DateTime Utc, int Epoch);

/// <summary>唯一確認回執，與旗標寫在同一事務。回覆遺失時以 RequestGeneration 驗原操作，輸出原提交 Generation。</summary>
/// <param name="Id">確認回執的正式主鍵。</param>
/// <param name="Scope">原案件、版次、碼。</param>
/// <param name="ReservationId">正式保留主鍵。</param>
/// <param name="Operation">原 Confirm 操作 GUID。</param>
/// <param name="RequestGeneration">原請求的預期世代。</param>
/// <param name="Generation">實際提交的保留世代。</param>
/// <param name="Utc">該次權威 UTC。</param>
/// <param name="Account">旗標寫入後的正式帳戶身分與 RowVersion。</param>
internal sealed record F12Confirmation(Guid Id, F12Scope Scope, Guid ReservationId, Guid Operation,
    int RequestGeneration, int Generation, DateTime Utc, F12Account Account)
{
    /// <summary>可信平台的固定組織及核定回合，兩個欄位均須由原保留驗證。</summary>
    internal Guid OrganizationId { get; init; }
    /// <summary>原 F12 授權清冊的識別。</summary>
    internal Guid Round { get; init; }
}

/// <summary>保留的持久狀態。Cleaning 保留原操作及主鍵，清理失敗仍封住新寫；退休代碼不得再用。</summary>
internal enum F12State
{
    Reserved,
    Created,
    Confirmed,
    Cleaning,
    Retired,
}

/// <summary>同一組織中的最小保留列，以父動詞當次 CAS 世代授權受限子命令。</summary>
/// <param name="Id">正式保留主鍵。</param>
/// <param name="Authorization">當時核定的執行範圍，用於重新核對。</param>
/// <param name="Scope">原案、版本及測試代碼。</param>
/// <param name="ReserveOperation">原 Reserve 操作唯一識別。</param>
/// <param name="ClockEpoch">建立保留時的權威時鐘世代。</param>
/// <param name="LastUtc">該列上次的權威 UTC。</param>
/// <param name="ExpiresUtc">保留的絕對期限。</param>
internal sealed record F12Reservation(Guid Id, F12Authorization Authorization, F12Scope Scope,
    Guid ReserveOperation, int ClockEpoch, DateTime LastUtc, DateTime ExpiresUtc)
{
    /// <summary>具體狀態與各動詞的競爭處理以此列世代為準。</summary>
    internal F12State State { get; init; }
    /// <summary>同一保留列可驗的遞增 CAS 世代。</summary>
    internal int Generation { get; init; }
    /// <summary>關聯的預定或正式帳戶；退休時保留精確原鍵以對帳。</summary>
    internal F12Account? Account { get; init; }
    /// <summary>原建戶動詞穩定唯一鍵。</summary>
    internal Guid CreateOperation { get; init; }
    /// <summary>建戶原請求的世代，用來拒絕不相符的重播。</summary>
    internal int CreateRequestGeneration { get; init; }
    /// <summary>已提交確認的唯一原回執。</summary>
    internal F12Confirmation? Confirmation { get; init; }
    /// <summary>清理一開始被保留列固定的操作識別。</summary>
    internal Guid CleanupOperation { get; init; }
    /// <summary>用於驗證開始清理時回覆遺失的原操作世代。</summary>
    internal int CleanupRequestGeneration { get; init; }
}

/// <summary>單一同步事務的借用連接點。必須透過已核定的服務身分、固定產品、Active 鍵與可信時鐘，
/// 並比對同一事務的父子執行上下文。請求與靜態記憶體不得提供授權，完成或失敗後釋放所有借用狀態。</summary>
internal interface IF12ReservationTransaction
{
    /// <summary>權威連接點已證明環境、執行身分、原子提交、所有必要鍵與 SDK 守門時才允許真值。</summary>
    bool Ready { get; }
    /// <summary>用案件主鍵核對合成測試資格、權威版本與核准狀態。</summary>
    bool IsApprovedOriginal(F12Scope scope);
    /// <summary>憑唯一操作鍵讀取當前保留，不得遮蔽多筆或未知結果。</summary>
    F12Reservation? FindReserveOperation(Guid operation);
    /// <summary>憑保留正式主鍵讀取。</summary>
    F12Reservation? FindReservation(Guid id);
    /// <summary>從同一權威取得時間，高水位及世代不得因應用交易回滾讓已到期世代復活。</summary>
    F12Time ReadClock();
    /// <summary>在資料庫唯一約束下只新增，不認領已存在帳戶。撞鍵以失敗退出，由原作業新交易讀回。</summary>
    void Insert(F12Reservation row);
    /// <summary>以當前 RowVersion CAS 取得保留列，世代精確加一，鎖交由父 Action 平台事務釋放。</summary>
    F12Reservation Claim(F12Reservation row);
    /// <summary>將變更寫入本交易已核對的原保留列。不可在這裡另起連線或提交。</summary>
    void Save(F12Reservation row);
    /// <summary>僅准固定父 Action 在同一事務以受限身分發起子 Create，使用保留列所存預定主鍵。</summary>
    F12Account CreateOwnedAccount(F12Reservation parent, Guid accountId);
    /// <summary>讀取正式主鍵、固定產品及實際原 Lookup；未授權或查詢失敗不得回查無。</summary>
    F12Account? FindAccount(Guid id);
    /// <summary>僅按新的保留世代及原帳戶 RowVersion 修改測試旗標；回傳寫後精確版本。</summary>
    F12Account SetTestFlag(F12Reservation parent, F12Account account);
    /// <summary>從同一受限事務對已證明本輪歸屬的帳戶執行精確回收。</summary>
    void RemoveOwnedAccount(F12Reservation parent, F12Account account);
    /// <summary>由伺服器證明原鍵、原 Lookup、清冊及資源均已回基線；不接受 caller 宣告。</summary>
    bool CleanupMatchesBaseline(F12Reservation row);
}
