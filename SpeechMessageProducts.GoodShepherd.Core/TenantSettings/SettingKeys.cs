/*
檔案整體說明

目的與定位：定義好牧人 2.0 G1-6 共用的設定鍵。管理中心、領域服務與後續權威資料讀取器
使用相同鍵識別五張設定卡及需要獨立讀取的功能預設。

主要功能與流程：依精確的固定代碼驗證來源欄位與寫入候選。未知鍵、大小寫差異與尾端空白
均不接受，避免同一教會相同設定在資料庫及消費端被當作不同識別。

使用邊界與維護：固定代碼不得從卡片名稱或 HTTP 路徑推導。鍵本身不表示授權，也不決定
資料來源或版本。此型別只含常數與純判斷，無使用者資料、快取或可清理資源。
*/
#nullable enable

namespace SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

/// <summary>G1-6 設定卡與功能預設使用的固定持久化鍵。</summary>
public static class SettingKeys
{
    /// <summary>卡 1 教會顯示名稱、Logo 版本、署名與主題色。</summary>
    public const string ChurchIdentity = "church-identity";

    /// <summary>卡 2 委身類型、職分與對應選單組合的設定。</summary>
    public const string CommitmentsAndOffices = "commitments-and-offices";

    /// <summary>卡 3 可自訂的牧養層名，正式節點由牧養樹來源管理。</summary>
    public const string PastoralStructure = "pastoral-structure";

    /// <summary>卡 4 奉獻類別介面的設定，正式奉獻類別資料仍由既有領域模組管理。</summary>
    public const string OfferingCategories = "offering-categories";

    /// <summary>卡 5 對出席、生日及紀念日適用的祝福設定。</summary>
    public const string Blessing = "blessing";

    /// <summary>關懷功能的可調整門檻。</summary>
    public const string CareThresholds = "care-thresholds";

    /// <summary>颱風停班情境適用的設定。</summary>
    public const string TyphoonHandling = "typhoon-handling";

    /// <summary>服事功能採用的教會預設值。</summary>
    public const string ServiceDefaults = "service-defaults";

    /// <summary>回報精確代碼是否已由產品登錄，供來源篩選與寫入守門。</summary>
    /// <param name="key">待核對的設定代碼，不自動修整或轉換大小寫。</param>
    /// <returns>只有精確相符的固定代碼回傳 true。</returns>
    public static bool IsSupported(string? key) =>
        key is ChurchIdentity or CommitmentsAndOffices or PastoralStructure or OfferingCategories
            or Blessing or CareThresholds or TyphoonHandling or ServiceDefaults;
}
