/*
檔案整體說明
目的與定位：F8 資料實機案例共用的入場與精確讀回邊界。編排者在載入組織組態前借用核定鎖，在操作前以已驗證 SDK 提供資料列。
主要功能與流程：鎖只讀取固定 lane／包別，拒絕舊制 test-env.lock 與不完整格式；逾時協調屬外層。授權案例須精確比對固定結果原因，不接受讓入口拒絕掩蓋資料邊界的結果。查詢限制為固定數量加一，並核對所有正式主鍵、表型及是否有下一頁；核對清冊時逐筆比對正式 ID，允許同名資料。
使用邊界與維護：鎖 owner 是外層命令，本檔只持有唯讀 handle，外層在所有 SDK 排空後 Dispose。查詢只借用當次已驗組織的服務，不快取列、秘密、使用者或租戶狀態。
失敗與驗證：失敗即拒絕發出下一步，缺檔只在明確不存在時接受，鎖失敗關閉當輪 handle。取消在同步 SDK 前後檢查，已進入 SDK 後等待它真正返回。離線測試核對錯鎖、排空、同名及資料集合衝突。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>測試層的閉合範圍檢查，只返回驗過的租約或當次完整列，不轉移遠端授權。</summary>
internal static class F8AccessLiveScope
{
    /// <summary>以唯一 F8 鎖借用 D365 寫入窗口；不建立鎖、不改寫鎖，外層擁有回傳的讀取 handle。</summary>
    internal static FileStream HoldLaneLock(string directory)
    {
        string root = Path.GetFullPath(directory);
        RequireAbsentPath(Path.Combine(root, "test-env.lock"));
        string path = Path.Combine(root, "test-env-d365.lock");
        SchemaDeploymentCli.EnsureNoLinks(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length is <= 0 or > 4096) throw Rejected();
            using var reader = new StreamReader(file, new UTF8Encoding(false, true), false, 4096, leaveOpen: true);
            string text = reader.ReadToEnd();
            if (text.StartsWith('\uFEFF')) text = text[1..];
            var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != 3 || !tokens.Contains("lane=B", StringComparer.Ordinal) ||
                !tokens.Contains("wp=F8", StringComparer.Ordinal))
                throw Rejected();
            string stamp = tokens.Single(value => value != "lane=B" && value != "wp=F8");
            if (!stamp.StartsWith("start=", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(stamp.AsSpan(6), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw Rejected();
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>只接受檔案或目錄明確不存在；連結、現有清冊和權限故障不可當作空集合。</summary>
    internal static void RequireAbsentPath(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw Rejected();
    }

    /// <summary>在 SDK 遠端資料邊界限制回傳列數；取消只在同步呼叫兩側觀察，由呼叫端負責關閉 SDK。</summary>
    internal static Entity[] Read(IOrganizationService service, QueryExpression query, int maximum, CancellationToken ct)
    {
        query.TopCount = checked(maximum + 1);
        ct.ThrowIfCancellationRequested();
        EntityCollection result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return RequireRows(result, query.EntityName, maximum);
    }

    /// <summary>驗證表型、正式主鍵驗證欄與 Entity.Id 一致，而且在本次集合沒有重複或截斷。</summary>
    internal static Entity[] RequireRows(EntityCollection? collection, string table, int maximum)
    {
        if (collection is null || collection.MoreRecords || collection.Entities.Count > maximum) throw Rejected();
        var identities = new HashSet<Guid>();
        foreach (Entity row in collection.Entities)
            if (row is null || row.LogicalName != table || row.Id == Guid.Empty ||
                row.GetAttributeValue<Guid>(table + "id") != row.Id || !identities.Add(row.Id))
                throw Rejected();
        return collection.Entities.ToArray();
    }

    /// <summary>比較指定作用域已有列與獨立已知主鍵集合；所見的集合不能自行宣告為本輪所有。</summary>
    internal static void RequireExactIds(IEnumerable<Entity> rows, IEnumerable<Guid> expected)
    {
        var remaining = new HashSet<Guid>();
        foreach (Guid id in expected)
            if (id == Guid.Empty || !remaining.Add(id)) throw Rejected();
        foreach (Entity row in rows)
            if (!remaining.Remove(row.Id)) throw Rejected();
        if (remaining.Count != 0) throw Rejected();
    }

    /// <summary>同時核對授權旗標、範圍與預期固定原因；資料層拒絕不得用入口拒絕或一般無權替代。</summary>
    internal static void RequireDecision(AccessDecision actual, ScopeLevel? expectedScope, string reason)
    {
        if (actual.Allowed != expectedScope.HasValue || actual.Scope != expectedScope ||
            !string.Equals(actual.ReasonCode, reason, StringComparison.Ordinal)) throw Rejected();
    }

    /// <summary>以固定訊息拒絕，避免將組織配置、未證明的列或檔案內容輸出到測試報告。</summary>
    internal static InvalidDataException Rejected() => new("F8 live scope or authoritative row set was not verified.");
}
