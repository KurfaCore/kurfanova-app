using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace KurfanovaMuzik;

/// <summary>
/// Local zero-ad audio proxy and YouTube InnerTube resolver/search engine for Kurfanova Desktop.
/// Executes strictly on loopback 127.0.0.1 and validates origin + YouTube IDs.
/// </summary>
public sealed partial class NativeDesktopEngine : IDisposable
{
    public const string AllowedOrigin = "https://kurfanova.github.io";
    private static readonly string[] AllowedOrigins =
    [
        "https://kurfanova.github.io",
        "https://kurfanova.kurfa.workers.dev",
        "https://kurfatest.kurfa.workers.dev"
    ];
    public const string NativeAudioPathPrefix = "/__kurfa_native_audio__/";
    public const string NativeVideoPathPrefix = "/__kurfa_native_video__/";
    public const string PrefetchPathPrefix = "/__kurfa_prefetch__/";
    public const string LocalFilePathPrefix = "/__kurfa_local_file__/";
    public const string LocalLyricsPathPrefix = "/__kurfa_local_lyrics__";

    private readonly ConcurrentDictionary<string, string> _localFileRegistry = new(StringComparer.Ordinal);
    private readonly object _localAudioLock = new();
    private bool _localAudioLoadedFromDisk;

    private const long MaxAdaptiveUpstreamChunkBytes = 524_288; // 512 KB bounded chunk (<= 512 KiB - 1 MiB cap)
    private const long MaxProgressiveUpstreamChunkBytes = 2_097_152; // 2 MB bounded chunk for muxed progressive MP4 (itag 18/22)
    private const long HeadProbeEndByte = 1023;
    private const long TailProbeStartByte = 1_048_576; // 1 MB boundary where un-PoTokenized adaptive streams often 403
    private const long TailProbeEndByte = 1_310_719;
    private const string PlayerFieldMask =
        "playabilityStatus,streamingData,videoDetails,playerConfig.mediaCommonConfig.mediaUstreamerRequestConfig.videoPlaybackUstreamerConfig";
    private const int MaxRecoveryAttempts = 5;
    private static readonly TimeSpan ClientCooldownDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ApiRequestTimeout = TimeSpan.FromSeconds(4.5);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan StreamHeaderTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StreamReadIdleTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan VisitorDataTimeout = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan VisitorDataTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PoTokenTtl = TimeSpan.FromMinutes(30);

    private const string VisionOs01UserAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_6) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15";
    private const string AndroidUserAgent =
        "com.google.android.youtube/20.10.38 (Linux; U; Android 14; en_US; Pixel 8) gzip";
    private const string IosProducerUserAgent =
        "com.google.ios.youtubeproducer/0.10 (iPhone16,2; U; CPU iOS 18_6_2 like Mac OS X;)";
    private const string IosUserAgent =
        "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)";
    private const string TvHtml5SimplyUserAgent =
        "Mozilla/5.0 (ChromiumStylePlatform) Cobalt/25.lts.30.1034943-gold (unlike Gecko), Unknown_TV_Unknown_0/Unknown (Unknown, Unknown)";
    private const string AndroidVrUserAgent =
        "com.google.android.apps.youtube.vr.oculus/1.57.29 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip";
    private const string WebRemixClientVersion = "1.20260707.12.00";
    private const string WebClientVersion = "2.20250101.00.00";
    private const string WebUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/133.0.0.0 Safari/537.36";

    private static readonly TimeSpan StreamCacheTtl = TimeSpan.FromMinutes(35);
    private const int MaxStreamCacheEntries = 100;
    private const int MaxSearchResults = 25;

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdRegex();

    public sealed record PlaybackClientProfile(
        string Id,
        string ClientName,
        string ClientVersion,
        string ClientId,
        string UserAgent,
        string? OsName,
        string? OsVersion,
        string? DeviceMake,
        string? DeviceModel,
        string? Platform,
        int? AndroidSdkVersion,
        bool UseMusicPlayerEndpoint,
        bool RequiresVisitorData,
        bool IncludeVisitorDataIfAvailable,
        bool IncludeContentFlags,
        bool IncludeUserAgentInContext,
        bool SupportsAdaptive,
        bool SupportsProgressive
    );

    public sealed record ClientHealthSnapshot(
        string ClientId,
        bool IsHealthy,
        DateTimeOffset CooldownUntilUtc,
        int ConsecutiveFailures,
        string? LastReason
    );

    private static readonly PlaybackClientProfile VisionOs01Profile = new(
        Id: "VISIONOS_0_1",
        ClientName: "VISIONOS",
        ClientVersion: "0.1",
        ClientId: "101",
        UserAgent: VisionOs01UserAgent,
        OsName: "VISION_OS",
        OsVersion: "1.3",
        DeviceMake: "Apple",
        DeviceModel: "RealityDevice14,1",
        Platform: "MOBILE",
        AndroidSdkVersion: null,
        UseMusicPlayerEndpoint: true,
        RequiresVisitorData: true,
        IncludeVisitorDataIfAvailable: true,
        IncludeContentFlags: true,
        IncludeUserAgentInContext: false,
        SupportsAdaptive: true,
        SupportsProgressive: true
    );

    private static readonly PlaybackClientProfile AndroidProfile = new(
        Id: "ANDROID",
        ClientName: "ANDROID",
        ClientVersion: "20.10.38",
        ClientId: "3",
        UserAgent: AndroidUserAgent,
        OsName: "Android",
        OsVersion: "14",
        DeviceMake: null,
        DeviceModel: null,
        Platform: null,
        AndroidSdkVersion: 34,
        UseMusicPlayerEndpoint: false,
        RequiresVisitorData: false,
        IncludeVisitorDataIfAvailable: true,
        IncludeContentFlags: true,
        IncludeUserAgentInContext: false,
        SupportsAdaptive: true,
        SupportsProgressive: true
    );

    private static readonly PlaybackClientProfile WebRemixProfile = new(
        Id: "WEB_REMIX",
        ClientName: "WEB_REMIX",
        ClientVersion: WebRemixClientVersion,
        ClientId: "67",
        UserAgent: WebUserAgent,
        OsName: "Windows",
        OsVersion: "10.0",
        DeviceMake: null,
        DeviceModel: null,
        Platform: "DESKTOP",
        AndroidSdkVersion: null,
        UseMusicPlayerEndpoint: true,
        RequiresVisitorData: true,
        IncludeVisitorDataIfAvailable: true,
        IncludeContentFlags: true,
        IncludeUserAgentInContext: false,
        SupportsAdaptive: true,
        SupportsProgressive: true
    );

    private static readonly PlaybackClientProfile IosProducerProfile = new(
        Id: "IOS_PRODUCER",
        ClientName: "IOS_PRODUCER",
        ClientVersion: "0.10",
        ClientId: "92",
        UserAgent: IosProducerUserAgent,
        OsName: "iPhone",
        OsVersion: "18.6.2.22G100",
        DeviceMake: "Apple",
        DeviceModel: "iPhone16,2",
        Platform: null,
        AndroidSdkVersion: null,
        UseMusicPlayerEndpoint: false,
        RequiresVisitorData: false,
        IncludeVisitorDataIfAvailable: false,
        IncludeContentFlags: true,
        IncludeUserAgentInContext: false,
        SupportsAdaptive: false,
        SupportsProgressive: true
    );

    private static readonly PlaybackClientProfile IosProfile = new(
        Id: "IOS",
        ClientName: "IOS",
        ClientVersion: "20.10.4",
        ClientId: "5",
        UserAgent: IosUserAgent,
        OsName: "iPhone",
        OsVersion: "18.3.2.22D82",
        DeviceMake: "Apple",
        DeviceModel: "iPhone16,2",
        Platform: null,
        AndroidSdkVersion: null,
        UseMusicPlayerEndpoint: false,
        RequiresVisitorData: false,
        IncludeVisitorDataIfAvailable: false,
        IncludeContentFlags: false,
        IncludeUserAgentInContext: true,
        SupportsAdaptive: true,
        SupportsProgressive: true
    );

    private static readonly PlaybackClientProfile TvHtml5SimplyProfile = new(
        Id: "TVHTML5_SIMPLY",
        ClientName: "TVHTML5_SIMPLY",
        ClientVersion: "1.0",
        ClientId: "75",
        UserAgent: TvHtml5SimplyUserAgent,
        OsName: null,
        OsVersion: null,
        DeviceMake: null,
        DeviceModel: null,
        Platform: null,
        AndroidSdkVersion: null,
        UseMusicPlayerEndpoint: true,
        RequiresVisitorData: false,
        IncludeVisitorDataIfAvailable: true,
        IncludeContentFlags: true,
        IncludeUserAgentInContext: false,
        SupportsAdaptive: true,
        SupportsProgressive: true
    );

    private static readonly PlaybackClientProfile AndroidVrProfile = new(
        Id: "ANDROID_VR",
        ClientName: "ANDROID_VR",
        ClientVersion: "1.57.29",
        ClientId: "28",
        UserAgent: AndroidVrUserAgent,
        OsName: null,
        OsVersion: null,
        DeviceMake: null,
        DeviceModel: null,
        Platform: null,
        AndroidSdkVersion: 34,
        UseMusicPlayerEndpoint: true,
        RequiresVisitorData: false,
        IncludeVisitorDataIfAvailable: false,
        IncludeContentFlags: false,
        IncludeUserAgentInContext: true,
        SupportsAdaptive: true,
        SupportsProgressive: true
    );

    /// <summary>
    /// Metrolist 2026 live-tested playback client catalog in priority order:
    /// 1) VISIONOS (0.1 + fresh visitorData)
    /// 2) ANDROID (adaptive 1MB+ verified + progressive itag=18/22)
    /// 3) IOS_PRODUCER / IOS + TVHTML5_SIMPLY + ANDROID_VR fallbacks.
    /// </summary>
    private static readonly IReadOnlyList<PlaybackClientProfile> AudioPlaybackClients =
    [
        VisionOs01Profile,
        AndroidProfile,
        WebRemixProfile,
        IosProducerProfile,
        IosProfile,
        TvHtml5SimplyProfile,
        AndroidVrProfile
    ];

    /// <summary>
    /// Metrolist 2026 muxed progressive MP4 client priority order for ad-free native video.
    /// </summary>
    private static readonly IReadOnlyList<PlaybackClientProfile> VideoPlaybackClients =
    [
        VisionOs01Profile,
        AndroidProfile,
        IosProducerProfile,
        TvHtml5SimplyProfile,
        AndroidVrProfile,
        IosProfile
    ];

    /// <summary>
    /// Tracks per-client 403 / LOGIN_REQUIRED / stream-drop health with a 5-minute temporary cooldown.
    /// </summary>
    private sealed class ClientHealthTracker
    {
        private sealed class Entry
        {
            public DateTimeOffset CooldownUntilUtc;
            public int ConsecutiveFailures;
            public string? LastReason;
        }

        private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly TimeSpan _cooldown;

        public ClientHealthTracker(TimeSpan cooldown)
        {
            _cooldown = cooldown;
        }

        public bool IsHealthy(string clientId, DateTimeOffset? nowUtc = null)
        {
            if (!_entries.TryGetValue(clientId, out Entry? entry))
            {
                return true;
            }
            DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
            return now >= entry.CooldownUntilUtc;
        }

        public void MarkFailure(string? clientId, string reason, TimeSpan? overrideCooldown = null)
        {
            if (string.IsNullOrWhiteSpace(clientId))
            {
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset until = now + (overrideCooldown ?? _cooldown);
            _entries.AddOrUpdate(
                clientId,
                _ => new Entry
                {
                    CooldownUntilUtc = until,
                    ConsecutiveFailures = 1,
                    LastReason = reason
                },
                (_, existing) =>
                {
                    lock (existing)
                    {
                        existing.CooldownUntilUtc = until;
                        existing.ConsecutiveFailures++;
                        existing.LastReason = reason;
                    }
                    return existing;
                });
        }

        public void MarkSuccess(string? clientId)
        {
            if (string.IsNullOrWhiteSpace(clientId))
            {
                return;
            }

            if (_entries.TryGetValue(clientId, out Entry? existing))
            {
                lock (existing)
                {
                    existing.CooldownUntilUtc = DateTimeOffset.MinValue;
                    existing.ConsecutiveFailures = 0;
                    existing.LastReason = null;
                }
            }
        }

        public List<PlaybackClientProfile> GetOrderedCandidates(
            IReadOnlyList<PlaybackClientProfile> catalog,
            IReadOnlySet<string>? excludedClientIds)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var healthy = new List<PlaybackClientProfile>(catalog.Count);
            var cooledDown = new List<(PlaybackClientProfile Profile, DateTimeOffset Until)>(catalog.Count);

            foreach (PlaybackClientProfile profile in catalog)
            {
                if (excludedClientIds is not null && excludedClientIds.Contains(profile.Id))
                {
                    continue;
                }

                if (_entries.TryGetValue(profile.Id, out Entry? entry))
                {
                    DateTimeOffset until;
                    lock (entry)
                    {
                        until = entry.CooldownUntilUtc;
                    }
                    if (now < until)
                    {
                        cooledDown.Add((profile, until));
                        continue;
                    }
                }

                healthy.Add(profile);
            }

            if (cooledDown.Count > 0)
            {
                cooledDown.Sort((a, b) => a.Until.CompareTo(b.Until));
                foreach (var item in cooledDown)
                {
                    healthy.Add(item.Profile);
                }
            }

            return healthy;
        }

        public IReadOnlyList<ClientHealthSnapshot> Snapshot(IReadOnlyList<PlaybackClientProfile> catalog)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var list = new List<ClientHealthSnapshot>(catalog.Count);
            foreach (PlaybackClientProfile profile in catalog)
            {
                if (_entries.TryGetValue(profile.Id, out Entry? entry))
                {
                    lock (entry)
                    {
                        list.Add(new ClientHealthSnapshot(
                            profile.Id,
                            now >= entry.CooldownUntilUtc,
                            entry.CooldownUntilUtc,
                            entry.ConsecutiveFailures,
                            entry.LastReason));
                    }
                }
                else
                {
                    list.Add(new ClientHealthSnapshot(profile.Id, true, DateTimeOffset.MinValue, 0, null));
                }
            }
            return list;
        }
    }

    /// <summary>
    /// Lightweight in-memory LRU chunk and metadata cache for the last 2 active tracks (0ms seek/rewind).
    /// </summary>
    private sealed class ActiveTrackChunkCache
    {
        private const int MaxTracks = 2;
        private const long MaxBytesPerTrack = 16 * 1024 * 1024; // 16 MiB cap per track

        private sealed class Segment
        {
            public long Start;
            public byte[] Data = [];
            public long End => Start + Data.Length - 1;
        }

        private sealed class TrackEntry
        {
            public required string VideoId;
            public required string MimeType;
            public int Itag;
            public long TotalLength;
            public long CachedBytes;
            public readonly List<Segment> Segments = [];
            public LinkedListNode<string>? LruNode;
        }

        private readonly object _sync = new();
        private readonly Dictionary<string, TrackEntry> _entries = new(StringComparer.Ordinal);
        private readonly LinkedList<string> _lru = new();

        public void SetMetadata(string videoId, string mimeType, int itag, long totalLength)
        {
            lock (_sync)
            {
                TrackEntry entry = GetOrCreateUnlocked(videoId, mimeType, itag, totalLength);
                if (totalLength > 0 && entry.TotalLength <= 0)
                {
                    entry.TotalLength = totalLength;
                }
            }
        }

        public bool TryGetMetadata(string videoId, out string mimeType, out int itag, out long totalLength)
        {
            lock (_sync)
            {
                if (_entries.TryGetValue(videoId, out TrackEntry? entry))
                {
                    TouchUnlocked(entry);
                    mimeType = entry.MimeType;
                    itag = entry.Itag;
                    totalLength = entry.TotalLength;
                    return true;
                }
            }

            mimeType = string.Empty;
            itag = 0;
            totalLength = 0;
            return false;
        }

        public void StoreChunk(
            string videoId,
            string mimeType,
            int itag,
            long totalLength,
            long startOffset,
            ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty || startOffset < 0)
            {
                return;
            }

            lock (_sync)
            {
                TrackEntry entry = GetOrCreateUnlocked(videoId, mimeType, itag, totalLength);
                if (totalLength > 0 && entry.TotalLength <= 0)
                {
                    entry.TotalLength = totalLength;
                }

                long newStart = startOffset;
                long newEnd = startOffset + data.Length - 1;

                // Fast check if completely covered already
                for (int i = 0; i < entry.Segments.Count; i++)
                {
                    Segment seg = entry.Segments[i];
                    if (seg.Start <= newStart && seg.End >= newEnd)
                    {
                        return;
                    }
                }

                if (entry.CachedBytes + data.Length > MaxBytesPerTrack)
                {
                    return;
                }

                int firstOverlap = -1;
                int lastOverlap = -1;
                long mergedStart = newStart;
                long mergedEnd = newEnd;

                for (int i = 0; i < entry.Segments.Count; i++)
                {
                    Segment seg = entry.Segments[i];
                    if (seg.End + 1 >= newStart && seg.Start <= newEnd + 1)
                    {
                        if (firstOverlap < 0) firstOverlap = i;
                        lastOverlap = i;
                        if (seg.Start < mergedStart) mergedStart = seg.Start;
                        if (seg.End > mergedEnd) mergedEnd = seg.End;
                    }
                }

                if (firstOverlap < 0)
                {
                    var seg = new Segment
                    {
                        Start = newStart,
                        Data = data.ToArray()
                    };
                    int insertIdx = 0;
                    while (insertIdx < entry.Segments.Count && entry.Segments[insertIdx].Start < newStart)
                    {
                        insertIdx++;
                    }
                    entry.Segments.Insert(insertIdx, seg);
                    entry.CachedBytes += seg.Data.Length;
                }
                else
                {
                    long mergedLenLong = mergedEnd - mergedStart + 1;
                    if (mergedLenLong <= 0 || mergedLenLong > MaxBytesPerTrack)
                    {
                        return;
                    }
                    int mergedLen = (int)mergedLenLong;
                    byte[] merged = new byte[mergedLen];
                    long removedBytes = 0;
                    for (int i = firstOverlap; i <= lastOverlap; i++)
                    {
                        Segment seg = entry.Segments[i];
                        Buffer.BlockCopy(seg.Data, 0, merged, (int)(seg.Start - mergedStart), seg.Data.Length);
                        removedBytes += seg.Data.Length;
                    }
                    data.CopyTo(merged.AsSpan((int)(newStart - mergedStart)));

                    int removeCount = lastOverlap - firstOverlap + 1;
                    entry.Segments.RemoveRange(firstOverlap, removeCount);
                    entry.Segments.Insert(firstOverlap, new Segment
                    {
                        Start = mergedStart,
                        Data = merged
                    });
                    entry.CachedBytes = entry.CachedBytes - removedBytes + merged.Length;
                }
            }
        }

        public bool TryReadRange(
            string videoId,
            long start,
            long maxEnd,
            out byte[] data,
            out string mimeType,
            out int itag,
            out long totalLength)
        {
            if (start >= 0 && maxEnd >= start)
            {
                lock (_sync)
                {
                    if (_entries.TryGetValue(videoId, out TrackEntry? entry))
                    {
                        TouchUnlocked(entry);
                        for (int i = 0; i < entry.Segments.Count; i++)
                        {
                            Segment seg = entry.Segments[i];
                            if (seg.Start <= start && seg.End >= start)
                            {
                                long availEnd = Math.Min(maxEnd, seg.End);
                                int count = (int)(availEnd - start + 1);
                                if (count > 0)
                                {
                                    data = new byte[count];
                                    Buffer.BlockCopy(seg.Data, (int)(start - seg.Start), data, 0, count);
                                    mimeType = entry.MimeType;
                                    itag = entry.Itag;
                                    totalLength = entry.TotalLength;
                                    return true;
                                }
                            }
                        }
                    }
                }
            }

            data = [];
            mimeType = string.Empty;
            itag = 0;
            totalLength = 0;
            return false;
        }

        public (int CachedTracks, long TotalCachedBytes) GetStats()
        {
            lock (_sync)
            {
                long total = 0;
                foreach (TrackEntry e in _entries.Values)
                {
                    total += e.CachedBytes;
                }
                return (_entries.Count, total);
            }
        }

        private TrackEntry GetOrCreateUnlocked(string videoId, string mimeType, int itag, long totalLength)
        {
            if (_entries.TryGetValue(videoId, out TrackEntry? existing))
            {
                bool formatChanged =
                    (!string.IsNullOrEmpty(mimeType) && !string.Equals(existing.MimeType, mimeType, StringComparison.OrdinalIgnoreCase)) ||
                    (itag > 0 && existing.Itag > 0 && existing.Itag != itag) ||
                    (totalLength > 0 && existing.TotalLength > 0 && existing.TotalLength != totalLength);
                if (formatChanged)
                {
                    existing.Segments.Clear();
                    existing.CachedBytes = 0;
                    existing.MimeType = mimeType;
                    existing.Itag = itag;
                    existing.TotalLength = totalLength;
                }
                TouchUnlocked(existing);
                return existing;
            }

            while (_entries.Count >= MaxTracks && _lru.Last is { } oldestNode)
            {
                _entries.Remove(oldestNode.Value);
                _lru.RemoveLast();
            }

            var created = new TrackEntry
            {
                VideoId = videoId,
                MimeType = string.IsNullOrWhiteSpace(mimeType) ? "audio/mp4" : mimeType,
                Itag = itag,
                TotalLength = totalLength
            };
            created.LruNode = _lru.AddFirst(videoId);
            _entries[videoId] = created;
            return created;
        }

        private void TouchUnlocked(TrackEntry entry)
        {
            if (entry.LruNode is not null && entry.LruNode != _lru.First)
            {
                _lru.Remove(entry.LruNode);
                _lru.AddFirst(entry.LruNode);
            }
        }
    }

    public sealed record ResolvedAudio(
        string VideoId,
        string StreamUrl,
        string MimeType,
        int Itag,
        long ContentLength,
        string Title,
        string Artist,
        long DurationSec,
        string RequestUserAgent,
        string ClientKind,
        DateTimeOffset ExpiresAtUtc
    );

    public sealed record SearchTrackItem(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("artist")] string Artist,
        [property: JsonPropertyName("duration")] string Duration,
        [property: JsonPropertyName("thumbnail")] string Thumbnail
    );

    public sealed record SearchResponse(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("source")] string Source,
        [property: JsonPropertyName("results")] IReadOnlyList<SearchTrackItem> Results,
        [property: JsonPropertyName("error")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null
    );

    private sealed record PoTokenCacheEntry(
        string PoToken,
        string VisitorData,
        DateTimeOffset ExpiresAtUtc
    );

    public sealed record AttestationChallengeData(
        string InterpreterUrl,
        string Program,
        string GlobalName,
        string EventId,
        string ChallengeRaw
    );

    private readonly ConcurrentDictionary<string, ResolvedAudio> _streamCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<ResolvedAudio?>> _inflightResolutions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ResolvedAudio> _videoStreamCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<ResolvedAudio?>> _inflightVideoResolutions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inflightPrefetches = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PoTokenCacheEntry> _poTokenCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SabrFallbackClient.SabrBootstrapInfo> _sabrBootstraps = new(StringComparer.Ordinal);
    private readonly ClientHealthTracker _healthTracker = new(ClientCooldownDuration);
    private readonly ClientHealthTracker _videoHealthTracker = new(ClientCooldownDuration);
    private readonly ActiveTrackChunkCache _chunkCache = new();
    private readonly ActiveTrackChunkCache _videoChunkCache = new();
    private readonly SabrFallbackClient _sabrClient = new();
    private readonly SemaphoreSlim _visitorSemaphore = new(1, 1);
    private readonly SemaphoreSlim _poTokenSemaphore = new(1, 1);
    private readonly HttpClient _apiHttpClient;
    private readonly HttpClient _streamHttpClient;
    private readonly CancellationTokenSource _cts = new();

    private string? _visitorData;
    private DateTimeOffset _visitorDataExpiresAtUtc = DateTimeOffset.MinValue;
    private HttpListener? _listener;
    private Task? _acceptLoopTask;
    private int _disposed;

    /// <summary>
    /// Per-launch capability token for the loopback proxy. URLs issued via
    /// GetLocal*Url carry it as ?k= so media-element requests that do not
    /// send an Origin header can still be authorized without going
    /// fail-open. It is never persisted to disk.
    /// </summary>
    private string _accessToken = string.Empty;

    public Func<string, string, AttestationChallengeData?, CancellationToken, Task<string?>>? PageBoundPoTokenMinter { get; set; }

    public int Port { get; private set; }

    public NativeDesktopEngine()
    {
        var apiHandler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _apiHttpClient = new HttpClient(apiHandler)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        var streamHandler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(4),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            MaxConnectionsPerServer = 16,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None
        };
        _streamHttpClient = new HttpClient(streamHandler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public static bool IsValidVideoId(string? videoId)
    {
        return !string.IsNullOrEmpty(videoId) && VideoIdRegex().IsMatch(videoId);
    }

    public string GetLocalAudioUrl(string videoId)
    {
        if (!IsValidVideoId(videoId))
        {
            throw new ArgumentException("Invalid YouTube video ID.", nameof(videoId));
        }
        if (Port <= 0)
        {
            throw new InvalidOperationException("Local audio HTTP server has not been started.");
        }
        string url = $"http://127.0.0.1:{Port}{NativeAudioPathPrefix}{videoId}";
        return AppendProxyToken(url);
    }

    public string GetLocalVideoUrl(string videoId)
    {
        if (!IsValidVideoId(videoId))
        {
            throw new ArgumentException("Invalid YouTube video ID.", nameof(videoId));
        }
        if (Port <= 0)
        {
            throw new InvalidOperationException("Local audio HTTP server has not been started.");
        }
        string url = $"http://127.0.0.1:{Port}{NativeVideoPathPrefix}{videoId}";
        return AppendProxyToken(url);
    }

    public string GetLocalPrefetchUrl(string videoId)
    {
        if (!IsValidVideoId(videoId))
        {
            throw new ArgumentException("Invalid YouTube video ID.", nameof(videoId));
        }
        if (Port <= 0)
        {
            throw new InvalidOperationException("Local audio HTTP server has not been started.");
        }
        string url = $"http://127.0.0.1:{Port}{PrefetchPathPrefix}{videoId}";
        return AppendProxyToken(url);
    }

    private string AppendProxyToken(string url)
    {
        if (string.IsNullOrEmpty(_accessToken)) return url;
        string sep = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{url}{sep}k={_accessToken}";
    }

    public IReadOnlyList<ClientHealthSnapshot> GetClientHealthSnapshot() =>
        _healthTracker.Snapshot(AudioPlaybackClients);

    public (int CachedTracks, long TotalCachedBytes) GetChunkCacheStats() =>
        _chunkCache.GetStats();

    public void TriggerPrefetch(string? videoId)
    {
        if (_disposed != 0 || !IsValidVideoId(videoId))
        {
            return;
        }
        string cleanId = videoId!;
        if (_streamCache.TryGetValue(cleanId, out ResolvedAudio? cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            if (!_chunkCache.TryGetMetadata(cleanId, out _, out _, out _))
            {
                _chunkCache.SetMetadata(cleanId, cached.MimeType, cached.Itag, cached.ContentLength);
            }
            return;
        }

        if (!_inflightPrefetches.TryAdd(cleanId, 0))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await PrefetchTrackInternalAsync(cleanId, _cts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Fire-and-forget prefetch never surfaces exceptions
            }
            finally
            {
                _inflightPrefetches.TryRemove(cleanId, out _);
            }
        }, CancellationToken.None);
    }

    private async Task PrefetchTrackInternalAsync(string videoId, CancellationToken ct)
    {
        ResolvedAudio? resolved = await ResolveAudioStreamAsync(videoId, ct).ConfigureAwait(false);
        if (resolved is null || string.IsNullOrEmpty(resolved.StreamUrl))
        {
            return;
        }

        _chunkCache.SetMetadata(videoId, resolved.MimeType, resolved.Itag, resolved.ContentLength);
        if (resolved.StreamUrl.StartsWith("sabr://", StringComparison.Ordinal))
        {
            return;
        }

        // Pre-warm initial chunk into LRU cache only if not already cached
        long warmEnd = Math.Min(GetUpstreamChunkCapBytes(resolved) - 1, resolved.ContentLength > 0 ? resolved.ContentLength - 1 : GetUpstreamChunkCapBytes(resolved) - 1);
        if (warmEnd < 0 || _chunkCache.TryReadRange(videoId, 0, Math.Min(warmEnd, 1023), out _, out _, out _, out _))
        {
            return;
        }

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(StreamHeaderTimeout);
            using var req = new HttpRequestMessage(HttpMethod.Get, resolved.StreamUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", resolved.RequestUserAgent);
            req.Headers.TryAddWithoutValidation("Range", $"bytes=0-{warmEnd}");

            using HttpResponseMessage resp = await _streamHttpClient
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, reqCts.Token)
                .ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code != 200 && code != 206)
            {
                return;
            }

            long totalLen = resp.Content.Headers.ContentRange?.Length ?? resolved.ContentLength;
            await using Stream s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream((int)Math.Min(warmEnd + 1, MaxProgressiveUpstreamChunkBytes));
            byte[] buf = ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                while (true)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(StreamReadIdleTimeout);
                    int read = await s.ReadAsync(buf.AsMemory(0, buf.Length), readCts.Token).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buf, 0, read);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }

            if (ms.Length > 0)
            {
                _chunkCache.StoreChunk(
                    videoId,
                    resolved.MimeType,
                    resolved.Itag,
                    totalLen,
                    0,
                    ms.GetBuffer().AsSpan(0, (int)ms.Length));
            }
        }
        catch
        {
            // Keep resolved URL in _streamCache even if warm-up fails
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (_listener is not null)
        {
            return;
        }

        if (string.IsNullOrEmpty(_accessToken))
        {
            _accessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        }

        Exception? lastError = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            int port = FindFreeLoopbackPort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                _listener = listener;
                Port = port;
                _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
                return;
            }
            catch (HttpListenerException ex)
            {
                lastError = ex;
                try { listener.Close(); } catch { /* ignore */ }
            }
        }

        throw new InvalidOperationException("Failed to bind loopback audio HttpListener.", lastError);
    }

    private static int FindFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true } listener)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException) when (ct.IsCancellationRequested || !listener.IsListening)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            _ = Task.Run(() => HandleHttpContextAsync(context, ct), CancellationToken.None);
        }
    }

    private async Task HandleHttpContextAsync(HttpListenerContext context, CancellationToken ct)
    {
        try
        {
            // Fail-closed loopback gate (defense in depth — the listener only
            // binds 127.0.0.1, but Host/RemoteEndPoint are still verified so a
            // smuggled non-loopback request can never be served):
            // 1. Host + RemoteEndPoint must be loopback.
            // 2. If an Origin header is present it must be an explicit
            //    allowlisted production origin or a loopback origin.
            // 3. If Origin is absent (e.g. <audio>/<video> media elements do
            //    not reliably send Origin), the request is allowed only when
            //    its Referer is an allowlisted page origin OR it carries the
            //    per-launch capability token (?k=) issued via GetLocal*Url.
            // A missing Origin is therefore never authorized by itself, while
            // WebView2 production hosts (allowlisted Origin/Referer) and
            // tokenized media URLs keep working.
            if (!IsLoopbackRequestHost(context.Request) ||
                !IsLoopbackRemoteEndPoint(context.Request))
            {
                await WritePlainErrorAsync(context.Response, 403, "Forbidden origin", ct).ConfigureAwait(false);
                return;
            }

            string? origin = context.Request.Headers["Origin"];
            bool hasOrigin = !string.IsNullOrWhiteSpace(origin);
            bool originAllowed = IsAllowedOriginHeader(origin, out _);
            if (hasOrigin && !originAllowed)
            {
                await WritePlainErrorAsync(context.Response, 403, "Forbidden origin", ct).ConfigureAwait(false);
                return;
            }

            if (!hasOrigin)
            {
                bool refererAllowed = IsAllowedRefererHeader(context.Request.Headers["Referer"], out _);
                bool tokenAllowed = HasValidProxyToken(context.Request);
                if (!refererAllowed && !tokenAllowed)
                {
                    await WritePlainErrorAsync(context.Response, 403, "Forbidden origin", ct).ConfigureAwait(false);
                    return;
                }
            }

            string path = context.Request.Url?.AbsolutePath ?? string.Empty;
            bool isNativeVideoRoute = path.StartsWith(NativeVideoPathPrefix, StringComparison.Ordinal);

            string method = context.Request.HttpMethod?.ToUpperInvariant() ?? "GET";
            if (method == "OPTIONS")
            {
                ApplyCorsHeaders(context.Response, context.Request);
                context.Response.StatusCode = 204;
                context.Response.StatusDescription = "No Content";
                context.Response.ContentLength64 = 0;
                return;
            }

            if (method != "GET" && method != "HEAD")
            {
                ApplyCorsHeaders(context.Response, context.Request);
                context.Response.AddHeader("Allow", "GET, HEAD, OPTIONS");
                await WritePlainErrorAsync(context.Response, 405, "Method Not Allowed", ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, LocalLyricsPathPrefix, StringComparison.Ordinal) ||
                string.Equals(path, LocalLyricsPathPrefix + "/", StringComparison.Ordinal))
            {
                await HandleLocalLyricsRequestAsync(context, isHead: method == "HEAD", ct).ConfigureAwait(false);
                return;
            }

            if (path.StartsWith(LocalFilePathPrefix, StringComparison.Ordinal))
            {
                string localId = path[LocalFilePathPrefix.Length..].Trim();
                await ServeLocalAudioFileAsync(context, localId, isHead: method == "HEAD", ct).ConfigureAwait(false);
                return;
            }

            if (path.StartsWith(PrefetchPathPrefix, StringComparison.Ordinal))
            {
                string prefetchId = path[PrefetchPathPrefix.Length..].Trim();
                await HandlePrefetchRequestAsync(context, prefetchId, isHead: method == "HEAD", ct).ConfigureAwait(false);
                return;
            }

            if (isNativeVideoRoute)
            {
                string videoClipId = path[NativeVideoPathPrefix.Length..].Trim();
                if (!IsValidVideoId(videoClipId))
                {
                    await WritePlainErrorAsync(context.Response, 400, "Invalid video ID", ct).ConfigureAwait(false);
                    return;
                }

                await ProxyMediaStreamAsync(context, videoClipId, isHead: method == "HEAD", isVideo: true, ct).ConfigureAwait(false);
                return;
            }

            if (!path.StartsWith(NativeAudioPathPrefix, StringComparison.Ordinal))
            {
                await WritePlainErrorAsync(context.Response, 404, "Not Found", ct).ConfigureAwait(false);
                return;
            }

            string videoId = path[NativeAudioPathPrefix.Length..].Trim();
            if (!IsValidVideoId(videoId))
            {
                await WritePlainErrorAsync(context.Response, 400, "Invalid video ID", ct).ConfigureAwait(false);
                return;
            }

            await ProxyMediaStreamAsync(context, videoId, isHead: method == "HEAD", isVideo: false, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown or client cancellation
        }
        catch (HttpListenerException)
        {
            // Client disconnected mid-response
        }
        catch (IOException)
        {
            // Stream closed by WebView2 during seek/abort
        }
        catch
        {
            try
            {
                if (context.Response.OutputStream.CanWrite)
                {
                    await WritePlainErrorAsync(context.Response, 502, "Proxy error", ct).ConfigureAwait(false);
                }
            }
            catch
            {
                // Ignore secondary failure on closed response
            }
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch
            {
                // Ignore if already disposed/aborted
            }
        }
    }

    private static bool IsAllowedOriginHeader(string? origin, out string matchedOrigin)
    {
        matchedOrigin = AllowedOrigin;
        if (string.IsNullOrWhiteSpace(origin))
        {
            // Fail closed: callers must treat a missing Origin as unauthorized
            // unless the Referer/token fallback in HandleHttpContextAsync
            // explicitly allows the request.
            return false;
        }

        foreach (string candidate in AllowedOrigins)
        {
            if (string.Equals(origin, candidate, StringComparison.OrdinalIgnoreCase))
            {
                matchedOrigin = candidate;
                return true;
            }
        }

        if (Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) &&
            (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)))
        {
            matchedOrigin = uri.GetLeftPart(UriPartial.Authority);
            return true;
        }

        return false;
    }

    private static bool IsAllowedRefererHeader(string? referer, out string matchedOrigin)
    {
        matchedOrigin = AllowedOrigin;
        if (string.IsNullOrWhiteSpace(referer) ||
            !Uri.TryCreate(referer, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        foreach (string candidate in AllowedOrigins)
        {
            if (string.Equals(uri.GetLeftPart(UriPartial.Authority), candidate, StringComparison.OrdinalIgnoreCase))
            {
                matchedOrigin = candidate;
                return true;
            }
        }

        if ((uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) &&
            (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)))
        {
            matchedOrigin = uri.GetLeftPart(UriPartial.Authority);
            return true;
        }

        return false;
    }

    private static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        string trimmed = host.Trim();
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
        {
            int bracket = trimmed.IndexOf(']');
            if (bracket > 0) trimmed = trimmed[1..bracket];
        }
        else
        {
            int colon = trimmed.LastIndexOf(':');
            if (colon > 0) trimmed = trimmed[..colon];
        }
        return trimmed.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("::1", StringComparison.OrdinalIgnoreCase) ||
               IPAddress.TryParse(trimmed, out IPAddress? ip) && IPAddress.IsLoopback(ip);
    }

    private static bool IsLoopbackRequestHost(HttpListenerRequest request)
    {
        string? hostHeader = request.Headers["Host"];
        if (!string.IsNullOrWhiteSpace(hostHeader) && IsLoopbackHost(hostHeader))
        {
            return true;
        }
        return request.Url is not null && IsLoopbackHost(request.Url.Host);
    }

    private static bool IsLoopbackRemoteEndPoint(HttpListenerRequest request)
    {
        try
        {
            IPEndPoint? remote = request.RemoteEndPoint;
            return remote is not null && IPAddress.IsLoopback(remote.Address);
        }
        catch
        {
            return false;
        }
    }

    private bool HasValidProxyToken(HttpListenerRequest request)
    {
        if (string.IsNullOrEmpty(_accessToken)) return false;
        string? query = request.Url?.Query;
        if (string.IsNullOrEmpty(query) || query.Length < 2) return false;
        string? provided = null;
        foreach (string pair in query.Substring(1).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string key = Uri.UnescapeDataString(pair[..eq].Trim());
            if (string.Equals(key, "k", StringComparison.Ordinal))
            {
                provided = Uri.UnescapeDataString(pair[(eq + 1)..].Trim());
                break;
            }
        }
        if (string.IsNullOrEmpty(provided) || provided.Length != _accessToken.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(provided),
            Encoding.ASCII.GetBytes(_accessToken));
    }

    private static void ApplyCorsHeaders(HttpListenerResponse response, HttpListenerRequest request, bool wildcardOrigin = false)
    {
        // Wildcard CORS (Access-Control-Allow-Origin: *) is intentionally
        // disabled on every loopback route, including WebVideo: the response
        // only ever echoes an allowlisted origin. The wildcardOrigin
        // parameter is retained for call-site compatibility and ignored.
        _ = wildcardOrigin;
        string corsOrigin = AllowedOrigin;
        if (IsAllowedOriginHeader(request.Headers["Origin"], out string matched))
        {
            corsOrigin = matched;
        }
        else if (IsAllowedRefererHeader(request.Headers["Referer"], out string refererMatched))
        {
            corsOrigin = refererMatched;
        }
        response.Headers["Vary"] = "Origin";
        response.Headers["Access-Control-Allow-Origin"] = corsOrigin;
        response.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
        response.Headers["Access-Control-Allow-Headers"] = "Range, Content-Type";
        response.Headers["Access-Control-Expose-Headers"] = "Content-Range, Content-Length, Accept-Ranges";
        response.Headers["Access-Control-Max-Age"] = "3600";
        response.Headers["Cache-Control"] = "no-store";

        if (string.Equals(request.Headers["Access-Control-Request-Private-Network"], "true", StringComparison.OrdinalIgnoreCase))
        {
            response.Headers["Access-Control-Allow-Private-Network"] = "true";
        }
    }

    private static async Task WritePlainErrorAsync(
        HttpListenerResponse response,
        int statusCode,
        string message,
        CancellationToken ct,
        bool wildcardOrigin = false)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        response.StatusCode = statusCode;
        response.ContentType = "text/plain; charset=utf-8";
        // Never emit a wildcard origin (see ApplyCorsHeaders); error bodies
        // only ever echo the default allowlisted origin.
        _ = wildcardOrigin;
        response.Headers["Access-Control-Allow-Origin"] = AllowedOrigin;
        response.Headers["Cache-Control"] = "no-store";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private static bool IsMatchingMidStream(ResolvedAudio candidate, string? expectedMime, long expectedLength)
    {
        if (!string.IsNullOrEmpty(expectedMime) &&
            !string.Equals(candidate.MimeType, expectedMime, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (expectedLength > 0 && candidate.ContentLength > 0 && candidate.ContentLength != expectedLength)
        {
            return false;
        }
        return true;
    }

    private async Task HandlePrefetchRequestAsync(
        HttpListenerContext context,
        string videoId,
        bool isHead,
        CancellationToken ct)
    {
        ApplyCorsHeaders(context.Response, context.Request);
        if (!IsValidVideoId(videoId))
        {
            await WritePlainErrorAsync(context.Response, 400, "Invalid video ID", ct).ConfigureAwait(false);
            return;
        }

        bool alreadyCached = _streamCache.TryGetValue(videoId, out ResolvedAudio? existing) &&
                             existing.ExpiresAtUtc > DateTimeOffset.UtcNow;

        if (!alreadyCached)
        {
            TriggerPrefetch(videoId);
        }
        else if (!_chunkCache.TryGetMetadata(videoId, out _, out _, out _))
        {
            _chunkCache.SetMetadata(videoId, existing!.MimeType, existing.Itag, existing.ContentLength);
        }

        HttpListenerResponse resp = context.Response;
        resp.StatusCode = alreadyCached ? 200 : 202;
        resp.StatusDescription = alreadyCached ? "OK" : "Accepted";
        resp.ContentType = "application/json; charset=utf-8";

        if (isHead)
        {
            resp.ContentLength64 = 0;
            return;
        }

        string json = JsonSerializer.Serialize(new
        {
            success = true,
            status = alreadyCached ? "cached" : "accepted",
            videoId,
            client = alreadyCached ? existing!.ClientKind : null
        });
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private Task ProxyMediaStreamAsync(
        HttpListenerContext context,
        string videoId,
        bool isHead,
        bool isVideo,
        CancellationToken ct)
    {
        ConcurrentDictionary<string, ResolvedAudio> streamCache = isVideo ? _videoStreamCache : _streamCache;
        ActiveTrackChunkCache chunkCache = isVideo ? _videoChunkCache : _chunkCache;
        ClientHealthTracker healthTracker = isVideo ? _videoHealthTracker : _healthTracker;
        string defaultMime = isVideo ? "video/mp4" : "audio/mp4";
        // Video used to opt into wildcard CORS; now allowlist-only like audio.
        bool wildcardOrigin = false;

        Task<ResolvedAudio?> ResolveMedia(bool forceRefresh, IReadOnlySet<string>? excluded) =>
            isVideo
                ? ResolveVideoStreamForProxyAsync(videoId, ct, forceRefresh, excluded)
                : ResolveAudioStreamAsync(videoId, ct, forceRefresh, excludedClients: excluded);

        return ProxyMediaStreamCoreAsync(
            context, videoId, isHead, isVideo, streamCache, chunkCache, healthTracker,
            defaultMime, wildcardOrigin, ResolveMedia, ct);
    }

    private async Task ProxyMediaStreamCoreAsync(
        HttpListenerContext context,
        string videoId,
        bool isHead,
        bool isVideo,
        ConcurrentDictionary<string, ResolvedAudio> streamCache,
        ActiveTrackChunkCache chunkCache,
        ClientHealthTracker healthTracker,
        string defaultMime,
        bool wildcardOrigin,
        Func<bool, IReadOnlySet<string>?, Task<ResolvedAudio?>> resolveMediaAsync,
        CancellationToken ct)
    {
        string? rangeHeader = context.Request.Headers["Range"];
        bool hasClientRange = TryParseByteRangeHeader(rangeHeader, out long clientStart, out long? clientRequestedEnd);
        string? expectedMime = null;
        long expectedLength = -1;

        // 0ms fast path from active 2-track LRU chunk/metadata cache
        if (isHead && !hasClientRange &&
            streamCache.TryGetValue(videoId, out ResolvedAudio? headCached) &&
            headCached.ExpiresAtUtc > DateTimeOffset.UtcNow &&
            chunkCache.TryGetMetadata(videoId, out string cachedHeadMime, out _, out long cachedHeadLen) &&
            cachedHeadLen > 0)
        {
            HttpListenerResponse fastHead = context.Response;
            ApplyCorsHeaders(fastHead, context.Request, wildcardOrigin);
            fastHead.ContentType = string.IsNullOrWhiteSpace(cachedHeadMime) ? defaultMime : cachedHeadMime;
            fastHead.Headers["Accept-Ranges"] = "bytes";
            fastHead.StatusCode = 200;
            fastHead.StatusDescription = "OK";
            fastHead.ContentLength64 = cachedHeadLen;
            return;
        }

        if (hasClientRange)
        {
            long maxCacheReadEnd = clientRequestedEnd.HasValue
                ? Math.Min(clientRequestedEnd.Value, clientStart + MaxProgressiveUpstreamChunkBytes - 1)
                : clientStart + (isVideo ? MaxProgressiveUpstreamChunkBytes : MaxAdaptiveUpstreamChunkBytes) - 1;

            if (chunkCache.TryReadRange(
                    videoId,
                    clientStart,
                    maxCacheReadEnd,
                    out byte[] cachedBytes,
                    out string cachedMime,
                    out _,
                    out long cachedTotal))
            {
                if (cachedTotal > 0 && clientStart >= cachedTotal)
                {
                    HttpListenerResponse r416 = context.Response;
                    ApplyCorsHeaders(r416, context.Request, wildcardOrigin);
                    r416.StatusCode = 416;
                    r416.StatusDescription = "Range Not Satisfiable";
                    r416.Headers["Content-Range"] = $"bytes */{cachedTotal}";
                    r416.ContentLength64 = 0;
                    return;
                }

                HttpListenerResponse cacheResp = context.Response;
                ApplyCorsHeaders(cacheResp, context.Request, wildcardOrigin);
                cacheResp.ContentType = string.IsNullOrWhiteSpace(cachedMime) ? defaultMime : cachedMime;
                cacheResp.Headers["Accept-Ranges"] = "bytes";
                cacheResp.Headers["X-Kurfa-Cache"] = "HIT";
                cacheResp.StatusCode = 206;
                cacheResp.StatusDescription = "Partial Content";
                long cacheRangeEnd = clientStart + cachedBytes.Length - 1;
                string totalStr = cachedTotal > 0
                    ? cachedTotal.ToString(CultureInfo.InvariantCulture)
                    : "*";
                cacheResp.Headers["Content-Range"] = $"bytes {clientStart}-{cacheRangeEnd}/{totalStr}";
                cacheResp.ContentLength64 = cachedBytes.Length;

                if (!isHead)
                {
                    await cacheResp.OutputStream.WriteAsync(cachedBytes, ct).ConfigureAwait(false);
                    await cacheResp.OutputStream.FlushAsync(ct).ConfigureAwait(false);
                }
                return;
            }
        }

        var excludedClients = new HashSet<string>(StringComparer.Ordinal);

        for (int attempt = 0; attempt < MaxRecoveryAttempts; attempt++)
        {
            bool forceRefresh = attempt > 0;

            ResolvedAudio? resolved = await resolveMediaAsync(
                forceRefresh,
                excludedClients.Count > 0 ? excludedClients : null).ConfigureAwait(false);
            if (resolved is null)
            {
                break;
            }

            if (expectedMime is null)
            {
                expectedMime = resolved.MimeType;
                expectedLength = resolved.ContentLength;
            }
            else if (hasClientRange && clientStart > 0 && !IsMatchingMidStream(resolved, expectedMime, expectedLength))
            {
                excludedClients.Add(resolved.ClientKind);
                continue;
            }

            if (!isVideo && resolved.StreamUrl.StartsWith("sabr://", StringComparison.Ordinal))
            {
                if (await TryServeSabrBufferedResponseAsync(context, videoId, resolved, hasClientRange, clientStart, clientRequestedEnd, isHead, ct).ConfigureAwait(false))
                {
                    return;
                }
                excludedClients.Add(resolved.ClientKind);
                streamCache.TryRemove(videoId, out _);
                continue;
            }

            if (isHead && !hasClientRange)
            {
                try
                {
                    using var headCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    headCts.CancelAfter(StreamHeaderTimeout);

                    using var headProbeReq = new HttpRequestMessage(HttpMethod.Get, resolved.StreamUrl);
                    headProbeReq.Headers.TryAddWithoutValidation("User-Agent", resolved.RequestUserAgent);
                    long probeEnd = resolved.ContentLength > 0
                        ? Math.Min(HeadProbeEndByte, resolved.ContentLength - 1)
                        : HeadProbeEndByte;
                    headProbeReq.Headers.TryAddWithoutValidation("Range", $"bytes=0-{probeEnd}");

                    using HttpResponseMessage headUpstream = await _streamHttpClient
                        .SendAsync(headProbeReq, HttpCompletionOption.ResponseHeadersRead, headCts.Token)
                        .ConfigureAwait(false);

                    int headStatus = (int)headUpstream.StatusCode;
                    if (headStatus == 403 || headStatus == 410 || headStatus >= 500)
                    {
                        healthTracker.MarkFailure(resolved.ClientKind, $"HEAD_HTTP_{headStatus}");
                        excludedClients.Add(resolved.ClientKind);
                        streamCache.TryRemove(videoId, out _);
                        continue;
                    }
                    if (headStatus < 200 || headStatus >= 300)
                    {
                        await WritePlainErrorAsync(context.Response, headStatus, "Upstream media error", ct, wildcardOrigin).ConfigureAwait(false);
                        return;
                    }

                    HttpListenerResponse headResp = context.Response;
                    ApplyCorsHeaders(headResp, context.Request, wildcardOrigin);
                    string headMime = headUpstream.Content.Headers.ContentType?.MediaType ?? resolved.MimeType;
                    headResp.ContentType = string.IsNullOrWhiteSpace(headMime) ? defaultMime : headMime;
                    headResp.Headers["Accept-Ranges"] = "bytes";
                    headResp.StatusCode = 200;
                    headResp.StatusDescription = "OK";

                    long resolvedHeadTotal = 0;
                    if (headUpstream.Content.Headers.ContentRange?.Length is long probedTotal && probedTotal > 0)
                    {
                        headResp.ContentLength64 = probedTotal;
                        resolvedHeadTotal = probedTotal;
                    }
                    else if (resolved.ContentLength > 0)
                    {
                        headResp.ContentLength64 = resolved.ContentLength;
                        resolvedHeadTotal = resolved.ContentLength;
                    }
                    else if (headUpstream.Content.Headers.ContentLength is long fallbackHeadLen && fallbackHeadLen >= 0)
                    {
                        headResp.ContentLength64 = fallbackHeadLen;
                        resolvedHeadTotal = fallbackHeadLen;
                    }
                    chunkCache.SetMetadata(videoId, headResp.ContentType, resolved.Itag, resolvedHeadTotal);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    healthTracker.MarkFailure(resolved.ClientKind, "HEAD_EXCEPTION");
                    excludedClients.Add(resolved.ClientKind);
                    streamCache.TryRemove(videoId, out _);
                    continue;
                }
            }

            if (hasClientRange)
            {
                if (resolved.ContentLength > 0 && clientStart >= resolved.ContentLength)
                {
                    HttpListenerResponse r416 = context.Response;
                    ApplyCorsHeaders(r416, context.Request, wildcardOrigin);
                    r416.StatusCode = 416;
                    r416.StatusDescription = "Range Not Satisfiable";
                    r416.Headers["Content-Range"] = $"bytes */{resolved.ContentLength}";
                    r416.ContentLength64 = 0;
                    return;
                }

                long chunkCap = GetUpstreamChunkCapBytes(resolved);
                long maxChunkEnd = clientStart + chunkCap - 1;
                long fetchEnd = clientRequestedEnd.HasValue
                    ? Math.Min(clientRequestedEnd.Value, maxChunkEnd)
                    : maxChunkEnd;
                if (resolved.ContentLength > 0)
                {
                    fetchEnd = Math.Min(fetchEnd, resolved.ContentLength - 1);
                }
                if (fetchEnd < clientStart)
                {
                    fetchEnd = clientStart;
                }

                HttpResponseMessage? upstream = null;
                try
                {
                    using var hdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    hdrCts.CancelAfter(StreamHeaderTimeout);

                    using var upstreamReq = new HttpRequestMessage(HttpMethod.Get, resolved.StreamUrl);
                    upstreamReq.Headers.TryAddWithoutValidation("User-Agent", resolved.RequestUserAgent);
                    upstreamReq.Headers.TryAddWithoutValidation("Range", $"bytes={clientStart}-{fetchEnd}");

                    upstream = await _streamHttpClient
                        .SendAsync(upstreamReq, HttpCompletionOption.ResponseHeadersRead, hdrCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    upstream?.Dispose();
                    throw;
                }
                catch
                {
                    upstream?.Dispose();
                    healthTracker.MarkFailure(resolved.ClientKind, "RANGE_CONNECT_ERROR");
                    excludedClients.Add(resolved.ClientKind);
                    streamCache.TryRemove(videoId, out _);
                    continue;
                }

                using (upstream)
                {
                    int statusCode = (int)upstream.StatusCode;
                    if (statusCode == 403 || statusCode == 410 || statusCode >= 500 || (clientStart > 0 && statusCode == 200))
                    {
                        healthTracker.MarkFailure(resolved.ClientKind, $"RANGE_HTTP_{statusCode}");
                        excludedClients.Add(resolved.ClientKind);
                        streamCache.TryRemove(videoId, out _);
                        continue;
                    }
                    if (statusCode < 200 || statusCode >= 300)
                    {
                        await WritePlainErrorAsync(context.Response, statusCode, "Upstream media error", ct, wildcardOrigin).ConfigureAwait(false);
                        return;
                    }

                    HttpListenerResponse resp = context.Response;
                    ApplyCorsHeaders(resp, context.Request, wildcardOrigin);

                    string contentType = upstream.Content.Headers.ContentType?.MediaType ?? resolved.MimeType;
                    resp.ContentType = string.IsNullOrWhiteSpace(contentType) ? defaultMime : contentType;
                    resp.Headers["Accept-Ranges"] = "bytes";
                    resp.Headers["X-Kurfa-Cache"] = "MISS";
                    resp.Headers["X-Kurfa-Client"] = resolved.ClientKind;
                    resp.StatusCode = statusCode == 206 ? 206 : 200;
                    resp.StatusDescription = resp.StatusCode == 206 ? "Partial Content" : "OK";

                    long? totalKnownLength = upstream.Content.Headers.ContentRange?.Length;
                    if ((!totalKnownLength.HasValue || totalKnownLength.Value <= 0) && resolved.ContentLength > 0)
                    {
                        totalKnownLength = resolved.ContentLength;
                    }
                    if (totalKnownLength.HasValue && totalKnownLength.Value > 0 && expectedLength <= 0)
                    {
                        expectedLength = totalKnownLength.Value;
                    }

                    long declaredContentLength = upstream.Content.Headers.ContentLength ?? (fetchEnd - clientStart + 1);
                    if (resp.StatusCode == 206)
                    {
                        if (upstream.Content.Headers.TryGetValues("Content-Range", out var rangeValues) &&
                            rangeValues.FirstOrDefault() is { Length: > 0 } crHeader)
                        {
                            resp.Headers["Content-Range"] = crHeader;
                        }
                        else if (totalKnownLength.HasValue && totalKnownLength.Value > 0)
                        {
                            long rangeEnd = Math.Min(fetchEnd, totalKnownLength.Value - 1);
                            resp.Headers["Content-Range"] = $"bytes {clientStart}-{rangeEnd}/{totalKnownLength.Value}";
                        }
                    }
                    if (declaredContentLength >= 0)
                    {
                        resp.ContentLength64 = declaredContentLength;
                    }

                    long metadataTotal = totalKnownLength ?? resolved.ContentLength;
                    chunkCache.SetMetadata(videoId, resp.ContentType, resolved.Itag, metadataTotal);

                    if (isHead)
                    {
                        return;
                    }

                    long bytesSentThisChunk = 0;
                    long remainingEnd = clientStart + Math.Max(0, declaredContentLength) - 1;
                    if (remainingEnd < clientStart) remainingEnd = fetchEnd;

                    ResolvedAudio activeChunkMedia = resolved;
                    HttpResponseMessage? activeResponse = upstream;
                    bool detachInitial = false;

                    for (int midRecovery = 0; midRecovery < MaxRecoveryAttempts; midRecovery++)
                    {
                        long segmentStartOffset = clientStart + bytesSentThisChunk;
                        using var teeBuffer = new MemoryStream((int)Math.Min(Math.Max(1, remainingEnd - segmentStartOffset + 1), MaxProgressiveUpstreamChunkBytes));
                        try
                        {
                            HttpResponseMessage currentResp;
                            if (midRecovery == 0)
                            {
                                currentResp = activeResponse!;
                            }
                            else
                            {
                                if (segmentStartOffset > remainingEnd) break;

                                healthTracker.MarkFailure(activeChunkMedia.ClientKind, "MID_CHUNK_RECOVERY");
                                excludedClients.Add(activeChunkMedia.ClientKind);
                                streamCache.TryRemove(videoId, out _);

                                ResolvedAudio? fresh = await resolveMediaAsync(true, excludedClients).ConfigureAwait(false);
                                if (fresh is null)
                                {
                                    break;
                                }
                                if (!IsMatchingMidStream(fresh, expectedMime, expectedLength))
                                {
                                    excludedClients.Add(fresh.ClientKind);
                                    continue;
                                }
                                activeChunkMedia = fresh;

                                using var recHdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                recHdrCts.CancelAfter(StreamHeaderTimeout);
                                using var recReq = new HttpRequestMessage(HttpMethod.Get, activeChunkMedia.StreamUrl);
                                recReq.Headers.TryAddWithoutValidation("User-Agent", activeChunkMedia.RequestUserAgent);
                                recReq.Headers.TryAddWithoutValidation("Range", $"bytes={segmentStartOffset}-{remainingEnd}");
                                currentResp = await _streamHttpClient
                                    .SendAsync(recReq, HttpCompletionOption.ResponseHeadersRead, recHdrCts.Token)
                                    .ConfigureAwait(false);
                                int recStatus = (int)currentResp.StatusCode;
                                if (recStatus != 206 && !(segmentStartOffset == 0 && recStatus == 200))
                                {
                                    currentResp.Dispose();
                                    healthTracker.MarkFailure(activeChunkMedia.ClientKind, $"MID_CHUNK_HTTP_{recStatus}");
                                    continue;
                                }
                            }

                            try
                            {
                                await using Stream upstreamStream = await currentResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                                byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
                                try
                                {
                                    while (true)
                                    {
                                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                        readCts.CancelAfter(StreamReadIdleTimeout);
                                        int read = await upstreamStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                                        if (read <= 0) break;
                                        await resp.OutputStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                                        if (teeBuffer.Length + read <= MaxProgressiveUpstreamChunkBytes)
                                        {
                                            teeBuffer.Write(buffer, 0, read);
                                        }
                                        bytesSentThisChunk += read;
                                    }
                                }
                                finally
                                {
                                    ArrayPool<byte>.Shared.Return(buffer);
                                }
                            }
                            finally
                            {
                                if (teeBuffer.Length > 0)
                                {
                                    chunkCache.StoreChunk(
                                        videoId,
                                        resp.ContentType ?? activeChunkMedia.MimeType,
                                        activeChunkMedia.Itag,
                                        metadataTotal,
                                        segmentStartOffset,
                                        teeBuffer.GetBuffer().AsSpan(0, (int)teeBuffer.Length));
                                }
                                if (midRecovery > 0)
                                {
                                    currentResp.Dispose();
                                }
                            }

                            detachInitial = true;
                            break;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (HttpListenerException)
                        {
                            throw;
                        }
                        catch
                        {
                            if (midRecovery == MaxRecoveryAttempts - 1)
                            {
                                throw;
                            }
                        }
                    }

                    if (detachInitial)
                    {
                        await resp.OutputStream.FlushAsync(ct).ConfigureAwait(false);
                        return;
                    }
                    return;
                }
            }

            // Full GET without Range header: stream in sequential bounded chunks so CDN never returns 403
            long fullChunkCap = GetUpstreamChunkCapBytes(resolved);
            long offset = 0;
            long totalLength = resolved.ContentLength;
            bool headersSent = false;
            bool retryFromScratch = false;
            ResolvedAudio activeStreamMedia = resolved;

            while (true)
            {
                long chunkEnd = offset + fullChunkCap - 1;
                if (totalLength > 0)
                {
                    chunkEnd = Math.Min(chunkEnd, totalLength - 1);
                }

                // Serve full-GET chunk directly from LRU cache when already buffered
                if (chunkCache.TryReadRange(
                        videoId,
                        offset,
                        chunkEnd,
                        out byte[] cachedChunk,
                        out string cachedChunkMime,
                        out _,
                        out long cachedChunkTotal))
                {
                    if (cachedChunkTotal > 0 && totalLength <= 0)
                    {
                        totalLength = cachedChunkTotal;
                    }
                    if (!headersSent)
                    {
                        HttpListenerResponse resp = context.Response;
                        ApplyCorsHeaders(resp, context.Request, wildcardOrigin);
                        resp.ContentType = string.IsNullOrWhiteSpace(cachedChunkMime) ? defaultMime : cachedChunkMime;
                        resp.Headers["Accept-Ranges"] = "bytes";
                        resp.Headers["X-Kurfa-Cache"] = "HIT";
                        resp.StatusCode = 200;
                        resp.StatusDescription = "OK";
                        if (totalLength > 0)
                        {
                            resp.ContentLength64 = totalLength;
                        }
                        expectedMime = resp.ContentType;
                        headersSent = true;
                    }

                    await context.Response.OutputStream.WriteAsync(cachedChunk, ct).ConfigureAwait(false);
                    offset += cachedChunk.Length;
                    if (totalLength > 0 && offset >= totalLength)
                    {
                        await context.Response.OutputStream.FlushAsync(ct).ConfigureAwait(false);
                        return;
                    }
                    continue;
                }

                HttpResponseMessage? chunkUpstream = null;
                bool chunkSuccess = false;
                for (int chunkAttempt = 0; chunkAttempt < MaxRecoveryAttempts; chunkAttempt++)
                {
                    if (chunkAttempt > 0)
                    {
                        streamCache.TryRemove(videoId, out _);
                        ResolvedAudio? refreshed = await resolveMediaAsync(true, excludedClients).ConfigureAwait(false);
                        if (refreshed is null)
                        {
                            break;
                        }
                        if (headersSent && !IsMatchingMidStream(refreshed, expectedMime, totalLength))
                        {
                            excludedClients.Add(refreshed.ClientKind);
                            continue;
                        }
                        activeStreamMedia = refreshed;
                    }

                    try
                    {
                        using var chunkHdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        chunkHdrCts.CancelAfter(StreamHeaderTimeout);
                        using var chunkReq = new HttpRequestMessage(HttpMethod.Get, activeStreamMedia.StreamUrl);
                        chunkReq.Headers.TryAddWithoutValidation("User-Agent", activeStreamMedia.RequestUserAgent);
                        chunkReq.Headers.TryAddWithoutValidation("Range", $"bytes={offset}-{chunkEnd}");

                        chunkUpstream = await _streamHttpClient
                            .SendAsync(chunkReq, HttpCompletionOption.ResponseHeadersRead, chunkHdrCts.Token)
                            .ConfigureAwait(false);

                        int statusCode = (int)chunkUpstream.StatusCode;
                        if (statusCode == 403 || statusCode == 410 || statusCode >= 500 || (offset > 0 && statusCode == 200))
                        {
                            chunkUpstream.Dispose();
                            chunkUpstream = null;
                            healthTracker.MarkFailure(activeStreamMedia.ClientKind, $"FULL_CHUNK_HTTP_{statusCode}");
                            excludedClients.Add(activeStreamMedia.ClientKind);
                            streamCache.TryRemove(videoId, out _);
                            continue;
                        }
                        if (statusCode < 200 || statusCode >= 300)
                        {
                            if (!headersSent)
                            {
                                chunkUpstream.Dispose();
                                await WritePlainErrorAsync(context.Response, statusCode, "Upstream media error", ct, wildcardOrigin).ConfigureAwait(false);
                                return;
                            }
                            chunkUpstream.Dispose();
                            chunkUpstream = null;
                            break;
                        }

                        chunkSuccess = true;
                        break;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        chunkUpstream?.Dispose();
                        throw;
                    }
                    catch
                    {
                        chunkUpstream?.Dispose();
                        chunkUpstream = null;
                        healthTracker.MarkFailure(activeStreamMedia.ClientKind, "FULL_CHUNK_EXCEPTION");
                        excludedClients.Add(activeStreamMedia.ClientKind);
                        streamCache.TryRemove(videoId, out _);
                    }
                }

                if (!chunkSuccess || chunkUpstream is null)
                {
                    if (!headersSent)
                    {
                        retryFromScratch = attempt == 0;
                    }
                    break;
                }

                using (chunkUpstream)
                {
                    int statusCode = (int)chunkUpstream.StatusCode;
                    if (chunkUpstream.Content.Headers.ContentRange?.Length is long crTotal && crTotal > 0)
                    {
                        totalLength = crTotal;
                    }

                    if (!headersSent)
                    {
                        HttpListenerResponse resp = context.Response;
                        ApplyCorsHeaders(resp, context.Request, wildcardOrigin);
                        string contentType = chunkUpstream.Content.Headers.ContentType?.MediaType ?? activeStreamMedia.MimeType;
                        resp.ContentType = string.IsNullOrWhiteSpace(contentType) ? defaultMime : contentType;
                        resp.Headers["Accept-Ranges"] = "bytes";
                        resp.StatusCode = 200;
                        resp.StatusDescription = "OK";
                        if (totalLength > 0)
                        {
                            resp.ContentLength64 = totalLength;
                        }
                        expectedMime = resp.ContentType;
                        chunkCache.SetMetadata(videoId, resp.ContentType, activeStreamMedia.Itag, totalLength);
                        headersSent = true;
                    }

                    long writtenInChunk = 0;
                    long chunkStartOffset = offset;
                    using var chunkTee = new MemoryStream((int)Math.Min(fullChunkCap, MaxProgressiveUpstreamChunkBytes));
                    try
                    {
                        await using Stream upstreamStream = await chunkUpstream.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
                        try
                        {
                            while (true)
                            {
                                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                readCts.CancelAfter(StreamReadIdleTimeout);
                                int read = await upstreamStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                                if (read <= 0) break;
                                await context.Response.OutputStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                                if (chunkTee.Length + read <= MaxProgressiveUpstreamChunkBytes)
                                {
                                    chunkTee.Write(buffer, 0, read);
                                }
                                writtenInChunk += read;
                            }
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                            if (chunkTee.Length > 0)
                            {
                                chunkCache.StoreChunk(
                                    videoId,
                                    expectedMime ?? activeStreamMedia.MimeType,
                                    activeStreamMedia.Itag,
                                    totalLength,
                                    chunkStartOffset,
                                    chunkTee.GetBuffer().AsSpan(0, (int)chunkTee.Length));
                            }
                        }
                        await context.Response.OutputStream.FlushAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (HttpListenerException)
                    {
                        throw;
                    }
                    catch
                    {
                        healthTracker.MarkFailure(activeStreamMedia.ClientKind, "FULL_READ_DROP");
                        excludedClients.Add(activeStreamMedia.ClientKind);
                        streamCache.TryRemove(videoId, out _);

                        if (writtenInChunk <= 0)
                        {
                            break;
                        }
                        offset += writtenInChunk;
                        if (totalLength > 0 && offset >= totalLength)
                        {
                            break;
                        }
                        ResolvedAudio? recovered = await resolveMediaAsync(true, excludedClients).ConfigureAwait(false);
                        if (recovered is null || !IsMatchingMidStream(recovered, expectedMime, totalLength))
                        {
                            break;
                        }
                        activeStreamMedia = recovered;
                        continue;
                    }

                    if (writtenInChunk <= 0 || statusCode == 200)
                    {
                        break;
                    }
                    offset += writtenInChunk;
                    if (totalLength > 0 && offset >= totalLength)
                    {
                        break;
                    }
                }
            }

            if (retryFromScratch)
            {
                continue;
            }
            if (headersSent)
            {
                return;
            }
        }

        await WritePlainErrorAsync(context.Response, 502, isVideo ? "Video stream unavailable" : "Audio stream unavailable", ct, wildcardOrigin).ConfigureAwait(false);
    }

    private static bool TryParseByteRangeHeader(string? rangeHeader, out long start, out long? end)
    {
        start = 0;
        end = null;
        if (string.IsNullOrWhiteSpace(rangeHeader))
        {
            return false;
        }
        string trimmed = rangeHeader.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string spec = trimmed["bytes=".Length..].Trim();
        int commaIdx = spec.IndexOf(',');
        if (commaIdx >= 0)
        {
            spec = spec[..commaIdx].Trim();
        }
        int dashIdx = spec.IndexOf('-');
        if (dashIdx <= 0)
        {
            return false;
        }
        if (!long.TryParse(spec[..dashIdx].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out start) || start < 0)
        {
            return false;
        }
        string endPart = spec[(dashIdx + 1)..].Trim();
        if (!string.IsNullOrEmpty(endPart))
        {
            if (!long.TryParse(endPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedEnd) || parsedEnd < start)
            {
                return false;
            }
            end = parsedEnd;
        }
        return true;
    }

    private static readonly JsonSerializerOptions PlayerPayloadJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<ResolvedAudio?> ResolveAudioStreamAsync(
        string? videoId,
        CancellationToken ct = default,
        bool forceRefresh = false,
        bool preferAlternateClient = false,
        IReadOnlySet<string>? excludedClients = null)
    {
        if (!IsValidVideoId(videoId))
        {
            return null;
        }
        string cleanId = videoId!;

        if (!forceRefresh &&
            (excludedClients is null || excludedClients.Count == 0) &&
            _streamCache.TryGetValue(cleanId, out ResolvedAudio? cached))
        {
            if (cached.ExpiresAtUtc > DateTimeOffset.UtcNow && _healthTracker.IsHealthy(cached.ClientKind))
            {
                return cached;
            }
            _streamCache.TryRemove(cleanId, out _);
        }

        string excludedKey = excludedClients is { Count: > 0 }
            ? string.Join(',', excludedClients.OrderBy(static x => x, StringComparer.Ordinal))
            : string.Empty;
        // Coalesce concurrent resolutions for the same videoId so parallel range probes don't hit YouTube multiple times
        string inflightKey = $"{cleanId}:{(forceRefresh ? '1' : '0')}:{(preferAlternateClient ? '1' : '0')}:{excludedKey}";
        Task<ResolvedAudio?> task = _inflightResolutions.GetOrAdd(
            inflightKey,
            _ => ResolveAudioStreamCoreAsync(cleanId, forceRefresh, preferAlternateClient, excludedClients, _cts.Token)
        );
        try
        {
            return await task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _inflightResolutions.TryRemove(new KeyValuePair<string, Task<ResolvedAudio?>>(inflightKey, task));
        }
    }

    private static long GetUpstreamChunkCapBytes(ResolvedAudio media)
    {
        if (media.Itag is 18 or 22 ||
            media.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return MaxProgressiveUpstreamChunkBytes;
        }
        return MaxAdaptiveUpstreamChunkBytes;
    }

    private async Task<ResolvedAudio?> ResolveAudioStreamCoreAsync(
        string cleanId,
        bool forceRefresh,
        bool preferAlternateClient,
        IReadOnlySet<string>? excludedClients,
        CancellationToken ct)
    {
        List<PlaybackClientProfile> candidates = _healthTracker.GetOrderedCandidates(AudioPlaybackClients, excludedClients);
        if (preferAlternateClient && candidates.Count > 1)
        {
            // Rotate first candidate to the back when caller explicitly requests an alternate client
            PlaybackClientProfile first = candidates[0];
            candidates.RemoveAt(0);
            candidates.Add(first);
        }

        ResolvedAudio? resolved = null;
        foreach (PlaybackClientProfile profile in candidates)
        {
            resolved = await ResolveViaClientProfileAsync(cleanId, profile, forceRefreshVisitor: forceRefresh, ct).ConfigureAwait(false);
            if (resolved is not null)
            {
                break;
            }
        }

        if (resolved is null && (excludedClients is null || !excludedClients.Contains("SABR")))
        {
            resolved = await TryResolveSabrFallbackAsync(cleanId, ct).ConfigureAwait(false);
        }

        if (resolved is not null)
        {
            PruneStreamCacheIfNeeded();
            _streamCache[cleanId] = resolved;
            _chunkCache.SetMetadata(cleanId, resolved.MimeType, resolved.Itag, resolved.ContentLength);
        }
        return resolved;
    }

    private async Task<(Dictionary<string, object?>? Payload, string? VisitorData, string? PoToken)> BuildPlayerRequestPayloadAsync(
        string videoId,
        PlaybackClientProfile profile,
        bool forceRefreshVisitor,
        bool includePoToken,
        ClientHealthTracker healthTracker,
        CancellationToken ct)
    {
        string? visitorData = null;
        if (profile.RequiresVisitorData)
        {
            visitorData = await ResolveVisitorDataAsync(forceRefreshVisitor, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(visitorData))
            {
                visitorData = await ResolveVisitorDataAsync(forceRefresh: true, ct).ConfigureAwait(false);
            }
            if (string.IsNullOrWhiteSpace(visitorData))
            {
                healthTracker.MarkFailure(profile.Id, "NO_VISITOR_DATA");
                return (null, null, null);
            }
        }
        else if (profile.IncludeVisitorDataIfAvailable)
        {
            visitorData = forceRefreshVisitor
                ? await ResolveVisitorDataAsync(forceRefresh: true, ct).ConfigureAwait(false)
                : (_visitorDataExpiresAtUtc > DateTimeOffset.UtcNow ? _visitorData : null);
        }

        string? poToken = null;
        if (includePoToken && string.Equals(profile.Id, "WEB_REMIX", StringComparison.Ordinal))
        {
            poToken = await ResolvePoTokenAsync(videoId, visitorData, forceRefreshVisitor, ct).ConfigureAwait(false);
        }

        var clientObj = new Dictionary<string, object?>(12)
        {
            ["clientName"] = profile.ClientName,
            ["clientVersion"] = profile.ClientVersion,
            ["hl"] = "tr",
            ["gl"] = "TR"
        };
        if (profile.IncludeUserAgentInContext) clientObj["userAgent"] = profile.UserAgent;
        if (!string.IsNullOrEmpty(profile.OsName)) clientObj["osName"] = profile.OsName;
        if (!string.IsNullOrEmpty(profile.OsVersion)) clientObj["osVersion"] = profile.OsVersion;
        if (!string.IsNullOrEmpty(profile.DeviceMake)) clientObj["deviceMake"] = profile.DeviceMake;
        if (!string.IsNullOrEmpty(profile.DeviceModel)) clientObj["deviceModel"] = profile.DeviceModel;
        if (!string.IsNullOrEmpty(profile.Platform)) clientObj["platform"] = profile.Platform;
        if (profile.AndroidSdkVersion.HasValue) clientObj["androidSdkVersion"] = profile.AndroidSdkVersion.Value;
        if (!string.IsNullOrEmpty(visitorData)) clientObj["visitorData"] = visitorData;

        var payloadObj = new Dictionary<string, object?>(5)
        {
            ["context"] = new Dictionary<string, object?>(1) { ["client"] = clientObj },
            ["videoId"] = videoId
        };
        if (profile.IncludeContentFlags)
        {
            payloadObj["contentCheckOk"] = true;
            payloadObj["racyCheckOk"] = true;
        }
        if (!string.IsNullOrEmpty(poToken))
        {
            payloadObj["serviceIntegrityDimensions"] = new Dictionary<string, object?>(1)
            {
                ["poToken"] = poToken
            };
        }

        return (payloadObj, visitorData, poToken);
    }

    private async Task<ResolvedAudio?> ResolveViaClientProfileAsync(
        string videoId,
        PlaybackClientProfile profile,
        bool forceRefreshVisitor,
        CancellationToken ct)
    {
        var (payloadObj, visitorData, poToken) = await BuildPlayerRequestPayloadAsync(
            videoId, profile, forceRefreshVisitor, includePoToken: true, _healthTracker, ct).ConfigureAwait(false);
        if (payloadObj is null)
        {
            return null;
        }

        return await ResolveViaPlayerClientAsync(videoId, profile, payloadObj, visitorData, poToken, ct).ConfigureAwait(false);
    }

    private async Task<ResolvedAudio?> TryVerifyStreamRangeAsync(ResolvedAudio? candidate, CancellationToken ct)
    {
        if (candidate is null || string.IsNullOrEmpty(candidate.StreamUrl))
        {
            return null;
        }
        try
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(ProbeTimeout);

            using var req = new HttpRequestMessage(HttpMethod.Get, candidate.StreamUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", candidate.RequestUserAgent);
            req.Headers.TryAddWithoutValidation("Range", $"bytes=0-{HeadProbeEndByte}");

            using HttpResponseMessage resp = await _streamHttpClient
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, probeCts.Token)
                .ConfigureAwait(false);

            int code = (int)resp.StatusCode;
            if (code != 200 && code != 206)
            {
                return null;
            }

            long resolvedLength = candidate.ContentLength;
            if (resolvedLength <= 0 && resp.Content.Headers.ContentRange?.Length is long crLen && crLen > 0)
            {
                resolvedLength = crLen;
            }
            else if (resolvedLength <= 0 && code == 200 && resp.Content.Headers.ContentLength is long cl && cl > 0)
            {
                resolvedLength = cl;
            }

            // Un-PoTokenized adaptive audio streams often succeed at bytes=0-1023 but 403 at >= 1 MB.
            // Verify a range past the 1 MB boundary before accepting so playback never fails mid-track or on Range: bytes=0-.
            if (resolvedLength > TailProbeStartByte)
            {
                long tailEnd = Math.Min(TailProbeEndByte, resolvedLength - 1);
                using var tailReq = new HttpRequestMessage(HttpMethod.Get, candidate.StreamUrl);
                tailReq.Headers.TryAddWithoutValidation("User-Agent", candidate.RequestUserAgent);
                tailReq.Headers.TryAddWithoutValidation("Range", $"bytes={TailProbeStartByte}-{tailEnd}");

                using HttpResponseMessage tailResp = await _streamHttpClient
                    .SendAsync(tailReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token)
                    .ConfigureAwait(false);

                int tailCode = (int)tailResp.StatusCode;
                if (tailCode != 200 && tailCode != 206)
                {
                    return null;
                }
            }

            return resolvedLength != candidate.ContentLength
                ? candidate with { ContentLength = resolvedLength }
                : candidate;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private void PruneStreamCacheIfNeeded()
    {
        if (_streamCache.Count < MaxStreamCacheEntries)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var kvp in _streamCache)
        {
            if (kvp.Value.ExpiresAtUtc <= now)
            {
                _streamCache.TryRemove(kvp.Key, out _);
            }
        }

        if (_streamCache.Count >= MaxStreamCacheEntries)
        {
            _streamCache.Clear();
        }
    }

    private async Task<string?> ResolveVisitorDataAsync(bool forceRefresh, CancellationToken ct)
    {
        if (!forceRefresh && !string.IsNullOrEmpty(_visitorData) && _visitorDataExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            return _visitorData;
        }

        await _visitorSemaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && !string.IsNullOrEmpty(_visitorData) && _visitorDataExpiresAtUtc > DateTimeOffset.UtcNow)
            {
                return _visitorData;
            }

            // 1) Fast path: /youtubei/v1/visitor_id
            string? vd = await FetchVisitorIdEndpointAsync(ct).ConfigureAwait(false);

            // 2) Fallback: www.youtube.com/sw.js_data
            if (string.IsNullOrWhiteSpace(vd))
            {
                vd = await FetchServiceWorkerVisitorDataAsync(ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(vd))
            {
                _visitorData = vd;
                _visitorDataExpiresAtUtc = DateTimeOffset.UtcNow + VisitorDataTtl;
                return _visitorData;
            }
        }
        catch
        {
            // Keep existing visitorData if network fails
        }
        finally
        {
            _visitorSemaphore.Release();
        }
        return _visitorData;
    }

    private async Task<string?> FetchVisitorIdEndpointAsync(CancellationToken ct)
    {
        try
        {
            var body = new
            {
                context = new
                {
                    client = new
                    {
                        clientName = "WEB_REMIX",
                        clientVersion = WebRemixClientVersion,
                        hl = "tr",
                        gl = "TR"
                    }
                }
            };
            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                "https://music.youtube.com/youtubei/v1/visitor_id?prettyPrint=false")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", WebUserAgent);
            req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
            req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");

            using var visitorCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            visitorCts.CancelAfter(VisitorDataTimeout);
            using HttpResponseMessage res = await _apiHttpClient.SendAsync(req, visitorCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            await using Stream bodyStream = await res.Content.ReadAsStreamAsync(visitorCts.Token).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: visitorCts.Token).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("responseContext", out JsonElement rc) &&
                rc.ValueKind == JsonValueKind.Object)
            {
                string vd = GetString(rc, "visitorData");
                if (!string.IsNullOrWhiteSpace(vd))
                {
                    return vd;
                }
            }
        }
        catch
        {
            // Fall back to sw.js_data
        }
        return null;
    }

    private async Task<string?> FetchServiceWorkerVisitorDataAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com/sw.js_data");
            req.Headers.TryAddWithoutValidation("User-Agent", WebUserAgent);

            using var visitorCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            visitorCts.CancelAfter(VisitorDataTimeout);
            using HttpResponseMessage res = await _apiHttpClient.SendAsync(req, visitorCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            string raw = await res.Content.ReadAsStringAsync(visitorCts.Token).ConfigureAwait(false);
            if (raw.StartsWith(")]}'", StringComparison.Ordinal))
            {
                raw = raw[4..].TrimStart();
            }

            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                JsonElement n0 = root[0];
                if (n0.ValueKind == JsonValueKind.Array && n0.GetArrayLength() > 2)
                {
                    JsonElement n2 = n0[2];
                    if (n2.ValueKind == JsonValueKind.Array && n2.GetArrayLength() > 0)
                    {
                        JsonElement n20 = n2[0];
                        if (n20.ValueKind == JsonValueKind.Array && n20.GetArrayLength() > 0)
                        {
                            JsonElement n200 = n20[0];
                            if (n200.ValueKind == JsonValueKind.Array && n200.GetArrayLength() > 13 &&
                                n200[13].ValueKind == JsonValueKind.String)
                            {
                                string? vd = n200[13].GetString();
                                if (!string.IsNullOrWhiteSpace(vd))
                                {
                                    return vd;
                                }
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore sw.js_data error
        }
        return null;
    }

    private async Task<ResolvedAudio?> ResolveViaPlayerClientAsync(
        string videoId,
        PlaybackClientProfile profile,
        object payloadObj,
        string? visitorData,
        string? poToken,
        CancellationToken ct)
    {
        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(ApiRequestTimeout);

            string endpointUrl = profile.UseMusicPlayerEndpoint
                ? "https://music.youtube.com/youtubei/v1/player?prettyPrint=false"
                : "https://www.youtube.com/youtubei/v1/player?prettyPrint=false";
            string jsonBody = JsonSerializer.Serialize(payloadObj, PlayerPayloadJsonOptions);

            using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgent);
            req.Headers.TryAddWithoutValidation("X-Goog-FieldMask", PlayerFieldMask);
            if (!string.IsNullOrEmpty(profile.ClientId))
            {
                req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", profile.ClientId);
            }
            if (!string.IsNullOrEmpty(profile.ClientVersion))
            {
                req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", profile.ClientVersion);
            }
            if (!string.IsNullOrEmpty(visitorData))
            {
                req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitorData);
            }
            if (profile.UseMusicPlayerEndpoint)
            {
                req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
                req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");
            }

            using HttpResponseMessage res = await _apiHttpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                _healthTracker.MarkFailure(profile.Id, $"PLAYER_HTTP_{(int)res.StatusCode}");
                return null;
            }

            await using Stream bodyStream = await res.Content.ReadAsStreamAsync(reqCts.Token).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: reqCts.Token).ConfigureAwait(false);

            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("playabilityStatus", out JsonElement playability) &&
                playability.ValueKind == JsonValueKind.Object)
            {
                string status = GetString(playability, "status");
                if (!string.IsNullOrEmpty(status) &&
                    !string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase))
                {
                    _healthTracker.MarkFailure(profile.Id, $"PLAYABILITY_{status}");
                    return null;
                }
            }

            if (!root.TryGetProperty("streamingData", out JsonElement streamingData) ||
                streamingData.ValueKind != JsonValueKind.Object)
            {
                _healthTracker.MarkFailure(profile.Id, "NO_STREAMING_DATA");
                return null;
            }

            string title = string.Empty;
            string artist = string.Empty;
            long durationSec = 0;
            if (root.TryGetProperty("videoDetails", out JsonElement details) && details.ValueKind == JsonValueKind.Object)
            {
                title = GetString(details, "title");
                artist = GetString(details, "author");
                string lenStr = GetString(details, "lengthSeconds");
                _ = long.TryParse(lenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out durationSec);
            }

            string serverAbrStreamingUrl = GetString(streamingData, "serverAbrStreamingUrl");
            string? ustreamerConfig = ExtractUstreamerConfig(root);

            ResolvedAudio? adaptiveCandidate = null;
            int sabrItag = 0;
            string sabrMime = "audio/mp4";
            long sabrClen = 0;
            long sabrLmt = 0;
            long sabrApproxDurMs = durationSec > 0 ? durationSec * 1000L : 0;
            int sabrBitrate = 0;
            int sabrBestMetaScore = int.MinValue;

            if (streamingData.TryGetProperty("adaptiveFormats", out JsonElement adaptiveFormats) &&
                adaptiveFormats.ValueKind == JsonValueKind.Array)
            {
                string? bestUrl = null;
                string bestMime = "audio/mp4";
                int bestItag = 0;
                long bestContentLength = 0;
                int bestScore = int.MinValue;

                foreach (JsonElement format in adaptiveFormats.EnumerateArray())
                {
                    if (format.ValueKind != JsonValueKind.Object) continue;

                    string mime = GetString(format, "mimeType");
                    if (!mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    int itag = GetInt32(format, "itag");
                    int bitrate = GetInt32(format, "bitrate");
                    long clen = 0;
                    string clenStr = GetString(format, "contentLength");
                    if (!string.IsNullOrEmpty(clenStr))
                    {
                        _ = long.TryParse(clenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out clen);
                    }
                    long lmt = 0;
                    string lmtStr = GetString(format, "lastModified");
                    if (!string.IsNullOrEmpty(lmtStr))
                    {
                        _ = long.TryParse(lmtStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out lmt);
                    }
                    long approxDurMs = 0;
                    string approxStr = GetString(format, "approxDurationMs");
                    if (!string.IsNullOrEmpty(approxStr))
                    {
                        _ = long.TryParse(approxStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out approxDurMs);
                    }

                    int score = 0;
                    if (itag == 140) score += 2000;
                    else if (itag == 251) score += 1500;
                    else if (mime.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase)) score += 500;
                    else if (mime.StartsWith("audio/webm", StringComparison.OrdinalIgnoreCase)) score += 300;

                    if (bitrate is >= 96_000 and <= 192_000) score += 200;
                    else if (bitrate > 192_000) score += 120;

                    int semiIdx = mime.IndexOf(';');
                    string cleanMime = semiIdx > 0 ? mime[..semiIdx].Trim() : mime.Trim();

                    if (score > sabrBestMetaScore)
                    {
                        sabrBestMetaScore = score;
                        sabrItag = itag;
                        sabrMime = cleanMime;
                        sabrClen = clen;
                        sabrLmt = lmt;
                        if (approxDurMs > 0) sabrApproxDurMs = approxDurMs;
                        sabrBitrate = bitrate;
                    }

                    string url = GetString(format, "url");
                    if (profile.SupportsAdaptive && !string.IsNullOrEmpty(url) && score > bestScore)
                    {
                        bestScore = score;
                        bestUrl = url;
                        bestItag = itag;
                        bestContentLength = clen;
                        bestMime = cleanMime;
                    }
                }

                if (!string.IsNullOrEmpty(bestUrl))
                {
                    if (!string.IsNullOrEmpty(poToken) && !bestUrl.Contains("pot=", StringComparison.Ordinal))
                    {
                        bestUrl += (bestUrl.Contains('?', StringComparison.Ordinal) ? "&pot=" : "?pot=") + Uri.EscapeDataString(poToken);
                    }
                    adaptiveCandidate = new ResolvedAudio(
                        videoId, bestUrl, bestMime, bestItag, bestContentLength,
                        title, artist, durationSec, profile.UserAgent, profile.Id, DateTimeOffset.UtcNow.Add(StreamCacheTtl));
                }
            }

            if (!string.IsNullOrEmpty(serverAbrStreamingUrl))
            {
                _sabrBootstraps[videoId] = new SabrFallbackClient.SabrBootstrapInfo(
                    videoId,
                    serverAbrStreamingUrl,
                    ustreamerConfig,
                    poToken,
                    visitorData,
                    title,
                    artist,
                    durationSec,
                    sabrItag > 0 ? sabrItag : 140,
                    sabrMime,
                    sabrClen,
                    sabrLmt,
                    sabrApproxDurMs,
                    sabrBitrate);
            }

            if (adaptiveCandidate is not null)
            {
                ResolvedAudio? verifiedAdaptive = await TryVerifyStreamRangeAsync(adaptiveCandidate, ct).ConfigureAwait(false);
                if (verifiedAdaptive is not null)
                {
                    _healthTracker.MarkSuccess(profile.Id);
                    return verifiedAdaptive;
                }
            }

            // Fallback to muxed progressive MP4 (itag=18/22) from the same player response when adaptive audio is 1MB/PoToken-locked.
            if (profile.SupportsProgressive &&
                streamingData.TryGetProperty("formats", out JsonElement progressiveFormats) &&
                progressiveFormats.ValueKind == JsonValueKind.Array)
            {
                string? progUrl = null;
                string progMime = "video/mp4";
                int progItag = 0;
                long progContentLength = 0;
                int progScore = int.MinValue;

                foreach (JsonElement format in progressiveFormats.EnumerateArray())
                {
                    if (format.ValueKind != JsonValueKind.Object) continue;
                    string mime = GetString(format, "mimeType");
                    string url = GetString(format, "url");
                    if ((!mime.StartsWith("video/mp4", StringComparison.OrdinalIgnoreCase) &&
                         !mime.StartsWith("video/webm", StringComparison.OrdinalIgnoreCase)) ||
                        string.IsNullOrEmpty(url))
                    {
                        continue;
                    }

                    int itag = GetInt32(format, "itag");
                    int height = GetInt32(format, "height");
                    long clen = 0;
                    string clenStr = GetString(format, "contentLength");
                    if (!string.IsNullOrEmpty(clenStr))
                    {
                        _ = long.TryParse(clenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out clen);
                    }

                    // Prefer 360p itag=18 for fastest audio-only playback bandwidth, fall back to 720p itag=22
                    int score = mime.StartsWith("video/mp4", StringComparison.OrdinalIgnoreCase) ? 500 : 0;
                    if (itag == 18) score += 2000;
                    else if (itag == 22) score += 1000;
                    else score += Math.Max(0, 800 - height);

                    if (score > progScore)
                    {
                        progScore = score;
                        progUrl = url;
                        progItag = itag;
                        progContentLength = clen;
                        int semiIdx = mime.IndexOf(';');
                        progMime = semiIdx > 0 ? mime[..semiIdx].Trim() : "video/mp4";
                    }
                }

                if (!string.IsNullOrEmpty(progUrl))
                {
                    var progCandidate = new ResolvedAudio(
                        videoId, progUrl, progMime, progItag, progContentLength,
                        title, artist, durationSec, profile.UserAgent, profile.Id, DateTimeOffset.UtcNow.Add(StreamCacheTtl));
                    ResolvedAudio? verifiedProg = await TryVerifyStreamRangeAsync(progCandidate, ct).ConfigureAwait(false);
                    if (verifiedProg is not null)
                    {
                        _healthTracker.MarkSuccess(profile.Id);
                        return verifiedProg;
                    }
                }
            }

            _healthTracker.MarkFailure(profile.Id, "STREAM_PROBE_403_OR_EMPTY");
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            _healthTracker.MarkFailure(profile.Id, "PLAYER_EXCEPTION");
            return null;
        }
    }

    public async Task<SearchResponse> SearchYouTubeLocalAsync(
        string? query,
        bool filterSingles,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new SearchResponse(false, "desktop-youtube", Array.Empty<SearchTrackItem>());
        }

        try
        {
            var payloadObj = new
            {
                context = new
                {
                    client = new
                    {
                        clientName = "WEB",
                        clientVersion = WebClientVersion,
                        hl = "tr",
                        gl = "TR"
                    }
                },
                query = query.Trim()
            };

            string jsonBody = JsonSerializer.Serialize(payloadObj);
            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                "https://www.youtube.com/youtubei/v1/search?prettyPrint=false")
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", WebUserAgent);
            req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "1");
            req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", WebClientVersion);

            using var searchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            searchCts.CancelAfter(ApiRequestTimeout);
            using HttpResponseMessage res = await _apiHttpClient.SendAsync(req, searchCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return new SearchResponse(
                    false,
                    "desktop-youtube",
                    Array.Empty<SearchTrackItem>(),
                    $"HTTP {(int)res.StatusCode}");
            }

            await using Stream bodyStream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: ct).ConfigureAwait(false);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var primary = new List<SearchTrackItem>(MaxSearchResults);
            var secondary = new List<SearchTrackItem>(MaxSearchResults);

            CollectVideoRenderers(doc.RootElement, filterSingles, seen, primary, secondary);

            var merged = new List<SearchTrackItem>(MaxSearchResults);
            foreach (var item in primary)
            {
                if (merged.Count >= MaxSearchResults) break;
                merged.Add(item);
            }
            foreach (var item in secondary)
            {
                if (merged.Count >= MaxSearchResults) break;
                merged.Add(item);
            }

            return new SearchResponse(merged.Count > 0, "desktop-youtube", merged);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SearchResponse(false, "desktop-youtube", Array.Empty<SearchTrackItem>(), ex.Message);
        }
    }

    private static void CollectVideoRenderers(
        JsonElement element,
        bool filterSingles,
        HashSet<string> seen,
        List<SearchTrackItem> primary,
        List<SearchTrackItem> secondary)
    {
        if (primary.Count >= MaxSearchResults)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty prop in element.EnumerateObject())
                {
                    if (prop.NameEquals("videoRenderer") && prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        TryAddVideoRenderer(prop.Value, filterSingles, seen, primary, secondary);
                        if (primary.Count >= MaxSearchResults) return;
                    }
                    else
                    {
                        CollectVideoRenderers(prop.Value, filterSingles, seen, primary, secondary);
                        if (primary.Count >= MaxSearchResults) return;
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    CollectVideoRenderers(item, filterSingles, seen, primary, secondary);
                    if (primary.Count >= MaxSearchResults) return;
                }
                break;
        }
    }

    private static void TryAddVideoRenderer(
        JsonElement vr,
        bool filterSingles,
        HashSet<string> seen,
        List<SearchTrackItem> primary,
        List<SearchTrackItem> secondary)
    {
        string videoId = GetString(vr, "videoId");
        if (!IsValidVideoId(videoId) || seen.Contains(videoId))
        {
            return;
        }

        // Skip upcoming premieres or Shorts reel endpoints
        if (vr.TryGetProperty("upcomingEventData", out _))
        {
            return;
        }
        if (vr.TryGetProperty("navigationEndpoint", out JsonElement nav) &&
            nav.ValueKind == JsonValueKind.Object &&
            nav.TryGetProperty("reelWatchEndpoint", out _))
        {
            return;
        }
        if (IsLiveOrShortRenderer(vr))
        {
            return;
        }

        string durationText = ExtractText(vr, "lengthText");
        if (string.IsNullOrWhiteSpace(durationText))
        {
            return;
        }

        long durationSec = ParseDurationSeconds(durationText);
        if (durationSec <= 0)
        {
            return;
        }

        string title = ExtractText(vr, "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "Bilinmeyen Şarkı";
        }

        string artist = ExtractText(vr, "ownerText");
        if (string.IsNullOrWhiteSpace(artist))
        {
            artist = ExtractText(vr, "longBylineText");
        }
        if (string.IsNullOrWhiteSpace(artist))
        {
            artist = ExtractText(vr, "shortBylineText");
        }
        if (string.IsNullOrWhiteSpace(artist))
        {
            artist = "Bilinmeyen Sanatçı";
        }

        string lowTitle = title.ToLowerInvariant();
        if (lowTitle.Contains("#shorts", StringComparison.Ordinal))
        {
            return;
        }

        if (filterSingles)
        {
            if (durationSec < 60 || durationSec > 539)
            {
                return;
            }
            if (lowTitle.Contains("tüm şarkılar", StringComparison.Ordinal) ||
                lowTitle.Contains("karışık şarkılar", StringComparison.Ordinal) ||
                lowTitle.Contains("full albüm", StringComparison.Ordinal) ||
                lowTitle.Contains("full album", StringComparison.Ordinal) ||
                lowTitle.Contains("megamix", StringComparison.Ordinal) ||
                lowTitle.Contains("1 saat", StringComparison.Ordinal) ||
                lowTitle.Contains("1 hour", StringComparison.Ordinal))
            {
                return;
            }
        }

        seen.Add(videoId);
        var item = new SearchTrackItem(
            videoId,
            title.Trim(),
            artist.Trim(),
            durationText.Trim(),
            $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg"
        );

        if (durationSec is >= 75 and <= 480)
        {
            primary.Add(item);
        }
        else
        {
            secondary.Add(item);
        }
    }

    private static bool IsLiveOrShortRenderer(JsonElement vr)
    {
        if (vr.TryGetProperty("badges", out JsonElement badges) && badges.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement badge in badges.EnumerateArray())
            {
                if (badge.TryGetProperty("metadataBadgeRenderer", out JsonElement mbr) &&
                    mbr.ValueKind == JsonValueKind.Object)
                {
                    string style = GetString(mbr, "style");
                    if (style.Contains("LIVE", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        if (vr.TryGetProperty("thumbnailOverlays", out JsonElement overlays) && overlays.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement overlay in overlays.EnumerateArray())
            {
                if (overlay.TryGetProperty("thumbnailOverlayTimeStatusRenderer", out JsonElement status) &&
                    status.ValueKind == JsonValueKind.Object)
                {
                    string style = GetString(status, "style");
                    if (style.Equals("LIVE", StringComparison.OrdinalIgnoreCase) ||
                        style.Equals("SHORTS", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static string ExtractText(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        string simple = GetString(prop, "simpleText");
        if (!string.IsNullOrEmpty(simple))
        {
            return simple;
        }

        if (prop.TryGetProperty("runs", out JsonElement runs) && runs.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (JsonElement run in runs.EnumerateArray())
            {
                string part = GetString(run, "text");
                if (!string.IsNullOrEmpty(part))
                {
                    sb.Append(part);
                }
            }
            return sb.ToString();
        }

        return string.Empty;
    }

    private static long ParseDurationSeconds(string durationText)
    {
        string[] parts = durationText.Trim().Split(':');
        if (parts.Length is < 2 or > 3)
        {
            return 0;
        }

        long total = 0;
        foreach (string part in parts)
        {
            if (!long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out long val) || val < 0)
            {
                return 0;
            }
            total = (total * 60) + val;
        }
        return total;
    }

    private static string GetString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propertyName, out JsonElement prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString() ?? string.Empty;
        }
        return string.Empty;
    }

    private static int GetInt32(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propertyName, out JsonElement prop) &&
            prop.ValueKind == JsonValueKind.Number &&
            prop.TryGetInt32(out int val))
        {
            return val;
        }
        return 0;
    }

    public sealed record DownloadMediaResult(
        bool Success,
        string? FileName,
        string? FilePath,
        string? MimeType,
        long BytesDownloaded,
        string? Error);

    public async Task<DownloadMediaResult> DownloadMediaToDownloadsAsync(
        string? videoId,
        string format,
        string? preferredTitle,
        Action<long, long, int>? onProgress,
        string? customDownloadDir = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(videoId))
        {
            return new DownloadMediaResult(false, null, null, null, 0, "Geçersiz video kimliği");
        }

        string safeId = videoId.Trim();
        bool wantVideo = string.Equals(format, "mp4", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(format, "video", StringComparison.OrdinalIgnoreCase);

        ResolvedAudio? media = wantVideo
            ? await ResolveMuxedVideoAsync(safeId, skipClient: null, ct).ConfigureAwait(false)
            : await ResolveAudioStreamAsync(safeId, ct: ct).ConfigureAwait(false);

        if (media is null || string.IsNullOrEmpty(media.StreamUrl))
        {
            return new DownloadMediaResult(
                false,
                null,
                null,
                null,
                0,
                wantVideo ? "MP4 video akışı bu parça için bulunamadı" : "Ses akışı çözümlenemedi");
        }

        string ext = wantVideo
            ? (media.MimeType.Contains("webm", StringComparison.OrdinalIgnoreCase) ? ".webm" : ".mp4")
            : (media.MimeType.Contains("webm", StringComparison.OrdinalIgnoreCase)
                ? ".webm"
                : (media.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? ".mp4" : ".m4a"));
        string baseTitle = !string.IsNullOrWhiteSpace(preferredTitle)
            ? preferredTitle!
            : (!string.IsNullOrWhiteSpace(media.Title) ? media.Title : $"Kurfamuzik_{safeId}");
        string safeFileName = SanitizeDownloadFileName(baseTitle) + ext;

        string? downloadsDir = null;
        if (!string.IsNullOrWhiteSpace(customDownloadDir))
        {
            try
            {
                string candidate = Path.GetFullPath(customDownloadDir.Trim());
                Directory.CreateDirectory(candidate);
                downloadsDir = candidate;
            }
            catch
            {
                downloadsDir = null;
            }
        }
        if (string.IsNullOrWhiteSpace(downloadsDir))
        {
            downloadsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
            if (string.IsNullOrWhiteSpace(downloadsDir) || !Directory.Exists(downloadsDir))
            {
                downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
            }
            Directory.CreateDirectory(downloadsDir);
        }

        string targetPath = ResolveUniqueDownloadPath(downloadsDir, safeFileName);
        string tempPath = targetPath + ".part";
        string finalFileName = Path.GetFileName(targetPath);

        long lastReportedTicks = 0;
        long offset = 0;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        bool movedToFinal = false;

        try
        {
            onProgress?.Invoke(0, media.ContentLength, 0);

            bool retriedAlternate = false;
            ResolvedAudio activeMedia = media;

            while (true)
            {
                long chunkCap = GetUpstreamChunkCapBytes(activeMedia);

                long totalBytes = activeMedia.ContentLength;
                offset = 0;
                bool needsAlternateRetry = false;
                int failureStatusCode = 0;

                await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        long chunkEnd = offset + chunkCap - 1;
                        if (totalBytes > 0)
                        {
                            if (offset >= totalBytes) break;
                            chunkEnd = Math.Min(chunkEnd, totalBytes - 1);
                        }

                        using var req = new HttpRequestMessage(HttpMethod.Get, activeMedia.StreamUrl);
                        req.Headers.TryAddWithoutValidation("User-Agent", activeMedia.RequestUserAgent);
                        req.Headers.TryAddWithoutValidation("Range", $"bytes={offset}-{chunkEnd}");

                        using HttpResponseMessage resp = await _streamHttpClient
                            .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                            .ConfigureAwait(false);

                        int code = (int)resp.StatusCode;
                        if (code < 200 || code >= 300)
                        {
                            if (offset > 0 && code == 416) break;
                            if (!retriedAlternate && (code == 401 || code == 403 || code == 410))
                            {
                                needsAlternateRetry = true;
                                break;
                            }
                            failureStatusCode = code;
                            break;
                        }

                        if (resp.Content.Headers.ContentRange?.Length is long crTotal && crTotal > 0)
                        {
                            totalBytes = crTotal;
                        }
                        else if (totalBytes <= 0 && resp.Content.Headers.ContentLength is long cl && cl > 0 && code == 200)
                        {
                            totalBytes = cl;
                        }

                        await using Stream upstream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        long readInChunk = 0;
                        int read;
                        while ((read = await upstream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                        {
                            await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            offset += read;
                            readInChunk += read;

                            long nowTicks = Environment.TickCount64;
                            if (nowTicks - lastReportedTicks >= 110)
                            {
                                lastReportedTicks = nowTicks;
                                int pct = totalBytes > 0
                                    ? Math.Clamp((int)((offset * 100L) / totalBytes), 1, 99)
                                    : 15;
                                onProgress?.Invoke(offset, totalBytes, pct);
                            }
                        }

                        if (readInChunk == 0 || code == 200 || (totalBytes > 0 && offset >= totalBytes))
                        {
                            break;
                        }
                    }

                    await fs.FlushAsync(ct).ConfigureAwait(false);
                }

                if (needsAlternateRetry)
                {
                    retriedAlternate = true;
                    _healthTracker.MarkFailure(activeMedia.ClientKind, "DOWNLOAD_403");
                    _streamCache.TryRemove(safeId, out _);
                    TryDeleteTempFile(tempPath);
                    var excluded = new HashSet<string>(StringComparer.Ordinal) { activeMedia.ClientKind };
                    ResolvedAudio? fallback = wantVideo
                        ? await ResolveMuxedVideoAsync(safeId, skipClient: activeMedia.ClientKind, ct).ConfigureAwait(false)
                        : await ResolveAudioStreamCoreAsync(safeId, forceRefresh: true, preferAlternateClient: true, excludedClients: excluded, ct).ConfigureAwait(false);
                    if (fallback is not null && !string.IsNullOrEmpty(fallback.StreamUrl))
                    {
                        activeMedia = fallback;
                        continue;
                    }
                    return new DownloadMediaResult(false, null, null, null, 0, "Sunucu erişimi reddedildi (403)");
                }

                if (failureStatusCode != 0)
                {
                    TryDeleteTempFile(tempPath);
                    return new DownloadMediaResult(false, null, null, null, offset, $"Sunucu hatası ({failureStatusCode})");
                }

                File.Move(tempPath, targetPath, overwrite: true);
                movedToFinal = true;
                onProgress?.Invoke(offset, Math.Max(totalBytes, offset), 100);
                return new DownloadMediaResult(true, finalFileName, targetPath, activeMedia.MimeType, offset, null);
            }
        }
        catch (OperationCanceledException)
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempPath);
            return new DownloadMediaResult(false, null, null, null, offset, ex.Message);
        }
        finally
        {
            if (!movedToFinal)
            {
                TryDeleteTempFile(tempPath);
            }
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async Task<ResolvedAudio?> ResolveVideoStreamForProxyAsync(
        string? videoId,
        CancellationToken ct = default,
        bool forceRefresh = false,
        IReadOnlySet<string>? excludedClients = null)
    {
        if (!IsValidVideoId(videoId))
        {
            return null;
        }
        string cleanId = videoId!;

        if (!forceRefresh &&
            (excludedClients is null || excludedClients.Count == 0) &&
            _videoStreamCache.TryGetValue(cleanId, out ResolvedAudio? cached))
        {
            if (cached.ExpiresAtUtc > DateTimeOffset.UtcNow && _videoHealthTracker.IsHealthy(cached.ClientKind))
            {
                return cached;
            }
            _videoStreamCache.TryRemove(cleanId, out _);
        }

        string excludedKey = excludedClients is { Count: > 0 }
            ? string.Join(',', excludedClients.OrderBy(static x => x, StringComparer.Ordinal))
            : string.Empty;
        string inflightKey = $"{cleanId}:{(forceRefresh ? '1' : '0')}:{excludedKey}";
        Task<ResolvedAudio?> task = _inflightVideoResolutions.GetOrAdd(
            inflightKey,
            _ => ResolveMuxedVideoCoreAsync(cleanId, forceRefresh, excludedClients, _cts.Token)
        );
        try
        {
            return await task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _inflightVideoResolutions.TryRemove(new KeyValuePair<string, Task<ResolvedAudio?>>(inflightKey, task));
        }
    }

    private Task<ResolvedAudio?> ResolveMuxedVideoAsync(
        string videoId,
        string? skipClient,
        CancellationToken ct)
    {
        IReadOnlySet<string>? excluded = !string.IsNullOrEmpty(skipClient)
            ? new HashSet<string>(StringComparer.Ordinal) { skipClient }
            : null;
        return ResolveMuxedVideoCoreAsync(videoId, forceRefresh: false, excludedClients: excluded, ct);
    }

    private async Task<ResolvedAudio?> ResolveMuxedVideoCoreAsync(
        string videoId,
        bool forceRefresh,
        IReadOnlySet<string>? excludedClients,
        CancellationToken ct)
    {
        List<PlaybackClientProfile> candidates = _videoHealthTracker.GetOrderedCandidates(VideoPlaybackClients, excludedClients);
        foreach (PlaybackClientProfile profile in candidates)
        {
            var (payloadObj, visitorData, _) = await BuildPlayerRequestPayloadAsync(
                videoId, profile, forceRefreshVisitor: forceRefresh, includePoToken: false, _videoHealthTracker, ct).ConfigureAwait(false);
            if (payloadObj is null)
            {
                continue;
            }

            ResolvedAudio? candidate = await ResolveMuxedVideoFromClientAsync(
                videoId, profile, payloadObj, visitorData, ct).ConfigureAwait(false);
            ResolvedAudio? verified = await TryVerifyStreamRangeAsync(candidate, ct).ConfigureAwait(false);
            if (verified is not null)
            {
                _videoHealthTracker.MarkSuccess(profile.Id);
                PruneCacheIfNeeded(_videoStreamCache);
                _videoStreamCache[videoId] = verified;
                _videoChunkCache.SetMetadata(videoId, verified.MimeType, verified.Itag, verified.ContentLength);
                return verified;
            }
            if (candidate is not null)
            {
                _videoHealthTracker.MarkFailure(profile.Id, "VIDEO_RANGE_VERIFY_FAILED");
            }
        }

        return null;
    }

    private static void PruneCacheIfNeeded(ConcurrentDictionary<string, ResolvedAudio> cache)
    {
        if (cache.Count < MaxStreamCacheEntries)
        {
            return;
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var kvp in cache)
        {
            if (kvp.Value.ExpiresAtUtc <= now)
            {
                cache.TryRemove(kvp.Key, out _);
            }
        }
        if (cache.Count >= MaxStreamCacheEntries)
        {
            cache.Clear();
        }
    }

    private async Task<ResolvedAudio?> ResolveMuxedVideoFromClientAsync(
        string videoId,
        PlaybackClientProfile profile,
        object payloadObj,
        string? visitorData,
        CancellationToken ct)
    {
        try
        {
            string endpointUrl = profile.UseMusicPlayerEndpoint
                ? "https://music.youtube.com/youtubei/v1/player?prettyPrint=false"
                : "https://www.youtube.com/youtubei/v1/player?prettyPrint=false";
            string jsonBody = JsonSerializer.Serialize(payloadObj, PlayerPayloadJsonOptions);
            using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgent);
            req.Headers.TryAddWithoutValidation("X-Goog-FieldMask", PlayerFieldMask);
            if (!string.IsNullOrEmpty(profile.ClientId)) req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", profile.ClientId);
            if (!string.IsNullOrEmpty(profile.ClientVersion)) req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", profile.ClientVersion);
            if (!string.IsNullOrEmpty(visitorData)) req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitorData);
            if (profile.UseMusicPlayerEndpoint)
            {
                req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
                req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");
            }

            using var searchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            searchCts.CancelAfter(ApiRequestTimeout);
            using HttpResponseMessage res = await _apiHttpClient.SendAsync(req, searchCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                _videoHealthTracker.MarkFailure(profile.Id, $"VIDEO_HTTP_{(int)res.StatusCode}");
                return null;
            }

            await using Stream bodyStream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: ct).ConfigureAwait(false);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("playabilityStatus", out JsonElement playability) &&
                playability.ValueKind == JsonValueKind.Object)
            {
                string status = GetString(playability, "status");
                if (!string.IsNullOrEmpty(status) &&
                    !string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase))
                {
                    _videoHealthTracker.MarkFailure(profile.Id, $"VIDEO_PLAYABILITY_{status}");
                    return null;
                }
            }

            if (!root.TryGetProperty("streamingData", out JsonElement streamingData) || streamingData.ValueKind != JsonValueKind.Object)
                return null;
            if (!streamingData.TryGetProperty("formats", out JsonElement formats) || formats.ValueKind != JsonValueKind.Array)
                return null;

            string? bestUrl = null;
            string bestMime = "video/mp4";
            int bestItag = 0;
            long bestContentLength = 0;
            int bestScore = int.MinValue;

            foreach (JsonElement format in formats.EnumerateArray())
            {
                if (format.ValueKind != JsonValueKind.Object) continue;
                string mime = GetString(format, "mimeType");
                string url = GetString(format, "url");
                bool isMp4 = mime.StartsWith("video/mp4", StringComparison.OrdinalIgnoreCase);
                bool isWebm = mime.StartsWith("video/webm", StringComparison.OrdinalIgnoreCase);
                if ((!isMp4 && !isWebm) || string.IsNullOrEmpty(url)) continue;

                int itag = GetInt32(format, "itag");
                int height = GetInt32(format, "height");
                long clen = 0;
                string clenStr = GetString(format, "contentLength");
                if (!string.IsNullOrEmpty(clenStr))
                {
                    _ = long.TryParse(clenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out clen);
                }

                int score = height + (isMp4 ? 500 : 0);
                if (itag == 22) score += 2000; // 720p muxed MP4
                else if (itag == 18) score += 1000; // 360p muxed MP4

                if (score > bestScore)
                {
                    bestScore = score;
                    bestUrl = url;
                    bestItag = itag;
                    bestContentLength = clen;
                    int semiIdx = mime.IndexOf(';');
                    bestMime = semiIdx > 0 ? mime[..semiIdx].Trim() : (isWebm ? "video/webm" : "video/mp4");
                }
            }

            if (string.IsNullOrEmpty(bestUrl)) return null;

            string title = string.Empty;
            string artist = string.Empty;
            long durationSec = 0;
            if (root.TryGetProperty("videoDetails", out JsonElement details) && details.ValueKind == JsonValueKind.Object)
            {
                title = GetString(details, "title");
                artist = GetString(details, "author");
                string lenStr = GetString(details, "lengthSeconds");
                _ = long.TryParse(lenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out durationSec);
            }

            return new ResolvedAudio(
                videoId, bestUrl, bestMime, bestItag, bestContentLength,
                title, artist, durationSec, profile.UserAgent, profile.Id, DateTimeOffset.UtcNow.Add(StreamCacheTtl));
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private static string SanitizeDownloadFileName(string raw)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 || c == '\r' || c == '\n' || c == '\t' ? '_' : c);
        }
        string cleaned = sb.ToString().Trim().TrimStart('.');
        if (cleaned.Length > 100) cleaned = cleaned[..100].Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Kurfamuzik" : cleaned;
    }

    private static string ResolveUniqueDownloadPath(string directory, string fileName)
    {
        string candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate)) return candidate;
        string name = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; i < 500; i++)
        {
            string next = Path.Combine(directory, $"{name} ({i}){ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(directory, $"{name}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}{ext}");
    }

    private static string GetLocalAudioStorePath()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KurfanovaMuzik");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "local-audio.json");
    }

    private sealed class StoredLocalTrack
    {
        public string id { get; set; } = string.Empty;
        public string path { get; set; } = string.Empty;
        public string title { get; set; } = string.Empty;
        public string artist { get; set; } = string.Empty;
        public string duration { get; set; } = "0:00";
        public string fileName { get; set; } = string.Empty;
        public long fileSize { get; set; }
    }

    private List<StoredLocalTrack> LoadStoredLocalTracksUnlocked()
    {
        string storePath = GetLocalAudioStorePath();
        if (!File.Exists(storePath)) return [];
        try
        {
            string json = File.ReadAllText(storePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<StoredLocalTrack>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveStoredLocalTracksUnlocked(List<StoredLocalTrack> list)
    {
        try
        {
            string storePath = GetLocalAudioStorePath();
            string json = JsonSerializer.Serialize(list);
            File.WriteAllText(storePath, json, Encoding.UTF8);
        }
        catch { /* ignore */ }
    }

    private object ToTrackDto(StoredLocalTrack t) => new
    {
        id = t.id,
        isLocal = true,
        title = t.title,
        artist = t.artist,
        duration = t.duration,
        fileName = t.fileName,
        fileSize = t.fileSize,
        streamUrl = $"http://127.0.0.1:{Port}{LocalFilePathPrefix}{t.id}",
        thumbnail = "./kurfamuzik_logo.png"
    };

    public static (string Title, string Artist) CleanLocalAudioMetadata(string fileNameWithoutExt)
    {
        if (string.IsNullOrWhiteSpace(fileNameWithoutExt))
        {
            return ("Bilinmeyen Parça", "Yerel Dosya");
        }

        string s = fileNameWithoutExt.Trim();

        // Strip trailing yt-dlp YouTube IDs such as (_-_9gKhZ5XTmA_), (_JsHbUjOsrCE_), (_62VJm0UGfv8_), ([A-Za-z0-9_-]{11})
        for (int i = 0; i < 3; i++)
        {
            string next = Regex.Replace(
                s,
                @"\s*[\(\[]\s*[_-]{0,4}[A-Za-z0-9_-]{10,14}[_-]{0,4}\s*[\)\]]\s*$",
                string.Empty,
                RegexOptions.CultureInvariant);
            if (next.Length == s.Length) break;
            s = next.Trim();
        }

        // Replace underscores with spaces and clean common yt-dlp quality/video suffixes
        s = s.Replace('_', ' ');
        s = Regex.Replace(
            s,
            @"\s*[\(\[]\s*(?:HIGH QUALITY AUDIO|Official\s+Music\s+Video|Official\s+Video|Official\s+Audio|Video\s+Klip|Lyric\s+Video|Lyrics|Visualizer|Audio|4K|HD)\s*[\)\]]",
            string.Empty,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        s = Regex.Replace(
            s,
            @"(?:\s*[\|\-–—]\s*|\s+)(?:HIGH QUALITY AUDIO|Official\s+Music\s+Video|Official\s+Video|Official\s+Audio|Video\s+Klip|Lyric\s+Video|Visualizer)\b.*$",
            string.Empty,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        s = Regex.Replace(s, @"\s{2,}", " ", RegexOptions.CultureInvariant).Trim(' ', '-', '_', '–', '—', '|');

        string[] parts = s.Split([" - ", " – ", " — "], 2, StringSplitOptions.None);
        static string CleanPart(string p) =>
            Regex.Replace(p, @"\s{2,}", " ", RegexOptions.CultureInvariant)
                 .Trim(' ', '-', '_', '–', '—', '|');

        string artist;
        string title;
        if (parts.Length == 2)
        {
            artist = CleanPart(parts[0]);
            title = CleanPart(parts[1]);
        }
        else
        {
            title = CleanPart(s);
            artist = "Yerel Dosya";
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = CleanPart(fileNameWithoutExt.Replace('_', ' '));
            if (string.IsNullOrWhiteSpace(title)) title = "Bilinmeyen Parça";
        }
        if (string.IsNullOrWhiteSpace(artist))
        {
            artist = "Yerel Dosya";
        }

        return (title, artist);
    }

    public static string ReadLocalAudioDurationFormatted(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return "0:00";
        }

        double seconds = 0;
        try
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            seconds = ext switch
            {
                ".wav" => TryReadWavDurationSeconds(fs),
                ".flac" => TryReadFlacDurationSeconds(fs),
                ".mp3" => TryReadMp3DurationSeconds(fs),
                ".m4a" or ".mp4" or ".aac" => TryReadMp4DurationSeconds(fs),
                _ => 0
            };
        }
        catch
        {
            seconds = 0;
        }

        if (seconds <= 0.1 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            seconds = TryReadShellComDurationSeconds(filePath);
        }

        if (seconds <= 0.1 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return "0:00";
        }

        long totalSec = (long)Math.Round(seconds);
        return $"{totalSec / 60}:{totalSec % 60:D2}";
    }

    private static double TryReadWavDurationSeconds(FileStream fs)
    {
        if (fs.Length < 44) return 0;
        Span<byte> header = stackalloc byte[12];
        if (fs.Read(header) != 12) return 0;
        if (header[0] != 'R' || header[1] != 'I' || header[2] != 'F' || header[3] != 'F') return 0;
        if (header[8] != 'W' || header[9] != 'A' || header[10] != 'V' || header[11] != 'E') return 0;

        uint byteRate = 0;
        Span<byte> chunkHdr = stackalloc byte[8];
        Span<byte> fmtBuf = stackalloc byte[16];
        while (fs.Position + 8 <= fs.Length)
        {
            if (fs.Read(chunkHdr) != 8) break;
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHdr[4..8]);
            long dataStart = fs.Position;

            if (chunkHdr[0] == 'f' && chunkHdr[1] == 'm' && chunkHdr[2] == 't' && chunkHdr[3] == ' ' && chunkSize >= 16)
            {
                if (fs.Read(fmtBuf) == 16)
                {
                    byteRate = BinaryPrimitives.ReadUInt32LittleEndian(fmtBuf[8..12]);
                }
            }
            else if (chunkHdr[0] == 'd' && chunkHdr[1] == 'a' && chunkHdr[2] == 't' && chunkHdr[3] == 'a' && byteRate > 0)
            {
                return chunkSize / (double)byteRate;
            }

            long nextPos = dataStart + chunkSize + (chunkSize & 1);
            if (nextPos <= dataStart || nextPos > fs.Length) break;
            fs.Position = nextPos;
        }
        return 0;
    }

    private static double TryReadFlacDurationSeconds(FileStream fs)
    {
        if (fs.Length < 42) return 0;
        Span<byte> magic = stackalloc byte[4];
        if (fs.Read(magic) != 4) return 0;
        if (magic[0] != 'f' || magic[1] != 'L' || magic[2] != 'a' || magic[3] != 'C') return 0;

        Span<byte> blkHdr = stackalloc byte[4];
        Span<byte> streamInfo = stackalloc byte[34];
        while (fs.Position + 4 <= fs.Length)
        {
            if (fs.Read(blkHdr) != 4) break;
            bool isLast = (blkHdr[0] & 0x80) != 0;
            int blkType = blkHdr[0] & 0x7F;
            int blkLen = (blkHdr[1] << 16) | (blkHdr[2] << 8) | blkHdr[3];
            if (blkType == 0 && blkLen >= 18)
            {
                if (fs.Read(streamInfo[..18]) != 18) return 0;
                int sampleRate = (streamInfo[10] << 12) | (streamInfo[11] << 4) | (streamInfo[12] >> 4);
                long totalSamples = ((long)(streamInfo[13] & 0x0F) << 32)
                                  | ((long)streamInfo[14] << 24)
                                  | ((long)streamInfo[15] << 16)
                                  | ((long)streamInfo[16] << 8)
                                  | streamInfo[17];
                if (sampleRate > 0 && totalSamples > 0)
                {
                    return totalSamples / (double)sampleRate;
                }
                return 0;
            }
            if (isLast || fs.Position + blkLen > fs.Length) break;
            fs.Position += blkLen;
        }
        return 0;
    }

    private static double TryReadMp4DurationSeconds(FileStream fs)
    {
        return ScanMp4BoxesForMvhd(fs, fs.Length);
    }

    private static double ScanMp4BoxesForMvhd(FileStream fs, long endPos)
    {
        Span<byte> hdr = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];
        Span<byte> mvhd = stackalloc byte[32];

        while (fs.Position + 8 <= endPos)
        {
            long boxStart = fs.Position;
            if (fs.Read(hdr) != 8) break;
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(hdr[..4]);
            int headerLen = 8;
            long boxSize = size32;
            if (size32 == 1)
            {
                if (fs.Read(extSize) != 8) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(extSize);
                headerLen = 16;
            }
            else if (size32 == 0)
            {
                boxSize = endPos - boxStart;
            }

            if (boxSize < headerLen) break;
            long boxEnd = Math.Min(endPos, boxStart + boxSize);

            if (hdr[4] == 'm' && hdr[5] == 'o' && hdr[6] == 'o' && hdr[7] == 'v')
            {
                double inner = ScanMp4BoxesForMvhd(fs, boxEnd);
                if (inner > 0) return inner;
            }
            else if (hdr[4] == 'm' && hdr[5] == 'v' && hdr[6] == 'h' && hdr[7] == 'd')
            {
                int toRead = (int)Math.Min(32, boxEnd - fs.Position);
                if (toRead >= 20 && fs.Read(mvhd[..toRead]) == toRead)
                {
                    byte ver = mvhd[0];
                    if (ver == 0 && toRead >= 20)
                    {
                        uint timescale = BinaryPrimitives.ReadUInt32BigEndian(mvhd[12..16]);
                        uint duration = BinaryPrimitives.ReadUInt32BigEndian(mvhd[16..20]);
                        if (timescale > 0 && duration > 0) return duration / (double)timescale;
                    }
                    else if (ver == 1 && toRead >= 32)
                    {
                        uint timescale = BinaryPrimitives.ReadUInt32BigEndian(mvhd[20..24]);
                        ulong duration = BinaryPrimitives.ReadUInt64BigEndian(mvhd[24..32]);
                        if (timescale > 0 && duration > 0) return duration / (double)timescale;
                    }
                }
            }

            fs.Position = boxEnd;
        }
        return 0;
    }

    private static double TryReadMp3DurationSeconds(FileStream fs)
    {
        if (fs.Length < 16) return 0;
        long offset = 0;
        Span<byte> id3 = stackalloc byte[10];
        if (fs.Read(id3) == 10 && id3[0] == 'I' && id3[1] == 'D' && id3[2] == '3')
        {
            int tagSize = ((id3[6] & 0x7F) << 21)
                        | ((id3[7] & 0x7F) << 14)
                        | ((id3[8] & 0x7F) << 7)
                        | (id3[9] & 0x7F);
            int footer = (id3[5] & 0x10) != 0 ? 10 : 0;
            offset = Math.Min(fs.Length, 10L + tagSize + footer);
        }

        fs.Position = offset;
        int scanLen = (int)Math.Min(131072, fs.Length - offset);
        if (scanLen < 4) return 0;

        byte[] buf = ArrayPool<byte>.Shared.Rent(scanLen);
        try
        {
            int read = fs.Read(buf, 0, scanLen);
            for (int i = 0; i <= read - 4; i++)
            {
                if (buf[i] != 0xFF || (buf[i + 1] & 0xE0) != 0xE0) continue;
                if (!TryParseMpegFrameHeader(buf, i, out int samplesPerFrame, out int sampleRate, out int bitrateBps, out int frameLen, out int sideInfoSize))
                {
                    continue;
                }

                // Check Xing / Info VBR header inside first frame
                int xingPos = i + 4 + sideInfoSize;
                if (xingPos + 12 <= read)
                {
                    bool isXing = (buf[xingPos] == 'X' && buf[xingPos + 1] == 'i' && buf[xingPos + 2] == 'n' && buf[xingPos + 3] == 'g')
                               || (buf[xingPos] == 'I' && buf[xingPos + 1] == 'n' && buf[xingPos + 2] == 'f' && buf[xingPos + 3] == 'o');
                    if (isXing)
                    {
                        uint flags = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(xingPos + 4, 4));
                        if ((flags & 0x01) != 0)
                        {
                            uint frames = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(xingPos + 8, 4));
                            if (frames > 0) return frames * (double)samplesPerFrame / sampleRate;
                        }
                    }
                }

                // Check VBRI header
                int vbriPos = i + 4 + 32;
                if (vbriPos + 18 <= read &&
                    buf[vbriPos] == 'V' && buf[vbriPos + 1] == 'B' && buf[vbriPos + 2] == 'R' && buf[vbriPos + 3] == 'I')
                {
                    uint frames = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(vbriPos + 14, 4));
                    if (frames > 0) return frames * (double)samplesPerFrame / sampleRate;
                }

                // Verify second consecutive MPEG frame sync to avoid false sync matches
                int nextFrameIdx = i + frameLen;
                if (nextFrameIdx + 4 <= read &&
                    buf[nextFrameIdx] == 0xFF &&
                    (buf[nextFrameIdx + 1] & 0xE0) == 0xE0 &&
                    TryParseMpegFrameHeader(buf, nextFrameIdx, out _, out _, out _, out _, out _))
                {
                    long audioBytes = Math.Max(0, fs.Length - (offset + i));
                    return audioBytes * 8.0 / bitrateBps;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
        return 0;
    }

    private static bool TryParseMpegFrameHeader(
        byte[] buf,
        int idx,
        out int samplesPerFrame,
        out int sampleRate,
        out int bitrateBps,
        out int frameLength,
        out int sideInfoSize)
    {
        samplesPerFrame = 0;
        sampleRate = 0;
        bitrateBps = 0;
        frameLength = 0;
        sideInfoSize = 0;

        byte b1 = buf[idx + 1];
        byte b2 = buf[idx + 2];
        byte b3 = buf[idx + 3];

        int versionBits = (b1 >> 3) & 0x03; // 0=2.5, 1=reserved, 2=2, 3=1
        int layerBits = (b1 >> 1) & 0x03;   // 0=reserved, 1=L3, 2=L2, 3=L1
        int bitrateIdx = (b2 >> 4) & 0x0F;
        int srIdx = (b2 >> 2) & 0x03;
        int padding = (b2 >> 1) & 0x01;
        int channelMode = (b3 >> 6) & 0x03;

        if (versionBits == 1 || layerBits == 0 || bitrateIdx == 0 || bitrateIdx == 15 || srIdx == 3)
        {
            return false;
        }

        int[] srBase = [44100, 48000, 32000];
        sampleRate = versionBits switch
        {
            3 => srBase[srIdx],
            2 => srBase[srIdx] / 2,
            _ => srBase[srIdx] / 4
        };

        int kbps;
        if (versionBits == 3) // MPEG 1
        {
            kbps = layerBits switch
            {
                3 => new[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 }[bitrateIdx],
                2 => new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 }[bitrateIdx],
                _ => new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }[bitrateIdx]
            };
            samplesPerFrame = layerBits == 3 ? 384 : 1152;
            sideInfoSize = channelMode == 3 ? 17 : 32;
        }
        else // MPEG 2 / 2.5
        {
            kbps = layerBits == 3
                ? new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 }[bitrateIdx]
                : new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 }[bitrateIdx];
            samplesPerFrame = layerBits == 3 ? 384 : (layerBits == 2 ? 1152 : 576);
            sideInfoSize = channelMode == 3 ? 9 : 17;
        }

        if (kbps <= 0 || sampleRate <= 0) return false;
        bitrateBps = kbps * 1000;

        frameLength = layerBits == 3
            ? (12 * bitrateBps / sampleRate + padding) * 4
            : (samplesPerFrame / 8) * bitrateBps / sampleRate + padding;

        return frameLength >= 24;
    }

    private static double TryReadShellComDurationSeconds(string filePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }
        double result = 0;
        var thread = new Thread(() =>
        {
            object? shell = null;
            object? folder = null;
            object? item = null;
            try
            {
                Type? shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType is null) return;
                shell = Activator.CreateInstance(shellType);
                if (shell is null) return;

                string? dir = Path.GetDirectoryName(filePath);
                string fileName = Path.GetFileName(filePath);
                if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(fileName)) return;

                dynamic dynShell = shell;
                folder = dynShell.NameSpace(dir);
                if (folder is null) return;

                dynamic dynFolder = folder;
                item = dynFolder.ParseName(fileName);
                if (item is null) return;

                string? rawDuration = dynFolder.GetDetailsOf(item, 27) as string;
                if (string.IsNullOrWhiteSpace(rawDuration)) return;

                string trimmed = rawDuration.Trim();
                if (TimeSpan.TryParseExact(
                        trimmed,
                        [@"hh\:mm\:ss", @"h\:mm\:ss", @"mm\:ss", @"m\:ss"],
                        CultureInfo.InvariantCulture,
                        out TimeSpan ts) ||
                    TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out ts))
                {
                    result = ts.TotalSeconds;
                }
            }
            catch
            {
                result = 0;
            }
            finally
            {
                if (item is not null && Marshal.IsComObject(item)) try { Marshal.FinalReleaseComObject(item); } catch { }
                if (folder is not null && Marshal.IsComObject(folder)) try { Marshal.FinalReleaseComObject(folder); } catch { }
                if (shell is not null && Marshal.IsComObject(shell)) try { Marshal.FinalReleaseComObject(shell); } catch { }
            }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(2500);
        return result;
    }

    public object[] GetRegisteredLocalAudioTracks()
    {
        lock (_localAudioLock)
        {
            var stored = LoadStoredLocalTracksUnlocked();
            var valid = new List<StoredLocalTrack>(stored.Count);
            bool changed = false;
            foreach (var item in stored)
            {
                if (string.IsNullOrWhiteSpace(item.id) || string.IsNullOrWhiteSpace(item.path) || !File.Exists(item.path))
                {
                    changed = true;
                    continue;
                }

                // Migrate legacy hardcoded "3:30" durations or raw yt-dlp filenames
                if (string.IsNullOrWhiteSpace(item.duration) || item.duration == "3:30" || item.duration == "0:00")
                {
                    string realDur = ReadLocalAudioDurationFormatted(item.path);
                    if (realDur != item.duration)
                    {
                        item.duration = realDur;
                        changed = true;
                    }
                }

                bool looksRaw = item.title.Contains('_') ||
                                item.artist.Contains('_') ||
                                item.title.Contains("HIGH QUALITY AUDIO", StringComparison.OrdinalIgnoreCase) ||
                                Regex.IsMatch(item.title, @"\([_-]{0,4}[A-Za-z0-9_-]{10,14}[_-]{0,4}\)\s*$", RegexOptions.CultureInvariant);
                if (looksRaw)
                {
                    (string cleanTitle, string cleanArtist) = CleanLocalAudioMetadata(Path.GetFileNameWithoutExtension(item.path));
                    if (item.title != cleanTitle || item.artist != cleanArtist)
                    {
                        item.title = cleanTitle;
                        item.artist = cleanArtist;
                        changed = true;
                    }
                }

                _localFileRegistry[item.id] = item.path;
                valid.Add(item);
            }
            if (changed) SaveStoredLocalTracksUnlocked(valid);
            _localAudioLoadedFromDisk = true;
            return valid.Select(ToTrackDto).ToArray();
        }
    }

    public object[] RegisterLocalAudioFiles(IEnumerable<string> filePaths)
    {
        lock (_localAudioLock)
        {
            var stored = LoadStoredLocalTracksUnlocked();
            var existingPaths = new HashSet<string>(stored.Select(x => x.path), StringComparer.OrdinalIgnoreCase);
            var newlyAdded = new List<StoredLocalTrack>();

            foreach (string raw in filePaths)
            {
                if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
                string fullPath = Path.GetFullPath(raw);
                if (existingPaths.Contains(fullPath)) continue;
                existingPaths.Add(fullPath);

                string fileName = Path.GetFileName(fullPath);
                (string title, string artist) = CleanLocalAudioMetadata(Path.GetFileNameWithoutExtension(fullPath));
                string duration = ReadLocalAudioDurationFormatted(fullPath);
                long size = 0;
                try { size = new FileInfo(fullPath).Length; } catch { /* ignore */ }

                string id = "local_win_" + Guid.NewGuid().ToString("N")[..12];
                var rec = new StoredLocalTrack
                {
                    id = id,
                    path = fullPath,
                    title = title,
                    artist = artist,
                    duration = duration,
                    fileName = fileName,
                    fileSize = size
                };
                _localFileRegistry[id] = fullPath;
                newlyAdded.Add(rec);
            }

            if (newlyAdded.Count > 0)
            {
                stored.InsertRange(0, newlyAdded);
                SaveStoredLocalTracksUnlocked(stored);
            }
            _localAudioLoadedFromDisk = true;
            return newlyAdded.Select(ToTrackDto).ToArray();
        }
    }

    private async Task ServeLocalAudioFileAsync(HttpListenerContext context, string localId, bool isHead, CancellationToken ct)
    {
        ApplyCorsHeaders(context.Response, context.Request);
        if (string.IsNullOrWhiteSpace(localId))
        {
            await WritePlainErrorAsync(context.Response, 400, "Invalid local ID", ct).ConfigureAwait(false);
            return;
        }

        if (!_localFileRegistry.TryGetValue(localId, out string? filePath) && !_localAudioLoadedFromDisk)
        {
            _ = GetRegisteredLocalAudioTracks();
            _localFileRegistry.TryGetValue(localId, out filePath);
        }

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            await WritePlainErrorAsync(context.Response, 404, "Local file not found", ct).ConfigureAwait(false);
            return;
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string mime = ext switch
        {
            ".mp3" => "audio/mpeg",
            ".m4a" or ".aac" => "audio/mp4",
            ".wav" => "audio/wav",
            ".flac" => "audio/flac",
            ".ogg" => "audio/ogg",
            ".opus" => "audio/opus",
            ".webm" => "audio/webm",
            _ => "application/octet-stream"
        };

        var fi = new FileInfo(filePath);
        long totalLen = fi.Length;
        string? rangeHeader = context.Request.Headers["Range"];
        long start = 0;
        long end = totalLen - 1;
        bool isPartial = false;

        if (!string.IsNullOrWhiteSpace(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = rangeHeader[6..].Split('-');
            if (long.TryParse(parts[0], out long parsedStart) && parsedStart >= 0 && parsedStart < totalLen)
            {
                start = parsedStart;
                if (parts.Length > 1 && long.TryParse(parts[1], out long parsedEnd) && parsedEnd >= start && parsedEnd < totalLen)
                {
                    end = parsedEnd;
                }
                isPartial = true;
            }
        }

        long contentLen = Math.Max(0, end - start + 1);
        HttpListenerResponse resp = context.Response;
        resp.ContentType = mime;
        resp.AddHeader("Accept-Ranges", "bytes");
        resp.ContentLength64 = contentLen;
        if (isPartial)
        {
            resp.StatusCode = 206;
            resp.AddHeader("Content-Range", $"bytes {start}-{end}/{totalLen}");
        }
        else
        {
            resp.StatusCode = 200;
        }

        if (isHead || contentLen == 0)
        {
            resp.OutputStream.Close();
            return;
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        fs.Seek(start, SeekOrigin.Begin);
        byte[] buffer = new byte[65536];
        long remaining = contentLen;
        while (remaining > 0 && !ct.IsCancellationRequested)
        {
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = await fs.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read <= 0) break;
            await resp.OutputStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            remaining -= read;
        }
        resp.OutputStream.Close();
    }

    private static void TryDeleteTempFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }

    private static string? ExtractUstreamerConfig(JsonElement root)
    {
        if (root.TryGetProperty("playerConfig", out JsonElement pc) && pc.ValueKind == JsonValueKind.Object &&
            pc.TryGetProperty("mediaCommonConfig", out JsonElement mcc) && mcc.ValueKind == JsonValueKind.Object &&
            mcc.TryGetProperty("mediaUstreamerRequestConfig", out JsonElement murc) && murc.ValueKind == JsonValueKind.Object)
        {
            string cfg = GetString(murc, "videoPlaybackUstreamerConfig");
            if (!string.IsNullOrWhiteSpace(cfg))
            {
                return cfg;
            }
        }
        return null;
    }

    public async Task<string?> ResolvePoTokenAsync(
        string videoId,
        string? visitorData,
        bool forceRefresh,
        CancellationToken ct)
    {
        string vd = !string.IsNullOrWhiteSpace(visitorData)
            ? visitorData!
            : (await ResolveVisitorDataAsync(forceRefresh, ct).ConfigureAwait(false) ?? string.Empty);
        if (string.IsNullOrWhiteSpace(vd))
        {
            return null;
        }

        string cacheKey = $"{vd}:{videoId}";
        if (!forceRefresh &&
            _poTokenCache.TryGetValue(cacheKey, out PoTokenCacheEntry? cached) &&
            cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            return cached.PoToken;
        }

        await _poTokenSemaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh &&
                _poTokenCache.TryGetValue(cacheKey, out cached) &&
                cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
            {
                return cached.PoToken;
            }

            AttestationChallengeData? challenge = await FetchAttestationChallengeAsync(videoId, vd, ct).ConfigureAwait(false);

            string? minted = null;
            if (PageBoundPoTokenMinter is not null)
            {
                try
                {
                    minted = await PageBoundPoTokenMinter(videoId, vd, challenge, ct).ConfigureAwait(false);
                }
                catch
                {
                    minted = null;
                }
            }

            if (!string.IsNullOrWhiteSpace(minted))
            {
                _poTokenCache[cacheKey] = new PoTokenCacheEntry(minted!, vd, DateTimeOffset.UtcNow + PoTokenTtl);
                return minted;
            }
        }
        catch
        {
            // Keep null on PoToken failure so fallback clients continue cleanly
        }
        finally
        {
            _poTokenSemaphore.Release();
        }
        return null;
    }

    private async Task<AttestationChallengeData?> FetchAttestationChallengeAsync(
        string videoId,
        string visitorData,
        CancellationToken ct)
    {
        try
        {
            var body = new
            {
                context = new
                {
                    client = new
                    {
                        clientName = "WEB_REMIX",
                        clientVersion = WebRemixClientVersion,
                        hl = "tr",
                        gl = "TR",
                        visitorData
                    }
                },
                engagementType = "ENGAGEMENT_TYPE_UNBOUND",
                ids = new[] { new { encryptedVideoId = videoId } }
            };

            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                "https://music.youtube.com/youtubei/v1/att/get?prettyPrint=false")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", WebUserAgent);
            req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
            req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");
            req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitorData);

            using var attCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attCts.CancelAfter(VisitorDataTimeout);
            using HttpResponseMessage res = await _apiHttpClient.SendAsync(req, attCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            string raw = await res.Content.ReadAsStringAsync(attCts.Token).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;

            if (!root.TryGetProperty("bgChallenge", out JsonElement bg) || bg.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string interpreterUrl = string.Empty;
            if (bg.TryGetProperty("interpreterUrl", out JsonElement iu) && iu.ValueKind == JsonValueKind.Object)
            {
                interpreterUrl = GetString(iu, "privateDoNotAccessOrElseTrustedResourceUrlWrappedValue");
                if (string.IsNullOrEmpty(interpreterUrl))
                {
                    interpreterUrl = GetString(iu, "trustedResourceUrl");
                }
            }

            string program = GetString(bg, "program");
            string globalName = GetString(bg, "globalName");
            if (string.IsNullOrEmpty(program) || string.IsNullOrEmpty(globalName))
            {
                return null;
            }

            if (interpreterUrl.StartsWith("//", StringComparison.Ordinal))
            {
                interpreterUrl = "https:" + interpreterUrl;
            }

            return new AttestationChallengeData(interpreterUrl, program, globalName, string.Empty, bg.GetRawText());
        }
        catch
        {
            return null;
        }
    }

    public async Task<ResolvedAudio?> TryResolveSabrFallbackAsync(string videoId, CancellationToken ct)
    {
        if (!_healthTracker.IsHealthy("SABR"))
        {
            return null;
        }

        try
        {
            if (!_sabrBootstraps.TryGetValue(videoId, out SabrFallbackClient.SabrBootstrapInfo? bootstrap) ||
                string.IsNullOrWhiteSpace(bootstrap.ServerAbrStreamingUrl))
            {
                // Last-chance metadata lookup via WEB_REMIX player endpoint if no earlier attempt captured SABR bootstrap
                PlaybackClientProfile? webRemix = AudioPlaybackClients.FirstOrDefault(c => c.Id == "WEB_REMIX");
                if (webRemix is not null)
                {
                    _ = await ResolveViaClientProfileAsync(videoId, webRemix, forceRefreshVisitor: false, ct).ConfigureAwait(false);
                    _sabrBootstraps.TryGetValue(videoId, out bootstrap);
                }
            }

            if (bootstrap is null || string.IsNullOrWhiteSpace(bootstrap.ServerAbrStreamingUrl))
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(bootstrap.PoToken) && !string.IsNullOrWhiteSpace(bootstrap.VisitorData))
            {
                string? pot = await ResolvePoTokenAsync(videoId, bootstrap.VisitorData, forceRefresh: false, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(pot))
                {
                    bootstrap = bootstrap with { PoToken = pot };
                }
            }

            SabrFallbackClient.SabrAudioPayload? payload = await _sabrClient
                .TryResolveSabrFallbackAsync(bootstrap, _streamHttpClient, WebUserAgent, ct)
                .ConfigureAwait(false);

            if (payload is null || payload.AudioBytes.Length == 0)
            {
                _healthTracker.MarkFailure("SABR", "SABR_NO_AUDIO");
                return null;
            }

            _chunkCache.SetMetadata(videoId, payload.MimeType, payload.Itag, payload.TotalLength);
            _chunkCache.StoreChunk(videoId, payload.MimeType, payload.Itag, payload.TotalLength, 0, payload.AudioBytes);
            _healthTracker.MarkSuccess("SABR");

            return new ResolvedAudio(
                videoId,
                $"sabr://{videoId}",
                payload.MimeType,
                payload.Itag,
                payload.TotalLength,
                payload.Title,
                payload.Artist,
                payload.DurationSec,
                WebUserAgent,
                "SABR",
                DateTimeOffset.UtcNow.Add(StreamCacheTtl));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            _healthTracker.MarkFailure("SABR", "SABR_EXCEPTION");
            return null;
        }
    }

    private async Task<bool> TryServeSabrBufferedResponseAsync(
        HttpListenerContext context,
        string videoId,
        ResolvedAudio resolved,
        bool hasClientRange,
        long clientStart,
        long? clientRequestedEnd,
        bool isHead,
        CancellationToken ct)
    {
        if (!_chunkCache.TryGetMetadata(videoId, out string cachedMime, out _, out long totalLen) || totalLen <= 0)
        {
            return false;
        }

        string mime = string.IsNullOrWhiteSpace(cachedMime) ? resolved.MimeType : cachedMime;
        HttpListenerResponse resp = context.Response;
        ApplyCorsHeaders(resp, context.Request);
        resp.ContentType = string.IsNullOrWhiteSpace(mime) ? "audio/mp4" : mime;
        resp.Headers["Accept-Ranges"] = "bytes";
        resp.Headers["X-Kurfa-Client"] = "SABR";

        if (hasClientRange)
        {
            if (clientStart >= totalLen)
            {
                resp.StatusCode = 416;
                resp.StatusDescription = "Range Not Satisfiable";
                resp.Headers["Content-Range"] = $"bytes */{totalLen}";
                resp.ContentLength64 = 0;
                return true;
            }

            long reqEnd = clientRequestedEnd.HasValue ? Math.Min(clientRequestedEnd.Value, totalLen - 1) : (totalLen - 1);
            if (!_chunkCache.TryReadRange(videoId, clientStart, reqEnd, out byte[] slice, out _, out _, out _))
            {
                return false;
            }

            long sliceEnd = clientStart + slice.Length - 1;
            resp.StatusCode = 206;
            resp.StatusDescription = "Partial Content";
            resp.Headers["Content-Range"] = $"bytes {clientStart}-{sliceEnd}/{totalLen}";
            resp.ContentLength64 = slice.Length;
            if (!isHead)
            {
                await resp.OutputStream.WriteAsync(slice, ct).ConfigureAwait(false);
                await resp.OutputStream.FlushAsync(ct).ConfigureAwait(false);
            }
            return true;
        }

        resp.StatusCode = 200;
        resp.StatusDescription = "OK";
        resp.ContentLength64 = totalLen;
        if (isHead)
        {
            return true;
        }

        long offset = 0;
        while (offset < totalLen)
        {
            long chunkEnd = Math.Min(totalLen - 1, offset + MaxAdaptiveUpstreamChunkBytes - 1);
            if (!_chunkCache.TryReadRange(videoId, offset, chunkEnd, out byte[] part, out _, out _, out _) || part.Length == 0)
            {
                break;
            }
            await resp.OutputStream.WriteAsync(part, ct).ConfigureAwait(false);
            offset += part.Length;
        }
        await resp.OutputStream.FlushAsync(ct).ConfigureAwait(false);
        return true;
    }

    private async Task HandleLocalLyricsRequestAsync(HttpListenerContext context, bool isHead, CancellationToken ct)
    {
        ApplyCorsHeaders(context.Response, context.Request);

        string? rawPath = context.Request.QueryString["path"];
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.IndexOf('\0') >= 0)
        {
            await WriteJsonAsync(context.Response, 400, new { success = false, error = "Missing or invalid path" }, isHead, ct).ConfigureAwait(false);
            return;
        }

        string decoded = Uri.UnescapeDataString(rawPath).Trim();
        if (decoded.StartsWith(@"\\", StringComparison.Ordinal) ||
            decoded.Contains("..", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(decoded))
        {
            await WriteJsonAsync(context.Response, 403, new { success = false, error = "Forbidden path" }, isHead, ct).ConfigureAwait(false);
            return;
        }

        string musicDirRaw = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (string.IsNullOrWhiteSpace(musicDirRaw))
        {
            await WriteJsonAsync(context.Response, 403, new { success = false, error = "Music folder unavailable" }, isHead, ct).ConfigureAwait(false);
            return;
        }

        string fullMusicDir;
        string fullTargetPath;
        try
        {
            fullMusicDir = Path.GetFullPath(musicDirRaw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
            fullTargetPath = Path.GetFullPath(decoded);
        }
        catch
        {
            await WriteJsonAsync(context.Response, 400, new { success = false, error = "Invalid path" }, isHead, ct).ConfigureAwait(false);
            return;
        }

        if (!fullTargetPath.StartsWith(fullMusicDir, StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(context.Response, 403, new { success = false, error = "Path outside user music folder" }, isHead, ct).ConfigureAwait(false);
            return;
        }

        var result = ReadLocalLyricsForFile(fullTargetPath, fullMusicDir);
        int status = result.Found ? 200 : (File.Exists(fullTargetPath) ? 200 : 404);
        await WriteJsonAsync(context.Response, status, new
        {
            success = result.Found,
            synced = result.Synced,
            lrc = result.Lrc,
            plain = result.Plain,
            source = result.Source
        }, isHead, ct).ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync(
        HttpListenerResponse response,
        int statusCode,
        object payload,
        bool isHead,
        CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(payload);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        if (!isHead)
        {
            await response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await response.OutputStream.FlushAsync(ct).ConfigureAwait(false);
        }
    }

    public sealed record LocalLyricsLookupResult(bool Found, bool Synced, string? Lrc, string? Plain, string? Source);

    public static LocalLyricsLookupResult ReadLocalLyricsForFile(string fullAudioPath, string? allowedMusicRootWithSep = null)
    {
        try
        {
            string lrcPath = Path.ChangeExtension(fullAudioPath, ".lrc");
            if (!string.IsNullOrEmpty(lrcPath) &&
                (allowedMusicRootWithSep is null || Path.GetFullPath(lrcPath).StartsWith(allowedMusicRootWithSep, StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(lrcPath))
            {
                string rawLrc = ReadTextWithUtf8Fallback(lrcPath);
                if (!string.IsNullOrWhiteSpace(rawLrc))
                {
                    bool hasTimestamps = Regex.IsMatch(rawLrc, @"\[\d{1,3}:\d{2}(?:[.:]\d{1,3})?\]");
                    string plain = hasTimestamps ? StripLrcTimestamps(rawLrc) : rawLrc.Trim();
                    return new LocalLyricsLookupResult(true, hasTimestamps, hasTimestamps ? rawLrc.Trim() : null, plain, "lrc_file");
                }
            }

            if (File.Exists(fullAudioPath) &&
                string.Equals(Path.GetExtension(fullAudioPath), ".mp3", StringComparison.OrdinalIgnoreCase))
            {
                LocalLyricsLookupResult? id3Lyrics = TryReadId3v2Lyrics(fullAudioPath);
                if (id3Lyrics is not null)
                {
                    return id3Lyrics;
                }
            }
        }
        catch
        {
            // Ignore malformed lyrics/tags
        }

        return new LocalLyricsLookupResult(false, false, null, null, null);
    }

    private static string ReadTextWithUtf8Fallback(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static LocalLyricsLookupResult? TryReadId3v2Lyrics(string mp3Path)
    {
        using var fs = new FileStream(mp3Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (fs.Length < 10) return null;

        Span<byte> hdr = stackalloc byte[10];
        if (fs.Read(hdr) != 10) return null;
        if (hdr[0] != 'I' || hdr[1] != 'D' || hdr[2] != '3') return null;

        byte major = hdr[3];
        byte tagFlags = hdr[5];
        if (major is < 2 or > 4) return null;

        int tagSize = ((hdr[6] & 0x7F) << 21)
                    | ((hdr[7] & 0x7F) << 14)
                    | ((hdr[8] & 0x7F) << 7)
                    | (hdr[9] & 0x7F);
        if (tagSize <= 0) return null;

        int toRead = (int)Math.Min(tagSize, Math.Min(fs.Length - 10, 4 * 1024 * 1024));
        byte[] tagData = new byte[toRead];
        int actualRead = fs.Read(tagData, 0, toRead);
        if (actualRead <= 0) return null;

        int pos = 0;
        if (major >= 3 && (tagFlags & 0x40) != 0 && actualRead >= 4)
        {
            int extSize = major == 4
                ? (((tagData[0] & 0x7F) << 21) | ((tagData[1] & 0x7F) << 14) | ((tagData[2] & 0x7F) << 7) | (tagData[3] & 0x7F))
                : BinaryPrimitives.ReadInt32BigEndian(tagData.AsSpan(0, 4)) + 4;
            if (extSize > 0 && extSize < actualRead)
            {
                pos = extSize;
            }
        }

        string? usltFound = null;

        while (pos < actualRead)
        {
            if (tagData[pos] == 0) break;

            string frameId;
            int frameSize;
            int frameHeaderLen;
            bool frameUnsync = (tagFlags & 0x80) != 0;

            if (major == 2)
            {
                if (pos + 6 > actualRead) break;
                frameId = Encoding.ASCII.GetString(tagData, pos, 3);
                frameSize = (tagData[pos + 3] << 16) | (tagData[pos + 4] << 8) | tagData[pos + 5];
                frameHeaderLen = 6;
            }
            else
            {
                if (pos + 10 > actualRead) break;
                frameId = Encoding.ASCII.GetString(tagData, pos, 4);
                frameSize = major == 4
                    ? (((tagData[pos + 4] & 0x7F) << 21) | ((tagData[pos + 5] & 0x7F) << 14) | ((tagData[pos + 6] & 0x7F) << 7) | (tagData[pos + 7] & 0x7F))
                    : BinaryPrimitives.ReadInt32BigEndian(tagData.AsSpan(pos + 4, 4));
                if (major == 4 && (tagData[pos + 9] & 0x02) != 0)
                {
                    frameUnsync = true;
                }
                frameHeaderLen = 10;
            }

            pos += frameHeaderLen;
            if (frameSize <= 0 || pos + frameSize > actualRead) break;

            ReadOnlySpan<byte> rawPayload = tagData.AsSpan(pos, frameSize);
            pos += frameSize;

            if (frameId is "SYLT" or "SLT")
            {
                byte[] payload = frameUnsync ? UndoId3Unsync(rawPayload) : rawPayload.ToArray();
                LocalLyricsLookupResult? sylt = DecodeSyltFrame(payload);
                if (sylt is not null)
                {
                    return sylt;
                }
            }
            else if (frameId is "USLT" or "ULT" && usltFound is null)
            {
                byte[] payload = frameUnsync ? UndoId3Unsync(rawPayload) : rawPayload.ToArray();
                usltFound = DecodeUsltFrame(payload);
            }
        }

        if (!string.IsNullOrWhiteSpace(usltFound))
        {
            string trimmed = usltFound.Trim();
            bool hasLrc = Regex.IsMatch(trimmed, @"\[\d{1,3}:\d{2}(?:[.:]\d{1,3})?\]");
            string plain = hasLrc ? StripLrcTimestamps(trimmed) : trimmed;
            return new LocalLyricsLookupResult(true, hasLrc, hasLrc ? trimmed : null, plain, "id3_uslt");
        }

        return null;
    }

    private static byte[] UndoId3Unsync(ReadOnlySpan<byte> src)
    {
        var list = new List<byte>(src.Length);
        for (int i = 0; i < src.Length; i++)
        {
            byte b = src[i];
            list.Add(b);
            if (b == 0xFF && i + 1 < src.Length && src[i + 1] == 0x00)
            {
                i++;
            }
        }
        return list.ToArray();
    }

    private static string? DecodeUsltFrame(byte[] payload)
    {
        if (payload.Length < 5) return null;
        byte enc = payload[0];
        // Bytes 1..3 are ISO-639-2 language code
        int idx = 4;
        int descEnd = FindId3Terminator(payload, idx, enc);
        if (descEnd < 0) return null;
        idx = descEnd + GetId3TerminatorWidth(enc);
        if (idx >= payload.Length) return null;

        string text = DecodeId3String(payload.AsSpan(idx), enc);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static LocalLyricsLookupResult? DecodeSyltFrame(byte[] payload)
    {
        if (payload.Length < 7) return null;
        byte enc = payload[0];
        // Bytes 1..3: language, byte 4: timestamp format (2=ms), byte 5: content type
        byte tsFormat = payload[4];
        int idx = 6;
        int descEnd = FindId3Terminator(payload, idx, enc);
        if (descEnd < 0) return null;
        idx = descEnd + GetId3TerminatorWidth(enc);

        var lrcSb = new StringBuilder();
        var plainSb = new StringBuilder();
        int termWidth = GetId3TerminatorWidth(enc);

        while (idx < payload.Length)
        {
            int textEnd = FindId3Terminator(payload, idx, enc);
            if (textEnd < 0) break;

            string line = DecodeId3String(payload.AsSpan(idx, textEnd - idx), enc).Replace("\r", string.Empty).Replace("\n", " ").Trim();
            idx = textEnd + termWidth;
            if (idx + 4 > payload.Length) break;

            uint tsVal = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(idx, 4));
            idx += 4;

            long ms = tsFormat == 2 ? tsVal : tsVal * 26L;
            long mins = ms / 60_000L;
            long secs = (ms % 60_000L) / 1000L;
            long cs = (ms % 1000L) / 10L;

            lrcSb.Append('[').Append(mins.ToString("D2", CultureInfo.InvariantCulture))
                 .Append(':').Append(secs.ToString("D2", CultureInfo.InvariantCulture))
                 .Append('.').Append(cs.ToString("D2", CultureInfo.InvariantCulture))
                 .Append(']').AppendLine(line);
            if (!string.IsNullOrEmpty(line))
            {
                plainSb.AppendLine(line);
            }
        }

        string lrc = lrcSb.ToString().Trim();
        if (string.IsNullOrEmpty(lrc)) return null;
        return new LocalLyricsLookupResult(true, true, lrc, plainSb.ToString().Trim(), "id3_sylt");
    }

    private static int FindId3Terminator(byte[] data, int start, byte enc)
    {
        if (enc is 1 or 2)
        {
            for (int i = start; i + 1 < data.Length; i += 2)
            {
                if (data[i] == 0 && data[i + 1] == 0) return i;
            }
            return -1;
        }
        for (int i = start; i < data.Length; i++)
        {
            if (data[i] == 0) return i;
        }
        return -1;
    }

    private static int GetId3TerminatorWidth(byte enc) => enc is 1 or 2 ? 2 : 1;

    private static string DecodeId3String(ReadOnlySpan<byte> bytes, byte enc)
    {
        if (bytes.IsEmpty) return string.Empty;
        return enc switch
        {
            0 => Encoding.Latin1.GetString(bytes),
            1 => DecodeUtf16WithBom(bytes),
            2 => Encoding.BigEndianUnicode.GetString(bytes),
            3 => Encoding.UTF8.GetString(bytes),
            _ => Encoding.UTF8.GetString(bytes)
        };
    }

    private static string DecodeUtf16WithBom(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes[2..]);
            }
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(bytes[2..]);
            }
        }
        return Encoding.Unicode.GetString(bytes);
    }

    private static string StripLrcTimestamps(string lrc)
    {
        string stripped = Regex.Replace(lrc, @"\[\d{1,3}:\d{2}(?:[.:]\d{1,3})?\]", string.Empty);
        stripped = Regex.Replace(stripped, @"<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>", string.Empty);
        var lines = stripped.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !Regex.IsMatch(l, @"^\[(?:ti|ar|al|au|by|offset|length|re|ve):.*\]$", RegexOptions.IgnoreCase));
        return string.Join("\n", lines);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _cts.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }
        try { _listener?.Close(); } catch { /* ignore */ }

        try
        {
            _acceptLoopTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ignore shutdown wait errors
        }

        _apiHttpClient.Dispose();
        _streamHttpClient.Dispose();
        _visitorSemaphore.Dispose();
        _poTokenSemaphore.Dispose();
        _cts.Dispose();
    }
}
