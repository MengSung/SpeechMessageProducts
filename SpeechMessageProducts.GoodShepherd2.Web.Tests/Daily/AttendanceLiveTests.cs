/*
檔案整體說明
目的與定位：G2-1 的明確 LiveGS2 驗收，使用 F12 已建立的 g201 測試教會、正式 Dataverse 測試站及本輪自有前綴，
驗證每日簽到入口以合成的已驗事件呼叫真實 D365AttendanceWeeklyStore，十次投遞中八次初始寫入、兩次原事件重送，並保留寫入結果與時間讀回差供對帳。
主要流程：先以 CreateNew 取得 test-env-d365.lock，讀取受限 g201 F12 清冊並用 WhoAmI／Account 旗標重新核對
goodshepherd20。建立八個姓名帶本輪唯一前綴的合成 Contact，先查每個 Contact 在本週的週列為零，再經
CheckInHandler 寫入八筆主日出席並重播其中兩個相同 WebhookEnvelope；完成後逐一讀回正式週列、穩定事件 ID、
台北週鍵、來源與出席時間，最後以 RowVersion 條件刪除本輪前綴 Contact 所屬的確切週列及 Contact，逐項讀回零殘留。
使用邊界與維護：僅允許 F12 清冊中的固定 g201 Account 與 goodshepherd20 OrganizationId，不使用真實 LINE userId、
Channel secret、手機或 SQL；WebhookEnvelope 是由本測試直接建立的合成已驗事件，ICheckInEventAuthority 及 Reply sender
均為單案替身，因此本檔只驗證產品 handler 到真實 D365 出席 writer 的資料路徑，不宣稱 LINE 簽章或 F8/F3 實機驗收。
每次測試的 Contact 姓名含隨機本輪前綴，測試前必須讀回該前綴零筆，鎖持有期間同時保護前置、建立、讀回及清理。
遇到未知寫入結果時先以本輪前綴及原週鍵讀回，不以新識別重送；清理只作用於前綴、Contact、週列主鍵及替代鍵
全部吻合的本輪資料。若回讀不符或清理失敗，保留固定錯誤階段與不含識別的證據，不擴大刪除範圍。
租約由 GoodShepherd2SchedulingCrmLease 唯一取得及歸還；User Secrets 組態、SDK pool、D365 鎖、JsonDocument、
Host service provider 與證據串流由單一案例 owner 排序釋放。LiveGS2 只在明確 Category=LiveGS2、WP=G2-1 執行，
預設 Release 全方案篩選會排除本檔；沒有 F12 回執或鎖時在任何資料寫入前拒絕。
*/
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>在鎖定的 g201 測試教會驗證八筆首次簽到、兩筆原事件重送、逐筆讀回及精確回收。</summary>
[Collection(LiveGs2D365TestSuite.Name)]
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-1")]
public sealed class AttendanceLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string F12Code = "g201";
    private const string SyntheticChannel = "1234567890";
    private const int Active = 0;
    private const int Yes = 100000001;
    private const int SundaySource = 100000000;
    private const int ContactCount = 8;
    private const int ReplayCount = 2;
    private static readonly Guid Organization = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>
    /// 執行十個已驗事件 envelopes，其中前八個各屬不同合成 Contact，後兩個重播原事件。
    /// SDK 寫入、Authority 與 LINE Reply 分開驗責任，確保本項只測 G2-1 D365 出席資料路徑。
    /// </summary>
    [Fact]
    public async Task LiveGS2_G2_1_TenSyntheticCheckinsReadBackAndCleanup()
    {
        using var liveLock = D365LiveLock.Acquire();
        string? recoveryTag = Environment.GetEnvironmentVariable("GS2_G21_RECOVERY_TAG");
        if (recoveryTag is not null)
        {
            await RecoverFailedRunAsync(recoveryTag, output);
            return;
        }

        var accountId = ReadF12Account();
        string tag = Guid.NewGuid().ToString("N");
        string prefix = "GS2B-G21-" + tag + "-";
        string evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-1", "attendance-live-" + tag);
        Directory.CreateDirectory(evidenceDirectory);
        var intent = new LiveAttendanceIntent(DateTimeOffset.UtcNow, F12Code, tag, prefix);
        var intentPath = Path.Combine(evidenceDirectory, "intent.json");
        await using (var intentStream = new FileStream(intentPath, FileMode.CreateNew, FileAccess.Write,
                         FileShare.None, 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(intentStream, intent, cancellationToken: CancellationToken.None);
            await intentStream.FlushAsync(CancellationToken.None);
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var services = new ServiceCollection()
            .AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var instant = DateTimeOffset.UtcNow;
        var clock = new ChurchClock(new FixedClock(instant));
        var scope = new AttendanceScope(Organization, accountId);
        var churchDate = clock.ToChurchTime(instant.UtcDateTime, "Asia/Taipei").Date;
        var week = churchDate.AddDays(1 - ((int)churchDate.DayOfWeek + 1) % 7);
        var deployment = new SchedulingOptions(Product, Organization,
            "Server=127.0.0.1,1;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true;Connect Timeout=1");
        var store = new D365AttendanceWeeklyStore(clock, manager, deployment);
        var writes = new RecordingAttendanceWriter(store);
        var syntheticContacts = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var authority = new SyntheticAttendanceAuthority(scope, SyntheticChannel, syntheticContacts);
        var replies = new SyntheticReplyRecorder();
        var handler = new CheckInHandler(authority, new CheckInService(clock, writes), replies);
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        int createdContacts = 0;
        int writtenRows = 0;
        int readBackRows = 0;
        double[]? readbackTimeDeltaMilliseconds = null;
        int deletedRows = 0;
        int deletedContacts = 0;
        string stage = "tenant-preflight";

        try
        {
            var contactIds = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => CreateSyntheticContacts(service, accountId, prefix, deadline.Token), deadline.Token);
            createdContacts = contactIds.Length;
            if (contactIds.Length != ContactCount)
                throw new InvalidOperationException("G2-1 synthetic Contact setup did not return eight rows.");

            stage = "empty-week-baseline";
            var baselineRows = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                var rows = new List<Guid>(ContactCount);
                foreach (var contactId in contactIds)
                {
                    var matches = FindWeeklyRow(service, WeeklyRowId(scope, contactId, week), deadline.Token);
                    if (matches.Count != 0)
                        rows.Add(contactId);
                }
                return rows.ToArray();
            }, deadline.Token);
            if (baselineRows.Length != 0)
                throw new InvalidOperationException("G2-1 deterministic weekly-row baseline is not empty.");

            stage = "ten-synthetic-events";
            var envelopes = new List<WebhookEnvelope>(ContactCount);
            for (var index = 0; index < ContactCount; index++)
            {
                var lineUserId = "U" + Guid.NewGuid().ToString("N");
                syntheticContacts.Add(lineUserId, contactIds[index]);
                envelopes.Add(CreateEnvelope(tag, index, lineUserId));
            }

            stage = "eight-initial-signatures";
            foreach (var envelope in envelopes)
            {
                await handler.HandleAsync(envelope, deadline.Token);
                writtenRows++;
            }

            stage = "first-event-replay";
            await handler.HandleAsync(envelopes[0], deadline.Token);

            stage = "second-event-replay";
            await handler.HandleAsync(envelopes[1], deadline.Token);

            stage = "reply-count-readback";
            Assert.Equal(ContactCount + ReplayCount, replies.Results.Count);
            Assert.Equal(ContactCount + ReplayCount, writes.CreatedResults.Length);
            Assert.All(writes.CreatedResults.Take(ContactCount), created => Assert.True(created));
            for (var index = 0; index < ContactCount; index++)
                Assert.Equal(writes.CreatedResults[index] ? CheckInReply.Recorded : CheckInReply.AlreadyRecorded,
                    replies.Results[index]);
            Assert.All(replies.Results.Skip(ContactCount), result => Assert.Equal(CheckInReply.AlreadyRecorded, result));
            Assert.All(writes.CreatedResults.Skip(ContactCount), created => Assert.False(created));

            stage = "weekly-row-readback";
            var readbacks = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => ReadAttendanceRows(service, scope, contactIds, week, deadline.Token), deadline.Token);
            var timeDeltas = new List<double>(readbacks.Count);
            foreach (var readback in readbacks)
            {
                if (readback.WeekKey != week.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ||
                    readback.DedupeKey != "gs2wk1-" + readback.RowId.ToString("N") ||
                    readback.Source != SundaySource || readback.SundayCount != 1 ||
                    readback.SignedAtUtc is not { } signedAt ||
                    Math.Abs((signedAt - instant).TotalSeconds) > 2)
                    throw new InvalidOperationException("G2-1 LiveGS2 weekly attendance readback does not match its owned event.");
                timeDeltas.Add(Math.Round((signedAt - instant).TotalMilliseconds, 3));
                readBackRows++;
            }
            readbackTimeDeltaMilliseconds = timeDeltas.ToArray();
        }
        catch (Exception error)
        {
            operationFailure = error;
        }

        string operationStage = stage;
        using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            stage = "exact-prefix-cleanup";
            var result = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => CleanupSyntheticData(service, accountId, prefix, scope, week, instant, cleanupDeadline.Token),
                cleanupDeadline.Token);
            deletedRows = result.DeletedRows;
            deletedContacts = result.DeletedContacts;
            stage = "cleanup-complete";
        }
        catch (Exception error)
        {
            cleanupFailure = error;
        }

        var receipt = new LiveAttendanceReceipt(DateTimeOffset.UtcNow, F12Code, createdContacts,
            ContactCount + ReplayCount, ReplayCount, writtenRows, readBackRows, deletedRows, deletedContacts,
            operationFailure is null, cleanupFailure is null, FailureTypeChain(operationFailure),
            replies.Results.Select(reply => reply.ToString()).ToArray(), writes.CreatedResults.ToArray(),
            readbackTimeDeltaMilliseconds,
            FailureTypeChain(cleanupFailure),
            operationStage, stage);
        var receiptPath = Path.Combine(evidenceDirectory, "readback.json");
        using var receiptDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using (var receiptStream = new FileStream(receiptPath, FileMode.CreateNew, FileAccess.Write,
                         FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(receiptStream, receipt, cancellationToken: receiptDeadline.Token);
            await receiptStream.FlushAsync(receiptDeadline.Token);
        }
        string receiptHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(receiptPath, receiptDeadline.Token)));
        output.WriteLine("G2-1 LiveGS2 receipt SHA-256 " + receiptHash);

        if (operationFailure is not null && cleanupFailure is not null)
            throw new InvalidOperationException("G2-1 LiveGS2 failed and exact-prefix cleanup also failed (" +
                operationFailure.GetType().Name + ", " + cleanupFailure.GetType().Name + ").");
        if (cleanupFailure is not null)
            throw new InvalidOperationException("G2-1 LiveGS2 exact-prefix cleanup failed (" +
                cleanupFailure.GetType().Name + ").");
        if (operationFailure is not null)
            throw new InvalidOperationException("G2-1 LiveGS2 failed (" + operationFailure.GetType().Name + ").");

        Assert.Equal(ContactCount, createdContacts);
        Assert.Equal(ContactCount, writtenRows);
        Assert.Equal(ContactCount, readBackRows);
        Assert.Equal(ContactCount, deletedRows);
        Assert.Equal(ContactCount, deletedContacts);
    }

    /// <summary>只恢復本測試具名回執留下的隨機前綴；每筆 Contact 與週列均先核對再以原版次清理。</summary>
    private static async Task RecoverFailedRunAsync(string tag, ITestOutputHelper output)
    {
        if (!Guid.TryParseExact(tag, "N", out var runId) || runId == Guid.Empty ||
            !string.Equals(runId.ToString("N"), tag, StringComparison.Ordinal))
            throw new InvalidOperationException("G2-1 recovery tag is invalid.");

        string evidenceRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-1");
        string runDirectory = Path.Combine(evidenceRoot, "attendance-live-" + tag);
        string receiptPath = Path.Combine(runDirectory, "readback.json");
        var original = JsonSerializer.Deserialize<LiveAttendanceReceipt>(await File.ReadAllBytesAsync(receiptPath))
            ?? throw new InvalidOperationException("G2-1 recovery receipt is missing.");
        if (original.F12Code != F12Code || original.ContactsCreated != ContactCount ||
            original.SignedEvents != ContactCount + ReplayCount || original.WrittenRows != ContactCount ||
            original.ReadBackRows != 0 || original.DeletedRows != 0 || original.DeletedContacts != 0 ||
            original.OperationPassed || original.CleanupPassed || original.LastStage != "exact-prefix-cleanup")
            throw new InvalidOperationException("G2-1 recovery receipt does not match the known incomplete run.");

        Guid accountId = ReadF12Account();
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var services = new ServiceCollection()
            .AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var instant = original.CompletedAtUtc;
        var clock = new ChurchClock(new FixedClock(instant));
        var scope = new AttendanceScope(Organization, accountId);
        var churchDate = clock.ToChurchTime(instant.UtcDateTime, "Asia/Taipei").Date;
        var week = churchDate.AddDays(1 - ((int)churchDate.DayOfWeek + 1) % 7);
        string prefix = "GS2B-G21-" + tag + "-";
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
            service => CleanupFailedAttendance(service, accountId, prefix, scope, week, instant, deadline.Token),
            deadline.Token);

        var recovered = original with
        {
            CompletedAtUtc = DateTimeOffset.UtcNow,
            DeletedRows = result.DeletedRows,
            DeletedContacts = result.DeletedContacts,
            CleanupPassed = true,
            LastStage = "reconciled-and-cleaned"
        };
        string recoveryPath = Path.Combine(runDirectory, "recovery-readback.json");
        await using (var stream = new FileStream(recoveryPath, FileMode.CreateNew, FileAccess.Write,
                         FileShare.None, 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(stream, recovered, cancellationToken: deadline.Token);
            await stream.FlushAsync(deadline.Token);
        }

        string hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(recoveryPath, deadline.Token)));
        output.WriteLine("G2-1 exact-prefix recovery completed. Evidence SHA-256 " + hash);
        Assert.Equal(ContactCount, result.DeletedRows);
        Assert.Equal(ContactCount, result.DeletedContacts);
    }

    /// <summary>讀回完整舊意圖並以唯一 test tag、主鍵與 RowVersion 條件刪除，拒絕任何欄位或時間窗不符列。</summary>
    private static CleanupResult CleanupFailedAttendance(IOrganizationService service, Guid accountId, string prefix,
        AttendanceScope scope, DateTime week, DateTimeOffset receiptAtUtc, CancellationToken ct)
    {
        VerifyTestChurch(service, accountId, ct);
        var contacts = FindSyntheticContacts(service, accountId, prefix, ct);
        if (contacts.Count != ContactCount)
            throw new InvalidOperationException("G2-1 failed run does not have its exact eight Contact rows.");

        DateTimeOffset minimumCreatedAt = receiptAtUtc.AddMinutes(-2);
        DateTimeOffset maximumCreatedAt = receiptAtUtc.AddSeconds(2);
        var contactIds = new HashSet<Guid>();
        var contactsBySequence = new HashSet<int>();
        foreach (var contact in contacts)
        {
            ct.ThrowIfCancellationRequested();
            string firstName = contact.GetAttributeValue<string>("firstname") ?? string.Empty;
            if (!contactIds.Add(contact.Id) || !firstName.StartsWith(prefix, StringComparison.Ordinal) ||
                !int.TryParse(firstName.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int sequence) ||
                sequence is < 0 or >= ContactCount || !contactsBySequence.Add(sequence) ||
                firstName != prefix + sequence.ToString("D2", CultureInfo.InvariantCulture))
                throw new InvalidOperationException("G2-1 recovery Contact identity is outside the exact owned prefix.");
            VerifyCreatedWindow(contact, minimumCreatedAt, maximumCreatedAt);
        }

        var rowsToDelete = new List<(Guid RowId, Entity Row)>(ContactCount);
        foreach (var contact in contacts)
        {
            ct.ThrowIfCancellationRequested();
            Guid rowId = WeeklyRowId(scope, contact.Id, week);
            var rows = FindWeeklyRow(service, rowId, ct);
            var row = Assert.Single(rows);
            if (row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is not
                    { LogicalName: "contact", Id: var rowContact } || rowContact != contact.Id ||
                row.GetAttributeValue<string>("new_weekkey") != week.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ||
                row.GetAttributeValue<string>("new_dedupekey") != "gs2wk1-" + rowId.ToString("N") ||
                row.GetAttributeValue<OptionSetValue>("new_source") is not { Value: SundaySource } ||
                row.GetAttributeValue<int?>("new_sunday_present_this_week") != 1 ||
                row.GetAttributeValue<int?>("new_group_present_this_week") is not null ||
                row.GetAttributeValue<int?>("new_prayer_meeting_number") is not null ||
                row.GetAttributeValue<DateTime?>("new_sunday_signing_time") is not { } signedAt ||
                DateTime.SpecifyKind(signedAt, DateTimeKind.Utc) < minimumCreatedAt.UtcDateTime ||
                DateTime.SpecifyKind(signedAt, DateTimeKind.Utc) > maximumCreatedAt.UtcDateTime)
                throw new InvalidOperationException("G2-1 recovery weekly row is outside its original test intent.");
            VerifyCreatedWindow(row, minimumCreatedAt, maximumCreatedAt);
            rowsToDelete.Add((rowId, row));
        }

        var deletedRows = 0;
        foreach (var (rowId, row) in rowsToDelete)
        {
            ct.ThrowIfCancellationRequested();
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference("new_present_record", rowId) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            ct.ThrowIfCancellationRequested();
            if (FindWeeklyRow(service, rowId, ct).Count != 0)
                throw new InvalidOperationException("G2-1 recovery weekly row remains after cleanup.");
            deletedRows++;
        }

        foreach (var contact in contacts)
        {
            ct.ThrowIfCancellationRequested();
            if (FindWeeklyRow(service, WeeklyRowId(scope, contact.Id, week), ct).Count != 0)
                throw new InvalidOperationException("G2-1 recovery Contact still owns an attendance row.");
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference("contact", contact.Id) { RowVersion = contact.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            ct.ThrowIfCancellationRequested();
        }

        if (FindSyntheticContacts(service, accountId, prefix, ct).Count != 0)
            throw new InvalidOperationException("G2-1 recovery prefix remains after cleanup.");
        return new CleanupResult(deletedRows, contacts.Count);
    }

    /// <summary>在單一已驗租約中逐鍵讀取八筆週列，回傳純值以免 SDK 實體逸出租約。</summary>
    private static List<AttendanceRowReadback> ReadAttendanceRows(IOrganizationService service,
        AttendanceScope scope, Guid[] contactIds, DateTime week, CancellationToken ct)
    {
        if (contactIds.Length != ContactCount || contactIds.Distinct().Count() != ContactCount)
            throw new InvalidOperationException("G2-1 LiveGS2 readback Contact set is incomplete.");

        var result = new List<AttendanceRowReadback>(ContactCount);
        var rowIds = new HashSet<Guid>();
        foreach (var contactId in contactIds)
        {
            ct.ThrowIfCancellationRequested();
            Guid rowId = WeeklyRowId(scope, contactId, week);
            var rows = FindWeeklyRow(service, rowId, ct);
            if (rows.Count != 1 || !rowIds.Add(rowId))
                throw new InvalidOperationException("G2-1 LiveGS2 deterministic weekly row is missing or duplicated.");

            var row = rows[0];
            if (row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is not
                    { LogicalName: "contact", Id: var rowContact } || rowContact != contactId ||
                string.IsNullOrWhiteSpace(row.RowVersion) ||
                row.GetAttributeValue<DateTime?>("new_sunday_signing_time") is not { } signedAt)
                throw new InvalidOperationException("G2-1 LiveGS2 weekly row failed its identity or time readback.");

            result.Add(new AttendanceRowReadback(rowId, row.GetAttributeValue<string>("new_weekkey"),
                row.GetAttributeValue<string>("new_dedupekey"),
                row.GetAttributeValue<OptionSetValue>("new_source")?.Value ?? -1,
                row.GetAttributeValue<int?>("new_sunday_present_this_week") ?? 0,
                new DateTimeOffset(DateTime.SpecifyKind(signedAt, DateTimeKind.Utc))));
        }

        return result;
    }

    /// <summary>確認系統建立時間屬於失敗案例回執的短暫時間窗，不用姓名或組織外資料作刪除依據。</summary>
    private static void VerifyCreatedWindow(Entity row, DateTimeOffset minimum, DateTimeOffset maximum)
    {
        var created = row.GetAttributeValue<DateTime?>("createdon");
        if (created is null)
            throw new InvalidOperationException("G2-1 recovery row has no authoritative CreatedOn value.");
        var createdUtc = new DateTimeOffset(DateTime.SpecifyKind(created.Value, DateTimeKind.Utc));
        if (createdUtc < minimum || createdUtc > maximum)
            throw new InvalidOperationException("G2-1 recovery row is outside the original test time window.");
    }

    /// <summary>僅保存故障型別鏈以利分類，不輸出 SDK 例外本文、URL、組織識別或其他連線資訊。</summary>
    private static string? FailureTypeChain(Exception? error)
    {
        if (error is null)
            return null;

        var types = new List<string>(4);
        for (var current = error; current is not null && types.Count < 4; current = current.InnerException)
            types.Add(current.GetType().Name);
        return string.Join("->", types);
    }

    /// <summary>包裝正式測試站 writer，只收集本案例首次／重送布林結果供診斷，不改寫交易行為。</summary>
    private sealed class RecordingAttendanceWriter(IAttendanceWriter inner) : IAttendanceWriter
    {
        private readonly List<bool> createdResults = [];

        /// <summary>回傳每次正式 writer 的純布林結果，序列只在單一測試案例存活。</summary>
        internal bool[] CreatedResults => createdResults.ToArray();

        /// <summary>await 原始 writer 後記錄結果，不保存出席列、Contact、SDK 或操作資源。</summary>
        public async Task<bool> TryRecordAsync(AttendanceRecord record, CancellationToken cancellationToken)
        {
            bool created = await inner.TryRecordAsync(record, cancellationToken);
            createdResults.Add(created);
            return created;
        }
    }

    /// <summary>只允許歷史 F12 handoff 中確認建立的 g201 Account，之後仍由本輪 SDK 讀回旗標。</summary>
    internal static Guid ReadF12Account()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        if (ReadText(root, "organization") != "goodshepherd20" || ReadText(root, "product") != Product ||
            ReadText(root, "code") != F12Code || ReadText(root, "creationOutcome") != "confirmed" ||
            !root.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("G2-1 F12 handoff is not the approved g201 test manifest.");

        var ids = records.EnumerateArray()
            .Where(record => ReadText(record, "entity") == "account")
            .Select(record => Guid.TryParseExact(ReadText(record, "id"), "D", out var id) ? id : Guid.Empty)
            .ToArray();
        if (ids.Length != 1 || ids[0] == Guid.Empty)
            throw new InvalidOperationException("G2-1 F12 handoff does not contain one Account identity.");
        return ids[0];
    }

    /// <summary>只讀 JSON 字串欄位；任何缺漏或錯型都交由固定 manifest 驗證拒絕。</summary>
    private static string? ReadText(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    /// <summary>在固定組織租約中核對 g201 測試旗標與本輪唯一前綴，再建立八個合成 Contact。</summary>
    private static Guid[] CreateSyntheticContacts(IOrganizationService service, Guid accountId,
        string prefix, CancellationToken ct)
    {
        VerifyTestChurch(service, accountId, ct);
        if (FindSyntheticContacts(service, accountId, prefix, ct).Count != 0)
            throw new InvalidOperationException("G2-1 synthetic Contact prefix already exists.");

        var requests = new OrganizationRequestCollection();
        for (var index = 0; index < ContactCount; index++)
        {
            ct.ThrowIfCancellationRequested();
            requests.Add(new CreateRequest
            {
                Target = new Entity("contact")
                {
                    ["firstname"] = prefix + index.ToString("D2", CultureInfo.InvariantCulture),
                    ["lastname"] = "合成簽到驗收",
                    ["parentcustomerid"] = new EntityReference("account", accountId)
                }
            });
        }

        try
        {
            if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = true })
                is not ExecuteTransactionResponse)
                throw new InvalidOperationException("G2-1 Contact setup transaction response was not confirmed.");
        }
        catch
        {
            // 交易結果未知時禁止重送 Create。外層只依本輪 firstname prefix 查回並清理。
            throw new InvalidOperationException("G2-1 synthetic Contact setup requires exact-prefix reconciliation.");
        }

        var contacts = FindSyntheticContacts(service, accountId, prefix, ct);
        if (contacts.Count != ContactCount || contacts.Select(contact => contact.Id).Distinct().Count() != ContactCount)
            throw new InvalidOperationException("G2-1 synthetic Contact transaction readback is incomplete.");
        return contacts.Select(contact => contact.Id).ToArray();
    }

    /// <summary>只接受完整、唯一且仍在同一 g201 測試 Account 下的本輪合成 Contact 前綴。</summary>
    private static DataCollection<Entity> FindSyntheticContacts(IOrganizationService service, Guid accountId,
        string prefix, CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("firstname", "lastname", "parentcustomerid", "statecode", "versionnumber", "createdon"),
            TopCount = ContactCount + 1
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, accountId);
        query.Criteria.AddCondition("firstname", ConditionOperator.BeginsWith, prefix);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > ContactCount)
            throw new InvalidOperationException("G2-1 synthetic Contact prefix query is incomplete.");

        var identities = new HashSet<Guid>();
        foreach (var row in rows.Entities)
        {
            if (row is not { LogicalName: "contact" } || row.Id == Guid.Empty || !identities.Add(row.Id) ||
                row.GetAttributeValue<string>("firstname") is not { } firstName || !firstName.StartsWith(prefix, StringComparison.Ordinal) ||
                row.GetAttributeValue<string>("lastname") != "合成簽到驗收" ||
                row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var tenant } ||
                tenant != accountId || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
                string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidOperationException("G2-1 synthetic Contact prefix row failed ownership checks.");
        }
        return rows.Entities;
    }

    /// <summary>清理前逐欄核對每個本輪週列，只有 deterministic 主鍵、替代鍵、教會 Contact 與場次皆相符才刪除。</summary>
    private static CleanupResult CleanupSyntheticData(IOrganizationService service, Guid accountId, string prefix,
        AttendanceScope scope, DateTime week, DateTimeOffset expectedAt, CancellationToken ct)
    {
        VerifyTestChurch(service, accountId, ct);
        var contacts = FindSyntheticContacts(service, accountId, prefix, ct);
        var deletedRows = 0;
        foreach (var contact in contacts)
        {
            ct.ThrowIfCancellationRequested();
            Guid rowId = WeeklyRowId(scope, contact.Id, week);
            var rows = FindWeeklyRow(service, rowId, ct);
            if (rows.Count == 0)
                continue;
            var row = Assert.Single(rows);
            if (row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is not
                    { LogicalName: "contact", Id: var rowContact } || rowContact != contact.Id ||
                row.GetAttributeValue<string>("new_weekkey") != week.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ||
                row.GetAttributeValue<string>("new_dedupekey") != "gs2wk1-" + rowId.ToString("N") ||
                row.GetAttributeValue<OptionSetValue>("new_source") is not { Value: SundaySource } ||
                row.GetAttributeValue<int?>("new_sunday_present_this_week") != 1 ||
                row.GetAttributeValue<DateTime?>("new_sunday_signing_time") is not { } signedAt ||
                Math.Abs((DateTime.SpecifyKind(signedAt, DateTimeKind.Utc) - expectedAt.UtcDateTime).TotalSeconds) > 2)
                throw new InvalidOperationException("G2-1 attendance row is outside the exact test-owned prefix.");

            if (string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidOperationException("G2-1 attendance cleanup requires a row version.");
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference("new_present_record", rowId) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            ct.ThrowIfCancellationRequested();
            if (FindWeeklyRow(service, rowId, ct).Count != 0)
                throw new InvalidOperationException("G2-1 attendance cleanup did not read back zero rows.");
            deletedRows++;
        }

        foreach (var contact in contacts)
        {
            ct.ThrowIfCancellationRequested();
            if (FindWeeklyRow(service, WeeklyRowId(scope, contact.Id, week), ct).Count != 0)
                throw new InvalidOperationException("G2-1 Contact still has an attendance row after cleanup.");
            if (string.IsNullOrWhiteSpace(contact.RowVersion))
                throw new InvalidOperationException("G2-1 Contact cleanup requires a row version.");
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference("contact", contact.Id) { RowVersion = contact.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            ct.ThrowIfCancellationRequested();
            var remaining = service.RetrieveMultiple(new QueryExpression("contact")
            {
                ColumnSet = new ColumnSet("contactid"),
                TopCount = 1,
                Criteria = { Conditions = { new ConditionExpression("contactid", ConditionOperator.Equal, contact.Id) } }
            });
            if (remaining is null || remaining.MoreRecords || remaining.Entities.Count != 0)
                throw new InvalidOperationException("G2-1 synthetic Contact cleanup did not read back zero.");
        }

        if (FindSyntheticContacts(service, accountId, prefix, ct).Count != 0)
            throw new InvalidOperationException("G2-1 synthetic Contact prefix remains after cleanup.");
        return new CleanupResult(deletedRows, contacts.Count);
    }

    /// <summary>以 deterministic 原週列主鍵讀回零或唯一列，不查找或刪除其他 Contact／週鍵資料。</summary>
    private static DataCollection<Entity> FindWeeklyRow(IOrganizationService service, Guid rowId, CancellationToken ct)
    {
        var query = new QueryExpression("new_present_record")
        {
            ColumnSet = new ColumnSet("new_contact_new_present_record", "new_weekkey", "new_dedupekey", "new_source",
                "new_sunday_present_this_week", "new_sunday_signing_time", "new_group_present_this_week",
                "new_prayer_meeting_number", "statecode", "versionnumber", "createdon", "modifiedon"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_present_recordid", ConditionOperator.Equal, rowId);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1 ||
            result.Entities.Any(row => row.LogicalName != "new_present_record" || row.Id != rowId ||
                string.IsNullOrWhiteSpace(row.RowVersion)))
            throw new InvalidOperationException("G2-1 deterministic attendance key returned an ambiguous row.");
        return result.Entities;
    }

    /// <summary>再讀回固定測試旗標、有效狀態與正式 g201 代碼，任何漂移在測試資料建立前拒絕。</summary>
    internal static void VerifyTestChurch(IOrganizationService service, Guid accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve("account", accountId,
            new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: "account", Id: var id } || id != accountId ||
            row.GetAttributeValue<string>("new_tenantcode") != F12Code ||
            row.GetAttributeValue<string>("new_product") != Product ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            row.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            row.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes })
            throw new InvalidOperationException("G2-1 g201 is not the active GoodShepherd2 test church.");
    }

    /// <summary>沿既有正式週列鍵算法重建唯一主鍵；Contact 與週日均來自本輪已驗範圍。</summary>
    private static Guid WeeklyRowId(AttendanceScope scope, Guid contactId, DateTime week) =>
        DeterministicGuid.Create("Gs2.CheckIn.WeeklyAttendance.v1", scope.OrganizationId, scope.ChurchId,
            contactId, week.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

    /// <summary>建構已驗 event 快照，source user 僅為本地合成識別，不映射真人或實際 LINE 帳號。</summary>
    private static WebhookEnvelope CreateEnvelope(string tag, int index, string lineUserId)
    {
        var evt = new
        {
            type = "message",
            webhookEventId = "g21-" + tag + "-" + index.ToString("D2", CultureInfo.InvariantCulture),
            replyToken = "synthetic-reply-" + tag + "-" + index.ToString("D2", CultureInfo.InvariantCulture),
            source = new { type = "user", userId = lineUserId },
            message = new { type = "text", text = "主日出席" }
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(evt));
        return new WebhookEnvelope(SyntheticChannel, document.RootElement.Clone());
    }

    /// <summary>排他建立本輪 D365 鎖；已有任何 owner 時拒絕執行，結束只釋放本案例建立且內容仍相符的檔案。</summary>
    internal sealed class D365LiveLock : IDisposable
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

        /// <summary>依 02 §5.1 使用 ProgramData 共用鎖位置並原子拒絕既有鎖，不覆寫或清除其他 owner。</summary>
        internal static D365LiveLock Acquire()
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SpeechMessage", "locks");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "test-env-d365.lock");
            var start = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8))
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var content = $"lane=B wp=G2-1 start={start} purpose=LiveGS2\r\n";
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024,
                FileOptions.WriteThrough);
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

        /// <summary>關閉把手後比對本輪原文，只刪除仍由本案例持有的同一把鎖。</summary>
        public void Dispose()
        {
            stream.Dispose();
            if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content)
                File.Delete(path);
        }
    }

    /// <summary>本測試擁有的匿名 UTC 來源；固定單一週鍵且沒有背景工作或時鐘資源。</summary>
    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        /// <summary>回傳本輪唯一的 UTC 瞬間，不讀系統 local、不跨案例共用。</summary>
        public DateTimeOffset UtcNow { get; } = utcNow.ToUniversalTime();
    }

    /// <summary>只允許本測試指定的合成 userId／Contact 對照，不查 LINE 或保存全域授權。</summary>
    private sealed class SyntheticAttendanceAuthority(AttendanceScope scope, string channelId,
        IReadOnlyDictionary<string, Guid> contacts) : ICheckInEventAuthority
    {
        /// <summary>從單筆 envelope 的合成主體回傳一個本案例 F12 Contact，錯誤 Channel 或未知主體拒絕。</summary>
        public ValueTask<CheckInMember?> ResolveAsync(WebhookEnvelope envelope, string subject, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (envelope.ChannelId != channelId || !contacts.TryGetValue(subject, out var contactId))
                return ValueTask.FromResult<CheckInMember?>(null);
            return ValueTask.FromResult<CheckInMember?>(new CheckInMember(scope, contactId, null));
        }
    }

    /// <summary>測試擁有的無網路 Reply sink，只記錄固定結果碼供同事件重播斷言。</summary>
    private sealed class SyntheticReplyRecorder : ICheckInReplySender
    {
        /// <summary>本案例收到的固定 Reply 分類，不保存事件本文或 Reply token。</summary>
        internal List<CheckInReply> Results { get; } = [];

        /// <summary>模擬單次 Reply 已處理，不建立網路 client、不保留 envelope。</summary>
        public ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply,
            CheckInVerseReply? verse, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (envelope.ReplyToken is null || member.Scope.ChurchId == Guid.Empty || verse is not null)
                throw new InvalidOperationException("G2-1 synthetic Reply boundary is invalid.");
            Results.Add(reply);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>清理完成後的固定純值回執，不含 Account、Contact、row ID 或任何連線設定。</summary>
    private sealed record CleanupResult(int DeletedRows, int DeletedContacts);

    /// <summary>只跨出 SDK 租約的欄位值；不保存 Entity、RowVersion、連線或請求識別。</summary>
    private sealed record AttendanceRowReadback(Guid RowId, string? WeekKey, string? DedupeKey,
        int Source, int SundayCount, DateTimeOffset? SignedAtUtc);

    /// <summary>建立資料前保存唯一前綴，確保傳輸結果不明時可依原意圖做精確讀回與清理。</summary>
    private sealed record LiveAttendanceIntent(DateTimeOffset StartedAtUtc, string F12Code, string Tag, string Prefix);

    /// <summary>本輪完成證據只輸出數量、UTC 時間、寫入分類與時間差，絕不輸出合成名稱或正式識別。</summary>
    private sealed record LiveAttendanceReceipt(DateTimeOffset CompletedAtUtc, string F12Code, int ContactsCreated,
        int SignedEvents, int ReplayedEvents, int WrittenRows, int ReadBackRows, int DeletedRows,
        int DeletedContacts, bool OperationPassed, bool CleanupPassed, string? OperationFailureTypes,
        string[]? ReplyResults, bool[]? WriteResults, double[]? ReadbackTimeDeltaMilliseconds,
        string? CleanupFailureTypes, string? OperationStage, string LastStage);
}
