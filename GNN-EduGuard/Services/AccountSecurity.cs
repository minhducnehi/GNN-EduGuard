using System.Security.Cryptography;

namespace GNN_EduGuard.Services;

public static class AccountSecurity
{
    public const int MinimumPasswordLength = 12;
    public static bool IsStrongPassword(string? password) =>
        password is { Length: >= MinimumPasswordLength and <= 128 } &&
        !string.IsNullOrWhiteSpace(password) && password.Distinct().Count() >= 6;

    public static string UnusableRandomPassword() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
}

/// <summary>Bounds password hashing work per account, including concurrent requests and unknown accounts.</summary>
public sealed class LoginAttemptLimiter(TimeProvider timeProvider, int maximumKeys = 10000)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTimeOffset Start, int Count)> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _window = TimeSpan.FromMinutes(5);

    public bool TryBegin(string username)
    {
        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            if (_attempts.TryGetValue(username, out var state) && now - state.Start < _window)
            {
                if (state.Count >= 5) return false;
                _attempts[username] = (state.Start, state.Count + 1);
                return true;
            }
            if (_attempts.Count >= maximumKeys)
            {
                foreach (var key in _attempts.Where(x => now - x.Value.Start >= _window).Select(x => x.Key).ToArray())
                    _attempts.Remove(key);
                if (_attempts.Count >= maximumKeys) return false;
            }
            _attempts[username] = (now, 1);
            return true;
        }
    }

    public void Succeeded(string username)
    {
        lock (_gate) _attempts.Remove(username);
    }
}
