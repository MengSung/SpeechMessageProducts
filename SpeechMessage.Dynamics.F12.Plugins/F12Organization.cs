/*
檔案整體說明
目的與定位：限定 F12 獨立組件的 goodshepherd20 測試複本名稱與正式識別。
主要功能與流程：提供同步外掛入口與受限權威查詢共用的固定身分。實際呼叫仍逐次比對平台上下文及必要的借用服務讀回。
使用邊界與維護：兩個值均不可變，不是部署設定、使用者角色或執行資格，不提供任何連線、跨請求資料或釋放責任。未驗實際身分時不得進入 F12 路徑。
*/
using System;

namespace SpeechMessage.Dynamics.F12.Plugins;

/// <summary>組件可執行的唯一測試複本。呼叫端不得提供其他身分覆寫。</summary>
internal static class F12Organization
{
    /// <summary>以 SDK 唯一名稱比對，不接受顯示名稱或別名。</summary>
    internal const string Name = "goodshepherd20";

    /// <summary>確認固定測試複本身分，防止同名組織或重建複本被接受。</summary>
    internal static readonly Guid Id = new("ec4d281b-bbe7-f111-8cce-00155d007916");
}
