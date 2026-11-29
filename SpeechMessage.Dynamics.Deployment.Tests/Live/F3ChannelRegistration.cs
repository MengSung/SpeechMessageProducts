/*
檔案整體說明
目的與定位：線 A 專用 Channel 登錄的離線演算法。固定組織、別名與池設定，借既有 ChannelTokenProtector 保護憑證，不建立 SDK 連線或 LINE client。
主要功能與流程：先驗固定清單並組出可供平台 Plugin 在同一交易內建名額的 Create 列；再逐一讀正式替代鍵、核對已有列的產品／設定及憑證。整批通過才保全只含別名與 GUID 的恢復點。缺列只 Create 一次，讀回驗相同正式 GUID 與資料；可從部分成功的批次重新讀回，但不得更新、刪除或輪替既有列。
使用邊界與維護：外層持有已驗身分的獨占 SDK lease、組織鎖、日誌及 64-byte key，本檔借用一輪，不跨組織共享列或許可。同步 SDK 入場後只能待返回；取消或未知回應中止後續寫入，保留寫前 ID 供查驗。比對用的 UTF-8 buffers 立即清零，字串生命週期局限此次登錄且不入證據。
驗證方式：合成案例驗候選 payload、與別列交換仍具有效 MAC 的錯誤密文、落檔失敗後零寫入及重播的既有列；實際 D365 交易、名額及器材由另立的實機入口驗證。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using LineMessagingProcessor.Core.Security;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>建立固定的測試組織登錄清單，並提供只新增及完整讀回的共用流程。</summary>
internal static class F3ChannelRegistration
{
    private static readonly string[] MetadataFields =
    [
        "new_channelid", "new_product", "new_channeltype", "new_channelstatus", "new_capacity",
        "new_poolorder", "new_tenantrichmenuquota", "new_reservedrichmenus"
    ];

    /// <summary>已核定 Handoff 別名及操作範圍限定的秘密；不提供自動字串格式化。</summary>
    internal sealed class Input(string alias, string channelId, string token, string secret)
    {
        /// <summary>固定別名，只作核對及報告，不能當成資料庫身分。</summary>
        internal string Alias { get; } = alias;
        /// <summary>公開替代鍵，僅用於查精確 Channel 並確認組織用途。</summary>
        internal string ChannelId { get; } = channelId;
        /// <summary>當次由固定 User Secrets 讀取的存取權杖，離開命令後不保留。</summary>
        internal string Token { get; } = token;
        /// <summary>當次由固定 User Secrets 讀取的驗簽金鑰，離開命令後不保留。</summary>
        internal string Secret { get; } = secret;
    }

    /// <summary>本次提出的實體及其 Handoff 來源；不包含日誌或輸出表示。</summary>
    internal sealed class Entry(Input expected, Entity candidate)
    {
        /// <summary>操作期間用於核對密文的 Handoff 來源。</summary>
        internal Input Expected { get; } = expected;
        /// <summary>正式替代鍵下確定的產品及加密封包，只在缺列時送 Create。</summary>
        internal Entity Candidate { get; } = candidate;
    }

    /// <summary>可持久化的無秘密操作候選，只記既有或預定的 ID 及是否需要 Create。</summary>
    internal sealed record Receipt(string Alias, Guid Id, bool Create);

    /// <summary>組織決定可讀 Handoff 欄位；絕無任意別名、舊品或 association 登錄。</summary>
    internal static string[] Aliases(string organization) => organization switch
    {
        "goodshepherd20" => ["T01", "T02", "GoodShepherd2"],
        "construction" => ["GoodButler"],
        _ => throw Invalid()
    };

    /// <summary>全數資料驗過才交付候選，且只用使用者核准的公開鍵與固定的產品池容量。</summary>
    internal static IReadOnlyList<Entry> Prepare(string organization, IReadOnlyList<Input> inputs, byte[] key)
    {
        var aliases = Aliases(organization);
        if (inputs.Count != aliases.Length || key.Length != 64) throw Invalid();
        var expectedIds = new[] { "2012804957", "2012804966", "1548216924" };
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var entries = new Entry[aliases.Length];
        for (var index = 0; index < aliases.Length; index++)
        {
            var input = inputs[index];
            if (input.Alias != aliases[index] || input.ChannelId.Length is < 1 or > 20 ||
                !ids.Add(input.ChannelId) || string.IsNullOrWhiteSpace(input.Token) || string.IsNullOrWhiteSpace(input.Secret))
                throw Invalid();
            foreach (var digit in input.ChannelId)
                if (!char.IsAsciiDigit(digit)) throw Invalid();
            var shepherd = organization == "goodshepherd20";
            if (shepherd ? input.ChannelId != expectedIds[index] : Array.IndexOf(expectedIds, input.ChannelId) >= 0)
                throw Invalid();

            var registered = shepherd && index == 2;
            var choice = registered ? 100000000 : 100000001;
            var token = ChannelTokenProtector.Protect(input.Token, key);
            var secret = ChannelTokenProtector.Protect(input.Secret, key);
            if (token.Length > 4000 || secret.Length > 1000) throw Invalid();
            var row = new Entity("new_linechannel", Guid.NewGuid())
            {
                ["new_name"] = "LINE Channel " + input.ChannelId,
                ["new_channelid"] = input.ChannelId,
                ["new_product"] = shepherd ? "GoodShepherd2" : "GoodButler",
                ["new_channeltype"] = new OptionSetValue(choice),
                ["new_channelstatus"] = new OptionSetValue(choice),
                ["new_accesstokenencrypted"] = token,
                ["new_channelsecretencrypted"] = secret
            };
            if (!registered)
            {
                row["new_capacity"] = 20;
                row["new_poolorder"] = index + 1;
                row["new_tenantrichmenuquota"] = 45;
                row["new_reservedrichmenus"] = 0;
            }
            entries[index] = new Entry(input, row);
        }
        return entries;
    }

    /// <summary>
    /// 全部讀回並驗正式 ID 後先落檔；可用空 create 委派只產生計畫。一旦某筆寫入未能確認，停止本批。
    /// 呼叫者必須以正式替代鍵查詢，D365 Active key 才是跨程序唯一性來源。
    /// </summary>
    internal static IReadOnlyList<Receipt> Register(IReadOnlyList<Entry> entries, Func<Entity, Entity?> read,
        Func<Entity, Guid>? create, Action<IReadOnlyList<Receipt>> savePlan, byte[] key, CancellationToken token)
    {
        var receipts = new Receipt[entries.Count];
        var ids = new HashSet<Guid>();
        for (var index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[index];
            var current = read(entry.Candidate);
            if (current is not null) Verify(entry, current, key);
            var id = current?.Id ?? entry.Candidate.Id;
            if (id == Guid.Empty || !ids.Add(id)) throw Invalid();
            receipts[index] = new Receipt(entry.Expected.Alias, id, current is null);
        }
        token.ThrowIfCancellationRequested();
        savePlan(receipts);
        if (create is null) return receipts;
        for (var index = 0; index < receipts.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            if (!receipts[index].Create) continue;
            var entry = entries[index];
            if (create(entry.Candidate) != receipts[index].Id) throw Invalid();
            token.ThrowIfCancellationRequested();
            var current = read(entry.Candidate);
            if (current?.Id != receipts[index].Id) throw Invalid();
            Verify(entry, current, key);
        }
        return receipts;
    }

    /// <summary>只讀已驗產品與精確鍵的既有列；密文必須解出此列的兩項原值，單純有有效 MAC 仍不足。</summary>
    private static void Verify(Entry entry, Entity current, byte[] key)
    {
        if (current.LogicalName != "new_linechannel" || current.Id == Guid.Empty) throw Invalid();
        foreach (var field in MetadataFields)
        {
            if (entry.Candidate.Attributes.TryGetValue(field, out var expected) &&
                (!current.Attributes.TryGetValue(field, out var found) || !Equals(expected, found)))
                throw Invalid();
        }
        var token = current.GetAttributeValue<string>("new_accesstokenencrypted");
        var secret = current.GetAttributeValue<string>("new_channelsecretencrypted");
        if (token is null || secret is null ||
            !MatchesProtected(token, entry.Expected.Token, key) ||
            !MatchesProtected(secret, entry.Expected.Secret, key))
            throw Invalid();
    }

    /// <summary>比較解密後的兩個操作區域值；清除暫時 byte buffers，不把原值附在錯誤。</summary>
    private static bool MatchesProtected(string envelope, string expected, byte[] key)
    {
        var actual = Encoding.UTF8.GetBytes(ChannelTokenProtector.Unprotect(envelope, key));
        try
        {
            var expectedBytes = Encoding.UTF8.GetBytes(expected);
            try { return CryptographicOperations.FixedTimeEquals(actual, expectedBytes); }
            finally { CryptographicOperations.ZeroMemory(expectedBytes); }
        }
        finally { CryptographicOperations.ZeroMemory(actual); }
    }

    /// <summary>以 F8 已驗的三分鐘讀取預算讀完整發布結構。取消前後均檢查，已入場 SDK 返回後才釋放來源。</summary>
    internal static T ReadPublishedWithBudget<T>(Func<TimeSpan, CancellationToken, T> read, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var budget = TimeSpan.FromMinutes(3);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(budget);
        var result = read(budget, deadline.Token);
        deadline.Token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>固定錯誤不攜帶替代鍵、密文、明文或伺服器 payload。</summary>
    private static InvalidDataException Invalid() => new("F3 channel registration boundary is invalid.");
}
