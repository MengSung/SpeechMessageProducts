/*
檔案整體說明
目的與定位：G1-4 的離線可測 Dataverse 資料轉接，依好牧人 2.0 規劃書 §4.6.1 對 new_menuset
讀取與保存單一已驗證教會、Channel 的宮格狀態。此檔只實作資料存取，不建立宮格、呼叫 LINE 或排程 F4。
主要功能與流程：建構時固定借用的 IOrganizationService、租戶 account GUID 與 new_linechannel GUID；讀取
以兩個 lookup 條件限制候選，最多取得4097筆以保護單次操作記憶體，逐筆核對實體名稱、正式主鍵、租戶／Channel lookup、
角色字串、模板版本、欄位長度及狀態選項，並於回傳前拒絕重複主鍵及同範圍重複角色版本。保存時以
(new_tenantid, new_channelid, new_menurole, new_templateversion)，依 C-020／CR-B-001 作 Dataverse alternate-key Upsert，並保存
必要名稱、狀態及已提供的 rich menu、alias、雜湊與錯誤資料。
未提供的資料保持原值，讓重跑仍能核對先前建立的資源。呼叫端可明確要求清除上一筆錯誤。
建立工作先用四欄唯一鍵新增發起紀錄，只有確認新增才取得呼叫 LINE 建立的資格。
回覆不明須讀回同範圍紀錄。後續以原摘要與列版本綁定同一 LINE 宮格，不以 Upsert 覆寫競爭中的紀錄。
整組就緒前驗證該版本的所有角色、圖面、供應商識別與別名，再以單筆條件交易發布。
清理保留原供應商識別供重跑讀回，完整比對原組合後才用列版本改待清理或已清理。
容量初始化的組織級唯讀入口沿用本文的已發布結構驗證和資料列解碼，由外層逐筆驗證教會與名額。
信任邊界與資源生命週期：租戶與 Channel 必須由呼叫端從伺服器驗證的身分及權威組態推導，不能取自
request；本 store 僅再次確認讀回資料的兩個 lookup 與建構 scope 相符。IOrganizationService 是借用資源，
其唯一 owner 為外層 Dataverse lease／DI scope，本類不 Dispose、不快取資料、不持有 Session 或跨操作狀態。
狀態選項整數只接受完整的六態映射。測試可注入合成映射，實機入口會唯讀核對已發布 metadata 的 Active
四欄鍵和六個繁中狀態；取得的映射只供本次租約使用。實機讀寫仍須符合線 C G1-0b 讀回與測試站前置條件。
SDK 同步呼叫沒有中途取消能力，因此每次呼叫前檢查 caller token，完整等待已開始的 SDK 呼叫後才返回；
查詢完成後於發布前再檢查取消。Upsert 完成後以已確認的 SDK 回應作為成功結果，避免把已持久化寫入誤報為
取消。此離線測試不代表 G1-0b schema 實機讀回或任何 D365 寫入已完成。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>new_menuset 的一筆唯讀、脫離 SDK Entity 的狀態快照。</summary>
/// <param name="Id">Dataverse正式主鍵，供穩定列身分及重複檢查使用。</param>
/// <param name="TenantId">new_tenantid所指向的account主鍵。</param>
/// <param name="ChannelId">new_channelid所指向的new_linechannel主鍵。</param>
/// <param name="RoleCode">new_menurole的固定schema角色短碼。</param>
/// <param name="TemplateVersion">new_templateversion的版本識別。</param>
/// <param name="RichMenuId">可選new_richmenuid供應商識別。</param>
/// <param name="AliasId">可選new_aliasid供應商識別。</param>
/// <param name="ImageHash">可選new_imagehash內容雜湊。</param>
/// <param name="State">new_menustate的schema選項。</param>
/// <param name="LastError">可選new_lasterror，不得包含秘密或未驗證個資。</param>
internal sealed record D365MenuSetRecord(
    Guid Id,
    Guid TenantId,
    Guid ChannelId,
    string RoleCode,
    string TemplateVersion,
    string? RichMenuId,
    string? AliasId,
    string? ImageHash,
    D365MenuSetState State,
    string? LastError);

/// <summary>已完成 LINE 圖片及別名確認的單張候選，只攜帶發布所需的脫離資源純值。</summary>
/// <param name="RoleCode">同組唯一的權威角色。</param>
/// <param name="RichMenuId">同 Channel 的已確認 LINE 宮格識別。</param>
/// <param name="AliasId">有固定別名時由上游核對其屬於本教會，沒有別名的角色以 null 表示。</param>
/// <param name="ImageHash">與發起紀錄一致的圖片完整 SHA-256。</param>
internal sealed record D365PreparedMenu(string RoleCode, string RichMenuId, string? AliasId, string ImageHash);

/// <summary>規劃書 §4.6.1 new_menuset.new_menustate 的六種狀態語意；enum數字不是Dataverse選項值。</summary>
internal enum D365MenuSetState
{
    /// <summary>候選宮格仍在建立。</summary>
    Creating,
    /// <summary>宮格與其連結已就緒。</summary>
    Ready,
    /// <summary>新版宮格正依換版順序取代舊版。</summary>
    Swapping,
    /// <summary>宮格已標記等待清理。</summary>
    CleanupPending,
    /// <summary>宮格清理已完成。</summary>
    Cleaned,
    /// <summary>建立或換版流程失敗。</summary>
    Failed
}

/// <summary>以固定 tenant／Channel scope 存取 new_menuset；Dataverse lease 由呼叫端唯一持有。</summary>
internal sealed class D365MenuSetStore
{
    private const string EntityName = "new_menuset";
    private const string StateField = "new_menustate";
    private const int MaximumRowsPerScopedTenant = 4096;
    private const int MaximumChurchMenus = 12;
    private const int MaximumRoleLength = 16;
    private const int MaximumTemplateVersionLength = 32;
    private const int MaximumRichMenuIdLength = 100;
    private const int MaximumAliasIdLength = 32;
    private const int MaximumImageHashLength = 64;
    private const int MaximumLastErrorLength = 400;
    private readonly IOrganizationService service;
    private readonly Guid tenantId;
    private readonly Guid channelId;
    private readonly Dictionary<D365MenuSetState, int> stateValues;
    private readonly Dictionary<int, D365MenuSetState> statesByValue;

    /// <summary>
    /// 在已核對組織的借用租約內確認宮格帳可以使用。以已發布的鍵及 1028 標籤為準，
    /// 輸入的教會與 Channel 仍由呼叫端重新授權；此查詢不執行任何資料或結構寫入。
    /// </summary>
    internal static D365MenuSetStore OpenPublished(IOrganizationService service, Guid tenantId, Guid channelId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        return new D365MenuSetStore(service, tenantId, channelId, ReadPublishedStates(service, cancellationToken));
    }

    /// <summary>在已核對組織的租約內取回 Active 四欄鍵與完整狀態映射，供教會帳及容量初始化共用。</summary>
    internal static IReadOnlyDictionary<D365MenuSetState, int> ReadPublishedStates(IOrganizationService service,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        cancellationToken.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = EntityName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        });
        cancellationToken.ThrowIfCancellationRequested();
        if (response is not RetrieveEntityResponse { EntityMetadata: { LogicalName: EntityName } metadata })
            throw InvalidPublishedMetadata();

        var keys = metadata.Keys?.Where(key => key?.LogicalName == "new_ak_menuset").Take(2).ToArray();
        if (keys is not
            [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { Length: 4 } attributes }] ||
            !attributes.Order(StringComparer.Ordinal).SequenceEqual(
                ["new_channelid", "new_menurole", "new_templateversion", "new_tenantid"], StringComparer.Ordinal))
            throw InvalidPublishedMetadata();

        var fields = metadata.Attributes?.Where(field => field?.LogicalName == StateField).Take(2).ToArray();
        if (fields is not [PicklistAttributeMetadata { OptionSet.Options: { Count: 6 } options }])
            throw InvalidPublishedMetadata();

        var stateMap = new Dictionary<D365MenuSetState, int>(options.Count);
        var values = new HashSet<int>();
        foreach (var option in options)
        {
            var labels = option?.Label?.LocalizedLabels.Where(label => label?.LanguageCode == 1028).Take(2).ToArray();
            if (option?.Value is not int value || labels is not [{ Label: { } label }] || !values.Add(value) ||
                !stateMap.TryAdd(ParsePublishedState(label), value))
                throw InvalidPublishedMetadata();
        }

        return stateMap;
    }

    /// <summary>依核定繁中語意對應程式狀態，不使用 SDK 順序或指定選項整數推測。</summary>
    private static D365MenuSetState ParsePublishedState(string label) => label switch
    {
        "建立中" => D365MenuSetState.Creating,
        "已就緒" => D365MenuSetState.Ready,
        "換版中" => D365MenuSetState.Swapping,
        "待清理" => D365MenuSetState.CleanupPending,
        "已清理" => D365MenuSetState.Cleaned,
        "失敗" => D365MenuSetState.Failed,
        _ => throw InvalidPublishedMetadata()
    };

    /// <summary>固定錯誤訊息只交排程診斷，不包含組織或 SDK 回應本文。</summary>
    private static InvalidOperationException InvalidPublishedMetadata() =>
        new("The published menu set key or state metadata is invalid.");

    /// <summary>建立單一租戶及 Channel 範圍的 store，僅借用呼叫端管理的 SDK service。</summary>
    /// <param name="service">外層 lease 提供的同步 Dataverse service，本類不負責 Dispose。</param>
    /// <param name="tenantId">由伺服器權威資料驗證的 account 主鍵。</param>
    /// <param name="channelId">由伺服器部署組態及權威資料驗證的 new_linechannel 主鍵。</param>
    /// <param name="stateOptionValues">由呼叫端提供的六態metadata映射；本類會複製並拒絕缺漏、額外或重複值。</param>
    /// <exception cref="ArgumentNullException">SDK service 為 null。</exception>
    /// <exception cref="ArgumentException">租戶、Channel識別或狀態映射不符合完整唯一契約。</exception>
    internal D365MenuSetStore(IOrganizationService service, Guid tenantId, Guid channelId,
        IReadOnlyDictionary<D365MenuSetState, int> stateOptionValues)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(stateOptionValues);
        if (tenantId == Guid.Empty) throw new ArgumentException("A tenant identity is required.", nameof(tenantId));
        if (channelId == Guid.Empty) throw new ArgumentException("A Channel identity is required.", nameof(channelId));
        var expectedStates = Enum.GetValues<D365MenuSetState>();
        if (stateOptionValues.Count != expectedStates.Length ||
            expectedStates.Any(state => !stateOptionValues.ContainsKey(state)) ||
            stateOptionValues.Keys.Any(state => !Enum.IsDefined(state)) ||
            stateOptionValues.Values.Distinct().Count() != expectedStates.Length)
            throw new ArgumentException("The state option map must cover each declared state exactly once with unique values.", nameof(stateOptionValues));

        this.service = service;
        this.tenantId = tenantId;
        this.channelId = channelId;
        stateValues = new Dictionary<D365MenuSetState, int>(stateOptionValues);
        statesByValue = stateValues.ToDictionary(pair => pair.Value, pair => pair.Key);
    }

    /// <summary>讀取固定教會與 Channel 的完整宮格候選，完成所有穩定識別及欄位驗證才回傳。</summary>
    /// <param name="cancellationToken">呼叫端取消訊號；SDK同步讀取開始後會等待其返回再處理取消。</param>
    /// <returns>每筆以 Dataverse 主鍵區分的唯讀快照，不暴露 SDK Entity 或可變集合。</returns>
    /// <exception cref="OperationCanceledException">呼叫前或 SDK 讀取完成、發布快照前已取消。</exception>
    /// <exception cref="InvalidOperationException">結果超量、scope 不符、欄位無效或穩定主鍵重複。</exception>
    internal IReadOnlyList<D365MenuSetRecord> ReadAll(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression(EntityName)
        {
            ColumnSet = new ColumnSet(
                "new_name", "new_tenantid", "new_channelid", "new_menurole", "new_templateversion",
                "new_richmenuid", "new_aliasid", "new_imagehash", "new_menustate", "new_lasterror"),
            TopCount = MaximumRowsPerScopedTenant + 1
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelId);

        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumRowsPerScopedTenant)
            throw new InvalidOperationException("The menu set result exceeds the bounded tenant read capacity.");

        var identities = new HashSet<Guid>();
        var alternateIdentities = new HashSet<(string Role, string Version)>();
        var candidate = new List<D365MenuSetRecord>(rows.Entities.Count);
        foreach (var row in rows.Entities)
        {
            if (row is null || row.LogicalName != EntityName || row.Id == Guid.Empty || !identities.Add(row.Id))
                throw new InvalidOperationException("The menu set stable identity is invalid or duplicated.");
            var record = Map(row);
            // Map 已核對固定租戶與 Channel，集合內剩下的替代鍵維度為角色與版本。
            if (!alternateIdentities.Add((record.RoleCode, record.TemplateVersion.ToUpperInvariant())))
                throw new InvalidOperationException("The menu set alternate identity is duplicated.");
            candidate.Add(record);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return candidate.AsReadOnly();
    }

    /// <summary>依 C-020 四欄替代鍵原子保存一筆宮格狀態，重試保留未指定的供應商資料。</summary>
    /// <param name="roleCode">規劃書定義的固定教會角色短碼，不接受 Channel 共用宮格角色。</param>
    /// <param name="templateVersion">模板版本，最多 32 字元，亦是 alternate key 的一部分。</param>
    /// <param name="state">要保存的 new_menustate 狀態；整數由建構時注入的映射提供。</param>
    /// <param name="richMenuId">LINE Rich Menu 識別，為 null 時保留原值，最多 100 字元。</param>
    /// <param name="aliasId">LINE alias 識別，為 null 時保留原值，最多 32 字元。</param>
    /// <param name="imageHash">合成圖片雜湊，為 null 時保留原值，最多 64 字元。</param>
    /// <param name="lastError">受限的最後錯誤說明，為 null 時預設保留，最多 400 字元，不應含秘密或個資。</param>
    /// <param name="cancellationToken">caller token；已開始同步 Upsert 後等待 SDK 結果，不丟棄仍執行的工作。</param>
    /// <param name="clearLastError">確定舊錯誤已解除時可明確清除，與非空錯誤文字互斥。</param>
    /// <returns>Dataverse 回覆的穩定實體主鍵。</returns>
    /// <exception cref="ArgumentException">角色、版本或可選欄位不符合 schema 範圍。</exception>
    /// <exception cref="ArgumentOutOfRangeException">狀態不屬於已宣告選項。</exception>
    /// <exception cref="OperationCanceledException">SDK 呼叫開始前已取消。</exception>
    /// <exception cref="InvalidOperationException">SDK 沒有回傳有效的 new_menuset 穩定識別。</exception>
    internal Guid Upsert(string roleCode, string templateVersion, D365MenuSetState state,
        string? richMenuId, string? aliasId, string? imageHash, string? lastError,
        CancellationToken cancellationToken, bool clearLastError = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (clearLastError && lastError is not null)
            throw new ArgumentException("Cannot set and clear the menu set error together.", nameof(lastError));
        ValidateRoleCode(roleCode);
        ValidateText(templateVersion, MaximumTemplateVersionLength, nameof(templateVersion), allowNull: false);
        ValidateText(richMenuId, MaximumRichMenuIdLength, nameof(richMenuId), allowNull: true);
        ValidateText(aliasId, MaximumAliasIdLength, nameof(aliasId), allowNull: true);
        ValidateText(imageHash, MaximumImageHashLength, nameof(imageHash), allowNull: true);
        ValidateText(lastError, MaximumLastErrorLength, nameof(lastError), allowNull: true);
        var stateValue = GetStateValue(state);

        var row = new Entity(EntityName)
        {
            KeyAttributes =
            {
                ["new_tenantid"] = new EntityReference("account", tenantId),
                ["new_channelid"] = new EntityReference("new_linechannel", channelId),
                ["new_menurole"] = roleCode,
                ["new_templateversion"] = templateVersion
            }
        };
        row["new_name"] = BuildName(roleCode, templateVersion);
        row["new_tenantid"] = new EntityReference("account", tenantId);
        row["new_channelid"] = new EntityReference("new_linechannel", channelId);
        row["new_menurole"] = roleCode;
        row["new_templateversion"] = templateVersion;
        row["new_menustate"] = new OptionSetValue(stateValue);
        SetOptional(row, "new_richmenuid", richMenuId);
        SetOptional(row, "new_aliasid", aliasId);
        SetOptional(row, "new_imagehash", imageHash);
        if (clearLastError || lastError is not null)
            row["new_lasterror"] = lastError;

        cancellationToken.ThrowIfCancellationRequested();
        if (service.Execute(new UpsertRequest { Target = row }) is not UpsertResponse response ||
            response.Target is null || response.Target.LogicalName != EntityName || response.Target.Id == Guid.Empty)
            throw new InvalidOperationException("Dataverse did not return a stable menu set identity.");
        return response.Target.Id;
    }

    /// <summary>以四欄唯一鍵新增發起紀錄。只有確認新增，這次工作才可呼叫 LINE 建立。</summary>
    /// <param name="roleCode">已驗權威候選的固定角色碼。</param>
    /// <param name="templateVersion">已驗權威候選的持久版本，重跑沿用。</param>
    /// <param name="imageHash">該張已備妥圖片的完整小寫 SHA-256。</param>
    /// <param name="ct">借用請求的取消訊號，已開始的同步 SDK 寫入會等待返回。</param>
    /// <returns>已確認新增的正式宮格帳主鍵。衝突或結果未知保留原始錯誤，由外層依同一鍵讀回。</returns>
    internal Guid RecordCreateAttempt(string roleCode, string templateVersion, string imageHash, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateRoleCode(roleCode);
        ValidateText(templateVersion, MaximumTemplateVersionLength, nameof(templateVersion), allowNull: false);
        ValidateImageHash(imageHash);
        var target = new Entity(EntityName)
        {
            ["new_name"] = BuildName(roleCode, templateVersion),
            ["new_tenantid"] = new EntityReference("account", tenantId),
            ["new_channelid"] = new EntityReference("new_linechannel", channelId),
            ["new_menurole"] = roleCode,
            ["new_templateversion"] = templateVersion,
            [StateField] = new OptionSetValue(GetStateValue(D365MenuSetState.Creating)),
            ["new_imagehash"] = imageHash
        };

        ct.ThrowIfCancellationRequested();
        if (service.Execute(new CreateRequest { Target = target }) is not CreateResponse response ||
            response.id == Guid.Empty)
            throw new InvalidOperationException("Dataverse did not confirm the menu create attempt.");
        return response.id;
    }

    /// <summary>依四欄鍵讀回原發起純值。只有已確認的完整空集合才代表查無紀錄。</summary>
    /// <param name="roleCode">已驗權威候選的固定角色碼。</param>
    /// <param name="templateVersion">原作業沿用的持久版本。</param>
    /// <param name="ct">讀取前後均檢查取消，在同步 SDK 返回前保留租約。</param>
    /// <returns>既有發起列，或已確認不存在時的空值。</returns>
    internal D365MenuSetRecord? ReadCreateAttempt(string roleCode, string templateVersion, CancellationToken ct) =>
        ReadExact(roleCode, templateVersion, ct)?.Record;

    /// <summary>讀回已發起紀錄並以原列版本安裝 LINE 正式識別。已綁定同識別的重送直接確認。</summary>
    /// <param name="roleCode">已驗權威候選的固定角色碼。</param>
    /// <param name="templateVersion">發起時的持久版本。</param>
    /// <param name="imageHash">發起時持久化的圖片完整小寫 SHA-256。</param>
    /// <param name="richMenuId">上游已核對屬於同候選與 Channel 的 LINE 正式識別。</param>
    /// <param name="ct">查詢與更新之間檢查取消，已送出的 SDK 同步更新須等待確認。</param>
    internal void BindCreatedMenu(string roleCode, string templateVersion, string imageHash, string richMenuId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateImageHash(imageHash);
        ValidateRichMenuId(richMenuId);

        var (record, rowVersion) = ReadExact(roleCode, templateVersion, ct) ??
            throw new InvalidOperationException("The menu create attempt could not be read back.");
        if (record.ImageHash != imageHash || record.State is not (D365MenuSetState.Creating or D365MenuSetState.Ready))
            throw new InvalidOperationException("The menu create attempt is outside the expected state or content.");
        if (record.RichMenuId == richMenuId)
            return;
        if (record.RichMenuId is not null || record.State != D365MenuSetState.Creating)
            throw new InvalidOperationException("The menu create attempt cannot be bound to another provider identity.");

        var target = new Entity(EntityName, record.Id) { RowVersion = RequireRowVersion(rowVersion), ["new_richmenuid"] = richMenuId };
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches })
            is not UpdateResponse)
            throw new InvalidOperationException("Dataverse did not confirm the menu identity update.");
    }

    /// <summary>驗證同一教會與 Channel 的完整已備組合，再以原列版本在一筆交易切成就緒。</summary>
    /// <param name="templateVersion">這次候選的唯一持久版本。</param>
    /// <param name="prepared">上游已確認 LINE 圖面及別名的完整候選，最多十二張。</param>
    /// <param name="ct">查詢或交易前檢查取消，已送出的同步交易由同一租約等候確認。</param>
    internal void PublishPreparedVersion(string templateVersion, IReadOnlyList<D365PreparedMenu> prepared,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(prepared);
        ValidateText(templateVersion, MaximumTemplateVersionLength, nameof(templateVersion), allowNull: false);
        if (prepared.Count is 0 or > MaximumChurchMenus)
            throw new ArgumentException("The prepared menu group size is invalid.", nameof(prepared));

        var expected = new Dictionary<string, D365PreparedMenu>(prepared.Count, StringComparer.Ordinal);
        var menuIds = new HashSet<string>(StringComparer.Ordinal);
        var aliasIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in prepared)
        {
            ArgumentNullException.ThrowIfNull(item);
            ValidateRoleCode(item.RoleCode);
            ValidateImageHash(item.ImageHash);
            ValidateRichMenuId(item.RichMenuId);
            ValidateText(item.AliasId, MaximumAliasIdLength, nameof(prepared), allowNull: true);
            if (!expected.TryAdd(item.RoleCode, item) || !menuIds.Add(item.RichMenuId) ||
                (item.AliasId is { } alias && (!alias.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_') ||
                !aliasIds.Add(alias))))
                throw new ArgumentException("The prepared menu group has invalid or duplicate identities.", nameof(prepared));
        }

        var query = VersionQuery(templateVersion, MaximumChurchMenus + 1);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != expected.Count)
            throw new InvalidOperationException("The prepared menu group could not be read back in full.");

        var updates = new OrganizationRequestCollection();
        var rowIds = new HashSet<Guid>();
        foreach (var row in rows.Entities)
        {
            if (row is null || row.LogicalName != EntityName || row.Id == Guid.Empty || !rowIds.Add(row.Id))
                throw new InvalidOperationException("The prepared menu group has invalid or duplicate rows.");
            var record = Map(row);
            if (record.TemplateVersion != templateVersion || !expected.Remove(record.RoleCode, out var item) ||
                record.RichMenuId != item.RichMenuId || record.ImageHash != item.ImageHash)
                throw new InvalidOperationException("The prepared menu group does not match the confirmed provider resources.");

            if (record.State == D365MenuSetState.Ready && record.AliasId == item.AliasId)
                continue;
            if (record.State != D365MenuSetState.Creating || record.AliasId is not null)
                throw new InvalidOperationException("The menu group is not ready for publication.");

            var target = new Entity(EntityName, record.Id)
            {
                RowVersion = RequireRowVersion(row.RowVersion),
                [StateField] = new OptionSetValue(GetStateValue(D365MenuSetState.Ready))
            };
            SetOptional(target, "new_aliasid", item.AliasId);
            updates.Add(new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }

        if (updates.Count == 0)
            return;
        if (updates.Count != rows.Entities.Count)
            throw new InvalidOperationException("The menu group is partly published.");

        ct.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest { Requests = updates, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw new InvalidOperationException("Dataverse did not confirm the complete menu group publication.");
    }

    /// <summary>讀取單一作業版本的完整快照，讓外層清理流程能核對原組合與 LINE 引用。</summary>
    internal IReadOnlyList<D365MenuSetRecord> ReadOperationVersion(string templateVersion, CancellationToken ct) =>
        Array.AsReadOnly(ReadVersionRows(templateVersion, ct).Select(item => item.Record).ToArray());

    /// <summary>原子轉換清理狀態。以同一作業快照比對正式資料及當次列版本，並接受已確認的同狀態重送。</summary>
    internal void TransitionCleanup(string templateVersion, IReadOnlyList<D365MenuSetRecord> expected,
        D365MenuSetState destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.Count is 0 or > MaximumChurchMenus)
            throw new ArgumentException("The cleanup group size is invalid.", nameof(expected));
        if (destination is not (D365MenuSetState.CleanupPending or D365MenuSetState.Cleaned))
            throw new ArgumentOutOfRangeException(nameof(destination));

        var expectedById = new Dictionary<Guid, D365MenuSetRecord>(expected.Count);
        foreach (var record in expected)
            if (record is null || !expectedById.TryAdd(record.Id, record))
                throw CleanupConflict();

        var actual = ReadVersionRows(templateVersion, ct);
        if (actual.Count != expectedById.Count)
            throw CleanupConflict();
        var updates = new OrganizationRequestCollection();
        foreach (var (record, rowVersion) in actual)
        {
            if (!expectedById.Remove(record.Id, out var original) || original with { State = record.State } != record)
                throw CleanupConflict();
            if (record.State == destination)
                continue;
            var allowedSource = destination == D365MenuSetState.CleanupPending
                ? record.State is D365MenuSetState.Ready or D365MenuSetState.Swapping
                : record.State == D365MenuSetState.CleanupPending;
            if (!allowedSource)
                throw CleanupConflict();
            var target = new Entity(EntityName, record.Id)
            {
                RowVersion = RequireRowVersion(rowVersion),
                [StateField] = new OptionSetValue(GetStateValue(destination)),
            };
            updates.Add(new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }

        if (updates.Count == 0)
            return;
        if (updates.Count != actual.Count)
            throw CleanupConflict();

        ct.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest { Requests = updates, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw CleanupConflict();
    }

    /// <summary>讀取有界版本，核對資料列、角色及範圍。將列版本放在當次操作候選，不交付 SDK 物件。</summary>
    private List<(D365MenuSetRecord Record, string? RowVersion)> ReadVersionRows(string templateVersion, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateText(templateVersion, MaximumTemplateVersionLength, nameof(templateVersion), allowNull: false);
        var rows = service.RetrieveMultiple(VersionQuery(templateVersion, MaximumChurchMenus + 1));
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumChurchMenus)
            throw CleanupConflict();

        var candidate = new List<(D365MenuSetRecord, string?)>(rows.Entities.Count);
        var ids = new HashSet<Guid>();
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Entities)
        {
            if (row is null || row.LogicalName != EntityName || row.Id == Guid.Empty || !ids.Add(row.Id))
                throw CleanupConflict();
            var record = Map(row);
            if (record.TemplateVersion != templateVersion || !roles.Add(record.RoleCode))
                throw CleanupConflict();
            candidate.Add((record, row.RowVersion));
        }
        return candidate;
    }

    /// <summary>以固定診斷拒絕資料漂移，不暴露任何會友或外部識別資料。</summary>
    private static InvalidOperationException CleanupConflict() => new("The original church menu cleanup group could not be confirmed.");

    /// <summary>以四欄鍵讀取單一資料列，核對完整範圍後只回傳資料快照與併發版本。</summary>
    private (D365MenuSetRecord Record, string? RowVersion)? ReadExact(string roleCode, string templateVersion,
        CancellationToken ct)
    {
        ValidateRoleCode(roleCode);
        ValidateText(templateVersion, MaximumTemplateVersionLength, nameof(templateVersion), allowNull: false);
        var query = VersionQuery(templateVersion, 2, roleCode);

        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is { MoreRecords: false, Entities.Count: 0 })
            return null;
        if (rows is not { MoreRecords: false, Entities: [{ LogicalName: EntityName } row] } || row.Id == Guid.Empty)
            throw new InvalidOperationException("A unique menu create attempt could not be read back.");
        var record = Map(row);
        if (record.RoleCode != roleCode || record.TemplateVersion != templateVersion)
            throw new InvalidOperationException("The menu create attempt is outside the expected role or version.");
        return (record, row.RowVersion);
    }

    /// <summary>組合有界版本查詢，明確投影併發欄位並限制教會及 Channel 的查詢邊界。</summary>
    private QueryExpression VersionQuery(string templateVersion, int limit, string? roleCode = null)
    {
        var query = new QueryExpression(EntityName)
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_channelid", "new_menurole", "new_templateversion",
                "new_richmenuid", "new_aliasid", "new_imagehash", StateField, "new_lasterror", "versionnumber"),
            TopCount = limit
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelId);
        if (roleCode is not null)
            query.Criteria.AddCondition("new_menurole", ConditionOperator.Equal, roleCode);
        query.Criteria.AddCondition("new_templateversion", ConditionOperator.Equal, templateVersion);
        return query;
    }

    /// <summary>更新只使用當次讀回的有效 Dataverse 版本，避免不含併發條件的寫入。</summary>
    private static string RequireRowVersion(string? rowVersion) =>
        rowVersion is { Length: >= 1 and <= 20 } && rowVersion[0] != '0' && rowVersion.All(char.IsAsciiDigit)
            ? rowVersion
            : throw new InvalidOperationException("The menu set row version is missing or invalid.");

    /// <summary>供應商識別須屬固定 LINE 形狀並限制長度，與已驗證的同 Channel 資源逐字比對。</summary>
    private static void ValidateRichMenuId(string richMenuId)
    {
        const string prefix = "richmenu-";
        if (richMenuId is null || richMenuId.Length <= prefix.Length || richMenuId.Length > MaximumRichMenuIdLength ||
            !richMenuId.StartsWith(prefix, StringComparison.Ordinal) ||
            !richMenuId.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'))
            throw new ArgumentException("The LINE menu identity is invalid.", nameof(richMenuId));
    }

    /// <summary>發起或綁定都只能使用完整、固定形狀且可逐字比較的圖片摘要。</summary>
    private static void ValidateImageHash(string imageHash)
    {
        if (imageHash is not { Length: MaximumImageHashLength } ||
            !imageHash.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new ArgumentException("The menu image SHA-256 is invalid.", nameof(imageHash));
    }

    /// <summary>將已查詢資料列驗證為呼叫端scope內的脫離SDK快照。</summary>
    /// <param name="row">RetrieveMultiple 傳回的 SDK entity。</param>
    /// <returns>不引用輸入 Entity 的不可變宮格狀態。</returns>
    /// <exception cref="InvalidOperationException">必要值缺漏、型別錯誤、scope 不符或欄位超出 schema。</exception>
    private D365MenuSetRecord Map(Entity row)
        => ReadRecord(row, tenantId, channelId, statesByValue);

    /// <summary>解碼已核對正式主鍵的權威列，重驗指定教會及 Channel 查閱。只產生不持有 SDK 的純值。</summary>
    internal static D365MenuSetRecord ReadRecord(Entity row, Guid tenantId, Guid channelId,
        IReadOnlyDictionary<int, D365MenuSetState> statesByValue)
    {
        RequireNonEmptyString(row, "new_name");
        var tenant = RequireLookup(row, "new_tenantid", "account");
        var channel = RequireLookup(row, "new_channelid", "new_linechannel");
        if (tenant != tenantId || channel != channelId)
            throw new InvalidOperationException("The menu set row is outside the validated tenant and Channel scope.");

        var roleText = RequireString(row, "new_menurole", MaximumRoleLength);
        var roleCode = ParseRole(roleText);
        var templateVersion = RequireString(row, "new_templateversion", MaximumTemplateVersionLength);
        if (!row.Attributes.TryGetValue("new_menustate", out var rawState) || rawState is not OptionSetValue option)
            throw new InvalidOperationException("The menu set state is missing or has the wrong type.");
        if (!statesByValue.TryGetValue(option.Value, out var state))
            throw new InvalidOperationException("The menu set state is not a declared schema option.");
        var richMenuId = OptionalString(row, "new_richmenuid", MaximumRichMenuIdLength);
        var aliasId = OptionalString(row, "new_aliasid", MaximumAliasIdLength);
        var imageHash = OptionalString(row, "new_imagehash", MaximumImageHashLength);
        var lastError = OptionalString(row, "new_lasterror", MaximumLastErrorLength);
        return new D365MenuSetRecord(row.Id, tenant, channel, roleCode, templateVersion,
            richMenuId, aliasId, imageHash, state, lastError);
    }

    /// <summary>驗證呼叫端提供的new_menurole固定短碼，拒絕Channel共用宮格角色。</summary>
    /// <param name="value">new_menurole欄位值。</param>
    /// <exception cref="ArgumentException">角色不是規劃書定義的九種教會角色。</exception>
    private static void ValidateRoleCode(string value)
    {
        if (value is not ("①" or "②" or "③" or "④" or "⑤" or "⑥" or "⑦" or "⑤T" or "⑦T"))
            throw new ArgumentException("Only declared tenant menu roles can be persisted.", nameof(value));
    }

    /// <summary>解析欄位中的固定角色短碼，不依顯示名稱或集合位置推測。</summary>
    /// <param name="value">new_menurole 原值。</param>
    /// <returns>new_menurole schema定義的canonical字串。</returns>
    /// <exception cref="InvalidOperationException">代碼未知或不是教會宮格角色。</exception>
    private static string ParseRole(string value) => value switch
    {
        "①" => "①",
        "②" => "②",
        "③" => "③",
        "④" => "④",
        "⑤" => "⑤",
        "⑥" => "⑥",
        "⑦" => "⑦",
        "⑤T" => "⑤T",
        "⑦T" => "⑦T",
        _ => throw new InvalidOperationException("The persisted menu role is not a declared tenant role.")
    };

    /// <summary>要求指定 lookup 指向 schema 規定實體且具有非空主鍵。</summary>
    /// <param name="row">待驗證資料列。</param>
    /// <param name="attribute">lookup 欄位邏輯名稱。</param>
    /// <param name="target">lookup 目標實體邏輯名稱。</param>
    /// <returns>lookup 目標主鍵。</returns>
    /// <exception cref="InvalidOperationException">欄位缺漏、型別錯誤或 lookup 參照無效。</exception>
    private static Guid RequireLookup(Entity row, string attribute, string target)
    {
        if (!row.Attributes.TryGetValue(attribute, out var raw) || raw is not EntityReference reference ||
            reference.LogicalName != target || reference.Id == Guid.Empty || reference.KeyAttributes.Count != 0)
            throw new InvalidOperationException("The menu set lookup is invalid.");
        return reference.Id;
    }

    /// <summary>取得必填字串並確認其長度。</summary>
    /// <param name="row">待驗證資料列。</param>
    /// <param name="attribute">欄位邏輯名稱。</param>
    /// <param name="maximumLength">schema 欄位最大長度。</param>
    /// <returns>原始字串，不作截斷或正規化。</returns>
    /// <exception cref="InvalidOperationException">欄位缺漏、空白、型別錯誤或超長。</exception>
    private static string RequireString(Entity row, string attribute, int maximumLength)
    {
        if (!row.Attributes.TryGetValue(attribute, out var raw) || raw is not string value ||
            string.IsNullOrWhiteSpace(value) || value.Length > maximumLength || value.Any(char.IsControl))
            throw new InvalidOperationException("A required menu set string is invalid.");
        return value;
    }

    /// <summary>要求主名稱欄位存在且為非空白字串，不依未宣告長度限制截斷資料。</summary>
    /// <param name="row">待驗證資料列。</param>
    /// <param name="attribute">必要primary name欄位。</param>
    /// <exception cref="InvalidOperationException">欄位缺漏、型別錯誤、空白或含控制字元。</exception>
    private static void RequireNonEmptyString(Entity row, string attribute)
    {
        if (!row.Attributes.TryGetValue(attribute, out var raw) || raw is not string value ||
            string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            throw new InvalidOperationException("The menu set primary name is invalid.");
    }

    /// <summary>取得可空 schema 字串，並拒絕非字串值及超長內容。</summary>
    /// <param name="row">待驗證資料列。</param>
    /// <param name="attribute">欄位邏輯名稱。</param>
    /// <param name="maximumLength">schema 欄位最大長度。</param>
    /// <returns>原始欄位值或 null。</returns>
    /// <exception cref="InvalidOperationException">存在的值不是字串、超長或含控制字元。</exception>
    private static string? OptionalString(Entity row, string attribute, int maximumLength)
    {
        if (!row.Attributes.TryGetValue(attribute, out var raw)) return null;
        if (raw is null) return null;
        if (raw is not string value || value.Length > maximumLength || value.Any(char.IsControl))
            throw new InvalidOperationException("An optional menu set string is invalid.");
        return value;
    }

    /// <summary>驗證輸入字串符合 schema 長度與可空性，不截斷資料。</summary>
    /// <param name="value">待保存字串。</param>
    /// <param name="maximumLength">schema 欄位最大長度。</param>
    /// <param name="parameterName">呼叫端參數名稱。</param>
    /// <param name="allowNull">該欄位是否可省略。</param>
    /// <exception cref="ArgumentException">必填值空白、超長或含控制字元。</exception>
    private static void ValidateText(string? value, int maximumLength, string parameterName, bool allowNull)
    {
        if (value is null && allowNull) return;
        if (string.IsNullOrWhiteSpace(value) || value!.Length > maximumLength || value.Any(char.IsControl))
            throw new ArgumentException("The menu set value is outside its schema constraint.", parameterName);
    }

    /// <summary>依建構時複製的metadata映射取得狀態整數，不猜測或派生Dataverse選項值。</summary>
    /// <param name="state">讀取或寫入的狀態。</param>
    /// <returns>呼叫端提供且通過完整性驗證的Dataverse選項整數。</returns>
    /// <exception cref="ArgumentOutOfRangeException">呼叫端要求未宣告的狀態。</exception>
    private int GetStateValue(D365MenuSetState state)
    {
        if (!stateValues.TryGetValue(state, out var value))
            throw new ArgumentOutOfRangeException(nameof(state));
        return value;
    }

    /// <summary>以必要租戶、角色及模板版本組成合法且不含個資的 primary name。</summary>
    /// <param name="roleCode">schema canonical 角色碼。</param>
    /// <param name="templateVersion">已通過32字元 schema 長度驗證的版本。</param>
    /// <returns>可重現名稱，不作資料列穩定身分或 alternate key。</returns>
    private string BuildName(string roleCode, string templateVersion) =>
        tenantId.ToString("N") + "-" + roleCode + "-" + templateVersion;

    /// <summary>只送出已有值的選填欄位，狀態更新及重跑時保留先前確認的供應商資料。</summary>
    /// <param name="row">本次操作自行建立且尚未發布的 SDK entity。</param>
    /// <param name="attribute">schema 欄位邏輯名稱。</param>
    /// <param name="value">已驗證欄位值。</param>
    private static void SetOptional(Entity row, string attribute, string? value)
    {
        if (value is not null)
            row[attribute] = value;
    }
}
