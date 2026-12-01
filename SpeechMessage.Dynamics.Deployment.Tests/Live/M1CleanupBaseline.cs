/*
檔案整體說明
目的與定位：三大產品共通層 M1 的四租戶清理基線。建立測試租戶前與 F12 清理後各讀一次核定的兩個組織及兩個 Channel。
主要功能與流程：逐組織驗伺服器身分，只取有界單頁的正式主鍵，並查核定 Channel 的宮格與 alias。每輪首次寫入前用既有證據 writer 原子保存雙組織基線；清理後讀回同一收據逐組織比較，不能以兩環境加總抵銷。
使用邊界與維護：呼叫端須持測試資源鎖、排空發送與清理工作，並以獨立 LINE client 證明該憑證屬核定測試 Channel 才呼叫。本檔只借用已核身 LINE client，不推播、不解除宮格、不讀姓名或帳密。資料庫筆數驗回須與本輪精確 ID 清理證據一併使用。
資源及驗證：每次 D365 讀回擁有自己的 SDK 租約，它在開始 LINE 查詢前即關閉。傳輸逾時由外層 connector 與 LINE owner 保證；取消不遺棄在途傳輸。正式主鍵與 provider ID 僅在各次驗證當中保留，快照只有組織、公開 Channel 及計數。已保存的純值證據由本輪維護者留存，所有讀取 FileStream 在完成或失敗時關閉。離線驗證分頁、重複、缺漏、收據不覆寫及讀回歧異，未以合成輸出宣稱實機通過。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單一核定組織與 Channel 的 M1 基線。不保留資料列及 SDK 網路物件。</summary>
/// <param name="Organization">連線後驗回的核定測試組織。</param>
/// <param name="OrganizationId">與 SDK 實際登入比對的權威組織鍵。</param>
/// <param name="Channel">外層以供應商身分驗證對應的公開測試 Channel 鍵。</param>
/// <param name="Accounts">已完整列出的帳戶數。</param>
/// <param name="Contacts">已完整列出的聯絡人數。</param>
/// <param name="AvailableSlots">核定組織可用的正式名額數。</param>
/// <param name="SlotRequests">配發及釋放申請的完整筆數。</param>
/// <param name="Sends">推播結果包含拒絕的完整筆數。</param>
/// <param name="Approvals">核定好牧人審核單筆數。好管家不建立審核單，固定為零。</param>
/// <param name="Menus">核定 Channel 的唯一宮格數。</param>
/// <param name="Aliases">同一 Channel 的唯一 alias 數。</param>
internal sealed record M1CleanupBaseline(string Organization, Guid OrganizationId, string Channel,
    int Accounts, int Contacts, int AvailableSlots, int SlotRequests, int Sends, int Approvals, int Menus, int Aliases)
{
    private const string Shepherd = "goodshepherd20";
    private const string Butler = "construction";
    private const int MaximumRows = 5_000;
    private const int MaximumLineRows = 1_000;

    /// <summary>
    /// 僅對兩個核定測試組織取基線。LINE client 由呼叫端事先對核定測試 Channel 驗明，
    /// 有故障或取消時保持外層排空及原有證據，不向別的組織或 Channel 回落。
    /// </summary>
    internal static async Task<M1CleanupBaseline> ReadAsync(OrganizationDefinition target, Guid organizationId, string channel,
        IOrganizationConnector connector, ILineMessagingClient verifiedTestChannel, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(verifiedTestChannel);
        ct.ThrowIfCancellationRequested();
        if (target is not { Kind: "test" } || string.IsNullOrWhiteSpace(target.Host) ||
            !IsApprovedScope(target.Name, organizationId, channel))
            throw Rejected();

        int accounts, contacts, slots, requests, sends, approvals;
        using (var lease = connector.Connect(target.Name))
        {
            var service = lease.Service;
            ProductionGuard.VerifyServer(service, target, ct);
            ct.ThrowIfCancellationRequested();
            if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity ||
                identity.OrganizationId != organizationId)
                throw Rejected();

            accounts = Count("account");
            contacts = Count("contact");
            slots = Count("new_channelslot");
            requests = Count("new_slotrequest");
            sends = Count(F5PushLiveRecordProof.EntityName);
            approvals = target.Name == Shepherd ? Count("new_approval") : 0;

            int Count(string entity)
            {
                ct.ThrowIfCancellationRequested();
                var query = new QueryExpression(entity)
                {
                    ColumnSet = new ColumnSet(entity + "id"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = MaximumRows }
                };
                if (entity == "new_channelslot")
                    query.Criteria.AddCondition("new_slotstatus", ConditionOperator.Equal, 100000000);
                var rows = service.RetrieveMultiple(query);
                ct.ThrowIfCancellationRequested();
                return CountRows(rows, entity);
            }
        }

        ct.ThrowIfCancellationRequested();
        var menus = await verifiedTestChannel.GetRichMenuListAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var menuCount = CountLineIds(menus?.Select(menu => menu?.RichMenuId));
        var aliases = await verifiedTestChannel.GetRichMenuAliasListAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var aliasCount = CountLineIds(aliases?.Aliases?.Select(alias => alias?.RichMenuAliasId));
        return new(target.Name, organizationId, channel, accounts, contacts, slots, requests, sends, approvals, menuCount, aliasCount);
    }

    /// <summary>
    /// 在本輪第一個租戶寫入前，於核定證據根原子保存完整基線。既有檔代表原回合須先對帳。
    /// 只保存組織、公開 Channel 及計數，寫入完成即關閉檔案。
    /// </summary>
    internal static string SaveBefore(string root, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler)
    {
        RequireRestored(shepherd, butler, shepherd, butler);
        var name = GetReceiptName(root, run);
        return SchemaFiles.WriteNew(root, name, new Receipt(run, shepherd, butler));
    }

    /// <summary>
    /// 清理後從同一回合的原始收據讀取基線，並比較目前兩組織的獨立讀回。
    /// 不重建缺失證據，不覆寫原檔，亦不執行資料清理。
    /// </summary>
    internal static void VerifyAfter(string root, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler)
    {
        var before = LoadBefore(root, run);
        RequireRestored(before.Shepherd, before.Butler, shepherd, butler);
    }

    /// <summary>使用不可覆寫的原收據還原純值基線，只允許同回合及完整計數，離開即釋放讀者。</summary>
    internal static (M1CleanupBaseline Shepherd, M1CleanupBaseline Butler) LoadBefore(string root, Guid run)
    {
        var path = Path.Combine(root, GetReceiptName(root, run));
        Receipt before;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var document = JsonDocument.Parse(stream,
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            before = document.RootElement.Deserialize<Receipt>(StrictReceiptJson) ?? throw Rejected();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw new InvalidDataException("M1 cleanup baseline receipt could not be read.", failure);
        }

        if (before.Run != run) throw Rejected();
        RequireRestored(before.Shepherd, before.Butler, before.Shepherd, before.Butler);
        return (before.Shepherd, before.Butler);
    }

    /// <summary>只接受可信呼叫端的絕對證據根及非空回合鍵，拒絕連結及其他名稱。</summary>
    private static string GetReceiptName(string root, Guid run)
    {
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty) throw Rejected();
        var name = run.ToString("N") + ".baseline-before.json";
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(root, name));
        return name;
    }

    /// <summary>收據不接受任何缺失計數，即使缺失欄位的 CLR 預設值與實機讀回相同。</summary>
    private static readonly JsonSerializerOptions StrictReceiptJson = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>本輪唯一寫前收據，沒有資料列內容、憑證或使用者識別。</summary>
    private sealed record Receipt(Guid Run, M1CleanupBaseline Shepherd, M1CleanupBaseline Butler);

    /// <summary>前後需對應同一對組織及各自 Channel。逐欄比對，不能用總和或僅一個產品通過。</summary>
    internal static void RequireRestored(M1CleanupBaseline shepherdBefore, M1CleanupBaseline butlerBefore,
        M1CleanupBaseline shepherdAfter, M1CleanupBaseline butlerAfter)
    {
        if (shepherdBefore is not { Organization: Shepherd } || butlerBefore is not { Organization: Butler } ||
            !IsApprovedScope(shepherdBefore.Organization, shepherdBefore.OrganizationId, shepherdBefore.Channel) ||
            !IsApprovedScope(butlerBefore.Organization, butlerBefore.OrganizationId, butlerBefore.Channel) ||
            shepherdBefore.OrganizationId == butlerBefore.OrganizationId ||
            !HasValidCounts(shepherdBefore) || !HasValidCounts(butlerBefore) || butlerBefore.Approvals != 0 ||
            shepherdBefore != shepherdAfter || butlerBefore != butlerAfter)
            throw Rejected();
    }

    /// <summary>收據內每項筆數均須落在實際唯讀入口能完整驗證的容量內。</summary>
    private static bool HasValidCounts(M1CleanupBaseline value) =>
        InDbRange(value.Accounts) && InDbRange(value.Contacts) && InDbRange(value.AvailableSlots) &&
        InDbRange(value.SlotRequests) && InDbRange(value.Sends) && InDbRange(value.Approvals) &&
        value.Menus is >= 0 and <= MaximumLineRows && value.Aliases is >= 0 and <= MaximumLineRows;

    /// <summary>資料庫單頁可完整容納的計數為零到上限，負數或部分清單不可充當證據。</summary>
    private static bool InDbRange(int count) => count is >= 0 and <= MaximumRows;

    /// <summary>核對 M1 預期的組織與公開 Channel 形狀。好管家的實際唯一鍵仍由 caller 先核身。</summary>
    private static bool IsApprovedScope(string organization, Guid organizationId, string channel) =>
        organizationId != Guid.Empty && (organization switch
        {
            Shepherd => channel == F5PushLiveRecordProof.Channel,
            Butler => channel is { Length: 10 } && channel.All(char.IsAsciiDigit) && channel != F5PushLiveRecordProof.Channel,
            _ => false
        });

    /// <summary>只接受有界完整頁及本實體的唯一正式主鍵。穩定鍵只留在這次計數使用。</summary>
    internal static int CountRows(EntityCollection? rows, string entity)
    {
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumRows)
            throw Rejected();

        var ids = new HashSet<Guid>(rows.Entities.Count);
        foreach (var row in rows.Entities)
            if (row is null || row.LogicalName != entity || row.Id == Guid.Empty || !ids.Add(row.Id))
                throw Rejected();
        return ids.Count;
    }

    /// <summary>空集合可計零；不存在的回應、重複識別及超出容量的清單一律拒絕，不輸出任何值。</summary>
    internal static int CountLineIds(IEnumerable<string?>? ids)
    {
        if (ids is null) throw Rejected();
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
            if (unique.Count == MaximumLineRows || string.IsNullOrWhiteSpace(id) || id.Length > 128 || !unique.Add(id))
                throw Rejected();
        return unique.Count;
    }

    /// <summary>範圍、完整性或還原不符時走相同的固定分類，保留個別證據於原 owner。</summary>
    private static InvalidDataException Rejected() => new("M1 cleanup baseline could not be verified.");
}
