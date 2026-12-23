using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using ReTrak.Api.DataContracts.Users.Collection;

namespace ReTrak
{
    public static class Extensions
    {
        public static int? ConvertToInt(this string input)
        {
            int result;
            if (int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return null;
        }

        public static bool IsEmpty(this ReTrakMetadata metadata)
        {
            return string.IsNullOrEmpty(metadata.media_type) &&
                   string.IsNullOrEmpty(metadata.resolution) &&
                   string.IsNullOrEmpty(metadata.audio) &&
                   string.IsNullOrEmpty(metadata.audio_channels);
        }

        public static string GetCodecRepresetation(this MediaStream audioStream)
        {
            var audio = audioStream != null && !string.IsNullOrEmpty(audioStream.Codec)
                ? audioStream.Codec.ToLowerInvariant().Replace(" ", "_")
                : null;
            switch (audio)
            {
                case "truehd":
                    return ReTrakAudio.dolby_truehd.ToString();
                case "dts":
                case "dca":
                    return ReTrakAudio.dts.ToString();
                case "dtshd":
                    return ReTrakAudio.dts_ma.ToString();
                case "ac3":
                    return ReTrakAudio.dolby_digital.ToString();
                case "eac3":
                    return ReTrakAudio.dolby_digital_plus.ToString();
                case "aac":
                    return ReTrakAudio.aac.ToString();
                case "mp2":
                case "mp3":
                    return ReTrakAudio.mp3.ToString();
                case "pcm":
                    return ReTrakAudio.lpcm.ToString();
                case "ogg":
                    return ReTrakAudio.ogg.ToString();
                case "wma":
                    return ReTrakAudio.wma.ToString();
                case "flac":
                    return ReTrakAudio.flac.ToString();
                default:
                    return null;
            }
        }

        public static bool MetadataIsDifferent(this ReTrakMovieCollected collectedMovie, Movie movie)
        {
            var audioStream = movie.GetMediaStreams().FirstOrDefault(x => x.Type == MediaStreamType.Audio);

            var resolution = movie.GetDefaultVideoStream().GetResolution();
            var audio = GetCodecRepresetation(audioStream);
            var audioChannels = audioStream.GetAudioChannels();

            if (collectedMovie.metadata == null || collectedMovie.metadata.IsEmpty())
            {
                return !string.IsNullOrEmpty(resolution) || !string.IsNullOrEmpty(audio) || !string.IsNullOrEmpty(audioChannels);
            }
            return collectedMovie.metadata.audio != audio ||
                   collectedMovie.metadata.audio_channels != audioChannels ||
                   collectedMovie.metadata.resolution != resolution;
        }

        public static string GetResolution(this MediaStream videoStream)
        {
            if (videoStream == null)
            {
                return null;
            }
            if (!videoStream.Width.HasValue)
            {
                return null;
            }
            if (videoStream.Width.Value >= 3800)
            {
                return "uhd_4k";
            }
            if (videoStream.Width.Value >= 1900)
            {
                return "hd_1080p";
            }
            if (videoStream.Width.Value >= 1270)
            {
                return "hd_720p";
            }
            if (videoStream.Width.Value >= 700)
            {
                return "sd_480p";
            }
            return null;
        }
        
        public static string ToISO8601(this DateTimeOffset dt)
        {
            return dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }


        public static int GetSeasonNumber(this Episode episode)
        {
            return episode.ParentIndexNumber ?? 1;
        }

        /// <summary>
        /// Gets the numbers of the episodes in a file, which can hold more than one.
        /// </summary>
        public static IEnumerable<int> GetEpisodeNumbers(this Episode episode)
        {
            return GetEpisodeNumbers(episode.IndexNumber, episode.IndexNumberEnd);
        }

        internal static IEnumerable<int> GetEpisodeNumbers(int? first, int? last)
        {
            return first.HasValue
                ? Enumerable.Range(first.Value, Math.Max(last ?? first.Value, first.Value) - first.Value + 1)
                : Enumerable.Empty<int>();
        }

        public static string GetAudioChannels(this MediaStream audioStream)
        {
            if (audioStream == null || string.IsNullOrEmpty(audioStream.ChannelLayout))
            {
                return null;
            }
            var channels = audioStream.ChannelLayout.Split('(')[0];
            switch (channels)
            {
                case "7":
                    return "6.1";
                case "6":
                    return "5.1";
                case "5":
                    return "5.0";
                case "4":
                    return "4.0";
                case "3":
                    return "2.1";
                case "stereo":
                    return "2.0";
                case "mono":
                    return "1.0";
                default:
                    return channels;
            }
        }

        public static IEnumerable<List<T>> ToChunks<T>(this List<T> items, int chunkSize)
        {
            for (var start = 0; start < items.Count; start += chunkSize)
            {
                yield return items.GetRange(start, Math.Min(chunkSize, items.Count - start));
            }
        }

        public enum ReTrakAudio
        {
            lpcm,
            mp3,
            aac,
            dts,
            dts_ma,
            flac,
            ogg,
            wma,
            dolby_prologic,
            dolby_digital,
            dolby_digital_plus,
            dolby_truehd
        }
       
    }
}
