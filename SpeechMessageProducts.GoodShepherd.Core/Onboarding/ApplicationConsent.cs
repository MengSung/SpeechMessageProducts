/*
 * 檔案整體說明
 *
 * 目的與定位：保存申請人已同意個資告知內容的版本及同意時間，對應
 * new_tenantapplication.new_consentversion 與 new_consenton。送件服務必須要求同意後才可建立案件。
 *
 * 主要功能與流程：建構時檢查版本為非空白且最多 16 個字元，時間必須明確為 UTC；物件只保存
 * 不可變字串與 DateTime 純值，時間應由伺服器時鐘產生，不能直接信任瀏覽器傳入值。
 *
 * 使用邊界與維護：此型別只是一筆操作範圍內的同意證據，不負責驗證告知頁內容、記錄 actor 或
 * 保存使用者身分。它不持有共享狀態、Session、SDK、快取或其他資源；儲存 adapter 需將欄位
 * 與同一申請原子寫入，失敗時不得回傳成功結果。版本長度應與 D365 schema 同步。
 */
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>已接受之個資告知版本與伺服器記錄的 UTC 同意時間。</summary>
public sealed class ApplicationConsent
{
    /// <summary>建立有效同意紀錄；缺少版本或非 UTC 時間會 fail closed。</summary>
    /// <param name="version">伺服器目前提供的告知版本，最長 16 個字元。</param>
    /// <param name="acceptedOnUtc">由伺服器時鐘取得且 Kind 必須為 Utc 的同意時間。</param>
    public ApplicationConsent(string version, DateTime acceptedOnUtc)
    {
#if NETFRAMEWORK
        if (version is null) throw new ArgumentNullException(nameof(version));
#else
        ArgumentNullException.ThrowIfNull(version);
#endif
        if (string.IsNullOrWhiteSpace(version) || version.Length > 16)
            throw new ArgumentException("A valid consent version is required.", nameof(version));
        if (acceptedOnUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Consent time must be UTC.", nameof(acceptedOnUtc));

        Version = version;
        AcceptedOnUtc = acceptedOnUtc;
    }

    /// <summary>伺服器配置的個資告知版本。</summary>
    public string Version { get; }

    /// <summary>伺服器記錄的同意 UTC 時間。</summary>
    public DateTime AcceptedOnUtc { get; }
}
