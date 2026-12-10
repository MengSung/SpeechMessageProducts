/*
檔案整體說明
目的與定位：CX-035 A 的離線驗收，演練原 Flex 開啟已驗 LIFF 選人後，由原 F9 卡確認同一審核意圖。
主要功能與流程：以既有 F9 解析器和每次測試獨立的合成 SDK 驗證選擇、憑證、原決定、冪等續作與宮格確認。
使用邊界與維護：合成 SDK 只持有一件原案，原子讀寫由該案例的鎖保護。資料與事件均只在單一案例存續，
無連線、共享狀態、背景工作或真實憑證。注入交易已提交但回覆遺失，斷言先對帳且不重做決定。
時間以合成 UTC 的原決定及供應商確認為準。結果只證明離線契約，正式交易與 LINE 讀回另驗。
*/
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Moq;
using Line.Messaging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessage.Approvals;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>以原 F9 卡和測試專用交易替身演練核定的明選流程。</summary>
public sealed class RegistrationApprovalSelectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 4, 50, 0, TimeSpan.Zero);
    private const string CardToken = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly string[] DecisionDraftFieldNames = ["new_draftstatus", "new_payload"];

    /// <summary>原卡導引只帶正式審核識別；卡片核准／退回的原按鈕仍留在同一份 Flex。</summary>
    [Fact]
    public void OriginalFlex_SelectionLinkKeepsOriginalActions()
    {
        var approval = Guid.NewGuid();
        var footer = new BoxComponent(BoxLayout.Vertical);
        var original = new ButtonComponent(new PostbackTemplateAction("核准", $"ap={approval:N}&t={CardToken}&d=approve"));
        footer.Contents.Add(original);
        var message = new FlexMessage("同案") { Contents = new BubbleContainer { Footer = footer } };

        RegistrationReviewHandler.AddSelectionLink([message], approval, new LiffOptions("123", "456", "123-AbCd_12"));

        Assert.Same(original, footer.Contents[1]);
        var action = Assert.IsType<UriTemplateAction>(Assert.IsType<ButtonComponent>(footer.Contents[0]).Action);
        Assert.Equal($"https://liff.line.me/123-AbCd_12/admin?review={approval:D}", action.Uri);
        Assert.DoesNotContain(CardToken, action.Uri, StringComparison.Ordinal);

        RegistrationReviewHandler.AddSelectionLink([message], approval, new LiffOptions("123", "456", "123/../456"));
        Assert.Equal(2, footer.Contents.Count);
    }

    /// <summary>
    /// 由正式 F9 找原草稿與候選。兩個合法同名不合併，唯一本人仍列供明選，零筆有明示新建入口；
    /// 原 Channel 錯、候選轉籍或草稿被改則拒絕。
    /// </summary>
    [Theory]
    [InlineData(0, "valid")]
    [InlineData(1, "valid")]
    [InlineData(2, "valid")]
    [InlineData(2, "other-channel")]
    [InlineData(2, "foreign-member")]
    [InlineData(2, "changed-version")]
    [InlineData(2, "approval-version")]
    public void LiffSelection_ReadsOnlyOriginalCaseAndCandidates(int count, string scenario)
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var approval = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var candidateIds = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        var draftRow = new Entity("new_memberdraft", draft)
        {
            RowVersion = "17",
            ["new_tenantid"] = new EntityReference("account", scope.ChurchId),
            ["new_approvalid"] = new EntityReference("new_approval", approval),
            ["new_expireson"] = Now.AddDays(1).UtcDateTime,
            ["statecode"] = new OptionSetValue(0),
            ["new_draftstatus"] = new OptionSetValue(100000001),
            ["new_payload"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                Version = 1, ChannelId = scenario == "other-channel" ? Guid.NewGuid() : scope.ChannelId,
                OperationId = operation, Name = "合成申請者", Phone = "0900000000", CandidateContactIds = candidateIds
            })
        };
        var original = new Entity("new_approval", approval)
        {
            RowVersion = "12",
            ["new_tenantid"] = new EntityReference("account", scope.ChurchId),
            ["new_type"] = "memberregistration",
            ["new_subjectentity"] = "new_memberdraft",
            ["new_subjectid"] = draft.ToString("N"),
            ["new_approverfeature"] = "memberregistration_review",
            ["new_expiresat"] = Now.AddDays(1).UtcDateTime,
            ["statecode"] = new OptionSetValue(0),
            ["new_status"] = new OptionSetValue(100000000)
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        bool selectedContactMoved = false;
        sdk.Setup(x => x.Retrieve("new_approval", approval, It.IsAny<ColumnSet>())).Returns<string, Guid, ColumnSet>(
            (_, _, columns) => columns.Columns.Count == 1 && scenario == "approval-version"
                ? new Entity("new_approval", approval) { RowVersion = "13" } : original);
        sdk.Setup(x => x.Retrieve("new_memberdraft", draft, It.IsAny<ColumnSet>())).Returns<string, Guid, ColumnSet>(
            (_, _, columns) => columns.Columns.Count == 1 && scenario == "changed-version"
                ? new Entity("new_memberdraft", draft) { RowVersion = "18" } : draftRow);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("contact", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "parentcustomerid" &&
                Equals(condition.Values[0], scope.ChurchId));
            return new EntityCollection(candidateIds.Select(id => new Entity("contact", id)
            {
                ["parentcustomerid"] = new EntityReference("account", scenario == "foreign-member" ? Guid.NewGuid() : scope.ChurchId),
                ["statecode"] = new OptionSetValue(0),
                ["fullname"] = "同名會友",
                ["mobilephone"] = "0900000001"
            }).ToList());
        });

        foreach (var candidateId in candidateIds)
            sdk.Setup(x => x.Retrieve("contact", candidateId, It.IsAny<ColumnSet>())).Returns(() => new Entity("contact", candidateId)
            {
                RowVersion = "25",
                ["parentcustomerid"] = new EntityReference("account", selectedContactMoved ? Guid.NewGuid() : scope.ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });

        var result = D365RegistrationDraftStore.ReadSelection(sdk.Object, scope, approval, Now, default);
        Guid? choice = count == 0 ? null : candidateIds[^1];
        var planned = D365RegistrationDraftStore.PrepareSelectionWrite(sdk.Object, scope, approval, reviewer,
            17, choice, count == 0, Now, default);
        if (scenario != "valid")
        {
            Assert.Null(result);
            Assert.Null(planned);
            return;
        }

        Assert.NotNull(result);
        Assert.Equal("17", result.DraftVersion);
        Assert.Equal(candidateIds, result.Candidates.Select(candidate => candidate.Id));
        Assert.All(result.Candidates, candidate => Assert.Equal("001", candidate.PhoneSuffix));
        if (count == 0) sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never());
        Assert.NotNull(planned);
        Assert.Equal(draft, planned.DraftId);
        Assert.Equal(operation, planned.OperationId);
        Assert.Equal("12", planned.ApprovalVersion);
        Assert.Equal(17, planned.SelectionVersion);
        var patch = Assert.IsType<UpdateRequest>(planned.DraftUpdate);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, patch.ConcurrencyBehavior);
        Assert.Equal("17", patch.Target.RowVersion);
        Assert.Equal(draft, patch.Target.Id);
        Assert.Equal("new_payload", Assert.Single(patch.Target.Attributes).Key);
        using var document = System.Text.Json.JsonDocument.Parse(patch.Target.GetAttributeValue<string>("new_payload"));
        var json = document.RootElement;
        Assert.Equal(operation, json.GetProperty("OperationId").GetGuid());
        Assert.Equal(scope.ChannelId, json.GetProperty("ChannelId").GetGuid());
        var selected = json.GetProperty("Selection");
        Assert.Equal(reviewer, selected.GetProperty("ReviewerId").GetGuid());
        Assert.Equal(17, selected.GetProperty("Version").GetInt64());
        Assert.Equal(count == 0, selected.GetProperty("CreateNew").GetBoolean());
        Assert.Equal(choice, selected.GetProperty("ContactId").ValueKind == System.Text.Json.JsonValueKind.Null
            ? (Guid?)null : selected.GetProperty("ContactId").GetGuid());
        Assert.Null(D365RegistrationDraftStore.PrepareSelectionWrite(sdk.Object, scope, approval, reviewer,
            16, choice, count == 0, Now, default));
        Assert.Null(D365RegistrationDraftStore.PrepareSelectionWrite(sdk.Object, scope, approval, reviewer,
            17, Guid.NewGuid(), false, Now, default));

        draftRow["new_payload"] = patch.Target.GetAttributeValue<string>("new_payload");
        draftRow.RowVersion = "18";
        var replay = D365RegistrationDraftStore.PrepareSelectionWrite(sdk.Object, scope, approval, reviewer,
            17, choice, count == 0, Now, default);
        Assert.NotNull(replay);
        Assert.Equal(17, replay.SelectionVersion);
        Assert.Null(replay.DraftUpdate);
        var pending = D365RegistrationDraftStore.ReadDecisionSelection(sdk.Object, scope, approval, reviewer, 17, Now, default);
        Assert.NotNull(pending);
        Assert.Equal((draft, operation, "12", "18", 17L, choice, count == 0 ? null : "25"),
            (pending.DraftId, pending.OperationId, pending.ApprovalVersion, pending.DraftVersion,
                pending.SelectionVersion, pending.ContactId, pending.ContactVersion));
        Assert.Null(D365RegistrationDraftStore.ReadDecisionSelection(sdk.Object, scope, approval, Guid.NewGuid(), 17, Now, default));
        Assert.Null(D365RegistrationDraftStore.ReadDecisionSelection(sdk.Object, scope, approval, reviewer, 16, Now, default));
        if (count != 0)
        {
            selectedContactMoved = true;
            Assert.Null(D365RegistrationDraftStore.ReadDecisionSelection(sdk.Object, scope, approval, reviewer, 17, Now, default));
            selectedContactMoved = false;
        }
        Assert.Null(D365RegistrationDraftStore.PrepareSelectionWrite(sdk.Object, scope, approval, Guid.NewGuid(),
            17, choice, count == 0, Now, default));
        if (count == 2)
        {
            var changed = D365RegistrationDraftStore.PrepareSelectionWrite(sdk.Object, scope, approval, reviewer,
                18, candidateIds[0], false, Now, default);
            Assert.NotNull(changed);
            Assert.Equal("18", changed.DraftUpdate?.Target.RowVersion);
            Assert.Equal(18, changed.SelectionVersion);
            draftRow["new_payload"] = changed.DraftUpdate!.Target.GetAttributeValue<string>("new_payload");
            draftRow.RowVersion = "19";
            Assert.Null(D365RegistrationDraftStore.ReadDecisionSelection(sdk.Object, scope, approval, reviewer, 17, Now, default));
            Assert.Null(D365RegistrationDraftStore.PrepareSelectionWrite(sdk.Object, scope, approval, reviewer,
                17, choice, false, Now, default));
        }
    }

    /// <summary>
    /// 決定草稿更新須沿原 RowVersion 同步保存 terminal status 與原 OperationId 的 menu intent；
    /// 故障由過期／竄改版次替身代表，斷言只產生 CAS request 且沒有其他列被改寫。
    /// </summary>
    [Fact]
    public void RegistrationDecisionDraftUpdate_PreservesOriginalOperationAndUsesDraftCas()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var draftId = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var selection = new RegistrationDecisionSelection(draftId, operation, "12", "18", 17, contact, "25");
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            Version = 1,
            ChannelId = scope.ChannelId,
            OperationId = operation,
            Name = "合成申請者",
            Phone = "0900000000",
            CandidateContactIds = new[] { contact },
            Selection = new { ReviewerId = reviewer, Version = 17L, ContactId = contact, CreateNew = false }
        });
        var draft = new RegistrationDecisionDraft(selection, "U0123456789abcdef0123456789abcdef",
            "合成申請者", "0900000000", payload, "18");
        var update = D365RegistrationDraftStore.PrepareDecisionDraftUpdate(draft, reviewer, contact,
            ApprovalDecision.Approve, Now);

        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal(draftId, update.Target.Id);
        Assert.Equal("18", update.Target.RowVersion);
        Assert.Equal(100000003, update.Target.GetAttributeValue<OptionSetValue>("new_draftstatus").Value);
        Assert.Equal(DecisionDraftFieldNames, update.Target.Attributes.Keys.Order(StringComparer.Ordinal));
        using var document = System.Text.Json.JsonDocument.Parse(update.Target.GetAttributeValue<string>("new_payload"));
        var intent = document.RootElement.GetProperty("DecisionIntent");
        Assert.Equal(operation, intent.GetProperty("OperationId").GetGuid());
        Assert.Equal(contact, intent.GetProperty("ContactId").GetGuid());
        Assert.Equal(reviewer, intent.GetProperty("ReviewerId").GetGuid());
        Assert.Equal("approved", intent.GetProperty("Outcome").GetString());
        Assert.Throws<InvalidOperationException>(() => D365RegistrationDraftStore.PrepareDecisionDraftUpdate(
            draft with { DraftVersion = "17" }, reviewer, contact, ApprovalDecision.Approve, Now));
    }

    /// <summary>
    /// 拒絕決定必須使用發布 schema 的「已退回」值，並保存原作業鍵以供重播對帳；
    /// 測試使用獨立合成草稿，斷言不會誤寫成「已核准」或建立不同的續作意圖。
    /// </summary>
    [Fact]
    public void RegistrationDecisionDraftUpdate_RejectUsesPublishedReturnedStatus()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var draftId = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        const long selectionVersion = 17;
        var selection = new RegistrationDecisionSelection(draftId, operation, "12", "18", selectionVersion, null, null);
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            Version = 1,
            ChannelId = scope.ChannelId,
            OperationId = operation,
            Name = "合成申請者",
            Phone = "0900000000",
            CandidateContactIds = Array.Empty<Guid>(),
            Selection = new { ReviewerId = reviewer, Version = selectionVersion, ContactId = (Guid?)null, CreateNew = true }
        });
        var draft = new RegistrationDecisionDraft(selection, "U0123456789abcdef0123456789abcdef",
            "合成申請者", "0900000000", payload, "18");

        var update = D365RegistrationDraftStore.PrepareDecisionDraftUpdate(draft, reviewer, null,
            ApprovalDecision.Reject, Now);

        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal(100000002, update.Target.GetAttributeValue<OptionSetValue>("new_draftstatus").Value);
        using var document = System.Text.Json.JsonDocument.Parse(update.Target.GetAttributeValue<string>("new_payload"));
        var intent = document.RootElement.GetProperty("DecisionIntent");
        Assert.Equal(operation, intent.GetProperty("OperationId").GetGuid());
        Assert.Equal("rejected", intent.GetProperty("Outcome").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, intent.GetProperty("ContactId").ValueKind);
    }

    /// <summary>
    /// 核准交易須以單一 ExecuteTransactionRequest 包住 Contact Create、F9 CAS、草稿 CAS 與唯一稽核；
    /// 合成 SDK 注入零個既有 LINE 綁定，斷言四個寫入同在同一 request collection，兩個更新均帶原版本。
    /// </summary>
    [Fact]
    public void RegistrationDecisionTransaction_ApprovesContactAndDraftInOneAtomicRequest()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(new EntityCollection());
        var church = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var scope = new InviteScope(church, Guid.NewGuid());
        var selection = new RegistrationDecisionSelection(draftId, operation, "12", "18", 17, null, null);
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            Version = 1,
            ChannelId = scope.ChannelId,
            OperationId = operation,
            Name = "合成申請者",
            Phone = "0900000000",
            CandidateContactIds = Array.Empty<Guid>(),
            Selection = new { ReviewerId = reviewer, Version = 17L, ContactId = (Guid?)null, CreateNew = true }
        });
        var draft = new RegistrationDecisionDraft(selection, "U0123456789abcdef0123456789abcdef",
            "合成申請者", "0900000000", payload, "18");
        var approval = new Entity("new_approval", approvalId) { RowVersion = "approval-7" };

        var transaction = D365RegistrationReviewDecisionStore.PrepareDecisionTransaction(service.Object,
            new Actor(reviewer, church, GoodShepherd2Product.Name), approval, draft, contactId,
            ApprovalDecision.Approve, null, "event-1", Now, default);

        Assert.False(transaction.ReturnResponses);
        Assert.Equal(4, transaction.Requests.Count);
        var contactWrite = Assert.IsType<CreateRequest>(transaction.Requests[0]);
        Assert.Equal("contact", contactWrite.Target.LogicalName);
        Assert.Equal(contactId, contactWrite.Target.Id);
        Assert.Equal(new EntityReference("account", church), contactWrite.Target.GetAttributeValue<EntityReference>("parentcustomerid"));
        Assert.Equal("U0123456789abcdef0123456789abcdef", contactWrite.Target.GetAttributeValue<string>("new_lineid"));

        var approvalWrite = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
        Assert.Equal("new_approval", approvalWrite.Target.LogicalName);
        Assert.Equal("approval-7", approvalWrite.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, approvalWrite.ConcurrencyBehavior);
        var draftWrite = Assert.IsType<UpdateRequest>(transaction.Requests[2]);
        Assert.Equal("new_memberdraft", draftWrite.Target.LogicalName);
        Assert.Equal("18", draftWrite.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, draftWrite.ConcurrencyBehavior);
        var auditWrite = Assert.IsType<CreateRequest>(transaction.Requests[3]);
        Assert.Equal("new_auditentry", auditWrite.Target.LogicalName);
        Assert.Equal(operation.ToString("D"), auditWrite.Target.GetAttributeValue<string>("new_eventid"));
        service.VerifyAll();
    }

    /// <summary>
    /// 原 F9 卡在草稿已核准或退回後重送時，仍須能讀回原申請者主體以進入唯讀決定對帳；
    /// 合成 SDK 將草稿設為已逾期，斷言終態可繼續檢查而待審逾期草稿仍被拒絕。
    /// </summary>
    [Theory]
    [InlineData(100000003, true)]
    [InlineData(100000002, true)]
    [InlineData(100000001, false)]
    public void OriginalCardReplay_ReadsExpiredDraftOnlyAfterDecision(int draftStatus, bool expected)
    {
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        const string lineUserId = "U0123456789abcdef0123456789abcdef";
        var approval = new Entity("new_approval", approvalId)
        {
            ["new_subjectid"] = draftId.ToString("N")
        };
        var draft = new Entity("new_memberdraft", draftId)
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_approvalid"] = new EntityReference("new_approval", approvalId),
            ["new_lineuserid"] = lineUserId,
            ["new_payload"] = System.Text.Json.JsonSerializer.Serialize(new { ChannelId = channel }),
            ["new_draftstatus"] = new OptionSetValue(draftStatus),
            ["new_expireson"] = Now.AddDays(-1).UtcDateTime,
            ["statecode"] = new OptionSetValue(0)
        };
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection([draft]));

        var result = D365RegistrationReviewDecisionStore.ReadDraftLineUser(service.Object, approval,
            church, channel, Now, default);

        Assert.Equal(expected ? lineUserId : null, result);
        service.VerifyAll();
    }

    /// <summary>
    /// 已完成原 F9 的狀態必須與草稿 intent、audit 所稱決定相同；合成 SDK 將 F9 留在已核准，
    /// 草稿卻保存退回 intent，斷言回放在讀取 audit 或 Contact 前即被拒絕。
    /// </summary>
    [Fact]
    public void CompletedIntent_RejectsDecisionDifferentFromOriginalApproval()
    {
        var church = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var actor = new Actor(reviewer, church, GoodShepherd2Product.Name);
        var approval = new Entity("new_approval", approvalId)
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_subjectentity"] = "new_memberdraft",
            ["new_subjectid"] = draftId.ToString("N"),
            ["new_status"] = new OptionSetValue(100000001),
            ["new_decidedby"] = new EntityReference("contact", reviewer),
            ["statecode"] = new OptionSetValue(0)
        };
        var draft = new Entity("new_memberdraft", draftId)
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_approvalid"] = new EntityReference("new_approval", approvalId),
            ["new_draftstatus"] = new OptionSetValue(100000002),
            ["statecode"] = new OptionSetValue(0),
            ["new_payload"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                DecisionIntent = new
                {
                    OperationId = operation,
                    ContactId = (Guid?)null,
                    ReviewerId = reviewer,
                    Outcome = "rejected"
                }
            })
        };
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.Retrieve("new_memberdraft", draftId, It.IsAny<ColumnSet>())).Returns(draft);
        service.Setup(item => item.Retrieve("new_approval", approvalId, It.IsAny<ColumnSet>())).Returns(approval);

        Assert.False(D365RegistrationReviewDecisionStore.ReadCompletedIntent(service.Object, approval,
            actor, ApprovalDecision.Reject, default));

        service.Verify(item => item.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never());
        service.VerifyAll();
    }

    /// <summary>
    /// F9 決定的 audit gate 必須使用已發布快照的 `(new_eventid,new_tenantid)` Active key 欄序；
    /// 合成 metadata 注入反向欄序與非 Active 索引，斷言兩者都不能被當作可寫條件。
    /// </summary>
    [Theory]
    [InlineData("new_eventid,new_tenantid", true, true)]
    [InlineData("new_tenantid,new_eventid", true, false)]
    [InlineData("new_eventid,new_tenantid", false, false)]
    public void RegistrationDecision_VerifiesPublishedAuditKeyShape(string columns, bool active, bool expected)
    {
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_auditevent",
            KeyAttributes = columns.Split(',')
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(key, active ? EntityKeyIndexStatus.Active : EntityKeyIndexStatus.InProgress);
        var metadata = new EntityMetadata { LogicalName = "new_auditentry" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!
            .SetValue(metadata, new[] { key });

        Assert.Equal(expected, D365RegistrationReviewDecisionStore.HasExpectedActiveKey(metadata,
            "new_ak_auditevent", ["new_eventid", "new_tenantid"]));
    }

    /// <summary>
    /// 原 OperationId 對帳依已發布複合 Active key 同時限定事件與教會；
    /// 合成 SDK 讀回一筆拒絕事件，斷言查詢包含兩個鍵欄而不掃描跨教會同鍵資料。
    /// </summary>
    [Fact]
    public void DecisionReadback_QueriesAuditByOperationAndChurch()
    {
        var church = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var actor = new Actor(reviewer, church, GoodShepherd2Product.Name);
        var approval = new Entity("new_approval", approvalId)
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_subjectentity"] = "new_memberdraft",
            ["new_subjectid"] = draftId.ToString("N"),
            ["new_status"] = new OptionSetValue(100000002),
            ["new_decidedby"] = new EntityReference("contact", reviewer),
            ["statecode"] = new OptionSetValue(0)
        };
        var draft = new Entity("new_memberdraft", draftId)
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_approvalid"] = new EntityReference("new_approval", approvalId),
            ["new_lineuserid"] = "U0123456789abcdef0123456789abcdef",
            ["new_draftstatus"] = new OptionSetValue(100000002),
            ["statecode"] = new OptionSetValue(0),
            ["new_payload"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                DecisionIntent = new
                {
                    OperationId = operation,
                    ContactId = (Guid?)null,
                    ReviewerId = reviewer,
                    Outcome = "rejected"
                }
            })
        };
        var audit = new Entity("new_auditentry", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_eventid"] = operation.ToString("D"),
            ["new_correlationid"] = Guid.NewGuid().ToString("D"),
            ["new_entity"] = "new_memberdraft",
            ["new_recordid"] = draftId.ToString("D"),
            ["new_field"] = "registrationdecision",
            ["new_actorcontactid"] = new EntityReference("contact", reviewer),
            ["new_after"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                decision = ApprovalDecision.Reject.ToString(),
                selectionVersion = 17L,
                contactId = (Guid?)null
            })
        };
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.Retrieve("new_approval", approvalId, It.IsAny<ColumnSet>())).Returns(approval);
        service.Setup(item => item.Retrieve("new_memberdraft", draftId, It.IsAny<ColumnSet>())).Returns(draft);
        service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
        {
            var auditQuery = Assert.IsType<QueryExpression>(query);
            Assert.Contains(auditQuery.Criteria.Conditions, condition => condition.AttributeName == "new_eventid" &&
                condition.Values.Contains(operation.ToString("D")));
            Assert.Contains(auditQuery.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                condition.Values.Contains(church));
            return new EntityCollection([audit]);
        });

        Assert.True(D365RegistrationReviewDecisionStore.ReadCommittedDecision(service.Object, actor,
            approvalId, operation, null, ApprovalDecision.Reject, default));
        service.VerifyAll();
    }

    /// <summary>透過產品掛載入口驗證固定 F9 位置與 POST 方法，避免選人功能只存在合成交易內。</summary>
    [Fact]
    public async Task LiffSelection_UsesFixedRegistrationRoute()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRouting();
        await using var app = builder.Build();
        RegisterEndpoints.MapEndpoints(app);

        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Where(item =>
                item.RoutePattern.RawText == "/api/gs2/admin/registration-reviews/{approvalId:guid}/selection");
        Assert.Equal("GET,POST", string.Join(",", endpoints.SelectMany(item => item.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods).Order()));
    }

    /// <summary>
    /// 以當次 F6 actor、固定 F8 權限及原 F9 交易替身測產品入口。失去 actor、缺交易、
    /// 只具小組範圍、空選擇或權威拒絕時，均不能發布選擇版次。
    /// </summary>
    [Theory]
    [InlineData("missing-actor", 403)]
    [InlineData("missing-store", 503)]
    [InlineData("no-choice", 400)]
    [InlineData("narrow-scope", 403)]
    [InlineData("stale", 403)]
    [InlineData("selected", 200)]
    public async Task LiffSelection_UsesVerifiedActorAndAuthority(string scenario, int status)
    {
        var reviewer = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var approval = Guid.NewGuid();
        var selected = Guid.NewGuid();
        var context = new DefaultHttpContext();
        context.Request.ContentType = "application/json";
        if (scenario != "missing-actor")
            context.Items[LiffAuthenticationFilter.ActorItemKey] = reviewer;
        var choice = scenario == "no-choice" ? "null" : $@"""{selected:D}""";
        using var body = new MemoryStream(Encoding.UTF8.GetBytes(
            $"{{\"draftVersion\":\"9007199254740993\",\"contactId\":{choice},\"createNew\":false}}"));
        context.Request.Body = body;
        var actor = new Actor(reviewer.ContactId, reviewer.TenantId, GoodShepherd2Product.Name);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var scope = new DataScope(actor.TenantId, null, null);
        access.Setup(item => item.AuthorizeAsync(actor, RegistrationReviewHandler.Feature,
            AccessOperation.Update, scope, default)).ReturnsAsync(scenario == "narrow-scope"
            ? new AccessDecision(true, ScopeLevel.Group, "test") : new AccessDecision(true, ScopeLevel.Tenant, "test"));
        var store = new EndpointSelectionStore(actor, approval, selected, scenario == "stale" ? null : 2L);

        var result = await RegisterEndpoints.SaveReviewSelectionAsync(context, approval, access.Object,
            scenario == "missing-store" ? null : store);

        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(scenario is "selected" or "stale" ? 1 : 0, store.Calls);
    }

    /// <summary>CX-014 管理中心只接原 F9、當次已驗 actor 及同版明選，拒絕通用免憑證參數。</summary>
    [Theory]
    [InlineData("applied", 200)]
    [InlineData("recovered", 200)]
    [InlineData("forbidden", 403)]
    [InlineData("unknown", 202)]
    [InlineData("missing-store", 503)]
    [InlineData("foreign-input", 400)]
    public async Task ManualDecision_SendsOnlyOriginalCaseAndVerifiedActor(string scenario, int status)
    {
        var reviewer = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var approval = Guid.NewGuid();
        var context = new DefaultHttpContext();
        context.Request.ContentType = "application/json";
        context.Items[LiffAuthenticationFilter.ActorItemKey] = reviewer;
        var json = scenario == "foreign-input"
            ? """{"selectionVersion":"12","decision":"approve","tenantId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"}"""
            : """{"selectionVersion":"12","decision":"approve"}""";
        using var request = new MemoryStream(Encoding.UTF8.GetBytes(json));
        context.Request.Body = request;
        var actor = new Actor(reviewer.ContactId, reviewer.TenantId, GoodShepherd2Product.Name);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(item => item.AuthorizeAsync(actor, RegistrationReviewHandler.Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), default)).ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "test"));
        var result = scenario switch
        {
            "applied" => RegistrationManualDecisionResult.Applied,
            "recovered" => RegistrationManualDecisionResult.Recovered,
            "unknown" => RegistrationManualDecisionResult.ReconciliationRequired,
            _ => RegistrationManualDecisionResult.Forbidden
        };
        var store = new EndpointManualDecisionStore(actor, approval, result);

        var response = await RegisterEndpoints.ResumeOriginalReviewAsync(context, approval, access.Object,
            scenario == "missing-store" ? null : store);

        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(scenario is "missing-store" or "foreign-input" ? 0 : 1, store.Calls);
    }

    /// <summary>案例持有不可變的原 F9 識別及測試結果。無連線、個資快取或跨案例資源。</summary>
    private sealed class EndpointManualDecisionStore(Actor expectedActor, Guid expectedApproval,
        RegistrationManualDecisionResult result) : IRegistrationReviewDecisionStore
    {
        /// <summary>原案操作次數，未知後也只允許先持有原意圖，當次無第二次呼叫。</summary>
        internal int Calls { get; private set; }

        /// <summary>人工入口驗證不經卡片路徑。</summary>
        public Task<RegistrationManualDecisionResult?> ConfirmOriginalCardAsync(Actor actor, ApprovalDecisionInput input,
            string channel, string subject, string eventId, CancellationToken ct) =>
            throw new InvalidOperationException("不應改走原卡確認。");

        /// <summary>透過替身驗證入口傳遞的原案與明選版本，不接受額外憑證、範圍或新案。</summary>
        public Task<RegistrationManualDecisionResult> ResumeAsync(Actor actor, Guid approval, long selectionVersion,
            ApprovalDecision decision, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(expectedActor, actor);
            Assert.Equal(expectedApproval, approval);
            Assert.Equal(12, selectionVersion);
            Assert.Equal(ApprovalDecision.Approve, decision);
            Calls++;
            return Task.FromResult(result);
        }
    }

    /// <summary>以案例專用的純值代替持久交易，核對入口只傳入由 F6 解析的操作者與原單識別。</summary>
    private sealed class EndpointSelectionStore(Actor expectedActor, Guid expectedApproval, Guid expectedContact,
        long? result) : IRegistrationReviewSelectionStore
    {
        /// <summary>本案例的交易呼叫次數，確保拒絕路徑不碰資料。</summary>
        internal int Calls { get; private set; }

        /// <summary>保留大整數版次精度，並驗證原單及明選識別。替身無連線或跨案例狀態。</summary>
        public Task<long?> SaveAsync(Actor actor, Guid approvalId, long draftVersion, Guid? selectedContactId,
            bool createNew, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(expectedActor, actor);
            Assert.Equal(expectedApproval, approvalId);
            Assert.Equal(expectedContact, selectedContactId);
            Assert.Equal(9007199254740993L, draftVersion);
            Assert.False(createNew);
            Calls++;
            return Task.FromResult(result);
        }
    }

    /// <summary>同名候選以正式 Contact 選擇，唯一候選仍須明選，空集合必須明示新建。</summary>
    [Theory]
    [InlineData("SameNameDistinctContacts")]
    [InlineData("SingleCandidateRequiresExplicitChoice")]
    [InlineData("ZeroCandidatesRequiresExplicitCreate")]
    public void LiffSelection_RequiresExplicitContactOrCreate(string scenario)
    {
        var sdk = new SyntheticApprovalSdk(scenario == "SameNameDistinctContacts" ? 2 :
            scenario == "SingleCandidateRequiresExplicitChoice" ? 1 : 0);
        Assert.Null(sdk.Select(sdk.Original, null, false));
        if (sdk.Candidates.Length > 0)
        {
            Assert.Null(sdk.Select(sdk.Original, Guid.NewGuid(), false));
            var selected = Assert.IsType<Selection>(sdk.Select(sdk.Original, sdk.Candidates[^1].Id, false));
            Assert.Equal(sdk.Candidates[^1].Id, selected.Contact);
            Assert.False(selected.CreateNew);
            if (sdk.Candidates.Length == 2)
            {
                Assert.Equal(sdk.Candidates[0].Name, sdk.Candidates[1].Name);
                Assert.NotEqual(sdk.Candidates[0].Id, selected.Contact);
            }
            Assert.Equal(Result.Committed, sdk.Confirm(sdk.Original, selected, sdk.OriginalCard, Now));
        }
        else
        {
            var selected = Assert.IsType<Selection>(sdk.Select(sdk.Original, null, true));
            Assert.Null(selected.Contact);
            Assert.True(selected.CreateNew);
            Assert.Equal(Result.Committed, sdk.Confirm(sdk.Original, selected, sdk.OriginalCard, Now));
        }
    }

    /// <summary>原卡確認時注入身分或版本變動，逐案驗證沒有決定、綁定或派工寫入。</summary>
    [Theory]
    [InlineData("BindingChanged")]
    [InlineData("ChannelReassigned")]
    [InlineData("ForeignChurch")]
    [InlineData("ReviewerChanged")]
    [InlineData("DraftChanged")]
    [InlineData("DraftRevisionChanged")]
    [InlineData("AuthorizationRevoked")]
    [InlineData("Expired")]
    [InlineData("SelectionRevisionChanged")]
    [InlineData("WrongApproval")]
    [InlineData("WrongOriginalCredential")]
    [InlineData("WrongDecision")]
    [InlineData("WrongContinuationKey")]
    public void OriginalCard_RejectsChangedAuthorityOrCase(string scenario)
    {
        var sdk = new SyntheticApprovalSdk();
        var selected = Assert.IsType<Selection>(sdk.Select(sdk.Original, sdk.Candidates[0].Id, false));
        var observed = sdk.Original;
        var input = sdk.OriginalCard;
        var now = Now;
        switch (scenario)
        {
            case "BindingChanged": sdk.Current = observed with { Binding = Guid.NewGuid() }; break;
            case "ChannelReassigned": sdk.Current = observed with { Channel = Guid.NewGuid() }; break;
            case "ForeignChurch": observed = observed with { Church = Guid.NewGuid() }; break;
            case "ReviewerChanged": observed = observed with { Reviewer = Guid.NewGuid() }; break;
            case "DraftChanged": observed = observed with { Draft = Guid.NewGuid() }; break;
            case "DraftRevisionChanged": sdk.Current = observed with { DraftRevision = observed.DraftRevision + 1 }; break;
            case "AuthorizationRevoked": sdk.Current = observed with { Authorized = false }; break;
            case "Expired": now = sdk.Expiry; break;
            case "SelectionRevisionChanged":
                Assert.NotNull(sdk.Select(sdk.Original, null, true));
                break;
            case "WrongApproval": input = input with { ApprovalId = Guid.NewGuid() }; break;
            case "WrongOriginalCredential": input = input with { Token = new string('b', 64) }; break;
            case "WrongDecision": input = input with { Decision = ApprovalDecision.Reject }; break;
            case "WrongContinuationKey": selected = selected with { Operation = Guid.NewGuid() }; break;
        }

        Assert.Equal(Result.Rejected, sdk.Confirm(observed, selected, input, now));
        Assert.Equal(0, sdk.Writes);
        Assert.Null(sdk.ReadReceipt());
    }

    /// <summary>原 F9 重送及提交回覆遺失均沿原作業鍵讀回同一原決定與換宮格意圖。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalCard_ReplayOrLostReply_ReadsOriginalDecisionAndIntent(bool loseReply)
    {
        var sdk = new SyntheticApprovalSdk();
        var choice = Assert.IsType<Selection>(sdk.Select(sdk.Original, sdk.Candidates[0].Id, false));
        if (loseReply)
            Assert.Throws<TimeoutException>(() => sdk.Confirm(sdk.Original, choice, sdk.OriginalCard, Now, loseReply));
        else
            Assert.Equal(Result.Committed, sdk.Confirm(sdk.Original, choice, sdk.OriginalCard, Now));
        Assert.Equal(Result.Recovered, sdk.Confirm(sdk.Original, choice, sdk.OriginalCard, Now.AddSeconds(5)));
        var receipt = Assert.IsType<DecisionReceipt>(sdk.ReadReceipt());
        Assert.Equal(1, sdk.Writes);
        Assert.Equal(sdk.Original.Approval, receipt.Approval);
        Assert.Equal(choice.Operation, receipt.Operation);
        Assert.Equal(Now, receipt.DecidedAt);
        Assert.Equal(ApprovalDecision.Approve, receipt.Decision);
        Assert.Equal(1, sdk.RecoveryReads);
    }

    /// <summary>以合成原 F9 決定 UTC 到同 Channel 的供應商回執量測。斷言 59 與 60 秒內確認、61 秒逾期確認，缺回執或 Channel 錯配時維持結果未知。</summary>
    [Theory]
    [InlineData(59, true, false, Result.ConfirmedWithinMinute)]
    [InlineData(60, true, false, Result.ConfirmedWithinMinute)]
    [InlineData(61, true, false, Result.ConfirmedLate)]
    [InlineData(59, false, false, Result.Unknown)]
    [InlineData(59, true, true, Result.Unknown)]
    public void Register_Approved_MenuSwitchedWithin1Min(int seconds, bool hasReceipt, bool wrongChannel, Result expected)
    {
        var sdk = new SyntheticApprovalSdk();
        var choice = Assert.IsType<Selection>(sdk.Select(sdk.Original, sdk.Candidates[0].Id, false));
        Assert.Equal(Result.Committed, sdk.Confirm(sdk.Original, choice, sdk.OriginalCard, Now));
        var saved = Assert.IsType<DecisionReceipt>(sdk.ReadReceipt());
        var provider = hasReceipt
            ? new MenuReceipt(wrongChannel ? Guid.NewGuid() : saved.Channel, saved.Operation, Now.AddSeconds(seconds))
            : null;
        Assert.Equal(expected, Measure(saved, provider));
    }

    /// <summary>
    /// F4 供應商第一次確認逾時時先回結果未知，再只按原續作鍵讀回 59 秒內的同 Channel 回執；
    /// 合成傳輸注入 TimeoutException，斷言原 F9 交易只寫一次且沒有建立替代意圖。
    /// </summary>
    [Fact]
    public void Register_Approved_MenuProviderTimeout_ReconcilesSameIntentWithoutResubmittingDecision()
    {
        var sdk = new SyntheticApprovalSdk();
        var choice = Assert.IsType<Selection>(sdk.Select(sdk.Original, sdk.Candidates[0].Id, false));
        Assert.Equal(Result.Committed, sdk.Confirm(sdk.Original, choice, sdk.OriginalCard, Now));
        var original = Assert.IsType<DecisionReceipt>(sdk.ReadReceipt());

        Assert.Throws<TimeoutException>(() => ReadMenuProviderWithTimeout());
        MenuReceipt? firstRead = null;
        Assert.Equal(Result.Unknown, Measure(original, firstRead));

        var reconciled = new MenuReceipt(original.Channel, original.Operation, original.DecidedAt.AddSeconds(59));
        Assert.Equal(Result.ConfirmedWithinMinute, Measure(original, reconciled));
        Assert.Equal(1, sdk.Writes);
        Assert.Equal(original, sdk.ReadReceipt());

        static MenuReceipt? ReadMenuProviderWithTimeout() =>
            throw new TimeoutException("合成 F4 供應商確認逾時。");
    }

    /// <summary>未知、錯作業或錯 Channel 均維持待對帳，只有可信 UTC 確認能計算實際秒數。</summary>
    private static Result Measure(DecisionReceipt decision, MenuReceipt? provider)
    {
        if (provider is null || provider.Channel != decision.Channel || provider.Operation != decision.Operation ||
            provider.ConfirmedAt.Offset != TimeSpan.Zero || provider.ConfirmedAt < decision.DecidedAt)
            return Result.Unknown;
        return provider.ConfirmedAt - decision.DecidedAt <= TimeSpan.FromMinutes(1)
            ? Result.ConfirmedWithinMinute : Result.ConfirmedLate;
    }

    /// <summary>離線交易、讀回及 LINE 確認的可觀察結果。</summary>
    public enum Result
    {
        /// <summary>原案或授權不符，無決定寫入。</summary>
        Rejected,
        /// <summary>初次提交決定與原意圖。</summary>
        Committed,
        /// <summary>重送只讀回同一決定與原意圖。</summary>
        Recovered,
        /// <summary>同 Channel 供應商確認在 60 秒以內。</summary>
        ConfirmedWithinMinute,
        /// <summary>供應商確認成立，但超過 60 秒。</summary>
        ConfirmedLate,
        /// <summary>尚無同案同範圍的確認，須讀回。</summary>
        Unknown
    }

    /// <summary>本案例伺服器驗出的原案身分與列版本。</summary>
    private sealed record Authority(Guid Reviewer, Guid Church, Guid Channel, Guid Draft, Guid Approval,
        Guid Binding, int DraftRevision, bool Authorized);

    /// <summary>受限選擇保存正式 Contact 或明示新建，以及原案版次與續作識別。</summary>
    private sealed record Selection(Authority Authority, Guid? Contact, bool CreateNew, int Revision, Guid Operation);

    /// <summary>合成同交易中的決定及原換宮格意圖關聯。</summary>
    private sealed record DecisionReceipt(Guid Approval, Guid Channel, Guid Operation, ApprovalDecision Decision,
        DateTimeOffset DecidedAt);

    /// <summary>合成供應商已確認的同 Channel 作業。</summary>
    private sealed record MenuReceipt(Guid Channel, Guid Operation, DateTimeOffset ConfirmedAt);

    /// <summary>每案唯一的簡化 SDK，持有原始權威、單一選擇與唯一交易回執。</summary>
    private sealed class SyntheticApprovalSdk
    {
        private readonly object transaction = new();
        private readonly byte[] cardHash = SHA256.HashData(Convert.FromHexString(CardToken));
        private readonly Guid operation = Guid.NewGuid();
        private Selection? persistedSelection;
        private DecisionReceipt? persistedReceipt;

        /// <summary>建立原始待審案件與有界候選名冊，同名列使用不同正式識別。</summary>
        internal SyntheticApprovalSdk(int candidates = 1)
        {
            Original = new Authority(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                Guid.NewGuid(), 1, true);
            Current = Original;
            Candidates = Enumerable.Range(0, candidates).Select(_ => (Guid.NewGuid(), "同名會友")).ToArray();
        }

        internal Authority Original { get; }
        internal Authority Current { get; set; }
        internal (Guid Id, string Name)[] Candidates { get; }
        internal DateTimeOffset Expiry { get; } = Now.AddMinutes(2);
        internal int Writes { get; private set; }
        internal int RecoveryReads { get; private set; }

        /// <summary>由既有 F9 parser 處理原 Flex 核准動作。</summary>
        internal ApprovalDecisionInput OriginalCard
        {
            get
            {
                Assert.True(ApprovalPostbackParser.TryParse($"ap={Original.Approval:N}&t={CardToken}&d=approve", out var input));
                return input!;
            }
        }

        /// <summary>伺服器只保存原審核人的明確選擇。替換選擇必須增加版次。</summary>
        internal Selection? Select(Authority reviewer, Guid? contact, bool createNew)
        {
            lock (transaction)
            {
                if (reviewer != Current || reviewer != Original || !reviewer.Authorized || persistedReceipt is not null ||
                    createNew == contact.HasValue || contact.HasValue && !Candidates.Any(row => row.Id == contact.Value))
                    return null;
                return persistedSelection = new Selection(reviewer, contact, createNew,
                    (persistedSelection?.Revision ?? 0) + 1, operation);
            }
        }

        /// <summary>以原卡憑證、已保存選擇和即時權威核對後提交或恢復。讀回遺失故障發生在保存之後。</summary>
        internal Result Confirm(Authority reviewer, Selection choice, ApprovalDecisionInput input, DateTimeOffset now,
            bool loseReply = false)
        {
            lock (transaction)
            {
                if (reviewer != Current || !reviewer.Authorized || persistedSelection != choice ||
                    choice.Authority != reviewer || input.ApprovalId != reviewer.Approval ||
                    input.Decision != ApprovalDecision.Approve || input.ReasonIndex is not null ||
                    !CryptographicOperations.FixedTimeEquals(cardHash, SHA256.HashData(Convert.FromHexString(input.Token))))
                    return Result.Rejected;
                if (persistedReceipt is not null)
                {
                    RecoveryReads++;
                    return persistedReceipt.Approval == input.ApprovalId && persistedReceipt.Operation == choice.Operation &&
                        persistedReceipt.Decision == input.Decision ? Result.Recovered : Result.Rejected;
                }
                if (now >= Expiry || now.Offset != TimeSpan.Zero)
                    return Result.Rejected;
                persistedReceipt = new DecisionReceipt(reviewer.Approval, reviewer.Channel, choice.Operation, input.Decision, now);
                Writes++;
                if (loseReply)
                    throw new TimeoutException("模擬原交易已提交但回覆遺失。");
                return Result.Committed;
            }
        }

        /// <summary>交付純值原決定與換宮格意圖，不保留呼叫者或傳輸狀態。</summary>
        internal DecisionReceipt? ReadReceipt()
        {
            lock (transaction)
                return persistedReceipt;
        }
    }
}
