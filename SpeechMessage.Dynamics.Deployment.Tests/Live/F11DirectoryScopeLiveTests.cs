/*
檔案整體說明
目的與定位：F11 固定測試站健康排程啟用前的唯讀邊界，證明可服務的只有核定 T01／T02。
主要功能與流程：確認線 B 的 D365 鎖，以部署清冊固定至 goodshepherd20，核對伺服器組織後只查公開的產品、Channel 鍵及狀態。先封存實際組織與列識別值，再驗精確集合及唯一性，以利拒絕時定位。
使用邊界與維護：不查密文、使用者資料或 LINE，不更新 D365；固定 repo 外證據收據。與 Web 一樣只處理固定產品，但不借用網站或共享連線；本地測試借的 SDK 封裝為唯讀，回合關閉即釋放。環境守門或測試失敗不觸發排程。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Live;
using ToolUtilityNameSpace.Channels;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單一唯讀 IFD 測試，不以先前 F3 清冊當成當次網站啟用授權。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F11DirectoryScope")]
public sealed class F11DirectoryScopeLiveTests(ITestOutputHelper output)
{
    /// <summary>核對測試組織及核定 Channel 集合，不在此案建立 SQL 或 LINE 連線。</summary>
    [Fact]
    public void ReadOnly_FixedTestChannelPopulation()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resource = OpenD365Lease(root);
        var repo = FindRepository();
        var catalog = OrganizationCatalog.Load(repo);
        const string organization = "goodshepherd20";
        var target = catalog.GetTest(organization);
        if (target.Kind != "test" || target.Name != organization)
            throw new InvalidDataException("F11 authorized test organization mismatch.");
        using var settings = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
        var connector = new UserSecretsOrganizationConnector(settings, static (url, user, password) =>
            new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var handle = connector.Connect(organization);
        var service = new ReadOnlyOrganizationService(handle.Service);
        ProductionGuard.VerifyServer(service, target, deadline.Token);
        var current = service.Execute(new WhoAmIRequest()) as WhoAmIResponse;
        if (current is null || current.OrganizationId == Guid.Empty)
            throw new InvalidDataException("F11 WhoAmI did not return a test organization ID.");
        deadline.Token.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_linechannel")
        {
            ColumnSet = new ColumnSet("new_channelid", "new_channelstatus", "new_product"),
            PageInfo = new PagingInfo { Count = 5, PageNumber = 1 }
        };
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, "GoodShepherd2");
        var page = service.RetrieveMultiple(query);
        deadline.Token.ThrowIfCancellationRequested();
        var receipt = SaveReadback(root, current.OrganizationId, page);
        var result = F11DirectoryScope.Validate(page.Entities, page.MoreRecords);
        output.WriteLine($"F11 fixed test directory: eligible={result.Eligible}; registered={result.Registered}; receipt={receipt}");
    }

    /// <summary>借用外部獨占鎖；本案例不建立、改寫或釋放另一線的鎖。</summary>
    private static FileStream OpenD365Lease(string root)
    {
        var directory = Path.Combine(root, "locks");
        var path = Path.Combine(directory, "test-env-d365.lock");
        if (File.Exists(Path.Combine(directory, "test-env.lock")) ||
            (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("F11 resource lease path invalid.");
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var reader = new StreamReader(file, new UTF8Encoding(false, true), true, 1024, true);
            if (file.Length is < 1 or > 1024)
                throw new InvalidDataException("F11 resource lease size invalid.");
            var value = reader.ReadToEnd().Trim();
            const string prefix = "lane=B wp=F11 start=";
            if (!value.StartsWith(prefix, StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(value[prefix.Length..], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException("F11 resource lease owner invalid.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>作者有意只以編譯輸出的實際祖先決定清冊，不能由呼叫端切換至別的組織檔。</summary>
    private static string FindRepository()
    {
        for (var dir = new DirectoryInfo(System.AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SpeechMessageProducts.sln"))) return dir.FullName;
        throw new InvalidDataException("F11 repository marker unavailable.");
    }

    /// <summary>先保存測試庫公開欄位的原值供定位，只限本次唯讀投影，不意外序列化 SDK 訊息或其他資料。</summary>
    private static string SaveReadback(string root, Guid organization, EntityCollection page)
    {
        var directory = Path.Combine(root, "evidence", "lane-b-f11-directory");
        Directory.CreateDirectory(directory);
        for (var dir = new DirectoryInfo(directory); dir is not null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("F11 evidence path invalid.");
        var receipt = Path.Combine(directory, "f11-directory-" + Guid.NewGuid().ToString("N") + ".json");
        using var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(stream, new { organization, entity = "new_linechannel", page.MoreRecords, count = page.Entities.Count,
            rows = page.Entities.Select(row => new { row.Id, new_channelid = row.GetAttributeValue<string>("new_channelid"),
                new_channelstatus = row.GetAttributeValue<OptionSetValue>("new_channelstatus")?.Value,
                new_product = row.GetAttributeValue<string>("new_product") }).ToArray() });
        stream.Flush(true);
        return receipt;
    }
}

/// <summary>只驗合成或正式回傳的唯讀列；不接受 caller 提供新的核定 Channel。</summary>
internal static class F11DirectoryScope
{
    /// <summary>不重新排序成資料來源，不忽略重複或未知資料；正式 Channel 必須在目錄中保持不可服務。</summary>
    internal static (int Eligible, int Registered) Validate(IReadOnlyCollection<Entity> rows, bool moreRecords)
    {
        if (moreRecords || rows.Count != 3)
            throw new InvalidDataException("F11 requires an exact directory snapshot.");
        var ids = new HashSet<Guid>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var key = row.GetAttributeValue<string>("new_channelid");
            var status = row.GetAttributeValue<OptionSetValue>("new_channelstatus")?.Value;
            if (row.Id == Guid.Empty || !ids.Add(row.Id) || row.LogicalName != "new_linechannel" ||
                row.GetAttributeValue<string>("new_product") != "GoodShepherd2" || key is null || !keys.Add(key) ||
                (key switch
                {
                    "2012804957" or "2012804966" => status != (int)DirectoryChannelStatus.Operating,
                    "1548216924" => status != (int)DirectoryChannelStatus.Registered,
                    _ => true
                }))
                throw new InvalidDataException("F11 directory contains an invalid test or registered channel row.");
        }
        return (2, 1);
    }
}
