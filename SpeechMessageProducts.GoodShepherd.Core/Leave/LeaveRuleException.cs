/*
 * 檔案整體說明
 *
 * 目的與定位：G3-4 核心對可預期請假拒絕提供固定分類，供 Web 映射狀態及在地化文字。
 * 主要功能與流程：呼叫者比對固定分類；例外訊息不保存租戶、卡片憑證、附件、請假內容或第三方例外。
 * 使用邊界與維護：資料缺失與權限拒絕不推論成功；權威儲存故障由邊界原樣交給共用例外入口。
 * 例外僅保存在當次作業的例外路徑，不持有連線或外部資源；核心雙框架測試覆蓋固定分類。
 */
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>粗粒度業務拒絕分類，讓呼叫端避開比對變動的例外本文。</summary>
public enum LeaveRuleFailure
{
    /// <summary>請求資料形狀、識別碼、日期或區間有誤。</summary>
    InvalidInput = 1,

    /// <summary>租戶、當事人、員工旗標或即時職能不符合業務授權。</summary>
    Forbidden,

    /// <summary>同教會當案不存在，或呼叫者無讀取權限。</summary>
    Unavailable,

    /// <summary>申請涉及的日曆年度尚未具備完整權威覆蓋。</summary>
    CalendarUnavailable,

    /// <summary>請假碰到教會核定禁休日的工作班段。</summary>
    Blackout,

    /// <summary>扣除零時數或未符合所選版本的最小單位。</summary>
    InvalidDuration,

    /// <summary>同工的已核定逐筆額度合計不足。</summary>
    InsufficientBalance,

    /// <summary>既有有效請假或代理關係有交疊。</summary>
    Conflict,

    /// <summary>同一重送索引的語意內容不同。</summary>
    RequestKeyConflict,

    /// <summary>決定的版本、階段或 F9 結果目前無法套用。</summary>
    StaleDecision
}

/// <summary>可預期的差勤拒絕，分類及固定訊息均不攜入請求內容。</summary>
public sealed class LeaveRuleException : InvalidOperationException
{
    /// <summary>保存可映射的分類，實際文字由產品主機依情境選擇。</summary>
    public LeaveRuleException(LeaveRuleFailure failure) : base("The leave operation was rejected.") => Failure = failure;

    /// <summary>固定分類，未授權讀取與無記錄共用無法取得分類以避免洩露存在性。</summary>
    public LeaveRuleFailure Failure { get; }
}
