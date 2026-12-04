/*
檔案整體說明
目的與定位：定義 G1-8 會友 CSV 範本與大小預算，供核心驗證器及下載入口共用。
主要流程：固定標頭同時限制可匯入欄位，牧養節點代碼可留空。接受 UTF-8，姓名與電話必填。
使用邊界與維護：教會及操作者由主機驗證後供應，範本無這些欄位。此檔只定義固定範本、權限代碼與彩排輸入判斷，
不接觸個資、SDK 或檔案資源。由雙目標測試核對標頭、資料列上限與位元組上限。
*/
namespace SpeechMessageProducts.GoodShepherd.Core.Import;

/// <summary>下載範本和驗證器共同使用的會友匯入格式，呼叫端可提供較低的列數上限。</summary>
public static class MemberImportTemplate
{
    /// <summary>固定三欄與順序，最後一欄是教會內既有的牧養節點代碼。</summary>
    public const string Header = "姓名,電話,牧養節點代碼";

    /// <summary>讀檔入口及核心驗證器都以原始位元組計算 2 MiB 上限。</summary>
    public const int MaximumBytes = 2 * 1024 * 1024;

    /// <summary>標準每批最多 1,000 列，資料列計數不含標頭。</summary>
    public const int DefaultRowLimit = 1000;

    /// <summary>F8 權限與 F12 彩排角色種子共用的固定功能代碼。</summary>
    public const string AccessFeature = "member-import";

    /// <summary>核對 03 §6 核准的彩排教會代碼範圍 g001 至 g049；租戶身分仍由呼叫端權威核對。</summary>
    public static bool IsRehearsalChurchCode(string? code) =>
        code is { Length: 4 } && code[0] == 'g' && code[1] == '0' &&
        code[2] is >= '0' and <= '4' && code[3] is >= '0' and <= '9' && (code[2] != '0' || code[3] != '0');
}
