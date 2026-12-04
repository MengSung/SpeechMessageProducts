/*
 * 檔案整體說明
 * 目的與定位：集中 GoodShepherd2 onboarding 的 F8／F9 共用 feature 識別，避免卡片建立與即時權限查詢使用不同代碼。
 * 主要功能與流程：ReviewFlexBuilder 把固定代碼寫入 F9 ApprovalRequest，Web OperatorRoster 將同一代碼傳給 F8 IAccessPolicy；沒有外部組態或 request 欄位可覆寫。
 * 使用邊界與維護：常數只表示功能名稱，不代表已授權；F8 仍須核對平台 account、營運角色與 Tenant scope。此純值檔無使用者資料、I/O、共享可變狀態或資源生命週期。
 * 驗證方式：ReviewFlexBuilderTests 與 OperatorRosterTests 斷言同一固定值跨 F9/F8 使用。若修改，須同步實際角色授權代碼並重跑既有 F8/F9 測試。
 */
namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>好牧人 2.0 開通審核的唯一固定 F8/F9 feature 識別。</summary>
internal static class GoodShepherd2OnboardingFeatures
{
    /// <summary>只供 F8 營運審核授權與 F9 開通審核卡片共同使用。</summary>
    internal const string Review = "onboarding_review";
}
