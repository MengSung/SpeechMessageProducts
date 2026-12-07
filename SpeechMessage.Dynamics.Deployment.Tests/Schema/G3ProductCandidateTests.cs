/*
 * 檔案整體說明
 *
 * 目的與定位：驗證規劃書 4.6.3 的 G3-0 產品層結構只會在獨立的第 11 階段使用。
 * 主要流程：讀取隔離工作樹內的版控清單，對照手工列出的 22 個正式實體，
 * 並以第 9、10 階段現有入口驗證候選實體不外溢至其他階段或其他產品。
 * 用不應開啟的替身 connector 檢查階段 11 的未採樣寫入形狀在任何連線前停止。
 * 驗證範圍：只有測試目錄內的清單和純值，沒有 SDK、連線、個資或業務資料。
 * 擁有權與生命週期：測試只保留單次測試的有界解析結果，讀取結束就由正式載入器釋放檔案。
 * 驗證失敗指出受保護的階段範圍或實體身份，不能視為測試組織已建立結構。
 */
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Deployment.Seed;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以版控清單和前期入口檢驗 G3-0 結構候選的新增及隔離契約。</summary>
public sealed class G3ProductCandidateTests
{
    /// <summary>獨立對照規劃書的三組 22 表，缺一表或誤納舊表都會拒絕本批候選。</summary>
    [Fact]
    public void G3_Tracks_Only_The_22_New_Product_Tables()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var definition = SchemaFiles.LoadG3ProductPhase(root);
        Assert.Equal(11, definition.ActivePhase);
        string[] expected =
        {
            "new_calendarevent", "new_eventreminder", "new_blockeddate", "new_venue", "new_venuebooking",
            "new_venueslotlock", "new_servicerole", "new_conflictgroup", "new_conflictmember", "new_serviceteam",
            "new_serviceteammember", "new_serviceschedule", "new_serviceslot", "new_slotcandidate",
            "new_servicehistory", "new_staffprofile", "new_workschedule", "new_leavetype", "new_leaverequest",
            "new_leavedetail", "new_leaveledger", "new_calendarday"
        };
        Assert.Equal(expected, definition.Entities.Select(entity => entity.LogicalName));
        Assert.All(definition.Entities, entity => Assert.True(entity.IsNew));
        Assert.All(definition.Entities.SelectMany(entity => entity.Fields), field => Assert.Equal(11, field.Phase));
        Assert.Null(SchemaFiles.LoadForOrganization(root, "goodshepherd20").PhaseScope);
        Assert.Equal(10, SchemaFiles.LoadG2ProductPhase(root).ActivePhase);
    }

    /// <summary>逐表用規劃書鍵欄組合驗證 20 組資料庫唯一鍵，避免以名稱或暫存鍵遮掩重複。</summary>
    /// <param name="entity">規劃書中的正式表名。</param>
    /// <param name="columns">獨立列出的鍵欄順序，以逗號分隔。</param>
    [Theory]
    [InlineData("new_calendarevent", "new_tenantid,new_eventkey")]
    [InlineData("new_eventreminder", "new_reminderkey")]
    [InlineData("new_venue", "new_tenantid,new_code")]
    [InlineData("new_venueslotlock", "new_venueid,new_slotkey")]
    [InlineData("new_servicerole", "new_tenantid,new_code")]
    [InlineData("new_conflictgroup", "new_tenantid,new_code")]
    [InlineData("new_conflictmember", "new_conflictgroupid,new_serviceroleid")]
    [InlineData("new_serviceteam", "new_tenantid,new_code")]
    [InlineData("new_serviceteammember", "new_serviceteamid,new_contactid")]
    [InlineData("new_serviceschedule", "new_tenantid,new_servicedate,new_session")]
    [InlineData("new_serviceslot", "new_servicescheduleid,new_serviceroleid,new_seq")]
    [InlineData("new_slotcandidate", "new_serviceslotid,new_rank")]
    [InlineData("new_servicehistory", "new_tenantid,new_contactid,new_servicedate,new_serviceroleid")]
    [InlineData("new_staffprofile", "new_tenantid,new_contactid")]
    [InlineData("new_workschedule", "new_staffprofileid,new_effectivedate")]
    [InlineData("new_leavetype", "new_tenantid,new_code,new_version")]
    [InlineData("new_leaverequest", "new_requestkey")]
    [InlineData("new_leavedetail", "new_leaverequestid,new_date")]
    [InlineData("new_leaveledger", "new_entrykey")]
    [InlineData("new_calendarday", "new_scopekey,new_date")]
    public void G3_AlternateKey_Uses_Required_Business_Columns(string entity, string columns)
    {
        var definition = Load();
        var table = Assert.Single(definition.Entities, item => item.LogicalName == entity);
        var key = Assert.Single(table.Keys);
        Assert.Equal(columns.Split(','), key.Attributes);
        Assert.All(key.Attributes, column => Assert.True(Assert.Single(table.Fields, field => field.LogicalName == column).Required));
    }

    /// <summary>班表日期只保留日曆日，名額必須啟用樂觀並行，請假附件只保存受保護參照。</summary>
    [Fact]
    public void G3_Candidate_Requires_DateOnly_SlotConcurrency_And_Secured_Reference()
    {
        var definition = Load();
        var schedule = Assert.Single(definition.Entities, entity => entity.LogicalName == "new_serviceschedule");
        var date = Assert.Single(schedule.Fields, field => field.LogicalName == "new_servicedate");
        Assert.Equal("DateOnly", date.Behavior);
        Assert.Equal("DateOnly", date.Format);
        var slot = Assert.Single(definition.Entities, entity => entity.LogicalName == "new_serviceslot");
        Assert.True(slot.OptimisticConcurrency);
        var leave = Assert.Single(definition.Entities, entity => entity.LogicalName == "new_leaverequest");
        var attachment = Assert.Single(leave.Fields, field => field.Secured);
        Assert.Equal("new_attachmentref", attachment.LogicalName);
        Assert.Equal(200, attachment.MaxLength);
        var venueLock = Assert.Single(definition.Entities, entity => entity.LogicalName == "new_venueslotlock");
        Assert.Equal("OrganizationOwned", venueLock.OwnershipType);
        Assert.Equal(12, Assert.Single(venueLock.Fields, field => field.LogicalName == "new_slotkey").MaxLength);
    }

    /// <summary>對照 018 的七個正式狀態值，並驗待審核檢視只包括待簽核的代碼。</summary>
    [Fact]
    public void G3_Venue_Status_Matches_Authoritative_Flowchart()
    {
        var definition = Load();
        var booking = Assert.Single(definition.Entities, table => table.LogicalName == "new_venuebooking");
        var status = Assert.Single(booking.Fields, field => field.LogicalName == "new_bookingstatus");
        Assert.Equal(new SchemaOption[]
        {
            new(100000000, "待簽核"), new(100000001, "已核准"), new(100000002, "已退回"),
            new(100000003, "已取消"), new(100000004, "已撤銷"), new(100000005, "逾期失效"),
            new(100000006, "已完成")
        }, status.Options);
        var view = Assert.Single(definition.Views, item => item.Entity == "new_venuebooking");
        Assert.Equal("待審核場地借用", view.Name);
        var xml = XDocument.Parse(ViewDefinitions.Generate(definition, view).FetchXml);
        var filter = Assert.Single(xml.Descendants("condition"));
        Assert.Equal("new_bookingstatus", filter.Attribute("attribute")?.Value);
        Assert.Equal("100000000", filter.Attribute("value")?.Value);
    }

    /// <summary>
    /// 以服事規格 1.2 的逐列姓名及啟用數、2.1 的群組關聯，核對共用種子資源。
    /// 每個資源只在此測試開啟一次並釋放，資料沒有登入身分、教會鍵或實機副作用。
    /// </summary>
    [Fact]
    public void G3_Service_Seed_Contains_The_61_Roles_16_Enabled_And_5_Conflict_Groups()
    {
        var root = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "seed", "goodshepherd");
        using var roleInput = File.OpenRead(Path.Combine(root, "service-roles-61.json"));
        using var groupInput = File.OpenRead(Path.Combine(root, "conflict-groups-5.json"));
        using var roles = JsonDocument.Parse(roleInput);
        using var groups = JsonDocument.Parse(groupInput);
        var roleRows = roles.RootElement.GetProperty("rows").EnumerateArray().ToArray();
        var groupRows = groups.RootElement.GetProperty("rows").EnumerateArray().ToArray();
        string[] expectedNames = ["主席", "講員", "讀經", "領禱", "報告", "聖餐襄禮", "祝禱", "司琴", "敬拜主領", "主唱", "伴唱", "鍵盤", "木吉他", "電吉他", "Bass 手", "鼓手", "其他樂手", "敬拜督導", "詩班", "詩班指揮", "詩班伴奏", "音控", "影控", "投影", "直播", "攝影", "場控", "錄音", "簡報製作", "招待", "新朋友接待", "司獻", "數點奉獻", "值週長老", "值週執事", "愛餐", "插花", "清潔", "車輛管理", "安全服事", "圖書", "兒主導師", "兒主助教", "兒主司琴", "兒主招待", "嬰幼兒照顧", "青少年輔導", "特殊需要陪伴", "禱告會領會", "禱告會伴奏", "會後陪談", "探訪", "量血壓", "小組帶領", "小組敬拜", "小組茶點", "團契主席", "當日統籌", "翻譯", "週報製作", "聖餐預備"];
        Assert.Equal(expectedNames, roleRows.Select(role => role.GetProperty("name").GetString()));
        Assert.Equal(16, roleRows.Count(role => role.GetProperty("defaultEnabled").GetBoolean()));
        var codes = roleRows.Select(role => role.GetProperty("code").GetString()).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(61, codes.Count);
        Assert.All(roleRows, role => Assert.InRange(role.GetProperty("minimumCount").GetInt32(),
            1, role.GetProperty("maximumCount").GetInt32()));
        Assert.Equal("台上主領、樂器演奏、技術控台、同時段離場、兒童事工",
            string.Join('、', groupRows.Select(group => group.GetProperty("name").GetString())));
        Assert.Equal("3,6,5,3,3", string.Join(',', groupRows.Select(group => group.GetProperty("roleCodes").GetArrayLength())));
        foreach (var group in groupRows)
        {
            Assert.Equal(100000000, group.GetProperty("level").GetInt32());
            var members = group.GetProperty("roleCodes").EnumerateArray().Select(code => code.GetString()).ToArray();
            Assert.Equal(members.Length, members.Distinct(StringComparer.Ordinal).Count());
            Assert.All(members, member => Assert.Contains(member, codes));
        }
        var childrenTeacher = Assert.Single(roleRows, role => role.GetProperty("name").GetString() == "兒主導師");
        Assert.Equal(2, groupRows.Count(group => group.GetProperty("roleCodes").EnumerateArray()
            .Any(value => value.GetString() == childrenTeacher.GetProperty("code").GetString())));
    }

    /// <summary>使用正式產生器核對六份 XML 的非預設性質、本週關聯和待簽核條件。</summary>
    [Fact]
    public void G3_Views_Generate_Public_Xml_With_Fixed_Week_And_Approval_Filters()
    {
        var definition = Load();
        Assert.Equal(6, definition.Views.Count);
        foreach (var view in definition.Views)
        {
            var generated = ViewDefinitions.Generate(definition, view, objectTypeCode: 12345);
            Assert.Equal(0, generated.QueryType);
            Assert.False(view.IsDefault);
            Assert.Equal(view.Entity, XDocument.Parse(generated.FetchXml).Descendants("entity").Single().Attribute("name")?.Value);
            Assert.Equal(view.Entity + "id", XDocument.Parse(generated.LayoutXml).Descendants("row").Single().Attribute("id")?.Value);
        }
        var week = Assert.Single(definition.Views, view => view.Entity == "new_serviceslot");
        var slotXml = ViewDefinitions.Generate(definition, week);
        var link = Assert.Single(XDocument.Parse(slotXml.FetchXml).Descendants("link-entity"));
        Assert.Equal("new_serviceschedule", link.Attribute("name")?.Value);
        Assert.Equal("new_servicescheduleid", link.Attribute("from")?.Value);
        Assert.Equal("new_servicescheduleid", link.Attribute("to")?.Value);
        var linkedDate = Assert.Single(link.Descendants("attribute"));
        Assert.Equal("new_servicedate", linkedDate.Attribute("name")?.Value);
        Assert.Equal("this-week", link.Descendants("condition").Single().Attribute("operator")?.Value);
        Assert.Contains(XDocument.Parse(slotXml.LayoutXml).Descendants("cell"), cell =>
            cell.Attribute("name")?.Value == "schedule.new_servicedate");
        Assert.Throws<InvalidDataException>(() => ViewDefinitions.Generate(definition, week with { Name = "未核准的檢視" }));
        var approval = Assert.Single(definition.Views, view => view.Entity == "new_leaverequest");
        var approvals = XDocument.Parse(ViewDefinitions.Generate(definition, approval).FetchXml).Descendants("value");
        Assert.Equal("100000001,100000002", string.Join(',', approvals.Select(item => item.Value)));
    }

    /// <summary>嘗試用既有檢視 ID 或既有根模式提出修改，兩種都應由正式新增守門拒絕。</summary>
    [Fact]
    public void G3_UiPlan_Blocks_Writes_To_Existing_Components()
    {
        var definition = Load();
        var view = definition.Views[0];
        var id = Guid.NewGuid();
        var plan = new UiViewPlan("SpeechMessagePlatformUi", "goodshepherd20", "1.0.0.0", id, "",
            [new UiViewTarget(view, id, "", false, true)], 1);
        UiViewDeployment.RequireProductAddOnly(definition, plan);
        Assert.Throws<InvalidDataException>(() => UiViewDeployment.RequireProductAddOnly(definition,
            plan with { Views = [new UiViewTarget(view, id, "", true, true)] }));
        Assert.Throws<InvalidDataException>(() => UiViewDeployment.RequireProductAddOnly(definition,
            plan with { EntityShells = [new UiEntityShell(view.Entity, id, Guid.NewGuid(), 1)] }));
    }

    /// <summary>核准目錄內的計畫也不能解除 phase 11 apply 閘門；其他產品的唯讀 alias 同樣不得建立連線。</summary>
    /// <param name="command">應拒絕的部署指令。</param>
    /// <param name="organization">此情境的組織名稱。</param>
    /// <param name="phase">一般未放行階段或唯讀候選參數。</param>
    [Theory]
    [InlineData("apply", "goodshepherd20", "11-readonly")]
    [InlineData("apply", "goodshepherd20", "11")]
    [InlineData("plan", "construction", "11-readonly")]
    [InlineData("verify", "association", "11-readonly")]
    [InlineData("plan", "goodshepherd20", "13")]
    [InlineData("plan", "construction", "11")]
    [InlineData("verify", "association", "11")]
    public void G3_Cli_Rejects_Out_Of_Scope_Before_Using_Connector(string command, string organization, string phase)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter();
        var planPath = Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts", "d365", organization, "unread-plan.json");
        string[] args = command == "apply"
            ? [command, "--org", organization, "--phase", phase, "--plan", planPath]
            : [command, "--org", organization, "--phase", phase];
        var result = SchemaDeploymentCli.Run(args, catalog.GetTest(organization), catalog, connector,
            output, _ => { }, null, null, default);
        Assert.Equal(2, result);
        Assert.Equal(0, connector.Attempts);
        if (command == "apply" && phase == "11")
            Assert.Contains("G3 phase 11 apply requires verified server wire references", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>兩種規劃入口均須先通過正確目標及清單，再進合成連線邊界。</summary>
    /// <param name="phase">正式及唯讀的 phase 11 選取參數。</param>
    [Theory]
    [InlineData("11-readonly")]
    [InlineData("11")]
    public void G3_Cli_Plan_Uses_Only_Approved_Connector_Boundary(string phase)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter();
        var result = SchemaDeploymentCli.Run(["plan", "--org", "goodshepherd20", "--phase", phase],
            catalog.GetTest("goodshepherd20"), catalog, connector, output, _ => { }, null, null, default);
        Assert.Equal(1, result);
        Assert.Equal(1, connector.Attempts);
    }

    /// <summary>測試旗標、同複本和正式 account ID 都必須吻合；匹配時仍因缺 021 清冊停止整批。</summary>
    [Fact]
    public void Seed_NonTestTenant_Refused()
    {
        var targetId = Guid.NewGuid();
        var copyId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var account = new Entity("account", targetId)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000000),
            ["statecode"] = new OptionSetValue(0),
            ["new_product"] = "GoodShepherd2",
            ["new_tenantcode"] = "g301"
        };
        var refused = Assert.Throws<InvalidDataException>(() =>
            Gs2SeedCommand.RequireSeedSources("", "goodshepherd20", copyId, targetId, account));
        Assert.Contains("verified test church", refused.Message, StringComparison.Ordinal);
        account["new_istesttenant"] = new OptionSetValue(100000001);
        Gs2SeedCommand.RequireTestChurch("goodshepherd20", copyId, targetId, account);
        Assert.Throws<InvalidDataException>(() => Gs2SeedCommand.RequireTestChurch("goodshepherd20", copyId, Guid.NewGuid(), account));
        Assert.Throws<InvalidDataException>(() => Gs2SeedCommand.RequireTestChurch("construction", copyId, targetId, account));
        Assert.Throws<InvalidDataException>(() => Gs2SeedCommand.RequireTestChurch("goodshepherd20", Guid.NewGuid(), targetId, account));

        // 使用無權威假別的合成資料夾；日後加入真正清冊不影響缺檔拒絕回歸。
        var temporary = Directory.CreateTempSubdirectory("g3-seed-gate-");
        try
        {
            var seedFolder = Directory.CreateDirectory(Path.Combine(temporary.FullName, "d365", "seed", "goodshepherd"));
            File.WriteAllText(Path.Combine(seedFolder.FullName, "service-roles-61.json"), "{}");
            File.WriteAllText(Path.Combine(seedFolder.FullName, "conflict-groups-5.json"), "{}");
            var missing = Assert.Throws<InvalidDataException>(() =>
                Gs2SeedCommand.RequireSeedSources(temporary.FullName, "goodshepherd20", copyId, targetId, account));
            Assert.Contains("leave-types.json", missing.Message, StringComparison.Ordinal);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    /// <summary>以固定版本清單解析候選，測試結束後由區域值回收。</summary>
    private static SchemaDefinition Load() => SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());

    /// <summary>連線邊界測試替身，對任何意外進入的請求記一次失敗，從未建立 SDK 資源。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        /// <summary>目前測試收到的連線嘗試總數。</summary>
        internal int Attempts { get; private set; }

        /// <summary>記錄失序連線後立即失敗，沒有網路、秘密或租約。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The G3 candidate gate reached a connector.");
        }
    }

}
