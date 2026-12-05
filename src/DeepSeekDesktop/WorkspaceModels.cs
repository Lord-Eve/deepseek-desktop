using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using DeepSeekDesktop.Core;

namespace DeepSeekDesktop;

public sealed record ProviderChannelItem(string Provider, string Name, int EnabledCount, bool IsActive)
{
    public Visibility ActiveDotVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public override string ToString() => Name;
}

public static class AccountDisplay
{
    public static Dictionary<string, string> SessionQuotas { get; } = new(StringComparer.Ordinal);
    public static int CurrentHourlyQuota { get; set; } = 10;

    public static string SafeMetadata(Account account) => account.Provider switch
    {
        Providers.DeepAi => account.AccessToken.Length >= 16
            ? (account.Login.Length > 0 ? $"{MaskIdentity(account.Login)} · Api-Key 已保存" : "Api-Key 已加密保存")
            : "尚未配置 Api-Key",
        Providers.CodeBuddy or Providers.WorkBuddy => account.RefreshToken.Length >= 16
            ? $"{(account.BuddyDomain.Length > 0 ? account.BuddyDomain : "官方网页")} · OAuth 已授权"
            : "尚未完成浏览器授权",
        Providers.Grok => account.RefreshToken.Length >= 16 ? "auth.x.ai · OAuth 已授权" : "尚未登录 Grok",
        Providers.Qingyan => account.RefreshToken.Length >= 16 ? "refresh_token 已加密保存" : "尚未填写登录态",
        _ => account.Login.Length > 0 ? $"{MaskIdentity(account.Login)} · 独立 device_id" : "尚未填写登录信息"
    };

    public static string QuotaLabel(Account account, int hourlyQuota)
    {
        if (SessionQuotas.TryGetValue(account.Id, out var cached) && cached.Length > 0)
            return cached;
        return account.Provider switch
        {
            Providers.DeepAi => "Theos 按需查询",
            Providers.CodeBuddy or Providers.WorkBuddy => "积分按需查询",
            Providers.Grok => "官方订阅额度",
            _ => $"上限 {hourlyQuota} 次/时"
        };
    }

    private static string MaskIdentity(string raw)
    {
        string text = raw.Trim();
        if (text.Length <= 4) return text;
        int at = text.IndexOf('@');
        if (at > 2) return text[..2] + "•••" + text[at..];
        if (text.Length == 11) return text[..3] + "••••" + text[7..];
        return text[..Math.Min(3, text.Length)] + "•••";
    }
}

public sealed class AccountMetadataConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Account a ? AccountDisplay.SafeMetadata(a) : "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class AccountQuotaVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Account a && (Providers.IsBuddy(a.Provider) || a.Provider == Providers.DeepAi)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class AccountQuotaActionLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Account a && a.Provider == Providers.DeepAi ? "查额度" : "查积分";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class AccountQuotaBadgeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Account a ? AccountDisplay.QuotaLabel(a, AccountDisplay.CurrentHourlyQuota) : "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
