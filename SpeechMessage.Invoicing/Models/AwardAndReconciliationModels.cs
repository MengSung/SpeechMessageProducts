/*
檔案整體說明
目的與定位：承載 E6 中獎名單匯入及收費帳冊／發票對帳所需的不可變候選、結果與持久投影。
主要流程：服務先將外部列舉整理為有界且驗證完成的 operation-local 候選，再交由 SQL 儲存層在單一交易發布；結果只回報數量與需處理旗標，不攜帶買方或來源明文。
使用邊界與維護：賣方範圍由伺服器解析；穩定發票識別由 SQL 查得。收費來源識別只能在當次比對計算不可逆摘要，不能寫進 ReconItem 或一般診斷。模型不持有連線、串流、Session 或其他可變共享資源。
失敗與驗證：無效期別、類型、重複業務鍵與資料來源錯誤均拒絕候選發布；唯一性與同賣方外鍵由 SQL 結構及定向 EiSql 測試共同驗證。
*/
using System.Collections.Immutable;

namespace SpeechMessage.Invoicing.Models;

/// <summary>一次已驗證 E0504 匯入的安全摘要，不輸出發票號碼或外部來源原文。</summary>
/// <param name="MatchedCount">本次同賣方且已關聯到發票的中獎資料數。</param>
/// <param name="RequiresSellerHandlingCount">需要賣方處理的 Y 紙本資料數。</param>
public sealed record AwardMatchResult(int MatchedCount, int RequiresSellerHandlingCount);

/// <summary>通過 E0504 格式與唯一性驗證、等待 SQL 解析同賣方發票的一筆候選。</summary>
/// <param name="InvoiceNumber">經服務格式驗證的發票號碼。</param>
/// <param name="ListType">E0504 A、Y、Z 或 X 類型。</param>
public sealed record AwardRecordCandidate(string InvoiceNumber, char ListType);

/// <summary>單次 E0504 發布所需的已驗證不可變資料集合。</summary>
/// <param name="YearMonth">民國年三位數加偶數月的五碼期別。</param>
/// <param name="Awards">候選中獎資料；不得含同號碼重複或未匹配其他賣方的發票。</param>
public sealed record AwardPublication(string YearMonth, ImmutableArray<AwardRecordCandidate> Awards);

/// <summary>收費來源或已開立發票的精確業務鍵與金額投影，只在一次比對中存活。</summary>
/// <param name="SourceKind">伺服器持久的來源類別。</param>
/// <param name="SourceId">伺服器持久的來源識別，不得寫入差異資料或診斷。</param>
/// <param name="Amount">新臺幣整數元金額。</param>
/// <param name="InvoiceId">只對發票投影填入的同賣方資料庫主鍵。</param>
public sealed record ReconciliationEntry(string SourceKind, string SourceId, decimal Amount, Guid? InvoiceId = null);

/// <summary>不含來源明文、可在單一 SQL 交易發布的收費帳冊差異。</summary>
/// <param name="DifferenceKind">1 表帳冊有而發票缺少；2 表發票有而帳冊缺少。</param>
/// <param name="SourceReference">來源鍵長度前綴編碼後的 SHA-256 大寫十六進位摘要。</param>
/// <param name="InvoiceId">發票多出差異時的同賣方發票 ID；帳冊缺發票時為空。</param>
/// <param name="ExpectedAmount">來源帳冊金額，無來源時為空。</param>
/// <param name="ObservedAmount">發票金額，無發票時為空。</param>
public sealed record ReconciliationDifference(byte DifferenceKind, string SourceReference, Guid? InvoiceId,
    decimal? ExpectedAmount, decimal? ObservedAmount);

/// <summary>單次臺灣業務日對帳的安全結果摘要。</summary>
/// <param name="MissingCount">帳冊存在但同賣方發票不存在的差異數。</param>
/// <param name="ExtraCount">同賣方發票存在但帳冊不存在的差異數。</param>
public sealed record ReconciliationResult(int MissingCount, int ExtraCount);
