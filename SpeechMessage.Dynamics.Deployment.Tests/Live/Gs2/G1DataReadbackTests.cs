/*
檔案整體說明
交易案例須標示 D365WriteReadback，讓唯讀入口只選取無寫入的查詢或結構驗證。

目的與定位：本檔逐鍵驗證 G1-0b 已發布替代索引及資料庫拒絕行為，並獨立驗證
教會欄位的已發布必填設定、精確清理後的租戶隔離。依更新的驗收範圍，平台與好牧人結構的案例在 goodshepherd20 執行。
主要功能與流程：每個唯一鍵案例使用獨立合成值、正式主鍵與測試教會；同一 D365
交易先建立只變更目標鍵值的對照列及第一列，再建立重複鍵候選。只接受該候選位置
回報的唯一鍵錯誤；最後附上反序精確刪除，因此索引意外放行也不能提交殘留資料。
必填案例另讀已發布的稽核與擁有權，再讀 LookupMetadata 及 account 目標。Dataverse ApplicationRequired
是應用層必填元資料。SDK 案例另驗合法寫入、缺值、清空、改租戶及付款意圖改寫啟用方式，並要求守門外掛的固定拒絕。
信任邊界與隔離：不使用既有教會、使用者、Channel、名額或秘密資料。宮格案例僅
使用同一交易中的兩個合成登錄頻道，只在 Channel 不同時允許同教會、角色與版本並存。
登錄模式會走既有 F3 配發鎖與資料驗證，但不建立名額，不連線 LINE。
由 Gs2ReadbackTestBase 驗證組織、持有協作與寫入鎖、管理生命週期並在送出前記錄
合成識別。資料與 SDK 物件只活到單案結束，沒有跨案可變狀態或背景工作。
失敗處理與驗證：對照列、第一列若先失敗，或注入故障的索引／錯誤碼不符，測試
失敗。清理測試在同一交易讀回兩租戶中的存續一方，提交後還要以固定主鍵確認歸零；
傳輸不明、查詢失敗或殘留均無法視為完成。未選取實機測試時不讀秘密也不連線。
*/
using System;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>以真實 D365 訊息驗證 G1 新表的替代鍵、應用層必填 metadata 及測試教會清理邊界。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Category", "Live3P")]
[Trait("WP", "G1-0b")]
public sealed class G1DataReadbackTests
{
    /// <summary>申請關聯鍵：其他申請防重欄位均使用獨立值，只讓關聯鍵發生碰撞。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_tenantapplication_correlation(string organization) =>
        VerifyKey(organization, "new_tenantapplication", "new_ak_tenantapplication_correlation",
            "new_correlationid", "new_product", "new_correlationid");

    /// <summary>未結案防重鍵：關聯鍵均不同，排除由另一組申請替代鍵造成的假陽性。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_tenantapplication_openguard(string organization) =>
        VerifyKey(organization, "new_tenantapplication", "new_ak_tenantapplication_openguard",
            "new_openguard", "new_product", "new_openguard");

    /// <summary>邀請碼以雜湊唯一；候選只用合成雜湊，測試不產生可兌換的原始邀請碼。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_memberinvite(string organization) =>
        VerifyKey(organization, "new_memberinvite", "new_ak_memberinvite_codehash",
            "new_codehash", "new_codehash");

    /// <summary>宮格四欄鍵須 Active；只更換 Channel 的對照列成功，四欄皆相同的第三列才遭拒。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_menuset(string organization) =>
        VerifyKey(organization, "new_menuset", "new_ak_menuset",
            "new_channelid", "new_tenantid", "new_channelid", "new_menurole", "new_templateversion");

    /// <summary>匯入批次鍵包含教會、會友匯入類型及檔案雜湊；本案例不處理原始檔。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_importjob(string organization) =>
        VerifyKey(organization, "new_importjob", "new_ak_importjob",
            "new_filehash", "new_tenantid", "new_importtype", "new_filehash");

    /// <summary>教會設定鍵必須對同一教會唯一；對照允許另一個識別字。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_tenantsetting(string organization) =>
        VerifyKey(organization, "new_tenantsetting", "new_ak_tenantsetting",
            "new_settingkey", "new_tenantid", "new_settingkey");

    /// <summary>牧養節點使用正式教會參照與節點代碼，重複的代碼不能在同一教會建立。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_pastoralnode(string organization) =>
        VerifyKey(organization, "new_pastoralnode", "new_ak_pastoralnode",
            "new_code", "new_tenantid", "new_code");

    /// <summary>會友草稿以教會和合成 LINE 身分去重；不借用實際 LINE 使用者資料。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_memberdraft(string organization) =>
        VerifyKey(organization, "new_memberdraft", "new_ak_memberdraft",
            "new_lineuserid", "new_tenantid", "new_lineuserid");

    /// <summary>佈告的穩定代碼須在教會內唯一；對照與候選都不發布或推播。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void Key_Duplicate_Rejected_new_bulletin(string organization) =>
        VerifyKey(organization, "new_bulletin", "new_ak_bulletin",
            "new_code", "new_tenantid", "new_code");

    /// <summary>逐表讀回 ApplicationRequired 的 account lookup；UserOwned 教會實體另驗稽核，組織持有的宮格組驗既定設定。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20", "new_memberinvite")]
    [InlineData("goodshepherd20", "new_menuset")]
    [InlineData("goodshepherd20", "new_importjob")]
    [InlineData("goodshepherd20", "new_tenantsetting")]
    [InlineData("goodshepherd20", "new_pastoralnode")]
    [InlineData("goodshepherd20", "new_memberdraft")]
    [InlineData("goodshepherd20", "new_bulletin")]
    [InlineData("goodshepherd20", "new_paymentintent")]
    [Trait("Kind", "D365Readback")]
    public void Tenant_Lookup_Required_ApplicationMetadata(string organization, string entity) =>
        Gs2ReadbackTestBase.Run(organization, probe =>
        {
            var metadata = probe.ReadMetadata(entity);
            var userOwned = entity != "new_menuset";
            Gs2ReadbackTestBase.Require(metadata.OwnershipType ==
                (userOwned ? OwnershipTypes.UserOwned : OwnershipTypes.OrganizationOwned) &&
                metadata.IsAuditEnabled?.Value == userOwned, "published tenant entity ownership and audit");
            var matches = metadata.Attributes.Where(attribute => attribute.LogicalName == "new_tenantid").ToArray();
            Gs2ReadbackTestBase.Require(matches is [LookupAttributeMetadata lookup] &&
                lookup.MetadataId is { } lookupId && lookupId != Guid.Empty &&
                lookup.IsValidForCreate == true &&
                lookup.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired &&
                lookup.Targets is ["account"], "published ApplicationRequired account lookup");
        });

    /// <summary>
    /// C-013 逐表以合法建立及同值 Update 作正向控制，再注入缺教會、清空或換教會；付款意圖另依 C-035 拒絕換啟用方式。
    /// 只接受發生在故障請求位置的守門外掛錯誤。正向控制屬同一自清理交易，失敗會全部回滾。
    /// </summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20", "new_bulletin", "missing")]
    [InlineData("goodshepherd20", "new_bulletin", "clear")]
    [InlineData("goodshepherd20", "new_bulletin", "replace")]
    [InlineData("goodshepherd20", "new_importjob", "missing")]
    [InlineData("goodshepherd20", "new_importjob", "clear")]
    [InlineData("goodshepherd20", "new_importjob", "replace")]
    [InlineData("goodshepherd20", "new_memberdraft", "missing")]
    [InlineData("goodshepherd20", "new_memberdraft", "clear")]
    [InlineData("goodshepherd20", "new_memberdraft", "replace")]
    [InlineData("goodshepherd20", "new_memberinvite", "missing")]
    [InlineData("goodshepherd20", "new_memberinvite", "clear")]
    [InlineData("goodshepherd20", "new_memberinvite", "replace")]
    [InlineData("goodshepherd20", "new_menuset", "missing")]
    [InlineData("goodshepherd20", "new_menuset", "clear")]
    [InlineData("goodshepherd20", "new_menuset", "replace")]
    [InlineData("goodshepherd20", "new_pastoralnode", "missing")]
    [InlineData("goodshepherd20", "new_pastoralnode", "clear")]
    [InlineData("goodshepherd20", "new_pastoralnode", "replace")]
    [InlineData("goodshepherd20", "new_tenantsetting", "missing")]
    [InlineData("goodshepherd20", "new_tenantsetting", "clear")]
    [InlineData("goodshepherd20", "new_tenantsetting", "replace")]
    [InlineData("goodshepherd20", "new_paymentintent", "missing")]
    [InlineData("goodshepherd20", "new_paymentintent", "clear")]
    [InlineData("goodshepherd20", "new_paymentintent", "replace")]
    [Trait("Kind", "D365WriteReadback")]
    public void Tenant_Lookup_Required_PluginRejectsInvalidSdkWrite(string organization, string table, string scenario) =>
        VerifyGuardRejection(organization, table, scenario);

    /// <summary>合法付款意圖可保留原啟用方式，改為另一個核定值時由外掛精確拒絕。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void PaymentIntent_ActivationMode_CannotBeChanged(string organization) =>
        VerifyGuardRejection(organization, "new_paymentintent", "activation-mode");

    /// <summary>單次交易包含建立、正向更新、故障注入及精確刪除。若拒絕條件未生效，清理仍在同交易完成。</summary>
    private static void VerifyGuardRejection(string organization, string table, string scenario) =>
        Gs2ReadbackTestBase.Run(organization, probe =>
        {
            var rejection = scenario == "activation-mode"
                ? "A valid activation mode is required and cannot be changed."
                : "A valid tenant reference is required and cannot be changed.";
            var codes = probe.FindUnusedTenantCodes(2);
            var first = TestAccount(codes[0]);
            var second = TestAccount(codes[1]);
            var candidates = new System.Collections.Generic.List<Entity> { first, second };
            var requests = new OrganizationRequestCollection { Create(first), Create(second) };
            var valid = NewKeyRow(table, organization, first);
            Entity? channel = null;
            if (table == "new_menuset")
            {
                channel = RegistrationOnlyChannel(organization);
                candidates.Add(channel);
                requests.Add(Create(channel));
                valid["new_channelid"] = channel.ToEntityReference();
            }
            candidates.Add(valid);
            requests.Add(Create(valid));
            var same = new Entity(table, valid.Id) { ["new_tenantid"] = first.ToEntityReference() };
            if (table == "new_paymentintent") same["new_activationmode"] = new OptionSetValue(100000000);
            requests.Add(new UpdateRequest { Target = same });
            int faultIndex = requests.Count;
            if (scenario == "missing")
            {
                var missing = NewKeyRow(table, organization, null);
                if (channel is not null) missing["new_channelid"] = channel.ToEntityReference();
                candidates.Add(missing);
                requests.Add(Create(missing));
            }
            else
            {
                var invalid = new Entity(table, valid.Id);
                if (scenario == "activation-mode")
                    invalid["new_activationmode"] = new OptionSetValue(100000001);
                else
                    invalid["new_tenantid"] = scenario == "clear" ? null : second.ToEntityReference();
                requests.Add(new UpdateRequest { Target = invalid });
            }
            for (int position = candidates.Count - 1; position >= 0; position--) requests.Add(Delete(candidates[position]));

            var transaction = new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false };
            probe.ExecuteSelfCleaning(candidates, transaction,
                _ => throw new InvalidOperationException("The tenant guard accepted an invalid SDK write."),
                error => error is FaultException<OrganizationServiceFault>
                {
                    Detail: ExecuteTransactionFault fault
                } && fault.FaultedRequestIndex == faultIndex &&
                (fault.Message?.Contains(rejection, StringComparison.Ordinal) == true ||
                 fault.InnerFault?.Message?.Contains(rejection, StringComparison.Ordinal) == true));
        });

    /// <summary>以兩間測試教會與同設定鍵作差分；先刪一方後讀回另一方，再釋放第二方並確認本次主鍵歸零。</summary>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    [Trait("Kind", "D365WriteReadback")]
    public void TestTenant_Cleanup_ExactlyThisTenant(string organization) =>
        Gs2ReadbackTestBase.Run(organization, probe =>
        {
            const string table = "new_tenantsetting";
            var codes = probe.FindUnusedTenantCodes(2);
            var firstTenant = TestAccount(codes[0]);
            var secondTenant = TestAccount(codes[1]);
            var firstSetting = NewRow(table, firstTenant);
            var secondSetting = NewRow(table, secondTenant);
            var sharedKey = UniqueText();
            firstSetting["new_settingkey"] = sharedKey;
            secondSetting["new_settingkey"] = sharedKey;
            Entity[] candidates = [firstTenant, secondTenant, firstSetting, secondSetting];
            var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
            foreach (var row in candidates) transaction.Requests.Add(Create(row));
            transaction.Requests.Add(Delete(firstSetting));
            transaction.Requests.Add(Delete(firstTenant));
            int accountRead = transaction.Requests.Count;
            transaction.Requests.Add(new RetrieveMultipleRequest
            {
                Query = Gs2ReadbackTestBase.ExactIds("account", "accountid", [firstTenant.Id, secondTenant.Id],
                    "new_tenantcode", "new_istesttenant")
            });
            int settingRead = transaction.Requests.Count;
            transaction.Requests.Add(new RetrieveMultipleRequest
            {
                Query = Gs2ReadbackTestBase.ExactIds(table, table + "id", [firstSetting.Id, secondSetting.Id],
                    "new_tenantid", "new_settingkey")
            });
            transaction.Requests.Add(Delete(secondSetting));
            transaction.Requests.Add(Delete(secondTenant));
            probe.ExecuteSelfCleaning(candidates, transaction, response =>
            {
                if (response is not ExecuteTransactionResponse { Responses: { } replies } ||
                    replies.Count != transaction.Requests.Count)
                    throw new InvalidOperationException("Incomplete cleanup transaction response.");

                var account = SingleReadback(replies[accountRead], secondTenant);
                var setting = SingleReadback(replies[settingRead], secondSetting);
                var tenantReference = setting.GetAttributeValue<EntityReference>("new_tenantid");
                Gs2ReadbackTestBase.Require(account.GetAttributeValue<string>("new_tenantcode") == codes[1] &&
                    account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
                    tenantReference?.LogicalName == "account" && tenantReference.Id == secondTenant.Id &&
                    setting.GetAttributeValue<string>("new_settingkey") == sharedKey, "other tenant and setting intact");
            });
        });

    /// <summary>對照與首列確實已建立才允許走到重複候選；若未被拒絕則交易內刪除所有合成列並使案例失敗。</summary>
    private static void VerifyKey(string organization, string entity, string key, string varyingAttribute, params string[] columns) =>
        Gs2ReadbackTestBase.Run(organization, probe =>
        {
            const int duplicateRecordEntityKey = unchecked((int)0x80060892);
            const int duplicateRecord = unchecked((int)0x80040237);
            var metadata = probe.ReadMetadata(entity);
            var matches = metadata.Keys?.Where(item => item.LogicalName == key).ToArray();
            Gs2ReadbackTestBase.Require(matches is [EntityKeyMetadata index] &&
                index.MetadataId is { } keyId && keyId != Guid.Empty &&
                index.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                index.KeyAttributes.Order(StringComparer.Ordinal).SequenceEqual(columns.Order(StringComparer.Ordinal)),
                "published active alternate key and exact columns");

            var rows = new OrganizationRequestCollection();
            var tenant = entity == "new_tenantapplication" ? null : TestAccount(probe.FindUnusedTenantCodes(1)[0]);
            var candidates = new System.Collections.Generic.List<Entity>(6);
            if (tenant is not null) candidates.Add(tenant);

            var first = NewKeyRow(entity, organization, tenant);
            var control = NewKeyRow(entity, organization, tenant);
            var duplicate = NewKeyRow(entity, organization, tenant);
            if (entity == "new_menuset")
            {
                var firstChannel = RegistrationOnlyChannel(organization);
                var otherChannel = RegistrationOnlyChannel(organization);
                candidates.Add(firstChannel);
                candidates.Add(otherChannel);
                first["new_channelid"] = firstChannel.ToEntityReference();
                control["new_channelid"] = otherChannel.ToEntityReference();
            }

            foreach (var column in columns)
            {
                duplicate[column] = first[column];
                if (column != varyingAttribute) control[column] = first[column];
            }
            Gs2ReadbackTestBase.Require(!Equals(first[varyingAttribute], control[varyingAttribute]), "independent control key");
            candidates.Add(control);
            candidates.Add(first);
            candidates.Add(duplicate);

            foreach (var candidate in candidates) rows.Add(Create(candidate));
            var duplicateIndex = rows.Count - 1;
            // 在 9.1 通用重複碼也只能接受此索引：控制列、首列及用不同主鍵的故障注入皆屬同一交易。
            // 替代鍵若退化而放行，後續反序刪除維持相同基線，成功回應則由測試明確拒絕。
            for (var position = candidates.Count - 1; position >= 0; position--) rows.Add(Delete(candidates[position]));
            var transaction = new ExecuteTransactionRequest { Requests = rows, ReturnResponses = false };
            probe.ExecuteSelfCleaning(candidates, transaction,
                _ => throw new InvalidOperationException("Duplicate alternate key was accepted."),
                error => error is FaultException<OrganizationServiceFault>
                {
                    Detail: ExecuteTransactionFault { ErrorCode: duplicateRecordEntityKey or duplicateRecord } fault
                } && fault.FaultedRequestIndex == duplicateIndex);
        });

    /// <summary>依固定表建立合法候選，各列擁有不同主鍵及顯示名；只有外層故障注入明確覆寫目標鍵欄位。</summary>
    internal static Entity NewKeyRow(string logicalName, string organization, Entity? tenant)
    {
        var row = NewRow(logicalName, tenant);
        switch (logicalName)
        {
            case "new_tenantapplication":
                // 申請主名稱只容納 32 字元，超長會使首個控制請求先失敗，無法證明第三列的鍵拒重。
                row["new_name"] = "GS2-" + UniqueText()[..28];
                row["new_product"] = TestProduct(organization);
                row["new_orgname"] = "GS2 synthetic organization";
                row["new_applicantlineid"] = "U" + UniqueText();
                row["new_correlationid"] = UniqueText();
                row["new_openguard"] = UniqueText();
                break;
            case "new_memberinvite":
                row["new_codehash"] = UniqueText() + UniqueText();
                row["new_expireson"] = DateTime.UtcNow.AddMinutes(10);
                break;
            case "new_menuset":
                row["new_menurole"] = "member";
                row["new_templateversion"] = UniqueText();
                break;
            case "new_importjob":
                row["new_importtype"] = new OptionSetValue(100000000);
                row["new_filehash"] = UniqueText() + UniqueText();
                break;
            case "new_paymentintent":
                row["new_product"] = TestProduct(organization);
                row["new_purpose"] = new OptionSetValue(100000000);
                row["new_merchantorderno"] = UniqueText();
                row["new_intentstatus"] = new OptionSetValue(100000000);
                row["new_amount"] = 1;
                row["new_activationmode"] = new OptionSetValue(100000000);
                break;
            case "new_tenantsetting":
                row["new_settingkey"] = UniqueText();
                break;
            case "new_pastoralnode":
            case "new_bulletin":
                row["new_code"] = UniqueText();
                break;
            case "new_memberdraft":
                row["new_lineuserid"] = "U" + UniqueText();
                row["new_expireson"] = DateTime.UtcNow.AddMinutes(10);
                break;
            default:
                throw new InvalidOperationException("Unknown G1 readback table.");
        }
        return row;
    }

    /// <summary>合成登錄頻道只活在自清理交易；停在登錄中且沒有密文或池容量，讓 F3 驗證通過但不建立名額。</summary>
    private static Entity RegistrationOnlyChannel(string organization) => new("new_linechannel", Guid.NewGuid())
    {
        ["new_name"] = "GS2-G1-0b-" + UniqueText(),
        ["new_channelid"] = "GS2-" + UniqueText()[..16],
        ["new_product"] = TestProduct(organization),
        ["new_channeltype"] = new OptionSetValue(100000000),
        ["new_channelstatus"] = new OptionSetValue(100000000)
    };

    /// <summary>採用測試組織的固定產品對應，不以列資料自行選擇產品。</summary>
    private static string TestProduct(string organization) => organization switch
    {
        "goodshepherd20" => "GoodShepherd2",
        "construction" => "GoodButler",
        "association" => "GoodGuild",
        _ => throw new InvalidOperationException("Unknown test organization.")
    };

    /// <summary>建立本案測試旗標教會，只在 SDK 交易中短暫存在，不配發名額或發起註冊。</summary>
    private static Entity TestAccount(string code) => new("account", Guid.NewGuid())
    {
        ["name"] = "測試-GS2-G1-0b-" + UniqueText(),
        ["new_tenantcode"] = code,
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(100000001)
    };

    /// <summary>只組合本案新主鍵及合成標記，依案例需要加入唯一測試教會參照。</summary>
    private static Entity NewRow(string logicalName, Entity? tenant)
    {
        var row = new Entity(logicalName, Guid.NewGuid()) { ["new_name"] = "GS2-G1-0b-" + UniqueText() };
        if (tenant is not null) row["new_tenantid"] = tenant.ToEntityReference();
        return row;
    }

    /// <summary>只關閉選用的應用重複偵測，以便故障證明聚焦於真實資料庫替代鍵。</summary>
    private static CreateRequest Create(Entity row) => new()
    {
        Target = row,
        Parameters = { ["SuppressDuplicateDetection"] = true }
    };

    /// <summary>只刪交易前段必須成功建立的精確 ID；任一建立失敗會回滾整批，後段不會執行。</summary>
    private static DeleteRequest Delete(Entity row) => new() { Target = row.ToEntityReference() };

    /// <summary>交易內唯讀快照只應包含預期存續的一列；頁尾、錯主鍵或重複都使清理證據失敗。</summary>
    private static Entity SingleReadback(OrganizationResponse response, Entity expected)
    {
        if (response is not RetrieveMultipleResponse { EntityCollection: { MoreRecords: false } page } ||
            page.Entities.Count != 1 || page.Entities[0].Id != expected.Id ||
            page.Entities[0].LogicalName != expected.LogicalName)
            throw new InvalidOperationException("Unexpected isolated cleanup readback.");
        return page.Entities[0];
    }

    /// <summary>從新 GUID 取得本案短小合成識別；不包含真實使用者或租戶資料。</summary>
    private static string UniqueText() => Guid.NewGuid().ToString("N");
}
