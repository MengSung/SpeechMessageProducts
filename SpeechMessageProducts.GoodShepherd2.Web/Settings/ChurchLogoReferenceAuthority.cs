/*
檔案整體說明
目的與定位：C-036 教會 Logo 回收前的 D365 唯讀查證，驗證教會識別設定與 F5 帳戶欄位。
主要功能與流程：從 Host 固定部署核對產品與組織，借同一短期租約查測試帳戶與已發布設定鍵，
比對兩處目前 Logo，再確認該素材網址來自固定公開根與本教會目錄。兩處都明確沒有 Logo 才回空。
恢復已發起作業時，另在同一租約重驗 Contact 及原作業、網址、完整摘要，符合才回傳設定版本。
使用邊界與維護：固定組織、教會正式主鍵、帳戶的好牧人 2.0 產品欄、測試租戶旗標與唯一設定列全數驗證。
無法證明帳戶產品歸屬時不讀取教會設定，避免回收或恢復工作跨到其他產品。SDK 讀取完整返回
並歸還租約後才交付純值，遇取消、缺列或不一致直接結束。無背景工作、跨教會快取、檔案 I/O、
LINE 或 D365 寫入。回收查核只涵蓋兩個當前來源，未涵蓋其他引用或發布互斥。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Assets;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>借用固定好牧人部署與既有 CRM 管理器，查證當前教會 Logo 的兩個 D365 來源。</summary>
/// <param name="manager">Host 唯一持有的 Dataverse 管理器。單次租約由既有共用守門歸還。</param>
/// <param name="organizationId">受信任部署指定的測試組織，以當次 WhoAmI 確認。</param>
/// <param name="assets">已由 F7 Host 固定的公開部署組態，不以資料列或請求選擇來源。</param>
internal sealed class ChurchLogoReferenceAuthority(IDataverseConnectionManager manager, Guid organizationId, AssetOptions assets)
{
    /// <summary>查證權威設定及帳戶標誌一致。只有有效設定與帳戶都無標誌才回空，所有未明情況拋錯。</summary>
    /// <param name="scope">受信任工作提供的單一教會範圍，仍須和部署及資料列比對。</param>
    /// <param name="ct">單次合作取消。同步 SDK 返回且租約歸還後才離開此方法。</param>
    /// <returns>當前已核對的公開素材。呼叫端仍須處理發布競爭及未明作業。</returns>
    internal ChurchLogoRevision? ReadCommitted(JobScope scope, CancellationToken ct) =>
        ReadCurrent(scope, null, ct).Revision;

    /// <summary>讀回已發起的同教會作業。只有原作業識別及原素材完全相符才回傳設定，不送出重試寫入。</summary>
    /// <param name="scope">Host 已固定的產品、組織及教會。</param>
    /// <param name="actor">當次通過 F8 修改權限的操作者，租約內仍須重驗正式 Contact。</param>
    /// <param name="operationId">平台登記的原伺服器作業識別。</param>
    /// <param name="expected">原平台素材登記在同教會檔案讀回核對的內容及網址。</param>
    /// <param name="ct">唯讀查證的原回呼取消訊號，租約及同步讀取須先排空。</param>
    /// <returns>權威相符的版本，或讀回成功但不能證明目前版本屬原作業時的空值。</returns>
    internal TenantSettingValue? ReadCommittedOperation(JobScope scope, Actor actor, Guid operationId, PublicAsset expected,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        var (current, revision) = ReadCurrent(scope, actor, ct);
        return revision is not null && revision.IsOperation(operationId) &&
            revision.PublicUrl == expected.Url.AbsoluteUri && revision.Asset.Sha256 == expected.Sha256
            ? current
            : null;
    }

    /// <summary>確認帳戶歸屬固定產品後查兩處權威來源，只回傳脫離 SDK 的純值。恢復作業一律先驗操作者。</summary>
    private (TenantSettingValue Current, ChurchLogoRevision? Revision) ReadCurrent(JobScope scope, Actor? actor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ct.ThrowIfCancellationRequested();
        if (organizationId == Guid.Empty || scope.OrganizationId != organizationId ||
            scope.Product != GoodShepherd2Product.Name || scope.TenantId is not Guid church || church == Guid.Empty)
            throw InconsistentReference();
        if (actor is not null && (actor.TenantId != church || actor.Product != scope.Product || actor.ContactId == Guid.Empty))
            throw InconsistentReference();

        var source = assets.PublicBaseUrl;
        if (!source.IsAbsoluteUri || source.Scheme != Uri.UriSchemeHttps || source.AbsolutePath != "/assets/" ||
            source.UserInfo.Length != 0 || source.Query.Length != 0 || source.Fragment.Length != 0)
            throw InconsistentReference();

        return GoodShepherd2SchedulingCrmLease.Execute<(TenantSettingValue, ChurchLogoRevision?)>(manager, organizationId, service =>
        {
            if (actor is not null)
                D365TenantSettingsStore.VerifyActor(service, actor);
            ct.ThrowIfCancellationRequested();
            const int yes = 100000001;
            var account = service.Retrieve("account", church,
                new ColumnSet("statecode", "new_istenant", "new_istesttenant", "new_product", "new_logourl"));
            if (account is not { LogicalName: "account" } || account.Id != church ||
                !account.Attributes.TryGetValue("new_product", out var product) ||
                product is not string productName || productName != GoodShepherd2Product.Name ||
                account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != yes ||
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != yes)
                throw InconsistentReference();

            ct.ThrowIfCancellationRequested();
            D365TenantSettingsStore.VerifyPublishedKey(service, D365TenantSettingsStore.EntityName,
                "new_ak_tenantsetting", "new_settingkey", requireConcurrency: false);
            ct.ThrowIfCancellationRequested();
            var row = D365TenantSettingsStore.ReadCurrent(service, church, SettingKeys.ChurchIdentity)
                ?? throw InconsistentReference();
            ct.ThrowIfCancellationRequested();
            var current = D365TenantSettingsStore.ReadValue(row, organizationId, church, SettingKeys.ChurchIdentity);
            var revision = ChurchLogoRevision.ReadCommittedOrAbsent(organizationId, church, current);
            var accountUrl = account.GetAttributeValue<string>("new_logourl");
            if (revision is null)
                return string.IsNullOrEmpty(accountUrl) ? (current, null) : throw InconsistentReference();

            var leaf = Path.GetFileName(revision.Asset.Url.AbsolutePath);
            var expectedUrl = new Uri(source, $"{GoodShepherd2Product.Name}/{church:N}/{leaf}").AbsoluteUri;
            if (revision.PublicUrl != accountUrl || revision.PublicUrl != expectedUrl)
                throw InconsistentReference();

            return (current, revision);
        }, ct);
    }

    /// <summary>以固定診斷拒絕不完整的權威讀回，避免保存素材網址、教會或 SDK 回應本文。</summary>
    private static InvalidOperationException InconsistentReference() => new("無法證實兩個來源的教會 Logo 一致。");
}
