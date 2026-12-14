using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace web_ui.Accounts;

public sealed class CookieAccountStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _filePath;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CookieAccountStore(string dataDirectory, IDataProtectionProvider protectionProvider)
    {
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "accounts.dat");
        _protector = protectionProvider.CreateProtector("GeminiWebApi.CookieAccounts.v1");
    }

    public async Task<IReadOnlyList<CookieAccountSummary>> ListAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            return accounts
                .OrderByDescending(account => account.IsActive)
                .ThenBy(account => account.CreatedAt)
                .Select(ToSummary)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(CookieAccountSummary? Account, bool IsDuplicate, bool WasUpdated)> UpsertAsync(
        string cookie,
        CancellationToken cancellationToken,
        string? accountGroupName = null,
        IReadOnlyList<GeminiCookieEntry>? cookieEntries = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            var existingIndex = string.IsNullOrWhiteSpace(accountGroupName)
                ? -1
                : accounts.FindIndex(account => string.Equals(
                    account.Name,
                    accountGroupName.Trim(),
                    StringComparison.OrdinalIgnoreCase));
            var dedupeKey = GetCookieDedupeKey(cookie);
            var duplicateIndex = accounts.FindIndex(account =>
                account.Id != (existingIndex >= 0 ? accounts[existingIndex].Id : Guid.Empty)
                && string.Equals(GetCookieDedupeKey(account.Cookie), dedupeKey, StringComparison.Ordinal));
            if (duplicateIndex >= 0)
            {
                return (null, true, false);
            }

            var now = DateTimeOffset.UtcNow;
            if (existingIndex >= 0)
            {
                var existing = accounts[existingIndex];
                var updated = existing with
                {
                    Cookie = cookie,
                    Cookies = cookieEntries?.ToList() ?? GeminiCookieEntry.FromHeader(cookie).ToList(),
                    LastCookieRefreshAt = now,
                    LastCookieRefreshStatus = "success"
                };
                accounts[existingIndex] = updated;
                await WriteAccountsAsync(accounts, cancellationToken);
                return (ToSummary(updated), false, true);
            }

            var name = string.IsNullOrWhiteSpace(accountGroupName)
                ? $"账号组 {accounts.Count + 1}"
                : accountGroupName;
            var account = new StoredCookieAccount(
                Guid.NewGuid(),
                name,
                cookie,
                now,
                Cookies: cookieEntries?.ToList());
            accounts.Add(account);
            await WriteAccountsAsync(accounts, cancellationToken);
            return (ToSummary(account), false, false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(CookieAccountSummary? Account, bool IsDuplicate)> AddAsync(
        string cookie,
        CancellationToken cancellationToken)
    {
        var result = await UpsertAsync(cookie, cancellationToken);
        return (result.Account, result.IsDuplicate);
    }

    public async Task<CookieAccountSummary> AddAsync(
        string name,
        string cookie,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            var dedupeKey = GetCookieDedupeKey(cookie);
            if (accounts.Any(account => string.Equals(GetCookieDedupeKey(account.Cookie), dedupeKey, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("The same Cookie has already been added.");
            }

            var account = new StoredCookieAccount(Guid.NewGuid(), name, cookie, DateTimeOffset.UtcNow);
            accounts.Add(account);
            await WriteAccountsAsync(accounts, cancellationToken);
            return ToSummary(account);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(string Name, string Cookie, int ActiveAccountIndex)?> GetFirstCookieAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var account = (await ReadAccountsAsync(cancellationToken))
                .OrderByDescending(item => item.IsActive)
                .ThenBy(item => item.CreatedAt)
                .FirstOrDefault();
            return account is null ? null : (account.Name, account.Cookie, account.ActiveAccountIndex);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CookieAccountRefreshEntry>> GetAccountsForRefreshAsync(
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return (await ReadAccountsAsync(cancellationToken))
                .OrderByDescending(account => account.IsActive)
                .ThenBy(account => account.CreatedAt)
                .Select(account => new CookieAccountRefreshEntry(
                    account.Id,
                    account.Name,
                    account.Cookie,
                    account.Cookies ?? GeminiCookieEntry.FromHeader(account.Cookie),
                    account.IsActive,
                    account.ActiveAccountIndex))
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> ContainsAsync(Guid id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return (await ReadAccountsAsync(cancellationToken)).Any(account => account.Id == id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RecordCookieRefreshAsync(
        Guid id,
        string cookie,
        string status,
        DateTimeOffset refreshedAt,
        CancellationToken cancellationToken,
        IReadOnlyList<GeminiCookieEntry>? cookieEntries = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            var index = accounts.FindIndex(account => account.Id == id);
            if (index < 0)
            {
                return false;
            }

            var dedupeKey = GetCookieDedupeKey(cookie);
            var duplicateIndex = accounts.FindIndex(account =>
                account.Id != id
                && string.Equals(GetCookieDedupeKey(account.Cookie), dedupeKey, StringComparison.Ordinal));
            if (duplicateIndex >= 0)
            {
                var duplicate = accounts[duplicateIndex];
                accounts[duplicateIndex] = duplicate with
                {
                    Cookie = cookie,
                    Cookies = cookieEntries?.ToList(),
                    LastCookieRefreshAt = refreshedAt,
                    LastCookieRefreshStatus = status
                };
                accounts.RemoveAt(index);
                await WriteAccountsAsync(accounts, cancellationToken);
                return true;
            }

            accounts[index] = accounts[index] with
            {
                Cookie = cookie,
                Cookies = cookieEntries?.ToList() ?? accounts[index].Cookies,
                LastCookieRefreshAt = refreshedAt,
                LastCookieRefreshStatus = status
            };
            await WriteAccountsAsync(accounts, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> UpdateCookieEntriesAsync(
        Guid id,
        IReadOnlyList<GeminiCookieEntry> cookies,
        string status,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            var index = accounts.FindIndex(account => account.Id == id);
            if (index < 0)
            {
                return false;
            }

            var cookieList = cookies.ToList();
            if (accounts[index].Cookies is { } existing && existing.SequenceEqual(cookieList))
            {
                return true;
            }

            var cookieHeader = string.Join("; ", cookieList.Select(cookie => $"{cookie.Name}={cookie.Value}"));
            accounts[index] = accounts[index] with
            {
                Cookie = cookieHeader,
                Cookies = cookieList,
                LastCookieRefreshAt = DateTimeOffset.UtcNow,
                LastCookieRefreshStatus = status
            };
            await WriteAccountsAsync(accounts, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> SetActiveAsync(Guid id, int accountIndex, CancellationToken cancellationToken)
    {
        if (accountIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(accountIndex));
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            if (!accounts.Any(account => account.Id == id))
            {
                return false;
            }

            for (var index = 0; index < accounts.Count; index++)
            {
                accounts[index] = accounts[index] with
                {
                    IsActive = accounts[index].Id == id,
                    ActiveAccountIndex = accounts[index].Id == id ? accountIndex : accounts[index].ActiveAccountIndex
                };
            }

            await WriteAccountsAsync(accounts, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> MarkInactiveAsync(Guid id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            var index = accounts.FindIndex(account => account.Id == id && account.IsActive);
            if (index < 0)
            {
                return false;
            }

            accounts[index] = accounts[index] with { IsActive = false };
            await WriteAccountsAsync(accounts, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var accounts = await ReadAccountsAsync(cancellationToken);
            var removedAccount = accounts.FirstOrDefault(account => account.Id == id);
            if (removedAccount is null)
            {
                return false;
            }

            accounts.Remove(removedAccount);
            if (removedAccount.IsActive && accounts.Count > 0 && !accounts.Any(account => account.IsActive))
            {
                var fallbackAccount = accounts.OrderBy(account => account.CreatedAt).First();
                var fallbackIndex = accounts.FindIndex(account => account.Id == fallbackAccount.Id);
                accounts[fallbackIndex] = fallbackAccount with { IsActive = true };
            }

            await WriteAccountsAsync(accounts, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<StoredCookieAccount>> ReadAccountsAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        var protectedData = await File.ReadAllTextAsync(_filePath, cancellationToken);
        var json = _protector.Unprotect(protectedData);
        return JsonSerializer.Deserialize<List<StoredCookieAccount>>(json, JsonOptions)
            ?? throw new InvalidDataException("The encrypted account store contains invalid data.");
    }

    private async Task WriteAccountsAsync(
        List<StoredCookieAccount> accounts,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(accounts, JsonOptions);
        var protectedData = _protector.Protect(json);
        var temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temporaryPath, protectedData, cancellationToken);
        File.Move(temporaryPath, _filePath, overwrite: true);
    }

    private static string GetCookieDedupeKey(string cookie)
    {
        foreach (var pair in cookie.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var name = pair[..separator].Trim();
            if (!name.Equals("__Secure-1PSID", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = pair[(separator + 1)..].Trim().Trim('"');
            if (value.Length > 0)
            {
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
                return $"psid:{Convert.ToHexString(hash)}";
            }
        }

        var normalizedCookie = string.Join("; ", cookie
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(pair => pair.Trim())
            .Where(pair => pair.IndexOf('=') > 0)
            .Order(StringComparer.Ordinal));
        var cookieHash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedCookie));
        return $"cookie:{Convert.ToHexString(cookieHash)}";
    }

    private static CookieAccountSummary ToSummary(StoredCookieAccount account) =>
        new(
            account.Id,
            account.Name,
            account.Cookie.Length,
            account.CreatedAt,
            account.LastCookieRefreshAt,
            account.LastCookieRefreshStatus,
            account.IsActive,
            account.ActiveAccountIndex);

    private sealed record StoredCookieAccount(
        Guid Id,
        string Name,
        string Cookie,
        DateTimeOffset CreatedAt,
        DateTimeOffset? LastCookieRefreshAt = null,
        string? LastCookieRefreshStatus = null,
        bool IsActive = false,
        int ActiveAccountIndex = 0,
        List<GeminiCookieEntry>? Cookies = null);
}

public sealed record CookieAccountRefreshEntry(
    Guid Id,
    string Name,
    string Cookie,
    IReadOnlyList<GeminiCookieEntry>? Cookies = null,
    bool IsActive = false,
    int ActiveAccountIndex = 0)
{
    public string CookieHeaderFor(Uri target) =>
        GeminiCookieEntry.BuildHeader(Cookies ?? GeminiCookieEntry.FromHeader(Cookie), target);
}
