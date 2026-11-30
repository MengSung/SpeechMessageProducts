/*
檔案整體說明
目的與定位：離線驗證 M1 第二支手機從測試乙教會的已兌換邀請取得發送範圍。
主要功能與流程：合成兩份 F12 清冊、當輪邀請、角色、會員與固定 T01 配發。沿用真 F12 簽發與唯讀預檢，模擬重複列、未兌換或舊邀請、跨租戶會員與缺指派。
使用邊界與維護：只有同輪已使用的精確邀請與兩筆原權威會員能交付短暫發送範圍。不得輸出 LINE 身分，不執行遠端資料異動、HTTP 或手機驗收。
收據驗證：以 F12 傳回的邀請正式主鍵模擬寫前封存；測試證明只保存正式鍵與時間，並拒絕錯輪、舊邀請、錯角色及先用後存。兩階段分別取得租約，讀回後才提供手機範圍。
資源與隔離：每案持有獨立短命租約及 Temp 清冊，故障與完成都核對租約釋放；所有資料由案例本身清除，無共用可變集合或背景工作。
*/
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>用正式 F12 讀回及合成 SDK 驗證手機 2 的加入前置，不模擬 LINE 送達。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1ShepherdPhoneEnrollmentTests
{
    /// <summary>唯一允許落檔的欄位名稱；不包含邀請憑證或 LINE 身分。</summary>
    private static readonly string[] ReceiptFields = ["created", "expires", "invitation", "opened", "organization", "run", "tenant"];

    /// <summary>任一錯範圍或不明查詢都不回傳手機身分，並確定關閉租約。</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("old-invite")]
    [InlineData("unused-invite")]
    [InlineData("wrong-role")]
    [InlineData("duplicate-member")]
    [InlineData("cross-tenant")]
    [InlineData("same-phone")]
    [InlineData("missing-assignment")]
    [InlineData("stale-member")]
    public void RequiresOriginalInviteAndFreshIsolatedPhoneMembership(string fault)
    {
        using var fake = new PhoneOrganization(fault);
        if (fault == "complete")
        {
            var proof = fake.Verify();
            Assert.Equal(fake.First, proof.FirstTenant);
            Assert.Equal(fake.Second, proof.SecondTenant);
            Assert.Equal(PhoneOrganization.SecondPhone, proof.SecondRecipient);
            Assert.DoesNotContain(PhoneOrganization.SecondPhone, proof.ToString(), StringComparison.Ordinal);
        }
        else
            Assert.Throws<InvalidDataException>(() => fake.Verify());

        Assert.Equal(1, fake.Leases);
        Assert.Equal(fake.Leases, fake.Disposals);
    }

    /// <summary>使用同輪正式邀請主鍵封存驗收；重複發布、跨輪及尚未取得兌換證據時不交付第二支手機。</summary>
    [Fact]
    public void Receipt_UsesExactIssuedInviteAcrossThePrivatePhoneStep()
    {
        using var fake = new PhoneOrganization("fresh-capture");
        var path = fake.Capture();
        using (var document = JsonDocument.Parse(File.ReadAllBytes(path)))
        {
            var names = document.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray();
            Assert.Equal(ReceiptFields, names);
        }
        Assert.Throws<InvalidDataException>(() => fake.VerifyReceipt());
        fake.MarkConsumed();
        Assert.Throws<InvalidDataException>(() => fake.VerifyReceipt(Guid.NewGuid()));
        var proof = fake.VerifyReceipt();
        Assert.Equal(fake.Second, proof.SecondTenant);
        Assert.Equal(PhoneOrganization.SecondPhone, proof.SecondRecipient);
        Assert.Equal(fake.Leases, fake.Disposals);
    }

    /// <summary>外層的 Create 已回正式 ID 仍不可越過租戶、角色和未兌換時窗的獨立讀回。</summary>
    [Theory]
    [InlineData("already-used-capture")]
    [InlineData("old-invite")]
    [InlineData("wrong-role")]
    public void Receipt_RefusesUnboundOrAlreadyConsumedInvite(string fault)
    {
        using var fake = new PhoneOrganization(fault);
        Assert.Throws<InvalidDataException>(() => fake.Capture());
        Assert.Equal(0, fake.ReceiptCount);
        Assert.Equal(fake.Leases, fake.Disposals);
    }

    /// <summary>故意加上假重複鍵，或模擬伺服器變更原邀請的到期值；兩種情形皆不得產生收件範圍。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Receipt_RefusesDuplicateFieldsAndChangedInviteTime(bool duplicate)
    {
        using var fake = new PhoneOrganization("fresh-capture");
        var path = fake.Capture();
        fake.MarkConsumed();
        var before = fake.Leases;
        if (duplicate)
        {
            var original = File.ReadAllText(path).TrimEnd();
            File.WriteAllText(path, original[..^1] + ", \"created\": \"SYNTHETIC-PRIVATE\"}");
        }
        else
            fake.MoveExpiry();
        var error = Assert.Throws<InvalidDataException>(() => fake.VerifyReceipt());
        Assert.DoesNotContain("SYNTHETIC-PRIVATE", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before + (duplicate ? 0 : 1), fake.Leases);
        Assert.Equal(fake.Leases, fake.Disposals);
    }

    /// <summary>真 F12 簽發經合成 SDK 寫入一次，與後續唯讀取回的同一正式主鍵一致。失敗仍保留原主鍵，不重送。</summary>
    [Theory]
    [InlineData("issued-complete", 1, 3)]
    [InlineData("issued-read-refused", 1, 2)]
    [InlineData("issued-existing", 0, 0)]
    public void Issue_UsesF12AndRetainsExactIdentity(string fault, int writes, int files)
    {
        using var fake = new PhoneOrganization(fault);
        if (fault == "issued-complete")
        {
            var issued = fake.Issue();
            Assert.Equal(fake.IssuedId, issued.InviteId);
            Assert.Equal("2012804957", issued.ChannelKey);
            Assert.False(string.IsNullOrWhiteSpace(issued.Token));
            fake.CheckPrivateValueAbsent(issued.Token);
        }
        else
            Assert.Throws<InvalidDataException>(() => fake.Issue());

        Assert.Equal(writes, fake.InviteCreates);
        Assert.Equal(files, fake.ReceiptCount);
        if (writes > 0)
        {
            var acquired = fake.Leases;
            Assert.ThrowsAny<IOException>(() => fake.Issue());
            Assert.Equal(acquired, fake.Leases);
            Assert.Equal(1, fake.InviteCreates);
        }
        Assert.Equal(fake.Leases, fake.Disposals);
    }

    /// <summary>單一案例的已知組織與 F12 表格。不實際發送、登入或執行 SQL，僅以固定故障名稱投影不同查詢結果。</summary>
    private sealed class PhoneOrganization : IOrganizationConnector, IOrganizationService, IDisposable
    {
        private const string FirstPhone = "U00000000000000000000000000000001";
        /// <summary>純合成第二支手機，測試只核對短暫回傳與診斷遮蔽。</summary>
        internal const string SecondPhone = "U00000000000000000000000000000002";

        private readonly Guid organization = Guid.NewGuid();
        private readonly Guid user = Guid.NewGuid();
        private readonly Guid invite = Guid.NewGuid();
        private readonly Guid role = Guid.NewGuid();
        private readonly Guid contactOne = Guid.NewGuid();
        private readonly Guid contactTwo = Guid.NewGuid();
        private readonly Guid slotOne = Guid.NewGuid();
        private readonly Guid slotTwo = Guid.NewGuid();
        private readonly Guid channel = Guid.NewGuid();
        private readonly Guid assignment = Guid.NewGuid();
        private readonly Guid run = Guid.NewGuid();
        private readonly DateTimeOffset opened = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("m1-phone-enrollment-");
        private readonly string fault;
        private bool consumed;
        private bool movedExpiry;
        private DateTime? issuedExpiry;
        private bool IssuesInvite => fault.StartsWith("issued-", StringComparison.Ordinal);

        /// <summary>正式 SDK 建立的合成主鍵，與唯讀收據使用同一值。</summary>
        internal Guid IssuedId => invite;

        /// <summary>實際進入本替身 F12 Create 的次數，用來拒絕重入。</summary>
        internal int InviteCreates { get; private set; }

        /// <summary>兩份不同清冊的正式測試主鍵，驗證不得合併或交換。</summary>
        internal Guid First { get; } = Guid.NewGuid();
        /// <summary>邀請必須屬於這筆測試租戶。</summary>
        internal Guid Second { get; } = Guid.NewGuid();
        /// <summary>用來驗證只借一次短期組織連線。</summary>
        internal int Leases { get; private set; }
        /// <summary>所有返回與例外都應釋放本案唯一租約。</summary>
        internal int Disposals { get; private set; }
        /// <summary>只計本案 Temp 根的收據，不混入租戶清冊。</summary>
        internal int ReceiptCount => directory.EnumerateFiles().Count();

        /// <summary>c001 保有原管理會友，c002 的 F12 建立時無會友，只有受邀成員角色。</summary>
        internal PhoneOrganization(string fault)
        {
            this.fault = fault;
            Save("c001", [new("account", First), new("new_slotrequest", Guid.NewGuid()), new("contact", contactOne)]);
            Save("c002", [new("account", Second), new("new_slotrequest", Guid.NewGuid()), new("new_role", role)]);
        }

        /// <summary>只寫入每案 Temp 內已確認且 ID-only 的測試清冊。</summary>
        private void Save(string code, TestTenantRecordId[] records)
        {
            var manifest = TestTenantManifest.Create("goodshepherd20", "GoodShepherd2", code, records);
            _ = manifest.Save(directory.FullName);
            _ = manifest.RecordCreationOutcome(directory.FullName, TestTenantCreationOutcome.Confirmed);
        }

        /// <summary>輸入使用固定 T01 測試站核定上下文與本案邀請，不注入真實連線。</summary>
        internal M1ShepherdPhoneEnrollment.Scope Verify() => M1ShepherdPhoneEnrollment.Read(directory.FullName,
            new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
            organization, invite, opened, opened.AddMinutes(7), FirstPhone, this, CancellationToken.None);

        /// <summary>模擬 Create 傳回精確正式 ID；保留原私密邀請欄位在呼叫端，不傳入收據流程。</summary>
        internal string Capture() => M1ShepherdPhoneEnrollment.CaptureIssuedInvite(directory.FullName, directory.FullName,
            new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
            run, organization, invite, opened, opened.AddMinutes(1), this, CancellationToken.None);

        /// <summary>借用推進到秒的合成 UTC，模擬 SDK 建立與讀回之間經過一秒。</summary>
        internal TestInviteResult Issue() => M1ShepherdPhoneInvite.Issue(directory.FullName, directory.FullName,
            new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
            run, organization, this, new IssueClock(this), CancellationToken.None);

        /// <summary>已發布的每份測試證據只允許正式鍵及時間，不得含合成私密值。</summary>
        internal void CheckPrivateValueAbsent(string value) =>
            Assert.All(directory.EnumerateFiles(), file => Assert.DoesNotContain(value, File.ReadAllText(file.FullName), StringComparison.Ordinal));

        /// <summary>沒有 timer 或背景工作，時刻只由本案例是否完成同步 SDK Create 決定。</summary>
        private sealed class IssueClock(PhoneOrganization owner) : TimeProvider
        {
            /// <summary>建立完成後將時間前進一秒，對應合成 Dataverse 記錄的 createdon。</summary>
            public override DateTimeOffset GetUtcNow() => owner.opened.AddSeconds(owner.InviteCreates == 0 ? 5 : 6);
        }

        /// <summary>跨程序階段重新從本案收據核對，不依賴 Capture 的可變狀態。</summary>
        internal M1ShepherdPhoneEnrollment.Scope VerifyReceipt(Guid? overrideRun = null) =>
            M1ShepherdPhoneEnrollment.ReadFromReceipt(directory.FullName, directory.FullName,
                new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
                overrideRun ?? run, organization, opened.AddMinutes(7), FirstPhone, this, CancellationToken.None);

        /// <summary>模擬手機兌換同一正式邀請後，遠端只改該列的使用時間。</summary>
        internal void MarkConsumed() => consumed = true;

        /// <summary>只在此合成租約範圍移動到期時間，模擬收據發布後資料不再全等。</summary>
        internal void MoveExpiry() => movedExpiry = true;

        /// <summary>只允許核定測試組織，所有查詢以此案唯一租約提供。</summary>
        public OrganizationLease Connect(string name)
        {
            Assert.Equal("goodshepherd20", name);
            Assert.Equal(Leases, Disposals);
            Leases++;
            return new OrganizationLease(this, () => Disposals++);
        }

        /// <summary>以合成組織與執行身分回應原 SDK guard，任何寫入訊息不支援。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) => request switch
        {
            RetrieveCurrentOrganizationRequest => new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail { OrganizationId = organization, UniqueName = "goodshepherd20" } }
            },
            WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = organization, ["UserId"] = user } },
            _ => throw new NotSupportedException()
        };

        /// <summary>固定租戶、名額、T01 與當輪邀請依正式鍵讀取，禁止讀取原邀請機密。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columns)
        {
            Assert.False(columns.AllColumns);
            Assert.DoesNotContain("new_tokenhash", columns.Columns);
            return entityName switch
            {
                "account" when id == First || id == Second => new Entity(entityName, id)
                {
                    ["accountid"] = id, ["new_tenantcode"] = id == First ? "c001" : "c002",
                    ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
                    ["statecode"] = new OptionSetValue(0),
                    ["new_channelslot"] = new EntityReference("new_channelslot", id == First ? slotOne : slotTwo)
                },
                "new_channelslot" when id == slotOne || id == slotTwo => new Entity(entityName, id)
                {
                    ["new_tenant"] = new EntityReference("account", id == slotOne ? First : Second),
                    ["new_channel"] = new EntityReference("new_linechannel", channel),
                    ["new_slotstatus"] = new OptionSetValue(100000001), ["statecode"] = new OptionSetValue(0)
                },
                "new_linechannel" when id == channel => new Entity(entityName, id)
                {
                    ["new_product"] = "GoodShepherd2", ["new_channelid"] = "2012804957",
                    ["new_channeltype"] = new OptionSetValue(100000001),
                    ["new_channelstatus"] = new OptionSetValue(100000001), ["statecode"] = new OptionSetValue(0)
                },
                "new_testinvite" when id == invite => new Entity(entityName, id)
                {
                    ["new_testinviteid"] = id, ["new_tenant"] = new EntityReference("account", Second),
                    ["new_role"] = new EntityReference("new_role", fault == "wrong-role" ? Guid.NewGuid() : role),
                    ["createdon"] = IssuesInvite ? opened.AddSeconds(6).UtcDateTime :
                        opened.AddMinutes(fault == "old-invite" ? -10 : 1).UtcDateTime,
                    ["new_usedon"] = fault == "unused-invite" || (fault == "fresh-capture" && !consumed) || fault == "issued-complete"
                        ? null : opened.AddMinutes(2).UtcDateTime,
                    ["new_expireson"] = issuedExpiry ?? opened.AddMinutes(movedExpiry ? 26 : 25).UtcDateTime
                },
                "new_role" when id == role => new Entity(entityName, id)
                {
                    ["new_roleid"] = id, ["new_code"] = "member", ["new_tenantid"] = new EntityReference("account", Second),
                    ["new_isadmin"] = new OptionSetValue(100000000), ["statecode"] = new OptionSetValue(0)
                },
                _ => throw new NotSupportedException()
            };
        }

        /// <summary>驗證查詢有正式鍵和兩筆上限；注入重複／交叉資料或缺少角色指派來測真預檢。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var read = Assert.IsType<QueryExpression>(query);
            if (IssuesInvite && read.EntityName == "new_testinvite")
            {
                Assert.Equal(1, read.TopCount);
                Assert.Contains(read.Criteria.Conditions, c => c.AttributeName == "new_tenant" &&
                    c.Operator == ConditionOperator.Equal && Assert.IsType<Guid>(Assert.Single(c.Values)) == Second);
                Assert.Contains(read.Criteria.Conditions, c => c.AttributeName == "new_usedon" && c.Operator == ConditionOperator.Null);
                Assert.Contains(read.Criteria.Conditions, c => c.AttributeName == "new_expireson" && c.Operator == ConditionOperator.GreaterThan);
                return fault == "issued-existing" ? new EntityCollection([new Entity("new_testinvite", Guid.NewGuid())]) : new EntityCollection();
            }
            Assert.Equal(2, read.TopCount);
            Assert.False(read.ColumnSet.AllColumns);
            if (IssuesInvite && read.EntityName == "new_role")
                return new EntityCollection([Retrieve("new_role", role, read.ColumnSet)]);
            if (IssuesInvite && read.EntityName == "new_channelslot")
                return new EntityCollection([Retrieve("new_channelslot", slotTwo, read.ColumnSet)]);
            if (read.EntityName == "new_roleassignment")
            {
                Assert.Equal(2, read.Criteria.Conditions.Count);
                Assert.Contains(read.Criteria.Conditions, p => p.AttributeName == "new_roleid" && Assert.Single(p.Values) is Guid found && found == role);
                Assert.Contains(read.Criteria.Conditions, p => p.AttributeName == "new_contactid" && Assert.Single(p.Values) is Guid found && found == contactTwo);
                return fault == "missing-assignment" ? new() : new EntityCollection([new Entity("new_roleassignment", assignment)
                {
                    ["new_roleassignmentid"] = assignment, ["new_contactid"] = new EntityReference("contact", contactTwo),
                    ["new_roleid"] = new EntityReference("new_role", role), ["statecode"] = new OptionSetValue(0)
                }]);
            }
            Assert.Equal("contact", read.EntityName);
            Assert.Equal(2, read.Criteria.Conditions.Count);
            var key = Assert.Single(read.Criteria.Conditions, item => item.AttributeName == "parentcustomerid");
            Assert.Equal(ConditionOperator.Equal, key.Operator);
            Assert.Contains(read.Criteria.Conditions, item => item.AttributeName == "new_lineid" && item.Operator == ConditionOperator.NotNull);
            var parent = Assert.IsType<Guid>(Assert.Single(key.Values));
            Assert.True(parent == First || parent == Second);
            var id = parent == First ? contactOne : contactTwo;
            var row = new Entity("contact", id)
            {
                ["contactid"] = id, ["statecode"] = new OptionSetValue(0),
                ["parentcustomerid"] = new EntityReference("account", parent == Second && fault == "cross-tenant" ? First : parent),
                ["createdon"] = opened.AddMinutes(parent == Second && fault != "stale-member" ? 2 : -1).UtcDateTime,
                ["new_lineid"] = parent == First || fault == "same-phone" ? FirstPhone : SecondPhone
            };
            return new EntityCollection(parent == Second && fault == "duplicate-member" ? [row, row] : [row]);
        }

        /// <summary>只有可證明寫前意圖已落盤的本輪合成簽發才能建立；不保留憑證雜湊。</summary>
        public Guid Create(Entity entity)
        {
            Assert.True(IssuesInvite);
            Assert.Equal("new_testinvite", entity.LogicalName);
            Assert.Equal(Second, entity.GetAttributeValue<EntityReference>("new_tenant").Id);
            Assert.Equal(role, entity.GetAttributeValue<EntityReference>("new_role").Id);
            Assert.Single(directory.EnumerateFiles("*.c002-invite-intent.json"));
            issuedExpiry = entity.GetAttributeValue<DateTime>("new_expireson");
            InviteCreates++;
            return invite;
        }
        /// <summary>本測試不觸發刪除。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>本測試不觸發修改。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>本測試不改寫關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection entities) => throw new NotSupportedException();
        /// <summary>本測試不中斷關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection entities) => throw new NotSupportedException();

        /// <summary>最後只刪本案 Temp 目錄建立的 F12 清冊，不掃其他執行或正式檔案。</summary>
        public void Dispose()
        {
            var manifests = new DirectoryInfo(Path.Combine(directory.FullName, "test-tenants"));
            foreach (var file in manifests.EnumerateFiles()) file.Delete();
            manifests.Delete();
            foreach (var file in directory.EnumerateFiles("*.c002-invite*.json")) file.Delete();
            directory.Delete();
        }
    }
}
