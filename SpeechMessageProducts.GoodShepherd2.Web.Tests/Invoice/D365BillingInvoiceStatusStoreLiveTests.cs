/*
檔案整體說明
目的與定位：G4-5 的 LiveGS2 本包資料表驗收，使用 goodshepherd20 中核定的 g201 F12 測試教會，
直接驗證正式 D365BillingInvoiceStatusStore 對 new_billingperiod 的狀態投影寫入、讀回、同版重播與精確清理。
主要流程：先建立 test-env-d365.lock，從受限 F12 清冊取唯一 g201 Account，透過 WhoAmI 與 Account 旗標重核組織、產品、
測試狀態及教會代碼。再以本輪唯一七字元 period key 查空基線，建立最小測試帳期，使用正式 adapter 投影 Pending 與 D19 版次，
讀回全部自有欄位並重送同一更新。完成後只依 F12 Account、原 period key、唯一名稱及本輪 GUID 欄位比對刪除原列，
再以原業務鍵與主鍵讀回零殘留。建立回覆遺失時先依原業務鍵對帳，不會以新鍵重送。
使用邊界與維護：測試只連 goodshepherd20，使用核定 g201，合成 SellerId／InvoiceId 不代表已付款或發票意圖，不呼叫
帳務、F4、LINE、SQL 或財政部平台。所有 SDK lease、設定、ServiceProvider、鎖與證據串流由本案例擁有並在 finally／Dispose
依序釋放；取消或寫入結果未知時先以原帳期鍵對帳。清理只可刪本案例名稱、帳期鍵、教會及狀態投影全數相符的唯一列，
異常或重複列一律保留並使測試失敗。Live 回執只證明本包資料層，不代表正式付款事件、共通發票 ledger、E0 或測試字軌已接通。
*/
using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Invoice;

/// <summary>以正式帳期 adapter 驗證唯一測試列的建立、狀態投影讀回、同版重播及本輪精確回收。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G4-5-CR013-store")]
public sealed class D365BillingInvoiceStatusStoreLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string F12Code = "g201";
    private const int Active = 0;
    private const int Yes = 100000001;
    private const int Pending = 100000000;
    private static readonly Guid Organization = D365BillingInvoiceStatusSchemaCapability.GoodsShepherd20Organization;

    /// <summary>
    /// 在 g201 建立一筆只含最小帳期資料的唯一測試列，讓正式狀態 adapter 寫入 Pending 版次，
    /// 逐欄讀回後重播同一更新，最後核對基線與原鍵只刪除本輪列。
    /// </summary>
    [Fact]
    public async Task LiveGS2_G4_5_BillingStatusProjectionReadbackAndExactCleanup()
    {
        using var liveLock = D365LiveLock.Acquire();
        Guid churchId = AttendanceLiveTests.ReadF12Account();
        string runId = Guid.NewGuid().ToString("N");
        string name = "GS2B-G45-" + runId;
        string periodKey = "B" + runId[..6];
        string evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G4-5", "billing-status-live-" + runId);
        Directory.CreateDirectory(evidenceDirectory);
        string intentPath = Path.Combine(evidenceDirectory, "intent.json");
        var intent = new BillingStatusLiveIntent(DateTimeOffset.UtcNow, F12Code, churchId, name, periodKey);
        await WriteNewJsonAsync(intentPath, intent, CancellationToken.None);

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection()
            .AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var deployment = new SchedulingOptions(Product, Organization,
            "Server=127.0.0.1,1;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true;Connect Timeout=1");
        var store = new D365BillingInvoiceStatusStore(manager, deployment);
        Guid sellerId = Guid.NewGuid();
        Guid invoiceId = Guid.NewGuid();
        Guid billingPeriodId = Guid.Empty;
        bool cleaned = false;
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        string stage = "published-schema-and-f12-preflight";
        var source = new BillingInvoiceSource(Organization, churchId, Guid.Empty);
        BillingInvoiceStatusUpdate? update = null;

        try
        {
            var ready = D365BillingInvoiceStatusSchemaCapability.Read(manager, Organization, deadline.Token);
            if (!ready.IsReady)
                throw new InvalidOperationException("CR-B-013 Published metadata gate failed: " + string.Join(", ", ready.Blockers));

            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                AttendanceLiveTests.VerifyTestChurch(service, churchId, deadline.Token);
                var baseline = FindByBusinessKey(service, churchId, periodKey, deadline.Token);
                if (baseline.Entities.Count != 0)
                    throw new InvalidOperationException("G4-5 generated billing period key is not empty.");
                return true;
            }, deadline.Token);

            stage = "create-test-billing-period";
            var candidate = new Entity("new_billingperiod")
            {
                ["new_name"] = name,
                ["new_tenantid"] = new EntityReference("account", churchId),
                ["new_periodkey"] = periodKey,
                ["new_invoicestatus"] = new OptionSetValue(Pending)
            };
            try
            {
                billingPeriodId = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                    service => service.Create(candidate), deadline.Token);
                if (billingPeriodId == Guid.Empty)
                {
                    var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                        service => FindByBusinessKey(service, churchId, periodKey, deadline.Token), deadline.Token);
                    if (recovered.Entities.Count != 1 ||
                        !MatchesOwnedBaseRow(recovered.Entities[0], churchId, name, periodKey))
                        throw new InvalidOperationException("G4-5 Create returned no identifier and the original unique key did not resolve to one matching row.");
                    billingPeriodId = recovered.Entities[0].Id;
                }
            }
            catch (Exception createFailure)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                    service => FindByBusinessKey(service, churchId, periodKey, deadline.Token), deadline.Token);
                if (recovered.Entities.Count != 1 || !MatchesOwnedBaseRow(recovered.Entities[0], churchId, name, periodKey))
                    throw new AggregateException("G4-5 帳期建立結果未知，原業務鍵讀回未能確認本輪唯一列。", createFailure);
                billingPeriodId = recovered.Entities[0].Id;
                output.WriteLine("Create response was lost and reconciled by the original unique period key.");
            }

            source = new BillingInvoiceSource(Organization, churchId, billingPeriodId);
            update = new BillingInvoiceStatusUpdate(source, sellerId, invoiceId, BillingInvoiceState.Pending, 1, null);
            stage = "status-writer-and-readback";
            await store.ApplyAsync(update, deadline.Token);
            AssertProjection(ReadOwnedRowAsync(manager, churchId, name, periodKey, billingPeriodId, deadline.Token),
                sellerId, invoiceId, 1);

            stage = "same-update-replay";
            await store.ApplyAsync(update, deadline.Token);
            AssertProjection(ReadOwnedRowAsync(manager, churchId, name, periodKey, billingPeriodId, deadline.Token),
                sellerId, invoiceId, 1);
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }
        finally
        {
            if (billingPeriodId != Guid.Empty)
            {
                try
                {
                    var cleanup = CleanupOwnedPeriod(manager, churchId, name, periodKey, billingPeriodId,
                        update, sellerId, invoiceId);
                    cleaned = cleanup.Cleaned;
                    cleanupFailure = cleanup.Failure;
                    if (!cleaned && cleanupFailure is null)
                        cleanupFailure = new InvalidOperationException("G4-5 exact period-key cleanup readback was not empty.");
                }
                catch (Exception exception)
                {
                    cleanupFailure = exception;
                }
            }

            var receiptPath = Path.Combine(evidenceDirectory, "readback.json");
            var receipt = new BillingStatusLiveReceipt(DateTimeOffset.UtcNow, stage,
                billingPeriodId == Guid.Empty ? null : billingPeriodId.ToString("D"), cleaned,
                operationFailure?.GetType().Name, cleanupFailure?.GetType().Name);
            try
            {
                await WriteNewJsonAsync(receiptPath, receipt, CancellationToken.None);
                output.WriteLine("G4-5 LiveGS2 receipt SHA-256 " + Convert.ToHexString(
                    SHA256.HashData(await File.ReadAllBytesAsync(receiptPath))));
            }
            catch (Exception exception)
            {
                cleanupFailure = cleanupFailure is null ? exception : new AggregateException(cleanupFailure, exception);
            }
        }

        if (cleanupFailure is not null)
            throw new InvalidOperationException("G4-5 LiveGS2 operation or cleanup requires reconciliation.",
                operationFailure is null ? cleanupFailure : new AggregateException(operationFailure, cleanupFailure));
        if (operationFailure is not null)
            throw new InvalidOperationException("G4-5 LiveGS2 failed at " + stage + " (" +
                operationFailure.GetType().Name + ").", operationFailure);
        Assert.True(cleaned, "G4-5 LiveGS2 did not confirm exact cleanup.");
    }

    /// <summary>以獨立且有界的期限對帳並清除本輪唯一帳期列，操作期限取消不會停用必要清理。</summary>
    private static (bool Cleaned, Exception? Failure) CleanupOwnedPeriod(IDataverseConnectionManager manager,
        Guid churchId, string name, string periodKey, Guid billingPeriodId, BillingInvoiceStatusUpdate? update,
        Guid sellerId, Guid invoiceId)
    {
        using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            var token = cleanupDeadline.Token;
            var cleaned = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                var rows = FindByBusinessKey(service, churchId, periodKey, token);
                if (rows.Entities.Count == 0)
                    return true;
                if (rows.Entities.Count != 1 || rows.Entities[0].Id != billingPeriodId ||
                    !MatchesOwnedBaseRow(rows.Entities[0], churchId, name, periodKey) ||
                    !MatchesOwnedProjectionOrBaseline(rows.Entities[0], update, sellerId, invoiceId))
                    throw new InvalidOperationException("G4-5 cleanup refused a row that no longer matches the complete run-owned identity.");

                token.ThrowIfCancellationRequested();
                service.Delete("new_billingperiod", billingPeriodId);
                return FindByBusinessKey(service, churchId, periodKey, token).Entities.Count == 0;
            }, token);
            return (cleaned, null);
        }
        catch (Exception exception)
        {
            return (false, exception);
        }
    }

    /// <summary>按教會與唯一 period key 查回本輪帳期，對帳結果不以名稱或資料列順序合併。</summary>
    private static EntityCollection FindByBusinessKey(IOrganizationService service, Guid churchId, string periodKey,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_billingperiod")
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_periodkey", "new_invoicestatus",
                "new_invoicesellerid", "new_invoiceledgerid", "new_invoicerevision", "new_invoiceno", "versionnumber"),
            Criteria = new FilterExpression(LogicalOperator.And)
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition("new_periodkey", ConditionOperator.Equal, periodKey);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return rows;
    }

    /// <summary>確認查回列同時符合 Account、名稱與唯一帳期鍵，才能視為本輪建立結果。</summary>
    private static bool MatchesOwnedBaseRow(Entity row, Guid churchId, string name, string periodKey) =>
        row.LogicalName == "new_billingperiod" && row.Id != Guid.Empty &&
        row.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account" } tenant &&
        tenant.Id == churchId && row.GetAttributeValue<string>("new_name") == name &&
        row.GetAttributeValue<string>("new_periodkey") == periodKey;

    /// <summary>建立後只接受原始空投影或本輪完整 Pending 投影，避免清理他人改寫的資料。</summary>
    private static bool MatchesOwnedProjectionOrBaseline(Entity row, BillingInvoiceStatusUpdate? update,
        Guid sellerId, Guid invoiceId)
    {
        var seller = row.GetAttributeValue<string>("new_invoicesellerid");
        var invoice = row.GetAttributeValue<string>("new_invoiceledgerid");
        var revision = row.GetAttributeValue<string>("new_invoicerevision");
        var state = row.GetAttributeValue<OptionSetValue>("new_invoicestatus")?.Value;
        var number = row.GetAttributeValue<string>("new_invoiceno");
        var emptyBaseline = seller is null && invoice is null && revision is null && number is null &&
            state is null or Pending;
        if (emptyBaseline && update is null)
            return true;
        return update is not null && update.Source.BillingPeriodId == row.Id &&
            seller == sellerId.ToString("D") && invoice == invoiceId.ToString("D") &&
            revision == 1.ToString("D19", CultureInfo.InvariantCulture) && state == Pending && number is null;
    }

    /// <summary>重讀唯一主鍵，先確認本輪帳期的基礎身分，再向呼叫端提供 detached row。</summary>
    private static Entity ReadOwnedRowAsync(IDataverseConnectionManager manager, Guid churchId, string name,
        string periodKey, Guid billingPeriodId, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
        {
            var rows = FindByBusinessKey(service, churchId, periodKey, ct);
            if (rows.Entities.Count != 1 || rows.Entities[0].Id != billingPeriodId ||
                !MatchesOwnedBaseRow(rows.Entities[0], churchId, name, periodKey))
                throw new InvalidOperationException("G4-5 billing period row failed exact business-key readback.");
            return rows.Entities[0];
        }, ct);

    /// <summary>斷言正式 adapter 寫入的 seller／invoice D 字串、D19、Pending 與空票號均逐欄相符。</summary>
    private static void AssertProjection(Entity row, Guid sellerId, Guid invoiceId, long revision)
    {
        Assert.Equal(sellerId.ToString("D"), row.GetAttributeValue<string>("new_invoicesellerid"));
        Assert.Equal(invoiceId.ToString("D"), row.GetAttributeValue<string>("new_invoiceledgerid"));
        Assert.Equal(revision.ToString("D19", CultureInfo.InvariantCulture), row.GetAttributeValue<string>("new_invoicerevision"));
        Assert.Equal(Pending, row.GetAttributeValue<OptionSetValue>("new_invoicestatus")?.Value);
        Assert.Null(row.GetAttributeValue<string>("new_invoiceno"));
    }

    /// <summary>以唯一新證據檔保存本輪意圖及清理結果，避免覆寫先前失敗回執。</summary>
    private static async Task WriteNewJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(stream, value, cancellationToken: ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>唯一 LiveGS2 鎖擁有者；CreateNew 拒絕覆寫其他程序的鎖檔，釋放前核對原始內容。</summary>
    private sealed class D365LiveLock : IDisposable
    {
        private readonly string path;
        private readonly string content;
        private readonly FileStream stream;

        private D365LiveLock(string path, string content, FileStream stream)
        {
            this.path = path;
            this.content = content;
            this.stream = stream;
        }

        /// <summary>依 02 §5.1 建立 G4-5 專屬共享鎖，不覆寫現有 owner 資料。</summary>
        internal static D365LiveLock Acquire()
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SpeechMessage", "locks");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "test-env-d365.lock");
            var start = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8))
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var content = $"lane=B wp=G4-5-CR013-store start={start} purpose=LiveGS2\r\n";
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
                1024, FileOptions.WriteThrough);
            try
            {
                stream.Write(new UTF8Encoding(false, true).GetBytes(content));
                stream.Flush(flushToDisk: true);
                return new D365LiveLock(path, content, stream);
            }
            catch
            {
                stream.Dispose();
                if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content)
                    File.Delete(path);
                throw;
            }
        }

        /// <summary>先關閉鎖檔 handle，再比對本輪原文，僅刪除仍由本案例建立的同一把鎖。</summary>
        public void Dispose()
        {
            stream.Dispose();
            if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content)
                File.Delete(path);
        }
    }

    /// <summary>只保存合成教會識別與唯一原鍵，沒有憑證、賣方資料或真人個資。</summary>
    private sealed record BillingStatusLiveIntent(DateTimeOffset StartedUtc, string F12Code, Guid ChurchId,
        string Name, string PeriodKey);

    /// <summary>固定階段及例外型別的受限回執，不輸出 SDK 診斷、帳務內容或機密組態。</summary>
    private sealed record BillingStatusLiveReceipt(DateTimeOffset RecordedAtUtc, string Stage, string? BillingPeriodId,
        bool CleanupConfirmed, string? OperationFailureType, string? CleanupFailureType);
}
