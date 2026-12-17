/*
檔案整體說明
目的與定位：好牧人傳統導覽的伺服器核對層，僅查測試組織的自訂元件、角色權限及系統公開檢視，不讀會友業務欄位。
主要功能與流程：比對唯一預設站台地圖與工作中內容，其他應用程式只算指紋，因為平台發布可能涵蓋其他待發導覽。
檢查實體入口的現有圖檔和啟用檢視，只有區域圖檔可列為待建立。每次重查複本管理員與三個 F12 主體的有效權限，
計畫只雜湊通過檢查的主體識別與順序，不保存權限集合。執行前再次核對，拒絕草稿刪除狀態或超出預期的存取權限。
本工具不修改安全角色、儲存登入名稱或取得使用者憑證。
使用邊界與維護：每種查詢都有數量上限，超限、重複、未授權、非預期資料均中斷；SDK 由外層單次租約持有。
每次 SDK 呼叫檢查取消，傳輸仍受連線逾時限制。人員 ID 與權限集合只在該次核對存活，不對外寫入或跨請求快取。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>把有限的伺服器讀回結果投影成單次操作的必要值，不向外保留 CRM 實體或連線。</summary>
internal static partial class Gs2Navigation
{
    private static readonly Guid MapId = new("f482e688-3412-e511-a5bb-00155d006905");

    /// <summary>預設導覽的內容及樂觀版本。其他應用只保留雜湊，供寫入前後檢查範圍。</summary>
    private sealed record Snapshot(string Xml, string Version, string Apps, string Draft, string DraftVersion);

    private static Entity[] Rows(IOrganizationService sdk, QueryExpression query, CancellationToken ct, bool pending = false)
    {
        ct.ThrowIfCancellationRequested();
        var data = pending
            ? ((RetrieveUnpublishedMultipleResponse)sdk.Execute(new RetrieveUnpublishedMultipleRequest { Query = query })).EntityCollection
            : sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (data.MoreRecords || data.Entities.Count >= query.TopCount || data.Entities.Any(x => x.Id == Guid.Empty || x.LogicalName != query.EntityName) ||
            data.Entities.Select(x => x.Id).Distinct().Count() != data.Entities.Count)
            throw new InvalidDataException();
        return data.Entities.ToArray();
    }

    /// <summary>已發布圖必須有效。兩份同文應為同版，異文只准未發布狀態，後續仍須逐字核對唯一候選，不能放行待刪除狀態。</summary>
    internal static bool ValidState(int? published, int? working, bool sameText, bool sameVersion) =>
        published == 0 && (sameText ? working == 0 && sameVersion : working == 1);

    private static Snapshot ReadMap(IOrganizationService sdk, CancellationToken ct)
    {
        // 9.1 的單筆 RetrieveUnpublished 不支援 sitemap。Multiple 同時回傳其他應用，不能取第一筆。
        var query = new QueryExpression("sitemap")
        {
            TopCount = 25, ColumnSet = new ColumnSet("sitemapxml", "isappaware", "componentstate", "versionnumber")
        };
        var current = Rows(sdk, query, ct).Single(e => e.Id == MapId && e.GetAttributeValue<bool?>("isappaware") == false);
        var all = Rows(sdk, query, ct, true);
        var work = all.Single(e => e.Id == MapId && e.GetAttributeValue<bool?>("isappaware") == false);
        var others = all.Where(e => e.Id != MapId).OrderBy(e => e.Id).ToArray();
        var xml = current.GetAttributeValue<string>("sitemapxml");
        var draft = work.GetAttributeValue<string>("sitemapxml");
        if (string.IsNullOrEmpty(xml) || string.IsNullOrWhiteSpace(current.RowVersion) ||
            string.IsNullOrEmpty(draft) || string.IsNullOrWhiteSpace(work.RowVersion) ||
            !ValidState(current.GetAttributeValue<OptionSetValue>("componentstate")?.Value,
                work.GetAttributeValue<OptionSetValue>("componentstate")?.Value, draft == xml, work.RowVersion == current.RowVersion) ||
            others.Length != 4 || others.Any(e => e.GetAttributeValue<bool?>("isappaware") != true ||
                e.GetAttributeValue<OptionSetValue>("componentstate")?.Value != 0 || string.IsNullOrEmpty(e.GetAttributeValue<string>("sitemapxml"))))
            throw new InvalidDataException();
        var apps = Hash(string.Concat(others.Select(e => e.Id.ToString("D") + Hash(e.GetAttributeValue<string>("sitemapxml")))));
        return new Snapshot(xml, current.RowVersion, apps, draft, work.RowVersion);
    }

    private static string CheckAccess(IOrganizationService sdk, XElement catalog, CancellationToken ct)
    {
        var users = new QueryExpression("systemuser") { TopCount = 32, ColumnSet = new ColumnSet(false) };
        users.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
        var enabled = Rows(sdk, users, ct);
        // 以 System Administrator 範本識別直接指派。複本不預期同主體多重管理角色，重複列依 Rows 的規則中止。
        var role = users.AddLink("systemuserroles", "systemuserid", "systemuserid").AddLink("role", "roleid", "roleid");
        role.LinkCriteria.AddCondition("roletemplateid", ConditionOperator.Equal, new Guid("627090ff-40a3-4053-8790-584edc5be201"));
        var admins = Rows(sdk, users, ct).Select(u => u.Id).ToHashSet();
        // 沿用 F12MinimalRoleGrant 的固定測試範圍，僅查詢這三位的帳號對應，其他人的名稱不讀取。
        var f12 = new QueryExpression("systemuser") { TopCount = 4, ColumnSet = new ColumnSet("domainname") };
        f12.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
        f12.Criteria.AddCondition("domainname", ConditionOperator.In,
            @"SPEECHMESSAGE\gs2f12exec", @"SPEECHMESSAGE\gs2f12op", @"SPEECHMESSAGE\gs2f12deny");
        var testers = Rows(sdk, f12, ct).ToDictionary(e => e.GetAttributeValue<string>("domainname"), e => e.Id,
            StringComparer.OrdinalIgnoreCase);
        if (testers.Count != 3 || !testers.Values.ToHashSet().SetEquals(enabled.Select(e => e.Id).Except(admins)))
            throw new InvalidDataException();
        var denied = testers[@"SPEECHMESSAGE\gs2f12deny"];
        var query = new QueryExpression("privilege") { TopCount = 250, ColumnSet = new ColumnSet("name") };
        query.Criteria.FilterOperator = LogicalOperator.Or;
        query.Criteria.AddCondition("name", ConditionOperator.Like, "prvReadnew[_]%");
        query.Criteria.AddCondition("name", ConditionOperator.Equal, "prvWriteCustomization");
        var all = Rows(sdk, query, ct).ToDictionary(e => e.GetAttributeValue<string>("name"), e => e.Id, StringComparer.OrdinalIgnoreCase);
        var scope = catalog.Descendants("Entry").Select(x => all["prvRead" + Value(x, "entity")]).ToHashSet();
        var write = all["prvWriteCustomization"];
        ct.ThrowIfCancellationRequested();
        var metadata = ((RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
        {
            LogicalName = "sitemap", EntityFilters = EntityFilters.Entity | EntityFilters.Privileges
        })).EntityMetadata;
        if (metadata.IsOptimisticConcurrencyEnabled != true || !metadata.Privileges.Any(p =>
            p.Name == "prvWriteCustomization" && p.PrivilegeId == write && p.PrivilegeType == PrivilegeType.Write) ||
            scope.Count != 94 || admins.Count != 2 || enabled.Length != 5 || !admins.IsSubsetOf(enabled.Select(u => u.Id)))
            throw new InvalidDataException();
        var marker = all["prvReadnew_f12execute"];
        foreach (var user in enabled)
        {
            ct.ThrowIfCancellationRequested();
            var response = (RetrieveUserPrivilegesResponse)sdk.Execute(new RetrieveUserPrivilegesRequest { UserId = user.Id });
            var rights = response.RolePrivileges.Select(p => p.PrivilegeId).ToHashSet();
            // 兩個既有測試身分只讀 F12 執行旗標，沒有客製化寫權；不得因導覽擴大到其他資料。
            if (admins.Contains(user.Id)
                ? !rights.Contains(write) || !scope.IsSubsetOf(rights)
                : rights.Contains(write) || rights.Contains(marker) != (user.Id != denied) ||
                    scope.Any(id => id != marker && rights.Contains(id)))
                throw new InvalidDataException();
        }
        ct.ThrowIfCancellationRequested();
        return Hash(string.Join(",", admins.Order().Concat(testers.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).Select(k => k.Value))));
    }

    private static void CheckViews(IOrganizationService sdk, XElement catalog, CancellationToken ct)
    {
        var set = catalog.Descendants("Entry").Select(x => Value(x, "entity")).ToHashSet(StringComparer.Ordinal);
        var query = new QueryExpression("savedquery") { TopCount = 95, ColumnSet = new ColumnSet("returnedtypecode") };
        query.Criteria.AddCondition("returnedtypecode", ConditionOperator.In, set.Cast<object>().ToArray());
        query.Criteria.AddCondition("isdefault", ConditionOperator.Equal, true);
        query.Criteria.AddCondition("querytype", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        foreach (var row in Rows(sdk, query, ct))
            if (!set.Remove(row.GetAttributeValue<string>("returnedtypecode"))) throw new InvalidDataException();
        if (set.Count != 0) throw new InvalidDataException();
    }

    private static bool MatchesPng(Entity row, string expectedHash) =>
        row.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value == 5 &&
        row.GetAttributeValue<string>("content") is { Length: > 0 and <= 16384 } data &&
        Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(data))) == expectedHash;

    private static Dictionary<string, byte[]> CheckImages(IOrganizationService sdk, XElement catalog, CancellationToken ct)
    {
        var hashes = catalog.Descendants("Entry").ToDictionary(
            x => IconPrefix + Value(x, "entity") + "_32.png", x => Value(x, "iconHash"), StringComparer.Ordinal);
        foreach (var area in catalog.Elements("Area")) hashes.Add(AreaPrefix + ImageName(area), Value(area, "sha256"));
        var query = new QueryExpression("webresource")
        {
            TopCount = 105, ColumnSet = new ColumnSet("name", "webresourcetype", "content")
        };
        query.Criteria.AddCondition("name", ConditionOperator.In, hashes.Keys.Cast<object>().ToArray());
        Dictionary<string, Guid> Read(bool pending)
        {
            var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var row in Rows(sdk, query, ct, pending))
            {
                var name = row.GetAttributeValue<string>("name");
                if (!MatchesPng(row, hashes[name]))
                    throw new InvalidDataException();
                result.Add(name, row.Id);
            }
            return result;
        }
        var live = Read(false);
        var draft = Read(true);
        if (live.Count != draft.Count || live.Any(k => draft.GetValueOrDefault(k.Key) != k.Value)) throw new InvalidDataException();
        var missing = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var item in hashes.Where(h => !live.ContainsKey(h.Key)))
        {
            if (!item.Key.StartsWith(AreaPrefix, StringComparison.Ordinal)) throw new InvalidDataException();
            var bytes = ReadAsset(Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "webresources", item.Key), 10240);
            if (Convert.ToHexString(SHA256.HashData(bytes)) != item.Value) throw new InvalidDataException();
            missing.Add(item.Key, bytes);
        }
        return missing;
    }
}
