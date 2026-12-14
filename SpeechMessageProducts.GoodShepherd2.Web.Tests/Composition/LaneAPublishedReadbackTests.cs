/*
檔案整體說明
目的與定位：線 A 以唯讀 LiveGS2 驗證 G1-0a 的測試組織與共用租戶識別欄、G2-5 的課程自有表與關聯。
主要流程：安全入口以 Kind=D365Readback 篩選，持鎖後沿用固定測試組織組態與短期租約，先驗 WhoAmI 及組織，
再檢查已發布中繼資料。課程重用原驗收的八表並行與四把 Active 鍵檢查，再核對欄型、長度、Lookup 及稽核。
使用邊界與維護：只讀 goodshepherd20，不查個人列、不建種子、不派送訊息、不呼叫銀行。失配立即失敗，
同步 SDK 呼叫返回才釋放租約，再反序釋放容器、設定與鎖把手。結果不代表部署版本或本輪業務寫入驗收。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Composition;

/// <summary>以固定 SDK 目標讀取 Published 投影，不讓啟動器參數改寫端點或指定任意實體。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
public sealed class LaneAPublishedReadbackTests(ITestOutputHelper output)
{
    /// <summary>骨架無自有資料表。以共用帳戶主鍵、產品與測試旗標證明 SDK 連線沒有指向其他組織。</summary>
    [Fact, Trait("WP", "G1-0a")]
    public Task SkeletonPublished() => VerifyAsync("G1-0a", service =>
    {
        var account = Published(service, "account");
        Assert.Equal("accountid", account.PrimaryIdAttribute);
        Field<StringAttributeMetadata>(account, "new_product", 64);
        Field<StringAttributeMetadata>(account, "new_tenantcode", 64);
        Field<PicklistAttributeMetadata>(account, "new_istenant");
        Field<PicklistAttributeMetadata>(account, "new_istesttenant");
        output.WriteLine("goodshepherd20 Published account identity and four tenant fields verified. Writes=0");
    });

    /// <summary>課程唯讀路徑不呼叫報名測試本體，也不跑其清理或復原分支。</summary>
    [Fact, Trait("WP", "G2-5")]
    public Task CoursesPublished() => VerifyAsync("G2-5", service =>
    {
        CourseEnrollmentLiveTests.VerifyCourseTables(service);
        var course = Published(service, "new_gs2courseauthority");
        var enrollment = Published(service, "new_gs2courseenrollment");
        var student = Published(service, "new_gs2studentauthority");
        foreach (var table in new[] { course, enrollment, student })
        {
            Assert.Equal(table.LogicalName + "id", table.PrimaryIdAttribute);
            Lookup(table, "new_tenantid", "account");
        }
        Field<StringAttributeMetadata>(course, "new_courseid", 36);
        Field<StringAttributeMetadata>(course, "new_createkey", 36);
        Field<StringAttributeMetadata>(course, "new_scopekey", 100);
        Field<IntegerAttributeMetadata>(course, "new_capacity");
        Field<IntegerAttributeMetadata>(course, "new_reservedcount");
        Field<PicklistAttributeMetadata>(course, "new_coursetype");
        Field<BooleanAttributeMetadata>(course, "new_requiresapproval");
        Lookup(enrollment, "new_courseauthorityid", course.LogicalName);
        Lookup(enrollment, "new_contactid", "contact");
        Lookup(enrollment, "new_feeid", "new_fee");
        Lookup(enrollment, "new_registrationformid", "new_registration_form");
        Lookup(enrollment, "new_storlessonid", "new_stor_lessons");
        Field<StringAttributeMetadata>(enrollment, "new_dedupekey", 100);
        Field<StringAttributeMetadata>(enrollment, "new_orderno", 32);
        Field<IntegerAttributeMetadata>(enrollment, "new_feetwd");
        Field<PicklistAttributeMetadata>(enrollment, "new_enrollmentstatus");
        Field<PicklistAttributeMetadata>(enrollment, "new_paymentstage");
        Field<DateTimeAttributeMetadata>(enrollment, "new_dueat");
        Field<BooleanAttributeMetadata>(enrollment, "new_requiresapproval");
        Field<StringAttributeMetadata>(enrollment, "new_providerstatus", 64);
        Field<StringAttributeMetadata>(enrollment, "new_providercode", 64);
        Field<StringAttributeMetadata>(enrollment, "new_providermessage", 400);
        Lookup(student, "new_contactid", "contact");
        Lookup(student, "new_rollcardid", "new_roll_card");
        Field<StringAttributeMetadata>(student, "new_studentid", 100);
        Field<StringAttributeMetadata>(student, "new_studentkey", 100);
        output.WriteLine("goodshepherd20 Published concurrency=8 ActiveKeys=4 AuditedLookups=10 Writes=0");
    });

    /// <summary>固定產品、網址與組織身分。租約層於取消或 SDK 失敗時淘汰連線，不重試或分享個人資料。</summary>
    private static async Task VerifyAsync(string package, Action<IOrganizationService> verify)
    {
        using var handle = G1ApplicationLiveLock.OpenD365(package);
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var services = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var id = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        GoodShepherd2SchedulingCrmLease.Execute(services.GetRequiredService<IDataverseConnectionManager>(), id, service =>
        {
            var detail = ((RetrieveCurrentOrganizationResponse)service.Execute(new RetrieveCurrentOrganizationRequest())).Detail;
            Assert.Equal("goodshepherd20", detail.UniqueName);
            Assert.Equal(id, detail.OrganizationId);
            verify(service);
            return true;
        }, deadline.Token);
    }

    /// <summary>明確排除未發布結構，拒絕服務回傳非所要求的表。</summary>
    private static EntityMetadata Published(IOrganizationService service, string table)
    {
        var metadata = ((RetrieveEntityResponse)service.Execute(new RetrieveEntityRequest
        {
            LogicalName = table, EntityFilters = EntityFilters.Entity | EntityFilters.Attributes, RetrieveAsIfPublished = false
        })).EntityMetadata;
        Assert.Equal(table, metadata.LogicalName);
        return metadata;
    }

    /// <summary>相同欄名只准唯一型別，文字長度按正式資料端需求核對。</summary>
    private static T Field<T>(EntityMetadata table, string name, int? length = null) where T : AttributeMetadata
    {
        var field = Assert.IsType<T>(Assert.Single(table.Attributes, x => x.LogicalName == name));
        if (length.HasValue) Assert.Equal(length, Assert.IsType<StringAttributeMetadata>(field).MaxLength);
        return field;
    }

    /// <summary>查閱欄必須精確指向唯一預期實體，且已發布稽核確實啟用。</summary>
    private static void Lookup(EntityMetadata table, string name, string target)
    {
        var field = Field<LookupAttributeMetadata>(table, name);
        Assert.Equal(target, Assert.Single(field.Targets));
        Assert.True(field.IsAuditEnabled?.Value, name);
    }
}
