/*
檔案整體說明
目的與定位：M1 四租戶清理的離線基線測試。確認同一產品和 Channel 的資料筆數與宮格資源都復原，才能記錄清理通過。
主要功能與流程：用合成 SDK 資料列、LINE 識別與兩個組織的計數，注入分頁、重複主鍵、識別缺漏、基線交換與資源數量漂移。以案例獨占的暫存目錄驗證原子落檔、不可覆寫、缺欄位、重複 JSON 與跨回合收據。
使用邊界與維護：不建立 SQL、SDK 或 HTTP 連線，測試當次擁有合成資料，無外部清理。只有核定範圍前後完全相符才能通過，不能抵銷不同組織變化。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 基線驗回只接受完整的同組織、同 Channel 讀回。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1CleanupBaselineTests
{
    private readonly M1CleanupBaseline shepherd = new("goodshepherd20", Guid.NewGuid(), F5PushLiveRecordProof.Channel, 12, 18, 19, 1, 2, 3, 4, 5);
    private readonly M1CleanupBaseline butler = new("construction", Guid.NewGuid(), "1999999999", 4, 8, 19, 2, 1, 0, 1, 2);

    /// <summary>同兩個組織分別回基線才通過。不同組織的相反變化不可用總和抵銷。</summary>
    [Fact]
    public void MatchingSnapshotsAreRequiredForEachOrganization()
    {
        M1CleanupBaseline.RequireRestored(shepherd, butler, shepherd with { }, butler with { });
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.RequireRestored(
            shepherd, butler, shepherd with { Contacts = 19 }, butler with { Contacts = 7 }));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.RequireRestored(
            shepherd, butler, butler, shepherd));
    }

    /// <summary>同筆數不足以通過。拒絕使用錯組織、其他 Channel 或另一列表來源的驗回。</summary>
    [Fact]
    public void SameTotalsFromTheWrongScopeAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.RequireRestored(
            shepherd, butler, shepherd with { OrganizationId = Guid.NewGuid() }, butler));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.RequireRestored(
            shepherd, butler, shepherd, butler with { Channel = "1888888888" }));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.RequireRestored(
            shepherd, butler, shepherd, butler with { Menus = 0, Aliases = 3 }));
    }

    /// <summary>兩個不同正式主鍵都要計入。同一主鍵重複、分頁及錯誤實體皆拒絕。</summary>
    [Fact]
    public void CountsOnlyCompleteCollectionsByFormalIdentity()
    {
        var first = new Entity("account", Guid.NewGuid());
        var second = new Entity("account", Guid.NewGuid());
        Assert.Equal(2, M1CleanupBaseline.CountRows(new EntityCollection([first, second]), "account"));
        var nextPage = new EntityCollection([first, second]) { MoreRecords = true };
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.CountRows(nextPage, "account"));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.CountRows(new EntityCollection([first, first]), "account"));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.CountRows(new EntityCollection([first, new Entity("contact", Guid.NewGuid())]), "account"));
    }

    /// <summary>LINE 端必須有完整、穩定的宮格或 alias 識別。重複與缺漏不能被計為成功。</summary>
    [Fact]
    public void CountsUniqueProviderIdsWithoutPublishingThem()
    {
        Assert.Equal(2, M1CleanupBaseline.CountLineIds(["menu-1", "menu-2"]));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.CountLineIds(["menu-1", "menu-1"]));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.CountLineIds(["menu-1", null]));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.CountLineIds(null));
    }

    /// <summary>跨程序驗回必須從同一已原子落檔的寫前收據開始，不准覆寫原基線。</summary>
    [Fact]
    public void SavedBaselineCanVerifyRestorationAndCannotBeReplaced()
    {
        using var files = new ReceiptFiles();
        var path = M1CleanupBaseline.SaveBefore(files.Root, files.Run, shepherd, butler);
        var original = File.ReadAllBytes(path);
        Assert.ThrowsAny<IOException>(() => M1CleanupBaseline.SaveBefore(files.Root, files.Run, shepherd, butler));
        Assert.Equal(original, File.ReadAllBytes(path));
        M1CleanupBaseline.VerifyAfter(files.Root, files.Run, shepherd, butler);
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.VerifyAfter(files.Root, files.Run, shepherd,
            butler with { Menus = 0 }));
    }

    /// <summary>缺基線、欄位缺失、重複 JSON 欄位、跨回合證據或超過容量一律拒絕。</summary>
    [Theory]
    [InlineData("missing-field")]
    [InlineData("duplicate-field")]
    [InlineData("wrong-run")]
    [InlineData("oversized")]
    public void InvalidJournalCannotProveRestoration(string fault)
    {
        using var files = new ReceiptFiles();
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.VerifyAfter(files.Root, files.Run, shepherd, butler));
        var path = M1CleanupBaseline.SaveBefore(files.Root, files.Run, shepherd, butler);
        var text = File.ReadAllText(path);
        var corrupted = fault switch
        {
            "missing-field" => Regex.Replace(text, "\"menus\"\\s*:\\s*4\\s*,", ""),
            "duplicate-field" => text.Replace("\"menus\"", "\"menus\": 4, \"menus\"", StringComparison.Ordinal),
            "wrong-run" => text.Replace(files.Run.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal),
            "oversized" => text + new string(' ', 4096),
            _ => throw new NotSupportedException()
        };
        Assert.NotEqual(text, corrupted);
        File.WriteAllText(path, corrupted);
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.VerifyAfter(files.Root, files.Run, shepherd, butler));
    }

    /// <summary>收據只接受有界真實計數，不能令負數或超過可讀容量的快照自我證明。</summary>
    [Fact]
    public void ImpossibleCountsCannotBecomeBeforeEvidence()
    {
        using var files = new ReceiptFiles();
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.SaveBefore(files.Root, files.Run,
            shepherd with { Accounts = -1 }, butler));
        Assert.Throws<InvalidDataException>(() => M1CleanupBaseline.SaveBefore(files.Root, files.Run, shepherd,
            butler with { Menus = 1001 }));
        Assert.Empty(Directory.GetFiles(files.Root));
    }

    /// <summary>每案獨占一個只含合成數字資料的暫存目錄，測試後刪除唯一預期收據與空目錄。</summary>
    private sealed class ReceiptFiles : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("m1-baseline-");
        /// <summary>本回合固定的合成鍵，沒有租戶或聯絡人資料。</summary>
        internal Guid Run { get; } = Guid.NewGuid();
        /// <summary>測試唯一的檔案擁有範圍。</summary>
        internal string Root => directory.FullName;
        /// <summary>只刪除本案預期的收據，殘留其他檔會讓刪除空目錄失敗。</summary>
        public void Dispose()
        {
            File.Delete(Path.Combine(Root, Run.ToString("N") + ".baseline-before.json"));
            directory.Delete();
        }
    }

    /// <summary>兩個實機產品使用不同組織與 Channel，SDK 租約一律在宮格讀取前退還。</summary>
    [Theory]
    [InlineData("goodshepherd20", F5PushLiveRecordProof.Channel, true)]
    [InlineData("construction", "1999999999", false)]
    public async Task ReadsCompleteScopedBaselineAndReleasesSdkBeforeLine(string organization, string channel, bool includesApproval)
    {
        var id = Guid.NewGuid();
        var queries = new List<string>();
        var connector = new BaselineConnector(CreateSdk(organization, id, queries));
        var line = SyntheticReadProxy.Create<ILineMessagingClient>((method, _) =>
        {
            Assert.Equal(1, connector.Disposals);
            return method == nameof(ILineMessagingClient.GetRichMenuListAsync)
                ? Task.FromResult<IList<ResponseRichMenu>>([new("test-menu", new RichMenu())])
                : method == nameof(ILineMessagingClient.GetRichMenuAliasListAsync)
                    ? Task.FromResult(new RichMenuAliasList { Aliases = [new() { RichMenuAliasId = "test-alias" }] })
                    : throw new NotSupportedException();
        });

        var baseline = await M1CleanupBaseline.ReadAsync(new(organization, "test", "synthetic.invalid", "stopped"),
            id, channel, connector, line, CancellationToken.None);

        Assert.Equal(new(organization, id, channel, 1, 1, 1, 1, 1, includesApproval ? 1 : 0, 1, 1), baseline);
        Assert.Equal(organization, connector.ConnectedOrganization);
        Assert.Equal(5 + (includesApproval ? 1 : 0), queries.Count);
        Assert.Equal(includesApproval, queries.Contains("new_approval"));
    }

    /// <summary>正式目標在進入 connector 前即拒絕，核定測試目標若伺服器 GUID 不相符則零資料及 LINE 讀取。</summary>
    [Fact]
    public async Task RejectsUnauthorizedTargetAndWrongServerIdentityBeforeCounting()
    {
        var intended = Guid.NewGuid();
        var queries = new List<string>();
        var connector = new BaselineConnector(CreateSdk("goodshepherd20", Guid.NewGuid(), queries));
        var line = SyntheticReadProxy.Create<ILineMessagingClient>((_, _) => throw new NotSupportedException());
        var organization = new OrganizationDefinition("goodshepherd20", "test", "synthetic.invalid", "stopped");

        await Assert.ThrowsAsync<InvalidDataException>(() => M1CleanupBaseline.ReadAsync(organization with { Kind = "production" },
            intended, F5PushLiveRecordProof.Channel, connector, line, CancellationToken.None));
        Assert.Null(connector.ConnectedOrganization);
        await Assert.ThrowsAsync<InvalidDataException>(() => M1CleanupBaseline.ReadAsync(organization, intended,
            F5PushLiveRecordProof.Channel, connector, line, CancellationToken.None));
        Assert.Equal(1, connector.Disposals);
        Assert.Empty(queries);
    }

    /// <summary>只回覆本案例的伺服器身分與正式主鍵。任何資料寫入或超出查詢欄位均會使測試失敗。</summary>
    private static IOrganizationService CreateSdk(string organization, Guid id, List<string> queries) =>
        SyntheticReadProxy.Create<IOrganizationService>((method, input) =>
        {
            if (method == nameof(IOrganizationService.RetrieveMultiple))
            {
                var query = Assert.IsType<QueryExpression>(input[0]);
                Assert.Equal(query.EntityName + "id", Assert.Single(query.ColumnSet.Columns));
                Assert.Equal(5000, query.PageInfo.Count);
                if (query.EntityName == "new_channelslot")
                {
                    var filter = Assert.Single(query.Criteria.Conditions);
                    Assert.Equal("new_slotstatus", filter.AttributeName);
                    Assert.Equal(100000000, Assert.Single(filter.Values));
                }
                queries.Add(query.EntityName);
                return new EntityCollection([new Entity(query.EntityName, Guid.NewGuid())]);
            }

            Assert.Equal(nameof(IOrganizationService.Execute), method);
            return input[0] switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = id } },
                RetrieveCurrentOrganizationRequest => new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail { OrganizationId = id, UniqueName = organization } }
                },
                _ => throw new NotSupportedException()
            };
        });

    /// <summary>本案例唯一的合成連線入口，租約只記錄退還次數，永遠不開網路。</summary>
    private sealed class BaselineConnector(IOrganizationService service) : IOrganizationConnector
    {
        /// <summary>目前測試唯一允許已打開的組織，空值表示守門尚未呼叫。</summary>
        internal string? ConnectedOrganization { get; private set; }

        /// <summary>確定性退還次數，用於核對 SDK 與 LINE 階段的順序。</summary>
        internal int Disposals { get; private set; }

        /// <summary>借出合成的 SDK，避免重用同一代理造成處置證據混淆。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Null(ConnectedOrganization);
            ConnectedOrganization = organization;
            return new(service, () => Disposals++);
        }
    }

    /// <summary>將測試中已列明的唯讀呼叫投影至合成結果，沒有外部 SDK 或網路資源。</summary>
    public class SyntheticReadProxy : DispatchProxy
    {
        private Func<string, object?[], object>? invoke;

        /// <summary>每個介面代理只取得本案例提供的處理器，沒有全域可變狀態。</summary>
        internal static T Create<T>(Func<string, object?[], object> call) where T : class
        {
            var proxy = Create<T, SyntheticReadProxy>();
            ((SyntheticReadProxy)(object)proxy).invoke = call;
            return proxy;
        }

        /// <summary>由合成 SDK 處理器明確拒絕未核定方法，不轉接真實網路。</summary>
        protected override object Invoke(MethodInfo? targetMethod, object?[]? args) =>
            (invoke ?? throw new InvalidOperationException())(targetMethod!.Name, args ?? []);
    }
}
