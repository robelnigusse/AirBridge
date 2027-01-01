using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using AirBridge.Backend.Models;

namespace AirBridge.Backend.Services;

public sealed record PairingCredentials(string Token, string Pin);

public enum PairFailureReason
{
    None,
    InvalidCredentials,
    RateLimited,
}

public sealed record PairResult(bool Succeeded, string? SessionId, PairFailureReason FailureReason, TimeSpan? RetryAfter = null);

public sealed class ConnectedDeviceSession
{
    private long _lastSeenTicks;
    private int _activeStreams;

    public ConnectedDeviceSession(string sessionId, string deviceId, string name, string ipAddress, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        SessionId = sessionId;
        DeviceId = deviceId;
        Name = name;
        IpAddress = ipAddress;
        ConnectedAtUtc = now;
        ExpiresAtUtc = expiresAt;
        _lastSeenTicks = now.UtcTicks;
        RevocationCts = new CancellationTokenSource();
    }

    public string SessionId { get; }
    public string DeviceId { get; }
    public string Name { get; }
    public string IpAddress { get; }
    public DateTimeOffset ConnectedAtUtc { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public CancellationTokenSource RevocationCts { get; }

    public DateTimeOffset LastSeenUtc => new(Interlocked.Read(ref _lastSeenTicks), TimeSpan.Zero);
    public bool IsOnline => Volatile.Read(ref _activeStreams) > 0;
    public bool IsRevoked => RevocationCts.IsCancellationRequested;

    public void Touch(DateTimeOffset now)
    {
        Interlocked.Exchange(ref _lastSeenTicks, now.UtcTicks);
    }

    public bool IncrementStreams()
    {
        Touch(DateTimeOffset.UtcNow);
        return Interlocked.Increment(ref _activeStreams) == 1;
    }

    public bool DecrementStreams()
    {
        Touch(DateTimeOffset.UtcNow);
        return Interlocked.Decrement(ref _activeStreams) == 0;
    }

    public ConnectedDeviceInfo ToInfo() => new(
        DeviceId,
        Name,
        IpAddress,
        ConnectedAtUtc,
        LastSeenUtc,
        IsOnline);
}

public sealed class AccessControlService
{
    public const string SessionCookieName = "airbridge_session";
    public const string RequestHeaderName = "X-AirBridge-Request";

    private const int MaxFailedPinAttempts = 5;
    private static readonly TimeSpan PinAttemptWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(24);
    private const int MaxSessions = 64;

    private readonly object _credentialGate = new();
    private readonly ConcurrentDictionary<string, ConnectedDeviceSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _failedPinAttempts = new(StringComparer.Ordinal);

    private byte[] _tokenBytes = [];
    private string _token = string.Empty;
    private byte[] _pinBytes = [];
    private string _pin = string.Empty;

    public event Action? CredentialsRotated;
    public event Action? DevicesChanged;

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

        var hadSessions = false;
        foreach (var pair in _sessions.ToArray())
        {
            if (_sessions.TryRemove(pair.Key, out var removed))
            {
                hadSessions = true;
                CancelSafely(removed.RevocationCts);
            }
        }

        _failedPinAttempts.Clear();
        CredentialsRotated?.Invoke();
        if (hadSessions)
        {
            DevicesChanged?.Invoke();
        }

        return new PairingCredentials(token, pin);
    }

    public IReadOnlyList<ConnectedDeviceInfo> ListConnectedDevices()
    {
        PruneExpiredSessions();
        return _sessions.Values
            .Where(session => !session.IsRevoked)
            .OrderByDescending(session => session.IsOnline)
            .ThenByDescending(session => session.LastSeenUtc)
            .Select(session => session.ToInfo())
            .ToList();
    }

    public bool RevokeDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;

        var target = _sessions.Values.FirstOrDefault(session =>
            string.Equals(session.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        if (target is null) return false;

        if (!_sessions.TryRemove(target.SessionId, out var removed))
        {
            return false;
        }

        CancelSafely(removed.RevocationCts);
        DevicesChanged?.Invoke();
        return true;
    }

    public void NotifyDeviceActivity()
    {
        DevicesChanged?.Invoke();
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

    public ConnectedDeviceSession? GetAuthenticatedSession(HttpContext context)
    {
        if (IsHostRequest(context))
        {
            return null;
        }

        if (!context.Request.Cookies.TryGetValue(SessionCookieName, out var sessionId) ||
            string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        if (!_sessions.TryGetValue(sessionId, out var session))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        if (session.IsRevoked || session.ExpiresAtUtc <= now)
        {
            _sessions.TryRemove(sessionId, out _);
            CancelSafely(session.RevocationCts);
            DevicesChanged?.Invoke();
            return null;
        }

        session.Touch(now);
        return session;
    }

    public bool IsAuthenticatedClient(HttpContext context)
    {
        return IsHostRequest(context) || GetAuthenticatedSession(context) is not null;
    }

    public PairResult TryPairWithToken(string? suppliedToken, HttpContext context)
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

        return new PairResult(true, IssueSession(context), PairFailureReason.None);
    }

    public PairResult TryPairWithPin(string? suppliedPin, string clientKey, HttpContext context)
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
        return new PairResult(true, IssueSession(context), PairFailureReason.None);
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

    public static string DescribeDevice(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return "Unknown device";
        }

        var ua = userAgent;

        var os = ua switch
        {
            _ when Contains(ua, "iPad") => "iPad",
            _ when Contains(ua, "iPhone") => "iPhone",
            _ when Contains(ua, "Android") => "Android",
            _ when Contains(ua, "Windows") => "Windows",
            _ when Contains(ua, "Macintosh") || Contains(ua, "Mac OS X") => "macOS",
            _ when Contains(ua, "CrOS") => "ChromeOS",
            _ when Contains(ua, "Linux") => "Linux",
            _ => string.Empty,
        };

        var browser = ua switch
        {
            _ when Contains(ua, "SamsungBrowser/") => "Samsung Internet",
            _ when Contains(ua, "Edg/") || Contains(ua, "EdgA/") || Contains(ua, "EdgiOS/") => "Edge",
            _ when Contains(ua, "OPR/") || Contains(ua, "OPT/") => "Opera",
            _ when Contains(ua, "CriOS/") => "Chrome",
            _ when Contains(ua, "FxiOS/") || Contains(ua, "Firefox/") => "Firefox",
            _ when Contains(ua, "Chrome/") && !Contains(ua, "Chromium") => "Chrome",
            _ when Contains(ua, "Chromium") => "Chromium",
            _ when Contains(ua, "Safari/") => "Safari",
            _ => string.Empty,
        };

        if (os.Length > 0 && browser.Length > 0) return $"{os} · {browser}";
        if (os.Length > 0) return os;
        if (browser.Length > 0) return browser;
        return "Browser device";
    }

    private string IssueSession(HttpContext context)
    {
        PruneExpiredSessions();

        if (_sessions.Count >= MaxSessions)
        {
            var oldest = _sessions.Values.OrderBy(session => session.LastSeenUtc).FirstOrDefault();
            if (oldest is not null && _sessions.TryRemove(oldest.SessionId, out var evicted))
            {
                CancelSafely(evicted.RevocationCts);
            }
        }

        var now = DateTimeOffset.UtcNow;
        var sessionId = ToBase64Url(RandomNumberGenerator.GetBytes(32));
        var deviceId = Guid.NewGuid().ToString("N");
        var ipAddress = GetClientKey(context);
        var deviceName = DescribeDevice(context.Request.Headers.UserAgent.ToString());

        var session = new ConnectedDeviceSession(
            sessionId,
            deviceId,
            deviceName,
            ipAddress,
            now,
            now.Add(SessionLifetime));

        _sessions[sessionId] = session;
        DevicesChanged?.Invoke();
        return sessionId;
    }

    private void PruneExpiredSessions()
    {
        var now = DateTimeOffset.UtcNow;
        var removedAny = false;
        foreach (var pair in _sessions.ToArray())
        {
            if (pair.Value.IsRevoked || pair.Value.ExpiresAtUtc <= now)
            {
                if (_sessions.TryRemove(pair.Key, out var removed))
                {
                    removedAny = true;
                    CancelSafely(removed.RevocationCts);
                }
            }
        }

        if (removedAny)
        {
            DevicesChanged?.Invoke();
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

    private static bool Contains(string text, string value)
    {
        return text.Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    private static void CancelSafely(CancellationTokenSource cts)
    {
        try
        {
            if (!cts.IsCancellationRequested)
            {
                cts.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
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
