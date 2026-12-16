/*
檔案整體說明
目的與定位：M3 第一輪步驟 1 的 goodshepherd20 LiveGS2 案例，透過完整產品 Host 驗證正式出席 adapter。
主要流程：從固定 g280 test-tenant manifest 取測試 Account，先核對租戶旗標與本輪前綴為零；建立十名本輪合成 Contact，
經正式 CheckInHandler 與 D365AttendanceWeeklyStore 寫入十筆主日出席，再重送其中兩個原事件並讀回唯一週列。
最後依固定 Contact ID、正式週列 ID、資料歸屬、替代鍵及 RowVersion 精確刪除，逐鍵確認週列、Contact 與前綴均為零。
信任邊界與隔離：只連已設定的 goodshepherd20，教會代碼固定 g280；LINE 主體、Channel、Reply 皆為本案例合成值，
無手機、真實會友、F4/F5、SQL、測試站部署或真實 LINE 外送。metadata 契約以線 C Published 快照離線預檢，
正式寫入仍由 D365 adapter 的 WhoAmI、Account、Contact、週鍵及唯一列檢查保護。
資源生命週期：安全入口獨占 D365 協作鎖；本案例唯一擁有完整 Host、DI scope、manifest 解析、證據檔與有限期限，
清理在主機停止前完成，SDK 租約經 adapter 確定歸還，Host 停止後檢查四項資源計數歸零及 loopback listener 關閉。
失敗或傳輸結果未知時只查本輪預先保存的固定主鍵與前綴，不重送建立；若資料不符或清理未確認，保留回執並使測試失敗。
正式週查詢失敗時，回執另記查詢筆數、Contact 主鍵直查筆數及確定週鍵筆數，不記錄 Contact 主鍵或個人資料，供分辨查詢投影缺列與提交缺失。
驗證：透過 Invoke-Gs2ProjectTest.ps1 以明示 goodshepherd20、WP=M3 執行；離線結果不會被當成 LiveGS2。
*/
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>驗證 M3 主日簽到在 g280 的正式 Host、D365 寫入器與同事件重播閉環。</summary>
[Collection(LiveGs2D365TestSuite.Name)]
[Trait("Category", "LiveGS2")]
[Trait("WP", "M3")]
public sealed class M3AttendanceLiveTests(ITestOutputHelper output)
{
    private const string TenantCode = "g280";
    private const string Product = "GoodShepherd2";
    private const int Active = 0;
    private const int Yes = 100000001;
    private const int SundaySource = 100000000;
    private const int ContactCount = 10;
    private const int ReplayCount = 2;
    private const string SyntheticChannel = "1234567890";
    private static readonly int[] ExpectedSourceChoices = [100000000, 100000001, 100000002, 100000003];
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>唯讀對帳最近兩次失敗場次，確認既存 Contact 主鍵沒有留下本輪出席子列。</summary>
    [Fact]
    [Trait("Kind", "D365Readback")]
    public async Task LiveGS2_M3_ReadbackOnly_ReconcileRecentFailedRunIdentities()
    {
        string evidenceRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "M3");
        string[] runTags =
        [
            "1cf233a06b114f10a7b7f9ba9e2fcce7",
            "4279f2d954eb4da2bde3164b6254db51"
        ];
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await using var liveHost = await M3M4LiveHost.OpenAsync();
        var manager = liveHost.Services.GetRequiredService<IDataverseConnectionManager>();
        var clock = liveHost.Services.GetRequiredService<IChurchClock>();
        var manifest = ReadTenantManifest(FindRepositoryRoot());
        var results = new List<PriorRunReadback>(runTags.Length);

        foreach (string runTag in runTags)
        {
            deadline.Token.ThrowIfCancellationRequested();
            string directory = Path.Combine(evidenceRoot, "attendance-live-" + runTag);
            var intent = JsonSerializer.Deserialize<LiveIntent>(File.ReadAllBytes(Path.Combine(directory, "intent.json")))
                ?? throw new InvalidDataException("M3 prior-run intent was empty.");
            if (intent.TenantCode != TenantCode || intent.RunTag != runTag ||
                intent.Prefix != "GS2B-M3-" + runTag + "-" || intent.ContactIds.Length != ContactCount)
                throw new InvalidDataException("M3 prior-run intent is outside this lane's exact test scope.");

            var counts = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                VerifyTestChurch(service, manifest.TenantId);
                var contacts = FindContactsByIds(service, intent.ContactIds, deadline.Token);
                if (contacts.Any(contact => contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                        { LogicalName: "account", Id: var owner } || owner != manifest.TenantId ||
                    contact.GetAttributeValue<string>("firstname") is not { } first ||
                    !first.StartsWith(intent.Prefix, StringComparison.Ordinal) ||
                    contact.GetAttributeValue<string>("lastname") != "合成簽到驗收"))
                    throw new InvalidDataException("M3 prior-run Contact does not match its saved test-only intent.");
                var rows = ReadRowsByContactIds(service, intent.ContactIds, deadline.Token);
                var rowDetails = rows.Select(row =>
                {
                    string? weekKey = row.GetAttributeValue<string>("new_weekkey");
                    DateTime? week = weekKey is { Length: 8 } && DateTime.TryParseExact(weekKey, "yyyyMMdd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedWeek)
                        ? DateTime.SpecifyKind(parsedWeek.Date, DateTimeKind.Unspecified)
                        : null;
                    DateTime? expectedDate = week is { } localWeek
                        ? clock.ToUtc(new LocalDateTimeOfChurch(localWeek, "Asia/Taipei"))
                        : null;
                    var contactId = row.GetAttributeValue<EntityReference>("new_contact_new_present_record")!.Id;
                    return new PriorAttendanceRow(row.Id, contactId, row.GetAttributeValue<DateTime?>("new_sunday_date"),
                        weekKey, row.GetAttributeValue<string>("new_dedupekey"),
                        row.GetAttributeValue<OptionSetValue>("new_source")?.Value,
                        row.GetAttributeValue<int?>("new_sunday_present_this_week"),
                        row.GetAttributeValue<OptionSetValue>("statecode")?.Value, row.RowVersion!,
                        week is { } validWeek ? WeeklyRowId(new AttendanceScope(Organization, manifest.TenantId),
                            contactId, validWeek) : null, expectedDate);
                }).ToArray();
                return new PriorRunReadback(runTag, contacts.Count, rows.Count, rowDetails);
            }, deadline.Token);
            results.Add(counts);
        }

        string receiptName = "prior-run-reconciliation-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff",
            CultureInfo.InvariantCulture) + ".json";
        string receiptPath = Path.Combine(evidenceRoot, receiptName);
        await WriteJsonAsync(receiptPath, new PriorRunsReceipt(DateTimeOffset.UtcNow, TenantCode, results.ToArray()));
        string receiptHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(receiptPath, deadline.Token)));
        output.WriteLine("M3 prior-run reconciliation receipt path " + receiptPath);
        output.WriteLine("M3 prior-run reconciliation receipt SHA-256 " + receiptHash);
        Assert.All(results, result =>
        {
            Assert.Equal(0, result.ContactsRemaining);
            Assert.Equal(0, result.AttendanceRowsRemaining);
        });
    }

    /// <summary>執行十次合成主日簽到及兩次原事件重送，最後以主鍵與版本精確清理本輪資料。</summary>
    [Fact]
    public async Task LiveGS2_M3_SundayAttendanceWriteReplayReadbackAndExactCleanup()
    {
        string repository = FindRepositoryRoot();
        TenantManifest manifest = ReadTenantManifest(repository);
        string tag = Guid.NewGuid().ToString("N");
        string prefix = "GS2B-M3-" + tag + "-";
        Guid[] contactIds = Enumerable.Range(0, ContactCount).Select(_ => Guid.NewGuid()).ToArray();
        string evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "M3", "attendance-live-" + tag);
        Directory.CreateDirectory(evidenceDirectory);
        string intentPath = Path.Combine(evidenceDirectory, "intent.json");
        await WriteJsonAsync(intentPath, new LiveIntent(DateTimeOffset.UtcNow, TenantCode, tag, prefix, contactIds));

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        await using var liveHost = await M3M4LiveHost.OpenAsync();
        await using var caseScope = liveHost.Services.CreateAsyncScope();
        var services = caseScope.ServiceProvider;
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var writer = services.GetRequiredService<IAttendanceWriter>();
        var query = services.GetRequiredService<IAttendanceQuery>();
        var clock = services.GetRequiredService<IChurchClock>();
        var metricsBefore = liveHost.Meters.GetSnapshot();
        var churchDate = clock.ToChurchTime(clock.UtcNow.UtcDateTime, "Asia/Taipei").Date;
        var localSunday = ToSunday(churchDate);
        var scope = new AttendanceScope(Organization, manifest.TenantId);
        var pendingCleanup = await ReconcilePendingM3RunAsync(manager, clock, manifest, deadline.Token);
        output.WriteLine("M3 pending-run cleanup receipt path " + pendingCleanup.ReceiptPath);
        output.WriteLine("M3 pending-run cleanup receipt SHA-256 " + pendingCleanup.ReceiptSha256);
        var replies = new SyntheticReplyRecorder();
        var recorded = new RecordingAttendanceWriter(writer);
        var syntheticContacts = contactIds.ToDictionary(id => "U" + id.ToString("N"), id => id, StringComparer.Ordinal);
        var handler = new CheckInHandler(new SyntheticAttendanceAuthority(scope, SyntheticChannel, syntheticContacts),
            new CheckInService(clock, recorded), replies);
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        string? operationDiagnostic = null;
        string stage = "tenant-and-schema-preflight";
        int contactsCreated = 0;
        int eventDeliveries = 0;
        int rowsReadBack = 0;
        int formalQueryRows = -1;
        int formalOwnedRows = -1;
        int contactKeyRows = -1;
        int deterministicRowsBeforeCleanup = -1;
        int rowsDeleted = 0;
        int contactsDeleted = 0;
        var handlerMilliseconds = new List<double>(ContactCount + ReplayCount);

        try
        {
            VerifyPublishedSnapshot(repository);
            var existing = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                VerifyTestChurch(service, manifest.TenantId);
                if (FindContactsByPrefix(service, manifest.TenantId, prefix, deadline.Token).Count != 0)
                    throw new InvalidOperationException("M3 preflight found this run's Contact prefix before creation.");
                if (ReadRowsByContactIds(service, contactIds, deadline.Token).Count != 0)
                    throw new InvalidOperationException("M3 preflight found attendance rows linked to a new Contact identity.");
                return ReadOwnedRows(service, contactIds, scope, localSunday, deadline.Token).Count;
            }, deadline.Token);
            if (existing != 0)
                throw new InvalidOperationException("M3 preflight found attendance rows for this run's fixed Contact IDs.");

            stage = "contact-create-and-readback";
            contactsCreated = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
                CreateSyntheticContacts(service, manifest.TenantId, prefix, contactIds, deadline.Token), deadline.Token);

            stage = "ten-synthetic-checkins-and-two-replays";
            var envelopes = new WebhookEnvelope[ContactCount];
            for (int index = 0; index < ContactCount; index++)
            {
                envelopes[index] = CreateEnvelope(tag, index, contactIds[index]);
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                await handler.HandleAsync(envelopes[index], deadline.Token);
                RecordDeliveryDuration(stopwatch, handlerMilliseconds, ref eventDeliveries);
            }
            var firstReplay = System.Diagnostics.Stopwatch.StartNew();
            await handler.HandleAsync(envelopes[0], deadline.Token);
            RecordDeliveryDuration(firstReplay, handlerMilliseconds, ref eventDeliveries);
            var secondReplay = System.Diagnostics.Stopwatch.StartNew();
            await handler.HandleAsync(envelopes[1], deadline.Token);
            RecordDeliveryDuration(secondReplay, handlerMilliseconds, ref eventDeliveries);

            Assert.Equal(ContactCount + ReplayCount, replies.Results.Count);
            Assert.All(replies.Results.Take(ContactCount), reply => Assert.Equal(CheckInReply.Recorded, reply));
            Assert.All(replies.Results.Skip(ContactCount), reply => Assert.Equal(CheckInReply.AlreadyRecorded, reply));
            Assert.Equal(ContactCount, recorded.CreatedResults.Count(value => value));
            Assert.Equal(ReplayCount, recorded.CreatedResults.Count(value => !value));

            stage = "formal-weekly-query-readback";
            var rows = await query.ReadWeekAsync(scope, localSunday, null, null, deadline.Token);
            formalQueryRows = rows.Count;
            var owned = rows.Where(row => contactIds.Contains(row.ContactId)).ToArray();
            formalOwnedRows = owned.Length;
            var contactRows = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => ReadRowsByContactIds(service, contactIds, deadline.Token), deadline.Token);
            contactKeyRows = contactRows.Count;
            deterministicRowsBeforeCleanup = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => ReadOwnedRows(service, contactIds, scope, localSunday, deadline.Token).Count,
                deadline.Token);
            if (owned.Length != ContactCount || owned.Select(row => row.ContactId).Distinct().Count() != ContactCount)
                throw new InvalidOperationException("M3 formal adapter did not read back ten unique owned attendance records; " +
                    $"queryRows={formalQueryRows}, ownedRows={formalOwnedRows}, contactKeyRows={contactKeyRows}, " +
                    $"deterministicKeyRows={deterministicRowsBeforeCleanup}.");
            foreach (var row in owned)
            {
                TimeSpan clockDelta = (clock.UtcNow - row.RecordedAtUtc).Duration();
                bool scopeMatches = row.Scope == scope;
                bool meetingMatches = row.Meeting == AttendanceMeeting.Sunday;
                bool groupIsAbsent = row.GroupId is null;
                bool weekMatches = row.LocalSunday == localSunday;
                bool utcOffsetMatches = row.RecordedAtUtc.Offset == TimeSpan.Zero;
                bool eventIdMatches = row.Id == AttendanceEventId(scope, row.ContactId, localSunday);
                bool timeIsRecent = clockDelta <= TimeSpan.FromMinutes(2);
                if (!scopeMatches || !meetingMatches || !groupIsAbsent || !weekMatches || !utcOffsetMatches ||
                    !eventIdMatches || !timeIsRecent)
                {
                    operationDiagnostic = string.Format(CultureInfo.InvariantCulture,
                        "scope={0};meeting={1};groupAbsent={2};week={3};utcOffsetMinutes={4};eventId={5};clockDeltaMilliseconds={6}",
                        scopeMatches, meetingMatches, groupIsAbsent, weekMatches, row.RecordedAtUtc.Offset.TotalMinutes,
                        eventIdMatches, Math.Round(clockDelta.TotalMilliseconds, 3));
                    throw new InvalidOperationException("M3 formal adapter readback escaped the exact test scope.");
                }
                rowsReadBack++;
            }
        }
        catch (Exception error)
        {
            operationFailure = error;
        }

        string operationStage = stage;
        using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            stage = "exact-row-and-contact-cleanup";
            var cleanup = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
                CleanupOwnedData(service, manifest.TenantId, prefix, contactIds, scope, localSunday,
                    cleanupDeadline.Token), cleanupDeadline.Token);
            rowsDeleted = cleanup.RowsDeleted;
            contactsDeleted = cleanup.ContactsDeleted;
            stage = "cleanup-readback-complete";
        }
        catch (Exception error)
        {
            cleanupFailure = error;
        }

        var metricsAfter = liveHost.Meters.GetSnapshot();
        var receipt = new LiveReceipt(DateTimeOffset.UtcNow, TenantCode, Organization, "M3",
            contactsCreated, eventDeliveries, ReplayCount, recorded.CreatedResults.ToArray(), replies.Results.ToArray(),
            rowsReadBack, formalQueryRows, formalOwnedRows, contactKeyRows, deterministicRowsBeforeCleanup,
            rowsDeleted, contactsDeleted, handlerMilliseconds.ToArray(),
            operationFailure is null, cleanupFailure is null, operationFailure?.GetType().Name,
            cleanupFailure?.GetType().Name, operationDiagnostic, operationStage, stage, metricsBefore, metricsAfter);
        string receiptPath = Path.Combine(evidenceDirectory, "readback.json");
        await WriteJsonAsync(receiptPath, receipt);
        string receiptHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(receiptPath, deadline.Token)));
        output.WriteLine("M3 LiveGS2 receipt path " + receiptPath);
        output.WriteLine("M3 LiveGS2 receipt SHA-256 " + receiptHash);

        if (cleanupFailure is not null)
            throw new InvalidOperationException("M3 LiveGS2 exact cleanup did not complete; preserve the run evidence for reconciliation.", cleanupFailure);
        if (operationFailure is not null)
            throw new InvalidOperationException("M3 LiveGS2 failed during " + operationStage + ".", operationFailure);
        Assert.Equal(ContactCount, contactsCreated);
        Assert.Equal(ContactCount + ReplayCount, eventDeliveries);
        Assert.Equal(ContactCount + ReplayCount, handlerMilliseconds.Count);
        Assert.All(handlerMilliseconds, elapsed => Assert.InRange(elapsed, 0, 2000));
        Assert.Equal(ContactCount, rowsReadBack);
        Assert.Equal(ContactCount, rowsDeleted);
        Assert.Equal(ContactCount, contactsDeleted);
        Assert.Equal(0, liveHost.Meters.GetSnapshot().DataverseLeasesActive);
        Assert.Equal(0, liveHost.Meters.GetSnapshot().WebhookQueueDepth);
        Assert.Equal(0, liveHost.Meters.GetSnapshot().SchedulerJobsRunning);
        Assert.Equal(0, liveHost.Meters.GetSnapshot().PushBatchesInflight);
    }

    /// <summary>在固定 repository 與 test-tenant manifest 中核對產品、組織、代碼及唯一 Account 主鍵。</summary>
    private static TenantManifest ReadTenantManifest(string repository)
    {
        string path = Path.Combine(repository, "artifacts", "test-tenants", TenantCode + ".json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 8
        });
        var root = document.RootElement;
        if (root.GetProperty("organization").GetString() != "goodshepherd20" ||
            root.GetProperty("product").GetString() != Product || root.GetProperty("code").GetString() != TenantCode ||
            root.GetProperty("creationOutcome").GetString() != "confirmed")
            throw new InvalidDataException("M3 test-tenant manifest scope is not confirmed g280.");
        var accounts = root.GetProperty("records").EnumerateArray()
            .Where(item => item.GetProperty("entity").GetString() == "account")
            .Select(item => Guid.Parse(item.GetProperty("id").GetString()!)).ToArray();
        return new TenantManifest(Assert.Single(accounts));
    }

    /// <summary>要求目前線 C Published 匯出中的正式表與步驟所用欄位形狀和 adapter 假設一致。</summary>
    private static void VerifyPublishedSnapshot(string repository)
    {
        string snapshotPath = Path.Combine(Path.GetPathRoot(repository)!, "音訊科技產品", "系統平台",
            "SpeechMessageProducts", ".worktrees", "gs2-lane-c", "d365", "snapshots", "goodshepherd20",
            "20261215-234840-3094573-bd9aa1a65c15426f85e53d834913ddc7", "metadata.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(snapshotPath));
        var entities = document.RootElement.GetProperty("entities").EnumerateArray();
        JsonElement table = entities.Single(item => item.GetProperty("logicalName").GetString() == "new_present_record");
        if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(snapshotPath))) !=
                "0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705" ||
            table.GetProperty("primaryId").GetString() != "new_present_recordid" ||
            table.GetProperty("primaryName").GetString() != "new_name" ||
            table.GetProperty("ownership").GetString() != "UserOwned" || table.GetProperty("audit").GetBoolean() ||
            !table.GetProperty("optimisticConcurrency").GetBoolean())
            throw new InvalidDataException("M3 Published attendance entity ownership or concurrency differs from the adapter contract.");
        var fields = table.GetProperty("fields").EnumerateArray().ToDictionary(
            item => item.GetProperty("logicalName").GetString()!, item => item, StringComparer.Ordinal);
        RequireField(fields, "new_contact_new_present_record", "lookup", "contact", null,
            required: "ApplicationRequired");
        RequireField(fields, "new_list_new_present_record", "lookup", "list", null, required: "None");
        RequireField(fields, "new_sunday_date", "datetime", null, "UserLocal", required: "None", format: "DateOnly");
        RequireField(fields, "new_weekkey", "string", null, null, 8, required: "None");
        RequireField(fields, "new_dedupekey", "string", null, null, 150, required: "None");
        RequireField(fields, "new_source", "choice", null, null, required: "None");
        RequireField(fields, "new_sunday_present_this_week", "integer", null, null, required: "None");
        RequireField(fields, "new_sunday_signing_time", "datetime", null, "UserLocal", required: "None", format: "DateAndTime");
        if (fields["new_contact_new_present_record"].GetProperty("required").GetString() != "ApplicationRequired")
            throw new InvalidDataException("M3 Published attendance Contact lookup is no longer required.");
        var dedupeKey = table.GetProperty("keys").EnumerateArray().SingleOrDefault(key =>
            key.GetProperty("logicalName").GetString() == "new_ak_presentrecord_dedupe");
        if (dedupeKey.ValueKind != JsonValueKind.Object || dedupeKey.GetProperty("status").GetString() != "Active" ||
            dedupeKey.GetProperty("attributes").GetArrayLength() != 1 ||
            dedupeKey.GetProperty("attributes")[0].GetString() != "new_dedupekey")
            throw new InvalidDataException("M3 Published attendance dedupe key is missing or not Active.");
        var source = fields["new_source"].GetProperty("options").EnumerateArray()
            .Select(option => option.GetInt32()).ToHashSet();
        if (!ExpectedSourceChoices.All(source.Contains))
            throw new InvalidDataException("M3 Published attendance source choices differ from the adapter contract.");
    }

    /// <summary>逐欄核對已發布欄型、長度與 Lookup 目標，任何漂移在建立 Contact 前拒絕。</summary>
    private static void RequireField(Dictionary<string, JsonElement> fields, string name, string type,
        string? target, string? behavior, int? maxLength = null, string? required = null, string? format = null)
    {
        if (!fields.TryGetValue(name, out var field) || field.GetProperty("type").GetString() != type ||
            field.GetProperty("behavior").GetString() != (behavior ?? string.Empty) ||
            field.GetProperty("maxLength").ValueKind != (maxLength.HasValue ? JsonValueKind.Number : JsonValueKind.Null) ||
            maxLength.HasValue && field.GetProperty("maxLength").GetInt32() != maxLength.Value ||
            field.GetProperty("required").GetString() != (required ?? "None") ||
            field.GetProperty("format").GetString() != (format ?? string.Empty) ||
            target is not null && (field.GetProperty("targets").GetArrayLength() != 1 ||
                field.GetProperty("targets")[0].GetString() != target))
            throw new InvalidDataException("M3 Published attendance field differs from the local adapter gate: " + name);
    }

    /// <summary>記錄每次已等待完成的處理耗時，保護彩排要求的兩秒 Reply 上限。</summary>
    private static void RecordDeliveryDuration(System.Diagnostics.Stopwatch stopwatch, List<double> durations,
        ref int eventDeliveries)
    {
        stopwatch.Stop();
        double elapsed = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 3);
        durations.Add(elapsed);
        eventDeliveries++;
        if (elapsed > 2000)
            throw new TimeoutException("M3 synthetic Reply exceeded the two-second rehearsal bound.");
    }

    /// <summary>確認 g280 是本產品啟用的測試租戶，並且本輪 Contact 前綴只在該 Account 查詢。</summary>
    private static void VerifyTestChurch(IOrganizationService service, Guid tenantId)
    {
        var account = service.Retrieve("account", tenantId,
            new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
        if (account is not { LogicalName: "account" } || account.Id != tenantId ||
            account.GetAttributeValue<string>("new_tenantcode") != TenantCode ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes })
            throw new InvalidOperationException("M3 target is not the active goodshepherd20 g280 test tenant.");
    }

    /// <summary>以固定主鍵建立 Contact；提交回覆不明時，後續只依本輪 ID 與 firstname 前綴對帳。</summary>
    private static int CreateSyntheticContacts(IOrganizationService service, Guid tenantId, string prefix,
        Guid[] contactIds, CancellationToken ct)
    {
        VerifyTestChurch(service, tenantId);
        if (FindContactsByPrefix(service, tenantId, prefix, ct).Count != 0 ||
            FindContactsByIds(service, contactIds, ct).Count != 0)
            throw new InvalidOperationException("M3 Contact preflight found a conflicting owned identity.");
        var requests = new OrganizationRequestCollection();
        for (int index = 0; index < contactIds.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            requests.Add(new CreateRequest
            {
                Target = new Entity("contact", contactIds[index])
                {
                    ["firstname"] = prefix + index.ToString("D2", CultureInfo.InvariantCulture),
                    ["lastname"] = "合成簽到驗收",
                    ["parentcustomerid"] = new EntityReference("account", tenantId)
                }
            });
        }
        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = true })
            is not ExecuteTransactionResponse)
            throw new InvalidOperationException("M3 Contact transaction response was not confirmed.");
        var created = FindContactsByPrefix(service, tenantId, prefix, ct);
        if (created.Count != ContactCount || created.Select(item => item.Id).Distinct().Count() != ContactCount ||
            created.Any(item => !contactIds.Contains(item.Id)))
            throw new InvalidOperationException("M3 Contact creation did not read back the exact expected set.");
        return created.Count;
    }

    /// <summary>只回傳本次唯一名字前綴且仍屬 g280 的有效 Contact，重複或超量結果拒絕發布。</summary>
    private static List<Entity> FindContactsByPrefix(IOrganizationService service, Guid tenantId, string prefix,
        CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("firstname", "lastname", "parentcustomerid", "statecode", "versionnumber"),
            TopCount = ContactCount + 1
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("firstname", ConditionOperator.BeginsWith, prefix);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > ContactCount ||
            result.Entities.Any(item => item.LogicalName != "contact" || item.Id == Guid.Empty ||
                item.GetAttributeValue<string>("firstname") is not { } first || !first.StartsWith(prefix, StringComparison.Ordinal) ||
                item.GetAttributeValue<string>("lastname") != "合成簽到驗收" ||
                item.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var owner } || owner != tenantId ||
                item.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } || string.IsNullOrWhiteSpace(item.RowVersion)))
            throw new InvalidOperationException("M3 Contact prefix readback is incomplete or outside the owned scope.");
        return result.Entities.ToList();
    }

    /// <summary>按預先保存的正式 Contact ID 讀取本輪候選，不依姓名或排序建立身份對照。</summary>
    private static List<Entity> FindContactsByIds(IOrganizationService service, Guid[] ids, CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("firstname", "lastname", "parentcustomerid", "statecode", "versionnumber"),
            TopCount = ids.Length + 1
        };
        query.Criteria.AddCondition("contactid", ConditionOperator.In, ids.Cast<object>().ToArray());
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > ids.Length ||
            result.Entities.Select(item => item.Id).Distinct().Count() != result.Entities.Count ||
            result.Entities.Any(item => !ids.Contains(item.Id)))
            throw new InvalidOperationException("M3 fixed Contact IDs returned an ambiguous result.");
        return result.Entities.ToList();
    }

    /// <summary>只讀本輪 deterministic 週列，核對正式 Contact、週鍵與 RowVersion 後交回暫存 SDK row。</summary>
    private static List<Entity> ReadOwnedRows(IOrganizationService service, Guid[] contactIds, AttendanceScope scope,
        DateTime week, CancellationToken ct)
    {
        var rows = new List<Entity>(contactIds.Length);
        foreach (Guid contactId in contactIds)
        {
            ct.ThrowIfCancellationRequested();
            Guid rowId = WeeklyRowId(scope, contactId, week);
            var found = FindWeeklyRow(service, rowId, ct);
            if (found is { } row)
            {
                if (row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is not
                        { LogicalName: "contact", Id: var owner } || owner != contactId ||
                    row.GetAttributeValue<string>("new_weekkey") != WeekKey(week) || string.IsNullOrWhiteSpace(row.RowVersion))
                    throw new InvalidOperationException("M3 attendance row does not match its owned contact and week.");
                rows.Add(row);
            }
        }
        return rows;
    }

    /// <summary>只查詢固定 Contact 主鍵所關聯的有限出席列，用於核對失敗場次有無留下孤兒資料。</summary>
    private static List<Entity> ReadRowsByContactIds(IOrganizationService service, Guid[] contactIds, CancellationToken ct)
    {
        if (contactIds.Length != ContactCount || contactIds.Any(id => id == Guid.Empty) ||
            contactIds.Distinct().Count() != ContactCount)
            throw new InvalidDataException("M3 owned Contact identity set was invalid.");
        var query = new QueryExpression("new_present_record")
        {
            ColumnSet = new ColumnSet("new_present_recordid", "new_contact_new_present_record", "new_weekkey",
                "new_dedupekey", "new_source", "new_sunday_date", "new_sunday_present_this_week",
                "statecode", "versionnumber"),
            TopCount = ContactCount + 1
        };
        query.Criteria.AddCondition("new_contact_new_present_record", ConditionOperator.In,
            contactIds.Cast<object>().ToArray());
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > ContactCount ||
            result.Entities.Any(row => row is not { LogicalName: "new_present_record" } || row.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(row.RowVersion) ||
                row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is not
                    { LogicalName: "contact", Id: var owner } || !contactIds.Contains(owner)))
            throw new InvalidOperationException("M3 Contact-key attendance reconciliation was incomplete or ambiguous.");
        return result.Entities.ToList();
    }

    /// <summary>依唯一待對帳 intent 驗證上次失敗場次，再以原列 ID 與 RowVersion 清理其自有資料。</summary>
    private static async Task<PendingRunCleanupResult> ReconcilePendingM3RunAsync(
        IDataverseConnectionManager manager, IChurchClock clock, TenantManifest manifest, CancellationToken ct)
    {
        const string runTag = "72cf36a94aaa4eacaff71552c2c8bf6b";
        var state = new PendingRunCleanupState();
        var operationScope = new AttendanceScope(Organization, manifest.TenantId);
        string evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "M3", "attendance-live-" + runTag);
        string intentPath = Path.Combine(evidenceDirectory, "intent.json");
        var intent = JsonSerializer.Deserialize<LiveIntent>(await File.ReadAllBytesAsync(intentPath, ct))
            ?? throw new InvalidDataException("M3 pending-run intent was empty.");
        if (intent.TenantCode != TenantCode || intent.RunTag != runTag ||
            intent.Prefix != "GS2B-M3-" + runTag + "-" || intent.ContactIds.Length != ContactCount ||
            intent.ContactIds.Distinct().Count() != ContactCount)
            throw new InvalidDataException("M3 pending-run intent is outside this lane's exact test scope.");

        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                state.Stage = "tenant-and-owned-contact-readback";
                VerifyTestChurch(service, manifest.TenantId);
                var contacts = FindContactsByIds(service, intent.ContactIds, ct);
                state.ContactsRead = contacts.Count;
                state.Stage = "owned-attendance-row-readback";
                var rows = ReadRowsByContactIds(service, intent.ContactIds, ct);
                state.RowsRead = rows.Count;
                if (contacts.Count == 0 && rows.Count == 0)
                {
                    if (FindContactsByPrefix(service, manifest.TenantId, intent.Prefix, ct).Count != 0)
                        throw new InvalidOperationException("M3 pending-run saved Contact prefix was not empty.");
                    state.Stage = "already-clean-readback-complete";
                    state.CleanupPassed = true;
                    return true;
                }
                if (contacts.Count != ContactCount || contacts.Any(contact =>
                    contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                        { LogicalName: "account", Id: var owner } || owner != manifest.TenantId ||
                    contact.GetAttributeValue<string>("firstname") is not { } first ||
                    !first.StartsWith(intent.Prefix, StringComparison.Ordinal) ||
                    contact.GetAttributeValue<string>("lastname") != "合成簽到驗收" ||
                    contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
                    string.IsNullOrWhiteSpace(contact.RowVersion)))
                    throw new InvalidOperationException("M3 pending-run Contact ownership did not match the saved intent.");

                var contactsById = contacts.ToDictionary(contact => contact.Id);
                if (rows.Count is not (0 or ContactCount) || rows.Select(row =>
                    row.GetAttributeValue<EntityReference>("new_contact_new_present_record")!.Id).Distinct().Count() != rows.Count)
                    throw new InvalidOperationException("M3 pending-run did not contain an exact owned attendance set.");

                DateTime? parsedSunday = null;
                if (rows.Count > 0)
                {
                    var weekKeys = rows.Select(row => row.GetAttributeValue<string>("new_weekkey")).Distinct().ToArray();
                    if (weekKeys.Length != 1 || weekKeys[0] is not { Length: 8 } weekKey ||
                        !DateTime.TryParseExact(weekKey, "yyyyMMdd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var parsedWeek) || parsedWeek.DayOfWeek != DayOfWeek.Sunday)
                        throw new InvalidOperationException("M3 pending-run weekly key did not identify one Sunday.");
                    parsedSunday = DateTime.SpecifyKind(parsedWeek.Date, DateTimeKind.Unspecified);
                    var expectedDate = clock.ToUtc(new LocalDateTimeOfChurch(parsedSunday.Value, "Asia/Taipei"));

                    foreach (var row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        var contact = row.GetAttributeValue<EntityReference>("new_contact_new_present_record")!;
                        if (!contactsById.TryGetValue(contact.Id, out var ownerContact) ||
                            row.Id != WeeklyRowId(operationScope, contact.Id, parsedSunday.Value) ||
                            row.GetAttributeValue<DateTime?>("new_sunday_date") != expectedDate ||
                            row.GetAttributeValue<string>("new_dedupekey") != "gs2wk1-" + row.Id.ToString("N") ||
                            row.GetAttributeValue<OptionSetValue>("new_source") is not { Value: SundaySource } ||
                            row.GetAttributeValue<int?>("new_sunday_present_this_week") != 1 ||
                            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
                            row.RowVersion is not { Length: > 0 and <= 19 } version ||
                            !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedVersion) || parsedVersion <= 0 ||
                            ownerContact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                                { LogicalName: "account", Id: var tenant } || tenant != manifest.TenantId)
                            throw new InvalidOperationException("M3 pending-run attendance row failed exact ownership or version checks.");
                    }

                    state.Stage = "delete-owned-attendance-rows-and-readback";
                    foreach (var row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        service.Execute(new DeleteRequest
                        {
                            Target = new EntityReference("new_present_record", row.Id) { RowVersion = row.RowVersion },
                            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                        });
                        if (FindWeeklyRow(service, row.Id, ct) is not null)
                            throw new InvalidOperationException("M3 pending-run attendance row remained after exact deletion.");
                        state.RowsDeleted++;
                    }
                }
                if (ReadRowsByContactIds(service, intent.ContactIds, ct).Count != 0)
                    throw new InvalidOperationException("M3 pending-run Contact IDs still had attendance rows after deletion.");

                state.Stage = "delete-owned-contacts-and-readback";
                foreach (var contact in contacts)
                {
                    ct.ThrowIfCancellationRequested();
                    if (parsedSunday is { } week &&
                        FindWeeklyRow(service, WeeklyRowId(operationScope, contact.Id, week), ct) is not null)
                        throw new InvalidOperationException("M3 pending-run Contact still had its exact attendance key.");
                    service.Execute(new DeleteRequest
                    {
                        Target = new EntityReference("contact", contact.Id) { RowVersion = contact.RowVersion },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                    if (ReadContactById(service, contact.Id, ct) is not null)
                        throw new InvalidOperationException("M3 pending-run Contact remained after exact deletion.");
                    state.ContactsDeleted++;
                }
                if (FindContactsByPrefix(service, manifest.TenantId, intent.Prefix, ct).Count != 0 ||
                    ReadRowsByContactIds(service, intent.ContactIds, ct).Count != 0)
                    throw new InvalidOperationException("M3 pending-run prefix retained Contact or attendance data.");
                state.CleanupPassed = true;
                return true;
            }, ct);
        }
        catch (Exception error)
        {
            state.FailureType = error.GetType().Name;
        }

        string receiptName = "reconciliation-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff",
            CultureInfo.InvariantCulture) + ".json";
        string receiptPath = Path.Combine(evidenceDirectory, receiptName);
        await WriteJsonAsync(receiptPath, new PendingRunCleanupReceipt(DateTimeOffset.UtcNow, TenantCode, runTag,
            state.Stage, state.ContactsRead, state.RowsRead, state.RowsDeleted, state.ContactsDeleted,
            state.CleanupPassed, state.FailureType));
        string receiptHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(receiptPath, ct)));
        if (!state.CleanupPassed)
            throw new InvalidOperationException("M3 pending-run exact reconciliation did not complete; preserve the intent and receipt.");
        return new PendingRunCleanupResult(receiptPath, receiptHash);
    }

    /// <summary>刪除前核對每列的本輪 Contact、教會、週鍵、來源與唯一鍵，並依原 RowVersion 刪除。</summary>
    private static CleanupCounts CleanupOwnedData(IOrganizationService service, Guid tenantId, string prefix,
        Guid[] contactIds, AttendanceScope scope, DateTime week, CancellationToken ct)
    {
        VerifyTestChurch(service, tenantId);
        var contacts = FindContactsByIds(service, contactIds, ct);
        if (contacts.Any(contact => contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: "account", Id: var owner } || owner != tenantId ||
            contact.GetAttributeValue<string>("firstname") is not { } first || !first.StartsWith(prefix, StringComparison.Ordinal) ||
            contact.GetAttributeValue<string>("lastname") != "合成簽到驗收" || string.IsNullOrWhiteSpace(contact.RowVersion)))
            throw new InvalidOperationException("M3 cleanup Contact identities are not owned by this run.");

        var associatedRows = ReadRowsByContactIds(service, contactIds, ct);
        if (associatedRows.Any(row => row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is not
                { LogicalName: "contact", Id: var contactId } ||
            row.Id != WeeklyRowId(scope, contactId, week)))
            throw new InvalidOperationException("M3 cleanup refused an unexpected attendance row linked to this run's Contact IDs.");

        int deletedRows = 0;
        foreach (var contact in contacts)
        {
            ct.ThrowIfCancellationRequested();
            Guid rowId = WeeklyRowId(scope, contact.Id, week);
            var row = FindWeeklyRow(service, rowId, ct);
            if (row is null) continue;
            if (row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is not
                    { LogicalName: "contact", Id: var rowContact } || rowContact != contact.Id ||
                row.GetAttributeValue<string>("new_weekkey") != WeekKey(week) ||
                row.GetAttributeValue<string>("new_dedupekey") != "gs2wk1-" + rowId.ToString("N") ||
                row.GetAttributeValue<OptionSetValue>("new_source") is not { Value: SundaySource } ||
                row.GetAttributeValue<int?>("new_sunday_present_this_week") != 1 ||
                string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidOperationException("M3 cleanup refused a row that does not match the complete owned identity.");
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference("new_present_record", rowId) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            if (FindWeeklyRow(service, rowId, ct) is not null)
                throw new InvalidOperationException("M3 attendance row remained after exact cleanup.");
            deletedRows++;
        }

        foreach (var contact in contacts)
        {
            ct.ThrowIfCancellationRequested();
            if (FindWeeklyRow(service, WeeklyRowId(scope, contact.Id, week), ct) is not null)
                throw new InvalidOperationException("M3 Contact still has a weekly attendance row.");
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference("contact", contact.Id) { RowVersion = contact.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            if (ReadContactById(service, contact.Id, ct) is not null)
                throw new InvalidOperationException("M3 synthetic Contact remained after exact cleanup.");
        }
        if (FindContactsByPrefix(service, tenantId, prefix, ct).Count != 0)
            throw new InvalidOperationException("M3 synthetic Contact prefix remained after cleanup.");
        if (ReadRowsByContactIds(service, contactIds, ct).Count != 0)
            throw new InvalidOperationException("M3 attendance rows linked to the owned Contact IDs remained after cleanup.");
        if (ReadOwnedRows(service, contactIds, scope, week, ct).Count != 0)
            throw new InvalidOperationException("M3 deterministic attendance rows remained after cleanup.");
        return new CleanupCounts(deletedRows, contacts.Count);
    }

    /// <summary>以正式主鍵讀取最多一筆週列；重複、錯表、錯主鍵或缺版次均拒絕清理。</summary>
    private static Entity? FindWeeklyRow(IOrganizationService service, Guid rowId, CancellationToken ct)
    {
        var query = new QueryExpression("new_present_record")
        {
            ColumnSet = new ColumnSet("new_contact_new_present_record", "new_weekkey", "new_dedupekey",
                "new_source", "new_sunday_present_this_week", "new_sunday_signing_time", "statecode", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_present_recordid", ConditionOperator.Equal, rowId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1 ||
            rows.Entities.Any(item => item.LogicalName != "new_present_record" || item.Id != rowId || string.IsNullOrWhiteSpace(item.RowVersion)))
            throw new InvalidOperationException("M3 deterministic attendance key returned an ambiguous row.");
        return rows.Entities.SingleOrDefault();
    }

    /// <summary>以 Contact 正式主鍵檢查精確刪除後的零列。</summary>
    private static Entity? ReadContactById(IOrganizationService service, Guid contactId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("contactid"),
            TopCount = 1,
            Criteria = { Conditions = { new ConditionExpression("contactid", ConditionOperator.Equal, contactId) } }
        });
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("M3 Contact primary-key readback is incomplete.");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>以既有正式 deterministic key algorithm 計算本教會、會友及台北週日唯一出席列。</summary>
    private static Guid WeeklyRowId(AttendanceScope scope, Guid contactId, DateTime week) =>
        DeterministicGuid.Create("Gs2.CheckIn.WeeklyAttendance.v1", scope.OrganizationId, scope.ChurchId,
            contactId, WeekKey(week));

    /// <summary>重建讀側公開的主日聚會事件 ID；它與底層共用週列主鍵分屬不同身份。</summary>
    private static Guid AttendanceEventId(AttendanceScope scope, Guid contactId, DateTime localSunday) =>
        DeterministicGuid.Create("Gs2.CheckIn.Record.v1", scope.OrganizationId, scope.ChurchId,
            contactId, (int)AttendanceMeeting.Sunday, localSunday);

    /// <summary>將週日固定格式化為 D365 實體上的八碼台北週鍵。</summary>
    private static string WeekKey(DateTime week) => week.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>按台北星期日界線計算週鍵，不使用工作站 local 時區。</summary>
    private static DateTime ToSunday(DateTime taipeiDate) =>
        taipeiDate.Date.AddDays(1 - ((int)taipeiDate.DayOfWeek + 1) % 7);

    /// <summary>建立只含合成事件鍵及 userId 的已驗 webhook envelope，不呼叫 LINE。</summary>
    private static WebhookEnvelope CreateEnvelope(string tag, int index, Guid contactId)
    {
        string eventSuffix = index.ToString("D2", CultureInfo.InvariantCulture);
        var value = new
        {
            type = "message",
            webhookEventId = "m3-" + tag + "-" + eventSuffix,
            replyToken = "m3-synthetic-reply-" + tag + "-" + eventSuffix,
            source = new { type = "user", userId = "U" + contactId.ToString("N") },
            message = new { type = "text", text = "主日出席" }
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return new WebhookEnvelope(SyntheticChannel, document.RootElement.Clone());
    }

    /// <summary>由固定 marker 尋找目前 repository；不讀 parent worktree 或任意 caller 路徑。</summary>
    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("M3 test repository marker was not found.");
    }

    /// <summary>以 CreateNew 寫入有界純值 JSON 證據，不覆寫同一輪既存原件。</summary>
    private static async Task WriteJsonAsync<T>(string path, T value)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(stream, value, cancellationToken: CancellationToken.None).ConfigureAwait(false);
        await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>保留本輪唯一測試 Account 主鍵，輸出回執時不回顯 Contact 或租戶識別。</summary>
    private sealed record TenantManifest(Guid TenantId);

    /// <summary>執行前保存的精確 Contact 主鍵及標記，供結果未知後沿原意圖續查。</summary>
    private sealed record LiveIntent(DateTimeOffset StartedAtUtc, string TenantCode, string RunTag, string Prefix,
        Guid[] ContactIds);

    /// <summary>一個歷史場次的唯讀剩餘數量，不保存個人資料或 D365 欄位內容。</summary>
    private sealed record PriorRunReadback(string RunTag, int ContactsRemaining, int AttendanceRowsRemaining,
        PriorAttendanceRow[] Rows);

    /// <summary>唯讀保存已核實屬於本輪 Contact 的出席列識別與清理所需版次，不含顯示個資。</summary>
    private sealed record PriorAttendanceRow(Guid RowId, Guid ContactId, DateTime? SundayDate, string? WeekKey,
        string? DedupeKey, int? Source, int? SundayPresent, int? StateCode, string RowVersion,
        Guid? ExpectedRowId, DateTime? ExpectedSundayDate);

    /// <summary>最近已知失敗場次依預存 intent 固定主鍵取得的唯讀資源對帳。</summary>
    private sealed record PriorRunsReceipt(DateTimeOffset CompletedAtUtc, string TenantCode,
        PriorRunReadback[] Runs);

    /// <summary>僅在本次 M3 對帳呼叫期間持有的精確清理進度，不跨 scope 或 Host 存活。</summary>
    private sealed class PendingRunCleanupState
    {
        internal string Stage { get; set; } = "intent-read";
        internal int ContactsRead { get; set; }
        internal int RowsRead { get; set; }
        internal int RowsDeleted { get; set; }
        internal int ContactsDeleted { get; set; }
        internal bool CleanupPassed { get; set; }
        internal string? FailureType { get; set; }
    }

    /// <summary>歷史失敗場次依原 intent 的精確 ID、RowVersion 與前綴完成回收後的數量回執。</summary>
    private sealed record PendingRunCleanupReceipt(DateTimeOffset CompletedAtUtc, string TenantCode, string RunTag,
        string LastStage, int ContactsRead, int RowsRead, int RowsDeleted, int ContactsDeleted,
        bool CleanupPassed, string? FailureType);

    /// <summary>一次歷史場次精確清理回執的位置與摘要雜湊。</summary>
    private sealed record PendingRunCleanupResult(string ReceiptPath, string ReceiptSha256);

    /// <summary>清理完成與讀側診斷的唯讀數量回執，不含姓名、Contact 主鍵、使用者輸入或連線狀態。</summary>
    private sealed record LiveReceipt(DateTimeOffset CompletedAtUtc, string TenantCode, Guid OrganizationId,
        string WorkPackage, int ContactsCreated, int EventDeliveries, int ReplayCount, bool[] WriteResults,
        CheckInReply[] ReplyResults, int RowsReadBack, int FormalQueryRows, int FormalOwnedRows,
        int ContactKeyRows, int DeterministicRowsBeforeCleanup, int RowsDeleted, int ContactsDeleted,
        double[] HandlerMilliseconds, bool OperationPassed, bool CleanupPassed, string? OperationFailureType,
        string? CleanupFailureType, string? OperationDiagnostic, string? OperationStage, string LastStage,
        SpeechMessage.Hosting.Observability.HostingMeterSnapshot MetricsBefore,
        SpeechMessage.Hosting.Observability.HostingMeterSnapshot MetricsAfter);

    /// <summary>只輸出此次正式 adapter 是否建立原週列，不保存 SDK row 或跨請求狀態。</summary>
    private sealed class RecordingAttendanceWriter(IAttendanceWriter inner) : IAttendanceWriter
    {
        internal List<bool> CreatedResults { get; } = [];
        /// <summary>委派給產品 D365 adapter 並只記錄首次建立或原意圖重播的結果分類。</summary>
        public async Task<bool> TryRecordAsync(AttendanceRecord record, CancellationToken cancellationToken)
        {
            bool created = await inner.TryRecordAsync(record, cancellationToken).ConfigureAwait(false);
            CreatedResults.Add(created);
            return created;
        }
    }

    /// <summary>只將本輪合成 userId 對應到事先建立的 g280 Contact，未通過本地 map 即拒絕。</summary>
    private sealed class SyntheticAttendanceAuthority(AttendanceScope scope, string channelId,
        IReadOnlyDictionary<string, Guid> contacts)
        : ICheckInEventAuthority
    {
        /// <summary>只解析字典中的精確本輪合成主體，拒絕未知 Channel 或其他測試執行的 userId。</summary>
        public ValueTask<CheckInMember?> ResolveAsync(WebhookEnvelope envelope, string subject, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (envelope.ChannelId != channelId || !contacts.TryGetValue(subject, out Guid contactId))
                return ValueTask.FromResult<CheckInMember?>(null);
            return ValueTask.FromResult<CheckInMember?>(new CheckInMember(scope, contactId, null));
        }
    }

    /// <summary>不保留原 envelope 或 reply token 的合成 Reply sink，記錄有限回覆分類供斷言。</summary>
    private sealed class SyntheticReplyRecorder : ICheckInReplySender
    {
        internal List<CheckInReply> Results { get; } = [];
        /// <summary>記錄有限 Reply 分類，不呼叫網路並且不保存 webhook 本文或回覆 token。</summary>
        public ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply,
            CheckInVerseReply? verse, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (envelope.ReplyToken is null || member.Scope.OrganizationId != Organization || verse is not null)
                throw new InvalidOperationException("M3 synthetic Reply boundary was invalid.");
            Results.Add(reply);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>只回報已完成的精確資料列及 Contact 清理數量。</summary>
    private sealed record CleanupCounts(int RowsDeleted, int ContactsDeleted);
}
