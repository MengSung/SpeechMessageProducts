/*
檔案整體說明
目的與定位：由財政部閘道的可信測試部署讀取單一賣方、單一金鑰版次的 User Secrets。
主要功能與流程：組合根載入專用秘密來源，每次藉賣方穩定 ID、版次及受控參照定位 AppID 與 APIKey。
使用邊界與維護：不得合併一般設定、環境變數或來自請求的身分。這個快照由測試主機擁有，僅在主機存活期間保存配置，無檔案監看或回呼。
部署須先以獨立參照準備新材料，重新啟動取得新快照，再在 SQL 中輪替版次。借出的 UTF-8 緩衝由單次租約清零。主機關閉時處置配置提供者。
*/
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Sellers;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>專以核定測試部署的 User Secrets 提供受版次保護的賣方材料。</summary>
public sealed class UserSecretsSellerSecretSource : ISellerSecretSource, IDisposable
{
    private readonly ConfigurationRoot _settings;

    /// <summary>從專用秘密識別載入同一個不可變部署快照，由呼叫端擁有並處置。</summary>
    public UserSecretsSellerSecretSource()
    {
        _settings = (ConfigurationRoot)new ConfigurationBuilder()
            .AddUserSecrets(PlatformApiRegistration.UserSecretsId, reloadOnChange: false)
            .Build();
    }

    /// <summary>讀取一組隔離的有效材料並配置單次專用緩衝。缺欄、越界與非測試賣方皆拒絕。</summary>
    /// <param name="scope">由當次 SQL 及輪替鎖保護的賣方範圍。</param>
    /// <param name="epoch">呼叫端已重新核對的資料庫版次。</param>
    /// <param name="reference">不得含會更改組態路徑的分隔符號。</param>
    /// <returns>只包含這組賣方鍵的材料，或欠缺時的空值。</returns>
    public (string AppId, byte[] ApiKey)? Read(SellerScope scope, long epoch, string reference)
    {
        if (scope.Kind != SellerKind.Platform || scope.SellerId == Guid.Empty || scope.TenantId is not null
            || epoch < 0 || reference is not { Length: > 0 and <= 160 }
            || !reference.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            return null;
        }

        var prefix = "Invoicing:SellerCredentials:" + scope.SellerId.ToString("N") + ":"
            + epoch.ToString(CultureInfo.InvariantCulture) + ":" + reference;
        var appId = _settings[prefix + ":AppId"];
        var apiKey = _settings[prefix + ":ApiKey"];
        if (string.IsNullOrWhiteSpace(appId) || appId.Length > 256 || string.IsNullOrWhiteSpace(apiKey)
            || Encoding.UTF8.GetByteCount(apiKey) > 1024)
        {
            return null;
        }

        return (appId, Encoding.UTF8.GetBytes(apiKey));
    }

    /// <summary>結束部署配置提供者的擁有期。已借出的材料仍由原操作租約清理。</summary>
    public void Dispose() => _settings.Dispose();
}
