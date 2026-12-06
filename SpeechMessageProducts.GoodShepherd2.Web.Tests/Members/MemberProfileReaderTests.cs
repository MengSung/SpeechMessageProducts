/*
檔案整體說明
目的與定位：G1-7 本人資料的離線驗收，使用合成 F6 身分及固定組織的 SDK 替身。
主要功能與流程：核對本人 Contact 讀回及 UserLocal 日期，注入教會轉籍、LINE 換綁、外組織、
跨教會小組及關停的配發。只有同租戶、同 LINE 主體資料可公開，小組越界時不得回傳其名稱。
使用邊界與維護：各案例獨占合成資料、時鐘及租約；核對一次歸還，身分不符時先標故障再歸還。
不連外或執行 SDK 寫入。正式站的資料權限及手機另依計畫驗證。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>驗證本人投影拒絕不符範圍，且不向回應借出 SDK 或識別資料。</summary>
public sealed class MemberProfileReaderTests
{
    /// <summary>以合成異動阻止他人欄位發布。驗證教會日期跨 UTC 日界，以及每次查詢確定歸還資源。</summary>
    [Theory]
    [InlineData("matched")]
    [InlineData("moved")]
    [InlineData("rebound")]
    [InlineData("wrong-channel")]
    [InlineData("foreign-group")]
    [InlineData("wrong-organization")]
    public void Profile_UsesVerifiedSubjectAndChurch(string scenario)
    {
        const string subject = "U11111111111111111111111111111111";
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var group = Guid.NewGuid();
        var node = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = scenario == "wrong-organization" ? Guid.NewGuid() : organization,
                ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var assignment = RoleMenuSyncIntentStoreTests.MakeAllocation(church, Guid.NewGuid());
        if (scenario == "wrong-channel")
            assignment["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "4321");
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "account")))
            .Returns(new EntityCollection([assignment]));
        var row = new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", scenario == "moved" ? Guid.NewGuid() : church),
            ["new_lineid"] = scenario == "rebound" ? "U22222222222222222222222222222222" : subject,
            ["fullname"] = "測試會友",
            ["mobilephone"] = "0912345678",
            ["birthdate"] = new DateTime(1990, 4, 15, 16, 0, 0, DateTimeKind.Utc),
            ["anniversary"] = new DateTime(1000, 1, 1),
            ["new_cell_list_contact"] = new EntityReference("list", group) { Name = "晨光小組" },
            ["customertypecode"] = new OptionSetValue(100000000)
        };
        row.FormattedValues["customertypecode"] = "會友";
        sdk.Setup(service => service.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(row);
        sdk.Setup(service => service.Retrieve("account", church, It.IsAny<ColumnSet>()))
            .Returns(new Entity("account", church)
            {
                ["name"] = "測試教會",
                ["new_timezone"] = "Asia/Taipei",
                ["new_product"] = "GoodShepherd2",
                ["statecode"] = new OptionSetValue(0),
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001)
            });
        sdk.Setup(service => service.Retrieve("list", group, It.IsAny<ColumnSet>()))
            .Returns(new Entity("list", group)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", node)
            });
        sdk.Setup(service => service.Retrieve("new_pastoralnode", node, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_pastoralnode", node)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_isactive"] = new OptionSetValue(100000001),
                ["new_tenantid"] = new EntityReference("account", scenario == "foreign-group" ? Guid.NewGuid() : church)
            });
        var release = new List<string>();
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted()).Callback(() => release.Add("fault"));
        lease.Setup(value => value.Dispose()).Callback(() => release.Add("dispose"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var channels = new MenuJobChannelAuthority(manager.Object, options, new LiffOptions("12345", "1234", ""));
        var clock = new ChurchClock();
        var reader = new MemberProfileReader(manager.Object, channels, options, clock);
        var actor = new LiffActor(contact, church, []);
        var identity = new LiffIdentity(subject, null, clock.UtcNow.AddMinutes(3));

        if (scenario == "wrong-organization")
        {
            Assert.Throws<InvalidOperationException>(() => reader.Read(actor, identity, default));
            Assert.Equal(["fault", "dispose"], release);
        }
        else
        {
            var result = reader.Read(actor, identity, default);
            Assert.Equal(["dispose"], release);
            if (scenario is "matched" or "foreign-group")
            {
                Assert.Equal(new MemberProfile("測試教會", "測試會友", "0912345678",
                    new DateOnly(1990, 4, 16), null, scenario == "matched" ? "晨光小組" : null, "會友"), result);
                Assert.Equal(nameof(MemberProfile), result!.ToString());
            }
            else
            {
                Assert.Null(result);
                sdk.Verify(service => service.Retrieve("account", church, It.IsAny<ColumnSet>()), Times.Never);
            }
        }
        sdk.Verify(service => service.Execute(It.Is<OrganizationRequest>(request => request.GetType() != typeof(WhoAmIRequest))), Times.Never);
    }
}
