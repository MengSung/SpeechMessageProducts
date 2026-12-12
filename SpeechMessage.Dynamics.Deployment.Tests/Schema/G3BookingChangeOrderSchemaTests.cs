/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 CR-A-011 專用候選的精確結構白名單，並確保版次與原請求 GUID 使用 D365 9.1 可建立的字串欄位。
 * 主要流程：從版控 schema 載入固定候選，檢查三個實體、欄位、型別、Owner／Audit／Concurrency、Choice 和 Active key 欄序；另驗 CR-A-011 只依賴既有 G2 四表，而完整 G3 階段仍要求週快照表。純值變體注入額外實體、欄位、欄型和鍵序漂移。
 * 信任邊界：測試只讀本機 JSON 與建構記憶體中的 schema record，不建立 connector、不連線 D365，也不建立或清理業務資料。
 * 失敗注入與決定性斷言：多一個實體、政策欄、恢復 BigInt／UniqueIdentifier 型別、改變 intent Choice 或替代鍵欄序都必須被 scope gate 拒絕；CR-A-011 合成基線接受四張原 G2 表，同快照不得通過完整 G3 基線；原始候選須能通過完整 SchemaFiles.Validate。
 * 資源擁有權與維護驗證：測試只持有案例範圍的不可變 record，沒有外部資源、共享快取或跨案例可變狀態；正式欄鍵仍依當輪發布 metadata 逐項比對。
 * 驗證方式：這些斷言只證明離線候選邊界；正式 Published metadata、Active 鍵與套用前後指紋須另由 goodshepherd20 讀回證明。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>固定 CR-A-011 schema 欄鍵的拒絕條件，不把離線通過當作組織授權或發布證據。</summary>
public sealed class G3BookingChangeOrderSchemaTests
{
    private static readonly string[] ExpectedEntities = ["new_venue", "new_venuebooking", "new_venueintent"];

    private static SchemaDefinition Load() =>
        SchemaFiles.LoadCrA011VenueBooking(DeploymentCli.FindRepositoryRoot());

    /// <summary>精確三實體候選須保留現況鍵，並與已提交 G3-2 adapter 的意圖欄名一致。</summary>
    [Fact]
    public void LoadCrA011Schema_AcceptsExactAddOnlyScope()
    {
        var definition = Load();

        SchemaFiles.Validate(definition);
        G3VenueBookingChangeOrder.RequireScope(definition);

        Assert.Equal(ExpectedEntities,
            definition.Entities.Select(entity => entity.LogicalName).OrderBy(name => name));
        Assert.Equal("string", Field(definition, "new_venuebooking", "new_originalrequestid").Type);
        Assert.Equal(36, Field(definition, "new_venuebooking", "new_originalrequestid").MaxLength);
        Assert.Equal("string", Field(definition, "new_venuebooking", "new_approvalversion").Type);
        Assert.Equal(19, Field(definition, "new_venuebooking", "new_approvalversion").MaxLength);
        Assert.Equal("string", Field(definition, "new_venueintent", "new_bookingversion").Type);
        Assert.Equal(19, Field(definition, "new_venueintent", "new_bookingversion").MaxLength);
        Assert.Contains(definition.Entities.Single(entity => entity.LogicalName == "new_venueintent").Fields,
            field => field.LogicalName == "new_intentkind");
        Assert.Contains(definition.Entities.Single(entity => entity.LogicalName == "new_venueintent").Fields,
            field => field.LogicalName == "new_bookingversion");
    }

    /// <summary>在既有表新增未列欄位或改變正式鍵欄序時，候選不得取得隱含擴張範圍。</summary>
    [Fact]
    public void RequireScope_RejectsExtraEntityFieldAndKeyDrift()
    {
        var definition = Load();
        var venue = definition.Entities.Single(entity => entity.LogicalName == "new_venue");
        var booking = definition.Entities.Single(entity => entity.LogicalName == "new_venuebooking");
        var intent = definition.Entities.Single(entity => entity.LogicalName == "new_venueintent");

        Assert.Throws<InvalidDataException>(() => G3VenueBookingChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Append(new SchemaEntity { LogicalName = "contact" }).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => G3VenueBookingChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == venue.LogicalName
                ? entity with { Fields = entity.Fields.Append(new SchemaField { LogicalName = "new_unlisted", Type = "string" }).ToArray() }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => G3VenueBookingChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == booking.LogicalName
                ? entity with { Keys = [new SchemaKey { LogicalName = "new_ak_venuebooking", Attributes = ["new_originalrequestid"] }] }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => G3VenueBookingChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == intent.LogicalName
                ? entity with { OwnershipType = "OrganizationOwned" }
                : entity).ToArray()
        }));
    }

    /// <summary>原請求識別值必須以必填 36 字元 GUID 字串保存，版次則使用必填 19 字元 Int64 字串。</summary>
    [Fact]
    public void RequireScope_RejectsUnsupportedRequestIdTypeAndScope()
    {
        var definition = Load();

        Assert.Throws<InvalidDataException>(() => G3VenueBookingChangeOrder.RequireScope(definition with
        {
            PhaseScope = G3ProductPhase.Option
        }));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == "new_venuebooking"
                ? entity with { Fields = entity.Fields.Select(field => field.LogicalName switch
                    {
                        "new_originalrequestid" => field with { Type = "uniqueidentifier", MaxLength = 0 },
                        "new_approvalversion" => field with { Type = "bigint", MaxLength = 0 },
                        _ => field
                    }).ToArray() }
                : entity).ToArray()
        }));
    }

    /// <summary>
    /// CR-A-011 在 G2-2 週快照尚未部署時仍可核對既有 G2 四表；完整 G3 phase 11 仍拒絕同一快照。
    /// 以固定合成 metadata 驗證批次相依範圍，不建立 SDK 連線或 D365 寫入。
    /// </summary>
    [Fact]
    public void CrA011Baseline_DoesNotRequireTheLaterG2WeeklySnapshot()
    {
        var snapshot = BaselineWithoutWeeklySnapshot();

        G3ProductPhase.RequireCrA011Baseline(snapshot);

        Assert.Throws<InvalidDataException>(() => G3ProductPhase.RequireBaseline(snapshot));
    }

    /// <summary>
    /// 重現 goodshepherd20 已先發布 G2-2 週快照後，場地變更單仍須接受四張必要 G2 表的實際基線。
    /// 週快照索引狀態只影響完整 G3 階段，兩種狀態均不構成 CR-A-011 的前置。
    /// </summary>
    [Theory]
    [InlineData("Active")]
    [InlineData("Pending")]
    public void CrA011Baseline_AllowsTheIndependentWeeklySnapshot(string keyStatus)
    {
        var baseline = BaselineWithoutWeeklySnapshot();
        var weeklySnapshot = new SchemaEntityState(Guid.NewGuid(), "new_gs2weeklysnapshot",
            "new_gs2weeklysnapshotid", "new_name", "UserOwned", true, true, false, [],
            [new SchemaKeyState(Guid.NewGuid(), "new_ak_gs2weeklysnapshot_tenant_week",
                ["new_tenantid", "new_weekkey"], keyStatus)]);
        var snapshot = baseline with { Entities = baseline.Entities.Append(weeklySnapshot).ToArray() };

        G3ProductPhase.RequireCrA011Baseline(snapshot);

        if (keyStatus == "Active")
            G3ProductPhase.RequireBaseline(snapshot);
        else
            Assert.Throws<InvalidDataException>(() => G3ProductPhase.RequireBaseline(snapshot));
    }

    /// <summary>建立符合 CR-A-011 已有前置的合成快照，刻意省略 G2-2 新增週快照表。</summary>
    private static SchemaSnapshot BaselineWithoutWeeklySnapshot()
    {
        var publisher = new SchemaPublisherState(Guid.NewGuid(), "SpeechMessagePublisher", "new");
        var entities = new Dictionary<string, SchemaEntityState>(StringComparer.Ordinal);

        SchemaEntityState GetOrCreate(string logicalName)
        {
            if (!entities.TryGetValue(logicalName, out var entity))
            {
                entity = new SchemaEntityState(Guid.NewGuid(), logicalName, logicalName + "id", "new_name",
                    "UserOwned", true, true, false, [], []);
                entities.Add(logicalName, entity);
            }

            return entity;
        }

        void AddField(string entityName, SchemaFieldState field)
        {
            var entity = GetOrCreate(entityName);
            entities[entityName] = entity with { Fields = entity.Fields.Append(field).ToArray() };
        }

        void AddKey(string entityName, string keyName, params string[] attributes)
        {
            var entity = GetOrCreate(entityName);
            entities[entityName] = entity with
            {
                Keys = entity.Keys.Append(new SchemaKeyState(Guid.NewGuid(), keyName, attributes, "Active")).ToArray()
            };
        }

        foreach (var target in new[] { "account", "contact", "list", "new_approval" })
        {
            GetOrCreate(target);
        }

        GetOrCreate("new_carelog");

        foreach (var column in G2KeyColumnPhase.Columns)
        {
            AddField(column.Entity, new SchemaFieldState(Guid.NewGuid(), column.Field, "string", column.MaximumLength,
                "None", false, [], "", "", [], false));
        }

        AddKey("new_caretask", "new_ak_caretask", "new_triggerweek");
        AddKey("new_greetinglog", "new_ak_greetinglog", "new_contactid", "new_eventtype", "new_tenantid", "new_year");
        AddKey("new_verse", "new_ak_verse", "new_code");
        AddKey("new_present_record", "new_ak_presentrecord_dedupe", "new_dedupekey");
        AddKey("new_group_present_weekly_report", "new_ak_groupweekly_dedupe", "new_dedupekey");
        AddKey("new_registration_form", "new_ak_registration_dedupe", "new_dedupekey");
        AddKey("new_fee", "new_ak_fee_orderno", "new_merchantorderno");
        AddKey("new_dedication", "new_ak_dedication_orderno", "new_merchantorderno");
        AddKey("new_dedication_booking", "new_ak_dedicationbooking_orderno", "new_merchantorderno");

        return new SchemaSnapshot
        {
            Organization = "goodshepherd20",
            OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Version = "9.1.49.13",
            LanguageCode = 1028,
            Entities = entities.Values.ToArray(),
            Solutions = [new SchemaSolutionState(Guid.NewGuid(), "SpeechMessageCore", false, publisher.Id)],
            Publishers = [publisher]
        };
    }

    /// <summary>專用 phase 必須只允許 goodshepherd20 並進入既有 connector 邊界，不落入一般 phase 11 拒絕分支。</summary>
    [Theory]
    [InlineData("goodshepherd20", 1, 1)]
    [InlineData("construction", 2, 0)]
    [InlineData("association", 2, 0)]
    public void Cli_CrA011PlanIsGoodshepherdOnly(string organization, int expectedExitCode, int expectedConnectAttempts)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter();

        var result = SchemaDeploymentCli.Run(["plan", "--org", organization, "--phase", G3VenueBookingChangeOrder.Scope],
            catalog.GetTest(organization), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(expectedExitCode, result);
        Assert.Equal(expectedConnectAttempts, connector.Attempts);
    }

    /// <summary>apply 借用的批次鎖只認本線 G3-2 與 45 分鐘期限，錯用途或逾期不得得到 SDK 寫入窗口。</summary>
    [Fact]
    public void CrA011EnvironmentLock_RequiresExactOwnerAndRemainingWindow()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-cr-a-011-lock-");
        try
        {
            var lockPath = Path.Combine(directory.FullName, G3SamplingSdk.EnvironmentLockName);
            var start = new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllText(lockPath, "lane=C wp=G3-2 start=2026-12-10 18:00 purpose=CrA011VenueBooking" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using (var borrowed = G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(30), out var remaining, "CrA011VenueBooking"))
            {
                Assert.True(borrowed.CanRead);
                Assert.Equal(TimeSpan.FromMinutes(15), remaining);
            }

            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(46), out _, "CrA011VenueBooking"));
            File.WriteAllText(lockPath, "lane=A wp=G3-2 start=2026-12-10 18:00 purpose=CrA011VenueBooking" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(10), out _, "CrA011VenueBooking"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static SchemaField Field(SchemaDefinition definition, string entityName, string fieldName) =>
        definition.Entities.Single(entity => entity.LogicalName == entityName).Fields
            .Single(field => field.LogicalName == fieldName);

    private sealed class RejectConnection : IOrganizationConnector
    {
        internal int Attempts { get; private set; }

        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The focused CR-A-011 plan route reached its connector boundary.");
        }
    }
}
