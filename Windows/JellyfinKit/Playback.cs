namespace PluuuPlayer.JellyfinKit;

public sealed record ExternalSubtitle(string Url, string? Title, string? Language, string? Format, bool IsForced, bool IsHearingImpaired);

public enum StreamMethod
{
    /// <summary>Die App öffnet eine Online-Quelle selbst, ohne Umweg über den Server.</summary>
    Remote,
    /// <summary>Der Server schickt die Originaldatei.</summary>
    Server,
    /// <summary>Der Server wandelt den Film um.</summary>
    Transcode,
    /// <summary>Die Datei liegt schon auf dem Gerät.</summary>
    Local,
}

/// <summary>Ein möglicher Weg vom Film zum Player.</summary>
public sealed record StreamCandidate(StreamMethod Method, string Url, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>Playlist statt einer einzelnen Datei, etwa bei Internet-Sendern.</summary>
    public bool IsPlaylist => Url.Split('?')[0].EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Ergebnis einer kurzen Probe: Lässt sich aus der Mitte der Datei lesen? Nur dann kann man spulen.</summary>
public enum RangeSupport { Supported, Unsupported, Unreachable }

/// <summary>Alles, was der Player zum Starten braucht.</summary>
public sealed record PlaybackPlan(
    string ItemId,
    JellyfinMediaSource Source,
    /// Alle Fassungen des Titels, etwa 4K und 1080p.
    IReadOnlyList<JellyfinMediaSource> Versions,
    string? PlaySessionId,
    IReadOnlyList<StreamCandidate> Candidates,
    IReadOnlyList<ExternalSubtitle> ExternalSubtitles)
{
    /// <summary>Der Server soll umwandeln, weil es kleiner oder in einem anderen Tonformat sein soll. Das Original ist dann nur die Notlösung.</summary>
    public bool PrefersTranscode { get; init; }

    /// <summary>Gewünscht war eine umgewandelte Fassung, der Server bietet aber keine an.</summary>
    public bool LacksTranscode { get; init; }

    /// <summary>Was über die Qualität zu sagen ist, sobald der Titel läuft.</summary>
    /// <param name="isAsked">Jemand hat sie gerade umgestellt und will wissen, was daraus wurde.</param>
    public string? QualityNote(StreamQuality quality, StreamMethod method, bool isAsked) =>
        method == StreamMethod.Transcode ? isAsked && quality != StreamQuality.Original ? $"Dein Server verkleinert jetzt auf {quality.Title()}." : null
        : LacksTranscode ? "Der Server kann diesen Titel nicht verkleinern. Es läuft das Original."
        : PrefersTranscode && method != StreamMethod.Local && !quality.Fits(Source) ? "Der Server konnte gerade nicht verkleinern. Es läuft das Original."
        : !isAsked ? null
        : quality == StreamQuality.Original ? "Es läuft das Original." : "Diese Datei ist schon klein genug. Es läuft das Original.";

    /// <summary>
    /// Bringt die Wege in die Reihenfolge, in der sie versucht werden. Das Original gewinnt, solange man darin
    /// spulen kann. Sonst ist die umgewandelte Fassung besser, denn darin gehen Spulen und Tonspur-Wechsel.
    /// </summary>
    public List<StreamCandidate> Ordered(IReadOnlyDictionary<StreamCandidate, RangeSupport> support)
    {
        // Ein Sender lässt sich nie ab der Mitte lesen. Hier gilt die Reihenfolge des Plans.
        if (Source.IsLive) return [.. Candidates];
        return [.. Candidates.OrderBy(candidate => candidate.Method switch
        {
            StreamMethod.Local => 0,
            StreamMethod.Transcode => PrefersTranscode ? -1 : 1,
            _ => support.GetValueOrDefault(candidate, RangeSupport.Unreachable) switch
            {
                RangeSupport.Supported => 0,
                RangeSupport.Unsupported => 2,
                _ => 3,
            },
        })];
    }
}

/// <summary>Auswahl für den Server, wenn er den Film umwandelt. Dann wechselt nur er die Tonspur.</summary>
public sealed record TranscodeSelection(int? AudioIndex = null, int? SubtitleIndex = null);

internal sealed record PlaybackReport(
    string ItemId, string? MediaSourceId, string? PlaySessionId, string? LiveStreamId, string PlayMethod, long PositionTicks, bool IsPaused, int? VolumeLevel = null, bool IsMuted = false)
{
    public bool CanSeek => true;
}

/// <summary>Was ein anderes Gerät beim Fernsteuern außer der Stelle noch sehen will.</summary>
public sealed record PlayerState(bool IsPaused, int? Volume = null, bool IsMuted = false);

/// <summary>
/// Sagt dem Server, was die App selbst abspielen kann. Alles, was hier steht, schickt Jellyfin unverändert
/// (Direct Play). libmpv spielt noch mehr, die Listen decken ab, was in Mediatheken vorkommt.
/// </summary>
internal static class DeviceProfile
{
    /// <summary>1 Gbit/s: praktisch unbegrenzt, passt aber noch in das Int32-Feld des Servers.</summary>
    public const int MaxBitrate = 1_000_000_000;

    private const string Containers =
        "mkv,webm,mp4,m4v,mov,3gp,3g2,ts,mpegts,m2ts,mts,mpeg,mpg,vob,avi,divx,ogv,ogg,flv,asf,wmv,rm,rmvb,iso";

    private const string VideoCodecs =
        "h264,hevc,av1,vp9,vp8,mpeg2video,mpeg4,msmpeg4,msmpeg4v1,msmpeg4v2,msmpeg4v3,vc1,wmv1,wmv2,wmv3,flv1,vp6,vp6f,h263,"
        + "theora,rv10,rv20,rv30,rv40,qtrle";

    private const string AudioCodecs =
        "aac,aac_latm,ac3,eac3,truehd,mlp,dts,dca,flac,alac,mp1,mp2,mp3,opus,vorbis,pcm_s16le,pcm_s16be,pcm_s24le,pcm_s24be,"
        + "pcm_s32le,pcm_s32be,pcm_f32le,pcm_f64le,pcm_u8,pcm_alaw,pcm_mulaw,pcm_bluray,pcm_dvd,wmav1,wmav2,wmapro,wmalossless,"
        + "cook,amr_nb,amr_wb";

    private static readonly string[] SubtitleFormats =
        ["srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text", "pgssub", "sup", "dvdsub", "dvbsub"];

    public static object For(StreamOptions options) => new
    {
        Name = "Pluuu Player",
        MaxStreamingBitrate = options.Quality.Limits().Bitrate,
        MaxStaticBitrate = MaxBitrate,
        DirectPlayProfiles = new[]
        {
            new
            {
                Type = "Video", Container = Containers, VideoCodec = VideoCodecs,
                AudioCodec = options.ServerConvertsDts ? string.Join(',', AudioCodecs.Split(',').Except(["dts", "dca"])) : AudioCodecs,
            },
        },
        TranscodingProfiles = new[]
        {
            new
            {
                Type = "Video", Context = "Streaming", Protocol = "hls",
                // H.264 und AAC in einem Transportstrom: das älteste und verträglichste Format, gerade für Sender.
                Container = options.ForcesTranscode ? "ts" : "mp4", VideoCodec = options.ForcesTranscode ? "h264" : "hevc,h264",
                AudioCodec = options.ForcesTranscode ? "aac,ac3" : options.ServerConvertsDts ? "ac3,eac3,aac" : "eac3,ac3,aac",
                MaxAudioChannels = "6", MinSegments = 2, BreakOnNonKeyFrames = true,
            },
        },
        CodecProfiles = options.Quality == StreamQuality.Original ? [] : new[]
        {
            new
            {
                Type = "Video",
                Conditions = new[] { new { Condition = "LessThanEqual", Property = "Height", Value = $"{options.Quality.Limits().Height}", IsRequired = false } },
            },
        },
        SubtitleProfiles = SubtitleFormats.SelectMany(format =>
            new[] { new { Format = format, Method = "Embed" }, new { Format = format, Method = "External" } }).ToArray(),
    };
}

public sealed partial class JellyfinClient
{
    /// <summary>
    /// Alle Fassungen eines Titels, wie sie auf seiner Seite stehen. Beim Abspielen nennt der Server manchmal nur eine: immer, wenn schon eine gewählt ist, und bei
    /// manchen Plugins für Online-Quellen auch sonst, vor allem bei Folgen.
    /// </summary>
    public async Task<IReadOnlyList<JellyfinMediaSource>> Versions(string itemId)
    {
        var first = await Listed();
        if (first.Count > 1) return first;
        var offered = (await PlaybackPlan(itemId)).Versions;
        // Eine Datei auf dem Server ist wirklich nur eine.
        if (offered.Count > 1 || (offered.FirstOrDefault() ?? first.FirstOrDefault())?.Protocol == "File") return offered.Count < first.Count ? first : offered;
        // Hat die Suche des Plugins beim ersten Mal nicht geklappt, holt es sie beim Abspielen nach, nennt dort aber nur eine. Alle stehen erst danach auf der Seite.
        var again = await Listed();
        return again.Count > 1 ? again : offered.Count == 0 ? first : offered;

        // Auch hier suchen Plugins ihre Quellen erst jetzt.
        async Task<List<JellyfinMediaSource>> Listed()
        {
            try { return (await Send<JellyfinItem>(HttpMethod.Get, $"/Items/{itemId}", UserQuery, timeout: 90)).MediaSources ?? []; }
            catch (JellyfinException) { return []; }
        }
    }

    public async Task<PlaybackPlan> PlaybackPlan(
        string itemId, string? mediaSourceId = null, JellyfinMediaSource? like = null, TranscodeSelection? selection = null, StreamOptions? options = null,
        CancellationToken cancel = default)
    {
        options ??= new StreamOptions();
        var isDirect = options is { Quality: StreamQuality.Original, ForcesTranscode: false };
        // Plugins suchen Online-Quellen erst jetzt, das kann dauern.
        var response = await Send<PlaybackInfoResponse>(HttpMethod.Post, $"/Items/{itemId}/PlaybackInfo", UserQuery, new
        {
            Credentials?.UserId,
            MediaSourceId = mediaSourceId,
            AudioStreamIndex = selection?.AudioIndex,
            SubtitleStreamIndex = selection?.SubtitleIndex,
            AlwaysBurnInSubtitleWhenTranscoding = selection?.SubtitleIndex is not null,
            MaxStreamingBitrate = options.Quality.Limits().Bitrate,
            // Nur ohne das Original nennt der Server eine Adresse für die umgewandelte Fassung.
            EnableDirectPlay = isDirect,
            EnableDirectStream = isDirect,
            EnableTranscoding = true,
            AutoOpenLiveStream = true,
            DeviceProfile = DeviceProfile.For(options),
        }, timeout: 90, cancel);
        return Plan(itemId, response, mediaSourceId, like, options);
    }

    internal PlaybackPlan Plan(
        string itemId, PlaybackInfoResponse response, string? mediaSourceId = null, JellyfinMediaSource? like = null, StreamOptions? options = null)
    {
        options ??= new StreamOptions();
        var sources = response.MediaSources ?? [];
        var source = sources.FirstOrDefault(source => mediaSourceId is not null && source.Id == mediaSourceId)
            ?? (like is null ? null : VersionInfo.Closest(like, sources))
            ?? sources.FirstOrDefault(source => source.SupportsDirectPlay == true) ?? sources.FirstOrDefault()
            ?? throw JellyfinException.NotPlayable(response.ErrorCode);

        var own = new Dictionary<string, string> { ["Authorization"] = AuthorizationHeader };
        var remote = RemoteCandidate(source);
        // Auch wenn der Server „kein Direct Play" meldet: Der Player kann mehr, als der Server annimmt.
        var server = new StreamCandidate(StreamMethod.Server, Url($"/Videos/{itemId}/stream",
        [
            ("static", "true"), ("mediaSourceId", source.Id), ("playSessionId", response.PlaySessionId), ("deviceId", Info.DeviceId),
            ("tag", source.ETag), ("liveStreamId", source.LiveStreamId),
        ]), own);
        var transcode = source.TranscodingUrl is { } path ? new StreamCandidate(StreamMethod.Transcode, ServerUrl(path), own) : null;
        StreamCandidate?[] ways = source.IsLive
            // Sender, die nicht als Playlist kommen, holt der Server nur einmal ab und verteilt sie. Viele Anbieter erlauben keine zweite
            // Verbindung, deshalb ist der direkte Weg dort nur die Notlösung. Playlisten reicht der Server dagegen nur ohne ihren Inhalt durch.
            ? remote?.IsPlaylist == true ? [remote, transcode, server] : [server, transcode, remote]
            // Eine Quelle aus einem Add-on kennt der Server nicht.
            : AddonLibrary.OwnsFile(source.Id) ? [remote] : [remote, server, transcode];

        var wantsTranscode = options.ForcesTranscode || !options.Quality.Fits(source)
            || options.ServerConvertsDts && source.MainAudio?.Codec?.ToLowerInvariant() is "dts" or "dca";
        var candidates = ways.OfType<StreamCandidate>().ToList();
        if (wantsTranscode && transcode is not null) candidates = [transcode, .. candidates.Where(way => way != transcode)];
        return new PlaybackPlan(itemId, source, sources, response.PlaySessionId, candidates,
            source.SubtitleStreams.Select(ExternalSubtitle).OfType<ExternalSubtitle>().ToList())
        {
            PrefersTranscode = wantsTranscode && transcode is not null, LacksTranscode = wantsTranscode && transcode is null,
        };
    }

    /// <summary>
    /// Online-Quellen öffnet die App wie die Jellyfin-Weboberfläche direkt. Ältere Server reichen sie nur durch
    /// und verbieten dabei das Spulen. Das Jellyfin-Token geht nie an fremde Server.
    /// </summary>
    private StreamCandidate? RemoteCandidate(JellyfinMediaSource source)
    {
        if (source.Protocol != "Http" || !Uri.TryCreate(source.Path, UriKind.Absolute, out var url)
            || url.Scheme is not ("http" or "https")
            // „localhost“ meint den Server selbst. Ein Add-on darf dagegen auf diesem PC laufen.
            || url.IsLoopback && !AddonLibrary.OwnsFile(source.Id)) return null;
        // Einen geteilten Sender nennt der Server unter seiner inneren Adresse, von außen ist sie nicht zu erreichen. Der Weg über den Server führt zum selben Strom.
        if (url.AbsolutePath.Contains("/LiveTv/LiveStreamFiles/", StringComparison.OrdinalIgnoreCase)) return null;
        var headers = (source.RequiredHttpHeaders ?? []).Where(header => header.Value is not null)
            .ToDictionary(header => header.Key, header => header.Value!);
        if (Owns(url)) headers["Authorization"] = AuthorizationHeader;
        return new StreamCandidate(StreamMethod.Remote, source.Path!, headers);
    }

    // Eingebettete Untertitel liest der Player selbst aus der Datei.
    private ExternalSubtitle? ExternalSubtitle(JellyfinStream stream) => stream is not { IsExternal: true, DeliveryUrl: { } path } ? null
        : new ExternalSubtitle(ServerUrl(path), stream.Title ?? stream.DisplayTitle, stream.Language, stream.Codec?.ToLowerInvariant(),
            stream.IsForced ?? false, stream.IsHearingImpaired ?? false);

    // Fortschritt melden

    public Task ReportStart(PlaybackPlan plan, StreamMethod method, double seconds) =>
        SendWithoutResult(HttpMethod.Post, "/Sessions/Playing", body: Report(plan, method, seconds, isPaused: false));

    public Task ReportProgress(PlaybackPlan plan, StreamMethod method, double seconds, PlayerState state) =>
        SendWithoutResult(HttpMethod.Post, "/Sessions/Playing/Progress", body: Report(plan, method, seconds, state.IsPaused) with { VolumeLevel = state.Volume, IsMuted = state.IsMuted });

    public Task ReportStop(PlaybackPlan plan, StreamMethod method, double seconds) =>
        SendWithoutResult(HttpMethod.Post, "/Sessions/Playing/Stopped", body: Report(plan, method, seconds, isPaused: true));

    /// <summary>Trägt nach, wie weit ein Film ohne Verbindung geschaut wurde.</summary>
    public Task ReportOffline(string itemId, string? mediaSourceId, double seconds) => SendWithoutResult(
        HttpMethod.Post, "/Sessions/Playing/Stopped",
        body: new PlaybackReport(itemId, mediaSourceId, null, null, "DirectPlay", Ticks.From(seconds), IsPaused: true));

    private static PlaybackReport Report(PlaybackPlan plan, StreamMethod method, double seconds, bool isPaused) => new(
        plan.ItemId, AddonLibrary.OwnsFile(plan.Source.Id) ? null : plan.Source.Id, plan.PlaySessionId, plan.Source.LiveStreamId,
        method == StreamMethod.Transcode ? "Transcode" : "DirectPlay", Ticks.From(seconds), isPaused);
}
