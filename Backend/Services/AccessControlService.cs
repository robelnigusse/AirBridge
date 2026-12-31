using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace AirBridge.Backend.Services;

public sealed record PairingCredentials(string Token, string Pin);

public enum PairFailureReason
{
    None,
    InvalidCredentials,
    RateLimited,
}

public sealed record PairResult(bool Succeeded, string? SessionId, PairFailureReason FailureReason, TimeSpan? RetryAfter = null);

public sealed class AccessControlService
{
    public const string SessionCookieName = "airbridge_session";
    public const string RequestHeaderName = "X-AirBridge-Request";

    private const int MaxFailedPinAttempts = 5;
    private static readonly TimeSpan PinAttemptWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(24);
    private const int MaxSessions = 64;

    private readonly object _credentialGate = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _failedPinAttempts = new(StringComparer.Ordinal);

    private byte[] _tokenBytes = [];
    private string _token = string.Empty;
    private byte[] _pinBytes = [];
    private string _pin = string.Empty;

    public event Action? CredentialsRotated;

    public AccessControlService()
    {
        RotateCredentials();
    }

    public PairingCredentials GetCredentials()
    {
        lock (_credentialGate)
        {
            return new PairingCredentials(_token, _pin);
        }
    }

    public PairingCredentials RotateCredentials()
    {
        var tokenRaw = RandomNumberGenerator.GetBytes(18);
        var token = ToBase64Url(tokenRaw);
        var pin = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        lock (_credentialGate)
        {
            _token = token;
            _tokenBytes = Encoding.UTF8.GetBytes(token);
            _pin = pin;
            _pinBytes = Encoding.UTF8.GetBytes(pin);
        }

        _sessions.Clear();
        _failedPinAttempts.Clear();
        CredentialsRotated?.Invoke();
        return new PairingCredentials(token, pin);
    }

    public bool IsHostRequest(HttpContext context)
    {
        var remoteIp = NormalizeIp(context.Connection.RemoteIpAddress);
        if (remoteIp is null || !IPAddress.IsLoopback(remoteIp))
        {
            return false;
        }

        return IsLoopbackHost(context.Request.Host.Host);
    }

    public bool IsCrossSiteRequest(HttpRequest request)
    {
        var secFetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(secFetchSite, "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var origin = request.Headers.Origin.ToString();
        if (!string.IsNullOrEmpty(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
            {
                return true;
            }

            if (!string.Equals(
                    originUri.Host.Trim('[', ']'),
                    request.Host.Host.Trim('[', ']'),
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var requestPort = request.Host.Port ?? DefaultPortForScheme(request.Scheme);
            if (originUri.Port != requestPort)
            {
                return true;
            }
        }

        return false;
    }

    public bool HasClientRequestHeader(HttpRequest request)
    {
        return string.Equals(request.Headers[RequestHeaderName].ToString(), "1", StringComparison.Ordinal);
    }

    public bool IsAuthenticatedClient(HttpContext context)
    {
        if (IsHostRequest(context))
        {
            return true;
        }

        if (!context.Request.Cookies.TryGetValue(SessionCookieName, out var sessionId) ||
            string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        if (!_sessions.TryGetValue(sessionId, out var expiresAt))
        {
            return false;
        }

        if (expiresAt <= DateTimeOffset.UtcNow)
        {
            _sessions.TryRemove(sessionId, out _);
            return false;
        }

        return true;
    }

    public PairResult TryPairWithToken(string? suppliedToken)
    {
        if (string.IsNullOrWhiteSpace(suppliedToken))
        {
            return new PairResult(false, null, PairFailureReason.InvalidCredentials);
        }

        var candidate = Encoding.UTF8.GetBytes(suppliedToken.Trim());
        bool matched;
        lock (_credentialGate)
        {
            matched = ConstantTimeEquals(candidate, _tokenBytes);
        }

        if (!matched)
        {
            return new PairResult(false, null, PairFailureReason.InvalidCredentials);
        }

        return new PairResult(true, IssueSession(), PairFailureReason.None);
    }

    public PairResult TryPairWithPin(string? suppliedPin, string clientKey)
    {
        var now = DateTimeOffset.UtcNow;
        var retryAfter = CheckPinRateLimit(clientKey, now);
        if (retryAfter is not null)
        {
            return new PairResult(false, null, PairFailureReason.RateLimited, retryAfter);
        }

        var normalized = new string((suppliedPin ?? string.Empty).Where(char.IsDigit).ToArray());
        var candidate = Encoding.UTF8.GetBytes(normalized);

        bool matched;
        lock (_credentialGate)
        {
            matched = normalized.Length == 6 && ConstantTimeEquals(candidate, _pinBytes);
        }

        if (!matched)
        {
            RecordFailedPinAttempt(clientKey, now);
            return new PairResult(false, null, PairFailureReason.InvalidCredentials);
        }

        _failedPinAttempts.TryRemove(clientKey, out _);
        return new PairResult(true, IssueSession(), PairFailureReason.None);
    }

    public void SetSessionCookie(HttpResponse response, string sessionId)
    {
        response.Cookies.Append(SessionCookieName, sessionId, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            IsEssential = true,
            MaxAge = SessionLifetime,
        });
    }

    public static string GetClientKey(HttpContext context)
    {
        return NormalizeIp(context.Connection.RemoteIpAddress)?.ToString() ?? "unknown";
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;

        var trimmed = host.Trim().Trim('[', ']');
        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(trimmed, out var ip) && IPAddress.IsLoopback(ip);
    }

    private string IssueSession()
    {
        PruneExpiredSessions();

        if (_sessions.Count >= MaxSessions)
        {
            var oldest = _sessions.OrderBy(pair => pair.Value).FirstOrDefault();
            if (!string.IsNullOrEmpty(oldest.Key))
            {
                _sessions.TryRemove(oldest.Key, out _);
            }
        }

        var sessionId = ToBase64Url(RandomNumberGenerator.GetBytes(32));
        _sessions[sessionId] = DateTimeOffset.UtcNow.Add(SessionLifetime);
        return sessionId;
    }

    private void PruneExpiredSessions()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in _sessions)
        {
            if (pair.Value <= now)
            {
                _sessions.TryRemove(pair.Key, out _);
            }
        }
    }

    private TimeSpan? CheckPinRateLimit(string clientKey, DateTimeOffset now)
    {
        if (!_failedPinAttempts.TryGetValue(clientKey, out var attempts))
        {
            return null;
        }

        lock (attempts)
        {
            attempts.RemoveAll(timestamp => now - timestamp > PinAttemptWindow);
            if (attempts.Count < MaxFailedPinAttempts)
            {
                return null;
            }

            var oldest = attempts[0];
            var remaining = PinAttemptWindow - (now - oldest);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1);
        }
    }

    private void RecordFailedPinAttempt(string clientKey, DateTimeOffset now)
    {
        var attempts = _failedPinAttempts.GetOrAdd(clientKey, _ => []);
        lock (attempts)
        {
            attempts.RemoveAll(timestamp => now - timestamp > PinAttemptWindow);
            attempts.Add(now);
        }
    }

    private static bool ConstantTimeEquals(byte[] left, byte[] right)
    {
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static IPAddress? NormalizeIp(IPAddress? address)
    {
        if (address is null) return null;
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private static int DefaultPortForScheme(string scheme)
    {
        return string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80;
    }

    private static string ToBase64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
