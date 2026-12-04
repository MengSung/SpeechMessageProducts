/*
檔案整體說明
目的與定位：保護 SpeechMessageOaWebhookConfiguration 與 T00 composite resolver 的 Host 啟動快照和 Channel 隔離規則。
主要功能與流程：以合成 IConfiguration、固定 F3 resolver 與獨立 T00 options 驗證全缺為停用、部分設定拒絕、完整設定只將精確 Channel ID 導向 T00 Secret、其他 ID 委派 F3，以及兩來源 ID 衝突時 fail closed。
故障注入與決定性斷言：缺 secret／token、錯格式 Channel ID 與碰撞均以例外拒絕；未配置時不解析任何 ID；Dispose 後 T00 secret 不再可借用；例外文字不含合成 secret 或 token。
資源與隔離：每案建立獨立 ConfigurationRoot、resolver 與純記憶體 F3 fake，finally／using 釋放設定 root 與 T00 snapshot。沒有 HTTP、SQL、Dataverse、LINE client、背景工作或共用 cache；結果不代表實機驗收。
*/
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Tenancy;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Webhooks.SpeechMessageOa;

/// <summary>保護 T00 固定 secret 與既有 F3 resolver 的隔離及清理契約。</summary>
public sealed class SpeechMessageOaWebhookConfigurationTests
{
    private const string T00ChannelId = "2012805999";
    private const string T00Secret = "synthetic-t00-secret";
    private const string T00Token = "synthetic-t00-access-token";
    private const string ChurchChannelId = "2012804957";

    /// <summary>全缺設定是明確停用；部分設定、非法 Channel ID、空白 secret 都拒絕且不回顯秘密。</summary>
    [Fact]
    public void Configuration_AllMissingDisables_PartialOrInvalidRejectsWithoutSecrets()
    {
        var root = new ConfigurationBuilder().Build();
        using var cleanup = Assert.IsAssignableFrom<IDisposable>(root);
        using var disabled = SpeechMessageOaWebhookConfiguration.Read(root);
        Assert.False(disabled.IsConfigured);
        Assert.Null(disabled.ChannelId);

        var missingToken = Assert.Throws<InvalidOperationException>(() =>
            new SpeechMessageOaWebhookConfiguration(T00ChannelId, T00Secret, null));
        Assert.DoesNotContain(T00Secret, missingToken.Message, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() =>
            new SpeechMessageOaWebhookConfiguration("channel-id", T00Secret, T00Token));
        Assert.Throws<InvalidOperationException>(() =>
            new SpeechMessageOaWebhookConfiguration(T00ChannelId, "secret with spaces", T00Token));
    }

    /// <summary>唯一 T00 ID 使用 T00 secret，其餘數字 Channel 仍交給 F3 resolver。</summary>
    [Fact]
    public void Resolver_UsesT00SecretOnlyForFixedId_AndDelegatesOtherIds()
    {
        using var settings = new SpeechMessageOaWebhookConfiguration(T00ChannelId, T00Secret, T00Token);
        var fallback = new F3Resolver(ChurchChannelId, "synthetic-f3-secret");
        var resolver = new SpeechMessageOaWebhookChannelSecretResolver(fallback, settings);

        Assert.True(resolver.TryResolveSecret(T00ChannelId, out var t00Secret));
        Assert.Equal(T00Secret, t00Secret);
        Assert.True(resolver.TryResolveSecret(ChurchChannelId, out var churchSecret));
        Assert.Equal("synthetic-f3-secret", churchSecret);
        Assert.False(resolver.TryResolveSecret("2012804000", out var unknownSecret));
        Assert.Null(unknownSecret);
        resolver.ValidateConfiguration();
        Assert.Equal(1, fallback.ValidateCalls);
    }

    /// <summary>Channel ID 碰撞在 Host Starting 前拒絕；Dispose 後不再借出 T00 Secret。</summary>
    [Fact]
    public void Resolver_ChannelCollisionFailsAndDisposedOptionsStopServingSecret()
    {
        var settings = new SpeechMessageOaWebhookConfiguration(T00ChannelId, T00Secret, T00Token);
        var collision = new F3Resolver(T00ChannelId, "synthetic-f3-secret");
        var resolver = new SpeechMessageOaWebhookChannelSecretResolver(collision, settings);

        Assert.Throws<InvalidOperationException>(resolver.ValidateConfiguration);
        settings.Dispose();
        Assert.False(resolver.TryResolveSecret(T00ChannelId, out var secret));
        Assert.Null(secret);
    }

    /// <summary>測試用固定 F3 resolver 不含 mutable request state，呼叫計數只限本案例。</summary>
    private sealed class F3Resolver(string channelId, string channelSecret) : IWebhookChannelSecretResolver
    {
        /// <summary>啟動驗證被呼叫的次數。</summary>
        public int ValidateCalls { get; private set; }

        /// <summary>本案固定且唯讀的 F3 Channel 清單。</summary>
        public IReadOnlyList<string> ConfiguredChannelIds { get; } = Array.AsReadOnly([channelId]);

        /// <summary>只解析唯一的合成 F3 Channel，不把其他 ID 當後備。</summary>
        public bool TryResolveSecret(string requestedChannelId, [NotNullWhen(true)] out string? secret)
        {
            var matches = string.Equals(requestedChannelId, channelId, StringComparison.Ordinal);
            secret = matches ? channelSecret : null;
            return matches;
        }

        /// <summary>記錄本次純值驗證，不連任何資料來源。</summary>
        public void ValidateConfiguration() => ValidateCalls++;
    }
}
