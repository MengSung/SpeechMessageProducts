/*
檔案整體說明
目的與定位：G1-7「我的資料」的唯讀權威查詢。F6 已驗證 LINE 身分並解析目前教會，再由本讀取器
以固定組織租約驗證當前 Channel、教會及相同身分的有效 Contact，任何範圍失效都回空。
主要功能與流程：只讀姓名、手機、生日、結婚紀念日、委身類型與教會小組所需欄位。關聯小組重用
本產品的同教會牧養歸屬判據，委身只用 Dataverse 的選項標籤。UserLocal 日期依該教會時區轉換；
沿既有生日規則將 1000 年視為未填。結果只有文字及日期，沒有 GUID、LINE 主體或 SDK 物件。
使用邊界與維護：時鐘、資料管理器與配發讀取器由 Host 借出。輸入與候選只在當次請求，無快取、計時器
或背景工作。同步 SDK 呼叫使用既有傳輸期限，取消時先等候返回並歸還租約，最後才可發布純值結果。
離線測試注入換綁、轉籍及跨教會小組，實際執行身分與資料 ACL 待測試站驗收。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>回傳當次已驗本人資料。缺少資料保留空值，不用假資料補齊。</summary>
/// <param name="ChurchName">已驗教會的顯示名稱。</param>
/// <param name="FullName">本教會 Contact 的姓名。</param>
/// <param name="Phone">本人 Contact 的手機。</param>
/// <param name="Birthday">依教會時區讀回的生日日期。</param>
/// <param name="Anniversary">依教會時區讀回的結婚紀念日。</param>
/// <param name="Group">已驗同教會小組的顯示名稱。</param>
/// <param name="Commitment">既有委身類型選項的顯示名稱。</param>
internal sealed record MemberProfile(string ChurchName, string FullName, string? Phone, DateOnly? Birthday,
    DateOnly? Anniversary, string? Group, string? Commitment)
{
    /// <summary>防止一般診斷插值公開本人資料。</summary>
    public override string ToString() => nameof(MemberProfile);
}

/// <summary>只讀當次 F6 actor 的 Contact，並重驗原 LINE 主體與目前組織和配發。</summary>
internal sealed class MemberProfileReader(IDataverseConnectionManager manager, MenuJobChannelAuthority channels,
    SchedulingOptions deployment, IChurchClock clock)
{
    /// <summary>消費當次已驗證的 F6 身分，正常範圍拒絕回空，服務故障交由 Host 處理。</summary>
    internal MemberProfile? Read(LiffActor actor, LiffIdentity identity, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
            service => ReadProfile(service, actor, identity, ct), ct);

    /// <summary>在單租約內確認配發、有效教會、原主體及資料列歸屬，最後才組裝本人純值資料。</summary>
    private MemberProfile? ReadProfile(IOrganizationService service, LiffActor actor, LiffIdentity identity, CancellationToken ct)
    {
        if (deployment.Product != GoodShepherd2Product.Name || identity.ExpiresAt <= clock.UtcNow ||
            channels.ReadCurrent(service, actor.TenantId, ct) is null)
            return null;

        var contact = service.Retrieve("contact", actor.ContactId, new ColumnSet("statecode", "parentcustomerid",
            "new_lineid", "fullname", "mobilephone", "birthdate", "anniversary", "new_cell_list_contact", "customertypecode"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != actor.ContactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var churchId } ||
            churchId != actor.TenantId || !Equals(contact.GetAttributeValue<string>("new_lineid"), identity.UserId))
            return null;

        var church = service.Retrieve("account", churchId,
            new ColumnSet("statecode", "new_istenant", "new_istesttenant", "new_product", "name", "new_timezone"));
        ct.ThrowIfCancellationRequested();
        if (church is not { LogicalName: "account" } || church.Id != churchId ||
            church.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            church.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: 100000001 } ||
            church.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: 100000001 } ||
            !Equals(church.GetAttributeValue<string>("new_product"), deployment.Product))
            return null;

        var zone = church.GetAttributeValue<string>("new_timezone");
        if (string.IsNullOrWhiteSpace(zone)) zone = "Asia/Taipei";
        var lookup = contact.GetAttributeValue<EntityReference>("new_cell_list_contact");
        var group = D365PastoralGroupAuthority.ReadGroup(service, lookup, churchId, ct).HasValue
            ? BoundedText(lookup!.Name, 200) : null;
        return identity.ExpiresAt <= clock.UtcNow ? null : new MemberProfile(
            BoundedText(church.GetAttributeValue<string>("name"), 200) ?? throw InvalidProfile(),
            BoundedText(contact.GetAttributeValue<string>("fullname"), 160) ?? throw InvalidProfile(),
            BoundedText(contact.GetAttributeValue<string>("mobilephone"), 50),
            ReadDate(contact, "birthdate", zone),
            ReadDate(contact, "anniversary", zone),
            group,
            contact.FormattedValues.TryGetValue("customertypecode", out var label) ? BoundedText(label, 200) : null);
    }

    /// <summary>依已發布的 UserLocal 日期欄契約，將 SDK UTC 值轉為教會日期，不使用瀏覽器或伺服器時區。</summary>
    private DateOnly? ReadDate(Entity row, string field, string zone)
    {
        if (!row.Attributes.TryGetValue(field, out var stored) || stored is null) return null;
        if (stored is not DateTime value || value.Kind == DateTimeKind.Local) throw InvalidProfile();
        if (value == default || value.Year == ContactAnniversaryRule.UnknownYear) return null;
        return DateOnly.FromDateTime(clock.ToChurchTime(DateTime.SpecifyKind(value, DateTimeKind.Utc), zone));
    }

    /// <summary>空值保持未填，非法或過長欄位阻止整份回應，避免發佈部分資料。</summary>
    private static string? BoundedText(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > maximum || value.Any(char.IsControl)) throw InvalidProfile();
        return value;
    }

    /// <summary>固定診斷不包含本人資料、scope 或資料庫原值。</summary>
    private static InvalidOperationException InvalidProfile() => new("無法確認本人資料的完整來源。");
}
