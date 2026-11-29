/*
檔案整體說明
目的與定位：F3 核定 Channel 實機登錄和唯讀計畫入口。獨立篩選標記隔開登錄計畫、登錄寫入與租戶並行驗收。
主要功能與流程：固定 User Secrets 只讀允許別名與單一組織 key，持有線 A 的 D365 鎖及共用組織寫鎖。核對實際組織、已發布 schema、Active key、平台步驟及 allocation 鎖列；保全無秘密的正式 ID、池前況及預期操作後，才以 Create 送出缺列。每筆確認同一正式 ID、設定與加密值，最後核對池與名額。
使用邊界與維護：沒有任意組織或 URL 入口。既有列只核對，禁止修改、刪除或呼叫 LINE；與其他產品同鍵立即拒絕，從不取其密文。租約及 D365 同步呼叫有界，最晚於方法結束先 Dispose 租約再釋放組織鎖，最外層清除 key 並排空共用診斷。證據落 ProgramData，無憑證、密文或租戶資料。
錯誤與驗證：寫前清冊 Flush(true)，逾時或結果未知時保留清冊且不自動重送。共享邊界測試與離線 registration 測試驗證 payload、異常及 repeat 安全；實機輸出只含固定別名與狀態，不能代替配發與 Webhook 驗收。
*/
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>僅以確切篩選分別執行 F3 套用與唯讀計畫；兩者都固定兩組織，不經測試 discovery 寫入。</summary>
[Trait("Category", "Live3P")]
public sealed class F3ChannelRegistrationLiveTests(ITestOutputHelper output)
{
    /// <summary>唯讀驗兩個固定測試組織及已準備的登錄材料；只產出計畫和前況。</summary>
    [Theory]
    [Trait("WP", "F3ChannelRegistrationPlan")]
    [InlineData("goodshepherd20", 20)]
    [InlineData("construction", 1)]
    public Task PlanKnownChannels(string organization, int count) =>
        F3ChannelPoolLiveSupport.RunRegistrationAsync(organization, count, false, summary => output.WriteLine(summary));

    /// <summary>讀回並為缺少的四個核定測試 Channel 登錄；只核對已存在的精確列，絕無 update 或 remove。</summary>
    [Theory]
    [Trait("WP", "F3ChannelRegistrationApply")]
    [InlineData("goodshepherd20", 20)]
    [InlineData("construction", 1)]
    public Task RegisterKnownChannels(string organization, int count) =>
        F3ChannelPoolLiveSupport.RunRegistrationAsync(organization, count, true, summary => output.WriteLine(summary));
}

/// <summary>與 F3 配發共用測試位置與資料庫驗證，隔開登錄的 secret reader 與配發的純公開識別。</summary>
internal static partial class F3ChannelPoolLiveSupport
{
    /// <summary>只在明確 Live3P 登錄入口連線，所有暫存密鑰、SDK、記錄及租約都有確定的生命週期。</summary>
    internal static async Task RunRegistrationAsync(string organization, int count, bool apply, Action<string> output)
    {
        var product = Product(organization, count);
        var repository = Repository();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var artifacts = Path.Combine(root, "artifacts", "f3-live", "registration");
        var lockPath = Path.Combine(root, "locks", D365LockName);
        RequireExternal(artifacts);
        CheckLock(lockPath);
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(artifacts, "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        byte[]? key = null;
        var phase = "registration-preflight";
        try
        {
            var catalog = OrganizationCatalog.Load(repository);
            var target = catalog.GetTest(organization);
            RequireTarget(target, organization);
            using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
            using var handoff = (ConfigurationRoot)new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            key = Convert.FromBase64String(deployment["Deployment:Organizations:" + organization + ":TokenKey"] ?? "");
            var entries = F3ChannelRegistration.Prepare(organization, F3ChannelRegistration.Aliases(organization)
                .Select(alias => ReadRegistrationInput(handoff, alias)).ToArray(), key);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var token = deadline.Token;
            var orgRoot = Path.Combine(repository, "artifacts", "d365", organization);
            var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
            SchemaDeploymentCli.EnsureNoLinks(orgRoot);
            SchemaDeploymentCli.EnsureNoLinks(shared);
            using var writeLock = OrganizationWriteLock.Acquire(orgRoot, TimeSpan.FromSeconds(30), shared, token);
            var connector = new UserSecretsOrganizationConnector(deployment, static (url, user, password) =>
                new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
            phase = "registration-connect";
            using var lease = connector.Connect(organization);
            var service = lease.Service;
            phase = "registration-identity";
            ProductionGuard.VerifyServer(service, target, token);
            var organizationId = RequireServer(service, organization);
            phase = "registration-published-schema";
            RequireRegistrationPrerequisites(service, repository, catalog, target, organizationId, apply ? null : output, token);
            phase = "registration-baseline";

            var pool = Read(service, "new_linechannel", ChannelColumns,
                criteria => criteria.AddCondition("new_product", ConditionOperator.NotNull), token);
            var slots = Read(service, "new_channelslot", SlotColumns, cancellationToken: token);
            var allocationLock = Read(service, "new_slotallocationlock", ["new_name", "new_lockvalue"], cancellationToken: token);
            if (allocationLock.Count > 1 ||
                allocationLock.Count == 1 && Text(allocationLock[0], "new_name") != "allocation")
                throw Invalid("registration-lock-rows");
            var expectedKeys = entries.Select(entry => entry.Expected.ChannelId).ToArray();
            if (pool.Any(row => Text(row, "new_product") != product ||
                !expectedKeys.Contains(Text(row, "new_channelid"), StringComparer.Ordinal)) ||
                slots.Any(slot => !pool.Any(row => row.Id == Reference(slot, "new_channel", "new_linechannel"))))
                throw Invalid("registration-pool");

            Directory.CreateDirectory(artifacts);
            var journal = Path.Combine(artifacts, "f3-register-" + organization + "-" + Guid.NewGuid().ToString("N") + ".jsonl");
            phase = apply ? "registration-apply" : "registration-plan";
            var receipts = F3ChannelRegistration.Register(entries,
                candidate => ReadKnownRegistration(service, candidate, token),
                apply ? candidate =>
                {
                    CheckLock(lockPath);
                    return service.Create(candidate);
                } : null,
                plan => Journal(journal, new
                {
                    kind = "channel-registration-before-send", organization, organizationId, apply,
                    channels = pool.Select(row => new { row.Id, attributes = row.Attributes.ToDictionary(pair => pair.Key, pair => JournalValue(pair.Value)) }),
                    slots = slots.Select(row => new { row.Id, row.RowVersion, channel = Reference(row, "new_channel", "new_linechannel"),
                        number = Number(row, "new_slotnumber"), status = Choice(row, "new_slotstatus") }),
                    allocationLock = allocationLock.Select(row => new { row.Id, counter = Number(row, "new_lockvalue") }),
                    plan
                }, true),
                key, token);

            if (apply)
            {
                phase = "registration-verify";
                var result = ReadSnapshot(service, token);
                RequirePool(result, product, expectedKeys, count);
                foreach (var receipt in receipts.Where(receipt => receipt.Create))
                {
                    var actualCount = result.Slots.Count(slot => Reference(slot, "new_channel", "new_linechannel") == receipt.Id);
                    if (actualCount != (receipt.Alias == "GoodShepherd2" ? 0 : 20))
                        throw Invalid("registration-slot-count");
                }
                Journal(journal, new { kind = "channel-registration-verified", receipts });
            }
            output("F3-CHANNEL-REGISTRATION " + organization + " " + string.Join(" ",
                receipts.Select(row => row.Alias + "=" + (row.Create ? apply ? "created" : "planned" : "verified"))));
        }
        catch (Exception exception)
        {
            throw SafeFailure(phase, exception,
                (failure, operation) => { _ = diagnostics.Report(failure, operation, notify: false); });
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>正式代碼、存取權杖與驗簽金鑰只讀核定別名，未讀 AdminUserId 或其他 Channel。</summary>
    private static F3ChannelRegistration.Input ReadRegistrationInput(ConfigurationRoot handoff, string alias)
    {
        var prefix = "ThreeProducts:Line:" + alias + ":";
        return new(alias, handoff[prefix + "ChannelId"] ?? "", handoff[prefix + "ChannelAccessToken"] ?? "",
            handoff[prefix + "ChannelSecret"] ?? "");
    }

    /// <summary>核對目標組織、已發布結構、替代鍵及精確已啟用的 Plugin 版本契約；任一缺項即零資料寫入。</summary>
    private static void RequireRegistrationPrerequisites(IOrganizationService service, string repository,
        OrganizationCatalog catalog, OrganizationDefinition target, Guid organizationId, Action<string>? planOutput, CancellationToken token)
    {
        var schema = SchemaFiles.LoadForOrganization(repository, target.Name);
        var metadata = ReadPublishedMetadata(service, target, token);
        if (metadata.Organization != target.Name || metadata.OrganizationId != organizationId) throw Invalid("registration-organization");
        RequireF3PublishedStructure(schema, metadata, catalog, planOutput);
        var channel = metadata.Entities.Single(row => row.LogicalName == "new_linechannel");
        if (channel.Keys.SingleOrDefault(row => row.LogicalName == "new_ak_linechannel") is not { Status: "Active" } key ||
            key.Id == Guid.Empty || key.Attributes.Count != 1 || key.Attributes[0] != "new_channelid")
            throw Invalid("registration-key");
        var manifest = RegistrationManifestLoader.LoadDocument(repository).Assemblies.Single(row => row.AssemblyName == PlatformAssembly);
        RequirePlugins(service, manifest, target.Name);
    }

    /// <summary>只為全量發布中繼資料暫借較長的 WCF timeout；一般查詢與資料寫入恢復先前期限。</summary>
    private static SchemaSnapshot ReadPublishedMetadata(IOrganizationService service,
        OrganizationDefinition target, CancellationToken token)
    {
        if (service is not OnPremiseClient connector) throw Invalid("registration-transport");
        return F3ChannelRegistration.ReadPublishedWithBudget((budget, readToken) =>
        {
            var original = connector.Timeout;
            try
            {
                connector.Timeout = budget;
                return SchemaMetadata.Read(connector, target, readToken, retrieveAsIfPublished: false);
            }
            finally { connector.Timeout = original; }
        }, token);
    }

    /// <summary>先查無密文精確替代鍵，再按已驗產品及正式 GUID 取憑證；一旦發現異常或外產品直接拒絕。</summary>
    private static Entity? ReadKnownRegistration(IOrganizationService service, Entity candidate, CancellationToken token)
    {
        var key = Text(candidate, "new_channelid");
        var product = Text(candidate, "new_product");
        var row = Read(service, "new_linechannel", ChannelColumns,
            filter => filter.AddCondition("new_channelid", ConditionOperator.Equal, key), token).SingleOrDefault();
        if (row is null) return null;
        if (Text(row, "new_channelid") != key || Text(row, "new_product") != product)
            throw Invalid("registration-existing-product");
        var credential = Read(service, "new_linechannel",
            ["new_channelid", "new_product", "new_accesstokenencrypted", "new_channelsecretencrypted"], filter =>
            {
                filter.AddCondition("new_linechannelid", ConditionOperator.Equal, row.Id);
                filter.AddCondition("new_product", ConditionOperator.Equal, product);
            }, token).Single();
        if (credential.Id != row.Id || Text(credential, "new_channelid") != key || Text(credential, "new_product") != product)
            throw Invalid("registration-existing-credential");
        row["new_accesstokenencrypted"] = Text(credential, "new_accesstokenencrypted");
        row["new_channelsecretencrypted"] = Text(credential, "new_channelsecretencrypted");
        return row;
    }
}
