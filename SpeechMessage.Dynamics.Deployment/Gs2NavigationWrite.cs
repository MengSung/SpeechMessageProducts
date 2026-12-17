/*
檔案整體說明
目的與定位：好牧人測試導覽的檔案租約、證據落地及 PNG 新增，由同一個已核身命令協調。
主要流程：協作鎖只許 CreateNew，在 OS 關閉本次 handle 時釋放。快照與建立回執須先落地及讀回再進下一步。
只建立固定清冊中已核對雜湊而尚不存在的圖示，絕不覆寫或刪除資源，發布範圍限本批正式 ID 或唯一傳統導覽。
圖檔發布前以建立回執比對工作中版本，發布後逐筆比對已生效版本，避免把被換名或改圖的資源誤認作本批成果。
使用邊界與維護：SDK 由上層持有，沒有跨使用者快取或重送。遇例外、取消、檔案雜湊不符即中斷；
檔案串流在方法結束前關閉，無秘密的導覽快照作為回復依據存於本機稽核目錄，由專案維運保留管理。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>將所有寫入限制在呼叫端持有的協作與組織鎖內。局部失敗保留收據，不主動回滾另一人的變更。</summary>
internal static partial class Gs2Navigation
{
    /// <summary>只建立本次命令的獨占協作檔，無法取得即失敗。成功時呼叫端負責關閉以解除占用，錯誤時由本方法關閉。</summary>
    internal static FileStream Reserve(string directory)
    {
        Schema.SchemaDeploymentCli.EnsureNoLinks(directory);
        if (File.Exists(Path.Combine(directory, "test-env.lock"))) throw new IOException();
        var stream = new FileStream(Path.Combine(directory, "test-env-d365.lock"), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 4096, FileOptions.DeleteOnClose);
        try
        {
            var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            stream.Write(Encoding.UTF8.GetBytes(FormattableString.Invariant($"lane=ADD wp=CR-ADD-003 start={now:yyyy-MM-dd HH:mm} purpose=GS2SiteMap\r\n")));
            stream.Flush(true);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void Save(string folder, string name, string body)
    {
        var path = Path.Combine(folder, name);
        var bytes = Encoding.UTF8.GetBytes(body);
        using (var handle = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            handle.Write(bytes);
            handle.Flush(true);
        }
        if (!ReadAsset(path, bytes.Length).AsSpan().SequenceEqual(bytes)) throw new IOException();
    }

    private static void CreateImages(IOrganizationService sdk, Dictionary<string, byte[]> assets, string path, CancellationToken ct)
    {
        if (assets.Count == 0) return;
        const string solution = "SpeechMessageCore";
        var query = new QueryExpression("solution") { TopCount = 2, ColumnSet = new ColumnSet("uniquename", "ismanaged") };
        query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, solution);
        var core = Rows(sdk, query, ct).Single();
        if (core.Id != new Guid("26fee595-d3d9-f111-8cca-00155d007916") ||
            core.GetAttributeValue<bool?>("ismanaged") != false || core.GetAttributeValue<string>("uniquename") != solution)
            throw new InvalidDataException();
        var created = new Dictionary<Guid, (string Name, string Hash)>();
        foreach (var (name, bytes) in assets)
        {
            ct.ThrowIfCancellationRequested();
            var image = new Entity("webresource")
            {
                ["name"] = name, ["displayname"] = name, ["content"] = Convert.ToBase64String(bytes),
                ["webresourcetype"] = new OptionSetValue(5)
            };
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (sdk.Execute(new CreateRequest { Target = image, Parameters = { ["SolutionUniqueName"] = solution } })
                is not CreateResponse response || response.id == Guid.Empty || !created.TryAdd(response.id, (name, hash)))
                throw new InvalidDataException();
            Save(path, response.id.ToString("D") + ".txt", name + " " + hash);
        }
        var images = new QueryExpression("webresource")
        {
            TopCount = 11, ColumnSet = new ColumnSet("name", "content", "webresourcetype", "componentstate")
        };
        images.Criteria.AddCondition("webresourceid", ConditionOperator.In, created.Keys.Cast<object>().ToArray());
        ValidateImages(Rows(sdk, images, ct, true), created, true);
        Publish(sdk, new XElement("webresources", created.Keys.Select(id => new XElement("webresource", id.ToString("B")))), ct);
        ValidateImages(Rows(sdk, images, ct), created, false);
    }

    /// <summary>完整核對本批回執，不容許重複、缺漏、替換或刪除中的資源。工作中查詢也會回傳已發布項目，完成時只接受已發布狀態。</summary>
    internal static void ValidateImages(Entity[] rows, IReadOnlyDictionary<Guid, (string Name, string Hash)> receipts, bool pending)
    {
        if (receipts.Count is < 1 or > 10 || rows.Length != receipts.Count) throw new InvalidDataException();
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
        {
            var state = row.GetAttributeValue<OptionSetValue>("componentstate")?.Value;
            if (row.LogicalName != "webresource" || row.Id == Guid.Empty || !seen.Add(row.Id) ||
                !receipts.TryGetValue(row.Id, out var expected) || (state != 0 && !(pending && state == 1)) ||
                row.GetAttributeValue<string>("name") != expected.Name || !MatchesPng(row, expected.Hash))
                throw new InvalidDataException();
        }
    }

    private static void Publish(IOrganizationService sdk, XElement scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var xml = new XElement("importexportxml", scope).ToString(SaveOptions.DisableFormatting);
        if (sdk.Execute(new PublishXmlRequest { ParameterXml = xml }) is not PublishXmlResponse) throw new InvalidDataException();
        ct.ThrowIfCancellationRequested();
    }
}
