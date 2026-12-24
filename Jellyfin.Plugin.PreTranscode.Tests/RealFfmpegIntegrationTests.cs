using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.PreTranscode.Configuration;
using Jellyfin.Plugin.PreTranscode.Encoding;
using Jellyfin.Plugin.PreTranscode.Ffmpeg;
using Jellyfin.Plugin.PreTranscode.Media;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jellyfin.Plugin.PreTranscode.Tests;

/// <summary>
/// End-to-end validation of the real ffmpeg pipeline (probe -> build command -> run -> verify) using
/// the bundled Jellyfin ffmpeg. Skipped automatically when no ffmpeg/ffprobe is present (e.g. on CI).
/// </summary>
[Trait("Category", "Integration")]
public class RealFfmpegIntegrationTests
{
    [Fact]
    public async Task EndToEnd_ProbeBuildRunVerify()
    {
        var ffmpeg = FfmpegTestBinaries.Find("ffmpeg");
        var ffprobe = FfmpegTestBinaries.Find("ffprobe");
        if (ffmpeg is null || ffprobe is null)
        {
            return; // No ffmpeg on this machine — nothing to exercise. CI installs one.
        }

        var work = Path.Combine(Path.GetTempPath(), "pretranscode-it-" + Path.GetRandomFileName());
        Directory.CreateDirectory(work);
        var source = Path.Combine(work, "source.mkv");
        var output = Path.Combine(work, "output.mp4");

        try
        {
            // 1. Generate a 3s HEVC + AAC clip.
            var genArgs = "-y -f lavfi -i testsrc=size=640x360:rate=24:duration=3 "
                + "-f lavfi -i sine=frequency=1000:duration=3 "
                + "-c:v libx265 -pix_fmt yuv420p -c:a aac -shortest \"" + source + "\"";
            await ProcessRunner.RunAsync(ffmpeg, genArgs, 60000, CancellationToken.None);
            Assert.True(File.Exists(source), "failed to generate test clip");

            var encoder = new Mock<IMediaEncoder>();
            encoder.SetupGet(x => x.EncoderPath).Returns(ffmpeg);
            encoder.SetupGet(x => x.ProbePath).Returns(ffprobe);
            var prober = new MediaProber(encoder.Object, NullLogger<MediaProber>.Instance);

            // 2. Probe the source.
            var info = await prober.ProbeAsync(source, CancellationToken.None);
            Assert.NotNull(info);
            Assert.Equal(640, info!.Width);
            Assert.Equal(360, info.Height);
            Assert.Equal("hevc", info.VideoCodec);
            Assert.True(info.DurationSeconds > 2 && info.DurationSeconds < 4);

            // 3. Build a transcode command to H.264 / AAC / MP4.
            var profile = new EncodingProfile
            {
                VideoCodec = "h264", VideoEncoder = "libx264", VideoQualityMode = QualityMode.Crf, Crf = 30,
                Preset = "ultrafast", AudioCodec = "aac", AudioEncoder = "aac", AudioBitrateKbps = 128,
                Container = "mp4", ResolutionMode = ResolutionMode.Unchanged, ChannelPolicy = AudioChannelPolicy.Unchanged
            };
            var args = FfmpegCommandBuilder.BuildArguments(profile, info, System.Array.Empty<ResolutionPreset>(), source, output);

            // 4. Run the real transcode.
            var (exitCode, stdErr) = await FfmpegExecutor.RunAsync(ffmpeg, args, info.DurationSeconds, null, CancellationToken.None);
            Assert.True(exitCode == 0, "ffmpeg failed: " + stdErr);

            // 5. Verify the output passes our verifier and is actually H.264.
            var (ok, reason) = await OutputVerifier.VerifyAsync(prober, output, info, CancellationToken.None);
            Assert.True(ok, "verification failed: " + reason);

            var outInfo = await prober.ProbeAsync(output, CancellationToken.None);
            Assert.NotNull(outInfo);
            Assert.Equal("h264", outInfo!.VideoCodec);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    [Theory]
    [InlineData("matroska")]
    [InlineData("mp4")]
    public async Task MetadataTags_AreInheritedOverriddenAndCarriedWithStreams(string container)
    {
        var ffmpeg = FfmpegTestBinaries.Find("ffmpeg");
        var ffprobe = FfmpegTestBinaries.Find("ffprobe");
        if (ffmpeg is null || ffprobe is null)
        {
            return;
        }

        var work = Path.Combine(Path.GetTempPath(), "pretranscode-tags-" + Path.GetRandomFileName());
        Directory.CreateDirectory(work);
        var source = Path.Combine(work, "source.mkv");
        var output = Path.Combine(work, container == "mp4" ? "output.mp4" : "output.mkv");
        var subtitle = Path.Combine(work, "subtitle.srt");

        try
        {
            await File.WriteAllTextAsync(subtitle, "1\n00:00:00,000 --> 00:00:01,000\nCaption\n");
            var sourceArgs = new[]
            {
                "-y", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=24:duration=1",
                "-f", "lavfi", "-i", "sine=frequency=1000:duration=1",
                "-i", subtitle,
                "-map", "0:v:0", "-map", "1:a:0", "-map", "2:s:0",
                "-c:v", "mpeg4", "-c:a", "aac", "-c:s", "srt",
                "-metadata", "title=Source title", "-metadata", "genre=Drama",
                "-metadata:s:a:0", "language=eng", "-metadata:s:a:0", "title=Main audio",
                "-disposition:a:0", "default",
                "-metadata:s:s:0", "language=eng", "-metadata:s:s:0", "title=Forced captions",
                "-disposition:s:0", "forced", "-shortest", source
            };
            await ProcessRunner.RunAsync(ffmpeg, sourceArgs, 60000, CancellationToken.None);

            var encoder = new Mock<IMediaEncoder>();
            encoder.SetupGet(x => x.EncoderPath).Returns(ffmpeg);
            encoder.SetupGet(x => x.ProbePath).Returns(ffprobe);
            var prober = new MediaProber(encoder.Object, NullLogger<MediaProber>.Instance);
            var sourceInfo = await prober.ProbeAsync(source, CancellationToken.None);
            Assert.NotNull(sourceInfo);
            Assert.Single(sourceInfo!.AudioStreams);
            Assert.Single(sourceInfo.SubtitleStreams);

            var profile = new EncodingProfile
            {
                VideoCodec = "mpeg4",
                VideoEncoder = "mpeg4",
                AudioCodec = "aac",
                AudioEncoder = "aac",
                Container = container,
                MetadataTitle = "Profile title",
                MetadataDate = "2026",
                MetadataComment = "Profile comment",
                MetadataArtist = "Profile artist",
                MetadataAlbum = "Profile album"
            };
            var args = FfmpegCommandBuilder.BuildArguments(profile, sourceInfo, Array.Empty<ResolutionPreset>(), source, output);
            var (exitCode, stdErr) = await FfmpegExecutor.RunAsync(ffmpeg, args, sourceInfo.DurationSeconds, null, CancellationToken.None);
            Assert.True(exitCode == 0, "ffmpeg failed: " + stdErr);

            var probeArgs = new[]
            {
                "-v", "error", "-show_entries",
                "format_tags:stream=index,codec_type:stream_tags:stream_disposition",
                "-of", "json", output
            };
            var probeOutput = await ProcessRunner.RunAsync(ffprobe, probeArgs, 30000, CancellationToken.None);
            using var document = JsonDocument.Parse(probeOutput);
            var root = document.RootElement;
            var formatTags = root.GetProperty("format").GetProperty("tags");
            Assert.Equal("Profile title", GetTag(formatTags, "title"));
            Assert.Equal("Drama", GetTag(formatTags, "genre"));
            Assert.Equal("2026", GetTag(formatTags, "date"));
            Assert.Equal("Profile comment", GetTag(formatTags, "comment"));
            Assert.Equal("Profile artist", GetTag(formatTags, "artist"));
            Assert.Equal("Profile album", GetTag(formatTags, "album"));

            var streams = root.GetProperty("streams").EnumerateArray().ToArray();
            var audio = Assert.Single(streams, stream => stream.GetProperty("codec_type").GetString() == "audio");
            var audioTags = audio.GetProperty("tags");
            Assert.Equal("eng", GetTag(audioTags, "language"));
            Assert.Equal("Main audio", GetTag(audioTags, "title", "name"));
            Assert.Equal(1, audio.GetProperty("disposition").GetProperty("default").GetInt32());

            var outputSubtitle = Assert.Single(streams, stream => stream.GetProperty("codec_type").GetString() == "subtitle");
            var subtitleTags = outputSubtitle.GetProperty("tags");
            Assert.Equal("eng", GetTag(subtitleTags, "language"));
            Assert.Equal("Forced captions", GetTag(subtitleTags, "title", "name"));
            Assert.Equal(1, outputSubtitle.GetProperty("disposition").GetProperty("forced").GetInt32());
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    private static string? GetTag(JsonElement tags, params string[] names)
    {
        foreach (var tag in tags.EnumerateObject())
        {
            if (Array.Exists(names, name => string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return tag.Value.GetString();
            }
        }

        return null;
    }

    [Fact]
    public async Task HevcVaapi_EncodesUploadedFramesOnTheConfiguredDevice()
    {
        var ffmpeg = FfmpegTestBinaries.Find("ffmpeg");
        var ffprobe = FfmpegTestBinaries.Find("ffprobe");
        const string vaapiDevice = "/dev/dri/renderD128";
        if (ffmpeg is null || ffprobe is null || !File.Exists(vaapiDevice))
        {
            return;
        }

        var encoders = await ProcessRunner.RunAsync(ffmpeg, "-hide_banner -encoders", 30000, CancellationToken.None);
        if (!encoders.Contains("hevc_vaapi", StringComparison.Ordinal))
        {
            return;
        }

        var work = Path.Combine(Path.GetTempPath(), "pretranscode-vaapi-" + Path.GetRandomFileName());
        Directory.CreateDirectory(work);
        var source = Path.Combine(work, "source.mkv");
        var output = Path.Combine(work, "output.mkv");

        try
        {
            await ProcessRunner.RunAsync(
                ffmpeg,
                new[]
                {
                    "-y", "-f", "lavfi", "-i", "testsrc=size=320x180:rate=24:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", source
                },
                60000,
                CancellationToken.None);

            var encoder = new Mock<IMediaEncoder>();
            encoder.SetupGet(x => x.EncoderPath).Returns(ffmpeg);
            encoder.SetupGet(x => x.ProbePath).Returns(ffprobe);
            var prober = new MediaProber(encoder.Object, NullLogger<MediaProber>.Instance);
            var info = await prober.ProbeAsync(source, CancellationToken.None);
            Assert.NotNull(info);

            var profile = new EncodingProfile
            {
                VideoCodec = "hevc",
                VideoEncoder = "hevc_vaapi",
                VideoQualityMode = QualityMode.Crf,
                Crf = 24,
                AudioCodec = "copy",
                Container = "matroska"
            };
            var arguments = FfmpegCommandBuilder.BuildArguments(
                profile, info!, Array.Empty<ResolutionPreset>(), source, output, new[] { "vaapi" }, null, vaapiDevice);
            var (exitCode, stdErr) = await FfmpegExecutor.RunAsync(
                ffmpeg, arguments, info!.DurationSeconds, null, CancellationToken.None);

            Assert.True(exitCode == 0, "VAAPI encode failed: " + stdErr);
            var outputInfo = await prober.ProbeAsync(output, CancellationToken.None);
            Assert.NotNull(outputInfo);
            Assert.Equal("hevc", outputInfo!.VideoCodec);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    [Fact]
    public async Task VaapiZeroCopyPipeline_DecodesScalesAndEncodesOnGpu_AndHandlesSoftwareDecodeFallback()
    {
        var ffmpeg = FfmpegTestBinaries.Find("ffmpeg");
        var ffprobe = FfmpegTestBinaries.Find("ffprobe");
        const string vaapiDevice = "/dev/dri/renderD128";
        if (ffmpeg is null || ffprobe is null || !File.Exists(vaapiDevice))
        {
            return;
        }

        var encoders = await ProcessRunner.RunAsync(ffmpeg, "-hide_banner -encoders", 30000, CancellationToken.None);
        var hwaccels = await ProcessRunner.RunAsync(ffmpeg, "-hide_banner -hwaccels", 30000, CancellationToken.None);
        if (!encoders.Contains("hevc_vaapi", StringComparison.Ordinal)
            || !hwaccels.Contains("vaapi", StringComparison.Ordinal))
        {
            return;
        }

        var work = Path.Combine(Path.GetTempPath(), "pretranscode-vaapi-gpu-" + Path.GetRandomFileName());
        Directory.CreateDirectory(work);
        var hwDecodableSource = Path.Combine(work, "hw_source.mkv");
        var swFallbackSource = Path.Combine(work, "sw_fallback.mkv");
        var hwOutput = Path.Combine(work, "hw_output.mkv");
        var swFallbackOutput = Path.Combine(work, "sw_output.mkv");

        try
        {
            // 1. Hardware-decodable 8-bit H.264 -> scaled on GPU via scale_vaapi -> hevc_vaapi.
            await ProcessRunner.RunAsync(
                ffmpeg,
                new[]
                {
                    "-y", "-f", "lavfi", "-i", "testsrc=size=640x360:rate=24:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", hwDecodableSource
                },
                60000,
                CancellationToken.None);

            // 2. 10-bit H.264 (High 10), which VAAPI cannot decode in hardware -> exercises CPU fallback + hwupload.
            await ProcessRunner.RunAsync(
                ffmpeg,
                new[]
                {
                    "-y", "-f", "lavfi", "-i", "testsrc=size=320x180:rate=24:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p10le", swFallbackSource
                },
                60000,
                CancellationToken.None);

            var encoder = new Mock<IMediaEncoder>();
            encoder.SetupGet(x => x.EncoderPath).Returns(ffmpeg);
            encoder.SetupGet(x => x.ProbePath).Returns(ffprobe);
            var prober = new MediaProber(encoder.Object, NullLogger<MediaProber>.Instance);

            var hwInfo = await prober.ProbeAsync(hwDecodableSource, CancellationToken.None);
            Assert.NotNull(hwInfo);

            var scaledProfile = new EncodingProfile
            {
                VideoCodec = "hevc",
                VideoEncoder = "hevc_vaapi",
                VideoQualityMode = QualityMode.Crf,
                Crf = 24,
                ResolutionMode = ResolutionMode.CapWidth,
                MaxWidth = 320,
                AudioCodec = "copy",
                Container = "matroska"
            };
            var hwArgs = FfmpegCommandBuilder.BuildArguments(
                scaledProfile, hwInfo!, Array.Empty<ResolutionPreset>(), hwDecodableSource, hwOutput, new[] { "vaapi" }, "vaapi", vaapiDevice);
            Assert.Contains("-hwaccel_output_format", hwArgs);

            var (hwExit, hwErr) = await FfmpegExecutor.RunAsync(
                ffmpeg, hwArgs, hwInfo!.DurationSeconds, null, CancellationToken.None);
            Assert.True(hwExit == 0, "VAAPI GPU decode+scale+encode failed: " + hwErr);

            var hwOutInfo = await prober.ProbeAsync(hwOutput, CancellationToken.None);
            Assert.NotNull(hwOutInfo);
            Assert.Equal("hevc", hwOutInfo!.VideoCodec);
            Assert.Equal(320, hwOutInfo.Width);
            Assert.Equal(180, hwOutInfo.Height);

            var swInfo = await prober.ProbeAsync(swFallbackSource, CancellationToken.None);
            Assert.NotNull(swInfo);

            var tenBitProfile = new EncodingProfile
            {
                VideoCodec = "hevc",
                VideoEncoder = "hevc_vaapi",
                VideoQualityMode = QualityMode.Crf,
                Crf = 24,
                AudioCodec = "copy",
                Container = "matroska"
            };
            var swArgs = FfmpegCommandBuilder.BuildArguments(
                tenBitProfile, swInfo!, Array.Empty<ResolutionPreset>(), swFallbackSource, swFallbackOutput, new[] { "vaapi" }, "vaapi", vaapiDevice);
            Assert.Contains("-hwaccel_output_format", swArgs);

            var (swExit, swErr) = await FfmpegExecutor.RunAsync(
                ffmpeg, swArgs, swInfo!.DurationSeconds, null, CancellationToken.None);
            Assert.True(swExit == 0, "VAAPI pipeline software-decode fallback failed: " + swErr);

            var swOutInfo = await prober.ProbeAsync(swFallbackOutput, CancellationToken.None);
            Assert.NotNull(swOutInfo);
            Assert.Equal("hevc", swOutInfo!.VideoCodec);
            Assert.Equal(10, swOutInfo.BitDepth);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    /// <summary>
    /// The audio/container negotiation, against the real muxer that made it necessary. An mkv source's
    /// TrueHD track has no mp4 sample-entry tag, so the naive "copy audio into mp4" this plugin used to
    /// emit is rejected by the muxer and takes the whole encode down with it. Both halves are asserted:
    /// that the old command really does fail, and that the one the builder produces now succeeds and
    /// lands the track in a codec the container can hold.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AudioNegotiation_TrueHdIntoMp4_ReEncodesWhereCopyWouldFail()
    {
        var ffmpeg = FfmpegTestBinaries.Find("ffmpeg");
        var ffprobe = FfmpegTestBinaries.Find("ffprobe");
        if (ffmpeg is null || ffprobe is null)
        {
            return; // No ffmpeg on this machine — nothing to exercise. CI installs one.
        }

        var work = Path.Combine(Path.GetTempPath(), "pretranscode-audio-" + Path.GetRandomFileName());
        Directory.CreateDirectory(work);
        var source = Path.Combine(work, "source.mkv");

        try
        {
            // TrueHD's encoder is marked experimental, hence -strict -2. This is test scaffolding, not
            // something the plugin ever does.
            await ProcessRunner.RunAsync(
                ffmpeg,
                new[]
                {
                    "-y", "-f", "lavfi", "-i", "testsrc=size=320x180:rate=24:duration=2",
                    "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                    "-c:v", "libx264", "-preset", "ultrafast", "-crf", "30",
                    "-c:a", "truehd", "-strict", "-2", "-shortest", source
                },
                60000,
                CancellationToken.None);

            var encoder = new Mock<IMediaEncoder>();
            encoder.SetupGet(x => x.EncoderPath).Returns(ffmpeg);
            encoder.SetupGet(x => x.ProbePath).Returns(ffprobe);
            var prober = new MediaProber(encoder.Object, NullLogger<MediaProber>.Instance);

            var info = await prober.ProbeAsync(source, CancellationToken.None);
            if (info is null || info.AudioStreams.Count == 0
                || !string.Equals(info.AudioStreams[0].Codec, "truehd", StringComparison.OrdinalIgnoreCase))
            {
                return; // This build cannot produce TrueHD; nothing to prove here.
            }

            // The command the plugin used to build: audio copied wholesale into mp4.
            var naive = Path.Combine(work, "naive.mp4");
            var (naiveExit, _) = await FfmpegExecutor.RunAsync(
                ffmpeg,
                new[]
                {
                    "-y", "-hide_banner", "-i", source, "-map", "0:V:0", "-map", "0:a?",
                    "-c:v", "libx264", "-preset", "ultrafast", "-crf", "30",
                    "-c:a", "copy", "-f", "mp4", naive
                },
                info.DurationSeconds,
                null,
                CancellationToken.None);
            Assert.True(naiveExit != 0, "copying TrueHD into mp4 was expected to fail, so the negotiation has something to fix");

            // The command it builds now, from a profile that asks for exactly that.
            var output = Path.Combine(work, "output.mp4");
            var profile = new EncodingProfile
            {
                VideoCodec = "h264", VideoEncoder = "libx264", VideoQualityMode = QualityMode.Crf, Crf = 30,
                Preset = "ultrafast", AudioCodec = "copy", AudioEncoder = "aac", AudioBitrateKbps = 128,
                Container = "mp4", ResolutionMode = ResolutionMode.Unchanged, ChannelPolicy = AudioChannelPolicy.Unchanged
            };
            var args = FfmpegCommandBuilder.BuildArguments(profile, info, System.Array.Empty<ResolutionPreset>(), source, output);

            var (exitCode, stdErr) = await FfmpegExecutor.RunAsync(ffmpeg, args, info.DurationSeconds, null, CancellationToken.None);
            Assert.True(exitCode == 0, "ffmpeg failed: " + stdErr);

            var outInfo = await prober.ProbeAsync(output, CancellationToken.None);
            Assert.NotNull(outInfo);
            Assert.Single(outInfo!.AudioStreams);
            Assert.Equal("aac", outInfo.AudioStreams[0].Codec);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    /// <summary>
    /// Locks the <c>-hwaccels</c> parser to whatever the machine's real ffmpeg prints, rather than only
    /// to a captured sample that can go stale.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task HardwareAccelerators_ParseAgreesWithTheRealBinary()
    {
        var ffmpeg = FfmpegTestBinaries.Find("ffmpeg");
        if (ffmpeg is null)
        {
            return;
        }

        var raw = await ProcessRunner.RunAsync(ffmpeg, "-hide_banner -hwaccels", 30000, CancellationToken.None);
        var methods = FfmpegOutputParser.ParseHardwareAccelerators(raw);

        foreach (var method in methods)
        {
            // Never the header or any prose around it, and always something that survives the builder's
            // own validation — a name it rejects would be offered in the UI and then silently dropped.
            Assert.DoesNotContain(' ', method);
            Assert.Equal(method.ToLowerInvariant(), method);
            Assert.Contains(method, raw, StringComparison.Ordinal);
        }

        Assert.Distinct(methods);
    }
    /// <summary>
    /// Issue #14, against the real prober, encoder and verifier. A Matroska container can ask for a crop
    /// (the <c>PixelCrop*</c> elements) which ffprobe reports as side data while leaving width/height at
    /// the coded size, and which ffmpeg then applies by itself. The verifier compared the cropped output
    /// against the uncropped source and discarded a correct three-and-a-half-hour encode.
    /// <para>
    /// The shape here is the reporter's: 16:9 coded, 2.40:1 displayed. Their file was 3840x2160 cropped by
    /// 280 top and bottom; this is the same geometry a quarter of the size, so it runs in seconds.
    /// </para>
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ContainerCroppedSource_IsEncodedAndVerified()
    {
        var ffmpeg = FfmpegTestBinaries.Find("ffmpeg");
        var ffprobe = FfmpegTestBinaries.Find("ffprobe");

        // mkvpropedit is the only way to author container crop: ffmpeg's matroska muxer cannot write
        // PixelCrop elements, and bitstream cropping (an HEVC conformance window) is a different
        // mechanism that ffprobe already reports as the cropped size. CI installs mkvtoolnix for this.
        var mkvpropedit = FfmpegTestBinaries.Find("mkvpropedit");
        if (ffmpeg is null || ffprobe is null || mkvpropedit is null)
        {
            return; // No ffmpeg/mkvtoolnix on this machine — nothing to exercise. CI installs both.
        }

        var work = Path.Combine(Path.GetTempPath(), "pretranscode-crop-" + Path.GetRandomFileName());
        Directory.CreateDirectory(work);
        var source = Path.Combine(work, "source.mkv");
        var output = Path.Combine(work, "output.mp4");

        try
        {
            var genArgs = "-y -f lavfi -i testsrc=size=1920x1080:rate=24:duration=2 "
                + "-f lavfi -i sine=frequency=440:duration=2 "
                + "-c:v libx264 -preset ultrafast -crf 30 -c:a aac -shortest \"" + source + "\"";
            await ProcessRunner.RunAsync(ffmpeg, genArgs, 60000, CancellationToken.None);
            Assert.True(File.Exists(source), "failed to generate test clip");

            // 140 off the top and bottom turns a 16:9 coded frame into a 2.40:1 displayed one.
            await ProcessRunner.RunAsync(
                mkvpropedit,
                "\"" + source + "\" --edit track:v1 --set pixel-crop-top=140 --set pixel-crop-bottom=140",
                60000,
                CancellationToken.None);

            var encoder = new Mock<IMediaEncoder>();
            encoder.SetupGet(x => x.EncoderPath).Returns(ffmpeg);
            encoder.SetupGet(x => x.ProbePath).Returns(ffprobe);
            var prober = new MediaProber(encoder.Object, NullLogger<MediaProber>.Instance);

            var info = await prober.ProbeAsync(source, CancellationToken.None);
            Assert.NotNull(info);

            // Which of the two worlds this machine is in. "Frame Cropping" side data and -apply_cropping
            // both arrived in ffmpeg 7.1: a newer binary reports the crop and applies it, an older one does
            // neither, and Ubuntu 24.04 still ships 6.1.1 — so CI proves the older path is not a
            // hypothetical. Both are asserted rather than skipped, because each is a real deployment and
            // the verifier has to accept a correct encode in both.
            var cropReported = info!.HasContainerCrop;
            if (cropReported)
            {
                Assert.Equal(1920, info.Width);
                Assert.Equal(800, info.Height);
                Assert.Equal(1080, info.CodedHeight);
            }
            else
            {
                // The crop is invisible to this ffmpeg, so the probe describes the coded frame and the
                // encode will produce it. Nothing here should look cropped.
                Assert.Equal(1920, info.Width);
                Assert.Equal(1080, info.Height);
                Assert.False(info.HasContainerCrop);
            }

            var profile = new EncodingProfile
            {
                VideoCodec = "h264", VideoEncoder = "libx264", VideoQualityMode = QualityMode.Crf, Crf = 30,
                Preset = "ultrafast", AudioCodec = "aac", AudioEncoder = "aac", AudioBitrateKbps = 128,
                Container = "mp4", ResolutionMode = ResolutionMode.Unchanged, ChannelPolicy = AudioChannelPolicy.Unchanged
            };
            var args = FfmpegCommandBuilder.BuildArguments(profile, info, Array.Empty<ResolutionPreset>(), source, output);

            var (exitCode, stdErr) = await FfmpegExecutor.RunAsync(ffmpeg, args, info.DurationSeconds, null, CancellationToken.None);
            Assert.True(exitCode == 0, "ffmpeg failed: " + stdErr);

            // What the bug was: this is the gate that threw the encode away.
            var (ok, reason) = await OutputVerifier.VerifyAsync(prober, output, info, CancellationToken.None);
            Assert.True(ok, "verification failed: " + reason);

            var outInfo = await prober.ProbeAsync(output, CancellationToken.None);
            Assert.NotNull(outInfo);

            // The shape the encoder actually produced, which is what the verifier just had to accept:
            // cropped where ffmpeg applies the crop, uncropped where it ignores it.
            Assert.Equal(cropReported ? 800 : 1080, outInfo!.Height);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

}
