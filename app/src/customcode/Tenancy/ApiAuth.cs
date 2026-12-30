namespace FlowERP;

using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

public static class ApiAuth
{
    public const string Header = "jv-api-key";
    public const string TokenPrefix = "jvt_";

    public static BusinessUser Authenticate(IHttpRequest request, AppDatabase db)
    {
        var key = HeaderValue(request, Header);
        if (string.IsNullOrWhiteSpace(key))
            return null;
        key = key.Trim();

        if (!key.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            App.Log.Warning($"[ApiAuth] refused a key that is no {TokenPrefix} token on {request?.Path}");
            return null;
        }

        var tenant = Authenticate(db, key, ApiTokenType.PARTNER, out var token);
        if (tenant == null)
        {
            App.Log.Warning($"[ApiAuth] refused token {Prefix(key)}… on {request?.Path}");
            return null;
        }

        return App.Security.TechnicalUsers.API?.WithPayload(new TenantPayload { TenantId = tenant.Id, TenantCode = tenant.Code, TokenId = token.Id });
    }

    public static Tenant Authenticate(AppDatabase db, string token, ApiTokenType type) => Authenticate(db, token, type, out _);

    public static Tenant Authenticate(AppDatabase db, string token, ApiTokenType type, out ApiToken found)
    {
        found = null;
        if (string.IsNullOrWhiteSpace(token))
            return null;
        var hash = Hash(token.Trim());
        var row = db.ApiTokenSet.FirstOrDefault(t => t.Hash == hash);
        if (row == null || !row.Active || row.RevokedAt != null || row.Type == null || row.Type.Code != type.Code)
            return null;
        if (row.Tenant == null || !row.Tenant.Active)
            return null;
        found = row;
        return row.Tenant;
    }

    public static string Issue(AppDatabase db, Tenant tenant, ApiTokenType type, string name)
    {
        if (tenant == null)
            throw new BusinessException(App.Translations.MsgTenancyTokenNeedsTenant);
        var prefix = RandomText(8);
        var plain = $"{TokenPrefix}{prefix}_{RandomText(32)}";
        db.ApiTokenSet.Add(new ApiToken
        {
            Tenant = tenant,
            Type = type ?? ApiTokenType.PARTNER,
            Name = string.IsNullOrWhiteSpace(name) ? $"{tenant.Code} partner token" : name.Trim(),
            Hash = Hash(plain),
            Prefix = prefix,
            Active = true,
        });
        App.Log.Info($"[ApiAuth] token {prefix}… issued for {tenant.Code} ({(type ?? ApiTokenType.PARTNER).Code})");
        return plain;
    }

    public static void Revoke(ApiToken token)
    {
        if (token == null) return;
        token.Active = false;
        token.RevokedAt = DateTime.Now;
        App.Log.Info($"[ApiAuth] token {token.Prefix}… of {token.Tenant?.Code} revoked");
    }

    public static string Hash(string token)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(token ?? ""));
        return string.Concat(bytes.Select(b => b.ToString("X2")));
    }

    private static string Prefix(string token)
    {
        var parts = token.Split('_');
        return parts.Length > 1 ? parts[1] : "";
    }

    private const string Alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private static string RandomText(int length)
    {
        var bytes = RandomNumberGenerator.GetBytes(length);
        var sb = new StringBuilder(length);
        foreach (var b in bytes)
            sb.Append(Alphabet[b % Alphabet.Length]);
        return sb.ToString();
    }

    private static string HeaderValue(IHttpRequest request, string name)
    {
        if (request?.Headers == null)
            return null;
        foreach (var key in request.Headers.Names)
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                return request.Headers[key];
        return null;
    }
}
